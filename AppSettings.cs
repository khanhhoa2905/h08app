using System.IO;

namespace H08Multispectral;

public sealed class AppSettings
{
    public string LastUsername { get; set; } = string.Empty;

    public string CaptureFolderPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "CapturedImages");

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

    public string OcrProjectPath { get; set; } = string.Empty;

    public string OcrPythonPath { get; set; } = string.Empty;
}
