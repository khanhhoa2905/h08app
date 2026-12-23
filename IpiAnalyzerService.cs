using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;

namespace H08Multispectral;

public enum IpiSweepMode
{
    RefineBwEnvAroundCarrier,
    MultiPeakFullSpectrum
}

public sealed class IpiBestConfig
{
    // Exact defaults from code/passport_ocr_mentor/ipi_view_best.py (refine_20_env_14_bw013)
    public double TargetFx { get; set; } = -0.03925121;
    public double TargetFy { get; set; } = 0.07590909;
    public double SearchRadius { get; set; } = 0.012;
    public bool LockAroundTarget { get; set; } = true;
    public double FreqMin { get; set; } = 0.035;
    public double FreqMax { get; set; } = 0.30;

    public double HpSigma { get; set; } = 8.0;
    public double Bandwidth { get; set; } = 0.013;
    public double EnvelopeSigma { get; set; } = 14.0;
    public double ClaheClip { get; set; } = 2.0;
    public int MaxRoiDimension { get; set; } = 2200;
    public bool InvertOutput { get; set; }

    // Optional manual carrier override (when clicking an FFT peak chip or sweep card)
    public double? OverrideFx { get; set; }
    public double? OverrideFy { get; set; }

    public IpiBestConfig Clone() => (IpiBestConfig)MemberwiseClone();
}

public sealed class IpiFftPeak
{
    public double Fx { get; set; }
    public double Fy { get; set; }
    public double PeriodPx { get; set; }
    public double AngleDeg { get; set; }
    public double Power { get; set; }
    public int PixelX { get; set; }
    public int PixelY { get; set; }

    public string Summary => $"fx={Fx:+0.000;-0.000} fy={Fy:+0.000;-0.000} (P={PeriodPx:0.0}px)";
}

public sealed class IpiSingleResult
{
    public BitmapSource? SourceUsedImage { get; set; }
    public BitmapSource? DecodedImage { get; set; }
    public BitmapSource? FftSpectrumImage { get; set; }
    public double Fx { get; set; }
    public double Fy { get; set; }
    public double PeriodPx { get; set; }
    public double AngleDeg { get; set; }
    public double Score { get; set; }
    public double ElapsedSeconds { get; set; }
    public List<IpiFftPeak> TopPeaks { get; set; } = new();
}

public sealed class IpiCandidateResult
{
    public int Rank { get; set; }
    public double Fx { get; set; }
    public double Fy { get; set; }
    public double PeriodPx { get; set; }
    public double Bandwidth { get; set; }
    public double EnvelopeSigma { get; set; }
    public double HpSigma { get; set; }
    public double ClaheClip { get; set; } = 2.0;
    public bool InvertOutput { get; set; }
    public double Score { get; set; }
    public string Tag { get; set; } = string.Empty;
    public BitmapSource? Thumbnail { get; set; }

    public string TitleText => $"#{Rank}  BW={Bandwidth:0.000}  Env={EnvelopeSigma:0.#}  P={PeriodPx:0.0}px";
    public string SubtitleText => $"{Tag} • fx={Fx:+0.000;-0.000}, fy={Fy:+0.000;-0.000} • Điểm: {Score:0.0}";
}

public sealed class IpiSweepSummary
{
    public IpiSingleResult? BestResult { get; set; }
    public List<IpiCandidateResult> TopCandidates { get; set; } = new();
    public int TotalEvaluated { get; set; }
    public double ElapsedSeconds { get; set; }
}

/// <summary>
/// Native C#/OpenCvSharp4 port of ipi_view_best.py (refine_20_env_14_bw013):
/// High-pass -> 2D FFT carrier lock/auto-detect -> Complex baseband demodulation ->
/// Gaussian frequency low-pass (BW) -> Envelope background subtraction (EnvSigma) ->
/// 1%-99% percentile stretch -> CLAHE (8x8).
/// </summary>
public sealed class IpiAnalyzerService
{
    public Mat LoadGrayscaleU8(string imagePath, System.Windows.Rect? normalizedRoi = null, int maxDimension = 2200)
    {
        if (!File.Exists(imagePath))
        {
            throw new FileNotFoundException($"Không tìm thấy file ảnh: {imagePath}");
        }

        // Read bytes first so Unicode/OneDrive paths never fail in OpenCV.
        var bytes = File.ReadAllBytes(imagePath);
        var raw = Cv2.ImDecode(bytes, ImreadModes.Grayscale);
        if (raw.Empty())
        {
            raw.Dispose();
            throw new InvalidOperationException($"Không thể đọc định dạng ảnh: {imagePath}");
        }

        Mat cropped = raw;
        if (normalizedRoi is { Width: > 0.02, Height: > 0.02 } roi)
        {
            var x = Math.Clamp((int)Math.Round(roi.X * raw.Width), 0, Math.Max(0, raw.Width - 2));
            var y = Math.Clamp((int)Math.Round(roi.Y * raw.Height), 0, Math.Max(0, raw.Height - 2));
            var w = Math.Clamp((int)Math.Round(roi.Width * raw.Width), 2, raw.Width - x);
            var h = Math.Clamp((int)Math.Round(roi.Height * raw.Height), 2, raw.Height - y);
            cropped = new Mat(raw, new OpenCvSharp.Rect(x, y, w, h)).Clone();
            raw.Dispose();
        }

        if (maxDimension > 0 && Math.Max(cropped.Rows, cropped.Cols) > maxDimension)
        {
            var scale = maxDimension / (double)Math.Max(cropped.Rows, cropped.Cols);
            var resized = new Mat();
            Cv2.Resize(cropped, resized, new OpenCvSharp.Size(0, 0), scale, scale, InterpolationFlags.Area);
            cropped.Dispose();
            return resized;
        }

        return cropped;
    }

