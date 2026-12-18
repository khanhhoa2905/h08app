using System.IO;
using System.Text.Json;

namespace H08Multispectral;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public SettingsService(string? settingsDirectory = null)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        SettingsDirectory = settingsDirectory ?? Path.Combine(appData, "H08Multispectral");
        SettingsPath = Path.Combine(SettingsDirectory, "appsettings.json");
        Current = Load();
    }

    public AppSettings Current { get; private set; }

    public string SettingsDirectory { get; }

    public string SettingsPath { get; }

    public AppSettings Load()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);

            if (!File.Exists(SettingsPath))
            {
                var defaults = CreateDefaultSettings();
                Save(defaults);
                return defaults;
            }

            var json = File.ReadAllText(SettingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            return Normalize(settings ?? CreateDefaultSettings());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return CreateDefaultSettings();
        }
    }

    public void Save()
    {
        Save(Current);
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(SettingsDirectory);
        Current = Normalize(settings);

        var json = JsonSerializer.Serialize(Current, JsonOptions);
        File.WriteAllText(SettingsPath, json);
    }

    private static AppSettings CreateDefaultSettings()
    {
        return new AppSettings
        {
            CaptureFolderPath = AppSettings.GetDefaultCaptureFolder(),
            IncludeTimestampInFilename = true,
            IncludeLightIdInFilename = true,
            AutoCreateDateFolder = false,
            LastBaudRate = 115200,
            CameraBaudRate = 9600,
            AutoConnectCameraVisca = false,
            Theme = "Light",
            UiLanguage = "vi",
            AutoSyncIrFilter = true,
            LightAutoOffMinutes = 5,
            AutoLoginOperator = false,
            CameraManualPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "FCB-ER8530-ER8550_TM_D201100141.pdf")
        };
    }

    private static AppSettings Normalize(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.CaptureFolderPath))
        {
            settings.CaptureFolderPath = AppSettings.GetDefaultCaptureFolder();
        }
        else if (settings.CaptureFolderPath.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
        {
            // Migrate legacy build-directory capture path to safe Pictures\H08Multispectral when empty.
            var hasExistingPngs = Directory.Exists(settings.CaptureFolderPath)
                && Directory.EnumerateFiles(settings.CaptureFolderPath, "*.png", SearchOption.AllDirectories).Any();
            if (!hasExistingPngs)
            {
                settings.CaptureFolderPath = AppSettings.GetDefaultCaptureFolder();
            }
        }

        if (settings.LastBaudRate <= 0)
        {
            settings.LastBaudRate = 115200;
        }

        if (settings.CameraBaudRate <= 0)
        {
            settings.CameraBaudRate = 9600;
        }

        settings.UiLanguage = string.Equals(settings.UiLanguage, "en", StringComparison.OrdinalIgnoreCase)
            ? "en"
            : "vi";
        if (string.IsNullOrWhiteSpace(settings.CameraManualPath))
        {
            settings.CameraManualPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "FCB-ER8530-ER8550_TM_D201100141.pdf");
        }

        settings.CaptureProfiles ??= new List<CaptureProfile>();
        settings.CaptureProfiles = settings.CaptureProfiles
            .Where(profile => !string.IsNullOrWhiteSpace(profile.Name))
            .GroupBy(profile => profile.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();

        return settings;
    }
}
