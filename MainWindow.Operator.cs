using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace H08Multispectral;

public partial class MainWindow
{
    private string? _lastCapturedImagePath;
    private BitmapSource? _lastCaptureThumbnail;
    private readonly Dictionary<FrameworkElement, string> _operatorLabels = new();

    private void InitializeOperatorWorkspace()
    {
        ReviewImages.SetImages(_recentCaptures);
        ReviewImages.EditImageRequested += (_, path) =>
        {
            var controller = _controllerWindow ?? this;
            controller.LoadInlineEditorImage(path);
            SelectTab("ImageStorage");
            controller.SynchronizeDisplayWindows();
        };
        ReviewImages.RestoreSetupRequested += (_, meta) =>
        {
            var controller = _controllerWindow ?? this;
            _ = controller.RestoreCaptureSetupAsync(meta);
            SelectTab("Home");
        };
        ReviewImages.ExportReportRequested += (_, path) =>
        {
            var controller = _controllerWindow ?? this;
            controller.ExportMultispectralReport(path);
        };
        if (AutoSyncIrCheckBox is not null)
        {
            AutoSyncIrCheckBox.IsChecked = _settingsService.Current.AutoSyncIrFilter;
        }
        UpdateRoleControls();
        QuickProfileComboBox.ItemsSource = _captureProfiles;
        if (_captureProfiles.Count > 0)
            QuickProfileComboBox.SelectedItem = _captureProfiles.FirstOrDefault(profile => profile.Name == _settingsService.Current.LastCaptureProfileName)
                ?? _captureProfiles.FirstOrDefault(profile => !profile.IsTemplate) ?? _captureProfiles[0];
        ApplyOperatorLabels();
        UpdateThemeButtonLabel();
        RefreshCaptureFeedback();
        UpdateOperatorReadiness();
    }

    private void AddProfileTemplates()
    {
        if (_controllerWindow is not null || _captureProfiles.Count > 0) return;
        _captureProfiles.Add(new CaptureProfile { Name = "Mẫu • Ánh sáng trắng", LightId = "WHITE_DIRECT", IsTemplate = true });
        _captureProfiles.Add(new CaptureProfile { Name = "Mẫu • UV 365 nm", LightId = "365", IsTemplate = true });
        _captureProfiles.Add(new CaptureProfile { Name = "Mẫu • Hồng ngoại 870 nm", LightId = "870", IsTemplate = true });
    }

