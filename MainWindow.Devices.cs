using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace H08Multispectral;

public partial class MainWindow
{
    private readonly DispatcherTimer _deviceRetryTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly CancellationTokenSource _deviceCancellation = new();
    private Task _deviceTask = Task.CompletedTask;
    private bool _maintenanceMode;
    private bool _isClosing;
    private bool _cameraReady;
    private bool _lightReady;

    private void StartAutomaticDevices()
    {
        _deviceRetryTimer.Tick += (_, _) => QueueDeviceConnection();
        _deviceRetryTimer.Start();
        QueueDeviceConnection();
    }

    private void QueueDeviceConnection()
    {
        if (_isClosing || _maintenanceMode || !_deviceTask.IsCompleted || _cameraCommandInProgress) return;
        _deviceTask = ConnectDevicesAutomaticallyAsync(_deviceCancellation.Token);
    }

    private async Task ConnectDevicesAutomaticallyAsync(CancellationToken token)
    {
        try
        {
            if (!_videoTransition && !_videoCapture.IsRunning)
            {
                await _videoCapture.StopAsync();
                RefreshVideoDevices(automatic: true);
                if (VideoDeviceComboBox.SelectedItem is VideoDevice)
                    await StartSelectedVideoAsync();
            }

            var ports = FilterAutoConnectPorts(_cameraController.GetAvailablePorts());
            if (_cameraController.IsConnected)
            {
                try
                {
                    _cameraReady = ports.Contains(_cameraController.PortName)
                        && await _cameraController.VerifyConnectionAsync();
                }
                catch (Exception ex) when (IsDeviceConnectionError(ex)) { _cameraReady = false; }
                if (!_cameraReady) _cameraController.DisconnectCamera();
            }

            if (!_cameraController.IsConnected)
            {
                _cameraReady = false;
                UpdateOperatorAvailability();
                var preferredPort = _settingsService.Current.CameraComPort;
                var preferredBaud = _settingsService.Current.CameraBaudRate;
                var camera = await Task.Run(async () =>
                {
                    foreach (var port in ports.OrderByDescending(port => port == preferredPort))
                    {
                        if (_lightController.IsConnected && port == _lightController.PortName) continue;
                        foreach (var baud in new[] { preferredBaud, 9600, 19200, 38400, 115200 }.Distinct())
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                _cameraController.ConnectCamera(port, baud);
                                if (await _cameraController.VerifyConnectionAsync(350)) return (Port: port, Baud: baud);
                            }
                            catch (Exception ex) when (IsDeviceConnectionError(ex)) { }
                            _cameraController.DisconnectCamera();
                        }
                    }
                    return (Port: string.Empty, Baud: 9600);
                }, token);
                token.ThrowIfCancellationRequested();
                if (camera.Port.Length > 0)
                {
                    _cameraReady = true;
                    try
                    {
                        var state = await _cameraController.ReadOperatorStateAsync();
                        SynchronizeZoomControls(state.ZoomPercent);
                        _cameraFreezeEnabled = state.Freeze;
                        _cameraIcrEnabled = state.Icr;
                    }
                    catch (Exception ex) when (IsDeviceConnectionError(ex))
                    { AddCommandLog("Camera", "ERR", "READ_OPERATOR_STATE", ex.Message); }
                    CameraPortComboBox.SelectedItem = camera.Port;
                    CameraBaudRateComboBox.SelectedItem = camera.Baud;
                    _settingsService.Current.CameraComPort = camera.Port;
                    _settingsService.Current.CameraBaudRate = camera.Baud;
                    SaveDeviceSettings();
                }
            }

