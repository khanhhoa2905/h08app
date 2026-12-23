using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace H08Multispectral;

public partial class OcrAnalysisControl : UserControl
{
    private sealed record SampleImageItem(string DisplayName, string FullPath);

    private readonly PassportOcrService _ocrService = new();
    private readonly DispatcherTimer _elapsedTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private SettingsService? _settingsService;
    private CancellationTokenSource? _runCts;
    private DateTime _runStartedUtc;
    private string _projectDir = string.Empty;
    private string? _selectedImagePath;
    private OcrRunResult? _lastResult;
    private string _activeLayer = "Original";
    private double _zoom = 1.0;
    private bool _isBusy;

    public event Action<string>? StatusNotification;

    public OcrAnalysisControl()
    {
        InitializeComponent();
        _elapsedTimer.Tick += ElapsedTimer_Tick;
        Unloaded += (_, _) => CancelActiveRun();
    }

    public void Configure(SettingsService settingsService, ObservableCollection<RecentImageItem> recentCaptures)
    {
        _settingsService = settingsService;
        CapturedImagesList.ItemsSource = recentCaptures;
        RefreshEnvironmentInfo();
        ApplyLanguage(settingsService.Current.UiLanguage);
    }

    public void SetLanguage(string language)
    {
        ApplyLanguage(language);
        if (_lastResult?.ResultJsonPath is { } jsonPath && File.Exists(jsonPath))
        {
            var reloaded = _ocrService.LoadResultJson(jsonPath);
            reloaded.ProcessLog = _lastResult.ProcessLog;
            ApplyResultToUi(reloaded, switchToOverlay: false);
        }
    }

    public void OpenImage(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return;
        }

