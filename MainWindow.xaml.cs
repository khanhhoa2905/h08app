using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace H08Multispectral;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private const int CaptureSlotCount = 10;

    private readonly ObservableCollection<RecentImageItem> _recentCaptures = new();
    private readonly ObservableCollection<RecentImageItem> _editorImages = new();
    private readonly ObservableCollection<CommandLogEntry> _commandLog = new();
    private readonly ObservableCollection<DiagnosticItem> _diagnosticItems = new();
    private readonly ObservableCollection<CaptureProfile> _captureProfiles = new();
    private readonly ObservableCollection<LightChannel> _lightChannels = new()
    {
        new("365", "365 nm", "365", "DIRECT", "#6D28D9", "365", "Direct"),
        new("373", "373 nm", "373", "DIRECT", "#7C3AED", "373", "Direct"),
        new("385", "385 nm", "385", "DIRECT", "#8B5CF6", "385", "Direct"),
        new("400", "400 nm", "400", "DIRECT", "#A855F7", "400", "Direct"),
        new("450", "450 nm", "450", "DIRECT", "#2563EB", "450", "Direct"),
        new("470", "470 nm", "470", "DIRECT", "#0EA5E9", "470", "Direct"),
        new("505", "505 nm", "505", "DIRECT", "#06B6D4", "505", "Direct"),
        new("530", "530 nm", "530", "DIRECT", "#22C55E", "530", "Direct"),
        new("590", "590 nm", "590", "DIRECT", "#F59E0B", "590", "Direct"),
        new("700", "700 nm", "700", "DIRECT", "#DC2626", "700", "Direct"),
        new("870", "870 nm", "870", "DIRECT", "#BE123C", "870", "Direct"),
        new("950", "950 nm", "950", "DIRECT", "#7F1D1D", "950", "Direct"),
        new("WHITE_DIRECT", "Ánh sáng trắng hướng thẳng", "W", "DIRECT", "#FFFFFF", "W", "Direct"),
        new("870_LEFT", "870 nm xiên trái", "870L", "LEFT OBLIQUE", "#BE123C", "870L", "Left"),
        new("WHITE_LEFT", "Trắng xiên trái", "WL", "LEFT OBLIQUE", "#FFFFFF", "WL", "Left"),
        new("870_RIGHT", "870 nm xiên phải", "870R", "RIGHT OBLIQUE", "#BE123C", "870R", "Right"),
        new("WHITE_RIGHT", "Trắng xiên phải", "WR", "RIGHT OBLIQUE", "#FFFFFF", "WR", "Right"),
        new("870_BACK", "870 nm chiếu ngược", "870B", "BACKLIGHT", "#BE123C", "870B", "Back"),
        new("WHITE_BACK", "Trắng chiếu ngược", "WB", "BACKLIGHT", "#FFFFFF", "WB", "Back"),
        new("WHITE_COAXIAL", "Trắng đồng trục", "WC", "COAXIAL", "#FFFFFF", "WC", "Coaxial")
    };
    private readonly List<ToggleButton> _lightButtons = new();
    private readonly SettingsService _settingsService;
    private readonly LightController _lightController;
    private readonly MotorController _motorController;
    private readonly CameraController _cameraController;
    private readonly ImageManager _imageManager;
    private readonly ImageEditorService _imageEditorService = new();
    private readonly string _currentUser;

#nullable disable
    private LightChannel selectedLight = null;
    private LightChannel activeLight = null;