    /// <summary>Runs the exact ipi_view_best.py analysis pipeline on a grayscale Mat.</summary>
    public IpiSingleResult AnalyzeSingle(Mat grayU8, IpiBestConfig config)
    {
        var sw = Stopwatch.StartNew();
        using var hp = ComputeHighPass(grayU8, config.HpSigma);

        var (detectedFx, detectedFy, spectrumBmp, topPeaks) = DetectCarrierAndSpectrum(hp, config);
        var fx = config.OverrideFx ?? detectedFx;
        var fy = config.OverrideFy ?? detectedFy;

        using var decodedU8 = DemodulateComplexBaseband(hp, fx, fy, config, out var score);

        sw.Stop();
        var freqMag = Math.Sqrt(fx * fx + fy * fy);
        var period = freqMag > 1e-12 ? 1.0 / freqMag : 0.0;
        var angle = NormalizeAngle180(Math.Atan2(fy, fx) * 180.0 / Math.PI);

        return new IpiSingleResult
        {
            SourceUsedImage = MatToBitmapSource(grayU8),
            DecodedImage = MatToBitmapSource(decodedU8),
            FftSpectrumImage = spectrumBmp,
            Fx = fx,
            Fy = fy,
            PeriodPx = period,
            AngleDeg = angle,
            Score = score,
            ElapsedSeconds = sw.Elapsed.TotalSeconds,
            TopPeaks = topPeaks
        };
    }

    /// <summary>Runs an IPI parameter sweep at full working resolution so Top 12 previews match full-res inspection 100%.</summary>
    public async Task<IpiSweepSummary> RunSweepAsync(
        string imagePath,
        System.Windows.Rect? normalizedRoi,
        IpiBestConfig baseConfig,
        IpiSweepMode sweepMode,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var fullGray = LoadGrayscaleU8(imagePath, normalizedRoi, baseConfig.MaxRoiDimension);
        return await RunSweepAsync(fullGray, baseConfig, sweepMode, progress, cancellationToken);
    }