    private void ReviewLatestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_synchronizingSharedUi) return;
        SelectTab("Review");
        if ((_controllerWindow ?? this)._lastCapturedImagePath is { } path) ReviewImages.OpenImage(path);
        else ReviewImages.OpenLatest();
    }

    private void OpenReview(string path)
    {
        var display = (MainWindow)InteractionDisplay;
        display.SelectTab("Review");
        display.ReviewImages.OpenImage(path);
    }

    private void ApplyQuickProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(ApplyQuickProfileButton_Click), sender, e)) return;
        if (QuickProfileComboBox.SelectedItem is not CaptureProfile profile) return;
        CaptureProfileComboBox.SelectedItem = profile;
        if (profile.IsTemplate)
        {
            ProfileNameTextBox.Text = profile.ToString().Replace("Mẫu • ", string.Empty).Replace("Template • ", string.Empty);
            ProfileLightComboBox.SelectedItem = _lightChannels.FirstOrDefault(light => light.Id == profile.LightId);
            ((MainWindow)InteractionDisplay).SelectTab("Guide");
            SetStatusInfo(UiText.Text("Đây là cấu hình mẫu. Chỉnh thông số với thiết bị thực tế rồi lưu để sử dụng."));
            return;
        }
        // Reuse the same guarded command path as the profile editor.
        ApplyProfileButton_Click(ApplyProfileButton, new RoutedEventArgs());
    }

    private void QuickProfileComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ForwardDisplayAction(nameof(QuickProfileComboBox_SelectionChanged), sender, e)) return;
        RefreshQuickProfileState();
        if (IsLoaded && QuickProfileComboBox.SelectedItem is CaptureProfile profile)
        {
            _settingsService.Current.LastCaptureProfileName = profile.Name;
            SaveDeviceSettings();
        }
    }

    private void RefreshQuickProfileState()
    {
        if (ApplyQuickProfileButton is null) return;
        var profile = QuickProfileComboBox.SelectedItem as CaptureProfile;
        ApplyQuickProfileButton.Content = profile?.IsTemplate == true ? UiText.Text("Thiết lập") : UiText.Text("Áp dụng");
        ApplyQuickProfileButton.IsEnabled = profile is not null && !_cameraCommandInProgress;
        QuickProfileComboBox.ToolTip = profile?.IsTemplate == true
            ? UiText.Text("Cấu hình mẫu chưa thiết lập. Cần lưu thông số với thiết bị thực tế trước khi áp dụng.")
            : UiText.Text("Chọn cấu hình công việc đã lưu rồi nhấn Áp dụng.");
    }

    private void SynchronizeZoomControls(int value)
    {
        var previous = _isApplyingProfile;
        _isApplyingProfile = true;
        try { ZoomSlider.Value = value; SettingsZoomSlider.Value = value; }
        finally { _isApplyingProfile = previous; }
    }

    private string CameraOperationFeedback(CameraCommandResult result)
    {
        var command = _cameraController.LastCommandName;
        if (result.Command.StartsWith("CAMERA CONNECT")) return UiText.Text("Điều khiển camera đã sẵn sàng.");
        if (result.Command.StartsWith("CAMERA DISCONNECT")) return UiText.Text("Đã ngắt điều khiển camera.");
        if (command.StartsWith("CAM_Zoom")) return UiText.Text("Đã điều chỉnh độ phóng đại.");
        if (command == "CAM_Focus_Auto") return UiText.Text("Đã bật lấy nét tự động.");
        if (command == "CAM_Focus_Manual") return UiText.Text("Đã bật lấy nét tay.");
        if (command.StartsWith("CAM_Focus")) return UiText.Text("Đã điều chỉnh lấy nét.");
        if (command.Contains("Freeze")) return _cameraFreezeEnabled ? UiText.Text("Đã giữ hình.") : UiText.Text("Đã tiếp tục hình.");
        if (command.Contains("WB")) return UiText.Text("Đã cập nhật cân bằng trắng.");
        return UiText.Text("Đã áp dụng điều chỉnh camera.");
    }

    private void RefreshCaptureFeedback()
    {
        var controller = _controllerWindow ?? this;
        if (LastCaptureImage is null) return;
        LastCaptureImage.Source = controller._lastCaptureThumbnail;
        LastCaptureButton.Visibility = controller._lastCapturedImagePath is null ? Visibility.Collapsed : Visibility.Visible;
        LastCaptureButton.ToolTip = UiText.Text("Ảnh vừa lưu. Chạm để xem, phóng to hoặc so sánh.");
    }

    private void UpdateOperatorReadiness()
    {
        if (OperatorReadinessText is null) return;
        var controller = _controllerWindow ?? this;
        var hasVideo = controller._videoCapture.LatestFrame is not null;
        OperatorReadinessText.Text = hasVideo && controller._cameraReady ? UiText.Text("Sẵn sàng")
            : hasVideo ? UiText.Text("Đang chuẩn bị điều khiển") : UiText.Text("Đang chờ hình ảnh");
        OperatorReadinessText.Foreground = BrushFromResource(hasVideo && controller._cameraReady ? "ActiveLightBrush" : "WarningBrush");
        OperatorReadinessText.ToolTip = hasVideo && controller._cameraReady ? UiText.Text("Hình ảnh và điều khiển camera đã sẵn sàng.")
            : UiText.Text("Kiểm tra nguồn, cáp thiết bị và đóng phần mềm khác đang sử dụng camera. App sẽ tự thử lại.");
        foreach (var button in CameraToolbar.Children.OfType<Button>())
        {
            var tag = button.Tag?.ToString();
            if (tag is not ("CAP" or "REC" or "AF" or "FRZ" or "REVIEW")) button.Visibility = Visibility.Collapsed;
            ToolTipService.SetShowOnDisabled(button, true);
            if (tag == "REC")
            {
                button.IsEnabled = hasVideo;
                if (!controller._videoCapture.IsRecording)
                {
                    button.Content = UiText.Text("Quay video");
                }
                button.ToolTip = hasVideo ? UiText.Text("Ghi hoặc dừng ghi video phiên quét mẫu (MP4).") : UiText.Text("Chưa có hình để ghi video.");
            }
            if (tag == "AF") button.ToolTip = controller._cameraReady ? UiText.Text("Camera tự điều chỉnh độ nét.") : UiText.Text("Đang chờ camera sẵn sàng. Kiểm tra nguồn và cáp thiết bị.");
            if (tag == "FRZ")
            {
                button.Content = controller._cameraFreezeEnabled ? UiText.Text("Tiếp tục hình") : UiText.Text("Giữ hình");
                button.ToolTip = controller._cameraReady ? UiText.Text("Giữ hoặc tiếp tục hình từ camera.") : UiText.Text("Đang chờ camera sẵn sàng.");
            }
        }
        CaptureVideoButton.ToolTip = hasVideo ? UiText.Text("Chụp và lưu ảnh đang xem.") : UiText.Text("Chưa có hình để chụp. Kiểm tra nguồn và cáp camera.");
        RefreshQuickProfileState();
        LightPowerToggle.ToolTip = controller.IsSerialConnected ? UiText.Text("Bật hoặc tắt kênh sáng đã chọn.") : UiText.Text("Bộ đèn chưa sẵn sàng. Kiểm tra nguồn và cáp; app sẽ tự tìm lại.");
        MotorToggleButton.ToolTip = controller.IsSerialConnected ? UiText.Text("Bật hoặc tắt motor kính lọc.") : UiText.Text("Chưa tìm thấy bộ điều khiển motor. Kiểm tra nguồn và cáp thiết bị.");
        ToolTipService.SetShowOnDisabled(LightPowerToggle, true);
        ToolTipService.SetShowOnDisabled(MotorToggleButton, true);
        ToolTipService.SetShowOnDisabled(ZoomSlider, true);
        ZoomSlider.ToolTip = controller._cameraReady ? UiText.Text("Kéo để thay đổi độ phóng đại.") : UiText.Text("Camera đang được chuẩn bị. Kiểm tra nguồn và cáp thiết bị.");
    }

    private void UpdateLightConfirmationText()
    {
        if (LightStateBanner is null) return;
        var controller = _controllerWindow ?? this;
        var lights = controller._lightController;
        var desired = controller.activeLight;
        if (!controller.IsSerialConnected)
        {
            LightStateBanner.Text = UiText.Text("Bộ đèn chưa sẵn sàng");
            LightStateBanner.Foreground = BrushFromResource("MutedTextBrush");
        }
        else if (lights.LightConfirmationPending)
        {
            LightStateBanner.Text = desired is null ? UiText.Text("Đang chờ xác nhận tắt đèn") : UiText.Text($"Đang chờ xác nhận: {desired.DisplayName}");
            LightStateBanner.Foreground = BrushFromResource("WarningBrush");
        }
        else if (lights.HasConfirmedLightState && lights.ConfirmedLightId is { } id)
        {
            LightStateBanner.Text = UiText.Text($"Đang bật: {_lightChannels.FirstOrDefault(light => light.Id == id)?.DisplayName ?? id}");
            LightStateBanner.Foreground = BrushFromResource("ActiveLightBrush");
        }
        else
        {
            LightStateBanner.Text = lights.HasConfirmedLightState ? UiText.Text("Chưa bật đèn") : UiText.Text("Chưa xác nhận trạng thái đèn");
            LightStateBanner.Foreground = BrushFromResource("MutedTextBrush");
        }
    }

    private string OperatorFeedback(string message)
    {
        if (_maintenanceMode) return message;
        return message switch
        {
            "Image captured successfully." => UiText.Text("Đã lưu ảnh. Chạm ảnh thu nhỏ để xem lại."),
            "Image loaded." => UiText.Text("Đã mở ảnh để chỉnh sửa."),
            "Recent captures refreshed." => UiText.Text("Đã cập nhật ảnh chụp."),
            "Storage settings saved." => UiText.Text("Đã lưu tùy chọn lưu ảnh."),
            "All lights off." => UiText.Text("Đã gửi yêu cầu tắt tất cả đèn."),
            "Motor is ON" => UiText.Text("Đã yêu cầu bật motor kính lọc."),
            "Motor is OFF" => UiText.Text("Đã yêu cầu tắt motor kính lọc."),
            "A camera command is already in progress." => UiText.Text("Camera đang xử lý. Vui lòng chờ trong giây lát."),
            _ when message.StartsWith("Selected:") => UiText.Text("Đã chọn: ") + message[9..].Trim(),
            _ when message.StartsWith("Turned on:") => UiText.Text("Đã yêu cầu bật: ") + message[10..].Trim(),
            _ when message.StartsWith("Turned off:") => UiText.Text("Đã yêu cầu tắt: ") + message[11..].Trim(),
            _ when message.StartsWith("Zoom ") => UiText.Text("Đã điều chỉnh độ phóng đại."),
            _ when message.StartsWith("Focus auto") => UiText.Text("Đã bật lấy nét tự động."),
            _ when message.StartsWith("Focus manual") => UiText.Text("Đã bật lấy nét tay."),
            _ when message.StartsWith("Freeze ") => _cameraFreezeEnabled ? UiText.Text("Đã giữ hình.") : UiText.Text("Đã tiếp tục hình."),
            _ when message.StartsWith("CAMERA ") => UiText.Text("Đã cập nhật camera."),
            _ => message
        };
    }

    private static readonly Dictionary<string, string> VietnameseOperatorLabels = new()
    {
        ["Zoom"] = "Phóng đại", ["Focus"] = "Lấy nét", ["Focus Mode"] = "Chế độ lấy nét",
        ["AF Mode"] = "Tự lấy nét", ["Sensitivity"] = "Độ nhạy", ["Position"] = "Vị trí", ["Near Limit"] = "Giới hạn gần",
        ["Spot X"] = "Vùng nét X", ["White Balance"] = "Cân bằng trắng", ["R Gain"] = "Màu đỏ", ["B Gain"] = "Màu xanh",
        ["Exposure"] = "Phơi sáng", ["Shutter"] = "Tốc độ màn trập", ["Iris"] = "Khẩu độ", ["Gain dB"] = "Độ khuếch đại", ["Gain Limit"] = "Giới hạn khuếch đại",
        ["Exp Comp"] = "Bù sáng", ["Bright"] = "Độ sáng", ["Image Processing"] = "Chất lượng hình ảnh",
        ["High Resolution"] = "Độ phân giải cao", ["Visibility Enhancer"] = "Tăng chi tiết", ["Highlight Comp"] = "Giảm chói",
        ["High Sensitivity"] = "Độ nhạy cao", ["B/W"] = "Đen trắng", ["Aperture"] = "Độ nét biên", ["Aperture Level"] = "Mức nét biên",
        ["Defog"] = "Giảm sương", ["Noise Reduction"] = "Giảm nhiễu", ["2D NR"] = "Nhiễu 2D", ["3D NR"] = "Nhiễu 3D",
        ["Chroma"] = "Độ đậm màu", ["Gamma Mode"] = "Chế độ tương phản", ["IR / ICR"] = "Hồng ngoại / bộ lọc",
        ["Auto ICR"] = "Tự chuyển bộ lọc", ["Visible Mode"] = "Ánh sáng thường", ["IR 870 Mode"] = "Hồng ngoại 870 nm", ["IR 950 Mode"] = "Hồng ngoại 950 nm",
        ["Threshold"] = "Ngưỡng chuyển", ["Flip / Freeze / Stabilization"] = "Đảo, giữ và ổn định hình",
        ["Freeze"] = "Giữ hình", ["E-FLIP"] = "Lật dọc", ["LR Reverse"] = "Lật ngang", ["Image Stabilizer"] = "Chống rung",
        ["Preset / Memory"] = "Vị trí và thông số đã lưu", ["Preset No."] = "Số vị trí", ["Save Preset"] = "Lưu vị trí", ["Recall Preset"] = "Gọi vị trí",
        ["Custom Save"] = "Lưu mặc định", ["Custom Recall"] = "Gọi mặc định", ["Read Position"] = "Đọc vị trí", ["Read Pos"] = "Đọc vị trí",
        ["Zoom Stop"] = "Dừng phóng đại", ["Speed"] = "Tốc độ", ["Digital Mode"] = "Phóng đại số", ["Digital Zoom"] = "Bật phóng đại số",
        ["Near"] = "Nét gần", ["Far"] = "Nét xa", ["Stop"] = "Dừng", ["One Push"] = "Lấy nét một lần", ["One Push WB Trigger"] = "Cân bằng trắng một lần",
        ["Storage Settings"] = "Lưu ảnh", ["Capture Folder"] = "Thư mục ảnh", ["Browse"] = "Chọn thư mục", ["Open Folder"] = "Mở thư mục",
        ["Auto create date folder"] = "Chia thư mục theo ngày", ["Include active light ID in filename"] = "Ghi kênh sáng vào tên ảnh",
        ["Include timestamp in filename"] = "Ghi thời gian vào tên ảnh", ["Save Storage Settings"] = "Lưu tùy chọn",
        ["Refresh List"] = "Làm mới danh sách", ["Load Selected Image"] = "Mở ảnh đã chọn", ["Open Image..."] = "Chọn ảnh…",
        ["Load an image to edit"] = "Chọn ảnh để chỉnh sửa", ["No image loaded"] = "Chưa mở ảnh", ["View"] = "Xem ảnh", ["Transform"] = "Xoay và lật ảnh",
        ["Adjust"] = "Điều chỉnh", ["Reset Edits"] = "Bỏ các điều chỉnh", ["Export"] = "Lưu và xuất ảnh", ["Export Copy"] = "Xuất bản sao",
        ["Captured Images"] = "Ảnh đã chụp", ["Refresh"] = "Làm mới", ["Load Selected"] = "Mở ảnh đã chọn", ["Browse Image"] = "Chọn ảnh",
        ["Save"] = "Lưu", ["Save As"] = "Lưu thành", ["Reset"] = "Đặt lại", ["Fit"] = "Vừa khung", ["Reset View"] = "Vừa khung",
        ["Brightness"] = "Độ sáng", ["Contrast"] = "Tương phản", ["Sharpness"] = "Độ nét", ["Saturation"] = "Đậm màu", ["Gamma"] = "Tương phản vùng tối",
        ["Rotate Left"] = "Xoay trái", ["Rotate Right"] = "Xoay phải", ["Flip H"] = "Lật ngang", ["Flip V"] = "Lật dọc",
        ["Auto"] = "Tự động", ["Manual"] = "Chỉnh tay", ["Full Auto"] = "Hoàn toàn tự động", ["Normal"] = "Bình thường",
        ["ATW"] = "Cân bằng trắng liên tục", ["One Push WB"] = "Cân bằng trắng một lần", ["ICR"] = "Bộ lọc hồng ngoại",
        ["StableZoom"] = "Ổn định phóng đại", ["Super Res"] = "Tăng chi tiết phóng đại",
        ["Low"] = "Thấp", ["Middle"] = "Vừa", ["High"] = "Cao", ["Off"] = "Tắt", ["On"] = "Bật",
        ["Indoor"] = "Trong nhà", ["Outdoor"] = "Ngoài trời", ["Outdoor Auto"] = "Ngoài trời tự động",
        ["Shutter Priority"] = "Ưu tiên màn trập", ["Iris Priority"] = "Ưu tiên khẩu độ", ["Gain Priority"] = "Ưu tiên khuếch đại",
        ["Interval"] = "Theo chu kỳ", ["Zoom Trigger"] = "Khi đổi phóng đại", ["Max Shutter"] = "Màn trập tối đa", ["Min Shutter"] = "Màn trập tối thiểu",
        ["No captures yet"] = "Chưa có ảnh chụp", ["Preview filename"] = "Tên ảnh sẽ lưu", ["DIRECT"] = "CHIẾU THẲNG",
        ["LEFT OBLIQUE"] = "XIÊN TRÁI", ["RIGHT OBLIQUE"] = "XIÊN PHẢI", ["BACKLIGHT"] = "CHIẾU NGƯỢC", ["COAXIAL"] = "ĐỒNG TRỤC"
    };

    private void ApplyOperatorLabels()
    {
        if (HomeTabButton is null) return;
        UiText.Register(VietnameseOperatorLabels);
        HomeTabButton.Content = UiText.Text("Vận hành");
        CameraSettingsTabButton.Content = UiText.Text("Điều chỉnh");
        ImageStorageTabButton.Content = UiText.Text("Chỉnh ảnh");
        ReviewTabButton.Content = UiText.Text("Ảnh chụp");
        foreach (var element in SharedElements(this))
        {
            if (element is ComboBox or TextBox) element.MinHeight = 44;
            if (element is CheckBox) element.MinHeight = 40;
            if (element is Button { Tag: "CropMode" }) { element.Visibility = Visibility.Collapsed; continue; }
            string? current = element is TextBlock block ? block.Text : element is ContentControl control ? control.Content as string : null;
            if (current is null) continue;
            if (element is ComboBoxItem { Tag: "vi" or "en" }) continue;
            var original = current;
            if (_operatorLabels.TryGetValue(element, out var saved)
                && (VietnameseOperatorLabels.GetValueOrDefault(saved) == current || saved == current)) original = saved;
            if (!UiText.TryLabel(original, out var translated)) continue;
            _operatorLabels[element] = original;
            if (element is ComboBoxItem item)
            {
                // Keep protocol values separate from translated labels.
                item.Tag ??= original;
                item.Content = translated;
            }
            else if (element is TextBlock label) { label.Text = translated; label.TextWrapping = TextWrapping.Wrap; if (original == "Sharpness") label.Visibility = Visibility.Collapsed; }
            else if (element is ContentControl content) content.Content = translated;
        }
        foreach (var button in CameraToolbar.Children.OfType<Button>())
        {
            if (button.Tag?.ToString() == "CAP") { button.Content = UiText.Text("Chụp ảnh"); AutomationProperties.SetName(button, UiText.Text("Chụp ảnh")); }
            if (button.Tag?.ToString() == "AF") button.Content = UiText.Text("Tự lấy nét");
        }
        UpdateOperatorReadiness();
        InlineSharpnessSlider.Visibility = InlineSharpnessText.Visibility = Visibility.Collapsed;
        ProfileCaptureHintText.Text = UiText.Text("Lưu nguồn sáng, mức phóng đại, phơi sáng và cân bằng trắng đang chọn. Cấu hình mẫu cần được thiết lập trước khi áp dụng.");
        if (!_maintenanceMode)
        {
            QuickStartGuideText.Text = UiText.Text("1. Bật nguồn thiết bị và mở app; hình ảnh và điều khiển tự chuẩn bị.\n2. Chọn nguồn sáng rồi nhấn Bật đèn đã chọn khi cần.\n3. Điều chỉnh phóng đại hoặc nhấn Tự lấy nét.\n4. Nhấn Chụp ảnh để lưu; mở Ảnh chụp để xem lại, phóng to và so sánh.\n5. Mỗi màn có thể chọn trang và ảnh xem riêng.");
            CameraGuideText.Text = UiText.Text("Phóng đại để thay đổi vùng quan sát. Tự lấy nét giúp camera điều chỉnh độ nét; lấy nét tay nằm trong Điều chỉnh. Giữ hình dừng hình ảnh từ camera, Tiếp tục hình khôi phục xem trực tiếp. Phơi sáng và cân bằng trắng giúp điều chỉnh độ sáng và màu của mẫu.");
        }
        UiText.LocalizeTree(this);
        ReviewImages.SetLanguage(_settingsService.Current.UiLanguage);
        SwitchLanguageButton.Content = _settingsService.Current.UiLanguage == "en" ? "Tiếng Việt" : "English";
        SwitchLanguageButton.ToolTip = _settingsService.Current.UiLanguage == "en" ? "Switch to Vietnamese" : "Chuyển sang tiếng Anh";
        var previousSync = _synchronizingSharedUi;
        _synchronizingSharedUi = true;
        try
        {
            QuickProfileComboBox.Items.Refresh();
            CaptureProfileComboBox.Items.Refresh();
            ProfileLightComboBox.Items.Refresh();
        }
        finally { _synchronizingSharedUi = previousSync; }
        RefreshLightUI();
        RefreshMotorUI();
    }
}