            RefreshCameraViscaStatusPanel();
            UpdateOperatorAvailability();
            if (_lightController.IsConnected && !ports.Contains(_lightController.PortName))
            {
                _lightController.Disconnect();
                _lightReady = false;
                activeLight = null!;
                motorIsOn = false;
            }
            if (!_lightController.IsConnected)
            {
                // Only claim a light controller after an exact firmware identity
                // reply. Never send LED/MOTOR commands while discovering ports.
                var preferred = _settingsService.Current.LastComPort;
                var baudRate = _settingsService.Current.LastBaudRate;
                var light = await Task.Run(async () =>
                {
                    foreach (var port in ports.OrderByDescending(port => port == preferred))
                    {
                        // Reserve the known camera port even while its application
                        // is busy or the camera is temporarily unavailable.
                        if (port == _settingsService.Current.CameraComPort ||
                            (_cameraController.IsConnected && port == _cameraController.PortName)) continue;
                        foreach (var baud in new[] { 115200, baudRate, 9600 }.Distinct())
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                _lightController.Connect(port, baud);
                                if (await _lightController.IdentifyAsync(token)) return (Port: port, Baud: baud);
                            }
                            catch (OperationCanceledException)
                            {
                                _lightController.Disconnect();
                                throw;
                            }
                            catch (Exception ex) when (IsDeviceConnectionError(ex)) { }
                            _lightController.Disconnect();
                        }
                    }
                    return (Port: string.Empty, Baud: 115200);
                }, token);
                token.ThrowIfCancellationRequested();
                if (light.Port.Length > 0)
                {
                    _lightReady = true;
                    PortComboBox.SelectedItem = light.Port;
                    BaudRateComboBox.SelectedItem = light.Baud;
                    _settingsService.Current.LastComPort = light.Port;
                    _settingsService.Current.LastBaudRate = light.Baud;
                    SaveDeviceSettings();
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (IsDeviceConnectionError(ex))
        {
            AddCommandLog("Devices", "ERR", "AUTO_CONNECT", ex.Message);
        }
        finally
        {
            if (!_isClosing)
            {
                RefreshCameraViscaStatusPanel();
                SetConnectionToggle(_lightController.IsConnected);
                RefreshLightUI();
                RefreshMotorUI();
                UpdateOperatorAvailability();
            }
        }
    }

    private static string[] FilterAutoConnectPorts(IEnumerable<string> rawPorts)
    {
        var bluetoothPorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
            if (key is not null)
            {
                foreach (var valueName in key.GetValueNames())
                {
                    if (valueName.Contains("Bth", StringComparison.OrdinalIgnoreCase))
                    {
                        if (key.GetValue(valueName) is string comName && !string.IsNullOrWhiteSpace(comName))
                        {
                            bluetoothPorts.Add(comName.Trim());
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall back to scanning all reported ports if registry cannot be read.
        }

        return rawPorts
            .Where(port => !bluetoothPorts.Contains(port))
            .ToArray();
    }

    private static bool IsDeviceConnectionError(Exception ex) => ex is IOException
        or UnauthorizedAccessException or InvalidOperationException or TimeoutException or ArgumentException;

    private void SaveDeviceSettings()
    {
        try { _settingsService.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { AddCommandLog("Devices", "ERR", "SAVE_SETTINGS", ex.Message); }
    }

    private void UpdateOperatorAvailability()
    {
        foreach (var button in CameraToolbar.Children.OfType<Button>())
            if (button.Tag?.ToString() is not ("CAP" or "REC" or "REVIEW")) button.IsEnabled = (_cameraReady || _maintenanceMode) && !_cameraCommandInProgress;
        ReviewLatestButton.IsEnabled = _recentCaptures.Count > 0;
        ZoomSlider.IsEnabled = (_cameraReady || _maintenanceMode) && !_cameraCommandInProgress;
        LightPowerToggle.IsEnabled = IsSerialConnected;
        MotorToggleButton.IsEnabled = IsSerialConnected;
        UpdateOperatorReadiness();
    }

    private void ApplyOperatorView()
    {
        var visibility = _maintenanceMode ? Visibility.Visible : Visibility.Collapsed;
        LanguageComboBox.Visibility = LanguageLabelText.Visibility = Visibility.Visible;
        foreach (var element in new UIElement[] { LightConnectionCard, SystemInfoCard,
            VideoDeviceSettings, VideoStatusText, HomeCameraConnectionPanel,
            CameraConnectionCard, CameraGeneralCard, CameraRegisterCard,
            CameraStatusRefreshButton, CameraSettingsPageSubtitleText,
            DiagnosticsCard, CommandLogCard, StatusGuideCard, AboutGuideCard,
            LastCommandPanel, CameraOverlayBadge }) element.Visibility = visibility;
        VideoDeviceSettingsRow.Height = _maintenanceMode ? GridLength.Auto : new GridLength(0);
        VideoConnectionRow.Height = _maintenanceMode ? GridLength.Auto : new GridLength(0);
        CameraGeneralRow.Height = GridLength.Auto;
        VideoPlaceholderTitle.Text = T("Đang chuẩn bị hình ảnh", "Preparing video");
        VideoPlaceholderText.Text = T("Kiểm tra nguồn và cáp thiết bị nếu hình ảnh chưa xuất hiện.", "Check device power and cables if video does not appear.");
        VideoPlaceholderHint.Visibility = Visibility.Collapsed;
        LiveCameraSubtitleText.Visibility = Visibility.Collapsed;
        if (!_maintenanceMode)
        {
            QuickStartGuideText.Text = T("1. Bật nguồn thiết bị và mở ứng dụng. Hình ảnh và điều khiển sẽ tự sẵn sàng.\n2. Chọn nguồn sáng và bật ON khi cần.\n3. Điều chỉnh Zoom, Focus và độ sáng.\n4. Nhấn CAP để chụp, xem lại ảnh trong mục Ảnh / Lưu trữ.",
                "1. Power on the device and open the app. Video and controls prepare automatically.\n2. Select a light and turn it on when needed.\n3. Adjust zoom, focus and exposure.\n4. Press CAP to capture and review images in Image Storage.");
            TroubleshootingGuideText.Text = T("Chưa có hình hoặc chưa điều khiển được: kiểm tra nguồn và cáp thiết bị. Ứng dụng sẽ tự thử lại khi thiết bị sẵn sàng. Đóng các phần mềm khác đang sử dụng camera. Nếu vẫn không hoạt động, liên hệ người phụ trách thiết bị.",
                "If video or controls are unavailable, check device power and cables. The app retries automatically when devices are ready. Close other camera applications. Contact the equipment operator if the problem continues.");
            GuidePageSubtitleText.Text = T("Hướng dẫn sử dụng và cấu hình chụp", "Operating instructions and capture profiles");
        }
        UpdateOperatorAvailability();
        ApplyOperatorLabels();
        _settingsLayoutKey = string.Empty;
        ApplyResponsiveLayout(ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ForwardDisplayAction(nameof(Window_PreviewKeyDown), sender, e)) return;
        if (e.Key == Key.F12 && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            if (!_maintenanceMode)
            {
                _maintenanceMode = true;
                _deviceRetryTimer.Stop();
                await Task.WhenAny(_deviceTask, Task.Delay(300));
            }
            else
            {
                _maintenanceMode = false;
                _deviceRetryTimer.Start();
            }
            ApplyLanguage(_settingsService.Current.UiLanguage);
            if (!_maintenanceMode) QueueDeviceConnection();
            return;
        }

        await HandleOperatorShortcutAsync(e);
    }

    private void MinimizeWindowButton_Click(object sender, RoutedEventArgs e) => (_controllerWindow ?? this).WindowState = WindowState.Minimized;
    private void CloseWindowButton_Click(object sender, RoutedEventArgs e)
    {
        var controller = _controllerWindow ?? this;
        if (controller._isClosing)
        {
            controller._closeAfterVideoStop = true;
            Application.Current?.Shutdown();
            return;
        }
        controller.Close();
    }
    private void NavigationBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not (System.Windows.Controls.Border or System.Windows.Controls.Grid)) return;
        if (e.ClickCount == 2)
        {
            var monitor = DisplayMonitor.GetAll().FirstOrDefault(item => item.Name == _displayName);
            if (monitor is not null) FitDisplay(monitor);
        }
    }
}
