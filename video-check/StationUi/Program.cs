using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using H08Multispectral;
using System.Xml.Linq;
using System.Windows.Markup;

internal static class Program
{
    [STAThread]
    public static void Main()
    {
        try
        {
            var app = new SmokeApp();
            XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            var source = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "AppResources.xaml"));
            var resources = new XElement(ns + "ResourceDictionary",
                new XAttribute(XNamespace.Xmlns + "x", "http://schemas.microsoft.com/winfx/2006/xaml"),
                source.Root!.Element(ns + "Application.Resources")!.Elements());
            app.Resources = (ResourceDictionary)XamlReader.Parse(resources.ToString());
            app.Run();
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "startup-error.txt"), error.ToString());
        }
    }
}

internal sealed class SmokeApp : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        var output = Path.Combine(AppContext.BaseDirectory, "verification");
        Directory.CreateDirectory(output);
        try
        {
            var settings = new SettingsService(Path.Combine(output, "settings"));
            var saved = new SettingsService();
            settings.Current.CameraComPort = saved.Current.CameraComPort;
            settings.Current.CameraBaudRate = saved.Current.CameraBaudRate;
            settings.Current.VideoDeviceId = saved.Current.VideoDeviceId;
            settings.Current.VideoDeviceName = saved.Current.VideoDeviceName;
            settings.Current.CaptureFolderPath = Path.Combine(output, "captures");
            // Deliberately keep the historical duplicate port: startup must reserve
            // it for the camera and never send light commands there.
            settings.Current.LastComPort = saved.Current.CameraComPort;
            settings.Current.LastBaudRate = 9600;
            var window = new H08Multispectral.MainWindow(settings, "UI verification");
            MainWindow = window;
            window.Show();
            await Task.Delay(6000);
            var hidden = new[] { "LightConnectionCard", "SystemInfoCard", "VideoDeviceSettings",
                "HomeCameraConnectionPanel", "CameraConnectionCard", "CameraGeneralCard",
                "DiagnosticsCard", "CommandLogCard", "LastCommandPanel", "CameraOverlayBadge" };
            foreach (var name in hidden)
                if (((UIElement)window.FindName(name)).Visibility != Visibility.Collapsed)
                    throw new Exception($"Technical UI is visible: {name}");
            if (window.WindowStyle != WindowStyle.None) throw new Exception("Native title bar is still shown.");
            if (((Border)window.FindName("ZoomSettingsCard")).Visibility != Visibility.Visible
                || ((RowDefinition)window.FindName("CameraGeneralRow")).Height == new GridLength(0))
                throw new Exception("Zoom settings were hidden with the connection row.");
            var camera = (CameraController)typeof(H08Multispectral.MainWindow).GetField("_cameraController", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var video = (VideoCaptureService)typeof(H08Multispectral.MainWindow).GetField("_videoCapture", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var ready = (bool)typeof(H08Multispectral.MainWindow).GetField("_cameraReady", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            if (!ready || video.LatestFrame is null) throw new Exception($"Automatic hardware startup failed. CameraReady={ready}; video={video.Error ?? "no frame"}");
            var report = $"HIDDEN_UI_OK\nTITLE_BAR_REMOVED\nZOOM_VISIBLE\nCAMERA_READY={ready}\nCAMERA={camera.PortName}@{camera.BaudRate}\nVIDEO={(video.LatestFrame is { } frame ? $"{frame.PixelWidth}x{frame.PixelHeight}" : "unavailable")}\n";
            File.WriteAllText(Path.Combine(output, "result.txt"), report);
            window.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            using var stream = File.Create(Path.Combine(output, "operator.png"));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(stream);
            window.Close();
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(output, "error.txt"), error.ToString());
        }
    }
}
