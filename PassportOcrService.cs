using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace H08Multispectral;

public enum PassportOcrMode
{
    PassportVizMrz,
    WholeImageOcrOnly
}

public sealed class OcrFieldRow
{
    public string FieldKey { get; set; } = string.Empty;
    public string FieldLabel { get; set; } = string.Empty;
    public string VizValue { get; set; } = string.Empty;
    public string MrzValue { get; set; } = string.Empty;
    public string StatusCode { get; set; } = string.Empty;
    public string StatusDisplay { get; set; } = string.Empty;
}

public sealed class OcrCheckRow
{
    public string Name { get; set; } = string.Empty;
    public bool Passed { get; set; }
    public string StatusText => Passed ? UiText.Text("Đạt") : UiText.Text("Không đạt");
}

public sealed class OcrTextLineRow
{
    public int Index { get; set; }
    public string Text { get; set; } = string.Empty;
    public double Confidence { get; set; }
    public string ConfidenceText => $"{Confidence * 100:0.0}%";
}

public sealed class OcrRunResult
{
    public bool Success { get; set; }
    public PassportOcrMode Mode { get; set; }
    public string OverallStatus { get; set; } = "UNREADABLE";
    public string EngineName { get; set; } = string.Empty;
    public double ElapsedSeconds { get; set; }
    public string SourceImagePath { get; set; } = string.Empty;
    public string OutputDirectory { get; set; } = string.Empty;
    public string? OverlayImagePath { get; set; }
    public string? PageDetectImagePath { get; set; }
    public string? MrzCropPath { get; set; }
    public string? VizCropPath { get; set; }
    public string? ResultJsonPath { get; set; }
    public string? ReadableReportPath { get; set; }
    public bool PageDetected { get; set; }
    public string PageDetectionMethod { get; set; } = string.Empty;
    public bool MrzFound { get; set; }
    public bool MrzValid { get; set; }
    public bool MrzFormatValid { get; set; }
    public List<string> RawMrzLines { get; set; } = new();
    public List<string> ParsedMrzLines { get; set; } = new();
    public List<OcrFieldRow> Fields { get; set; } = new();
    public List<OcrCheckRow> Checks { get; set; } = new();
    public List<OcrTextLineRow> RawTextLines { get; set; } = new();
    public List<string> Notes { get; set; } = new();
    public string ProcessLog { get; set; } = string.Empty;
    public string ErrorMessage { get; set; } = string.Empty;
}

public sealed class PassportOcrService
{
    public const string ExternalEnvRoot = @"D:\H08_OCR_Env";
    public static string ExternalVenvPython => Path.Combine(ExternalEnvRoot, ".venv", "Scripts", "python.exe");
    public static string ExternalCacheDir => Path.Combine(ExternalEnvRoot, "paddlex_cache");
    public static string ExternalTempDir => Path.Combine(ExternalEnvRoot, "tmp");
    public static string ExternalOutputRoot => Path.Combine(ExternalEnvRoot, "outputs");

    private static readonly Regex AnsiEscapeRegex = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
    private const string WorkerJsonMarker = "@@OCR_JSON@@";

    private readonly SemaphoreSlim _workerLock = new(1, 1);
    private Process? _workerProcess;
    private string _workerPython = string.Empty;
    private string _workerProjectDir = string.Empty;
    private Action<string>? _activeLogSink;
    private StringBuilder? _activeLogBuffer;
    private readonly object _activeLogLock = new();
    private TaskCompletionSource<JsonDocument>? _pendingWorkerEvent;

    public bool IsWorkerWarm => _workerProcess is { HasExited: false };