    /// <summary>Runs an IPI parameter sweep directly on the active grayscale Mat (exact same pixels as single inspect).</summary>
    public async Task<IpiSweepSummary> RunSweepAsync(
        Mat fullGrayU8,
        IpiBestConfig baseConfig,
        IpiSweepMode sweepMode,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var fullGray = fullGrayU8.Clone();
        return await Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            cancellationToken.ThrowIfCancellationRequested();

            // Run sweep on the EXACT same fullGray resolution as AnalyzeSingle so (fx, fy, BW, EnvSigma, HpSigma)
            // match 1:1 between Top-12 thumbnails and full-resolution inspection.
            using var fullHp = ComputeHighPass(fullGray, baseConfig.HpSigma);

            var detectCfg = baseConfig.Clone();
            if (sweepMode == IpiSweepMode.MultiPeakFullSpectrum)
            {
                // Allow catching coarser carriers (period up to ~55 px on 2200px images) as well as fine ones.
                detectCfg.FreqMin = Math.Min(detectCfg.FreqMin, 0.018);
            }

            var (bestFx, bestFy, spectrumBmp, topPeaks) = DetectCarrierAndSpectrum(fullHp, detectCfg);

            var tasks = new List<(double Fx, double Fy, double Bw, double EnvSigma, string Tag)>();
            if (sweepMode == IpiSweepMode.MultiPeakFullSpectrum && topPeaks.Count > 0)
            {
                var bw1 = Math.Clamp(baseConfig.Bandwidth, 0.005, 0.040);
                var bw2 = Math.Clamp(Math.Round(bw1 * 1.4, 4), 0.005, 0.040);
                if (Math.Abs(bw2 - bw1) < 1e-4)
                {
                    bw2 = Math.Clamp(Math.Round(bw1 * 0.7, 4), 0.005, 0.040);
                }

                // Sweep top detected FFT carrier peaks across 2 bandwidths to find which carrier hides the IPI text.
                foreach (var peak in topPeaks.Take(8))
                {
                    tasks.Add((peak.Fx, peak.Fy, bw1, baseConfig.EnvelopeSigma, "Đỉnh FFT"));
                    tasks.Add((peak.Fx, peak.Fy, bw2, baseConfig.EnvelopeSigma, "Đỉnh FFT"));
                }
            }
            else
            {
                // Refine Bandwidth & EnvelopeSigma around the active/locked carrier (like refine_20_env_14_bw013).
                var fx = baseConfig.OverrideFx ?? bestFx;
                var fy = baseConfig.OverrideFy ?? bestFy;
                var bws = new[] { 0.008, 0.010, 0.013, 0.016, 0.020, 0.026 };
                var envs = new[] { 8.0, 11.0, 14.0, 18.0, 24.0 };
                foreach (var bw in bws)
                {
                    foreach (var env in envs)
                    {
                        var tag = Math.Abs(bw - 0.013) < 1e-4 && Math.Abs(env - 14.0) < 1e-4
                            ? "Chuẩn best"
                            : "Tinh chỉnh";
                        tasks.Add((fx, fy, bw, env, tag));
                    }
                }
            }

            var evaluated = new List<(double Fx, double Fy, double Bw, double Env, double Score, string Tag, BitmapSource Thumb)>();
            var completed = 0;
            Mat? bestDecodedMat = null;
            var bestScore = double.NegativeInfinity;

            try
            {
                // Group by (Fx, Fy) -> compute forward DFT ONCE per carrier, and inverse DFT ONCE per (Fx, Fy, Bw).
                foreach (var carrierGroup in tasks.GroupBy(t => (t.Fx, t.Fy)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (fx, fy) = carrierGroup.Key;
                    using var shiftedSpec = ComputeShiftedSpectrum(fullHp, fx, fy, out var dftW, out var dftH);

                    foreach (var bwGroup in carrierGroup.GroupBy(t => t.Bw))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var bw = bwGroup.Key;
                        using var envelope = ComputeEnvelopeFromSpectrum(shiftedSpec, fullHp.Cols, fullHp.Rows, dftW, dftH, bw);

                        foreach (var item in bwGroup)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var cfg = baseConfig.Clone();
                            cfg.Bandwidth = item.Bw;
                            cfg.EnvelopeSigma = item.EnvSigma;
                            cfg.OverrideFx = item.Fx;
                            cfg.OverrideFy = item.Fy;

                            using var decoded = FinalizeEnvelope(envelope, cfg, out var score);
                            using var thumbMat = ResizeIfNeeded(decoded, 240);
                            evaluated.Add((item.Fx, item.Fy, item.Bw, item.EnvSigma, score, item.Tag, MatToBitmapSource(thumbMat)));

                            if (score > bestScore)
                            {
                                bestScore = score;
                                bestDecodedMat?.Dispose();
                                bestDecodedMat = decoded.Clone();
                            }

                            completed++;
                            progress?.Report(completed / (double)tasks.Count);
                        }
                    }
                }

                var ranked = evaluated
                    .OrderByDescending(x => x.Score)
                    .Take(12)
                    .Select((x, idx) =>
                    {
                        var fMag = Math.Sqrt(x.Fx * x.Fx + x.Fy * x.Fy);
                        return new IpiCandidateResult
                        {
                            Rank = idx + 1,
                            Fx = x.Fx,
                            Fy = x.Fy,
                            PeriodPx = fMag > 1e-12 ? 1.0 / fMag : 0.0,
                            Bandwidth = x.Bw,
                            EnvelopeSigma = x.Env,
                            HpSigma = baseConfig.HpSigma,
                            ClaheClip = baseConfig.ClaheClip,
                            InvertOutput = baseConfig.InvertOutput,
                            Score = Math.Round(x.Score, 2),
                            Tag = x.Tag,
                            Thumbnail = x.Thumb
                        };
                    })
                    .ToList();

                IpiSingleResult? bestFull = null;
                if (ranked.Count > 0 && bestDecodedMat is not null)
                {
                    var top = ranked[0];
                    // Refresh FFT highlight marker onto the winning carrier if different from initial bestFx/bestFy.
                    var winnerSpectrum = spectrumBmp;
                    if (Math.Abs(top.Fx - bestFx) > 1e-9 || Math.Abs(top.Fy - bestFy) > 1e-9)
                    {
                        var markerCfg = detectCfg.Clone();
                        markerCfg.OverrideFx = top.Fx;
                        markerCfg.OverrideFy = top.Fy;
                        (_, _, winnerSpectrum, _) = DetectCarrierAndSpectrum(fullHp, markerCfg);
                    }

                    var fMag = Math.Sqrt(top.Fx * top.Fx + top.Fy * top.Fy);
                    bestFull = new IpiSingleResult
                    {
                        SourceUsedImage = MatToBitmapSource(fullGray),
                        DecodedImage = MatToBitmapSource(bestDecodedMat),
                        FftSpectrumImage = winnerSpectrum,
                        Fx = top.Fx,
                        Fy = top.Fy,
                        PeriodPx = fMag > 1e-12 ? 1.0 / fMag : 0.0,
                        AngleDeg = NormalizeAngle180(Math.Atan2(top.Fy, top.Fx) * 180.0 / Math.PI),
                        Score = top.Score,
                        ElapsedSeconds = sw.Elapsed.TotalSeconds,
                        TopPeaks = topPeaks
                    };
                }

                sw.Stop();
                if (bestFull is not null) bestFull.ElapsedSeconds = sw.Elapsed.TotalSeconds;

                return new IpiSweepSummary
                {
                    BestResult = bestFull,
                    TopCandidates = ranked,
                    TotalEvaluated = tasks.Count,
                    ElapsedSeconds = sw.Elapsed.TotalSeconds
                };
            }
            finally
            {
                bestDecodedMat?.Dispose();
            }
        }, cancellationToken);
    }

    /// <summary>Creates a synthetic portrait with IPI text modulated at exact TARGET_FX / TARGET_FY for testing.</summary>
    public string CreateSyntheticIpiDemoImage(string outputFolder, IpiBestConfig config, string hiddenText = "H08-IPI-2026")
    {
        Directory.CreateDirectory(outputFolder);
        const int w = 640;
        const int h = 800;
        using var portrait = new Mat(h, w, MatType.CV_8UC1, Scalar.All(226));

        // Soft studio portrait silhouette.
        Cv2.Ellipse(portrait, new OpenCvSharp.Point(w / 2, (int)(h * 0.88)), new OpenCvSharp.Size(250, 175), 0, 180, 360, Scalar.All(66), -1);
        Cv2.Ellipse(portrait, new OpenCvSharp.Point(w / 2, (int)(h * 0.43)), new OpenCvSharp.Size(145, 185), 0, 0, 360, Scalar.All(182), -1);
        Cv2.Ellipse(portrait, new OpenCvSharp.Point(w / 2, (int)(h * 0.29)), new OpenCvSharp.Size(145, 102), 0, 185, 355, Scalar.All(54), -1);
        Cv2.GaussianBlur(portrait, portrait, new OpenCvSharp.Size(23, 23), 0);

        // Amplitude-modulated hidden text (envelope reveals bright text cleanly at TARGET_FX, TARGET_FY).
        using var textMask = new Mat(h, w, MatType.CV_8UC1, Scalar.All(0));
        var parts = hiddenText.Split('-');
        Cv2.PutText(textMask, parts.Length > 0 ? parts[0] : hiddenText, new OpenCvSharp.Point(100, 310), HersheyFonts.HersheySimplex, 2.8, Scalar.All(255), 10);
        Cv2.PutText(textMask, parts.Length > 1 ? string.Join("-", parts.Skip(1)) : "IPI", new OpenCvSharp.Point(70, 455), HersheyFonts.HersheySimplex, 2.4, Scalar.All(255), 10);
        Cv2.PutText(textMask, "VERIFIED", new OpenCvSharp.Point(115, 595), HersheyFonts.HersheySimplex, 2.1, Scalar.All(255), 9);

        var fx = config.TargetFx;
        var fy = config.TargetFy;
        var pIdx = portrait.GetGenericIndexer<byte>();
        var mIdx = textMask.GetGenericIndexer<byte>();

        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                // Carrier everywhere with higher amplitude on text strokes (subtle to naked eye, crisp in FFT envelope).
                var amp = mIdx[y, x] > 128 ? 11.0 : 3.5;
                var mod = Math.Cos(2.0 * Math.PI * (fx * x + fy * y)) * amp;
                pIdx[y, x] = (byte)Math.Clamp(pIdx[y, x] + mod, 0, 255);
            }
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(outputFolder, $"IPI_Demo_{stamp}.png");
        var suffix = 1;
        while (File.Exists(path))
        {
            path = Path.Combine(outputFolder, $"IPI_Demo_{stamp}_{suffix++}.png");
        }
        Cv2.ImWrite(path, portrait);
        return path;
    }

    public string SaveBitmapUnique(BitmapSource bitmap, string outputFolder, string prefix)
    {
        var dateDir = Path.Combine(outputFolder, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dateDir);
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        var path = Path.Combine(dateDir, $"{stamp}_{SanitizeName(prefix)}.png");
        var suffix = 1;
        while (File.Exists(path))
        {
            path = Path.Combine(dateDir, $"{stamp}_{SanitizeName(prefix)}_{suffix++}.png");
        }

        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
        return path;
    }

    private static Mat ComputeHighPass(Mat grayU8, double hpSigma)
    {
        var img = new Mat();
        grayU8.ConvertTo(img, MatType.CV_32FC1, 1.0 / 255.0);
        var sigma = Math.Max(0.5, hpSigma);
        using var blur = new Mat();
        Cv2.GaussianBlur(img, blur, new OpenCvSharp.Size(0, 0), sigma, sigma);
        Cv2.Subtract(img, blur, img);
        return img;
    }

    private static (double Fx, double Fy, BitmapSource SpectrumImage, List<IpiFftPeak> TopPeaks) DetectCarrierAndSpectrum(Mat hp32F, IpiBestConfig config)
    {
        var h = hp32F.Rows;
        var w = hp32F.Cols;
        var dftH = MakeEvenOptimalDftSize(h);
        var dftW = MakeEvenOptimalDftSize(w);

        using var hann = new Mat();
        Cv2.CreateHanningWindow(hann, new OpenCvSharp.Size(w, h), MatType.CV_32FC1);
        using var windowed = new Mat();
        Cv2.Multiply(hp32F, hann, windowed);

        using var padded = new Mat();
        Cv2.CopyMakeBorder(windowed, padded, 0, dftH - h, 0, dftW - w, BorderTypes.Constant, Scalar.All(0));
        using var zeros = Mat.Zeros(dftH, dftW, MatType.CV_32FC1).ToMat();
        using var complex = new Mat();
        Cv2.Merge(new[] { padded, zeros }, complex);
        Cv2.Dft(complex, complex, DftFlags.ComplexOutput);

        var planes = Cv2.Split(complex);
        try
        {
            using var mag = new Mat();
            Cv2.Magnitude(planes[0], planes[1], mag);
            Cv2.Add(mag, Scalar.All(1.0), mag);
            Cv2.Log(mag, mag); // log1p(|spec|)
            ShiftQuadrants(mag);

            var cx = dftW / 2;
            var cy = dftH / 2;
            var idx = mag.GetGenericIndexer<float>();

            double bestFx = config.TargetFx;
            double bestFy = config.TargetFy;
            var bestPower = float.NegativeInfinity;
            var bestPx = cx;
            var bestPy = cy;

            var rSearchSq = config.SearchRadius * config.SearchRadius;
            var fMinSq = config.FreqMin * config.FreqMin;
            var fMaxSq = config.FreqMax * config.FreqMax;

            // 1. Primary argmax matching ipi_view_best.py exactly (locked or full spectrum).
            for (var y = 0; y < dftH; y++)
            {
                var fy = (y - cy) / (double)dftH;
                for (var x = 0; x < dftW; x++)
                {
                    var fx = (x - cx) / (double)dftW;
                    bool inMask;
                    if (config.LockAroundTarget)
                    {
                        var dfx = fx - config.TargetFx;
                        var dfy = fy - config.TargetFy;
                        inMask = (dfx * dfx + dfy * dfy) <= rSearchSq;
                    }
                    else
                    {
                        var radSq = fx * fx + fy * fy;
                        inMask = radSq >= fMinSq && radSq <= fMaxSq && fx < 0.0;
                    }

                    if (!inMask) continue;
                    var val = idx[y, x];
                    if (val > bestPower)
                    {
                        bestPower = val;
                        bestFx = fx;
                        bestFy = fy;
                        bestPx = x;
                        bestPy = y;
                    }
                }
            }

            // 2. Also collect top 8 prominent FFT peaks across the full left half-plane (fx < 0) for quick-jump chips / multi-peak sweep.
            var topPeaks = ExtractTopHalfPlanePeaks(mag, dftW, dftH, config.FreqMin, config.FreqMax);

            // 3. Render visual 2D FFT spectrum (resized to <= 640px for fast display).
            using var norm8 = new Mat();
            Cv2.Normalize(mag, norm8, 0, 255, NormTypes.MinMax);
            norm8.ConvertTo(norm8, MatType.CV_8UC1);
            using var colored = new Mat();
            Cv2.ApplyColorMap(norm8, colored, ColormapTypes.Inferno);

            // Draw search circle when locked around target.
            if (config.LockAroundTarget)
            {
                var tx = cx + (int)Math.Round(config.TargetFx * dftW);
                var ty = cy + (int)Math.Round(config.TargetFy * dftH);
                var rx = Math.Max(4, (int)Math.Round(config.SearchRadius * dftW));
                var ry = Math.Max(4, (int)Math.Round(config.SearchRadius * dftH));
                Cv2.Ellipse(colored, new OpenCvSharp.Point(tx, ty), new OpenCvSharp.Size(rx, ry), 0, 0, 360, new Scalar(255, 220, 40), 2);
            }

            // Highlight the active (overridden or auto-detected) carrier peak pair in bright green.
            var activePx = config.OverrideFx.HasValue
                ? Math.Clamp(cx + (int)Math.Round(config.OverrideFx.Value * dftW), 0, dftW - 1)
                : bestPx;
            var activePy = config.OverrideFy.HasValue
                ? Math.Clamp(cy + (int)Math.Round(config.OverrideFy.Value * dftH), 0, dftH - 1)
                : bestPy;
            Cv2.Circle(colored, new OpenCvSharp.Point(activePx, activePy), 9, new Scalar(0, 255, 140), 2);
            var conjX = Math.Clamp(2 * cx - activePx, 0, dftW - 1);
            var conjY = Math.Clamp(2 * cy - activePy, 0, dftH - 1);
            Cv2.Circle(colored, new OpenCvSharp.Point(conjX, conjY), 9, new Scalar(0, 255, 140), 2);

            using var dispSpec = ResizeIfNeeded(colored, 640);
            return (bestFx, bestFy, MatToBitmapSource(dispSpec), topPeaks);
        }
        finally
        {
            foreach (var p in planes) p.Dispose();
        }
    }

    private static List<IpiFftPeak> ExtractTopHalfPlanePeaks(Mat logMagCentered, int dftW, int dftH, double freqMin, double freqMax)
    {
        using var bg = new Mat();
        Cv2.GaussianBlur(logMagCentered, bg, new OpenCvSharp.Size(15, 15), 0);
        using var prom = new Mat();
        Cv2.Subtract(logMagCentered, bg, prom);

        var cx = dftW / 2;
        var cy = dftH / 2;
        var pIdx = prom.GetGenericIndexer<float>();
        var mIdx = logMagCentered.GetGenericIndexer<float>();
        var fMinSq = freqMin * freqMin;
        var fMaxSq = freqMax * freqMax;

        var raw = new List<IpiFftPeak>();
        for (var y = 2; y < dftH - 2; y++)
        {
            var fy = (y - cy) / (double)dftH;
            for (var x = 2; x < cx; x++) // fx < 0 half-plane (same convention as ipi_view_best.py)
            {
                var fx = (x - cx) / (double)dftW;
                var radSq = fx * fx + fy * fy;
                if (radSq < fMinSq || radSq > fMaxSq) continue;

                var v = pIdx[y, x];
                if (v < 0.85f) continue;

                var isMax = true;
                for (var dy = -1; dy <= 1 && isMax; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        if (pIdx[y + dy, x + dx] > v)
                        {
                            isMax = false;
                            break;
                        }
                    }
                }
                if (!isMax) continue;

                var rad = Math.Sqrt(radSq);
                raw.Add(new IpiFftPeak
                {
                    Fx = fx,
                    Fy = fy,
                    PeriodPx = 1.0 / rad,
                    AngleDeg = NormalizeAngle180(Math.Atan2(fy, fx) * 180.0 / Math.PI),
                    Power = Math.Round(mIdx[y, x], 2),
                    PixelX = x,
                    PixelY = y
                });
            }
        }

        var selected = new List<IpiFftPeak>();
        foreach (var peak in raw.OrderByDescending(p => p.Power))
        {
            if (selected.Any(s => Math.Sqrt((s.Fx - peak.Fx) * (s.Fx - peak.Fx) + (s.Fy - peak.Fy) * (s.Fy - peak.Fy)) < 0.012))
            {
                continue;
            }
            selected.Add(peak);
            if (selected.Count >= 8) break;
        }
        return selected;
    }

    /// <summary>Exact complex baseband demodulation: mixed = hp * exp(-2j*pi*(fx*x + fy*y)) -> FFT * GaussianLP(BW) -> |IFFT| -> -Gaussian(EnvSigma) -> stretch(1,99) -> CLAHE.</summary>
    private static Mat DemodulateComplexBaseband(Mat hp32F, double fx, double fy, IpiBestConfig config, out double score)
    {
        using var shiftedSpec = ComputeShiftedSpectrum(hp32F, fx, fy, out var dftW, out var dftH);
        using var envelope = ComputeEnvelopeFromSpectrum(shiftedSpec, hp32F.Cols, hp32F.Rows, dftW, dftH, config.Bandwidth);
        return FinalizeEnvelope(envelope, config, out score);
    }

    private static Mat ComputeShiftedSpectrum(Mat hp32F, double fx, double fy, out int dftW, out int dftH)
    {
        var h = hp32F.Rows;
        var w = hp32F.Cols;
        dftH = MakeEvenOptimalDftSize(h);
        dftW = MakeEvenOptimalDftSize(w);

        var hpData = new float[h * w];
        Marshal.Copy(hp32F.Data, hpData, 0, hpData.Length);

        var cosX = new float[w];
        var sinX = new float[w];
        var twoPiFx = 2.0 * Math.PI * fx;
        for (var x = 0; x < w; x++)
        {
            var a = twoPiFx * x;
            cosX[x] = (float)Math.Cos(a);
            sinX[x] = (float)Math.Sin(a);
        }

        var reData = new float[dftH * dftW];
        var imData = new float[dftH * dftW];
        var twoPiFy = 2.0 * Math.PI * fy;
        var localDftW = dftW;

        Parallel.For(0, h, y =>
        {
            var ay = twoPiFy * y;
            var cy = (float)Math.Cos(ay);
            var sy = (float)Math.Sin(ay);
            var srcRow = y * w;
            var dstRow = y * localDftW;
            for (var x = 0; x < w; x++)
            {
                // exp(-i*(ax+ay)) = (cosX*cy - sinX*sy) - i*(sinX*cy + cosX*sy)
                var val = hpData[srcRow + x];
                var cx = cosX[x];
                var sx = sinX[x];
                reData[dstRow + x] = val * (cx * cy - sx * sy);
                imData[dstRow + x] = -val * (sx * cy + cx * sy);
            }
        });

        using var reMat = new Mat(dftH, dftW, MatType.CV_32FC1);
        using var imMat = new Mat(dftH, dftW, MatType.CV_32FC1);
        Marshal.Copy(reData, 0, reMat.Data, reData.Length);
        Marshal.Copy(imData, 0, imMat.Data, imData.Length);

        var complex = new Mat();
        Cv2.Merge(new[] { reMat, imMat }, complex);
        Cv2.Dft(complex, complex, DftFlags.ComplexOutput);
        return complex;
    }

    private static Mat ComputeEnvelopeFromSpectrum(Mat shiftedSpec, int origW, int origH, int dftW, int dftH, double bandwidth)
    {
        // Gaussian low-pass filter in unshifted frequency coordinates: exp(-(kx^2 + ky^2)/(2*BW^2))
        var bw = Math.Max(0.002, bandwidth);
        var invTwoBwSq = -1.0 / (2.0 * bw * bw);

        var lpData = new float[dftH * dftW];
        var kxSq = new double[dftW];
        var halfW = dftW / 2;
        for (var x = 0; x < dftW; x++)
        {
            var kx = (x <= halfW ? x : x - dftW) / (double)dftW;
            kxSq[x] = kx * kx;
        }
        var halfH = dftH / 2;
        Parallel.For(0, dftH, y =>
        {
            var ky = (y <= halfH ? y : y - dftH) / (double)dftH;
            var kySq = ky * ky;
            var rowOff = y * dftW;
            for (var x = 0; x < dftW; x++)
            {
                lpData[rowOff + x] = (float)Math.Exp((kxSq[x] + kySq) * invTwoBwSq);
            }
        });

        using var lpMat = new Mat(dftH, dftW, MatType.CV_32FC1);
        Marshal.Copy(lpData, 0, lpMat.Data, lpData.Length);

        using var filtered = new Mat();
        var freqPlanes = Cv2.Split(shiftedSpec);
        try
        {
            Cv2.Multiply(freqPlanes[0], lpMat, freqPlanes[0]);
            Cv2.Multiply(freqPlanes[1], lpMat, freqPlanes[1]);
            Cv2.Merge(freqPlanes, filtered);
        }
        finally
        {
            foreach (var p in freqPlanes) p.Dispose();
        }

        Cv2.Idft(filtered, filtered, DftFlags.Scale | DftFlags.ComplexOutput);
        var outPlanes = Cv2.Split(filtered);
        try
        {
            using var fullEnv = new Mat();
            Cv2.Magnitude(outPlanes[0], outPlanes[1], fullEnv);
            return new Mat(fullEnv, new OpenCvSharp.Rect(0, 0, origW, origH)).Clone();
        }
        finally
        {
            foreach (var p in outPlanes) p.Dispose();
        }
    }

    private static Mat FinalizeEnvelope(Mat envelope, IpiBestConfig config, out double score)
    {
        using var diff = new Mat();
        if (config.EnvelopeSigma > 0.5)
        {
            using var bg = new Mat();
            Cv2.GaussianBlur(envelope, bg, new OpenCvSharp.Size(0, 0), config.EnvelopeSigma, config.EnvelopeSigma);
            Cv2.Subtract(envelope, bg, diff);
        }
        else
        {
            envelope.CopyTo(diff);
        }

        score = ComputeForensicClarityScore(diff);

        // Percentile stretch 1% .. 99% (exact match to ipi_view_best.py stretch())
        using var stretched = PercentileStretch8U(diff, 0.01, 0.99);

        Mat final8U;
        if (config.ClaheClip > 0.1)
        {
            using var clahe = Cv2.CreateCLAHE(config.ClaheClip, new OpenCvSharp.Size(8, 8));
            final8U = new Mat();
            clahe.Apply(stretched, final8U);
        }
        else
        {
            final8U = stretched.Clone();
        }

        if (config.InvertOutput)
        {
            Cv2.BitwiseNot(final8U, final8U);
        }
        return final8U;
    }

    private static Mat PercentileStretch8U(Mat src32F, double pLow, double pHigh)
    {
        var count = src32F.Rows * src32F.Cols;
        var buf = new float[count];
        Marshal.Copy(src32F.Data, buf, 0, count);

        var step = Math.Max(1, count / 24000);
        var sample = new float[(count + step - 1) / step];
        for (int i = 0, j = 0; i < count; i += step, j++) sample[j] = buf[i];
        Array.Sort(sample);

        var lo = sample[Math.Clamp((int)(sample.Length * pLow), 0, sample.Length - 1)];
        var hi = sample[Math.Clamp((int)(sample.Length * pHigh), 0, sample.Length - 1)];
        var span = Math.Max(1e-10, hi - lo);

        var out8 = new Mat();
        src32F.ConvertTo(out8, MatType.CV_8UC1, 255.0 / span, -lo * 255.0 / span);
        return out8;
    }

    private static double ComputeForensicClarityScore(Mat diff32F)
    {
        var mx = Math.Max(4, diff32F.Cols / 16);
        var my = Math.Max(4, diff32F.Rows / 16);
        if (diff32F.Cols <= mx * 2 + 4 || diff32F.Rows <= my * 2 + 4) return 0;

        using var roi = new Mat(diff32F, new OpenCvSharp.Rect(mx, my, diff32F.Cols - mx * 2, diff32F.Rows - my * 2));
        Cv2.MeanStdDev(roi, out _, out var stdScalar);
        var std = stdScalar.Val0;

        using var gx = new Mat();
        using var gy = new Mat();
        using var grad = new Mat();
        Cv2.Sobel(roi, gx, MatType.CV_32FC1, 1, 0, 3);
        Cv2.Sobel(roi, gy, MatType.CV_32FC1, 0, 1, 3);
        Cv2.Magnitude(gx, gy, grad);
        var gradMean = Cv2.Mean(grad).Val0;

        return std * 1000.0 + gradMean * 300.0;
    }

    private static int MakeEvenOptimalDftSize(int n)
    {
        var opt = Cv2.GetOptimalDFTSize(n);
        return (opt % 2 == 0) ? opt : opt + 1;
    }

    private static Mat ResizeIfNeeded(Mat src, double maxSide)
    {
        var longest = Math.Max(src.Rows, src.Cols);
        if (longest <= maxSide) return src.Clone();
        var scale = maxSide / longest;
        var dst = new Mat();
        Cv2.Resize(src, dst, new OpenCvSharp.Size(0, 0), scale, scale, InterpolationFlags.Area);
        return dst;
    }

    private static void ShiftQuadrants(Mat mat)
    {
        var cx = mat.Cols / 2;
        var cy = mat.Rows / 2;
        using var q0 = new Mat(mat, new OpenCvSharp.Rect(0, 0, cx, cy));
        using var q1 = new Mat(mat, new OpenCvSharp.Rect(cx, 0, cx, cy));
        using var q2 = new Mat(mat, new OpenCvSharp.Rect(0, cy, cx, cy));
        using var q3 = new Mat(mat, new OpenCvSharp.Rect(cx, cy, cx, cy));
        using var tmp = new Mat();
        q0.CopyTo(tmp);
        q3.CopyTo(q0);
        tmp.CopyTo(q3);
        q1.CopyTo(tmp);
        q2.CopyTo(q1);
        tmp.CopyTo(q2);
    }

    public static BitmapSource MatToBitmapSource(Mat mat)
    {
        Mat bgr;
        var disposeBgr = false;
        if (mat.Channels() == 1)
        {
            bgr = new Mat();
            Cv2.CvtColor(mat, bgr, ColorConversionCodes.GRAY2BGR);
            disposeBgr = true;
        }
        else if (mat.Channels() == 4)
        {
            bgr = new Mat();
            Cv2.CvtColor(mat, bgr, ColorConversionCodes.BGRA2BGR);
            disposeBgr = true;
        }
        else
        {
            bgr = mat;
        }

        try
        {
            var stride = checked((int)bgr.Step());
            var bmp = BitmapSource.Create(
                bgr.Width, bgr.Height, 96, 96,
                PixelFormats.Bgr24, null, bgr.Data,
                checked(stride * bgr.Height), stride);
            bmp.Freeze();
            return bmp;
        }
        finally
        {
            if (disposeBgr) bgr.Dispose();
        }
    }

    private static double NormalizeAngle180(double deg)
    {
        var a = deg % 180.0;
        return a < 0 ? a + 180.0 : a;
    }

    private static string SanitizeName(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "ipi";
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(value.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim('_');
        return string.IsNullOrWhiteSpace(clean) ? "ipi" : clean[..Math.Min(clean.Length, 40)];
    }
}
