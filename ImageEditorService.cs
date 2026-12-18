using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using OpenCvSharp;

namespace H08Multispectral;

public sealed class ImageEditorService
{
    public BitmapSource LoadImage(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new FileNotFoundException("Image file not found.", path);
        }

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(path, UriKind.Absolute);
        bitmap.EndInit();
        bitmap.Freeze();

        return bitmap;
    }

    public BitmapSource RotateLeft(BitmapSource source)
    {
        return Freeze(new TransformedBitmap(source, new RotateTransform(-90)));
    }

    public BitmapSource RotateRight(BitmapSource source)
    {
        return Freeze(new TransformedBitmap(source, new RotateTransform(90)));
    }

    public BitmapSource FlipHorizontal(BitmapSource source)
    {
        return Flip(source, horizontal: true);
    }

    public BitmapSource FlipVertical(BitmapSource source)
    {
        return Flip(source, horizontal: false);
    }

    public BitmapSource CropImage(BitmapSource source, Int32Rect cropRect)
    {
        var x = Math.Clamp(cropRect.X, 0, Math.Max(0, source.PixelWidth - 1));
        var y = Math.Clamp(cropRect.Y, 0, Math.Max(0, source.PixelHeight - 1));
        var w = Math.Clamp(cropRect.Width, 1, source.PixelWidth - x);
        var h = Math.Clamp(cropRect.Height, 1, source.PixelHeight - y);
        return Freeze(new CroppedBitmap(source, new Int32Rect(x, y, w, h)));
    }

    public BitmapSource AutoEnhanceClahe(BitmapSource source, double clipLimit = 2.2)
    {
        var formatted = ToBgra32(source);
        var width = formatted.PixelWidth;
        var height = formatted.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[height * stride];
        formatted.CopyPixels(pixels, stride, 0);

        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using var bgra = Mat.FromPixelData(height, width, MatType.CV_8UC4, handle.AddrOfPinnedObject(), stride);
            using var bgr = new Mat();
            using var lab = new Mat();
            Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);
            Cv2.CvtColor(bgr, lab, ColorConversionCodes.BGR2Lab);

            var labChannels = Cv2.Split(lab);
            try
            {
                using var clahe = Cv2.CreateCLAHE(clipLimit, new OpenCvSharp.Size(8, 8));
                using var enhancedL = new Mat();
                clahe.Apply(labChannels[0], enhancedL);
                labChannels[0].Dispose();
                labChannels[0] = enhancedL.Clone();
                Cv2.Merge(labChannels, lab);
            }
            finally
            {
                foreach (var ch in labChannels) ch.Dispose();
            }

            Cv2.CvtColor(lab, bgr, ColorConversionCodes.Lab2BGR);
            Cv2.MixChannels(new[] { bgr }, new[] { bgra }, new[] { 0, 0, 1, 1, 2, 2 });
        }
        finally
        {
            handle.Free();
        }

        return CreateBitmap(width, height, formatted.DpiX, formatted.DpiY, pixels, stride);
    }

    public BitmapSource AdjustBrightness(BitmapSource source, double value)
    {
        return AdjustImage(source, value, 0, 0);
    }

    public BitmapSource AdjustContrast(BitmapSource source, double value)
    {
        return AdjustImage(source, 0, value, 0);
    }

    public BitmapSource AdjustSaturation(BitmapSource source, double value)
    {
        return AdjustImage(source, 0, 0, value);
    }

    public BitmapSource AdjustImage(BitmapSource source, double brightness, double contrast, double saturation)
    {
        if (Math.Abs(brightness) < 0.001 && Math.Abs(contrast) < 0.001 && Math.Abs(saturation) < 0.001)
        {
            return Freeze(source);
        }

        var formatted = ToBgra32(source);
        var width = formatted.PixelWidth;
        var height = formatted.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[height * stride];

        formatted.CopyPixels(pixels, stride, 0);

        var brightnessOffset = Math.Clamp(brightness, -100, 100) * 2.55;
        var contrastValue = Math.Clamp(contrast, -100, 100);
        var contrastFactor = (259.0 * (contrastValue + 255.0)) / (255.0 * (259.0 - contrastValue));
        var saturationFactor = 1.0 + Math.Clamp(saturation, -100, 100) / 100.0;

        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using var bgra = Mat.FromPixelData(height, width, MatType.CV_8UC4, handle.AddrOfPinnedObject(), stride);
            using var bgr = new Mat();
            Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);

            if (Math.Abs(brightness) >= 0.001 || Math.Abs(contrast) >= 0.001)
            {
                var beta = brightnessOffset + 128.0 * (1.0 - contrastFactor);
                bgr.ConvertTo(bgr, -1, contrastFactor, beta);
            }

            if (Math.Abs(saturation) >= 0.001)
            {
                using var gray = new Mat();
                using var grayBgr = new Mat();
                Cv2.CvtColor(bgr, gray, ColorConversionCodes.BGR2GRAY);
                Cv2.CvtColor(gray, grayBgr, ColorConversionCodes.GRAY2BGR);
                Cv2.AddWeighted(bgr, saturationFactor, grayBgr, 1.0 - saturationFactor, 0.0, bgr);
            }

            // Copy adjusted BGR channels back while preserving the original alpha channel.
            Cv2.MixChannels(new[] { bgr }, new[] { bgra }, new[] { 0, 0, 1, 1, 2, 2 });
        }
        finally
        {
            handle.Free();
        }

        return CreateBitmap(width, height, formatted.DpiX, formatted.DpiY, pixels, stride);
    }

    public static BitmapSource CreateDifferenceHeatmap(BitmapSource sourceA, BitmapSource sourceB)
    {
        using var matA = BitmapSourceToBgrMat(sourceA);
        using var matBRaw = BitmapSourceToBgrMat(sourceB);
        using var matB = new Mat();
        if (matA.Size() != matBRaw.Size())
        {
            Cv2.Resize(matBRaw, matB, matA.Size(), 0, 0, InterpolationFlags.Linear);
        }
        else
        {
            matBRaw.CopyTo(matB);
        }

        using var grayA = new Mat();
        using var grayB = new Mat();
        using var diff = new Mat();
        using var normDiff = new Mat();
        using var heatmap = new Mat();
        using var baseBgr = new Mat();
        using var blended = new Mat();

        Cv2.CvtColor(matA, grayA, ColorConversionCodes.BGR2GRAY);
        Cv2.CvtColor(matB, grayB, ColorConversionCodes.BGR2GRAY);
        Cv2.Absdiff(grayA, grayB, diff);
        Cv2.Normalize(diff, normDiff, 0, 255, NormTypes.MinMax);
        Cv2.ApplyColorMap(normDiff, heatmap, ColormapTypes.Jet);
        Cv2.CvtColor(grayA, baseBgr, ColorConversionCodes.GRAY2BGR);
        Cv2.AddWeighted(heatmap, 0.62, baseBgr, 0.38, 0, blended);

        return BgrMatToBitmapSource(blended);
    }

    public static BitmapSource CreateFalseColorComposite(BitmapSource sourceA, BitmapSource sourceB)
    {
        using var matA = BitmapSourceToBgrMat(sourceA);
        using var matBRaw = BitmapSourceToBgrMat(sourceB);
        using var matB = new Mat();
        if (matA.Size() != matBRaw.Size())
        {
            Cv2.Resize(matBRaw, matB, matA.Size(), 0, 0, InterpolationFlags.Linear);
        }
        else
        {
            matBRaw.CopyTo(matB);
        }

        using var grayA = new Mat();
        using var grayB = new Mat();
        using var mid = new Mat();
        using var composite = new Mat();

        Cv2.CvtColor(matA, grayA, ColorConversionCodes.BGR2GRAY);
        Cv2.CvtColor(matB, grayB, ColorConversionCodes.BGR2GRAY);
        Cv2.AddWeighted(grayA, 0.5, grayB, 0.5, 0, mid);
        // BGR order: Blue = Image A, Green = (A+B)/2, Red = Image B (e.g. UV / IR anomaly pops in red/magenta).
        Cv2.Merge(new[] { grayA, mid, grayB }, composite);

        return BgrMatToBitmapSource(composite);
    }

    private static Mat BitmapSourceToBgrMat(BitmapSource source)
    {
        var formatted = ToBgra32(source);
        var width = formatted.PixelWidth;
        var height = formatted.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[height * stride];
        formatted.CopyPixels(pixels, stride, 0);

        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using var bgra = Mat.FromPixelData(height, width, MatType.CV_8UC4, handle.AddrOfPinnedObject(), stride);
            var bgr = new Mat();
            Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);
            return bgr;
        }
        finally
        {
            handle.Free();
        }
    }

    private static BitmapSource BgrMatToBitmapSource(Mat bgr)
    {
        var stride = checked((int)bgr.Step());
        var bmp = BitmapSource.Create(bgr.Width, bgr.Height, 96, 96, PixelFormats.Bgr24, null, bgr.Data, checked(stride * bgr.Height), stride);
        bmp.Freeze();
        return bmp;
    }

    public void SaveImage(BitmapSource source, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Save path is empty.", nameof(path));
        }

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var stream = File.Create(path);
        var encoder = CreateEncoder(path);
        encoder.Frames.Add(BitmapFrame.Create(source));
        encoder.Save(stream);
    }

    public string? SaveImageAs(BitmapSource source, string suggestedPath)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save Image As",
            Filter = "PNG Image (*.png)|*.png|JPEG Image (*.jpg)|*.jpg|Bitmap Image (*.bmp)|*.bmp",
            FileName = Path.GetFileNameWithoutExtension(suggestedPath),
            DefaultExt = ".png",
            AddExtension = true,
            OverwritePrompt = true
        };

        var directory = Path.GetDirectoryName(suggestedPath);
        if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
        {
            dialog.InitialDirectory = directory;
        }

        if (dialog.ShowDialog() != true)
        {
            return null;
        }

        SaveImage(source, dialog.FileName);
        return dialog.FileName;
    }

    public string ExportCopy(BitmapSource source, string sourcePath)
    {
        var directory = Path.GetDirectoryName(sourcePath) ?? AppContext.BaseDirectory;
        var fileName = Path.GetFileNameWithoutExtension(sourcePath);
        var exportPath = Path.Combine(directory, $"{fileName}_export_{DateTime.Now:yyyyMMdd_HHmmss}.png");
        SaveImage(source, exportPath);
        return exportPath;
    }

    private static BitmapSource Flip(BitmapSource source, bool horizontal)
    {
        var formatted = ToBgra32(source);
        var width = formatted.PixelWidth;
        var height = formatted.PixelHeight;
        var stride = width * 4;
        var sourcePixels = new byte[height * stride];
        var targetPixels = new byte[height * stride];

        formatted.CopyPixels(sourcePixels, stride, 0);

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var targetX = horizontal ? width - 1 - x : x;
                var targetY = horizontal ? y : height - 1 - y;
                var sourceIndex = y * stride + x * 4;
                var targetIndex = targetY * stride + targetX * 4;

                targetPixels[targetIndex] = sourcePixels[sourceIndex];
                targetPixels[targetIndex + 1] = sourcePixels[sourceIndex + 1];
                targetPixels[targetIndex + 2] = sourcePixels[sourceIndex + 2];
                targetPixels[targetIndex + 3] = sourcePixels[sourceIndex + 3];
            }
        }

        return CreateBitmap(width, height, formatted.DpiX, formatted.DpiY, targetPixels, stride);
    }

    private static BitmapSource ToBgra32(BitmapSource source)
    {
        if (source.Format == PixelFormats.Bgra32)
        {
            return source;
        }

        return Freeze(new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0));
    }

    private static BitmapSource CreateBitmap(int width, int height, double dpiX, double dpiY, byte[] pixels, int stride)
    {
        var bitmap = BitmapSource.Create(width, height, dpiX, dpiY, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapSource Freeze(BitmapSource source)
    {
        if (source.CanFreeze)
        {
            source.Freeze();
        }

        return source;
    }

    private static BitmapEncoder CreateEncoder(string path)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = 92 },
            ".bmp" => new BmpBitmapEncoder(),
            _ => new PngBitmapEncoder()
        };
    }
}