    public void ShutdownWorker()
    {
        try
        {
            var proc = Interlocked.Exchange(ref _workerProcess, null);
            if (proc is not null)
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                    }
                }
                catch { }
                try { proc.Dispose(); } catch { }
            }
        }
        catch { }
        _pendingWorkerEvent?.TrySetCanceled();
        _pendingWorkerEvent = null;
    }

    private static readonly (string Key, string ViLabel, string EnLabel)[] FieldDefinitions =
    {
        ("passport_number", "Số hộ chiếu", "Passport No."),
        ("surname", "Họ", "Surname"),
        ("given_names", "Tên", "Given Names"),
        ("nationality", "Quốc tịch", "Nationality"),
        ("date_of_birth", "Ngày sinh", "Date of Birth"),
        ("sex", "Giới tính", "Sex"),
        ("date_of_expiry", "Ngày hết hạn", "Date of Expiry")
    };

    private static readonly Dictionary<string, (string Vi, string En)> CheckLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["passport_number"] = ("Số hộ chiếu", "Passport No."),
        ["date_of_birth"] = ("Ngày sinh", "Date of Birth"),
        ["date_of_expiry"] = ("Ngày hết hạn", "Date of Expiry"),
        ["personal_number"] = ("Thông tin cá nhân", "Personal No."),
        ["composite"] = ("Checksum tổng hợp", "Composite Checksum")
    };

    private static readonly Dictionary<string, string> NationalityNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["VNM"] = "Việt Nam (VNM)",
        ["GBR"] = "Anh (GBR)",
        ["DEU"] = "Đức (DEU)",
        ["AZE"] = "Azerbaijan (AZE)",
        ["BRA"] = "Brazil (BRA)",
        ["CZE"] = "Czech (CZE)",
        ["HRV"] = "Croatia (HRV)",
        ["SRB"] = "Serbia (SRB)",
        ["NOR"] = "Na Uy (NOR)",
        ["SWE"] = "Thụy Điển (SWE)",
        ["DNK"] = "Đan Mạch (DNK)",
        ["FIN"] = "Phần Lan (FIN)",
        ["FRA"] = "Pháp (FRA)",
        ["USA"] = "Hoa Kỳ (USA)",
        ["JPN"] = "Nhật Bản (JPN)",
        ["KOR"] = "Hàn Quốc (KOR)",
        ["CHN"] = "Trung Quốc (CHN)",
        ["SGP"] = "Singapore (SGP)"
    };

    public string ResolveProjectDirectory(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && IsValidProjectDir(configuredPath))
        {
            return Path.GetFullPath(configuredPath);
        }

        var searchRoots = new[]
        {
            AppContext.BaseDirectory,
            Environment.CurrentDirectory
        };

        foreach (var start in searchRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var dir = new DirectoryInfo(start);
            for (var depth = 0; depth < 7 && dir is not null; depth++, dir = dir.Parent)
            {
                var directCandidate = Path.Combine(dir.FullName, "code", "passport_ocr_mentor");
                if (IsValidProjectDir(directCandidate))
                {
                    return directCandidate;
                }

                var siblingCandidate = Path.Combine(dir.FullName, "passport_ocr_mentor");
                if (IsValidProjectDir(siblingCandidate))
                {
                    return siblingCandidate;
                }
            }
        }

        return configuredPath?.Trim() ?? string.Empty;
    }

    public static bool IsValidProjectDir(string? path)
    {
        return !string.IsNullOrWhiteSpace(path)
            && Directory.Exists(path)
            && File.Exists(Path.Combine(path, "run.py"));
    }

    public string ResolvePythonExecutable(string projectDir, string? configuredPython)
    {
        if (!string.IsNullOrWhiteSpace(configuredPython) && File.Exists(configuredPython))
        {
            return Path.GetFullPath(configuredPython);
        }

        if (File.Exists(ExternalVenvPython))
        {
            return ExternalVenvPython;
        }

        if (!string.IsNullOrWhiteSpace(projectDir))
        {
            var venvPython = Path.Combine(projectDir, ".venv", "Scripts", "python.exe");
            if (File.Exists(venvPython))
            {
                return venvPython;
            }
        }

        return FindSystemPython() ?? "python";
    }

    public bool HasLocalVenv(string projectDir, string? configuredPython = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredPython) && File.Exists(configuredPython))
        {
            return true;
        }

        if (File.Exists(ExternalVenvPython))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(projectDir)
            && File.Exists(Path.Combine(projectDir, ".venv", "Scripts", "python.exe"));
    }

    public IReadOnlyList<string> GetSampleImages(string projectDir)
    {
        if (string.IsNullOrWhiteSpace(projectDir))
        {
            return Array.Empty<string>();
        }

        var sampleDir = Path.Combine(projectDir, "data", "images", "midv500", "english");
        if (!Directory.Exists(sampleDir))
        {
            return Array.Empty<string>();
        }

        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff" };
        return Directory.EnumerateFiles(sampleDir)
            .Where(path => allowed.Contains(Path.GetExtension(path)))
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<(bool Success, string Log, string? VenvPythonPath)> SetupEnvironmentAsync(
        string projectDir,
        Action<string>? onOutputLine,
        CancellationToken cancellationToken)
    {
        if (!IsValidProjectDir(projectDir))
        {
            return (false, "Không tìm thấy thư mục passport_ocr_mentor hợp lệ (chứa run.py).", null);
        }

        var setupScript = Path.Combine(projectDir, "setup_env.py");
        if (!File.Exists(setupScript))
        {
            return (false, $"Không tìm thấy file {setupScript}.", null);
        }

        var systemPython = FindSystemPython();
        if (string.IsNullOrWhiteSpace(systemPython))
        {
            return (false, "Không tìm thấy Python 3.10–3.13 trên máy. Hãy cài Python 3.12 trước.", null);
        }

        var (exitCode, log) = await RunProcessAsync(
            systemPython,
            $"\"{setupScript}\"",
            projectDir,
            onOutputLine,
            cancellationToken);

        var venvPython = Path.Combine(projectDir, ".venv", "Scripts", "python.exe");
        var ok = exitCode == 0 && File.Exists(venvPython);
        return (ok, log, ok ? venvPython : null);
    }

    public async Task<OcrRunResult> RunAnalysisAsync(
        string imagePath,
        string projectDir,
        string? configuredPython,
        PassportOcrMode mode,
        int rotateDegrees,
        string? outputRootDirectory,
        Action<string>? onOutputLine,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return new OcrRunResult
            {
                Success = false,
                Mode = mode,
                ErrorMessage = "Không tìm thấy file ảnh đầu vào."
            };
        }

        if (!IsValidProjectDir(projectDir))
        {
            return new OcrRunResult
            {
                Success = false,
                Mode = mode,
                SourceImagePath = imagePath,
                ErrorMessage = "Chưa tìm thấy thư mục code OCR (passport_ocr_mentor chứa run.py)."
            };
        }

        var pythonExe = ResolvePythonExecutable(projectDir, configuredPython);
        var scriptName = mode == PassportOcrMode.PassportVizMrz ? "run.py" : "ocr_only.py";
        var scriptPath = Path.Combine(projectDir, scriptName);
        if (!File.Exists(scriptPath))
        {
            return new OcrRunResult
            {
                Success = false,
                Mode = mode,
                SourceImagePath = imagePath,
                ErrorMessage = $"Không tìm thấy script {scriptName} trong thư mục OCR."
            };
        }

        var safeName = SanitizeName(Path.GetFileNameWithoutExtension(imagePath));
        var baseOutput = Directory.Exists(ExternalEnvRoot)
            ? ExternalOutputRoot
            : !string.IsNullOrWhiteSpace(outputRootDirectory)
                ? outputRootDirectory
                : Path.Combine(projectDir, "output", "ui_runs");
        var now = DateTime.Now;
        var dateFolder = Path.Combine(baseOutput, now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var baseRunDir = Path.Combine(dateFolder, $"{now:yyyyMMdd_HHmmss_fff}_{safeName}");
        var runDir = baseRunDir;
        var suffix = 1;
        while (Directory.Exists(runDir))
        {
            runDir = $"{baseRunDir}_{suffix++}";
        }
        Directory.CreateDirectory(runDir);

        var workerScript = Path.Combine(projectDir, "ocr_worker.py");
        int exitCode;
        string log;

        if (File.Exists(workerScript))
        {
            (exitCode, log) = await RunViaPersistentWorkerAsync(
                pythonExe,
                projectDir,
                workerScript,
                mode,
                Path.GetFullPath(imagePath),
                runDir,
                rotateDegrees,
                onOutputLine,
                cancellationToken);
        }
        else
        {
            var args = new StringBuilder();
            args.Append($"\"{scriptPath}\" --image \"{Path.GetFullPath(imagePath)}\" --output \"{runDir}\"");
            if (mode == PassportOcrMode.WholeImageOcrOnly && rotateDegrees is 90 or 180 or 270)
            {
                args.Append($" --rotate {rotateDegrees}");
            }

            (exitCode, log) = await RunProcessAsync(
                pythonExe,
                args.ToString(),
                projectDir,
                onOutputLine,
                cancellationToken);
        }

        var resultJsonPath = Path.Combine(runDir, "result.json");
        if (exitCode != 0 || !File.Exists(resultJsonPath))
        {
            var hint = log.Contains("No module named 'paddleocr'", StringComparison.OrdinalIgnoreCase)
                ? "Thiếu thư viện PaddleOCR. Hãy bấm nút 'Cài môi trường Python (.venv)' trước khi chạy."
                : $"Tiến trình OCR kết thúc với mã lỗi {exitCode}. Xem chi tiết ở khung Nhật ký chạy.";

            return new OcrRunResult
            {
                Success = false,
                Mode = mode,
                SourceImagePath = imagePath,
                OutputDirectory = runDir,
                ProcessLog = log,
                ErrorMessage = hint
            };
        }

        var parsed = LoadResultJson(resultJsonPath);
        parsed.ProcessLog = log;
        if (string.IsNullOrWhiteSpace(parsed.SourceImagePath) || !File.Exists(parsed.SourceImagePath))
        {
            parsed.SourceImagePath = imagePath;
        }
        return parsed;
    }

    public OcrRunResult LoadResultJson(string resultJsonPath)
    {
        if (string.IsNullOrWhiteSpace(resultJsonPath) || !File.Exists(resultJsonPath))
        {
            return new OcrRunResult
            {
                Success = false,
                ErrorMessage = "Không tìm thấy file result.json."
            };
        }

        var outputDir = Path.GetDirectoryName(resultJsonPath) ?? string.Empty;
        using var document = JsonDocument.Parse(File.ReadAllText(resultJsonPath, Encoding.UTF8));
        var root = document.RootElement;

        var isOcrOnly = root.TryGetProperty("mode", out var modeProp)
            && string.Equals(modeProp.GetString(), "whole_image_ocr_only", StringComparison.OrdinalIgnoreCase);

        var result = new OcrRunResult
        {
            Success = true,
            Mode = isOcrOnly ? PassportOcrMode.WholeImageOcrOnly : PassportOcrMode.PassportVizMrz,
            SourceImagePath = GetString(root, "image") ?? string.Empty,
            EngineName = GetString(root, "engine") ?? "PaddleOCR",
            OutputDirectory = outputDir,
            ResultJsonPath = resultJsonPath
        };

        if (isOcrOnly)
        {
            ParseOcrOnlyResult(root, result, outputDir);
        }
        else
        {
            ParsePassportComparisonResult(root, result, outputDir);
        }

        return result;
    }

    private static void ParseOcrOnlyResult(JsonElement root, OcrRunResult result, string outputDir)
    {
        result.OverallStatus = "OCR_ONLY";
        result.ElapsedSeconds = GetDouble(root, "inference_seconds");

        var overlayJpg = Path.Combine(outputDir, "overlay.jpg");
        var overlayPng = Path.Combine(outputDir, "overlay.png");
        result.OverlayImagePath = File.Exists(overlayJpg) ? overlayJpg : File.Exists(overlayPng) ? overlayPng : null;

        var textFile = Path.Combine(outputDir, "text.txt");
        if (File.Exists(textFile))
        {
            result.ReadableReportPath = textFile;
        }

        if (root.TryGetProperty("lines", out var linesElem) && linesElem.ValueKind == JsonValueKind.Array)
        {
            var idx = 1;
            foreach (var item in linesElem.EnumerateArray())
            {
                result.RawTextLines.Add(new OcrTextLineRow
                {
                    Index = item.TryGetProperty("id", out var idProp) && idProp.TryGetInt32(out var idVal) ? idVal : idx,
                    Text = GetString(item, "text") ?? string.Empty,
                    Confidence = GetDouble(item, "confidence")
                });
                idx++;
            }
        }

        var loadSec = GetDouble(root, "model_load_seconds");
        result.Notes.Add($"Đã nhận diện {result.RawTextLines.Count} vùng văn bản (load model: {loadSec:0.2f}s, inference: {result.ElapsedSeconds:0.2f}s).");
    }

    private static void ParsePassportComparisonResult(JsonElement root, OcrRunResult result, string outputDir)
    {
        result.ElapsedSeconds = GetDouble(root, "elapsed_seconds");

        var overlayPng = Path.Combine(outputDir, "overlay.png");
        var pageDetectPng = Path.Combine(outputDir, "page_detect.png");
        var mrzCropPng = Path.Combine(outputDir, "mrz_crop.png");
        var vizCropPng = Path.Combine(outputDir, "viz_crop.png");
        var readableMd = Path.Combine(outputDir, "result_readable.md");

        result.OverlayImagePath = File.Exists(overlayPng) ? overlayPng : null;
        result.PageDetectImagePath = File.Exists(pageDetectPng) ? pageDetectPng : null;
        result.MrzCropPath = File.Exists(mrzCropPng) ? mrzCropPng : null;
        result.VizCropPath = File.Exists(vizCropPng) ? vizCropPng : null;
        result.ReadableReportPath = File.Exists(readableMd) ? readableMd : null;

        if (root.TryGetProperty("preprocess", out var prepElem) && prepElem.ValueKind == JsonValueKind.Object)
        {
            result.PageDetected = GetBool(prepElem, "page_detected");
            result.PageDetectionMethod = GetString(prepElem, "detection_method") ?? string.Empty;
        }

        if (root.TryGetProperty("mrz_region", out var regionElem) && regionElem.ValueKind == JsonValueKind.Object)
        {
            result.MrzFound = GetBool(regionElem, "found");
            if (!result.MrzFound)
            {
                var reason = GetString(regionElem, "reason");
                result.Notes.Add(string.IsNullOrWhiteSpace(reason)
                    ? "Chưa tìm thấy vùng 2 dòng MRZ phù hợp trong ảnh."
                    : $"Chưa tìm thấy MRZ ({reason}).");
            }
        }

        if (root.TryGetProperty("comparison", out var comparisonElem) && comparisonElem.ValueKind == JsonValueKind.Object)
        {
            result.OverallStatus = (GetString(comparisonElem, "overall") ?? "UNREADABLE").ToUpperInvariant();
            if (comparisonElem.TryGetProperty("fields", out var fieldsElem) && fieldsElem.ValueKind == JsonValueKind.Object)
            {
                foreach (var (key, viLabel, enLabel) in FieldDefinitions)
                {
                    if (!fieldsElem.TryGetProperty(key, out var pair) || pair.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var status = (GetString(pair, "status") ?? "UNREADABLE").ToUpperInvariant();
                    result.Fields.Add(new OcrFieldRow
                    {
                        FieldKey = key,
                        FieldLabel = UiText.Language == "en" ? enLabel : viLabel,
                        VizValue = FormatFieldValue(key, GetString(pair, "viz")),
                        MrzValue = FormatFieldValue(key, GetString(pair, "mrz")),
                        StatusCode = status,
                        StatusDisplay = status switch
                        {
                            "MATCH" => UiText.Language == "en" ? "Match" : "Khớp",
                            "CONFLICT" => UiText.Language == "en" ? "Conflict" : "Khác nhau",
                            _ => UiText.Language == "en" ? "Missing" : "Thiếu dữ liệu"
                        }
                    });
                }
            }
        }

        if (root.TryGetProperty("mrz", out var mrzElem) && mrzElem.ValueKind == JsonValueKind.Object)
        {
            result.MrzValid = GetBool(mrzElem, "valid");
            result.MrzFormatValid = GetBool(mrzElem, "format_valid");

            if (mrzElem.TryGetProperty("raw_lines", out var rawLines) && rawLines.ValueKind == JsonValueKind.Array)
            {
                foreach (var line in rawLines.EnumerateArray())
                {
                    if (line.GetString() is { } text) result.RawMrzLines.Add(text);
                }
            }

            if (mrzElem.TryGetProperty("parsed_lines", out var parsedLines) && parsedLines.ValueKind == JsonValueKind.Array)
            {
                foreach (var line in parsedLines.EnumerateArray())
                {
                    if (line.GetString() is { } text) result.ParsedMrzLines.Add(text);
                }
            }

            if (mrzElem.TryGetProperty("checks", out var checksElem) && checksElem.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in checksElem.EnumerateObject())
                {
                    var label = CheckLabels.TryGetValue(prop.Name, out var localized)
                        ? (UiText.Language == "en" ? localized.En : localized.Vi)
                        : prop.Name;
                    var passed = prop.Value.ValueKind == JsonValueKind.True;
                    result.Checks.Add(new OcrCheckRow { Name = label, Passed = passed });
                    if (!passed)
                    {
                        result.Notes.Add($"Checksum {label} không đạt.");
                    }
                }
            }

            if (mrzElem.TryGetProperty("corrections", out var corrElem) && corrElem.ValueKind == JsonValueKind.Array)
            {
                foreach (var change in corrElem.EnumerateArray())
                {
                    var lineNo = change.TryGetProperty("line", out var lp) && lp.TryGetInt32(out var lv) ? lv : 0;
                    var colNo = change.TryGetProperty("column", out var cp) && cp.TryGetInt32(out var cv) ? cv : 0;
                    var fromChar = GetString(change, "from") ?? "?";
                    var toChar = GetString(change, "to") ?? "?";
                    result.Notes.Add($"Đã sửa có điều kiện dòng {lineNo}, cột {colNo}: '{fromChar}' → '{toChar}'.");
                }
            }

            if (mrzElem.TryGetProperty("errors", out var errElem) && errElem.ValueKind == JsonValueKind.Array)
            {
                foreach (var err in errElem.EnumerateArray())
                {
                    if (err.GetString() is { Length: > 0 } errText)
                    {
                        result.Notes.Add(errText);
                    }
                }
            }
        }

        if (root.TryGetProperty("ocr_tokens", out var tokensElem) && tokensElem.ValueKind == JsonValueKind.Array)
        {
            var idx = 1;
            foreach (var token in tokensElem.EnumerateArray())
            {
                result.RawTextLines.Add(new OcrTextLineRow
                {
                    Index = idx++,
                    Text = GetString(token, "text") ?? string.Empty,
                    Confidence = GetDouble(token, "confidence")
                });
            }
        }
    }

    private static string FormatFieldValue(string fieldKey, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return UiText.Language == "en" ? "Unreadable" : "Chưa đọc được";
        }

        var value = raw.Trim();
        if (fieldKey.StartsWith("date_", StringComparison.OrdinalIgnoreCase)
            && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        }

        if (fieldKey == "sex")
        {
            return value.ToUpperInvariant() switch
            {
                "M" => UiText.Language == "en" ? "Male (M)" : "Nam (M)",
                "F" => UiText.Language == "en" ? "Female (F)" : "Nữ (F)",
                "X" => "X",
                "<" => "<",
                _ => value
            };
        }

        if (fieldKey == "nationality" && NationalityNames.TryGetValue(value, out var country))
        {
            return country;
        }

        return value;
    }

    private static string? FindSystemPython()
    {
        var candidates = new List<string>();
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var ver in new[] { "Python312", "Python311", "Python313", "Python310" })
        {
            candidates.Add(Path.Combine(localAppData, "Programs", "Python", ver, "python.exe"));
            candidates.Add(Path.Combine(@"C:\", ver, "python.exe"));
        }

        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var trimmed = segment.Trim();
                if (trimmed.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) continue;
                var pyPath = Path.Combine(trimmed, "python.exe");
                if (File.Exists(pyPath))
                {
                    return pyPath;
                }
            }
            catch
            {
                // Ignore malformed PATH segments.
            }
        }

        return null;
    }

    private static async Task<(int ExitCode, string Log)> RunProcessAsync(
        string fileName,
        string arguments,
        string workingDirectory,
        Action<string>? onOutputLine,
        CancellationToken cancellationToken)
    {
        var logBuilder = new StringBuilder();
        var logLock = new object();

        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        startInfo.Environment["PYTHONUTF8"] = "1";
        startInfo.Environment["PADDLE_PDX_DISABLE_MODEL_SOURCE_CHECK"] = "True";
        if (Directory.Exists(ExternalEnvRoot))
        {
            Directory.CreateDirectory(ExternalCacheDir);
            Directory.CreateDirectory(ExternalTempDir);
            startInfo.Environment["PADDLE_PDX_CACHE_HOME"] = ExternalCacheDir;
            startInfo.Environment["TEMP"] = ExternalTempDir;
            startInfo.Environment["TMP"] = ExternalTempDir;
        }

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };

        void AppendLine(string? line)
        {
            if (line is null) return;
            var cleanLine = AnsiEscapeRegex.Replace(line, string.Empty);
            lock (logLock)
            {
                logBuilder.AppendLine(cleanLine);
            }
            onOutputLine?.Invoke(cleanLine);
        }

        process.OutputDataReceived += (_, e) => AppendLine(e.Data);
        process.ErrorDataReceived += (_, e) => AppendLine(e.Data);

        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var reg = cancellationToken.Register(() =>
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Ignore race when process already exited.
                }
            });

            await process.WaitForExitAsync(cancellationToken);
            // Allow async stdout/stderr callbacks to drain.
            await Task.Delay(80, CancellationToken.None);
            lock (logLock)
            {
                return (process.ExitCode, logBuilder.ToString());
            }
        }
        catch (OperationCanceledException)
        {
            AppendLine("[Đã hủy tiến trình OCR]");
            lock (logLock)
            {
                return (-1, logBuilder.ToString());
            }
        }
        catch (Exception ex)
        {
            AppendLine($"[Lỗi khởi chạy Python] {ex.Message}");
            lock (logLock)
            {
                return (-1, logBuilder.ToString());
            }
        }
    }

    private async Task<(int ExitCode, string Log)> RunViaPersistentWorkerAsync(
        string pythonExe,
        string projectDir,
        string workerScript,
        PassportOcrMode mode,
        string imagePath,
        string outputDir,
        int rotateDegrees,
        Action<string>? onOutputLine,
        CancellationToken cancellationToken)
    {
        await _workerLock.WaitAsync(cancellationToken);
        var logBuffer = new StringBuilder();
        try
        {
            lock (_activeLogLock)
            {
                _activeLogSink = onOutputLine;
                _activeLogBuffer = logBuffer;
            }

            void EmitLog(string line)
            {
                var clean = AnsiEscapeRegex.Replace(line, string.Empty);
                lock (_activeLogLock)
                {
                    _activeLogBuffer?.AppendLine(clean);
                    _activeLogSink?.Invoke(clean);
                }
            }

            using var cancelReg = cancellationToken.Register(() =>
            {
                ShutdownWorker();
            });

            var needsStart = _workerProcess is null
                || _workerProcess.HasExited
                || !string.Equals(_workerPython, pythonExe, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(_workerProjectDir, projectDir, StringComparison.OrdinalIgnoreCase);

            if (needsStart)
            {
                ShutdownWorker();
                EmitLog("[Khởi động Python OCR worker (chỉ load model 1 lần)...]");

                var startInfo = new ProcessStartInfo
                {
                    FileName = pythonExe,
                    Arguments = $"-u \"{workerScript}\"",
                    WorkingDirectory = projectDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
                startInfo.Environment["PYTHONUTF8"] = "1";
                startInfo.Environment["PADDLE_PDX_DISABLE_MODEL_SOURCE_CHECK"] = "True";
                if (Directory.Exists(ExternalEnvRoot))
                {
                    Directory.CreateDirectory(ExternalCacheDir);
                    Directory.CreateDirectory(ExternalTempDir);
                    startInfo.Environment["PADDLE_PDX_CACHE_HOME"] = ExternalCacheDir;
                    startInfo.Environment["TEMP"] = ExternalTempDir;
                    startInfo.Environment["TMP"] = ExternalTempDir;
                }

                var proc = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
                var readyTcs = new TaskCompletionSource<JsonDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
                _pendingWorkerEvent = readyTcs;

                proc.OutputDataReceived += (_, e) =>
                {
                    if (e.Data is null) return;
                    if (e.Data.StartsWith(WorkerJsonMarker, StringComparison.Ordinal))
                    {
                        var jsonPart = e.Data[WorkerJsonMarker.Length..];
                        try
                        {
                            var doc = JsonDocument.Parse(jsonPart);
                            var waiter = Interlocked.Exchange(ref _pendingWorkerEvent, null);
                            waiter?.TrySetResult(doc);
                        }
                        catch (Exception parseEx)
                        {
                            EmitLog($"[Worker JSON parse error] {parseEx.Message}");
                        }
                        return;
                    }
                    EmitLog(e.Data);
                };
                proc.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data is null) return;
                    EmitLog(e.Data);
                };
                proc.Exited += (_, _) =>
                {
                    var waiter = Interlocked.Exchange(ref _pendingWorkerEvent, null);
                    waiter?.TrySetException(new InvalidOperationException($"OCR worker exited unexpectedly (code {proc.ExitCode})."));
                };

                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                _workerProcess = proc;
                _workerPython = pythonExe;
                _workerProjectDir = projectDir;

                using var readyDoc = await readyTcs.Task.WaitAsync(cancellationToken);
            }
            else
            {
                EmitLog("[Dùng lại OCR worker đang mở sẵn (không cần load lại model)]");
            }

            var resultTcs = new TaskCompletionSource<JsonDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingWorkerEvent = resultTcs;

            var payload = JsonSerializer.Serialize(new
            {
                mode = mode == PassportOcrMode.WholeImageOcrOnly ? "ocr_only" : "passport",
                image = imagePath,
                output = outputDir,
                rotate = rotateDegrees
            });

            await _workerProcess!.StandardInput.WriteLineAsync(payload);
            await _workerProcess.StandardInput.FlushAsync();

            using var resultDoc = await resultTcs.Task.WaitAsync(cancellationToken);
            var ok = resultDoc.RootElement.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.True;
            if (!ok)
            {
                var err = GetString(resultDoc.RootElement, "error") ?? "Unknown worker error";
                EmitLog($"[Lỗi OCR] {err}");
                return (1, logBuffer.ToString());
            }

            return (0, logBuffer.ToString());
        }
        catch (OperationCanceledException)
        {
            ShutdownWorker();
            logBuffer.AppendLine("[Đã hủy tiến trình OCR]");
            return (-1, logBuffer.ToString());
        }
        catch (Exception ex)
        {
            ShutdownWorker();
            logBuffer.AppendLine($"[OCR worker error] {ex.Message}");
            return (-1, logBuffer.ToString());
        }
        finally
        {
            lock (_activeLogLock)
            {
                _activeLogSink = null;
                _activeLogBuffer = null;
            }
            _workerLock.Release();
        }
    }

    private static string SanitizeName(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "image";
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(value.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim('_');
        return string.IsNullOrWhiteSpace(clean) ? "image" : clean[..Math.Min(clean.Length, 40)];
    }

    private static string? GetString(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var prop)) return null;
        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString(),
            JsonValueKind.Number => prop.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static double GetDouble(JsonElement obj, string propName)
    {
        return obj.TryGetProperty(propName, out var prop) && prop.TryGetDouble(out var val) ? val : 0;
    }

    private static bool GetBool(JsonElement obj, string propName)
    {
        return obj.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.True;
    }
}