        _selectedImagePath = Path.GetFullPath(imagePath);
        SelectedImagePathText.Text = _selectedImagePath;
        _lastResult = null;
        ResetResultDisplayForNewImage();
        UpdateLayerButtons();
        ShowLayer("Original");
    }

    public void CancelActiveRun()
    {
        try
        {
            _runCts?.Cancel();
        }
        catch
        {
            // Ignore cancellation race.
        }
        _ocrService.ShutdownWorker();
    }

    private void RefreshEnvironmentInfo()
    {
        var configuredDir = _settingsService?.Current.OcrProjectPath;
        _projectDir = _ocrService.ResolveProjectDirectory(configuredDir);

        var hasProject = PassportOcrService.IsValidProjectDir(_projectDir);
        var hasVenv = _ocrService.HasLocalVenv(_projectDir, _settingsService?.Current.OcrPythonPath);
        var activePython = _ocrService.ResolvePythonExecutable(_projectDir, _settingsService?.Current.OcrPythonPath);
        var en = UiText.Language == "en";

        if (!hasProject)
        {
            EnvStatusText.Text = en
                ? "OCR folder (passport_ocr_mentor) not found."
                : "Chưa tìm thấy thư mục code OCR (passport_ocr_mentor).";
            EnvStatusText.Foreground = (Brush)FindResource("ErrorBrush");
            OcrProjectPathText.Text = en ? "Click 'Select folder...' to locate run.py." : "Bấm 'Chọn thư mục...' để trỏ tới thư mục chứa run.py.";
            SetupVenvButton.IsEnabled = false;
        }
        else if (!hasVenv)
        {
            EnvStatusText.Text = en
                ? "Project found. Local .venv is not installed yet."
                : "Đã nhận diện code OCR. Chưa cài môi trường .venv (PaddleOCR).";
            EnvStatusText.Foreground = (Brush)FindResource("WarningBrush");
            OcrProjectPathText.Text = _projectDir;
            SetupVenvButton.IsEnabled = !_isBusy;
        }
        else
        {
            EnvStatusText.Text = en
                ? $"Ready ({activePython})"
                : $"Sẵn sàng ({activePython})";
            EnvStatusText.Foreground = (Brush)FindResource("ActiveLightBrush");
            OcrProjectPathText.Text = _projectDir;
            SetupVenvButton.IsEnabled = !_isBusy;
        }

        LoadSampleImageChoices();
    }

    private void LoadSampleImageChoices()
    {
        var samples = _ocrService.GetSampleImages(_projectDir)
            .Select(path => new SampleImageItem(Path.GetFileName(path), path))
            .ToList();
        SampleImageComboBox.ItemsSource = samples;
        if (samples.Count > 0 && SampleImageComboBox.SelectedIndex < 0)
        {
            SampleImageComboBox.SelectedIndex = 0;
        }
        UseSampleButton.IsEnabled = samples.Count > 0;
    }

    private void CapturedImagesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CapturedImagesList.SelectedItem is RecentImageItem item && File.Exists(item.Path))
        {
            OpenImage(item.Path);
        }
    }

    private void BrowseImageButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = UiText.Language == "en" ? "Select Image for OCR" : "Chọn ảnh để phân tích OCR",
            Filter = "Image Files (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|All Files (*.*)|*.*"
        };

        if (!string.IsNullOrWhiteSpace(_settingsService?.Current.CaptureFolderPath)
            && Directory.Exists(_settingsService.Current.CaptureFolderPath))
        {
            dialog.InitialDirectory = _settingsService.Current.CaptureFolderPath;
        }

        if (dialog.ShowDialog() == true)
        {
            CapturedImagesList.SelectedItem = null;
            OpenImage(dialog.FileName);
        }
    }

    private void UseSampleButton_Click(object sender, RoutedEventArgs e)
    {
        if (SampleImageComboBox.SelectedItem is SampleImageItem sample && File.Exists(sample.FullPath))
        {
            CapturedImagesList.SelectedItem = null;
            OpenImage(sample.FullPath);
        }
    }

    private void LoadJsonButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = UiText.Language == "en" ? "Open OCR result.json" : "Mở file kết quả result.json",
            Filter = "JSON Result (result.json;*.json)|*.json|All Files (*.*)|*.*"
        };

        var defaultOut = Path.Combine(_projectDir, "output");
        if (Directory.Exists(defaultOut))
        {
            dialog.InitialDirectory = defaultOut;
        }

        if (dialog.ShowDialog() != true) return;

        try
        {
            var loaded = _ocrService.LoadResultJson(dialog.FileName);
            if (!loaded.Success)
            {
                RunStatusText.Text = loaded.ErrorMessage;
                return;
            }

            if (!string.IsNullOrWhiteSpace(loaded.SourceImagePath) && File.Exists(loaded.SourceImagePath))
            {
                _selectedImagePath = loaded.SourceImagePath;
                SelectedImagePathText.Text = _selectedImagePath;
            }

            ApplyResultToUi(loaded, switchToOverlay: true);
            RunStatusText.Text = UiText.Language == "en"
                ? $"Loaded result from {Path.GetFileName(dialog.FileName)}."
                : $"Đã nạp kết quả từ {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception ex)
        {
            RunStatusText.Text = $"Lỗi đọc JSON: {ex.Message}";
        }
    }

    private void SelectOcrFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = UiText.Language == "en" ? "Select run.py inside passport_ocr_mentor" : "Chọn file run.py trong thư mục passport_ocr_mentor",
            Filter = "Python Entrypoint (run.py)|run.py|Python Files (*.py)|*.py"
        };

        if (Directory.Exists(_projectDir))
        {
            dialog.InitialDirectory = _projectDir;
        }

        if (dialog.ShowDialog() != true) return;

        var chosenDir = Path.GetDirectoryName(dialog.FileName) ?? string.Empty;
        if (!PassportOcrService.IsValidProjectDir(chosenDir))
        {
            MessageBox.Show(
                UiText.Language == "en" ? "Selected folder does not contain run.py." : "Thư mục vừa chọn không chứa run.py.",
                "OCR",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (_settingsService is not null)
        {
            _settingsService.Current.OcrProjectPath = chosenDir;
            _settingsService.Save();
        }

        RefreshEnvironmentInfo();
    }

    private async void SetupVenvButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        if (!PassportOcrService.IsValidProjectDir(_projectDir))
        {
            RefreshEnvironmentInfo();
            return;
        }

        var confirmMsg = UiText.Language == "en"
            ? $"Create Python virtual environment (.venv) and install PaddleOCR dependencies inside:\n{_projectDir}\n\nThis requires Internet access and may take a few minutes. Continue?"
            : $"Tạo môi trường Python (.venv) và cài đặt thư viện PaddleOCR trong:\n{_projectDir}\n\nQuá trình này cần Internet và có thể mất vài phút. Tiếp tục?";
        if (MessageBox.Show(confirmMsg, "OCR Python Setup", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        SetBusy(true, UiText.Language == "en" ? "Installing Python .venv & PaddleOCR..." : "Đang cài môi trường Python (.venv) và PaddleOCR...");
        ProcessLogTextBox.Clear();
        ResultTabControl.SelectedItem = ProcessLogTabItem;

        _runCts = new CancellationTokenSource();
        try
        {
            var (success, _, venvPython) = await _ocrService.SetupEnvironmentAsync(
                _projectDir,
                AppendLogLine,
                _runCts.Token);

            if (success && !string.IsNullOrWhiteSpace(venvPython) && _settingsService is not null)
            {
                _settingsService.Current.OcrPythonPath = venvPython;
                _settingsService.Save();
            }

            RunStatusText.Text = success
                ? (UiText.Language == "en" ? "Python .venv installed successfully!" : "Cài môi trường Python (.venv) thành công!")
                : (UiText.Language == "en" ? "Setup failed. Check Process Log." : "Cài đặt chưa thành công. Xem chi tiết ở tab Nhật ký chạy.");
            StatusNotification?.Invoke(RunStatusText.Text);
        }
        finally
        {
            _runCts?.Dispose();
            _runCts = null;
            SetBusy(false, RunStatusText.Text);
            RefreshEnvironmentInfo();
        }
    }

    private async void RunOcrButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;

        if (string.IsNullOrWhiteSpace(_selectedImagePath) || !File.Exists(_selectedImagePath))
        {
            var msg = UiText.Language == "en"
                ? "Please select a captured image or sample passport image first."
                : "Hãy chọn 1 ảnh đã chụp hoặc chọn ảnh mẫu hộ chiếu trước khi chạy.";
            RunStatusText.Text = msg;
            StatusNotification?.Invoke(msg);
            return;
        }

        var mode = GetSelectedMode();
        var rotate = GetSelectedRotation();
        var outputRoot = !string.IsNullOrWhiteSpace(_settingsService?.Current.CaptureFolderPath)
            ? Path.Combine(_settingsService.Current.CaptureFolderPath, "OCR_Results")
            : null;

        SetBusy(true, _ocrService.IsWorkerWarm
            ? (UiText.Language == "en"
                ? "Running OCR (worker warm — no model reload)..."
                : "Đang phân tích OCR (model đã nạp sẵn)...")
            : (UiText.Language == "en"
                ? "Starting OCR worker & loading models once (subsequent runs will be much faster)..."
                : "Đang khởi động worker & nạp model 1 lần (các lần chạy sau sẽ nhanh hơn nhiều)..."));
        ProcessLogTextBox.Clear();

        _runCts = new CancellationTokenSource();
        try
        {
            var result = await _ocrService.RunAnalysisAsync(
                _selectedImagePath,
                _projectDir,
                _settingsService?.Current.OcrPythonPath,
                mode,
                rotate,
                outputRoot,
                AppendLogLine,
                _runCts.Token);

            if (!result.Success)
            {
                _lastResult = result;
                ResultHeadlineText.Text = UiText.Language == "en" ? "OCR FAILED" : "CHẠY OCR THẤT BẠI";
                ResultSummaryText.Text = result.ErrorMessage;
                SetBannerStyle("CONFLICT");
                ResultTabControl.SelectedItem = ProcessLogTabItem;
                RunStatusText.Text = result.ErrorMessage;
                StatusNotification?.Invoke(result.ErrorMessage);
                return;
            }

            ApplyResultToUi(result, switchToOverlay: true);
            var doneText = UiText.Language == "en"
                ? $"OCR finished ({result.OverallStatus}) in {result.ElapsedSeconds:0.2f}s."
                : $"Hoàn tất OCR ({result.OverallStatus}) trong {result.ElapsedSeconds:0.2f} giây.";
            RunStatusText.Text = doneText;
            StatusNotification?.Invoke(doneText);
        }
        finally
        {
            _runCts?.Dispose();
            _runCts = null;
            SetBusy(false, RunStatusText.Text);
        }
    }

    private void CancelOcrButton_Click(object sender, RoutedEventArgs e)
    {
        CancelActiveRun();
    }

    private void OcrModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RotateOptionGrid is null) return;
        RotateOptionGrid.Visibility = GetSelectedMode() == PassportOcrMode.WholeImageOcrOnly
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void LayerButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string layer })
        {
            ShowLayer(layer);
        }
    }

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom / 1.25);

    private void ZoomInButton_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom * 1.25);

    private void ZoomResetButton_Click(object sender, RoutedEventArgs e) => SetZoom(1.0);

    private void ImageScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (OcrPreviewImage.Source is null) return;
        SetZoom(_zoom * (e.Delta > 0 ? 1.15 : 1.0 / 1.15));
        e.Handled = true;
    }

    private void CopyResultButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lastResult is null) return;

        var sb = new StringBuilder();
        sb.AppendLine($"Status: {_lastResult.OverallStatus}");
        sb.AppendLine($"Image: {_lastResult.SourceImagePath}");
        sb.AppendLine($"Elapsed: {_lastResult.ElapsedSeconds:0.2f}s");

        if (_lastResult.Fields.Count > 0)
        {
            sb.AppendLine();
            foreach (var row in _lastResult.Fields)
            {
                sb.AppendLine($"{row.FieldLabel}: VIZ={row.VizValue} | MRZ={row.MrzValue} | {row.StatusDisplay}");
            }
        }

        if (_lastResult.ParsedMrzLines.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("MRZ:");
            foreach (var line in _lastResult.ParsedMrzLines)
            {
                sb.AppendLine(line);
            }
        }
        else if (_lastResult.RawTextLines.Count > 0)
        {
            sb.AppendLine();
            foreach (var line in _lastResult.RawTextLines)
            {
                sb.AppendLine($"{line.Index:00}. [{line.ConfidenceText}] {line.Text}");
            }
        }

        Clipboard.SetText(sb.ToString());
        var copied = UiText.Language == "en" ? "Copied OCR summary to clipboard." : "Đã copy tóm tắt kết quả OCR vào clipboard.";
        RunStatusText.Text = copied;
        StatusNotification?.Invoke(copied);
    }

    private void OpenOutputFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dir = _lastResult?.OutputDirectory;
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
    }

    private void OpenReportButton_Click(object sender, RoutedEventArgs e)
    {
        var path = _lastResult?.ReadableReportPath ?? _lastResult?.ResultJsonPath;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
    }

    private void ApplyResultToUi(OcrRunResult result, bool switchToOverlay)
    {
        _lastResult = result;
        var en = UiText.Language == "en";

        ResultTimeText.Text = $"{result.ElapsedSeconds:0.2f}s";

        if (result.Mode == PassportOcrMode.WholeImageOcrOnly)
        {
            ResultHeadlineText.Text = en ? "OCR COMPLETED" : "HOÀN TẤT OCR TOÀN ẢNH";
            ResultSummaryText.Text = en
                ? $"Detected {result.RawTextLines.Count} text regions ({result.EngineName})."
                : $"Nhận diện được {result.RawTextLines.Count} vùng văn bản ({result.EngineName}).";
            SetBannerStyle("OCR_ONLY");
            FieldsComparisonGrid.ItemsSource = null;
            MrzLinesTextBox.Text = string.Empty;
            ChecksumsItemsControl.ItemsSource = null;
            NotesTextBox.Text = string.Join(Environment.NewLine, result.Notes);
            RawTextDataGrid.ItemsSource = result.RawTextLines;
            ResultTabControl.SelectedItem = RawTextTabItem;
        }
        else
        {
            var matchCount = result.Fields.Count(f => f.StatusCode == "MATCH");
            var conflictCount = result.Fields.Count(f => f.StatusCode == "CONFLICT");
            var missingCount = result.Fields.Count(f => f.StatusCode != "MATCH" && f.StatusCode != "CONFLICT");

            ResultHeadlineText.Text = result.OverallStatus switch
            {
                "MATCH" => en ? "MATCH — VERIFIED" : "KHỚP THÔNG TIN (MATCH)",
                "CONFLICT" => en ? "CONFLICT DETECTED" : "CÓ THÔNG TIN KHÁC NHAU (CONFLICT)",
                _ => en ? "UNREADABLE / INCOMPLETE" : "CHƯA ĐỦ CƠ SỞ ĐỐI CHIẾU (UNREADABLE)"
            };
            ResultSummaryText.Text = en
                ? $"{matchCount} matched · {conflictCount} conflict · {missingCount} missing · MRZ valid: {(result.MrzValid ? "Yes" : "No")}"
                : $"{matchCount} trường khớp · {conflictCount} khác nhau · {missingCount} thiếu dữ liệu · MRZ hợp lệ: {(result.MrzValid ? "Có" : "Không")}";
            SetBannerStyle(result.OverallStatus);

            FieldsComparisonGrid.ItemsSource = result.Fields;

            var mrzLines = result.ParsedMrzLines.Count > 0 ? result.ParsedMrzLines : result.RawMrzLines;
            MrzLinesTextBox.Text = mrzLines.Count > 0
                ? string.Join(Environment.NewLine, mrzLines)
                : (en ? "(No MRZ detected)" : "(Chưa đọc được dòng MRZ)");

            ChecksumsItemsControl.ItemsSource = result.Checks;
            NotesTextBox.Text = result.Notes.Count > 0
                ? string.Join(Environment.NewLine, result.Notes.Select(n => $"• {n}"))
                : (en ? "No issues detected in pipeline checks." : "Không phát hiện cảnh báo nào trong các kiểm tra hiện tại.");

            RawTextDataGrid.ItemsSource = result.RawTextLines;
            ResultTabControl.SelectedItem = ComparisonTabItem;
        }

        CopyResultButton.IsEnabled = true;
        OpenOutputFolderButton.IsEnabled = !string.IsNullOrWhiteSpace(result.OutputDirectory) && Directory.Exists(result.OutputDirectory);
        OpenReportButton.IsEnabled = !string.IsNullOrWhiteSpace(result.ReadableReportPath ?? result.ResultJsonPath);

        UpdateLayerButtons();
        if (switchToOverlay && !string.IsNullOrWhiteSpace(result.OverlayImagePath) && File.Exists(result.OverlayImagePath))
        {
            ShowLayer("Overlay");
        }
        else
        {
            ShowLayer(_activeLayer);
        }
    }

    private void ResetResultDisplayForNewImage()
    {
        var en = UiText.Language == "en";
        ResultHeadlineText.Text = en ? "READY TO ANALYZE" : "SẴN SÀNG PHÂN TÍCH";
        ResultSummaryText.Text = en
            ? "Click 'Run OCR Analysis' to run PaddleOCR on the selected image."
            : "Nhấn 'Chạy phân tích OCR' để chạy PaddleOCR trên ảnh đang chọn.";
        ResultTimeText.Text = string.Empty;
        SetBannerStyle("NEUTRAL");
        FieldsComparisonGrid.ItemsSource = null;
        MrzLinesTextBox.Text = string.Empty;
        ChecksumsItemsControl.ItemsSource = null;
        NotesTextBox.Text = string.Empty;
        RawTextDataGrid.ItemsSource = null;
        CopyResultButton.IsEnabled = false;
        OpenOutputFolderButton.IsEnabled = false;
        OpenReportButton.IsEnabled = false;
    }

    private void SetBannerStyle(string status)
    {
        var borderKey = status switch
        {
            "MATCH" => "ActiveLightBrush",
            "CONFLICT" => "ErrorBrush",
            "UNREADABLE" => "WarningBrush",
            "OCR_ONLY" => "InfoBrush",
            _ => "BorderBrushDark"
        };

        var titleKey = status switch
        {
            "MATCH" => "ActiveLightBrush",
            "CONFLICT" => "ErrorBrush",
            "UNREADABLE" => "WarningBrush",
            "OCR_ONLY" => "InfoBrush",
            _ => "PrimaryTextBrush"
        };

        ResultBannerBorder.BorderBrush = (Brush)FindResource(borderKey);
        ResultBannerBorder.BorderThickness = status == "NEUTRAL" ? new Thickness(1) : new Thickness(2);
        ResultHeadlineText.Foreground = (Brush)FindResource(titleKey);
    }

    private void UpdateLayerButtons()
    {
        LayerOriginalButton.IsEnabled = !string.IsNullOrWhiteSpace(_selectedImagePath) && File.Exists(_selectedImagePath);
        LayerPageDetectButton.IsEnabled = !string.IsNullOrWhiteSpace(_lastResult?.PageDetectImagePath) && File.Exists(_lastResult.PageDetectImagePath);
        LayerOverlayButton.IsEnabled = !string.IsNullOrWhiteSpace(_lastResult?.OverlayImagePath) && File.Exists(_lastResult.OverlayImagePath);
        LayerMrzButton.IsEnabled = !string.IsNullOrWhiteSpace(_lastResult?.MrzCropPath) && File.Exists(_lastResult.MrzCropPath);
        LayerVizButton.IsEnabled = !string.IsNullOrWhiteSpace(_lastResult?.VizCropPath) && File.Exists(_lastResult.VizCropPath);
    }

    private void ShowLayer(string layer)
    {
        var path = layer switch
        {
            "PageDetect" => _lastResult?.PageDetectImagePath,
            "Overlay" => _lastResult?.OverlayImagePath,
            "Mrz" => _lastResult?.MrzCropPath,
            "Viz" => _lastResult?.VizCropPath,
            _ => _selectedImagePath
        };

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            layer = "Original";
            path = _selectedImagePath;
        }

        _activeLayer = layer;
        LayerOriginalButton.IsChecked = layer == "Original";
        LayerPageDetectButton.IsChecked = layer == "PageDetect";
        LayerOverlayButton.IsChecked = layer == "Overlay";
        LayerMrzButton.IsChecked = layer == "Mrz";
        LayerVizButton.IsChecked = layer == "Viz";

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            OcrPreviewImage.Source = null;
            EmptyImagePlaceholderText.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            var bitmap = LoadFrozenBitmap(path);
            OcrPreviewImage.Source = bitmap;
            EmptyImagePlaceholderText.Visibility = Visibility.Collapsed;
            SetZoom(1.0);
            ActiveLayerInfoText.Text = $"{Path.GetFileName(path)}  •  {bitmap.PixelWidth}×{bitmap.PixelHeight} px";
        }
        catch (Exception ex)
        {
            OcrPreviewImage.Source = null;
            EmptyImagePlaceholderText.Visibility = Visibility.Visible;
            ActiveLayerInfoText.Text = $"Không mở được ảnh: {ex.Message}";
        }
    }

    private static BitmapImage LoadFrozenBitmap(string path)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        bitmap.UriSource = new Uri(Path.GetFullPath(path), UriKind.Absolute);
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private void SetZoom(double value)
    {
        _zoom = Math.Clamp(value, 0.25, 6.0);
        PreviewScaleTransform.ScaleX = _zoom;
        PreviewScaleTransform.ScaleY = _zoom;
        ZoomPercentText.Text = $"{Math.Round(_zoom * 100)}%";
    }

    private void SetBusy(bool busy, string statusText)
    {
        _isBusy = busy;
        RunOcrButton.IsEnabled = !busy;
        SetupVenvButton.IsEnabled = !busy && PassportOcrService.IsValidProjectDir(_projectDir);
        BrowseImageButton.IsEnabled = !busy;
        LoadJsonButton.IsEnabled = !busy;
        SelectOcrFolderButton.IsEnabled = !busy;
        CancelOcrButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        OcrProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        RunStatusText.Text = statusText;

        if (busy)
        {
            _runStartedUtc = DateTime.UtcNow;
            _elapsedTimer.Start();
        }
        else
        {
            _elapsedTimer.Stop();
        }
    }

    private void ElapsedTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isBusy) return;
        var sec = (DateTime.UtcNow - _runStartedUtc).TotalSeconds;
        ResultTimeText.Text = $"{sec:0.0}s...";
    }

    private void AppendLogLine(string line)
    {
        Dispatcher.BeginInvoke(() =>
        {
            ProcessLogTextBox.AppendText(line + Environment.NewLine);
            ProcessLogTextBox.ScrollToEnd();
        });
    }

    private PassportOcrMode GetSelectedMode()
    {
        var tag = (OcrModeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        return string.Equals(tag, "WholeImageOcrOnly", StringComparison.OrdinalIgnoreCase)
            ? PassportOcrMode.WholeImageOcrOnly
            : PassportOcrMode.PassportVizMrz;
    }

    private int GetSelectedRotation()
    {
        var tag = (RotateComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        return int.TryParse(tag, out var deg) ? deg : 0;
    }

    private void ApplyLanguage(string language)
    {
        var en = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase);

        OcrTitleText.Text = en ? "Passport OCR Analysis" : "Phân tích OCR Hộ chiếu";
        OcrSubtitleText.Text = en
            ? "Run PaddleOCR to extract VIZ & MRZ and compare 7 fields on captured or local images."
            : "Chạy PaddleOCR đọc VIZ, MRZ và đối chiếu 7 trường trên ảnh đã chụp hoặc ảnh từ máy.";
        CapturedListLabel.Text = en ? "Recent captured images" : "Ảnh đã chụp gần đây";
        BrowseImageButton.Content = en ? "Open Image..." : "Mở ảnh...";
        LoadJsonButton.Content = en ? "Open result.json" : "Mở result.json";
        SampleImageLabel.Text = en ? "Or pick a sample image (MIDV-500)" : "Hoặc chọn ảnh mẫu (MIDV-500)";
        UseSampleButton.Content = en ? "Select" : "Chọn";
        SelectedImageCaption.Text = en ? "Selected image:" : "Ảnh đang chọn:";
        if (string.IsNullOrWhiteSpace(_selectedImagePath))
        {
            SelectedImagePathText.Text = en ? "No image selected" : "Chưa chọn ảnh";
        }
        OcrModeLabel.Text = en ? "Analysis mode" : "Chế độ phân tích";
        ModePassportItem.Content = en ? "Passport Comparison (VIZ + MRZ)" : "Đối chiếu hộ chiếu (VIZ + MRZ)";
        ModeOcrOnlyItem.Content = en ? "Whole-image OCR (Free text)" : "OCR toàn ảnh (văn bản tự do)";
        RotateLabel.Text = en ? "Rotate before OCR:" : "Xoay trước khi OCR:";
        RunOcrButton.Content = en ? "▶ Run OCR Analysis" : "▶ Chạy phân tích OCR";
        CancelOcrButton.Content = en ? "Stop" : "Dừng";
        EnvHeaderText.Text = en ? "Python OCR Environment" : "Môi trường Python OCR";
        SelectOcrFolderButton.Content = en ? "Select Folder..." : "Chọn thư mục...";
        SetupVenvButton.Content = en ? "Setup .venv" : "Cài .venv";

        LayerOriginalButton.Content = en ? "Original" : "Ảnh gốc";
        LayerPageDetectButton.Content = en ? "Page Detect" : "Phát hiện trang";
        LayerOverlayButton.Content = en ? "OCR Overlay" : "Overlay OCR";
        LayerMrzButton.Content = en ? "MRZ Crop" : "Vùng MRZ";
        LayerVizButton.Content = en ? "VIZ Crop" : "Vùng VIZ";
        ZoomResetButton.Content = en ? "Fit" : "Vừa khung";
        EmptyImagePlaceholderText.Text = en
            ? "Select a captured photo or sample passport on the left, then click 'Run OCR Analysis'."
            : "Chọn 1 ảnh chụp bên trái hoặc ảnh mẫu hộ chiếu, rồi nhấn 'Chạy phân tích OCR'.";

        ComparisonTabItem.Header = en ? "Comparison (7 fields)" : "Đối chiếu (7 trường)";
        RawTextTabItem.Header = en ? "OCR Text" : "Văn bản OCR";
        ProcessLogTabItem.Header = en ? "Process Log" : "Nhật ký chạy";
        MrzLinesHeader.Text = en ? "MRZ Lines (TD3)" : "Hai dòng MRZ (TD3)";
        ChecksumsHeader.Text = en ? "MRZ Checksums" : "Kiểm tra Checksum MRZ";
        NotesHeader.Text = en ? "Notes & Warnings" : "Ghi chú & Cảnh báo";
        CopyResultButton.Content = en ? "Copy Summary" : "Copy kết quả";
        OpenOutputFolderButton.Content = en ? "Open Folder" : "Mở thư mục";
        OpenReportButton.Content = en ? "Open Report" : "Mở báo cáo";

        if (FieldsComparisonGrid.Columns.Count >= 4)
        {
            FieldsComparisonGrid.Columns[0].Header = en ? "Field" : "Trường";
            FieldsComparisonGrid.Columns[1].Header = "VIZ";
            FieldsComparisonGrid.Columns[2].Header = "MRZ";
            FieldsComparisonGrid.Columns[3].Header = en ? "Status" : "Kết quả";
        }
        if (RawTextDataGrid.Columns.Count >= 3)
        {
            RawTextDataGrid.Columns[1].Header = en ? "Recognized Text" : "Nội dung nhận diện";
            RawTextDataGrid.Columns[2].Header = en ? "Conf." : "Tin cậy";
        }

        RefreshEnvironmentInfo();
    }
}
