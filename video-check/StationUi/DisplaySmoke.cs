using System.Collections;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using H08Multispectral;

internal static class DisplaySmokeEntry
{
    [STAThread]
    public static void Main()
    {
        var app = new DisplaySmokeApp();
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var document = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "AppResources.xaml"));
        var resources = new XElement(ns + "ResourceDictionary",
            new XAttribute(XNamespace.Xmlns + "x", "http://schemas.microsoft.com/winfx/2006/xaml"),
            document.Root!.Element(ns + "Application.Resources")!.Elements());
        app.Resources = (ResourceDictionary)XamlReader.Parse(resources.ToString());
        app.Run();
    }
}

internal sealed class DisplaySmokeApp : Application
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object? Field(object obj, string name) => obj.GetType().GetField(name, Private)!.GetValue(obj);
    private static void Set(object obj, string name, object value) => obj.GetType().GetField(name, Private)!.SetValue(obj, value);
    private static object? Call(object obj, string name, params object[] args) => obj.GetType().GetMethod(name, Private)!.Invoke(obj, args);
    private static T Control<T>(MainWindow window, string name) where T : class => (T)window.FindName(name);
    private static void Require(bool condition, string reason) { if (!condition) throw new Exception(reason); }

    protected override async void OnStartup(StartupEventArgs e)
    {
        var output = Path.Combine(AppContext.BaseDirectory, "verification");
        Directory.CreateDirectory(output);
        var report = new StringBuilder();
        MainWindow? primary = null;
        try
        {
            var monitors = (IEnumerable)typeof(MainWindow).Assembly.GetType("H08Multispectral.DisplayMonitor")!
                .GetMethod("GetAll")!.Invoke(null, null)!;
            Require(monitors.Cast<object>().Any(), "Native monitor enumeration failed.");
            report.AppendLine($"NATIVE_MONITORS={monitors.Cast<object>().Count()}");
            var settings = new SettingsService(Path.Combine(output, "settings"));
            settings.Current.CaptureProfiles.Clear();
            settings.Current.UiLanguage = "en";
            settings.Current.CaptureFolderPath = Path.Combine(output, "captures");
            primary = new MainWindow(settings, "Display verification");
            Require(settings.Current.UiLanguage == "en", "Operator interface did not preserve English preference.");
            Require(Control<Button>(primary, "CaptureVideoButton").Content?.ToString() == "Capture", "English capture label is missing.");
            MainWindow = primary;
            // Keep hardware untouched during the UI/session tests, including when
            // the user's production app is already connected to the camera.
            Set(primary, "_maintenanceMode", true);
            primary.Show();
            ((DispatcherTimer)Field(primary, "_deviceRetryTimer")!).Stop();
            Set(primary, "_maintenanceMode", false);
            Call(primary, "ApplyOperatorView");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(primary.WindowState == WindowState.Maximized, "Main display did not start fitted.");
            report.AppendLine("MAIN_DISPLAY_FITTED");

            var displays = (List<MainWindow>)Field(primary, "_displayWindows")!;
            var secondary = displays.FirstOrDefault();
            if (secondary is null)
            {
                secondary = new MainWindow(settings, "Display verification", primary) { Owner = primary };
                displays.Add(secondary);
                secondary.Show();
            }
            Require(ReferenceEquals(Field(primary, "_cameraController"), Field(secondary, "_cameraController")), "Camera service duplicated.");
            Require(ReferenceEquals(Field(primary, "_videoCapture"), Field(secondary, "_videoCapture")), "Video capture duplicated.");
            Require(ReferenceEquals(Field(primary, "_lightController"), Field(secondary, "_lightController")), "Light service duplicated.");
            Require(ReferenceEquals(Field(primary, "_recentCaptures"), Field(secondary, "_recentCaptures")), "Recent images are not shared.");
            report.AppendLine("ONE_HARDWARE_SESSION");
            Control<Button>(secondary, "SwitchLanguageButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(Control<Button>(primary, "CaptureVideoButton").Content?.ToString() == "Chụp ảnh" && Control<Button>(secondary, "CaptureVideoButton").Content?.ToString() == "Chụp ảnh", "Vietnamese selection did not synchronize from secondary.");
            Require(new SettingsService(Path.Combine(output, "settings")).Current.UiLanguage == "vi", "Vietnamese preference was not saved.");
            report.AppendLine("VIETNAMESE_FROM_SECONDARY_SAVED_AND_SHARED");
            Set(primary, "_isApplyingProfile", true);
            Set(secondary, "_isApplyingProfile", true);
            Control<Slider>(secondary, "ZoomSlider").Value = 25;
            Require(Control<Slider>(primary, "ZoomSlider").Value == 25, "Secondary slider did not update owner.");
            Control<Slider>(primary, "ZoomSlider").Value = 35;
            Call(primary, "SynchronizeDisplayWindows");
            Require(Control<Slider>(secondary, "ZoomSlider").Value == 35, "Owner slider did not update secondary.");
            Control<TextBox>(secondary, "ProfileNameTextBox").Text = "Shared profile";
            Require(Control<TextBox>(primary, "ProfileNameTextBox").Text == "Shared profile", "Secondary text edits were lost.");
            Control<ToggleButton>(secondary, "CameraSettingsTabButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Call(primary, "SynchronizeDisplayWindows");
            Require(Control<ScrollViewer>(primary, "CameraSettingsTabContent").Visibility == Visibility.Collapsed, "Secondary navigation interrupted the main display.");
            Require(Control<ScrollViewer>(secondary, "CameraSettingsTabContent").Visibility == Visibility.Visible, "Secondary tab did not open locally.");
            report.AppendLine("SHARED_PARAMETERS_INDEPENDENT_TABS");

            var frame = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgr24, null,
                new byte[] { 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255 }, 6);
            frame.Freeze();
            var video = (VideoCaptureService)Field(primary, "_videoCapture")!;
            Set(video, "_latestFrame", frame);
            Call(primary, "VideoTimer_Tick", primary, EventArgs.Empty);
            Require(ReferenceEquals(Control<Image>(secondary, "LiveVideoImage").Source, frame), "Live frame was not shared.");
            var capturesBefore = Directory.GetFiles(settings.Current.CaptureFolderPath, "*.png").Length;
            Control<Button>(secondary, "CaptureVideoButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var capturesAfter = Directory.GetFiles(settings.Current.CaptureFolderPath, "*.png").Length;
            Require(capturesAfter == capturesBefore + 1, "A secondary capture produced a missing or duplicate image.");
            report.AppendLine("SHARED_FRAME_AND_SINGLE_CAPTURE");
            var item = ((System.Collections.ObjectModel.ObservableCollection<RecentImageItem>)Field(primary, "_recentCaptures")!)[0];
            Call(primary, "OpenRecentCapture", item);
            Call(primary, "SynchronizeDisplayWindows");
            Require(Control<Grid>(primary, "ReviewTabContent").Visibility == Visibility.Visible, "Capture review did not open.");
            Require(Control<ScrollViewer>(secondary, "CameraSettingsTabContent").Visibility == Visibility.Visible, "Opening review interrupted the secondary display.");
            var reviewA = Control<ImageReviewControl>(primary, "ReviewImages");
            var reviewB = Control<ImageReviewControl>(secondary, "ReviewImages");
            reviewA.SetComparison(true);
            reviewA.SetZoom(2);
            Require(reviewA.IsComparing && reviewA.ZoomFactor == 2, "Image comparison / zoom failed.");
            Require(!reviewB.IsComparing && reviewB.ZoomFactor == 1, "Review state leaked between displays.");
            Require(Control<Button>(primary, "LastCaptureButton").Visibility == Visibility.Visible, "Capture feedback is missing.");
            primary.UpdateLayout();
            secondary.UpdateLayout();
            Require(Control<Button>(primary, "LastCaptureButton").Content is StackPanel && Control<Button>(secondary, "LastCaptureButton").Content is StackPanel, "A shared UI element was reparented between displays.");
            report.AppendLine("LOCAL_COMPARISON_ZOOM_AND_CAPTURE_FEEDBACK");
            Require(Control<Button>(primary, "CaptureVideoButton").Content?.ToString() == "Chụp ảnh", "Capture label is not localized.");
            var getMode = typeof(MainWindow).GetMethod("GetComboBoxText", BindingFlags.Static | BindingFlags.NonPublic)!;
            var mode = (string)getMode.Invoke(null, new object[] { Control<ComboBox>(primary, "ExposureModeComboBox") })!;
            Require(mode == "Full Auto", "Translation changed the camera protocol value.");
            var profiles = (System.Collections.ObjectModel.ObservableCollection<CaptureProfile>)Field(primary, "_captureProfiles")!;
            Require(profiles.Count >= 3 && profiles.All(profile => profile.IsTemplate), "Unconfigured templates were presented as validated profiles.");
            report.AppendLine("VIETNAMESE_LABELS_PROTOCOL_VALUES_AND_TEMPLATE_GUARD");
            Control<Button>(primary, "ApplyQuickProfileButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(Control<Grid>(primary, "GuideTabContent").Visibility == Visibility.Visible, "Template setup is not reachable.");
            Control<TextBox>(primary, "ProfileNameTextBox").Text = "Cấu hình đã thiết lập";
            Control<Button>(primary, "SaveProfileButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(profiles.Any(profile => profile.Name == "Cấu hình đã thiết lập" && !profile.IsTemplate), "Configured profile was not persisted.");
            Require(new SettingsService(Path.Combine(output, "settings")).Current.CaptureProfiles.Any(profile => profile.Name == "Cấu hình đã thiết lập" && !profile.IsTemplate), "Profile persistence lost setup status.");
            report.AppendLine("TEMPLATE_SETUP_AND_PROFILE_PERSISTENCE");
            var lightController = (LightController)Field(primary, "_lightController")!;
            typeof(LightController).GetProperty("LastCommand")!.SetValue(lightController, "LED,365,ON");
            Set(lightController, "_lightConfirmationPending", true);
            Call(lightController, "ObserveLightResponse", "OK,LED,870,OFF");
            Require(lightController.LightConfirmationPending, "A stale LED reply confirmed a different command.");
            Call(lightController, "ObserveLightResponse", "OK,LED,365,ON");
            Require(lightController.ConfirmedLightId == "365" && !lightController.LightConfirmationPending, "LED confirmation not applied.");
            typeof(LightController).GetProperty("LastCommand")!.SetValue(lightController, "LED,ALL,OFF");
            Call(lightController, "ObserveLightResponse", "OK,LED,ALL,OFF");
            Require(lightController.ConfirmedLightId is null && lightController.HasConfirmedLightState, "Confirmed all-off state was lost.");
            try { await (Task<CameraCommandResult>)Call(primary, "ToggleCameraFreezeAsync")!; }
            catch (InvalidOperationException) { }
            Require(!(bool)Field(primary, "_cameraFreezeEnabled")!, "Failed camera command changed the displayed freeze state.");
            report.AppendLine("DEVICE_CONFIRMATION_AND_FAILURE_FEEDBACK");

            foreach (var size in new[] { (800, 480), (1024, 600), (1280, 800), (1920, 1080) })
            {
                primary.WindowState = WindowState.Normal;
                primary.Width = size.Item1;
                primary.Height = size.Item2;
                Call(primary, "SelectTab", "Home");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                primary.UpdateLayout();
                var content = Control<Grid>(primary, "HomeTabContent");
                var preview = Control<Border>(primary, "LiveCameraPanel");
                var position = preview.TranslatePoint(new Point(), content);
                Require(position.X >= -1 && position.X + preview.ActualWidth <= content.ActualWidth + 1, $"Preview clipped at {size}.");
                var toolbar = Control<UniformGrid>(primary, "CameraToolbar");
                Require(toolbar.ActualWidth > 300 && toolbar.ActualHeight >= 48, $"Controls do not fit at {size}.");
                var off = Control<Button>(primary, "PinnedAllOffButton");
                var offPoint = off.TranslatePoint(new Point(), primary);
                Require(offPoint.Y + off.ActualHeight <= primary.ActualHeight + 1 && off.ActualHeight >= 48, $"Emergency light off is clipped at {size}.");
                var recent = Control<Border>(primary, "RecentCapturesPanel");
                Require((size.Item1 < 1150) == (recent.Visibility == Visibility.Collapsed), "Compact layout did not follow display width.");
                Call(primary, "SelectTab", "CameraSettings");
                primary.UpdateLayout();
                var cards = Control<Grid>(primary, "CameraSettingsGrid");
                foreach (var card in cards.Children.OfType<Border>().Where(card => card.Visibility == Visibility.Visible))
                {
                    var cardPosition = card.TranslatePoint(new Point(), cards);
                    Require(cardPosition.X + card.ActualWidth <= cards.ActualWidth + 1, $"Settings card clipped at {size}.");
                }
                Call(primary, "SelectTab", "Home");
                primary.UpdateLayout();
                var image = new RenderTargetBitmap((int)primary.ActualWidth, (int)primary.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(primary);
                using var stream = File.Create(Path.Combine(output, $"layout-{size.Item1}x{size.Item2}.png"));
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                encoder.Save(stream);
                if (size.Item1 == 1024)
                {
                    Call(primary, "SelectTab", "Review");
                    reviewA.SetZoom(1);
                    primary.UpdateLayout();
                    var comparison = new RenderTargetBitmap((int)primary.ActualWidth, (int)primary.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    comparison.Render(primary);
                    using var comparisonStream = File.Create(Path.Combine(output, "review-1024x600.png"));
                    var comparisonEncoder = new PngBitmapEncoder();
                    comparisonEncoder.Frames.Add(BitmapFrame.Create(comparison));
                    comparisonEncoder.Save(comparisonStream);
                    Call(primary, "SelectTab", "Home");
                }
                report.AppendLine($"LAYOUT_OK={size.Item1}x{size.Item2}");
            }
            reviewA.SetComparison(true);
            reviewA.SetZoom(2);
            var reviewedPath = reviewA.SelectedImagePath;
            Control<Button>(primary, "SwitchLanguageButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(Control<Button>(primary, "CaptureVideoButton").Content?.ToString() == "Capture" && Control<Button>(secondary, "CaptureVideoButton").Content?.ToString() == "Capture", "English selection did not synchronize from primary.");
            Require(new SettingsService(Path.Combine(output, "settings")).Current.UiLanguage == "en", "English preference was not saved.");
            Require(reviewA.IsComparing && reviewA.ZoomFactor == 2 && !reviewB.IsComparing, "Language change reset independent review state.");
            Require(reviewA.SelectedImagePath == reviewedPath && ((ToggleButton)Field(reviewA, "_compare")!).Content?.ToString() == "Compare two images" && ((ToggleButton)Field(reviewB, "_compare")!).Content?.ToString() == "Compare two images", "Review language or selected image was not preserved.");
            Require(profiles.Any(profile => profile.ToString() == "Cấu hình đã thiết lập" && !profile.IsTemplate), "Language change modified a user profile name.");
            Require((string)getMode.Invoke(null, new object[] { Control<ComboBox>(primary, "ExposureModeComboBox") })! == "Full Auto", "Language change modified camera command values.");
            report.AppendLine("ENGLISH_SAVED_SHARED_PRESERVES_REVIEW_AND_PROTOCOL");
            primary.Width = 800;
            primary.Height = 480;
            Call(primary, "SelectTab", "Home");
            primary.UpdateLayout();
            var englishImage = new RenderTargetBitmap((int)primary.ActualWidth, (int)primary.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            englishImage.Render(primary);
            using (var englishStream = File.Create(Path.Combine(output, "english-800x480.png")))
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(englishImage));
                encoder.Save(englishStream);
            }
            secondary.Close();
            Require(ReferenceEquals(video.LatestFrame, frame), "Closing a secondary display stopped the shared video.");
            report.AppendLine("SECONDARY_CLOSE_PRESERVES_SESSION");
            File.WriteAllText(Path.Combine(output, "display-result.txt"), report.ToString());
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(output, "display-error.txt"), report + "\n" + error);
        }
        finally { primary?.Close(); }
    }
}
