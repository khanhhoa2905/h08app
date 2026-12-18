using System.IO;

namespace H08Multispectral;

public sealed class AppSettings
{
    public static string GetDefaultCaptureFolder()
    {
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        var root = string.IsNullOrWhiteSpace(pictures) ? AppContext.BaseDirectory : pictures;
        return Path.Combine(root, "H08Multispectral");
    }

    public string LastUsername { get; set; } = string.Empty;

    public string CaptureFolderPath { get; set; } = GetDefaultCaptureFolder();

    public bool AutoCreateDateFolder { get; set; } = false;

    public bool IncludeLightIdInFilename { get; set; } = true;

    public bool IncludeTimestampInFilename { get; set; } = true;

    public string LastComPort { get; set; } = string.Empty;

    public int LastBaudRate { get; set; } = 115200;

    public string CameraComPort { get; set; } = string.Empty;

    public int CameraBaudRate { get; set; } = 9600;

    public bool AutoConnectCameraVisca { get; set; } = false;

    public string VideoDeviceId { get; set; } = string.Empty;

    public string VideoDeviceName { get; set; } = string.Empty;

    public string Theme { get; set; } = "Light";

    public string UiLanguage { get; set; } = "vi";

    public string CameraManualPath { get; set; } = string.Empty;

    public List<CaptureProfile> CaptureProfiles { get; set; } = new();

    public string LastCaptureProfileName { get; set; } = string.Empty;

    public bool AutoSyncIrFilter { get; set; } = true;

    public int LightAutoOffMinutes { get; set; } = 5;

    public bool AutoLoginOperator { get; set; } = false;

    public List<StoredUserAccount> Accounts { get; set; } = new();
}

public sealed class StoredUserAccount
{
    public string Username { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string Salt { get; set; } = string.Empty;
    public string Role { get; set; } = "Operator";
}
