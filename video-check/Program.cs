using H08Multispectral;
using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;

if (args.Contains("--visca"))
{
    using var camera = new CameraViscaController();
    camera.TrafficObserved += (_, traffic) => Console.WriteLine($"{traffic.Direction} {traffic.Command}: {traffic.Payload}");
    camera.Connect("COM14", 9600);
    try
    {
        var power = await camera.PowerInquiryAsync().WaitAsync(TimeSpan.FromSeconds(4));
        Console.WriteLine($"POWER={CameraViscaController.ParseOnOff(power)}");
        var zoom = await camera.ZoomPositionInquiryAsync().WaitAsync(TimeSpan.FromSeconds(4));
        Console.WriteLine($"ZOOM={CameraViscaController.DecodeNibbles(zoom, 2, 4):X4}");
        var focus = await camera.FocusPositionInquiryAsync().WaitAsync(TimeSpan.FromSeconds(4));
        Console.WriteLine($"FOCUS={CameraViscaController.DecodeNibbles(focus, 2, 4):X4}");
        return 0;
    }
    catch (Exception error)
    {
        Console.WriteLine($"VISCA_FAILED: {error.Message}");
        return 4;
    }
}

var devices = VideoDeviceCatalog.GetDevices();
foreach (var device in devices)
    Console.WriteLine($"DEVICE {device.Index}: {device.Name}");
var selected = devices.FirstOrDefault(device => device.Name.Contains("HDMI", StringComparison.OrdinalIgnoreCase)
    || device.Name.Contains("capture", StringComparison.OrdinalIgnoreCase)
    || device.Name.Contains("USB Video", StringComparison.OrdinalIgnoreCase)
    || device.Name.Contains("UGREEN", StringComparison.OrdinalIgnoreCase));
if (selected is null)
{
    Console.WriteLine("NO_HDMI_DEVICE: enumeration completed; physical HDMI capture could not be tested.");
    return 2;
}
var service = new VideoCaptureService();
for (var cycle = 0; cycle < 2; cycle++)
{
    service.Start(selected.Index);
    var deadline = Stopwatch.StartNew();
    BitmapSource? frame = null;
    while (deadline.Elapsed < TimeSpan.FromSeconds(20) && service.Error is null)
    {
        frame = service.LatestFrame;
        if (frame is not null) break;
        await Task.Delay(100);
    }
    if (frame is not null)
    {
        await Task.Delay(1500); // Verify a sustained stream after startup negotiation.
        frame = service.LatestFrame;
    }
    var error = service.Error;
    if (frame is not null)
    {
        Console.WriteLine($"FRAME cycle={cycle + 1} {frame.PixelWidth}x{frame.PixelHeight} frozen={frame.IsFrozen}");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(frame));
        using var memory = new MemoryStream();
        encoder.Save(memory);
        Console.WriteLine($"PNG bytes={memory.Length}");
        if (cycle == 0)
        {
            var settings = new SettingsService();
            settings.Current.CaptureFolderPath = Path.Combine(AppContext.BaseDirectory, "captures");
            settings.Current.IncludeLightIdInFilename = true;
            settings.Current.IncludeTimestampInFilename = false;
            settings.Current.AutoCreateDateFolder = false;
            var manager = new ImageManager(settings);
            var first = manager.SaveImage(frame, "VIDEO_SMOKE");
            var second = manager.SaveImage(frame, "VIDEO_SMOKE");
            if (first == second) throw new Exception("A capture overwrote the previous image.");
            using var saved = File.OpenRead(second);
            var decoded = BitmapDecoder.Create(saved, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            if (decoded.PixelWidth != frame.PixelWidth || decoded.PixelHeight != frame.PixelHeight)
                throw new Exception("Saved image dimensions differ from the live frame.");
            if (manager.GetRecentImages().Count < 2) throw new Exception("Captures missing from recent images.");
            Console.WriteLine("SAVE_OK: PNG decode, dimensions, recent images and distinct filenames verified.");
        }
    }
    else Console.WriteLine($"NO_FRAME: {error ?? "Timed out"}");
    await service.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
    if (service.IsRunning || service.LatestFrame is not null) throw new Exception("Stop did not clear capture state.");
    Console.WriteLine("STOP_OK");
    if (frame is null) return 3;
}
return 0;