#nullable restore
    private bool motorIsOn = false;
    private BitmapSource? _inlineOriginalImage;
    private BitmapSource? _inlineBaseImage;
    private BitmapSource? _inlineEditedImage;
    private string? _inlineEditorImagePath;
    private double _inlineEditorZoom = 1.0;
    private bool _isUpdatingInlineEditorSliders;
    private readonly DispatcherTimer _homeZoomDebounceTimer = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private readonly DispatcherTimer _cameraSettingDebounceTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private int _pendingHomeZoomValue;
    private string? _pendingCameraSettingCommand;
    private object? _pendingCameraSettingValue;
    private bool _cameraFreezeEnabled;
    private bool _cameraIcrEnabled;
    private int _cameraDefogIndex;
    private bool _cameraCommandInProgress;
    private bool _isApplyingProfile;
    private bool _isUpdatingLanguage;
    private readonly VideoCaptureService _videoCapture;
    private readonly DispatcherTimer _videoTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private long _lastVideoFrameSequence;
    private string? _lastVideoStatusKey;
    private bool _hadVideoFrame;
    private bool _videoTransition;
    private bool _closeAfterVideoStop;

    public MainWindow()
        : this(new SettingsService(), "admin")
    {
    }

    public MainWindow(SettingsService settingsService, string currentUser, MainWindow? controllerWindow = null)
    {
        _controllerWindow = controllerWindow;
        _settingsService = settingsService;
        UiText.Language = settingsService.Current.UiLanguage;
        _currentUser = currentUser;
        _lightController = controllerWindow?._lightController ?? new LightController();
        _cameraController = controllerWindow?._cameraController ?? new CameraController();
        _videoCapture = controllerWindow?._videoCapture ?? new VideoCaptureService();
        _imageManager = controllerWindow?._imageManager ?? new ImageManager(_settingsService);
        _motorController = controllerWindow?._motorController ?? new MotorController(_lightController);
        if (controllerWindow is not null)
        {
            _recentCaptures = controllerWindow._recentCaptures;
            _editorImages = controllerWindow._editorImages;
            _commandLog = controllerWindow._commandLog;
            _diagnosticItems = controllerWindow._diagnosticItems;
            _captureProfiles = controllerWindow._captureProfiles;
            _lightChannels = controllerWindow._lightChannels;
        }

        _synchronizingSharedUi = controllerWindow is not null;
        InitializeComponent();
        _synchronizingSharedUi = false;
        InitializeDisplaySupport();
        ApplyResponsiveWindowSize();
        _homeZoomDebounceTimer.Tick += HomeZoomDebounceTimer_Tick;
        _cameraSettingDebounceTimer.Tick += CameraSettingDebounceTimer_Tick;
        _videoTimer.Tick += VideoTimer_Tick;
        LoggedInUserText.Text = _currentUser;
        RecentCapturesList.ItemsSource = _recentCaptures;
        EditorImagesList.ItemsSource = _editorImages;
        CommandLogGrid.ItemsSource = _commandLog;
        DiagnosticsItemsControl.ItemsSource = _diagnosticItems;
        CaptureProfileComboBox.ItemsSource = _captureProfiles;
        ProfileLightComboBox.ItemsSource = _lightChannels;
        if (controllerWindow is null)
        {
            _lightController.TrafficObserved += CommunicationTrafficObserved;
            _cameraController.TrafficObserved += CommunicationTrafficObserved;
        }
        InitializeGuideUi();
        InitializeOperatorWorkspace();
        ApplyOperatorView();
    }

    private void ApplyResponsiveWindowSize()
    {
        var workArea = SystemParameters.WorkArea;
        Width = workArea.Width;
        Height = workArea.Height;
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveLayout(e.NewSize.Width, e.NewSize.Height);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_controllerWindow is not null)
        {
            InitializeBaudRates();
            InitializeCameraBaudRates();
            InitializeLightChips();
            LoadStorageSettingsIntoUi();
            StartDisplayWindows();
            return;
        }
        RefreshRecentCaptures();
        InitializeBaudRates();
        InitializeCameraBaudRates();
        InitializeLightChips();
        RefreshSerialPorts();
        RefreshCameraPorts();
        SetCameraStatus("Disconnected", BrushFromResource("BorderBrushDark"));
        RefreshCameraViscaStatusPanel();
        RefreshLightUI();
        RefreshMotorUI();
        LoadStorageSettingsIntoUi();
        RefreshEditorImages();
        SelectTab("Home");
        SetLastCommand("None");
        ClearLastError();
        RefreshVideoDevices();
        StartAutomaticDevices();
        StartDisplayWindows();
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_controllerWindow is not null)
        {
            OcrAnalysisPanel.CancelActiveRun();
            IpiAnalysisPanel.CancelActiveRun();
            ReviewImages.Release();
            _deviceCancellation.Dispose();
            return;
        }
        if (!_closeAfterVideoStop)
        {
            e.Cancel = true;
            if (_isClosing) return;
            _isClosing = true;
            _videoTransition = true;
            try
            {
                _sharedUiTimer.Stop();
                _displayChangeTimer.Stop();
                _deviceRetryTimer.Stop();
                _videoTimer.Stop();
                OcrAnalysisPanel.CancelActiveRun();
                IpiAnalysisPanel.CancelActiveRun();
                foreach (var display in _displayWindows.ToArray())
                {
                    try { display.Close(); } catch { }
                }
                try { _deviceCancellation.Cancel(); } catch { }
                try { await Task.WhenAny(_deviceTask, Task.Delay(1200)); } catch { }
                try { await Task.WhenAny(_videoCapture.StopAsync(), Task.Delay(1200)); } catch { }
            }
            finally
            {
                _closeAfterVideoStop = true;
                _ = Dispatcher.BeginInvoke(() =>
                {
                    try { Close(); } catch { }
                    Application.Current?.Shutdown();
                });
            }
            return;
        }
        try { CloseSerialPort(); } catch { }
        try { ReviewImages.Release(); } catch { }
        try { _cameraController.Dispose(); } catch { }
    }

    private void RefreshVideoDevices(bool automatic = false)
    {
        try
        {
            var previousId = (VideoDeviceComboBox.SelectedItem as VideoDevice)?.Id
                ?? _settingsService.Current.VideoDeviceId;
            var devices = VideoDeviceCatalog.GetDevices();
            VideoDeviceComboBox.ItemsSource = devices;
            VideoDeviceComboBox.SelectedItem = devices.FirstOrDefault(device => device.Id == previousId)
                ?? devices.FirstOrDefault(device => !string.IsNullOrWhiteSpace(_settingsService.Current.VideoDeviceName)
                    && device.Name == _settingsService.Current.VideoDeviceName)
                ?? devices.FirstOrDefault(device => device.Name.Contains("HDMI", StringComparison.OrdinalIgnoreCase)
                    || device.Name.Contains("capture", StringComparison.OrdinalIgnoreCase)
                    || device.Name.Contains("USB Video", StringComparison.OrdinalIgnoreCase)
                    || device.Name.Contains("UGREEN", StringComparison.OrdinalIgnoreCase))
                ?? (automatic ? null : devices.FirstOrDefault());
            ToggleVideoButton.IsEnabled = devices.Count > 0;
            VideoStatusText.Text = devices.Count == 0
                ? T("Không tìm thấy thiết bị video. Cắm lại capture HDMI–USB rồi nhấn Làm mới.", "No video devices found. Reconnect the HDMI–USB capture device and refresh.")
                : T("Chọn thiết bị capture HDMI–USB rồi nhấn Mở video. Đóng Windows Camera/OBS trước khi mở.", "Select the HDMI–USB capture device and open video. Close Windows Camera/OBS first.");
        }
        catch (Exception ex)
        {
            VideoStatusText.Text = $"{T("Không liệt kê được camera", "Cannot list cameras")}: {ex.Message}";
        }
    }

    private void RefreshVideoButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(RefreshVideoButton_Click), sender, e)) return;
        RefreshVideoDevices();
    }

    private async void SwitchCameraButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(SwitchCameraButton_Click), sender, e)) return;
        if (_videoTransition) return;
        _videoTransition = true;
        if (SwitchCameraButton is not null) SwitchCameraButton.IsEnabled = false;
        ToggleVideoButton.IsEnabled = false;
        try
        {
            var devices = VideoDeviceCatalog.GetDevices().ToList();
            VideoDeviceComboBox.ItemsSource = devices;

            if (devices.Count == 0)
            {
                var noCamMsg = T("Không tìm thấy camera nào trên máy.", "No camera devices found.");
                VideoStatusText.Text = noCamMsg;
                SetStatusError(noCamMsg);
                ShowToast(noCamMsg);
                return;
            }

            var currentId = (VideoDeviceComboBox.SelectedItem as VideoDevice)?.Id
                ?? _settingsService.Current.VideoDeviceId;
            var currentIndex = devices.FindIndex(d => d.Id == currentId);

            VideoDevice target;
            if (devices.Count == 1)
            {
                target = devices[0];
                VideoDeviceComboBox.SelectedItem = target;
                if (_videoTimer.IsEnabled && _videoCapture.IsRunning)
                {
                    var onlyOne = T($"Chỉ có 1 camera: {target.Name}", $"Only 1 camera available: {target.Name}");
                    SetStatusInfo(onlyOne);
                    ShowToast(onlyOne);
                    return;
                }
            }
            else if (!_videoCapture.IsRunning && currentIndex >= 0)
            {
                // If video is currently stopped, start the next camera (or first if none selected).
                var nextIndex = (currentIndex + 1) % devices.Count;
                target = devices[nextIndex];
                VideoDeviceComboBox.SelectedItem = target;
            }
            else
            {
                var nextIndex = currentIndex >= 0 ? (currentIndex + 1) % devices.Count : 0;
                target = devices[nextIndex];
                VideoDeviceComboBox.SelectedItem = target;
            }

            _videoTimer.Stop();
            await _videoCapture.StopAsync();
            if (_isClosing) return;

            await StartSelectedVideoAsync();
            var idxDisplay = devices.FindIndex(d => d.Id == target.Id) + 1;
            var switchedMsg = T($"Camera [{idxDisplay}/{devices.Count}]: {target.Name}", $"Camera [{idxDisplay}/{devices.Count}]: {target.Name}");
            if (SwitchCameraButton is not null)
            {
                SwitchCameraButton.ToolTip = T(
                    $"Đang dùng [{idxDisplay}/{devices.Count}]: {target.Name} — Bấm để đổi camera",
                    $"Active [{idxDisplay}/{devices.Count}]: {target.Name} — Click to switch camera");
            }
            SetStatusSuccess(switchedMsg);
            ShowToast(switchedMsg);
        }
        catch (Exception ex)
        {
            _videoTimer.Stop();
            await _videoCapture.StopAsync();
            ResetVideoUi();
            VideoStatusText.Text = ex.Message;
            SetStatusError(ex.Message);
            ShowToast(ex.Message);
        }
        finally
        {
            _videoTransition = false;
            if (SwitchCameraButton is not null) SwitchCameraButton.IsEnabled = true;
            ToggleVideoButton.IsEnabled = VideoDeviceComboBox.SelectedItem is VideoDevice;
        }
    }

    private async void ToggleVideoButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(ToggleVideoButton_Click), sender, e)) return;
        if (_videoTransition) return;
        _videoTransition = true;
        ToggleVideoButton.IsEnabled = false;
        try
        {
            if (_videoTimer.IsEnabled)
            {
                _videoTimer.Stop();
                await _videoCapture.StopAsync();
                ResetVideoUi();
                VideoStatusText.Text = T("Đã dừng video.", "Video stopped.");
            }
            else if (VideoDeviceComboBox.SelectedItem is VideoDevice selected)
            {
                await StartSelectedVideoAsync();
            }
        }
        catch (Exception ex)
        {
            _videoTimer.Stop();
            await _videoCapture.StopAsync();
            ResetVideoUi();
            VideoStatusText.Text = ex.Message;
            SetStatusError(ex.Message);
        }
        finally
        {
            _videoTransition = false;
            ToggleVideoButton.IsEnabled = VideoDeviceComboBox.SelectedItem is VideoDevice;
        }
    }

    private async Task StartSelectedVideoAsync()
    {
        if (VideoDeviceComboBox.SelectedItem is not VideoDevice selected) return;
        var device = VideoDeviceCatalog.GetDevices().FirstOrDefault(item => item.Id == selected.Id)
            ?? throw new InvalidOperationException("Video device disconnected.");
        await _videoCapture.StopAsync();
        if (_isClosing) return;
        _videoCapture.Start(device.Index);
        VideoDeviceComboBox.IsEnabled = false;
        RefreshVideoButton.IsEnabled = false;
        ToggleVideoButton.Content = T("Dừng video", "Stop video");
        VideoStatusText.Text = T($"Đang mở {device.Name}…", $"Opening {device.Name}…");
        _videoTimer.Start();
        _settingsService.Current.VideoDeviceId = device.Id;
        _settingsService.Current.VideoDeviceName = device.Name;
        SaveDeviceSettings();
    }

    private void VideoTimer_Tick(object? sender, EventArgs e)
    {
        if (_videoCapture.Error is { } error)
        {
            _videoTimer.Stop();
            ResetVideoUi();
            VideoStatusText.Text = error;
            AddCommandLog("Video", "ERR", "PREVIEW", error);
            VideoPlaceholderTitle.Text = T("Chưa nhận được hình ảnh", "Video is unavailable");
            return;
        }
        var frameSequence = _videoCapture.FrameSequence;
        if (frameSequence == _lastVideoFrameSequence || _videoCapture.LatestFrame is not { } frame) return;
        _lastVideoFrameSequence = frameSequence;
        LiveVideoImage.Source = frame;

        if (!_hadVideoFrame)
        {
            _hadVideoFrame = true;
            VideoPlaceholder.Visibility = Visibility.Collapsed;
            CaptureVideoButton.IsEnabled = true;
            UpdateOperatorReadiness();
        }

        foreach (var display in _displayWindows.ToArray())
        {
            display.LiveVideoImage.Source = frame;
            if (display.VideoPlaceholder.Visibility != Visibility.Collapsed)
            {
                display.VideoPlaceholder.Visibility = Visibility.Collapsed;
                display.CaptureVideoButton.IsEnabled = true;
            }
        }

        var deviceName = (VideoDeviceComboBox.SelectedItem as VideoDevice)?.Name;
        var statusKey = $"{deviceName}|{frame.PixelWidth}x{frame.PixelHeight}";
        if (!string.Equals(statusKey, _lastVideoStatusKey, StringComparison.Ordinal))
        {
            _lastVideoStatusKey = statusKey;
            VideoStatusText.Text = T($"Đang nhận hình: {deviceName} • {frame.PixelWidth} × {frame.PixelHeight}",
                $"Live: {deviceName} • {frame.PixelWidth} × {frame.PixelHeight}");
        }
    }

    private void ResetVideoUi()
    {
        _lastVideoFrameSequence = 0;
        _lastVideoStatusKey = null;
        _hadVideoFrame = false;
        LiveVideoImage.Source = null;
        VideoPlaceholder.Visibility = Visibility.Visible;
        CaptureVideoButton.IsEnabled = false;
        VideoDeviceComboBox.IsEnabled = true;
        RefreshVideoButton.IsEnabled = true;
        ToggleVideoButton.Content = T("Mở video", "Open video");
    }

    private void RefreshRecentCaptures()
    {
        _recentCaptures.Clear();

        foreach (var image in _imageManager.GetRecentImages().Take(CaptureSlotCount))
        {
            _recentCaptures.Add(image);
        }

        NoCapturesText.Visibility = _recentCaptures.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshRecentCapturesButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(RefreshRecentCapturesButton_Click), sender, e)) return;
        RefreshRecentCaptures();
        RefreshEditorImages();
        SetStatusInfo("Recent captures refreshed.");
    }

    private void OpenCaptureFolderFromHomeButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(OpenCaptureFolderFromHomeButton_Click), sender, e)) return;
        try
        {
            Directory.CreateDirectory(_imageManager.CaptureDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = _imageManager.CaptureDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStatusError($"Open capture folder failed: {ex.Message}");
        }
    }

    private void InitializeBaudRates()
    {
        BaudRateComboBox.ItemsSource = new[] { 9600, 115200 };
        BaudRateComboBox.SelectedItem = new[] { 9600, 115200 }.Contains(_settingsService.Current.LastBaudRate)
            ? _settingsService.Current.LastBaudRate
            : 115200;
    }

    private void InitializeCameraBaudRates()
    {
        var baudRates = new[] { 9600, 19200, 38400, 57600, 115200 };
        CameraBaudRateComboBox.ItemsSource = baudRates;
        CameraBaudRateComboBox.SelectedItem = baudRates.Contains(_settingsService.Current.CameraBaudRate)
            ? _settingsService.Current.CameraBaudRate
            : 9600;
    }

    private void InitializeLightChips()
    {
        if (LightChipGrid.Children.Count > 0)
        {
            return;
        }

        var chipStyle = (Style)FindResource("LightChipStyle");
        var groupOrder = new[] { "DIRECT", "LEFT OBLIQUE", "RIGHT OBLIQUE", "BACKLIGHT", "COAXIAL" };
        var secondaryGroups = new UniformGrid
        {
            Columns = 2,
            Margin = new Thickness(-3, 5, -3, 0)
        };

        for (var groupIndex = 0; groupIndex < groupOrder.Length; groupIndex++)
        {
            var groupName = groupOrder[groupIndex];
            var groupLights = _lightChannels.Where(light => light.GroupName == groupName).ToList();
            if (groupLights.Count == 0)
            {
                continue;
            }

            var groupContent = new StackPanel();
            groupContent.Children.Add(new TextBlock
            {
                Text = groupName,
                Foreground = BrushFromResource("MutedTextBrush"),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(1, 0, 0, 4)
            });

            var groupPanel = new WrapPanel
            {
                Margin = new Thickness(-3, 0, -3, 0)
            };

            foreach (var light in groupLights)
            {
                var chip = new ToggleButton
                {
                    Content = CreateLightChipContent(light),
                    Tag = light,
                    ToolTip = light.DisplayName,
                    Style = chipStyle,
                    Width = GetLightChipWidth(light)
                };

                AutomationProperties.SetName(chip, $"Light channel {light.DisplayName}");
                AutomationProperties.SetHelpText(chip, "Select this channel. If another light is active, it is switched off first.");
                chip.Click += LightChip_Click;
                _lightButtons.Add(chip);
                groupPanel.Children.Add(chip);
            }

            groupContent.Children.Add(groupPanel);

            var groupCard = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(229, 234, 240)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(6),
                Margin = groupIndex == 0 ? new Thickness(0) : new Thickness(3),
                Child = groupContent
            };

            if (groupIndex == 0)
            {
                LightChipGrid.Children.Add(groupCard);
            }
            else
            {
                secondaryGroups.Children.Add(groupCard);
            }
        }

        if (secondaryGroups.Children.Count > 0)
        {
            LightChipGrid.Children.Add(secondaryGroups);
        }
    }

    private static StackPanel CreateLightChipContent(LightChannel light)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        content.Children.Add(new TextBlock
        {
            Text = light.Icon,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = light.Icon == light.ShortName ? new Thickness(0) : new Thickness(0, 0, 5, 0)
        });

        if (light.Icon != light.ShortName)
        {
            content.Children.Add(new TextBlock
            {
                Text = light.ShortName,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        return content;
    }

    private static double GetLightChipWidth(LightChannel light)
    {
        return light.ShapeType switch
        {
            "Left" or "Right" or "Back" => 62,
            "Coaxial" => 62,
            _ => light.ShortName.Length >= 4 ? 74 : 66
        };
    }

    private void RefreshPortsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(RefreshPortsButton_Click), sender, e)) return;
        RefreshSerialPorts();
    }

    private void RefreshCameraPortsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(RefreshCameraPortsButton_Click), sender, e)) return;
        RefreshCameraPorts();
    }

    private void RefreshSerialPorts()
    {
        var currentSelection = PortComboBox.SelectedItem as string;
        var ports = _lightController.GetAvailablePorts();

        if (ports.Length == 0)
        {
            PortComboBox.ItemsSource = new[] { "No COM ports" };
            PortComboBox.SelectedIndex = 0;
            SetSerialStatus("Disconnected", BrushFromResource("ErrorBrush"));
            return;
        }

        PortComboBox.ItemsSource = ports;
        PortComboBox.SelectedItem = ports.Contains(currentSelection)
            ? currentSelection
            : ports.Contains(_settingsService.Current.LastComPort)
                ? _settingsService.Current.LastComPort
                : ports[0];
        SetSerialStatus(
            IsSerialConnected ? $"Connected {PortComboBox.SelectedItem}" : "Disconnected",
            IsSerialConnected ? BrushFromResource("ActiveLightBrush") : BrushFromResource("ErrorBrush"));
    }

    private void RefreshCameraPorts()
    {
        var currentSelection = CameraPortComboBox.SelectedItem as string;
        var ports = _cameraController.GetAvailablePorts();

        if (ports.Length == 0)
        {
            CameraPortComboBox.ItemsSource = new[] { "No COM ports" };
            CameraPortComboBox.SelectedIndex = 0;
            RefreshCameraViscaStatusPanel();
            return;
        }

        CameraPortComboBox.ItemsSource = ports;
        CameraPortComboBox.SelectedItem = ports.Contains(currentSelection)
            ? currentSelection
            : ports.Contains(_settingsService.Current.CameraComPort)
                ? _settingsService.Current.CameraComPort
                : ports[0];
        RefreshCameraViscaStatusPanel();
    }

    private void ConnectCameraViscaButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(ConnectCameraViscaButton_Click), sender, e)) return;
        try
        {
            var result = ConnectCameraFromSettings();
            ApplyCameraResult(result);
            SetStatusSuccess(result.Status);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.IO.IOException)
        {
            SetStatusError($"Camera connect failed: {ex.Message}");
            RefreshCameraViscaStatusPanel();
        }
    }

    private void OpenCameraConnectionButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(OpenCameraConnectionButton_Click), sender, e)) return;
        SelectTab("CameraSettings");
        CameraPortComboBox.BringIntoView();
        CameraPortComboBox.Focus();
    }

    private CameraCommandResult ConnectCameraFromSettings()
    {
        var portName = CameraPortComboBox.SelectedItem as string;
        var baudRate = CameraBaudRateComboBox.SelectedItem is int selectedBaud ? selectedBaud : 9600;

        if (string.IsNullOrWhiteSpace(portName) || portName == "No COM ports")
        {
            throw new InvalidOperationException("No Camera COM port selected.");
        }

        if (_lightController.IsConnected && string.Equals(_lightController.PortName, portName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(T(
                $"COM_PORT_CONFLICT: {portName} đang được mở ở phần đèn. Nhấn Ngắt kết nối tại Kết nối đèn, sau đó kết nối Camera VISCA bằng cổng này.",
                $"COM_PORT_CONFLICT: {portName} is open for the light controller. Disconnect it in Light Controller, then connect Camera VISCA using this port."));
        }

        var result = _cameraController.ConnectCamera(portName, baudRate);
        _settingsService.Current.CameraComPort = portName;
        _settingsService.Current.CameraBaudRate = baudRate;
        _settingsService.Save();
        RefreshCameraViscaStatusPanel();
        return result;
    }

    private void DisconnectCameraViscaButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(DisconnectCameraViscaButton_Click), sender, e)) return;
        var result = _cameraController.DisconnectCamera();
        ApplyCameraResult(result);
        RefreshCameraViscaStatusPanel();
    }

    private void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(ConnectButton_Click), sender, e)) return;
        if (IsSerialConnected)
        {
            CloseSerialPort();
            SetConnectionToggle(false);
            SetSerialStatus("Disconnected", BrushFromResource("ErrorBrush"));
            SetLastCommand("SERIAL DISCONNECT");
            AddCommandLog("Controller", "INFO", "DISCONNECT", "Serial port closed");
            ClearLastError();
            return;
        }

        var portName = PortComboBox.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(portName) || portName == "No COM ports")
        {
            SetConnectionToggle(false);
            SetStatusError("No COM port selected");
            return;
        }

        var baudRate = BaudRateComboBox.SelectedItem is int selectedBaud ? selectedBaud : 115200;

        if (_cameraController.IsConnected && string.Equals(_cameraController.PortName, portName, StringComparison.OrdinalIgnoreCase))
        {
            SetConnectionToggle(false);
            SetStatusError(T(
                $"COM_PORT_CONFLICT: {portName} đang điều khiển camera VISCA. Chọn cổng Arduino khác cho đèn / motor.",
                $"COM_PORT_CONFLICT: {portName} is controlling the VISCA camera. Choose a different Arduino port for lights / motor."));
            return;
        }

        try
        {
            _lightController.Connect(portName, baudRate);

            _settingsService.Current.LastComPort = portName;
            _settingsService.Current.LastBaudRate = baudRate;
            _settingsService.Save();

            SetConnectionToggle(true);
            SetSerialStatus($"{portName} @ {baudRate}", BrushFromResource("ActiveLightBrush"));
            SetLastCommand($"SERIAL CONNECT {portName} {baudRate}");
            AddCommandLog("Controller", "INFO", "CONNECT", $"{portName} @ {baudRate}");
            SetStatusSuccess("Serial connected.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.IO.IOException)
        {
            CloseSerialPort();
            SetConnectionToggle(false);
            SetSerialStatus("Error", BrushFromResource("ErrorBrush"));
            SetStatusError($"Serial connect failed: {ex.Message}");
        }
    }

    private void CloseSerialPort()
    {
        Exception? closeError = null;

        if (IsSerialConnected)
        {
            try
            {
                _lightController.TurnOffAll();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException)
            {
                closeError = ex;
            }

            try
            {
                _motorController.MotorOff();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException)
            {
                closeError ??= ex;
            }
        }

        try
        {
            _lightController.Disconnect();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException)
        {
            closeError ??= ex;
        }
        finally
        {
            foreach (var light in _lightChannels)
            {
                light.IsOn = false;
                light.IsSelected = false;
            }

            activeLight = null;
            selectedLight = null;
            motorIsOn = false;
            RefreshLightUI();
            RefreshMotorUI();
        }

        if (closeError is not null)
        {
            SetStatusError($"Serial close failed: {closeError.Message}");
        }
    }

    private void LightChip_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(LightChip_Click), sender, e)) return;
        if (sender is ToggleButton { Tag: LightChannel light })
        {
            SelectLight(light);
        }
    }

    private void LightPowerToggle_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(LightPowerToggle_Click), sender, e)) return;
        ToggleSelectedOrActiveLight();
    }

    private void AllOffButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(AllOffButton_Click), sender, e)) return;
        AllOffLights();
    }

    private void SelectLight(LightChannel light)
    {
        if (activeLight != null && !ReferenceEquals(activeLight, light))
        {
            SwitchActiveLight(light);
            return;
        }

        if (activeLight != null && ReferenceEquals(activeLight, light))
        {
            RefreshLightUI();
            return;
        }

        selectedLight = light;
        SetLastCommand($"SELECT LIGHT {light.Id}");
        SetStatusSuccess($"Selected: {light.DisplayName}");
        RefreshLightUI();
    }

    private void SwitchActiveLight(LightChannel nextLight)
    {
        if (!IsSerialConnected || activeLight is null)
        {
            SetStatusError("Serial is not connected. Cannot switch light.");
            RefreshLightUI();
            return;
        }

        var previousLight = activeLight;
        try
        {
            // LightController enforces strict OFF-before-ON ordering for every caller.
            selectedLight = nextLight;
            _lightController.TurnOn(nextLight.Id);
            previousLight.IsOn = false;
            nextLight.IsOn = true;
            activeLight = nextLight;

            SetLastCommand(_lightController.LastCommand);
            SetStatusSuccess($"Switched light: {previousLight.ShortName} → {nextLight.ShortName}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or TimeoutException or System.IO.IOException)
        {
            var previousMayStillBeActive = string.Equals(
                _lightController.ActiveLightId,
                previousLight.Id,
                StringComparison.OrdinalIgnoreCase);
            previousLight.IsOn = previousMayStillBeActive;
            activeLight = previousMayStillBeActive ? previousLight : null;
            selectedLight = previousMayStillBeActive ? previousLight : nextLight;
            SetStatusError($"Could not switch from {previousLight.ShortName} to {nextLight.ShortName}: {ex.Message}");
        }

        RefreshLightUI();
    }

    private void ToggleSelectedOrActiveLight()
    {
        if (activeLight != null)
        {
            var lightToTurnOff = activeLight;
            try
            {
                _lightController.TurnOff(lightToTurnOff.Id);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or TimeoutException or System.IO.IOException)
            {
                SetStatusError(ex.Message);
                RefreshLightUI();
                return;
            }

            lightToTurnOff.IsOn = false;
            activeLight = null;
            selectedLight = null;
            SetLastCommand(_lightController.LastCommand);
            SetStatusSuccess($"Turned off: {lightToTurnOff.DisplayName}");
            RefreshLightUI();
            return;
        }

        if (selectedLight == null)
        {
            SetStatusWarning("Please select a light first.");
            RefreshLightUI();
            return;
        }

        if (!IsSerialConnected)
        {
            SetStatusError("Serial is not connected. Cannot turn on light.");
            RefreshLightUI();
            return;
        }

        try
        {
            _lightController.TurnOn(selectedLight.Id);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or TimeoutException or System.IO.IOException)
        {
            SetStatusError(ex.Message);
            RefreshLightUI();
            return;
        }

        // Khoa 1 den: chi cap nhat activeLight sau khi lenh ON gui thanh cong.
        // Neu gui that bai, UI khong duoc hien ON de tranh sai voi trang thai thiet bi that.
        activeLight = selectedLight;
        activeLight.IsOn = true;
        SetLastCommand(_lightController.LastCommand);
        SetStatusSuccess($"Turned on: {activeLight.DisplayName}");
        RefreshLightUI();
    }

    private void AllOffLights()
    {
        if (!IsSerialConnected)
        {
            SetStatusWarning(T("Bộ đèn chưa sẵn sàng. Ứng dụng đang tự tìm thiết bị.", "The light controller is not ready. The app is finding the device automatically."));
            return;
        }
        const string allOffCommand = "LED,ALL,OFF";
        var allOffSent = false;
        string? allOffError = null;

        try
        {
            _lightController.TurnOffAll();
            allOffSent = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or TimeoutException or System.IO.IOException)
        {
            allOffError = ex.Message;
        }

        if (!allOffSent && activeLight == null && selectedLight == null)
        {
            SetStatusError(allOffError ?? "ALL OFF failed.");
            RefreshLightUI();
            return;
        }

        if (!allOffSent && (activeLight != null || selectedLight != null))
        {
            var confirm = MessageBox.Show(
                $"{allOffError}\n\nReset the UI light state anyway?",
                "ALL OFF not confirmed",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes)
            {
                SetStatusError(allOffError ?? "ALL OFF failed.");
                RefreshLightUI();
                return;
            }
        }

        // ALL OFF la thao tac an toan: sau khi lenh thanh cong hoac nguoi dung xac nhan,
        // reset toan bo co IsOn/IsSelected de UI khong giu nham den dang bat.
        foreach (var light in _lightChannels)
        {
            light.IsOn = false;
            light.IsSelected = false;
        }

        activeLight = null;
        selectedLight = null;
        SetLastCommand(allOffSent ? _lightController.LastCommand : allOffCommand);
        if (allOffSent)
        {
            SetStatusSuccess("All lights off.");
        }
        else
        {
            SetStatusWarning("UI light state reset. ALL OFF command was not confirmed by serial.");
        }

        RefreshLightUI();
    }

    private void RefreshLightUI()
    {
        var activeBrush = BrushFromResource("ActiveLightBrush");
        var selectedBrush = BrushFromResource("SelectedLightBrush");
        var primaryTextBrush = BrushFromResource("PrimaryTextBrush");

        foreach (var chip in _lightButtons)
        {
            if (chip.Tag is not LightChannel light)
            {
                continue;
            }

            var isActive = _lightController.ConfirmedLightId == light.Id && !_lightController.LightConfirmationPending;
            var isSelected = ReferenceEquals(selectedLight, light);
            var isDimmedByOtherActiveLight = activeLight != null && !isActive;

            light.IsOn = isActive;
            light.IsSelected = isSelected;

            chip.IsChecked = isActive || isSelected;
            chip.IsEnabled = true;
            chip.Opacity = isDimmedByOtherActiveLight ? 0.68 : isActive || isSelected ? 1.0 : 0.92;
            chip.Background = CreateLightChipBackground(light, isActive);
            chip.BorderBrush = CreateLightChipBorder(light, isSelected, isActive);
            chip.BorderThickness = isActive ? new Thickness(3) : isSelected ? new Thickness(2) : new Thickness(1);
            chip.Foreground = CreateLightChipForeground(light);
            if (isActive)
            {
                chip.BorderBrush = activeBrush;
                chip.Foreground = IsWhiteLight(light) ? primaryTextBrush : Brushes.White;
            }
            else if (isSelected)
            {
                chip.BorderBrush = selectedBrush;
            }
        }

        var lightText = activeLight != null
            ? $"{activeLight.ShortName} ON"
            : selectedLight != null
                ? $"{selectedLight.ShortName} selected"
                : "None";

        SelectedLightText.Text = selectedLight?.DisplayName ?? UiText.Text("Chưa chọn");
        ActiveLightText.Text = IsSerialConnected && _lightController.HasConfirmedLightState && !_lightController.LightConfirmationPending
            ? _lightChannels.FirstOrDefault(light => light.Id == _lightController.ConfirmedLightId)?.DisplayName ?? UiText.Text("Chưa bật")
            : UiText.Text("Chưa xác nhận");
        CurrentLightTopText.Text = lightText;
        CurrentLightBottomText.Text = lightText;
        if (activeLight != null)
        {
            SetBadgeVisual(CurrentLightTopBadge, "#ECFDF5", "#BBF7D0");
            CurrentLightTopText.Foreground = BrushFromResource("ActiveLightBrush");
        }
        else if (selectedLight != null)
        {
            SetBadgeVisual(CurrentLightTopBadge, "#EEF2FF", "#C7D2FE");
            CurrentLightTopText.Foreground = BrushFromResource("SelectedLightBrush");
        }
        else
        {
            SetBadgeVisual(CurrentLightTopBadge, "#F8FAFC", "#D9E2EC");
            CurrentLightTopText.Foreground = primaryTextBrush;
        }
        LightPowerToggle.IsChecked = activeLight != null;
        LightPowerToggle.Content = UiText.Text(activeLight != null ? "Tắt đèn" : "Bật đèn đã chọn");
        LightPowerToggle.Foreground = activeLight != null ? Brushes.Black : primaryTextBrush;
        LightHintText.Text = UiText.Text(activeLight != null
            ? "Chọn kênh khác để chuyển sáng; app tắt kênh cũ trước."
            : "Chọn kênh sáng rồi nhấn Bật đèn đã chọn.");
        UpdateLightConfirmationText();

        if (IsLoaded)
        {
            UpdateFilenamePreview();
        }
    }

    private static Brush CreateLightChipBackground(LightChannel light, bool isActive)
    {
        var baseColor = ParseLightColor(light.ColorHex);
        var displayColor = IsWhiteLight(light)
            ? Colors.White
            : MixColors(baseColor, Colors.White, isActive ? 0.02 : 0.16);

        var brush = new SolidColorBrush(displayColor);
        brush.Freeze();
        return brush;
    }

    private static Brush CreateLightChipBorder(LightChannel light, bool isSelected, bool isActive)
    {
        if (isSelected || isActive)
        {
            return Brushes.Transparent;
        }

        if (IsWhiteLight(light))
        {
            return new SolidColorBrush(Color.FromRgb(203, 213, 225));
        }

        var baseColor = ParseLightColor(light.ColorHex);
        var border = MixColors(baseColor, Colors.Black, 0.12);
        var brush = new SolidColorBrush(border);
        brush.Freeze();
        return brush;
    }

    private static Brush CreateLightChipForeground(LightChannel light)
    {
        if (IsWhiteLight(light))
        {
            return new SolidColorBrush(Color.FromRgb(17, 24, 39));
        }

        var color = ParseLightColor(light.ColorHex);
        var luminance = 0.299 * color.R + 0.587 * color.G + 0.114 * color.B;
        return luminance > 150
            ? new SolidColorBrush(Color.FromRgb(17, 24, 39))
            : Brushes.White;
    }

    private static bool IsWhiteLight(LightChannel light)
    {
        return string.Equals(light.ColorHex, "#FFFFFF", StringComparison.OrdinalIgnoreCase);
    }

    private static Color ParseLightColor(string colorHex)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(colorHex);
        }
        catch (FormatException)
        {
            return Color.FromRgb(100, 116, 139);
        }
    }

    private static Color MixColors(Color first, Color second, double secondAmount)
    {
        var amount = Math.Clamp(secondAmount, 0, 1);
        return Color.FromRgb(
            (byte)Math.Round(first.R * (1 - amount) + second.R * amount),
            (byte)Math.Round(first.G * (1 - amount) + second.G * amount),
            (byte)Math.Round(first.B * (1 - amount) + second.B * amount));
    }

    private async void CameraCommandButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(CameraCommandButton_Click), sender, e)) return;
        if (sender is not Button button)
        {
            return;
        }

        if (button.Tag?.ToString() == "CAP")
        {
            CaptureImageFromToolbar();
            return;
        }

        if (_cameraCommandInProgress)
        {
            SetStatusWarning("A camera command is already in progress.");
            return;
        }

        try
        {
            SetCameraCommandBusy(true);
            var result = button.Tag?.ToString() switch
            {
                "REC" => await _cameraController.StartStopRecordAsync(),
                "AF" => await _cameraController.AutoFocusAsync(),
                "MF" => await _cameraController.ManualFocusAsync(),
                "FNEAR" => await _cameraController.FocusNearAsync(4),
                "FFAR" => await _cameraController.FocusFarAsync(4),
                "FRZ" => await ToggleCameraFreezeAsync(),
                "ICR" => await ToggleCameraIcrAsync(),
                "DFG" => await CycleCameraDefogAsync(),
                "WB" => await _cameraController.SetWhiteBalanceAutoAsync(),
                _ => new CameraCommandResult("CAMERA UNKNOWN", "Unknown camera command")
            };

            ApplyCameraResult(result);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or UnauthorizedAccessException or System.IO.IOException)
        {
            SetStatusError(ex.Message);
            RefreshCameraViscaStatusPanel();
        }
        finally
        {
            SetCameraCommandBusy(false);
        }
    }

    private async void CameraFocusButton_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ForwardDisplayAction(nameof(CameraFocusButton_PreviewMouseDown), sender, e)) return;
        if (sender is not Button button)
        {
            return;
        }

        e.Handled = true;

        try
        {
            var result = button.Tag?.ToString() == "FNEAR"
                ? await _cameraController.FocusNearAsync(4)
                : await _cameraController.FocusFarAsync(4);
            ApplyCameraResult(result);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or UnauthorizedAccessException or System.IO.IOException)
        {
            SetStatusError(ex.Message);
            RefreshCameraViscaStatusPanel();
        }
    }

    private async void CameraFocusButton_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (ForwardDisplayAction(nameof(CameraFocusButton_PreviewMouseUp), sender, e)) return;
        e.Handled = true;

        try
        {
            ApplyCameraResult(await _cameraController.FocusStopAsync());
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or UnauthorizedAccessException or System.IO.IOException)
        {
            SetStatusError(ex.Message);
            RefreshCameraViscaStatusPanel();
        }
    }

    private void CaptureImageFromToolbar()
    {
        try
        {
            var frame = _videoCapture.LatestFrame
                ?? throw new InvalidOperationException(T("Chưa có hình. Chọn nguồn HDMI–USB và mở video trước khi chụp.", "No frame available. Open an HDMI–USB video source before capturing."));
            var lightId = _lightController.LightConfirmationPending ? "CHUA_XAC_NHAN"
                : _lightController.HasConfirmedLightState ? _lightController.ConfirmedLightId
                : IsSerialConnected ? "CHUA_XAC_NHAN" : null;
            var sampleId = SampleIdTextBox?.Text?.Trim();
            var imagePath = _imageManager.SaveImage(frame, lightId, sampleId);
            _lastCapturedImagePath = imagePath;
            _lastCaptureThumbnail = frame;
            _imageManager.AddRecentImage(imagePath);
            RefreshRecentCaptures();
            RefreshEditorImages();
            RefreshCaptureFeedback();
            TriggerCaptureFlash();

            SetLastCommand("CAPTURE");
            SetStatusSuccess("Image captured successfully.");
            ShowToast(T($"Đã lưu ảnh: {Path.GetFileName(imagePath)}", $"Saved: {Path.GetFileName(imagePath)}"), showReviewAction: true);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStatusError($"Capture failed: {ex.Message}");
        }
    }

    private async Task<CameraCommandResult> ToggleCameraFreezeAsync()
    {
        var enabled = !_cameraFreezeEnabled;
        var result = await _cameraController.SetFreezeAsync(enabled);
        _cameraFreezeEnabled = enabled;
        UpdateOperatorReadiness();
        return result;
    }

    private async Task<CameraCommandResult> ToggleCameraIcrAsync()
    {
        var enabled = !_cameraIcrEnabled;
        var result = await _cameraController.SetICRAsync(enabled);
        _cameraIcrEnabled = enabled;
        return result;
    }

    private async Task<CameraCommandResult> CycleCameraDefogAsync()
    {
        var levels = new[] { "Off", "Low", "Middle", "High" };
        var index = (_cameraDefogIndex + 1) % levels.Length;
        var result = await _cameraController.SetDefogAsync(levels[index]);
        _cameraDefogIndex = index;
        return result;
    }

    private void ZoomMinusButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(ZoomMinusButton_Click), sender, e)) return;
        AdjustZoom(-5);
    }

    private void RecentCaptureCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ForwardDisplayAction(nameof(RecentCaptureCard_MouseLeftButtonUp), sender, e)) return;
        if (sender is not FrameworkElement { DataContext: RecentImageItem imageItem })
        {
            return;
        }

        OpenRecentCapture(imageItem);
    }

    private void RecentCaptureCard_KeyDown(object sender, KeyEventArgs e)
    {
        if (ForwardDisplayAction(nameof(RecentCaptureCard_KeyDown), sender, e)) return;
        if (e.Key is not (Key.Enter or Key.Space) ||
            sender is not FrameworkElement { DataContext: RecentImageItem imageItem })
        {
            return;
        }

        e.Handled = true;
        OpenRecentCapture(imageItem);
    }

    private void OpenRecentCapture(RecentImageItem imageItem)
    {

        if (!File.Exists(imageItem.Path))
        {
            SetStatusError("Image file not found.");
            RefreshRecentCaptures();
            return;
        }

        OpenReview(imageItem.Path);
    }

    private void ZoomPlusButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(ZoomPlusButton_Click), sender, e)) return;
        AdjustZoom(5);
    }

    private void AdjustZoom(int delta)
    {
        var nextValue = Math.Clamp((int)Math.Round(ZoomSlider.Value) + delta, 0, 100);
        if ((int)Math.Round(ZoomSlider.Value) == nextValue)
        {
            return;
        }

        ZoomSlider.Value = nextValue;
    }

    private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ForwardDisplayAction(nameof(ZoomSlider_ValueChanged), sender, e)) return;
        if (ZoomValueText is null)
        {
            return;
        }

        var value = (int)Math.Round(e.NewValue);
        ZoomValueText.Text = $"{value}%";

        if (!IsLoaded || _isApplyingProfile)
        {
            return;
        }

        _pendingHomeZoomValue = value;
        _homeZoomDebounceTimer.Stop();
        _homeZoomDebounceTimer.Start();
    }

    private async void HomeZoomDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _homeZoomDebounceTimer.Stop();
        if (_cameraCommandInProgress) return;
        var zoom = _pendingHomeZoomValue;
        try
        {
            SetCameraCommandBusy(true);
            var result = await _cameraController.SetZoomPositionAsync(zoom);
            if (_pendingHomeZoomValue == zoom) SynchronizeZoomControls(zoom);
            ApplyCameraResult(result);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or UnauthorizedAccessException or System.IO.IOException)
        {
            SetStatusError(ex.Message);
            RefreshCameraViscaStatusPanel();
        }
        finally { SetCameraCommandBusy(false); }
    }

    private void ApplyCameraResult(CameraCommandResult result)
    {
        var cameraBrush = _cameraController.IsConnected
            ? BrushFromResource("ActiveLightBrush")
            : BrushFromResource("BorderBrushDark");
        SetCameraStatus(_cameraController.IsConnected ? "VISCA Connected" : "Disconnected", cameraBrush);
        CameraOverlayText.Text = result.Status;
        SetLastCommand(result.Command);
        if (result.Command.StartsWith("CAMERA CONNECT", StringComparison.OrdinalIgnoreCase) ||
            result.Command.StartsWith("CAMERA DISCONNECT", StringComparison.OrdinalIgnoreCase))
        {
            AddCommandLog("Camera", "INFO", result.Command, result.Status);
        }
        RefreshCameraViscaStatusPanel();
        SetStatusInfo(_maintenanceMode ? result.Status : CameraOperationFeedback(result));
    }

    private void MotorToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(MotorToggleButton_Click), sender, e)) return;
        if (!IsSerialConnected)
        {
            SetStatusError("Serial is not connected. Cannot control motor.");
            RefreshMotorUI();
            return;
        }

        try
        {
            if (!motorIsOn)
            {
                _motorController.MotorOn();
                motorIsOn = true;
                SetLastCommand(_motorController.LastCommand);
                SetStatusSuccess("Motor is ON");
            }
            else
            {
                _motorController.MotorOff();
                motorIsOn = false;
                SetLastCommand(_motorController.LastCommand);
                SetStatusSuccess("Motor is OFF");
            }

            RefreshMotorUI();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or TimeoutException or System.IO.IOException)
        {
            SetSerialStatus("Error", BrushFromResource("ErrorBrush"));
            SetStatusError(ex.Message);
            RefreshMotorUI();
        }
    }

    private void RefreshMotorUI()
    {
        var onBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
        var offBrush = new SolidColorBrush(Color.FromRgb(37, 99, 235));

        MotorStateText.Text = UiText.Text(motorIsOn ? "Đã yêu cầu bật" : "Đã tắt");
        MotorStateText.Foreground = motorIsOn ? BrushFromResource("WarningBrush") : BrushFromResource("MutedTextBrush");
        MotorToggleButton.Content = UiText.Text(motorIsOn ? "Tắt motor kính lọc" : "Bật motor kính lọc");
        MotorToggleButton.Background = motorIsOn ? onBrush : offBrush;
        MotorToggleButton.BorderBrush = motorIsOn ? onBrush : offBrush;
        MotorToggleButton.Foreground = Brushes.White;
    }

    private void TabButton_Click(object sender, RoutedEventArgs e)
    {
        if (_synchronizingSharedUi) return;
        if (sender is ToggleButton { Tag: string tabKey })
        {
            SelectTab(tabKey);
        }
    }

    private void SelectTab(string tabKey)
    {
        HomeTabButton.IsChecked = tabKey == "Home";
        CameraSettingsTabButton.IsChecked = tabKey == "CameraSettings";
        ImageStorageTabButton.IsChecked = tabKey == "ImageStorage";
        OcrTabButton.IsChecked = tabKey == "Ocr";
        IpiTabButton.IsChecked = tabKey == "Ipi";
        GuideTabButton.IsChecked = tabKey == "Guide";
        ReviewTabButton.IsChecked = tabKey == "Review";

        HomeTabContent.Visibility = tabKey == "Home" ? Visibility.Visible : Visibility.Collapsed;
        CameraSettingsTabContent.Visibility = tabKey == "CameraSettings" ? Visibility.Visible : Visibility.Collapsed;
        ImageStorageTabContent.Visibility = tabKey == "ImageStorage" ? Visibility.Visible : Visibility.Collapsed;
        OcrTabContent.Visibility = tabKey == "Ocr" ? Visibility.Visible : Visibility.Collapsed;
        IpiTabContent.Visibility = tabKey == "Ipi" ? Visibility.Visible : Visibility.Collapsed;
        GuideTabContent.Visibility = tabKey == "Guide" ? Visibility.Visible : Visibility.Collapsed;
        ReviewTabContent.Visibility = tabKey == "Review" ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void CameraSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(CameraSettingsButton_Click), sender, e)) return;
        if (sender is not FrameworkElement { Tag: string command })
        {
            return;
        }

        await ExecuteCameraSettingCommandAsync(command);
    }

    private async void CameraToggle_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(CameraToggle_Click), sender, e)) return;
        if (!IsLoaded || sender is not CheckBox { Tag: string command } checkBox)
        {
            return;
        }

        await ExecuteCameraSettingCommandAsync(command, checkBox.IsChecked == true);
    }

    private async void CameraComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(CameraComboBox_SelectionChanged), sender, e)) return;
        if (!IsLoaded || _isApplyingProfile || sender is not ComboBox { Tag: string command } comboBox)
        {
            return;
        }

        await ExecuteCameraSettingCommandAsync(command, GetComboBoxText(comboBox));
    }

    private void CameraSettingSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ForwardDisplayAction(nameof(CameraSettingSlider_ValueChanged), sender, e)) return;
        if (!IsLoaded || sender is not Slider { Tag: string command } slider)
        {
            return;
        }

        UpdateCameraSliderText(slider, e.NewValue);
        if (_isApplyingProfile)
        {
            return;
        }
        _pendingCameraSettingCommand = command;
        _pendingCameraSettingValue = e.NewValue;
        _cameraSettingDebounceTimer.Stop();
        _cameraSettingDebounceTimer.Start();
    }

    private async void CameraSettingDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _cameraSettingDebounceTimer.Stop();
        if (_pendingCameraSettingCommand is null)
        {
            return;
        }

        await ExecuteCameraSettingCommandAsync(_pendingCameraSettingCommand, _pendingCameraSettingValue);
    }

    private async Task ExecuteCameraSettingCommandAsync(string command, object? value = null)
    {
        if (!_maintenanceMode && !_cameraReady)
        {
            SetStatusWarning(T("Camera đang được chuẩn bị. Vui lòng chờ thiết bị sẵn sàng.", "The camera is being prepared. Please wait until it is ready."));
            return;
        }
        if (_cameraCommandInProgress)
        {
            SetStatusWarning("A camera command is already in progress.");
            return;
        }

        try
        {
            SetCameraCommandBusy(true);
            var result = command switch
            {
                "ConnectCamera" => ConnectCameraFromSettings(),
                "DisconnectCamera" => _cameraController.DisconnectCamera(),
                "PowerOn" => await _cameraController.PowerOnAsync(),
                "PowerOff" => await _cameraController.PowerOffAsync(),
                "InterfaceClear" => await _cameraController.InterfaceClearAsync(),
                "AddressSet" => await _cameraController.AddressSetAsync(),
                "SetCameraId" => await _cameraController.SetCameraIdAsync(ReadInt(CameraIdTextBox.Text, 1)),
                "Mute" => await _cameraController.SetMuteAsync(ReadBool(value)),
                "LensInitialize" => await _cameraController.LensInitializeAsync(),
                "CameraReset" => await _cameraController.CameraResetAsync(),
                "APR" => await _cameraController.SetAPRAsync(ReadBool(value)),
                "ReadTemperature" => await _cameraController.ReadTemperatureAsync(),
                "RefreshCameraStatus" => await _cameraController.RefreshCameraStatusAsync(),
                "ZoomPosition" => await _cameraController.SetZoomPositionAsync(ReadInt(value, 0)),
                "DigitalZoom" => await _cameraController.SetDigitalZoomAsync(ReadBool(value)),
                "DigitalZoomMode" => await _cameraController.SetDigitalZoomModeAsync(ReadString(value)),
                "SuperResolutionZoom" => await _cameraController.SetSuperResolutionZoomAsync(ReadBool(value)),
                "StableZoom" => await _cameraController.SetStableZoomAsync(ReadBool(value)),
                "ZoomSpeed" => await _cameraController.SetZoomSpeedAsync(ReadInt(value, 4)),
                "ZoomStop" => await _cameraController.ZoomStopAsync(),
                "ReadZoomPosition" => await _cameraController.ReadZoomPositionAsync(),
                "FocusMode" => await _cameraController.SetFocusModeAsync(ReadString(value)),
                "AFMode" => await _cameraController.SetAFModeAsync(ReadString(value)),
                "AFSensitivity" => await _cameraController.SetAFSensitivityAsync(ReadString(value)),
                "FocusPosition" => await _cameraController.SetFocusPositionAsync(ReadInt(value, 0)),
                "FocusNear" => await _cameraController.FocusNearAsync(4),
                "FocusFar" => await _cameraController.FocusFarAsync(4),
                "FocusStop" => await _cameraController.FocusStopAsync(),
                "OnePushFocus" => await _cameraController.OnePushFocusAsync(),
                "NearLimit" => await _cameraController.SetNearLimitAsync(ReadInt(value, 0)),
                "SetSpotFocus" => await _cameraController.SetSpotFocusAsync(ReadInt(SpotFocusXTextBox.Text, 8), ReadInt(SpotFocusYTextBox.Text, 8)),
                "ReadFocusPosition" => await _cameraController.ReadFocusPositionAsync(),
                "WhiteBalanceMode" => await _cameraController.SetWhiteBalanceModeAsync(ReadString(value)),
                "OnePushWhiteBalance" => await _cameraController.OnePushWhiteBalanceAsync(),
                "RGain" => await _cameraController.SetRGainAsync(ReadInt(value, 128)),
                "BGain" => await _cameraController.SetBGainAsync(ReadInt(value, 128)),
                "AEMode" => await _cameraController.SetAEModeAsync(ReadString(value)),
                "Shutter" => await _cameraController.SetShutterAsync(ReadString(value)),
                "Iris" => await _cameraController.SetIrisAsync(ReadString(value)),
                "Gain" => await _cameraController.SetGainAsync(ReadInt(value, 0)),
                "GainLimit" => await _cameraController.SetGainLimitAsync(ReadInt(value, 0)),
                "ExposureCompensation" => await _cameraController.SetExposureCompensationAsync(ReadDouble(value, 0)),
                "BacklightCompensation" => await _cameraController.SetBacklightCompensationAsync(ReadBool(value)),
                "SpotExposure" => await _cameraController.SetSpotExposureAsync(ReadBool(value)),
                "SlowAEResponse" => await _cameraController.SetSlowAEResponseAsync(ReadInt(value, 0)),
                "SlowShutter" => await _cameraController.SetSlowShutterAsync(ReadBool(value)),
                "MaxShutterLimit" => await _cameraController.SetMaxShutterLimitAsync(ReadString(value)),
                "MinShutterLimit" => await _cameraController.SetMinShutterLimitAsync(ReadString(value)),
                "BrightLevel" => await _cameraController.SetBrightLevelAsync(ReadInt(value, 50)),
                "HighResolutionMode" => await _cameraController.SetHighResolutionModeAsync(ReadBool(value)),
                "ApertureMode" => await _cameraController.SetApertureModeAsync(ReadString(value)),
                "ApertureLevel" => await _cameraController.SetApertureLevelAsync(ReadInt(value, 50)),
                "VisibilityEnhancer" => await _cameraController.SetVisibilityEnhancerAsync(ReadBool(value)),
                "Defog" => await _cameraController.SetDefogAsync(ReadString(value)),
                "HighlightCompensation" => await _cameraController.SetHighlightCompensationAsync(ReadBool(value)),
                "NoiseReduction" => await _cameraController.SetNoiseReductionAsync(ReadString(value)),
                "2DNoiseReduction" => await _cameraController.Set2DNoiseReductionAsync(ReadInt(value, 0)),
                "3DNoiseReduction" => await _cameraController.Set3DNoiseReductionAsync(ReadInt(value, 0)),
                "ChromaSuppress" => await _cameraController.SetChromaSuppressAsync(ReadString(value)),
                "HighSensitivityMode" => await _cameraController.SetHighSensitivityModeAsync(ReadBool(value)),
                "GammaMode" => await _cameraController.SetGammaModeAsync(ReadString(value)),
                "GammaOffset" => await _cameraController.SetGammaOffsetAsync(ReadInt(value, 0)),
                "CustomColorGain" => await _cameraController.SetCustomColorGainAsync(ReadInt(value, 100)),
                "CustomColorPhase" => await _cameraController.SetCustomColorPhaseAsync(ReadDouble(value, 0)),
                "BlackAndWhite" => await _cameraController.SetBlackAndWhiteAsync(ReadBool(value)),
                "ICR" => await _cameraController.SetICRAsync(ReadBool(value)),
                "AutoICR" => await _cameraController.SetAutoICRAsync(ReadBool(value)),
                "AutoICRThreshold" => await _cameraController.SetAutoICRThresholdAsync(ReadInt(value, 50)),
                "Freeze" => await _cameraController.SetFreezeAsync(ReadBool(value)),
                "EFlip" => await _cameraController.SetEFlipAsync(ReadBool(value)),
                "LRReverse" => await _cameraController.SetLRReverseAsync(ReadBool(value)),
                "ImageStabilizer" => await _cameraController.SetImageStabilizerAsync(ReadBool(value)),
                "SavePreset" => await _cameraController.SavePresetAsync(ReadInt(PresetNumberTextBox.Text, 1)),
                "RecallPreset" => await _cameraController.RecallPresetAsync(ReadInt(PresetNumberTextBox.Text, 1)),
                "SaveCustomPreset" => await _cameraController.SaveCustomPresetAsync(),
                "RecallCustomPreset" => await _cameraController.RecallCustomPresetAsync(),
                "WriteUserMemory" => await _cameraController.WriteUserMemoryAsync(UserMemoryTextBox.Text),
                "ReadUserMemory" => await _cameraController.ReadUserMemoryAsync(UserMemoryTextBox.Text),
                "CameraBaudRate" => await _cameraController.SetBaudRateAsync(ReadString(value)),
                "MonitoringMode" => await _cameraController.SetMonitoringModeAsync(ReadString(value)),
                "ZoomLimitWide" => await _cameraController.SetZoomLimitWideAsync(ReadInt(value, 0)),
                "ZoomLimitTele" => await _cameraController.SetZoomLimitTeleAsync(ReadInt(value, 100)),
                "DigitalZoomMax" => await _cameraController.SetDigitalZoomMaxAsync(ReadInt(value, 100)),
                "FocusOffset" => await _cameraController.SetFocusOffsetAsync(ReadInt(value, 0)),
                "ExtendedMode" => await _cameraController.SetExtendedModeAsync(ReadBool(value)),
                "SendRawViscaCommand" => await _cameraController.SendRawViscaCommandAsync(RawViscaTextBox.Text),
                _ when command.StartsWith("IRMode:", StringComparison.Ordinal) => await _cameraController.SetIRModeAsync(command[7..]),
                _ => new CameraCommandResult($"CAMERA {command}", $"{command} TODO")
            };

            if (command == "ZoomPosition") SynchronizeZoomControls(ReadInt(value, 0));
            if (command == "Freeze") _cameraFreezeEnabled = ReadBool(value);
            if (command == "ICR") _cameraIcrEnabled = ReadBool(value);
            ApplyCameraResult(result);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or TimeoutException or UnauthorizedAccessException or System.IO.IOException)
        {
            SetStatusError(ex.Message);
            RefreshCameraViscaStatusPanel();
        }
        finally
        {
            SetCameraCommandBusy(false);
        }
    }

    private void SetCameraCommandBusy(bool isBusy)
    {
        _cameraCommandInProgress = isBusy;
        CameraBusyProgress.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
        CameraSettingsTabContent.IsEnabled = !isBusy;
        CameraSettingsTabContent.Cursor = isBusy ? Cursors.Wait : null;
        UpdateOperatorAvailability();
    }

    private void LoadStorageSettingsIntoUi()
    {
        CaptureFolderTextBox.Text = _settingsService.Current.CaptureFolderPath;
        AutoCreateDateFolderCheckBox.IsChecked = _settingsService.Current.AutoCreateDateFolder;
        IncludeLightIdCheckBox.IsChecked = _settingsService.Current.IncludeLightIdInFilename;
        IncludeTimestampCheckBox.IsChecked = _settingsService.Current.IncludeTimestampInFilename;
        UpdateFilenamePreview();
    }

    private void StorageSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(StorageSetting_Changed), sender, e)) return;
        if (IsLoaded)
        {
            UpdateFilenamePreview();
        }
    }

    private void BrowseCaptureFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(BrowseCaptureFolderButton_Click), sender, e)) return;
        var dialog = new OpenFolderDialog
        {
            Title = "Select Capture Folder",
            InitialDirectory = Directory.Exists(CaptureFolderTextBox.Text)
                ? CaptureFolderTextBox.Text
                : _settingsService.Current.CaptureFolderPath
        };

        if (dialog.ShowDialog(InteractionDisplay) == true)
        {
            CaptureFolderTextBox.Text = dialog.FolderName;
            UpdateFilenamePreview();
        }
    }

    private void OpenCaptureFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(OpenCaptureFolderButton_Click), sender, e)) return;
        try
        {
            Directory.CreateDirectory(CaptureFolderTextBox.Text);
            Process.Start(new ProcessStartInfo
            {
                FileName = CaptureFolderTextBox.Text,
                UseShellExecute = true
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStatusError($"Open folder failed: {ex.Message}");
        }
    }

    private void SaveStorageSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(SaveStorageSettingsButton_Click), sender, e)) return;
        try
        {
            _settingsService.Current.CaptureFolderPath = CaptureFolderTextBox.Text;
            _settingsService.Current.AutoCreateDateFolder = AutoCreateDateFolderCheckBox.IsChecked == true;
            _settingsService.Current.IncludeLightIdInFilename = IncludeLightIdCheckBox.IsChecked == true;
            _settingsService.Current.IncludeTimestampInFilename = IncludeTimestampCheckBox.IsChecked == true;
            Directory.CreateDirectory(_settingsService.Current.CaptureFolderPath);
            _settingsService.Save();
            UpdateFilenamePreview();
            RefreshRecentCaptures();
            RefreshEditorImages();
            SetStatusSuccess("Storage settings saved.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SetStatusError($"Storage settings failed: {ex.Message}");
        }
    }

    private void UpdateFilenamePreview()
    {
        var parts = new List<string>();
        if (IncludeTimestampCheckBox.IsChecked == true)
        {
            parts.Add(DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        }

        if (IncludeLightIdCheckBox.IsChecked == true)
        {
            parts.Add(activeLight?.Id ?? "NO_LIGHT");
        }

        if (parts.Count == 0)
        {
            parts.Add("CAPTURE_yyyyMMdd_HHmmss");
        }

        var fileName = $"{string.Join("_", parts)}.png";
        FilenamePreviewText.Text = AutoCreateDateFolderCheckBox.IsChecked == true
            ? $"{DateTime.Now:yyyy-MM-dd}\\{fileName}"
            : fileName;
    }

    private void RefreshEditorImagesButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(RefreshEditorImagesButton_Click), sender, e)) return;
        RefreshEditorImages();
    }

    private void RefreshEditorImages()
    {
        _editorImages.Clear();
        foreach (var image in _imageManager.GetRecentImages())
        {
            _editorImages.Add(image);
        }
    }

    private void LoadSelectedEditorImageButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(LoadSelectedEditorImageButton_Click), sender, e)) return;
        if (EditorImagesList.SelectedItem is not RecentImageItem image)
        {
            SetStatusWarning("Please select an image first.");
            return;
        }

        LoadInlineEditorImage(image.Path);
    }

    private void BrowseEditorImageButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(BrowseEditorImageButton_Click), sender, e)) return;
        var dialog = new OpenFileDialog
        {
            Title = "Select Image",
            Filter = "Image Files (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog(InteractionDisplay) == true)
        {
            LoadInlineEditorImage(dialog.FileName);
        }
    }

    private void LoadInlineEditorImage(string path)
    {
        try
        {
            _inlineEditorImagePath = path;
            _inlineOriginalImage = _imageEditorService.LoadImage(path);
            _inlineBaseImage = _inlineOriginalImage;
            _inlineEditedImage = _inlineOriginalImage;
            ResetInlineEditorSliders();
            SetInlineEditorZoom(1.0);
            InlineEditorFileText.Text = Path.GetFileName(path);
            InlineEditorPlaceholderText.Visibility = Visibility.Collapsed;
            InlineEditorControlsPanel.IsEnabled = true;
            UpdateInlineEditorPreview();
            SetStatusSuccess("Image loaded.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStatusError($"Load image failed: {ex.Message}");
        }
    }

    private void InlineEditorCommandButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(InlineEditorCommandButton_Click), sender, e)) return;
        if (sender is not Button { Tag: string command })
        {
            return;
        }

        if (_inlineEditedImage is null && command != "Browse")
        {
            SetStatusWarning("Load an image first.");
            return;
        }

        try
        {
            switch (command)
            {
                case "ZoomOut":
                    SetInlineEditorZoom(_inlineEditorZoom - 0.1);
                    break;
                case "ZoomIn":
                    SetInlineEditorZoom(_inlineEditorZoom + 0.1);
                    break;
                case "Fit":
                case "ResetView":
                    SetInlineEditorZoom(1.0);
                    break;
                case "RotateLeft":
                    ApplyInlineTransform(image => _imageEditorService.RotateLeft(image), "Rotated left.");
                    break;
                case "RotateRight":
                    ApplyInlineTransform(image => _imageEditorService.RotateRight(image), "Rotated right.");
                    break;
                case "FlipHorizontal":
                    ApplyInlineTransform(image => _imageEditorService.FlipHorizontal(image), "Flipped horizontal.");
                    break;
                case "FlipVertical":
                    ApplyInlineTransform(image => _imageEditorService.FlipVertical(image), "Flipped vertical.");
                    break;
                case "CropMode":
                    SetStatusInfo("Crop mode TODO.");
                    break;
                case "ResetEdits":
                    ResetInlineEditorEdits();
                    break;
                case "Save":
                    SaveInlineEditorImage();
                    break;
                case "SaveAs":
                    SaveInlineEditorImageAs();
                    break;
                case "ExportCopy":
                    ExportInlineEditorCopy();
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            SetStatusError($"Image edit failed: {ex.Message}");
        }
    }

    private void InlineEditorAdjustmentSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ForwardDisplayAction(nameof(InlineEditorAdjustmentSlider_ValueChanged), sender, e)) return;
        if (!IsLoaded || _isUpdatingInlineEditorSliders)
        {
            return;
        }

        InlineBrightnessText.Text = Math.Round(InlineBrightnessSlider.Value).ToString();
        InlineContrastText.Text = Math.Round(InlineContrastSlider.Value).ToString();
        InlineSaturationText.Text = Math.Round(InlineSaturationSlider.Value).ToString();
        InlineSharpnessText.Text = "N/A";

        if (_inlineBaseImage is null)
        {
            return;
        }

        _inlineEditedImage = _imageEditorService.AdjustImage(
            _inlineBaseImage,
            InlineBrightnessSlider.Value,
            InlineContrastSlider.Value,
            InlineSaturationSlider.Value);
        UpdateInlineEditorPreview();
    }

    private void ApplyInlineTransform(Func<BitmapSource, BitmapSource> transform, string status)
    {
        if (_inlineEditedImage is null)
        {
            return;
        }

        PushInlineUndoState(_inlineEditedImage);
        _inlineBaseImage = transform(_inlineEditedImage);
        _inlineEditedImage = _inlineBaseImage;
        ResetInlineEditorSliders();
        UpdateInlineEditorPreview();
        SetStatusSuccess(status);
    }

    private void ResetInlineEditorEdits()
    {
        if (_inlineOriginalImage is null)
        {
            return;
        }

        if (_inlineEditedImage is not null)
        {
            PushInlineUndoState(_inlineEditedImage);
        }

        _inlineBaseImage = _inlineOriginalImage;
        _inlineEditedImage = _inlineOriginalImage;
        ResetInlineEditorSliders();
        SetInlineEditorZoom(1.0);
        UpdateInlineEditorPreview();
        SetStatusSuccess("Image edits reset.");
    }

    private void SaveInlineEditorImage()
    {
        if (_inlineEditedImage is null || string.IsNullOrWhiteSpace(_inlineEditorImagePath))
        {
            return;
        }

        _imageEditorService.SaveImage(_inlineEditedImage, _inlineEditorImagePath);
        SetStatusSuccess("Image saved.");
        RefreshRecentCaptures();
        RefreshEditorImages();
    }

    private void SaveInlineEditorImageAs()
    {
        if (_inlineEditedImage is null || string.IsNullOrWhiteSpace(_inlineEditorImagePath))
        {
            return;
        }

        var savedPath = _imageEditorService.SaveImageAs(_inlineEditedImage, _inlineEditorImagePath);
        if (savedPath is null)
        {
            SetStatusInfo("Save As cancelled.");
            return;
        }

        SetStatusSuccess($"Saved: {Path.GetFileName(savedPath)}");
        RefreshEditorImages();
    }

    private void ExportInlineEditorCopy()
    {
        if (_inlineEditedImage is null || string.IsNullOrWhiteSpace(_inlineEditorImagePath))
        {
            return;
        }

        var exportPath = _imageEditorService.ExportCopy(_inlineEditedImage, _inlineEditorImagePath);
        SetStatusSuccess($"Exported: {Path.GetFileName(exportPath)}");
        RefreshEditorImages();
    }

    private void ResetInlineEditorSliders()
    {
        _isUpdatingInlineEditorSliders = true;
        InlineBrightnessSlider.Value = 0;
        InlineContrastSlider.Value = 0;
        InlineSaturationSlider.Value = 0;
        InlineSharpnessSlider.Value = 0;
        InlineBrightnessText.Text = "0";
        InlineContrastText.Text = "0";
        InlineSaturationText.Text = "0";
        InlineSharpnessText.Text = "0";
        _isUpdatingInlineEditorSliders = false;
    }

    private void SetInlineEditorZoom(double value)
    {
        _inlineEditorZoom = Math.Clamp(value, 0.2, 4.0);
        UpdateInlineEditorPreview();
    }

    private void UpdateInlineEditorPreview()
    {
        InlineEditorImage.Source = _inlineEditedImage;
        InlineEditorScaleTransform.ScaleX = _inlineEditorZoom;
        InlineEditorScaleTransform.ScaleY = _inlineEditorZoom;
    }

    private static string GetComboBoxText(ComboBox comboBox)
    {
        return comboBox.SelectedItem is ComboBoxItem item
            ? item.Tag as string ?? item.Content?.ToString() ?? string.Empty
            : comboBox.SelectedItem?.ToString() ?? string.Empty;
    }

    private static int ReadInt(object? value, int fallback)
    {
        return value switch
        {
            int intValue => intValue,
            double doubleValue => (int)Math.Round(doubleValue),
            string text when int.TryParse(text, out var parsed) => parsed,
            _ => fallback
        };
    }

    private static double ReadDouble(object? value, double fallback)
    {
        return value switch
        {
            double doubleValue => doubleValue,
            int intValue => intValue,
            string text when double.TryParse(text, out var parsed) => parsed,
            _ => fallback
        };
    }

    private static bool ReadBool(object? value)
    {
        return value is bool boolValue && boolValue;
    }

    private static string ReadString(object? value)
    {
        return value?.ToString() ?? string.Empty;
    }

    private void UpdateCameraSliderText(Slider slider, double value)
    {
        var rounded = Math.Round(value);
        switch (slider.Tag?.ToString())
        {
            case "ZoomPosition":
                SettingsZoomText.Text = $"{rounded}%";
                break;
            case "ZoomSpeed":
                ZoomSpeedText.Text = rounded.ToString();
                break;
            case "FocusPosition":
                FocusPositionText.Text = rounded.ToString();
                break;
            case "NearLimit":
                NearLimitText.Text = rounded.ToString();
                break;
            case "RGain":
                RGainText.Text = rounded.ToString();
                break;
            case "BGain":
                BGainText.Text = rounded.ToString();
                break;
            case "Gain":
                GainText.Text = rounded.ToString();
                break;
            case "GainLimit":
                GainLimitText.Text = rounded.ToString();
                break;
            case "ExposureCompensation":
                ExposureCompText.Text = value.ToString("0.0");
                break;
            case "BrightLevel":
                BrightLevelText.Text = rounded.ToString();
                break;
            case "ApertureLevel":
                ApertureLevelText.Text = rounded.ToString();
                break;
            case "2DNoiseReduction":
                Noise2DText.Text = rounded.ToString();
                break;
            case "3DNoiseReduction":
                Noise3DText.Text = rounded.ToString();
                break;
            case "GammaOffset":
                GammaOffsetText.Text = rounded.ToString();
                break;
            case "CustomColorGain":
                CustomColorGainText.Text = rounded.ToString();
                break;
            case "CustomColorPhase":
                CustomColorPhaseText.Text = value.ToString("0.0");
                break;
            case "AutoICRThreshold":
                AutoICRThresholdText.Text = rounded.ToString();
                break;
            case "ZoomLimitWide":
                ZoomLimitWideText.Text = rounded.ToString();
                break;
            case "ZoomLimitTele":
                ZoomLimitTeleText.Text = rounded.ToString();
                break;
            case "DigitalZoomMax":
                DigitalZoomMaxText.Text = rounded.ToString();
                break;
            case "FocusOffset":
                FocusOffsetText.Text = rounded.ToString();
                break;
        }
    }

    private void InitializeGuideUi()
    {
        foreach (var profile in _controllerWindow is null ? _settingsService.Current.CaptureProfiles : Enumerable.Empty<CaptureProfile>())
        {
            _captureProfiles.Add(new CaptureProfile
            {
                Name = profile.Name,
                LightId = profile.LightId,
                ZoomPercent = profile.ZoomPercent,
                ExposureMode = profile.ExposureMode,
                WhiteBalanceMode = profile.WhiteBalanceMode,
                IsTemplate = profile.IsTemplate
            });
        }

        AddProfileTemplates();
        if (_captureProfiles.Count > 0)
        {
            CaptureProfileComboBox.SelectedIndex = 0;
        }

        RefreshProfileUiState();
        RefreshCommandLogEmptyState();

        if (_lightChannels.Count > 0)
        {
            ProfileLightComboBox.SelectedIndex = 0;
        }

        var version = typeof(MainWindow).Assembly.GetName().Version;
        AppVersionText.Text = $"Version {version?.ToString(3) ?? "1.0.0"} | WPF .NET 8 | Sony VISCA";

        _isUpdatingLanguage = true;
        LanguageComboBox.SelectedIndex = string.Equals(_settingsService.Current.UiLanguage, "en", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        _isUpdatingLanguage = false;
        ApplyLanguage(_settingsService.Current.UiLanguage);
    }

    private void CommunicationTrafficObserved(object? sender, CommunicationTrafficEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => CommunicationTrafficObserved(sender, e));
            return;
        }

        AddCommandLog(e.Device, e.Direction, e.Command, e.Payload);
        if (e.Device == "Controller" && e.Direction == "RX") RefreshLightUI();
    }

    private void AddCommandLog(string device, string direction, string command, string payload)
    {
        var entry = new CommandLogEntry
        {
            Device = device,
            Direction = direction,
            Command = command,
            Payload = payload
        };

        _commandLog.Add(entry);
        RefreshCommandLogEmptyState();
        while (_commandLog.Count > 500)
        {
            _commandLog.RemoveAt(0);
        }

        if (IsLoaded && GuideTabContent.Visibility == Visibility.Visible)
        {
            CommandLogGrid.ScrollIntoView(entry);
        }
    }

    private void GuideSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(GuideSearchTextBox_TextChanged), sender, e)) return;
        FilterGuideSections(GuideSearchTextBox.Text);
    }

    private void ClearGuideSearchButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(ClearGuideSearchButton_Click), sender, e)) return;
        GuideSearchTextBox.Clear();
        GuideSearchTextBox.Focus();
    }

    private void FilterGuideSections(string query)
    {
        if (QuickStartGuideCard is null)
        {
            return;
        }

        var sections = new (Border Card, Expander Expander, TextBlock Body)[]
        {
            (QuickStartGuideCard, QuickStartGuideExpander, QuickStartGuideText),
            (LightGuideCard, LightGuideExpander, LightGuideText),
            (CameraGuideCard, CameraGuideExpander, CameraGuideText),
            (StatusGuideCard, StatusGuideExpander, StatusGuideText),
            (TroubleshootingGuideCard, TroubleshootingGuideExpander, TroubleshootingGuideText),
            (AboutGuideCard, AboutGuideExpander, AboutGuideText)
        };

        var normalized = query.Trim();
        var matchCount = 0;
        foreach (var section in sections)
        {
            if (!_maintenanceMode && (section.Card == StatusGuideCard || section.Card == AboutGuideCard))
            {
                section.Card.Visibility = Visibility.Collapsed;
                continue;
            }
            var searchableText = $"{section.Expander.Header} {section.Body.Text}";
            var matches = string.IsNullOrWhiteSpace(normalized) || searchableText.Contains(normalized, StringComparison.CurrentCultureIgnoreCase);
            section.Card.Visibility = matches ? Visibility.Visible : Visibility.Collapsed;
            if (matches)
            {
                matchCount++;
                if (!string.IsNullOrWhiteSpace(normalized))
                {
                    section.Expander.IsExpanded = true;
                }
            }
        }

        GuideSearchResultText.Text = string.IsNullOrWhiteSpace(normalized)
            ? T("Nhập từ khóa để lọc các mục bên dưới.", "Type a keyword to filter the sections below.")
            : T($"Tìm thấy {matchCount} mục phù hợp.", $"Found {matchCount} matching sections.");
    }

    private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(LanguageComboBox_SelectionChanged), sender, e)) return;
        if (_isUpdatingLanguage || !IsLoaded || LanguageComboBox.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        var language = item.Tag?.ToString() == "en" ? "en" : "vi";
        ChangeUiLanguage(language);
    }

    private void ApplyLanguage(string language)
    {
        var wasSynchronizing = _synchronizingSharedUi;
        _synchronizingSharedUi = true;
        try
        {

            UiText.Language = language == "en" ? "en" : "vi";
            var vietnamese = !string.Equals(language, "en", StringComparison.OrdinalIgnoreCase);
            _settingsService.Current.UiLanguage = vietnamese ? "vi" : "en";

            HomeTabButton.Content = vietnamese ? "Trang chính" : "Home";
            CameraSettingsTabButton.Content = vietnamese ? "Cài đặt Camera" : "Camera Settings";
            ImageStorageTabButton.Content = vietnamese ? "Ảnh / Lưu trữ" : "Image Editor / Storage";
            GuideTabButton.Content = vietnamese ? "Hướng dẫn" : "Guide";
            RecentCapturesTitleText.Text = vietnamese ? "Ảnh gần đây" : "Recent Captures";
            RecentCapturesSubtitleText.Text = vietnamese ? "10 ảnh gần nhất" : "Last 10 images";
            RefreshRecentCapturesButton.Content = vietnamese ? "Làm mới" : "Refresh";
            OpenCaptureFolderHomeButton.Content = vietnamese ? "Thư mục" : "Folder";
            LiveCameraTitleText.Text = vietnamese ? "Camera trực tiếp" : "Live Camera";
            LiveCameraSubtitleText.Text = vietnamese ? "Hình ảnh qua HDMI–USB • Điều khiển qua VISCA" : "HDMI–USB video • VISCA control";
            VideoSourceLabel.Text = vietnamese ? "Nguồn hình HDMI–USB / webcam" : "HDMI–USB / webcam video source";
            RefreshVideoButton.Content = vietnamese ? "Làm mới" : "Refresh";
            ToggleVideoButton.Content = _videoTimer.IsEnabled ? T("Dừng video", "Stop video") : T("Mở video", "Open video");
            VideoPlaceholderText.Text = vietnamese ? "Chọn nguồn video HDMI–USB ở phía trên" : "Select an HDMI–USB video source above";
            CaptureVideoButton.ToolTip = vietnamese ? "Chụp khung hình đang xem" : "Capture the current video frame";
            ConnectionTitleText.Text = vietnamese ? "Kết nối đèn" : "Light Controller";
            LightConnectionHintText.Text = vietnamese
                ? "Cổng COM cho đèn / motor. Điều khiển camera dùng kết nối VISCA riêng."
                : "COM port for lights / motor. Camera control uses a separate VISCA connection.";
            RefreshHomeCameraConnection();
            LightSourceTitleText.Text = vietnamese ? "Nguồn sáng" : "Light Source";
            FilterMotorTitleText.Text = vietnamese ? "Motor kính lọc" : "Filter Motor";
            SystemInfoTitleText.Text = vietnamese ? "Thông tin hệ thống" : "System Info";
            LightHintText.Text = vietnamese
                ? "Chọn một kênh rồi nhấn ON. Khi chọn kênh đang hoạt động khác, app sẽ chuyển đèn an toàn."
                : "Select one channel, then press ON. Selecting another active channel switches safely.";
            CameraSettingsPageTitleText.Text = vietnamese ? "Cài đặt Camera" : "Camera Settings";
            CameraSettingsPageSubtitleText.Text = vietnamese ? "Thông số điều khiển VISCA cho Sony FCB-ER8530" : "VISCA control parameters for Sony FCB-ER8530";
            ImageStoragePageTitleText.Text = vietnamese ? "Ảnh / Lưu trữ" : "Image Editor / Storage";
            ImageStoragePageSubtitleText.Text = vietnamese ? "Quản lý thư mục chụp và chỉnh sửa ảnh cơ bản" : "Manage capture folder and perform basic image adjustments";
            GuidePageTitleText.Text = vietnamese ? "Hướng dẫn & Công cụ vận hành" : "Guide & Operations Tools";
            GuidePageSubtitleText.Text = vietnamese
                ? "Tra cứu chức năng, kiểm tra kết nối thật và quản lý cấu hình chụp"
                : "Find features, test real connections, and manage capture profiles";
            LanguageLabelText.Text = vietnamese ? "Ngôn ngữ" : "Language";
            GuideSearchTitleText.Text = vietnamese ? "Tìm trong hướng dẫn" : "Search the guide";
            ClearGuideSearchButton.Content = vietnamese ? "Xóa" : "Clear";

            QuickStartGuideExpander.Header = vietnamese ? "Bắt đầu nhanh" : "Quick start";
            QuickStartGuideText.Text = vietnamese
                ? "1. Kết nối bộ điều khiển đèn: chọn đúng cổng COM và 115200 baud, sau đó nhấn Kết nối.\n2. Kết nối camera: mở Cài đặt Camera, chọn cổng VISCA và baud của camera (mặc định 9600).\n3. Chọn đúng kênh sáng rồi nhấn ON. Khi chọn kênh mới, app tắt kênh cũ trước.\n4. Điều chỉnh Zoom, Focus, Exposure và White Balance. Theo dõi TX/RX trong Nhật ký lệnh."
                : "1. Connect the light controller using the correct COM port and 115200 baud.\n2. In Camera Settings, select the VISCA port and camera baud rate (default 9600).\n3. Select a light channel and press ON. Selecting a new channel turns the old one off first.\n4. Adjust Zoom, Focus, Exposure, and White Balance. Monitor TX/RX in the command log.";
            LightGuideExpander.Header = vietnamese ? "Điều khiển nguồn sáng" : "Light source control";
            LightGuideText.Text = vietnamese
                ? "DIRECT là chiếu thẳng; LEFT/RIGHT OBLIQUE là chiếu xiên trái/phải; BACKLIGHT là chiếu ngược; COAXIAL là đồng trục. Các số 365–950 là bước sóng nm, W/WL/WR/WB/WC là ánh sáng trắng. Hệ thống chỉ cho phép một kênh sáng hoạt động. ALL OFF tắt toàn bộ kênh ngay lập tức."
                : "DIRECT is frontal lighting; LEFT/RIGHT OBLIQUE are angled sources; BACKLIGHT illuminates from behind; COAXIAL is on-axis. Values 365–950 are wavelengths in nm, while W/WL/WR/WB/WC are white-light channels. Only one channel can be active. ALL OFF immediately disables every channel.";
            CameraGuideExpander.Header = vietnamese ? "Điều khiển Camera ER8530" : "ER8530 camera control";
            CameraGuideText.Text = vietnamese
                ? "Zoom thay đổi trường nhìn. AF tự lấy nét; MF cho phép Focus Near/Far. Exposure điều khiển độ sáng qua Shutter, Iris và Gain. White Balance cân bằng màu theo nguồn sáng. ICR chuyển bộ lọc hồng ngoại; Defog tăng khả năng nhìn trong môi trường sương; Freeze giữ khung hình. Preset lưu và gọi lại trạng thái camera. Các thay đổi Baud/Monitoring cần khởi động lại camera."
                : "Zoom changes the field of view. AF focuses automatically; MF enables Focus Near/Far. Exposure controls brightness through Shutter, Iris, and Gain. White Balance compensates for the illuminant. ICR switches the infrared-cut filter, Defog improves hazy scenes, and Freeze holds the frame. Presets store and recall camera state. Baud and monitoring changes require a camera power cycle.";
            StatusGuideExpander.Header = vietnamese ? "Trạng thái kết nối" : "Connection status";
            StatusGuideText.Text = vietnamese
                ? "Connected nghĩa là cổng serial đã mở. Disconnected nghĩa là chưa có liên kết. TX là gói app gửi đi; RX là phản hồi từ thiết bị; ERR là lỗi giao tiếp. Đèn và camera thường dùng hai cổng COM riêng. Không chọn cùng một cổng cho cả hai kết nối."
                : "Connected means the serial port is open; Disconnected means there is no link. TX is data sent by the app, RX is a device response, and ERR is a communication error. The light controller and camera normally use separate COM ports. Do not assign the same port to both.";
            TroubleshootingGuideExpander.Header = vietnamese ? "Xử lý sự cố" : "Troubleshooting";
            TroubleshootingGuideText.Text = vietnamese
                ? "Không thấy COM: kiểm tra cáp USB, driver và nhấn Làm mới. Camera không phản hồi: kiểm tra baud, dây TX/RX/GND và địa chỉ VISCA. Không có hình: đóng Windows Camera/OBS, chọn đúng thiết bị HDMI–USB tại Camera trực tiếp rồi nhấn Mở video. Kiểm tra nguồn camera, cáp HDMI và quyền Camera cho ứng dụng desktop trong Windows. CAP chụp khung hình thật khi có video; REC chưa hỗ trợ."
                : "No COM port: check the USB cable and driver, then refresh. No camera response: verify baud rate, TX/RX/GND and VISCA address. No video: close Windows Camera/OBS, select the HDMI–USB device in Live Camera and open video. Check camera power, HDMI cable and Windows desktop camera permissions. CAP saves a real video frame; REC is not yet supported.";
            AboutGuideExpander.Header = vietnamese ? "Giới thiệu" : "About";
            AboutGuideText.Text = vietnamese
                ? "Multispectral Imaging Control hỗ trợ điều khiển Sony FCB-ER8530/ER8550 qua VISCA và hệ đèn đa phổ qua Arduino. Ứng dụng này vận hành thiết bị thật; không có chế độ mô phỏng."
                : "Multispectral Imaging Control operates Sony FCB-ER8530/ER8550 cameras over VISCA and a multispectral Arduino light controller. This application controls real hardware and has no simulation mode.";
            OpenCameraManualButton.Content = vietnamese ? "Mở tài liệu kỹ thuật PDF" : "Open technical PDF";

            DiagnosticsTitleText.Text = vietnamese ? "Chẩn đoán kết nối thật" : "Real connection diagnostics";
            DiagnosticsHintText.Text = vietnamese ? "Kiểm tra cổng, trạng thái và phản hồi camera" : "Check ports, connection state, and camera response";
            RunDiagnosticsButton.Content = vietnamese ? "Chạy kiểm tra" : "Run checks";
            ProfilesTitleText.Text = vietnamese ? "Cấu hình chụp" : "Capture profiles";
            ProfileNameLabelText.Text = vietnamese ? "Tên cấu hình" : "Profile name";
            ProfileLightLabelText.Text = vietnamese ? "Nguồn sáng" : "Light source";
            ProfileCaptureHintText.Text = vietnamese
                ? "Lưu nguồn sáng, Zoom, Exposure và White Balance đang chọn."
                : "Save the selected light, Zoom, Exposure, and White Balance.";
            SaveProfileButton.Content = vietnamese ? "Lưu cấu hình hiện tại" : "Save current profile";
            ApplyProfileButton.Content = vietnamese ? "Áp dụng" : "Apply";
            DeleteProfileButton.Content = vietnamese ? "Xóa" : "Delete";
            NoProfilesText.Text = vietnamese
                ? "Chưa có cấu hình đã lưu. Hãy lưu thiết lập hiện tại để tạo cấu hình."
                : "No saved profiles yet. Save the current setup to create one.";
            CommandLogTitleText.Text = vietnamese ? "Nhật ký lệnh TX/RX" : "TX/RX command log";
            CommandLogHintText.Text = vietnamese ? "Tối đa 500 bản ghi trong phiên làm việc" : "Up to 500 entries per session";
            ExportCommandLogButton.Content = vietnamese ? "Xuất CSV" : "Export CSV";
            ClearCommandLogButton.Content = vietnamese ? "Xóa log" : "Clear log";
            NoCommandLogText.Text = vietnamese
                ? "Chưa có lệnh nào được gửi trong phiên này."
                : "No commands have been sent in this session.";

            if (CommandLogGrid.Columns.Count >= 5)
            {
                CommandLogGrid.Columns[0].Header = vietnamese ? "Giờ" : "Time";
                CommandLogGrid.Columns[1].Header = vietnamese ? "Thiết bị" : "Device";
                CommandLogGrid.Columns[2].Header = "Dir";
                CommandLogGrid.Columns[3].Header = vietnamese ? "Lệnh" : "Command";
                CommandLogGrid.Columns[4].Header = "Payload";
            }

            SetConnectionToggle(IsSerialConnected);
            ApplyOperatorView();
            ApplyOperatorLabels();
            FilterGuideSections(GuideSearchTextBox.Text);
            LanguageComboBox.SelectedIndex = language == "en" ? 1 : 0;
        }
        finally { _synchronizingSharedUi = wasSynchronizing; }
    }

    private string T(string vietnamese, string english) =>
        string.Equals(_settingsService.Current.UiLanguage, "en", StringComparison.OrdinalIgnoreCase) ? english : vietnamese;

    private void OpenCameraManualButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(OpenCameraManualButton_Click), sender, e)) return;
        var manualPath = _settingsService.Current.CameraManualPath;
        if (!File.Exists(manualPath))
        {
            var dialog = new OpenFileDialog
            {
                Title = T("Chọn tài liệu kỹ thuật Camera", "Select the camera technical manual"),
                Filter = "PDF (*.pdf)|*.pdf",
                CheckFileExists = true,
                Multiselect = false
            };

            if (dialog.ShowDialog(InteractionDisplay) != true)
            {
                SetStatusWarning(T("Chưa chọn tài liệu kỹ thuật.", "No technical manual was selected."));
                return;
            }

            manualPath = dialog.FileName;
            _settingsService.Current.CameraManualPath = manualPath;
            _settingsService.Save();
        }

        try
        {
            Process.Start(new ProcessStartInfo(manualPath) { UseShellExecute = true });
            SetStatusSuccess(T("Đã mở tài liệu kỹ thuật.", "Technical manual opened."));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            SetStatusError(T($"Không thể mở tài liệu: {ex.Message}", $"Unable to open the manual: {ex.Message}"));
        }
    }

    private async void RunDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(RunDiagnosticsButton_Click), sender, e)) return;
        if (_cameraCommandInProgress)
        {
            SetStatusWarning(T("Camera đang thực hiện lệnh khác.", "The camera is processing another command."));
            return;
        }

        RunDiagnosticsButton.IsEnabled = false;
        DiagnosticsProgressBar.Visibility = Visibility.Visible;
        _diagnosticItems.Clear();
        await Task.Yield();

        try
        {
            var ports = _lightController.GetAvailablePorts();
            AddDiagnostic(
                ports.Length > 0 ? "PASS" : "FAIL",
                T("Cổng COM", "COM ports"),
                ports.Length > 0
                    ? T($"Phát hiện {ports.Length} cổng: {string.Join(", ", ports)}", $"Detected {ports.Length} ports: {string.Join(", ", ports)}")
                    : T("Không phát hiện cổng COM. Kiểm tra cáp USB và driver.", "No COM ports detected. Check the USB cable and driver."));

            AddDiagnostic(
                IsSerialConnected ? "PASS" : "WARN",
                T("Bộ điều khiển đèn", "Light controller"),
                IsSerialConnected
                    ? T($"Đã mở {PortComboBox.SelectedItem}.", $"Connected on {PortComboBox.SelectedItem}.")
                    : T("Chưa kết nối. Chọn cổng và nhấn Kết nối ở Trang chính.", "Not connected. Select a port and connect from Home."));

            var lightPort = PortComboBox.SelectedItem as string;
            var cameraPort = CameraPortComboBox.SelectedItem as string;
            var samePort = !string.IsNullOrWhiteSpace(lightPort) &&
                           lightPort != "No COM ports" &&
                           string.Equals(lightPort, cameraPort, StringComparison.OrdinalIgnoreCase);
            if (samePort)
            {
                AddDiagnostic("FAIL", T("Xung đột cổng", "Port conflict"), T("Đèn và camera đang chọn cùng một cổng COM. Hãy chọn hai cổng riêng.", "The light controller and camera select the same COM port. Choose separate ports."));
            }
            else
            {
                AddDiagnostic("PASS", T("Phân bổ cổng", "Port assignment"), T("Không phát hiện xung đột giữa cổng đèn và camera.", "No conflict detected between the light and camera ports."));
            }

            if (!_cameraController.IsConnected)
            {
                AddDiagnostic("WARN", T("Camera VISCA", "VISCA camera"), T("Chưa kết nối nên chưa thể kiểm tra phản hồi thật.", "Not connected, so a real response cannot be tested."));
            }
            else
            {
                try
                {
                    SetCameraCommandBusy(true);
                    var result = await _cameraController.ReadTemperatureAsync();
                    AddDiagnostic("PASS", T("Phản hồi Camera", "Camera response"), result.Status);
                    SetLastCommand(result.Command);
                    RefreshCameraViscaStatusPanel();
                }
                catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or UnauthorizedAccessException or System.IO.IOException)
                {
                    AddDiagnostic("FAIL", T("Phản hồi Camera", "Camera response"), T($"Không nhận được phản hồi: {ex.Message}", $"No valid response: {ex.Message}"));
                    AddCommandLog("Camera", "ERR", "DIAGNOSTICS", ex.Message);
                }
                finally
                {
                    SetCameraCommandBusy(false);
                }
            }

            var hasFailure = _diagnosticItems.Any(item => item.Status == "FAIL");
            if (hasFailure)
            {
                SetStatusWarning(T("Chẩn đoán hoàn tất; có mục cần xử lý.", "Diagnostics completed with issues to resolve."));
            }
            else
            {
                SetStatusSuccess(T("Chẩn đoán kết nối hoàn tất.", "Connection diagnostics completed."));
            }
        }
        finally
        {
            DiagnosticsProgressBar.Visibility = Visibility.Collapsed;
            RunDiagnosticsButton.IsEnabled = true;
        }
    }

    private void AddDiagnostic(string status, string title, string details)
    {
        _diagnosticItems.Add(new DiagnosticItem { Status = status, Title = title, Details = details });
    }

    private void SaveProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(SaveProfileButton_Click), sender, e)) return;
        var name = ProfileNameTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetStatusError(T("Hãy nhập tên cấu hình chụp.", "Enter a capture profile name."));
            ProfileNameTextBox.Focus();
            return;
        }

        if (ProfileLightComboBox.SelectedItem is not LightChannel light)
        {
            SetStatusError(T("Hãy chọn nguồn sáng cho cấu hình.", "Select a light source for the profile."));
            return;
        }

        var profile = _captureProfiles.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            profile = new CaptureProfile();
            _captureProfiles.Add(profile);
        }

        profile.Name = name;
        profile.LightId = light.Id;
        profile.ZoomPercent = Math.Clamp((int)Math.Round(SettingsZoomSlider.Value), 0, 100);
        profile.ExposureMode = GetComboBoxText(ExposureModeComboBox);
        profile.WhiteBalanceMode = GetComboBoxText(WhiteBalanceModeComboBox);
        profile.IsTemplate = false;
        PersistProfiles();

        CaptureProfileComboBox.Items.Refresh();
        CaptureProfileComboBox.SelectedItem = profile;
        QuickProfileComboBox.SelectedItem = profile;
        RefreshProfileUiState();
        SetStatusSuccess(T($"Đã lưu cấu hình '{name}'.", $"Saved profile '{name}'."));
        AddCommandLog("Application", "INFO", "PROFILE SAVE", name);
    }

    private async void ApplyProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(ApplyProfileButton_Click), sender, e)) return;
        if (_cameraCommandInProgress)
        {
            SetStatusWarning("Camera đang xử lý. Vui lòng chờ trong giây lát.");
            return;
        }
        if (CaptureProfileComboBox.SelectedItem is not CaptureProfile profile)
        {
            SetStatusError(T("Hãy chọn cấu hình cần áp dụng.", "Select a profile to apply."));
            return;
        }

        if (profile.IsTemplate)
        {
            SetStatusWarning("Cấu hình mẫu chưa được thiết lập. Chỉnh thông số và lưu cấu hình với thiết bị thực tế trước khi áp dụng.");
            return;
        }

        if (!IsSerialConnected)
        {
            SetStatusError(T("Chưa kết nối bộ điều khiển đèn.", "The light controller is not connected."));
            return;
        }

        if (!_cameraController.IsConnected)
        {
            SetStatusError(T("Chưa kết nối Camera VISCA.", "The VISCA camera is not connected."));
            return;
        }

        var light = _lightChannels.FirstOrDefault(item => string.Equals(item.Id, profile.LightId, StringComparison.OrdinalIgnoreCase));
        if (light is null)
        {
            SetStatusError(T("Nguồn sáng trong cấu hình không còn tồn tại.", "The profile light source no longer exists."));
            return;
        }

        ApplyProfileButton.IsEnabled = false;
        try
        {
            SetCameraCommandBusy(true);
            _homeZoomDebounceTimer.Stop();
            _cameraSettingDebounceTimer.Stop();
            _pendingCameraSettingCommand = null;
            _pendingCameraSettingValue = null;

            _lightController.TurnOn(light.Id);
            activeLight = light;
            selectedLight = light;
            RefreshLightUI();

            _isApplyingProfile = true;
            try
            {
                ZoomSlider.Value = profile.ZoomPercent;
                SettingsZoomSlider.Value = profile.ZoomPercent;
                SelectComboBoxItemByText(ExposureModeComboBox, profile.ExposureMode);
                SelectComboBoxItemByText(WhiteBalanceModeComboBox, profile.WhiteBalanceMode);
                ProfileLightComboBox.SelectedItem = light;
            }
            finally
            {
                _isApplyingProfile = false;
            }

            await _cameraController.SetZoomPositionAsync(profile.ZoomPercent);
            await _cameraController.SetAEModeAsync(profile.ExposureMode);
            var result = await _cameraController.SetWhiteBalanceModeAsync(profile.WhiteBalanceMode);
            ApplyCameraResult(result);
            SetStatusSuccess(T($"Đã áp dụng cấu hình '{profile.Name}'.", $"Applied profile '{profile.Name}'."));
            AddCommandLog("Application", "INFO", "PROFILE APPLY", profile.Name);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or TimeoutException or UnauthorizedAccessException or System.IO.IOException)
        {
            SetStatusError(T($"Áp dụng cấu hình thất bại: {ex.Message}", $"Profile apply failed: {ex.Message}"));
        }
        finally
        {
            SetCameraCommandBusy(false);
            RefreshProfileUiState();
        }
    }

    private void DeleteProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(DeleteProfileButton_Click), sender, e)) return;
        if (CaptureProfileComboBox.SelectedItem is not CaptureProfile profile)
        {
            SetStatusError(T("Hãy chọn cấu hình cần xóa.", "Select a profile to delete."));
            return;
        }

        var confirmation = MessageBox.Show(
            T($"Xóa cấu hình '{profile.Name}'?", $"Delete profile '{profile.Name}'?"),
            T("Xác nhận xóa", "Confirm deletion"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        _captureProfiles.Remove(profile);
        PersistProfiles();
        CaptureProfileComboBox.SelectedIndex = _captureProfiles.Count > 0 ? 0 : -1;
        RefreshProfileUiState();
        SetStatusSuccess(T("Đã xóa cấu hình.", "Profile deleted."));
        AddCommandLog("Application", "INFO", "PROFILE DELETE", profile.Name);
    }

    private void PersistProfiles()
    {
        _settingsService.Current.CaptureProfiles = _captureProfiles.Select(profile => new CaptureProfile
        {
            Name = profile.Name,
            LightId = profile.LightId,
            ZoomPercent = profile.ZoomPercent,
            ExposureMode = profile.ExposureMode,
            WhiteBalanceMode = profile.WhiteBalanceMode,
            IsTemplate = profile.IsTemplate
        }).ToList();
        _settingsService.Save();
    }

    private static void SelectComboBoxItemByText(ComboBox comboBox, string value)
    {
        foreach (var item in comboBox.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string ?? item.Content?.ToString(), value, StringComparison.OrdinalIgnoreCase))
            {
                comboBox.SelectedItem = item;
                return;
            }
        }
    }

    private void ClearCommandLogButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(ClearCommandLogButton_Click), sender, e)) return;
        _commandLog.Clear();
        RefreshCommandLogEmptyState();
        SetStatusSuccess(T("Đã xóa nhật ký lệnh.", "Command log cleared."));
    }

    private void CaptureProfileComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(CaptureProfileComboBox_SelectionChanged), sender, e)) return;
        RefreshProfileUiState();
    }

    private void RefreshProfileUiState()
    {
        if (NoProfilesText is null || CaptureProfileComboBox is null)
        {
            return;
        }

        var hasSelection = CaptureProfileComboBox.SelectedItem is CaptureProfile;
        NoProfilesText.Visibility = _captureProfiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CaptureProfileComboBox.IsEnabled = _captureProfiles.Count > 0;
        ApplyProfileButton.IsEnabled = hasSelection && (CaptureProfileComboBox.SelectedItem as CaptureProfile)?.IsTemplate != true;
        ToolTipService.SetShowOnDisabled(ApplyProfileButton, true);
        ApplyProfileButton.ToolTip = ApplyProfileButton.IsEnabled ? "Áp dụng cấu hình đã lưu" : "Cấu hình mẫu cần được thiết lập và lưu với thiết bị thực tế.";
        DeleteProfileButton.IsEnabled = hasSelection;
    }

    private void RefreshCommandLogEmptyState()
    {
        if (NoCommandLogText is not null)
        {
            NoCommandLogText.Visibility = _commandLog.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ExportCommandLogButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(ExportCommandLogButton_Click), sender, e)) return;
        if (_commandLog.Count == 0)
        {
            SetStatusWarning(T("Nhật ký chưa có dữ liệu để xuất.", "There are no log entries to export."));
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = T("Xuất nhật ký lệnh", "Export command log"),
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"H08_CommandLog_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
            AddExtension = true,
            DefaultExt = ".csv"
        };

        if (dialog.ShowDialog(InteractionDisplay) != true)
        {
            return;
        }

        try
        {
            var csv = new StringBuilder("Timestamp,Device,Direction,Command,Payload\r\n");
            foreach (var entry in _commandLog)
            {
                csv.Append(EscapeCsv(entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff"))).Append(',')
                   .Append(EscapeCsv(entry.Device)).Append(',')
                   .Append(EscapeCsv(entry.Direction)).Append(',')
                   .Append(EscapeCsv(entry.Command)).Append(',')
                   .Append(EscapeCsv(entry.Payload)).Append("\r\n");
            }

            File.WriteAllText(dialog.FileName, csv.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            SetStatusSuccess(T($"Đã xuất log: {dialog.FileName}", $"Log exported: {dialog.FileName}"));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            SetStatusError(T($"Không thể xuất log: {ex.Message}", $"Unable to export log: {ex.Message}"));
        }
    }

    private static string EscapeCsv(string value)
    {
        return $"\"{value.Replace("\"", "\"\"")}\"";
    }

    private void SetSerialStatus(string text, Brush dotBrush)
    {
        SerialTopText.Text = text;
        SerialBottomText.Text = text;
        SerialTopDot.Fill = dotBrush;
        SetBadgeVisual(
            SerialTopBadge,
            _lightController.IsConnected ? "#ECFDF5" : "#FEF2F2",
            _lightController.IsConnected ? "#BBF7D0" : "#FECACA");
        SerialTopText.Foreground = _lightController.IsConnected
            ? BrushFromResource("ActiveLightBrush")
            : BrushFromResource("ErrorBrush");
        SerialPanelText.Text = _lightController.IsConnected ? "Connected" : "Disconnected";
        SerialPanelText.Foreground = _lightController.IsConnected ? BrushFromResource("ActiveLightBrush") : BrushFromResource("MutedTextBrush");
        SerialPanelDot.Fill = dotBrush;
    }

    private void SetConnectionToggle(bool isConnected)
    {
        ConnectButton.IsChecked = isConnected;
        ConnectButton.Content = isConnected ? T("Ngắt kết nối", "Disconnect") : T("Kết nối", "Connect");
    }

    private void SetCameraStatus(string text, Brush dotBrush)
    {
        CameraTopText.Text = text;
        CameraBottomText.Text = text;
        CameraTopDot.Fill = dotBrush;
        var connected = _cameraController.IsConnected;
        SetBadgeVisual(
            CameraTopBadge,
            connected ? "#ECFDF5" : "#F8FAFC",
            connected ? "#BBF7D0" : "#D9E2EC");
        CameraTopText.Foreground = connected
            ? BrushFromResource("ActiveLightBrush")
            : BrushFromResource("MutedTextBrush");
    }

    private static void SetBadgeVisual(Border badge, string backgroundHex, string borderHex)
    {
        badge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(backgroundHex));
        badge.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(borderHex));
    }

    private void RefreshCameraViscaStatusPanel()
    {
        var connected = _cameraController.IsConnected;
        var statusBrush = connected ? BrushFromResource("ActiveLightBrush") : BrushFromResource("ErrorBrush");
        CameraViscaPanelDot.Fill = statusBrush;
        CameraViscaPanelText.Text = connected ? "Connected" : "Disconnected";
        CameraViscaPanelText.Foreground = connected ? BrushFromResource("ActiveLightBrush") : BrushFromResource("MutedTextBrush");
        LastCameraCommandText.Text = string.IsNullOrWhiteSpace(_cameraController.LastCommand)
            ? "None"
            : _cameraController.LastCommand;
        LastCameraResponseText.Text = string.IsNullOrWhiteSpace(_cameraController.LastResponseHex)
            ? "None"
            : _cameraController.LastResponseHex;
        CameraViscaErrorText.Text = string.IsNullOrWhiteSpace(_cameraController.LastError)
            ? "None"
            : _cameraController.LastError;
        RefreshHomeCameraConnection();

        if (connected)
        {
            SetCameraStatus("VISCA Connected", BrushFromResource("ActiveLightBrush"));
        }
    }

    private void RefreshHomeCameraConnection()
    {
        var connected = _cameraController.IsConnected;
        HomeCameraConnectionText.Text = connected
            ? $"VISCA • {_cameraController.PortName} @ {_cameraController.BaudRate}"
            : T("Chưa kết nối điều khiển camera", "Camera control is disconnected");
        HomeCameraConnectionText.Foreground = BrushFromResource(connected ? "ActiveLightBrush" : "MutedTextBrush");
        OpenCameraConnectionButton.Content = connected
            ? T("Cài đặt VISCA", "VISCA settings")
            : T("Kết nối camera VISCA", "Connect VISCA camera");
    }

    private void SetLastCommand(string command)
    {
        LastCommandText.Text = command;
    }

    private void SetStatusSuccess(string message)
    {
        StatusText.Text = UiText.Text(OperatorFeedback(message));
        StatusText.Foreground = BrushFromResource("ActiveLightBrush");
        StatusDot.Fill = BrushFromResource("ActiveLightBrush");
        LastErrorText.Text = "None";
        LastErrorText.Foreground = BrushFromResource("MutedTextBrush");
    }

    private void SetStatusInfo(string message)
    {
        StatusText.Text = UiText.Text(OperatorFeedback(message));
        StatusText.Foreground = BrushFromResource("PrimaryTextBrush");
        StatusDot.Fill = BrushFromResource("InfoBrush");
        LastErrorText.Text = "None";
        LastErrorText.Foreground = BrushFromResource("MutedTextBrush");
    }

    private void SetStatusWarning(string message)
    {
        StatusText.Text = UiText.Text(OperatorFeedback(message));
        StatusText.Foreground = BrushFromResource("WarningBrush");
        StatusDot.Fill = BrushFromResource("WarningBrush");
        LastErrorText.Text = message;
        LastErrorText.Foreground = BrushFromResource("WarningBrush");
    }

    private void SetStatusError(string message)
    {
        var userMessage = UiText.Text(GetUserFacingError(message));
        StatusText.Text = userMessage;
        StatusText.Foreground = BrushFromResource("ErrorBrush");
        StatusDot.Fill = BrushFromResource("ErrorBrush");
        LastErrorText.Text = userMessage;
        LastErrorText.Foreground = BrushFromResource("ErrorBrush");
        AddCommandLog("Application", "ERR", "STATUS", message);
    }

    private string GetUserFacingError(string detailedMessage)
    {
        if (!_maintenanceMode && (detailedMessage.Contains("VISCA error", StringComparison.OrdinalIgnoreCase)
            || detailedMessage.Contains("Chưa kết nối Camera VISCA", StringComparison.OrdinalIgnoreCase)))
            return "Camera chưa thực hiện được điều chỉnh. Kiểm tra thiết bị sẵn sàng và thử lại.";
        if (!_maintenanceMode && (detailedMessage.Contains("Serial is not connected", StringComparison.OrdinalIgnoreCase)
            || detailedMessage.Contains("Chua ket noi Serial", StringComparison.OrdinalIgnoreCase)))
            return "Bộ đèn hoặc motor chưa sẵn sàng. Kiểm tra nguồn và cáp; app sẽ tự tìm thiết bị.";
        if (detailedMessage.Contains("COM_PORT_CONFLICT:", StringComparison.Ordinal))
            return detailedMessage[(detailedMessage.IndexOf("COM_PORT_CONFLICT:", StringComparison.Ordinal) + "COM_PORT_CONFLICT:".Length)..].Trim();

        if (detailedMessage.Contains("Camera VISCA is not connected", StringComparison.OrdinalIgnoreCase))
        {
            if (!_maintenanceMode) return T("Camera chưa sẵn sàng. Kiểm tra nguồn và cáp thiết bị; ứng dụng sẽ tự kết nối lại.", "The camera is not ready. Check device power and cables; the app will reconnect automatically.");
            return T(
                "Chưa kết nối điều khiển camera. Nhấn Kết nối camera VISCA ở khung Camera trực tiếp, chọn đúng COM và baud rồi nhấn Connect. Nếu cổng đang mở ở phần đèn, hãy ngắt kết nối đèn trước.",
                "Camera control is disconnected. Click Connect VISCA camera in Live Camera, select the camera COM port and baud, then Connect. If the port is open for lights, disconnect it there first.");
        }
        if (detailedMessage.Contains("Camera connect failed", StringComparison.OrdinalIgnoreCase))
        {
            return T(
                "Kết nối camera thất bại. Kiểm tra cổng COM, baud và dây VISCA rồi thử lại.",
                "Camera connection failed. Check the COM port, baud rate, and VISCA wiring, then try again.");
        }

        if (detailedMessage.Contains("Serial connect failed", StringComparison.OrdinalIgnoreCase))
        {
            return T(
                "Không thể kết nối bộ điều khiển đèn. Kiểm tra cổng COM, nguồn thiết bị và thử lại.",
                "Light-controller connection failed. Check the COM port and device power, then try again.");
        }

        if (detailedMessage.Contains("switch from", StringComparison.OrdinalIgnoreCase) ||
            detailedMessage.Contains("ALL OFF failed", StringComparison.OrdinalIgnoreCase))
        {
            return T(
                "Không thể chuyển nguồn sáng an toàn. Kiểm tra kết nối bộ điều khiển và xem nhật ký lệnh.",
                "The light source could not be switched safely. Check the controller connection and command log.");
        }

        if (detailedMessage.Contains("Capture failed", StringComparison.OrdinalIgnoreCase))
        {
            return T(
                "Không thể lưu ảnh chụp. Kiểm tra thư mục lưu và quyền ghi.",
                "The capture could not be saved. Check the storage folder and write permission.");
        }

        if (detailedMessage.Contains("Load image failed", StringComparison.OrdinalIgnoreCase) ||
            detailedMessage.Contains("Image edit failed", StringComparison.OrdinalIgnoreCase))
        {
            return T(
                "Không thể xử lý ảnh. Kiểm tra định dạng tệp và quyền truy cập.",
                "The image could not be processed. Check its format and file permissions.");
        }

        if (detailedMessage.Contains("Open capture folder failed", StringComparison.OrdinalIgnoreCase) ||
            detailedMessage.Contains("Open folder failed", StringComparison.OrdinalIgnoreCase))
        {
            return T(
                "Không thể mở thư mục lưu ảnh. Kiểm tra đường dẫn trong phần Lưu trữ.",
                "The capture folder could not be opened. Check the path in Storage settings.");
        }

        if (detailedMessage.Contains("Storage settings failed", StringComparison.OrdinalIgnoreCase))
        {
            return T(
                "Không thể lưu cài đặt lưu trữ. Kiểm tra đường dẫn và quyền ghi.",
                "Storage settings could not be saved. Check the path and write permission.");
        }

        if (detailedMessage.Contains("Profile apply failed", StringComparison.OrdinalIgnoreCase) ||
            detailedMessage.Contains("Áp dụng cấu hình thất bại", StringComparison.OrdinalIgnoreCase))
        {
            return T(
                "Không thể áp dụng cấu hình. Kiểm tra cả kết nối đèn và Camera VISCA.",
                "The profile could not be applied. Check both light-controller and VISCA connections.");
        }

        if (detailedMessage.Contains("Unable to export log", StringComparison.OrdinalIgnoreCase) ||
            detailedMessage.Contains("Không thể xuất log", StringComparison.OrdinalIgnoreCase))
        {
            return T(
                "Không thể xuất nhật ký. Kiểm tra thư mục đích và quyền ghi.",
                "The log could not be exported. Check the destination folder and write permission.");
        }

        if (detailedMessage.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
            detailedMessage.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
            detailedMessage.Contains("0x", StringComparison.OrdinalIgnoreCase) ||
            detailedMessage.Contains("Exception", StringComparison.OrdinalIgnoreCase))
        {
            return T(
                "Thiết bị không phản hồi đúng hạn. Kiểm tra kết nối và xem nhật ký TX/RX.",
                "The device did not respond in time. Check the connection and TX/RX command log.");
        }

        return detailedMessage;
    }

    private void ClearLastError()
    {
        StatusText.Text = T("Sẵn sàng", "Ready");
        StatusText.Foreground = BrushFromResource("PrimaryTextBrush");
        StatusDot.Fill = BrushFromResource("ActiveLightBrush");
        LastErrorText.Text = "None";
        LastErrorText.Foreground = BrushFromResource("MutedTextBrush");
    }

    private Brush BrushFromResource(string key)
    {
        return (Brush)FindResource(key);
    }

    private bool IsSerialConnected => _lightController.IsConnected && (_lightReady || _maintenanceMode);
}


