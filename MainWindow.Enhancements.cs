using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace H08Multispectral;

public partial class MainWindow
{
    private DispatcherTimer? _toastTimer;
    private DispatcherTimer? _lightSafetyTimer;
    private int _lightSafetyRemainingSeconds;
    private bool _lightSafetyWarned;
    private bool _sequenceCaptureInProgress;
    private readonly Stack<BitmapSource> _inlineUndoStack = new();
    private readonly Stack<BitmapSource> _inlineRedoStack = new();
    private Point? _cropStartPoint;
    private bool _isCroppingDrag;

    private static int? ParseWavelengthNm(string? lightId)
    {
        if (string.IsNullOrWhiteSpace(lightId)) return null;
        var digits = new string(lightId.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var nm) ? nm : null;
    }

    private static bool IsInfraredChannel(LightChannel? channel)
        => ParseWavelengthNm(channel?.Id) is >= 780;

    private static bool IsUvChannel(LightChannel? channel)
        => ParseWavelengthNm(channel?.Id) is > 0 and < 400;

    private void AutoSyncIrCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _settingsService.Current.AutoSyncIrFilter = AutoSyncIrCheckBox.IsChecked == true;
        SaveDeviceSettings();
    }

    private void OnLightActivated(LightChannel? channel)
    {
        if (channel is null) return;
        StartLightSafetyTimer(channel);
        _ = SyncIrFilterForLightAsync(channel);
    }

    private void StartLightSafetyTimer(LightChannel channel)
    {
        var baseMinutes = _settingsService.Current.LightAutoOffMinutes;
        if (baseMinutes <= 0)
        {
            StopLightSafetyTimer();
            return;
        }

        // UV LEDs (< 400 nm) get a stricter 3-minute safety ceiling.
        var maxSeconds = IsUvChannel(channel) ? Math.Min(180, baseMinutes * 60) : baseMinutes * 60;
        _lightSafetyRemainingSeconds = maxSeconds;
        _lightSafetyWarned = false;
        UpdateLightSafetyBadge(IsUvChannel(channel));

        _lightSafetyTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _lightSafetyTimer.Stop();
        _lightSafetyTimer.Tick -= LightSafetyTimer_Tick;
        _lightSafetyTimer.Tick += LightSafetyTimer_Tick;
        _lightSafetyTimer.Start();
    }

    private void StopLightSafetyTimer()
    {
        _lightSafetyTimer?.Stop();
        _lightSafetyRemainingSeconds = 0;
        _lightSafetyWarned = false;
        if (LightSafetyCountdownBadge is not null)
        {
            LightSafetyCountdownBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void LightSafetyTimer_Tick(object? sender, EventArgs e)
    {
        if (activeLight is null || !IsSerialConnected)
        {
            StopLightSafetyTimer();
            return;
        }

        _lightSafetyRemainingSeconds--;
        if (_lightSafetyRemainingSeconds <= 15 && !_lightSafetyWarned && _lightSafetyRemainingSeconds > 0)
        {
            _lightSafetyWarned = true;
            ShowToast(T($"⚠ Đèn {activeLight.ShortName} sẽ tự tắt bảo vệ sau {_lightSafetyRemainingSeconds} giây.",
                $"⚠ Light {activeLight.ShortName} will auto-shutoff in {_lightSafetyRemainingSeconds}s."), isWarning: true);
        }

        if (_lightSafetyRemainingSeconds <= 0)
        {
            var turnedOffName = activeLight.ShortName;
            StopLightSafetyTimer();
            AllOffLights();
            ShowToast(T($"🛡 Đã tự động tắt đèn ({turnedOffName}) để bảo vệ LED & mẫu vật.",
                $"🛡 Auto-shutoff triggered ({turnedOffName}) to protect LED & sample."), isWarning: true);
            return;
        }

        UpdateLightSafetyBadge(IsUvChannel(activeLight));
    }

    private void UpdateLightSafetyBadge(bool isUv)
    {
        if (LightSafetyCountdownBadge is null || LightSafetyCountdownText is null) return;
        var span = TimeSpan.FromSeconds(Math.Max(0, _lightSafetyRemainingSeconds));
        var tag = isUv ? "UV " : string.Empty;
        LightSafetyCountdownText.Text = T($"🛡 Tự tắt bảo vệ {tag}sau {span:mm\\:ss}", $"🛡 {tag}Safety auto-off in {span:mm\\:ss}");
        LightSafetyCountdownText.Foreground = _lightSafetyRemainingSeconds <= 20
            ? BrushFromResource("WarningBrush")
            : BrushFromResource("MutedTextBrush");
        LightSafetyCountdownBadge.Visibility = Visibility.Visible;
    }

    private async Task SyncIrFilterForLightAsync(LightChannel channel)
    {
        if (!_settingsService.Current.AutoSyncIrFilter || !_cameraReady || _cameraCommandInProgress)
        {
            return;
        }

        var desiredIcr = IsInfraredChannel(channel);
        if (_cameraIcrEnabled == desiredIcr)
        {
            return;
        }

        try
        {
            SetCameraCommandBusy(true);
            var result = await _cameraController.SetICRAsync(desiredIcr);
            _cameraIcrEnabled = desiredIcr;
            ApplyCameraResult(result);
            ShowToast(desiredIcr
                ? T($"🔄 Đã tự mở kính lọc IR cho đèn {channel.ShortName}.", $"🔄 Auto-enabled IR filter for {channel.ShortName}.")
                : T($"🔄 Đã đóng kính lọc IR cho kênh {channel.ShortName}.", $"🔄 Auto-closed IR filter for {channel.ShortName}."));
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or UnauthorizedAccessException)
        {
            AddCommandLog("Camera", "WARN", "AUTO_ICR", ex.Message);
        }
        finally
        {
            SetCameraCommandBusy(false);
        }
    }

    private void SaveCaptureMetadata(string imagePath, string? lightId, string? sampleId, BitmapSource frame)
    {
        var channel = _lightChannels.FirstOrDefault(c => string.Equals(c.Id, lightId, StringComparison.OrdinalIgnoreCase));
        var meta = new CaptureMetadata
        {
            FileName = Path.GetFileName(imagePath),
            CapturedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            SampleId = sampleId ?? string.Empty,
            Operator = _currentUser,
            LightId = lightId ?? "NO_LIGHT",
            LightName = channel?.DisplayName ?? (lightId ?? "No Light"),
            ZoomPercent = (int)Math.Round(ZoomSlider.Value),
            IcrEnabled = _cameraIcrEnabled,
            MotorOn = _motorController.IsMotorOn,
            Resolution = $"{frame.PixelWidth}×{frame.PixelHeight}",
            ProfileName = (QuickProfileComboBox.SelectedItem as CaptureProfile)?.Name ?? string.Empty
        };
        CaptureMetadata.SaveForImage(imagePath, meta);
    }

    private void ToggleVideoRecording()
    {
        try
        {
            if (_videoCapture.IsRecording)
            {
                var savedPath = _videoCapture.StopRecording();
                UpdateRecordingButtonVisual();
                if (!string.IsNullOrWhiteSpace(savedPath))
                {
                    SetStatusSuccess(T($"Đã lưu video: {Path.GetFileName(savedPath)}", $"Saved video: {Path.GetFileName(savedPath)}"));
                    ShowToast(T($"🎥 Đã lưu video: {Path.GetFileName(savedPath)}", $"🎥 Saved video: {Path.GetFileName(savedPath)}"));
                }
                return;
            }

            var sampleId = SampleIdTextBox?.Text?.Trim();
            var dir = string.IsNullOrWhiteSpace(sampleId)
                ? _imageManager.CaptureDirectory
                : Path.Combine(_imageManager.CaptureDirectory, new string(sampleId.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()));
            var lightPart = _lightController.ConfirmedLightId ?? activeLight?.Id ?? "VIDEO";
            var baseName = $"VID_{DateTime.Now:yyyyMMdd_HHmmss}_{lightPart}";
            var recordingPath = _videoCapture.StartRecording(dir, baseName);
            UpdateRecordingButtonVisual();
            SetStatusInfo(T($"Đang ghi video: {Path.GetFileName(recordingPath)}", $"Recording video: {Path.GetFileName(recordingPath)}"));
            ShowToast(T("🎥 Bắt đầu ghi video phiên quét mẫu...", "🎥 Video recording started..."));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            SetStatusError(ex.Message);
            ShowToast(ex.Message, isWarning: true);
        }
    }

    private void UpdateRecordingButtonVisual()
    {
        if (RecordVideoButton is null) return;
        if (_videoCapture.IsRecording)
        {
            var elapsed = _videoCapture.RecordingElapsed;
            RecordVideoButton.Content = $"● {elapsed:mm\\:ss}";
            RecordVideoButton.Background = new SolidColorBrush(Color.FromRgb(185, 28, 28));
            RecordVideoButton.BorderBrush = new SolidColorBrush(Color.FromRgb(248, 113, 113));
        }
        else
        {
            RecordVideoButton.Content = UiText.Text("Quay video");
            RecordVideoButton.ClearValue(Control.BackgroundProperty);
            RecordVideoButton.ClearValue(Control.BorderBrushProperty);
        }
    }

    private void ExportSampleReportButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(ExportSampleReportButton_Click), sender, e)) return;
        ExportMultispectralReport(null);
    }

    internal async Task RestoreCaptureSetupAsync(CaptureMetadata meta)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(meta.SampleId) && SampleIdTextBox is not null)
            {
                SampleIdTextBox.Text = meta.SampleId;
            }

            if (!string.IsNullOrWhiteSpace(meta.LightId) && meta.LightId != "NO_LIGHT")
            {
                var targetChannel = _lightChannels.FirstOrDefault(c => string.Equals(c.Id, meta.LightId, StringComparison.OrdinalIgnoreCase));
                if (targetChannel is not null)
                {
                    selectedLight = targetChannel;
                    if (IsSerialConnected)
                    {
                        _lightController.TurnOn(targetChannel.Id);
                        if (activeLight is not null && !ReferenceEquals(activeLight, targetChannel)) activeLight.IsOn = false;
                        targetChannel.IsOn = true;
                        activeLight = targetChannel;
                        StartLightSafetyTimer(targetChannel);
                    }
                    RefreshLightUI();
                }
            }

            if (_cameraReady && !_cameraCommandInProgress)
            {
                SynchronizeZoomControls(meta.ZoomPercent);
                await _cameraController.SetZoomPositionAsync(meta.ZoomPercent);
                if (_cameraIcrEnabled != meta.IcrEnabled)
                {
                    await _cameraController.SetICRAsync(meta.IcrEnabled);
                    _cameraIcrEnabled = meta.IcrEnabled;
                }
            }

            ShowToast(T($"↺ Đã khôi phục thông số ({meta.LightId} • Zoom {meta.ZoomPercent}%).",
                $"↺ Restored capture setup ({meta.LightId} • Zoom {meta.ZoomPercent}%)."));
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or UnauthorizedAccessException)
        {
            ShowToast(ex.Message, isWarning: true);
        }
    }

    internal void ExportMultispectralReport(string? preferredImagePath)
    {
        try
        {
            var sampleId = SampleIdTextBox?.Text?.Trim();
            List<string> targetImages;

            if (!string.IsNullOrWhiteSpace(preferredImagePath) && File.Exists(preferredImagePath))
            {
                var folder = Path.GetDirectoryName(preferredImagePath)!;
                if (!string.Equals(Path.GetFullPath(folder).TrimEnd('\\'), Path.GetFullPath(_imageManager.CaptureDirectory).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    targetImages = Directory.EnumerateFiles(folder, "*.png", SearchOption.TopDirectoryOnly)
                        .OrderBy(File.GetCreationTime)
                        .ToList();
                    if (string.IsNullOrWhiteSpace(sampleId)) sampleId = Path.GetFileName(folder);
                }
                else
                {
                    targetImages = _recentCaptures.Select(c => c.Path).Where(File.Exists).ToList();
                }
            }
            else if (!string.IsNullOrWhiteSpace(sampleId))
            {
                var safeSample = new string(sampleId.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
                var sampleDir = Path.Combine(_imageManager.CaptureDirectory, safeSample);
                targetImages = Directory.Exists(sampleDir)
                    ? Directory.EnumerateFiles(sampleDir, "*.png", SearchOption.AllDirectories).OrderBy(File.GetCreationTime).ToList()
                    : _recentCaptures.Select(c => c.Path).Where(File.Exists).ToList();
            }
            else
            {
                targetImages = _recentCaptures.Select(c => c.Path).Where(File.Exists).ToList();
            }

            var reportPath = ReportExportService.ExportSampleReport(targetImages, sampleId, _currentUser, _settingsService.Current.UiLanguage == "en");
            ReportExportService.OpenReportInBrowser(reportPath);
            ShowToast(T($"📄 Đã xuất và mở phiếu báo cáo ({targetImages.Count} ảnh).", $"📄 Exported report ({targetImages.Count} images)."));
            SetStatusSuccess(T($"Đã xuất báo cáo: {Path.GetFileName(reportPath)}", $"Exported report: {Path.GetFileName(reportPath)}"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            ShowToast(ex.Message, isWarning: true);
            SetStatusError(ex.Message);
        }
    }

    private void SwitchThemeButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(SwitchThemeButton_Click), sender, e)) return;
        var nextTheme = ThemeManager.IsDark ? "Light" : "Dark";
        ThemeManager.Apply(nextTheme);
        _settingsService.Current.Theme = nextTheme;
        SaveDeviceSettings();
        UpdateThemeButtonLabel();
        RefreshLightUI();
        RefreshMotorUI();
        UpdateOperatorReadiness();
        RefreshCameraViscaStatusPanel();
        foreach (var display in _displayWindows.ToArray())
        {
            display.UpdateThemeButtonLabel();
            display.RefreshLightUI();
            display.RefreshMotorUI();
            display.UpdateOperatorReadiness();
            display.RefreshCameraViscaStatusPanel();
        }
        ShowToast(nextTheme == "Dark"
            ? T("Đã chuyển sang chế độ Tối (phòng lab).", "Switched to Dark Mode.")
            : T("Đã chuyển sang chế độ Sáng.", "Switched to Light Mode."));
    }

    private void UpdateThemeButtonLabel()
    {
        if (SwitchThemeButton is null) return;
        SwitchThemeButton.Content = ThemeManager.IsDark
            ? T("☀ Sáng", "☀ Light")
            : T("🌙 Tối", "🌙 Dark");
        SwitchThemeButton.ToolTip = T("Chuyển giao diện Sáng / Tối (phòng lab)", "Switch Light / Dark theme");
        UpdateRoleControls();
    }

    private void UpdateRoleControls()
    {
        if (EngineerModeToggleButton is null) return;
        var isAdmin = _settingsService.Current.Accounts.Any(a =>
            string.Equals(a.Username, _currentUser, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.Role, "Admin", StringComparison.OrdinalIgnoreCase))
            || string.Equals(_currentUser, "admin", StringComparison.OrdinalIgnoreCase);

        EngineerModeToggleButton.Visibility = isAdmin && _controllerWindow is null ? Visibility.Visible : Visibility.Collapsed;
        EngineerModeToggleButton.IsChecked = _maintenanceMode;
        EngineerModeToggleButton.Content = T("⚙ Kỹ thuật", "⚙ Engineer");
        if (SwitchAccountButton is not null)
        {
            SwitchAccountButton.Visibility = _controllerWindow is null ? Visibility.Visible : Visibility.Collapsed;
            SwitchAccountButton.ToolTip = T($"Đang dùng: {_currentUser} • Nhấn để đổi tài khoản", $"Signed in: {_currentUser} • Click to switch account");
        }
    }

    private async void EngineerModeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_controllerWindow is not null) return;
        _maintenanceMode = EngineerModeToggleButton.IsChecked == true;
        if (_maintenanceMode)
        {
            _deviceRetryTimer.Stop();
            await _deviceTask;
        }
        else
        {
            _deviceRetryTimer.Start();
        }
        ApplyLanguage(_settingsService.Current.UiLanguage);
        if (!_maintenanceMode) QueueDeviceConnection();
        UpdateRoleControls();
        ShowToast(_maintenanceMode
            ? T("Đã bật chế độ Kỹ thuật (COM, VISCA, Chẩn đoán).", "Engineer Mode enabled (COM, VISCA, Diagnostics).")
            : T("Đã chuyển về chế độ Vận hành tinh gọn.", "Switched to streamlined Operator Mode."));
    }

    private void SwitchAccountButton_Click(object sender, RoutedEventArgs e)
    {
        if (_controllerWindow is not null) return;
        _settingsService.Current.AutoLoginOperator = false;
        SaveDeviceSettings();
        var login = new LoginWindow(_settingsService);
        Application.Current.MainWindow = login;
        login.Show();
        Close();
    }

    private void GridOverlayToggle_Changed(object sender, RoutedEventArgs e)
    {
        var visible = GridOverlayToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LiveVideoGridOverlay.Visibility = visible;
        foreach (var display in _displayWindows.ToArray())
        {
            display.LiveVideoGridOverlay.Visibility = visible;
            display.GridOverlayToggle.IsChecked = GridOverlayToggle.IsChecked;
        }
    }

    private void TriggerCaptureFlash()
    {
        RunFlash(CaptureFlashOverlay);
        foreach (var display in _displayWindows.ToArray())
        {
            RunFlash(display.CaptureFlashOverlay);
        }
    }

    private static void RunFlash(UIElement overlay)
    {
        var anim = new DoubleAnimation(0.55, 0.0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        overlay.BeginAnimation(OpacityProperty, anim);
    }

    private void ShowToast(string message, bool showReviewAction = false, bool isWarning = false)
    {
        if (ToastBanner is null || ToastMessageText is null) return;
        ToastMessageText.Text = message;
        ToastAccentDot.Fill = new SolidColorBrush(isWarning ? Color.FromRgb(245, 158, 11) : Color.FromRgb(34, 197, 94));
        ToastActionButton.Content = T("Xem ngay", "View");
        ToastActionButton.Visibility = showReviewAction ? Visibility.Visible : Visibility.Collapsed;
        ToastBanner.Visibility = Visibility.Visible;

        _toastTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.8) };
        _toastTimer.Stop();
        _toastTimer.Tick -= ToastTimer_Tick;
        _toastTimer.Tick += ToastTimer_Tick;
        _toastTimer.Start();
    }

    private void ToastTimer_Tick(object? sender, EventArgs e)
    {
        _toastTimer?.Stop();
        if (ToastBanner is not null)
        {
            ToastBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void ShortcutHelpButton_Click(object sender, RoutedEventArgs e)
    {
        var message = T(
            "PHÍM TẮT VẬN HÀNH NHANH\n\n" +
            "• Space / F9 : Chụp ảnh ngay\n" +
            "• F : Giữ hình / Tiếp tục hình (Freeze)\n" +
            "• A : Lấy nét tự động (Auto Focus)\n" +
            "• G : Bật / tắt lưới căn chỉnh 3×3\n" +
            "• + / - : Phóng to / Thu nhỏ Zoom\n" +
            "• Ctrl + 1..5 : Chuyển nhanh giữa 5 tab\n" +
            "• Ctrl + Z / Y : Hoàn tác / Làm lại (trong trình chỉnh ảnh)\n" +
            "• F1 : Mở bảng phím tắt này",
            "KEYBOARD SHORTCUTS\n\n" +
            "• Space / F9 : Capture image\n" +
            "• F : Freeze / Unfreeze live video\n" +
            "• A : Auto Focus\n" +
            "• G : Toggle 3×3 alignment grid\n" +
            "• + / - : Zoom in / out\n" +
            "• Ctrl + 1..5 : Switch between tabs\n" +
            "• Ctrl + Z / Y : Undo / Redo (in image editor)\n" +
            "• F1 : Show this shortcut guide");

        MessageBox.Show(this, message, T("Phím tắt vận hành", "Keyboard Shortcuts"), MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async Task HandleOperatorShortcutAsync(KeyEventArgs e)
    {
        // Ignore single-key shortcuts while typing in text/combo inputs.
        var focused = Keyboard.FocusedElement;
        var isTyping = focused is TextBoxBase or PasswordBox;

        if (e.Key == Key.F1)
        {
            e.Handled = true;
            ShortcutHelpButton_Click(this, new RoutedEventArgs());
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.D1: SelectTab("Home"); e.Handled = true; return;
                case Key.D2: SelectTab("CameraSettings"); e.Handled = true; return;
                case Key.D3: SelectTab("Review"); e.Handled = true; return;
                case Key.D4: SelectTab("ImageStorage"); e.Handled = true; return;
                case Key.D5: SelectTab("Guide"); e.Handled = true; return;
                case Key.Z when ImageStorageTabContent.Visibility == Visibility.Visible:
                    InlineUndo();
                    e.Handled = true;
                    return;
                case Key.Y when ImageStorageTabContent.Visibility == Visibility.Visible:
                    InlineRedo();
                    e.Handled = true;
                    return;
            }
        }

        if (isTyping || Keyboard.Modifiers != ModifierKeys.None) return;

        switch (e.Key)
        {
            case Key.F9:
            case Key.Space when HomeTabContent.Visibility == Visibility.Visible && focused is not ButtonBase:
                if (CaptureVideoButton.IsEnabled)
                {
                    CaptureImageFromToolbar();
                    e.Handled = true;
                }
                break;
            case Key.G when HomeTabContent.Visibility == Visibility.Visible:
                GridOverlayToggle.IsChecked = GridOverlayToggle.IsChecked != true;
                e.Handled = true;
                break;
            case Key.F when HomeTabContent.Visibility == Visibility.Visible && _cameraReady && !_cameraCommandInProgress:
                e.Handled = true;
                try
                {
                    var result = await ToggleCameraFreezeAsync();
                    ApplyCameraResult(result);
                    ShowToast(_cameraFreezeEnabled ? T("Đã giữ hình.", "Video frozen.") : T("Đã tiếp tục hình.", "Video resumed."));
                }
                catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or UnauthorizedAccessException)
                {
                    SetStatusError(ex.Message);
                }
                break;
            case Key.A when HomeTabContent.Visibility == Visibility.Visible && _cameraReady && !_cameraCommandInProgress:
                e.Handled = true;
                try
                {
                    ApplyCameraResult(await _cameraController.AutoFocusAsync());
                    ShowToast(T("Đã kích hoạt lấy nét tự động.", "Auto focus triggered."));
                }
                catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or UnauthorizedAccessException)
                {
                    SetStatusError(ex.Message);
                }
                break;
            case Key.OemPlus:
            case Key.Add:
                if (HomeTabContent.Visibility == Visibility.Visible && ZoomSlider.IsEnabled)
                {
                    ZoomPlusButton_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                }
                break;
            case Key.OemMinus:
            case Key.Subtract:
                if (HomeTabContent.Visibility == Visibility.Visible && ZoomSlider.IsEnabled)
                {
                    ZoomMinusButton_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                }
                break;
        }
    }

    private async void SequenceCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(SequenceCaptureButton_Click), sender, e)) return;
        if (_sequenceCaptureInProgress) return;

        if (_videoCapture.LatestFrame is null)
        {
            ShowToast(T("Chưa có khung hình video để chụp chuỗi.", "No video frame available for sequence capture."), isWarning: true);
            return;
        }

        _sequenceCaptureInProgress = true;
        SequenceCaptureButton.IsEnabled = false;
        var originalContent = SequenceCaptureButton.Content;
        SequenceCaptureButton.Content = T("⏳ Đang chụp...", "⏳ Capturing...");

        try
        {
            var sampleId = SampleIdTextBox?.Text?.Trim();
            if (string.IsNullOrWhiteSpace(sampleId))
            {
                sampleId = $"SEQ_{DateTime.Now:yyyyMMdd_HHmmss}";
            }

            if (!IsSerialConnected)
            {
                // Fallback when light controller is disconnected: capture a single frame into sample folder.
                var frame = _videoCapture.LatestFrame;
                if (frame is not null)
                {
                    var path = _imageManager.SaveImage(frame, null, sampleId);
                    _lastCapturedImagePath = path;
                    _lastCaptureThumbnail = frame;
                    _imageManager.AddRecentImage(path);
                    RefreshRecentCaptures();
                    RefreshEditorImages();
                    RefreshCaptureFeedback();
                    TriggerCaptureFlash();
                    ShowToast(T($"Bộ đèn chưa kết nối — đã chụp 1 ảnh vào thư mục {sampleId}.", $"Light controller offline — saved 1 image to {sampleId}."), showReviewAction: true, isWarning: true);
                }
                return;
            }

            // Standard multispectral sequence: White -> UV 365nm -> IR 870nm (filtered to available channels).
            string[] preferredOrder = { "WHITE_DIRECT", "365", "870" };
            var channels = preferredOrder
                .Select(id => _lightChannels.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase)))
                .Where(c => c is not null)
                .Cast<LightChannel>()
                .ToList();

            if (channels.Count == 0 && _lightChannels.Count > 0)
            {
                channels.AddRange(_lightChannels.Take(3));
            }

            var capturedCount = 0;
            foreach (var channel in channels)
            {
                await SyncIrFilterForLightAsync(channel);
                _lightController.TurnOn(channel.Id);
                SetStatusInfo(T($"Đang chụp chuỗi: {channel.DisplayName}...", $"Sequence capturing: {channel.DisplayName}..."));
                // Wait for real Arduino RX confirmation (fallback timeout 800ms) + brief sensor exposure settle.
                await _lightController.WaitForLightConfirmationAsync(channel.Id, 800);
                await Task.Delay(160);

                var frame = _videoCapture.LatestFrame;
                if (frame is null) continue;

                var path = _imageManager.SaveImage(frame, channel.Id, sampleId);
                SaveCaptureMetadata(path, channel.Id, sampleId, frame);
                _lastCapturedImagePath = path;
                _lastCaptureThumbnail = frame;
                _imageManager.AddRecentImage(path);
                TriggerCaptureFlash();
                capturedCount++;
            }

            _lightController.TurnOffAll();
            RefreshRecentCaptures();
            RefreshEditorImages();
            RefreshCaptureFeedback();
            ShowToast(T($"Hoàn tất chụp chuỗi {capturedCount} bước sóng → {sampleId}", $"Captured {capturedCount} wavelengths → {sampleId}"), showReviewAction: true);
            SetStatusSuccess(T($"Đã chụp chuỗi {capturedCount} ảnh vào thư mục {sampleId}.", $"Sequence captured {capturedCount} images to {sampleId}."));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            SetStatusError($"Sequence capture failed: {ex.Message}");
            ShowToast(ex.Message, isWarning: true);
        }
        finally
        {
            SequenceCaptureButton.Content = originalContent;
            SequenceCaptureButton.IsEnabled = true;
            _sequenceCaptureInProgress = false;
        }
    }

    private void PushInlineUndoState(BitmapSource state)
    {
        _inlineUndoStack.Push(state);
        _inlineRedoStack.Clear();
    }

    private void InlineUndoButton_Click(object sender, RoutedEventArgs e) => InlineUndo();
    private void InlineRedoButton_Click(object sender, RoutedEventArgs e) => InlineRedo();

    private void InlineUndo()
    {
        if (_inlineUndoStack.Count == 0 || _inlineEditedImage is null)
        {
            ShowToast(T("Không có bước trước để hoàn tác.", "Nothing to undo."), isWarning: true);
            return;
        }

        _inlineRedoStack.Push(_inlineEditedImage);
        _inlineBaseImage = _inlineUndoStack.Pop();
        _inlineEditedImage = _inlineBaseImage;
        ResetInlineEditorSliders();
        UpdateInlineEditorPreview();
        ShowToast(T("Đã hoàn tác chỉnh sửa.", "Undid last edit."));
    }

    private void InlineRedo()
    {
        if (_inlineRedoStack.Count == 0 || _inlineEditedImage is null)
        {
            ShowToast(T("Không có bước để làm lại.", "Nothing to redo."), isWarning: true);
            return;
        }

        _inlineUndoStack.Push(_inlineEditedImage);
        _inlineBaseImage = _inlineRedoStack.Pop();
        _inlineEditedImage = _inlineBaseImage;
        ResetInlineEditorSliders();
        UpdateInlineEditorPreview();
        ShowToast(T("Đã làm lại chỉnh sửa.", "Redid edit."));
    }

    private void InlineAutoEnhanceButton_Click(object sender, RoutedEventArgs e)
    {
        if (_inlineEditedImage is null) return;
        ApplyInlineTransform(img => _imageEditorService.AutoEnhanceClahe(img), T("Đã cân bằng tương phản tự động (CLAHE).", "Applied Auto Enhance (CLAHE)."));
        ShowToast(T("Đã cân bằng tương phản tự động (CLAHE).", "Applied Auto Enhance (CLAHE)."));
    }

    private void InlineCompareOriginal_Down(object sender, MouseButtonEventArgs e)
    {
        if (_inlineOriginalImage is not null)
        {
            InlineEditorImage.Source = _inlineOriginalImage;
        }
    }

    private void InlineCompareOriginal_Up(object sender, MouseButtonEventArgs e)
    {
        if (_inlineEditedImage is not null)
        {
            InlineEditorImage.Source = _inlineEditedImage;
        }
    }

    private void InlineCompareOriginal_Leave(object sender, MouseEventArgs e)
    {
        if (_inlineEditedImage is not null && InlineEditorImage.Source != _inlineEditedImage)
        {
            InlineEditorImage.Source = _inlineEditedImage;
        }
    }

    private void InlineCropToggleButton_Changed(object sender, RoutedEventArgs e)
    {
        var active = InlineCropToggleButton.IsChecked == true;
        InlineCropCanvas.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        InlineCropRect.Visibility = Visibility.Collapsed;
        InlineEditorImage.Cursor = active ? Cursors.Cross : Cursors.Arrow;
        _isCroppingDrag = false;
        _cropStartPoint = null;
        if (active)
        {
            ShowToast(T("Kéo khung trên ảnh để cắt vùng cần giữ lại.", "Drag on the image to select the crop area."));
        }
    }

    private void InlineEditorImage_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (InlineCropToggleButton.IsChecked != true || _inlineEditedImage is null) return;
        var pos = e.GetPosition(InlineEditorImage);
        _cropStartPoint = pos;
        _isCroppingDrag = true;
        InlineEditorImage.CaptureMouse();
        Canvas.SetLeft(InlineCropRect, pos.X);
        Canvas.SetTop(InlineCropRect, pos.Y);
        InlineCropRect.Width = 0;
        InlineCropRect.Height = 0;
        InlineCropRect.Visibility = Visibility.Visible;
        e.Handled = true;
    }

    private void InlineEditorImage_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isCroppingDrag || _cropStartPoint is not { } start) return;
        var pos = e.GetPosition(InlineEditorImage);
        var x = Math.Clamp(Math.Min(start.X, pos.X), 0, InlineEditorImage.ActualWidth);
        var y = Math.Clamp(Math.Min(start.Y, pos.Y), 0, InlineEditorImage.ActualHeight);
        var right = Math.Clamp(Math.Max(start.X, pos.X), 0, InlineEditorImage.ActualWidth);
        var bottom = Math.Clamp(Math.Max(start.Y, pos.Y), 0, InlineEditorImage.ActualHeight);
        Canvas.SetLeft(InlineCropRect, x);
        Canvas.SetTop(InlineCropRect, y);
        InlineCropRect.Width = Math.Max(0, right - x);
        InlineCropRect.Height = Math.Max(0, bottom - y);
    }

    private void InlineEditorImage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isCroppingDrag || _cropStartPoint is not { } start || _inlineEditedImage is null) return;
        _isCroppingDrag = false;
        InlineEditorImage.ReleaseMouseCapture();

        var end = e.GetPosition(InlineEditorImage);
        var actualW = InlineEditorImage.ActualWidth;
        var actualH = InlineEditorImage.ActualHeight;
        if (actualW > 1 && actualH > 1)
        {
            var left = Math.Clamp(Math.Min(start.X, end.X), 0, actualW);
            var top = Math.Clamp(Math.Min(start.Y, end.Y), 0, actualH);
            var width = Math.Clamp(Math.Max(start.X, end.X), 0, actualW) - left;
            var height = Math.Clamp(Math.Max(start.Y, end.Y), 0, actualH) - top;

            if (width >= 12 && height >= 12)
            {
                var scaleX = _inlineEditedImage.PixelWidth / actualW;
                var scaleY = _inlineEditedImage.PixelHeight / actualH;
                var cropRect = new Int32Rect(
                    (int)Math.Round(left * scaleX),
                    (int)Math.Round(top * scaleY),
                    Math.Max(1, (int)Math.Round(width * scaleX)),
                    Math.Max(1, (int)Math.Round(height * scaleY)));

                ApplyInlineTransform(img => _imageEditorService.CropImage(img, cropRect), T("Đã cắt ảnh.", "Image cropped."));
                ShowToast(T($"Đã cắt ảnh ({cropRect.Width} × {cropRect.Height} px).", $"Cropped ({cropRect.Width} × {cropRect.Height} px)."));
            }
        }

        InlineCropToggleButton.IsChecked = false;
        e.Handled = true;
    }
}
