using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace H08Multispectral;

public sealed class ImageManager
{
    private const int MaxRecentImages = 10;
    private readonly List<string> _recentImagePaths = new();
    private readonly SettingsService _settingsService;

    public ImageManager()
        : this(new SettingsService())
    {
    }

    public ImageManager(SettingsService settingsService)
    {
        _settingsService = settingsService;
        Directory.CreateDirectory(CaptureDirectory);
        LoadExistingImages();
    }

    public string CaptureDirectory => _settingsService.Current.CaptureFolderPath;

    public string SavePlaceholderImage(string? lightId = null)
    {
        var captureDirectory = ResolveCaptureDirectory();
        Directory.CreateDirectory(captureDirectory);

        var fileName = BuildFileName(lightId);
        var path = Path.Combine(captureDirectory, fileName);
        var bitmap = CreatePlaceholderBitmap();

        using var stream = File.Create(path);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);

        return path;
    }

    public string SaveImage(BitmapSource bitmap, string? lightId = null, string? sampleId = null)
    {
        var directory = ResolveCaptureDirectory(sampleId);
        Directory.CreateDirectory(directory);
        var name = BuildFileName(lightId);
        var path = Path.Combine(directory, name);
        // Preserve earlier captures even when timestamps are disabled or CAP is pressed twice.
        var suffix = 1;
        while (File.Exists(path))
            path = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(name)}_{suffix++}.png");
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
        return path;
    }

    public string BuildPreviewFileName(string? lightId)
    {
        return BuildFileName(lightId);
    }

    private static string BuildSafeLightId(string? lightId)
    {
        if (string.IsNullOrWhiteSpace(lightId))
        {
            return "NO_LIGHT";
        }

        var invalidChars = Path.GetInvalidFileNameChars();
        var safeChars = lightId
            .Select(character => invalidChars.Contains(character) ? '_' : character)
            .ToArray();

        return new string(safeChars);
    }

    public void AddRecentImage(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }

        var fullPath = Path.GetFullPath(path);
        _recentImagePaths.RemoveAll(item => string.Equals(item, fullPath, StringComparison.OrdinalIgnoreCase));
        _recentImagePaths.Insert(0, fullPath);

        while (_recentImagePaths.Count > MaxRecentImages)
        {
            _recentImagePaths.RemoveAt(_recentImagePaths.Count - 1);
        }
    }

    public IReadOnlyList<RecentImageItem> GetRecentImages()
    {
        LoadExistingImages();
        return _recentImagePaths
            .Take(MaxRecentImages)
            .Select(RecentImageItem.FromPath)
            .ToList();
    }

    private void LoadExistingImages()
    {
        Directory.CreateDirectory(CaptureDirectory);

        var files = Directory
            .EnumerateFiles(CaptureDirectory, "*.png", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTime)
            .Take(MaxRecentImages)
            .Select(Path.GetFullPath)
            .ToList();

        _recentImagePaths.Clear();
        _recentImagePaths.AddRange(files);
    }

    private string ResolveCaptureDirectory(string? sampleId = null)
    {
        var baseDir = _settingsService.Current.AutoCreateDateFolder
            ? Path.Combine(CaptureDirectory, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            : CaptureDirectory;

        if (string.IsNullOrWhiteSpace(sampleId))
        {
            return baseDir;
        }

        var safeSample = BuildSafeLightId(sampleId.Trim());
        return Path.Combine(baseDir, safeSample);
    }

    private string BuildFileName(string? lightId)
    {
        var parts = new List<string>();
        if (_settingsService.Current.IncludeTimestampInFilename)
        {
            parts.Add(DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
        }

        if (_settingsService.Current.IncludeLightIdInFilename)
        {
            parts.Add(BuildSafeLightId(lightId));
        }

        if (parts.Count == 0)
        {
            parts.Add($"CAPTURE_{DateTime.Now:yyyyMMdd_HHmmss}");
        }

        return $"{string.Join("_", parts)}.png";
    }

    private static BitmapSource CreatePlaceholderBitmap()
    {
        const int width = 320;
        const int height = 180;

        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var background = new LinearGradientBrush(
                Color.FromRgb(8, 10, 12),
                Color.FromRgb(24, 34, 46),
                new Point(0, 0),
                new Point(1, 1));

            context.DrawRectangle(background, null, new Rect(0, 0, width, height));

            var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(42, 148, 163, 184)), 1);
            for (var x = 0; x <= width; x += 32)
            {
                context.DrawLine(gridPen, new Point(x, 0), new Point(x, height));
            }

            for (var y = 0; y <= height; y += 30)
            {
                context.DrawLine(gridPen, new Point(0, y), new Point(width, y));
            }

            context.DrawEllipse(
                new SolidColorBrush(Color.FromArgb(120, 59, 130, 246)),
                null,
                new Point(width * 0.72, height * 0.35),
                42,
                42);

            context.DrawRectangle(
                new SolidColorBrush(Color.FromArgb(130, 34, 197, 94)),
                null,
                new Rect(28, 112, 168, 16));

            var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            context.DrawText(
                new FormattedText(
                    "PLACEHOLDER CAPTURE",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface("Segoe UI Semibold"),
                    18,
                    Brushes.White,
                    1.0),
                new Point(28, 34));

            context.DrawText(
                new FormattedText(
                    timestamp,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"),
                    14,
                    new SolidColorBrush(Color.FromRgb(170, 170, 170)),
                    1.0),
                new Point(28, 62));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}

public sealed class RecentImageItem
{
    private RecentImageItem(string path, ImageSource thumbnail, string fileName, string capturedAt, string lightId)
    {
        Path = path;
        Thumbnail = thumbnail;
        FileName = fileName;
        CapturedAt = capturedAt;
        LightId = lightId;
    }

    public string Path { get; }

    public ImageSource Thumbnail { get; }

    public string FileName { get; }

    public string CapturedAt { get; }

    public string LightId { get; }

    public static RecentImageItem FromPath(string path)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(path, UriKind.Absolute);
        bitmap.DecodePixelWidth = 260;
        bitmap.EndInit();
        bitmap.Freeze();

        var fileInfo = new FileInfo(path);
        return new RecentImageItem(
            path,
            bitmap,
            fileInfo.Name,
            fileInfo.LastWriteTime.ToString("HH:mm:ss"),
            ParseLightId(fileInfo.Name));
    }

    private static string ParseLightId(string fileName)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(fileName);
        var parts = name.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3)
        {
            return string.Join("_", parts.Skip(2));
        }

        if (parts.Length >= 1 && parts[^1].Equals("LIGHT", StringComparison.OrdinalIgnoreCase))
        {
            return "NO_LIGHT";
        }

        return parts.Length > 0 ? parts[^1] : "N/A";
    }
}
