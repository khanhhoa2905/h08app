using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenCvSharp;

namespace H08Multispectral;

public partial class IpiAnalysisControl : UserControl
{
    private readonly IpiAnalyzerService _ipiService = new();
    private readonly DispatcherTimer _liveTuneTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private SettingsService? _settingsService;
    private CancellationTokenSource? _activeCts;

    private string? _selectedImagePath;
    private System.Windows.Rect? _normalizedRoi;
    private Mat? _cachedGrayMat;
    private BitmapSource? _originalBitmap;
    private BitmapSource? _roiSourceBitmap;
    private BitmapSource? _decodedBitmap;
    private BitmapSource? _fftBitmap;
    private string? _lastSavedFolder;

    private double? _manualFx;
    private double? _manualFy;
    private string _viewMode = "Original";
    private double _zoom = 1.0;
    private bool _isBusy;
    private bool _isSweepRunning;
    private bool _suppressSliderEvents;
    private bool _suppressCandidateSelection;
    private bool _pendingSingleRerun;
    private bool _pendingSwitchToDecoded;

    private bool _isDrawingRoi;
    private System.Windows.Point _roiStartPoint;

    public event Action<string>? StatusNotification;

    public IpiAnalysisControl()
    {
        InitializeComponent();
        _liveTuneTimer.Tick += LiveTuneTimer_Tick;
        Unloaded += (_, _) =>
        {
            CancelActiveRun();
            DisposeCachedMat();
        };
    }

    public void Configure(SettingsService settingsService, ObservableCollection<RecentImageItem> recentCaptures)
    {
        _settingsService = settingsService;
        RecentImagesList.ItemsSource = recentCaptures;
        SetLanguage(settingsService.Current.UiLanguage);
    }

    public void CancelActiveRun()
    {
        try { _activeCts?.Cancel(); } catch { }
    }

    public void OpenImage(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return;
        }

        _selectedImagePath = Path.GetFullPath(imagePath);
        SelectedFilePathText.Text = _selectedImagePath;
        _normalizedRoi = null;
        _manualFx = null;
        _manualFy = null;
        DrawRoiToggle.IsChecked = false;
        RoiSelectionRect.Visibility = Visibility.Collapsed;

        _originalBitmap = LoadFrozenBitmap(_selectedImagePath);
        RebuildCachedMat();

        _decodedBitmap = null;
        _fftBitmap = null;
        FftPeaksItemsControl.ItemsSource = null;
        CandidatesListBox.ItemsSource = null;
        UpdateRoiStatusLabel();
        UpdateButtonsState();
        ShowViewMode("Original");

        // Auto-run the fast ipi_view_best.py analysis immediately on load (~1s)!
        _ = RunSingleBestAnalysisAsync(switchToDecoded: true);
    }

    private void RebuildCachedMat()
    {
        DisposeCachedMat();
        if (string.IsNullOrWhiteSpace(_selectedImagePath) || !File.Exists(_selectedImagePath))
        {
            _roiSourceBitmap = null;
            return;
        }

        try
        {
            _cachedGrayMat = _ipiService.LoadGrayscaleU8(_selectedImagePath, _normalizedRoi, maxDimension: 2200);
            _roiSourceBitmap = IpiAnalyzerService.MatToBitmapSource(_cachedGrayMat);
        }
        catch (Exception ex)
        {
            _roiSourceBitmap = null;
            SweepStatusText.Text = ex.Message;
        }
    }

    private void DisposeCachedMat()
    {
        _cachedGrayMat?.Dispose();
        _cachedGrayMat = null;
    }

    private IpiBestConfig BuildCurrentConfig()
    {
        return new IpiBestConfig
        {
            TargetFx = ParseDouble(TargetFxTextBox.Text, -0.03925121),
            TargetFy = ParseDouble(TargetFyTextBox.Text, 0.07590909),
            SearchRadius = Math.Clamp(ParseDouble(SearchRadiusTextBox.Text, 0.012), 0.002, 0.10),
            LockAroundTarget = LockTargetCheckBox.IsChecked == true,
            FreqMin = Math.Clamp(ParseDouble(FreqMinTextBox.Text, 0.035), 0.005, 0.45),
            FreqMax = Math.Clamp(ParseDouble(FreqMaxTextBox.Text, 0.30), 0.02, 0.49),
            HpSigma = HpSigmaSlider.Value,
            Bandwidth = BandwidthSlider.Value,
            EnvelopeSigma = EnvSigmaSlider.Value,
            ClaheClip = ClaheSlider.Value,
            InvertOutput = InvertOutputCheckBox.IsChecked == true,
            MaxRoiDimension = 2200,
            OverrideFx = _manualFx,
            OverrideFy = _manualFy
        };
    }

    private async Task RunSingleBestAnalysisAsync(bool switchToDecoded)
    {
        if (_cachedGrayMat is null || _cachedGrayMat.Empty()) return;
        if (_isBusy)
        {
            if (!_isSweepRunning)
            {
                _pendingSingleRerun = true;
                _pendingSwitchToDecoded |= switchToDecoded;
                CancelActiveRun();
            }
            return;
        }

        _pendingSingleRerun = false;
        _pendingSwitchToDecoded = false;

        var config = BuildCurrentConfig();
        SetBusy(true, UiText.Language == "en"
            ? $"Demodulating IPI (BW={config.Bandwidth:0.000}, EnvSigma={config.EnvelopeSigma:0.0})..."
            : $"Đang giải điều chế IPI (BW={config.Bandwidth:0.000}, EnvSigma={config.EnvelopeSigma:0.0})...");
        SweepProgressBar.IsIndeterminate = true;

        _activeCts = new CancellationTokenSource();
        var token = _activeCts.Token;

        try
        {
            // Clone mat safely for background thread execution.
            using var workCopy = _cachedGrayMat.Clone();
            var result = await Task.Run(() => _ipiService.AnalyzeSingle(workCopy, config), token);

            ApplySingleResultToUi(result, config, switchToDecoded);
            var doneMsg = UiText.Language == "en"
                ? $"Done ({result.ElapsedSeconds:0.2f}s) • fx={result.Fx:+0.000000;-0.000000}, fy={result.Fy:+0.000000;-0.000000} (P={result.PeriodPx:0.2f}px)"
                : $"Hoàn tất ({result.ElapsedSeconds:0.2f}s) • fx={result.Fx:+0.000000;-0.000000}, fy={result.Fy:+0.000000;-0.000000} (chu kỳ {result.PeriodPx:0.2f} px)";
            SweepStatusText.Text = doneMsg;
            StatusNotification?.Invoke(doneMsg);
        }
        catch (OperationCanceledException)
        {
            SweepStatusText.Text = UiText.Language == "en" ? "Cancelled." : "Đã dừng.";
        }
        catch (Exception ex)
        {
            SweepStatusText.Text = $"Lỗi phân tích IPI: {ex.Message}";
            StatusNotification?.Invoke(SweepStatusText.Text);
        }
        finally
        {
            SweepProgressBar.IsIndeterminate = false;
            _activeCts?.Dispose();
            _activeCts = null;
            SetBusy(false, SweepStatusText.Text);

            if (_pendingSingleRerun)
            {
                var nextSwitch = _pendingSwitchToDecoded;
                _pendingSingleRerun = false;
                _pendingSwitchToDecoded = false;
                _ = RunSingleBestAnalysisAsync(nextSwitch);
            }
        }
    }

    private void ApplySingleResultToUi(IpiSingleResult result, IpiBestConfig config, bool switchToDecoded)
    {
        _roiSourceBitmap = result.SourceUsedImage ?? _roiSourceBitmap;
        _decodedBitmap = result.DecodedImage;
        _fftBitmap = result.FftSpectrumImage;
        FftPeaksItemsControl.ItemsSource = result.TopPeaks;

        var en = UiText.Language == "en";
        ElapsedTimeText.Text = $"{result.ElapsedSeconds:0.2f}s";
        SummaryHeadlineText.Text = en ? "IPI DECODED" : "ĐÃ GIẢI MÃ IPI";
        SummaryHeadlineText.Foreground = (Brush)FindResource("ActiveLightBrush");
        SummaryBannerBorder.BorderBrush = (Brush)FindResource("ActiveLightBrush");
        SummaryBannerBorder.BorderThickness = new Thickness(2);
        CarrierReadoutText.Text = $"fx={result.Fx:+0.00000000;-0.00000000} | fy={result.Fy:+0.00000000;-0.00000000} | P={result.PeriodPx:0.2f}px | θ={result.AngleDeg:0.1}°";
        SummaryDetailText.Text = $"BW={config.Bandwidth:0.000} · EnvSigma={config.EnvelopeSigma:0.1} · HP={config.HpSigma:0.1} · CLAHE={config.ClaheClip:0.1} · Score={result.Score:0.1}";

        UpdateButtonsState();
        ShowViewMode(switchToDecoded ? "Decoded" : _viewMode);
    }

    private async void AnalyzeBestButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedImagePath) || !File.Exists(_selectedImagePath))
        {
            SweepStatusText.Text = UiText.Language == "en"
                ? "Select a portrait image (or click 'Create IPI Test') first."
                : "Hãy chọn ảnh chân dung (hoặc bấm 'Tạo ảnh test IPI') trước.";
            return;
        }
        _manualFx = null;
        _manualFy = null;
        await RunSingleBestAnalysisAsync(switchToDecoded: true);
    }

    private async void RunSweepButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        if (string.IsNullOrWhiteSpace(_selectedImagePath) || !File.Exists(_selectedImagePath))
        {
            SweepStatusText.Text = UiText.Language == "en"
                ? "Select a portrait image (or click 'Create IPI Test') first."
                : "Hãy chọn ảnh chân dung (hoặc bấm 'Tạo ảnh test IPI') trước khi rà lượt.";
            return;
        }

        if (_cachedGrayMat is null || _cachedGrayMat.Empty())
        {
            RebuildCachedMat();
            if (_cachedGrayMat is null || _cachedGrayMat.Empty()) return;
        }

        var config = BuildCurrentConfig();
        var modeTag = (SweepModeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        var sweepMode = string.Equals(modeTag, "MultiPeak", StringComparison.OrdinalIgnoreCase)
            ? IpiSweepMode.MultiPeakFullSpectrum
            : IpiSweepMode.RefineBwEnvAroundCarrier;

        _isSweepRunning = true;
        SetBusy(true, UiText.Language == "en" ? "Running IPI sweep..." : "Đang chạy rà lượt IPI...");
        SweepProgressBar.IsIndeterminate = false;
        SweepProgressBar.Value = 0;

        _activeCts = new CancellationTokenSource();
        var progress = new Progress<double>(pct => SweepProgressBar.Value = Math.Clamp(pct * 100.0, 0, 100));

        try
        {
            var summary = await _ipiService.RunSweepAsync(
                _cachedGrayMat,
                config,
                sweepMode,
                progress,
                _activeCts.Token);

            _suppressCandidateSelection = true;
            try
            {
                CandidatesListBox.ItemsSource = summary.TopCandidates;
                CandidatesListBox.SelectedIndex = summary.TopCandidates.Count > 0 ? 0 : -1;
            }
            finally { _suppressCandidateSelection = false; }

            if (summary.BestResult is not null)
            {
                if (summary.TopCandidates.Count > 0)
                {
                    var top = summary.TopCandidates[0];
                    _suppressSliderEvents = true;
                    try
                    {
                        BandwidthSlider.Value = Math.Clamp(top.Bandwidth, BandwidthSlider.Minimum, BandwidthSlider.Maximum);
                        EnvSigmaSlider.Value = Math.Clamp(top.EnvelopeSigma, EnvSigmaSlider.Minimum, EnvSigmaSlider.Maximum);
                        HpSigmaSlider.Value = Math.Clamp(top.HpSigma, HpSigmaSlider.Minimum, HpSigmaSlider.Maximum);
                        ClaheSlider.Value = Math.Clamp(top.ClaheClip, ClaheSlider.Minimum, ClaheSlider.Maximum);
                        InvertOutputCheckBox.IsChecked = top.InvertOutput;
                        UpdateSliderReadouts();
                    }
                    finally { _suppressSliderEvents = false; }
                    _manualFx = top.Fx;
                    _manualFy = top.Fy;
                    config.Bandwidth = top.Bandwidth;
                    config.EnvelopeSigma = top.EnvelopeSigma;
                    config.HpSigma = top.HpSigma;
                    config.ClaheClip = top.ClaheClip;
                    config.InvertOutput = top.InvertOutput;
                }

                ApplySingleResultToUi(summary.BestResult, config, switchToDecoded: true);
                ElapsedTimeText.Text = $"{summary.ElapsedSeconds:0.2f}s";
                SummaryHeadlineText.Text = UiText.Language == "en"
                    ? $"SWEEP DONE ({summary.TotalEvaluated} configs)"
                    : $"HOÀN TẤT RÀ LƯỢT ({summary.TotalEvaluated} cấu hình)";
            }

            var msg = UiText.Language == "en"
                ? $"Sweep evaluated {summary.TotalEvaluated} configs in {summary.ElapsedSeconds:0.2f}s."
                : $"Đã rà lượt {summary.TotalEvaluated} cấu hình trong {summary.ElapsedSeconds:0.2f} giây.";
            SweepStatusText.Text = msg;
            StatusNotification?.Invoke(msg);
        }
        catch (OperationCanceledException)
        {
            SweepStatusText.Text = UiText.Language == "en" ? "Sweep cancelled." : "Đã dừng rà lượt.";
        }
        catch (Exception ex)
        {
            SweepStatusText.Text = $"Lỗi rà lượt IPI: {ex.Message}";
            StatusNotification?.Invoke(SweepStatusText.Text);
        }
        finally
        {
            _isSweepRunning = false;
            _activeCts?.Dispose();
            _activeCts = null;
            SetBusy(false, SweepStatusText.Text);
        }
    }

    private void CancelSweepButton_Click(object sender, RoutedEventArgs e) => CancelActiveRun();

    private void ResetBestPresetButton_Click(object sender, RoutedEventArgs e)
    {
        var def = new IpiBestConfig();
        _suppressSliderEvents = true;
        try
        {
            LockTargetCheckBox.IsChecked = def.LockAroundTarget;
            TargetFxTextBox.Text = def.TargetFx.ToString("0.########", CultureInfo.InvariantCulture);
            TargetFyTextBox.Text = def.TargetFy.ToString("0.########", CultureInfo.InvariantCulture);
            SearchRadiusTextBox.Text = def.SearchRadius.ToString("0.###", CultureInfo.InvariantCulture);
            FreqMinTextBox.Text = def.FreqMin.ToString("0.###", CultureInfo.InvariantCulture);
            FreqMaxTextBox.Text = def.FreqMax.ToString("0.##", CultureInfo.InvariantCulture);
            BandwidthSlider.Value = def.Bandwidth;
            EnvSigmaSlider.Value = def.EnvelopeSigma;
            HpSigmaSlider.Value = def.HpSigma;
            ClaheSlider.Value = def.ClaheClip;
            InvertOutputCheckBox.IsChecked = false;
            _manualFx = null;
            _manualFy = null;
            UpdateSliderReadouts();
        }
        finally { _suppressSliderEvents = false; }

        if (_cachedGrayMat is not null)
        {
            _ = RunSingleBestAnalysisAsync(switchToDecoded: true);
        }
    }

    private void LockTargetCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (LockedTargetGrid is null || AutoSpectrumGrid is null) return;
        var locked = LockTargetCheckBox.IsChecked == true;
        LockedTargetGrid.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        AutoSpectrumGrid.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
        _manualFx = null;
        _manualFy = null;
    }

    private void RecentImagesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecentImagesList.SelectedItem is RecentImageItem item && File.Exists(item.Path))
        {
            OpenImage(item.Path);
        }
    }

    private void BrowseImageButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = UiText.Language == "en" ? "Select Portrait / Passport Image" : "Chọn ảnh chân dung hoặc hộ chiếu",
            Filter = "Image Files (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|All Files (*.*)|*.*"
        };

        if (!string.IsNullOrWhiteSpace(_settingsService?.Current.CaptureFolderPath)
            && Directory.Exists(_settingsService.Current.CaptureFolderPath))
        {
            dialog.InitialDirectory = _settingsService.Current.CaptureFolderPath;
        }

        if (dialog.ShowDialog() == true)
        {
            RecentImagesList.SelectedItem = null;
            OpenImage(dialog.FileName);
        }
    }

    private void CreateDemoButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var cfg = BuildCurrentConfig();
            var demoDir = Path.Combine(ResolveIpiOutputRoot(), "Demo");
            var path = _ipiService.CreateSyntheticIpiDemoImage(demoDir, cfg, "H08-IPI-2026");
            RecentImagesList.SelectedItem = null;
            OpenImage(path);
        }
        catch (Exception ex)
        {
            SweepStatusText.Text = $"Lỗi tạo ảnh mẫu: {ex.Message}";
        }
    }

    private void FftPeakChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: IpiFftPeak peak })
        {
            _manualFx = peak.Fx;
            _manualFy = peak.Fy;
            _ = RunSingleBestAnalysisAsync(switchToDecoded: true);
        }
    }

    private void CandidatesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCandidateSelection) return;
        if (CandidatesListBox.SelectedItem is not IpiCandidateResult cand) return;
        _liveTuneTimer.Stop();
        _suppressSliderEvents = true;
        try
        {
            BandwidthSlider.Value = Math.Clamp(cand.Bandwidth, BandwidthSlider.Minimum, BandwidthSlider.Maximum);
            EnvSigmaSlider.Value = Math.Clamp(cand.EnvelopeSigma, EnvSigmaSlider.Minimum, EnvSigmaSlider.Maximum);
            HpSigmaSlider.Value = Math.Clamp(cand.HpSigma, HpSigmaSlider.Minimum, HpSigmaSlider.Maximum);
            ClaheSlider.Value = Math.Clamp(cand.ClaheClip, ClaheSlider.Minimum, ClaheSlider.Maximum);
            InvertOutputCheckBox.IsChecked = cand.InvertOutput;
            UpdateSliderReadouts();
        }
        finally { _suppressSliderEvents = false; }

        _manualFx = cand.Fx;
        _manualFy = cand.Fy;
        _ = RunSingleBestAnalysisAsync(switchToDecoded: true);
    }

    private void LiveTune_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _suppressSliderEvents || _cachedGrayMat is null) return;
        _ = RunSingleBestAnalysisAsync(switchToDecoded: _viewMode == "Original");
    }

    private void LiveTune_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        UpdateSliderReadouts();
        if (_suppressSliderEvents || _cachedGrayMat is null) return;

        _liveTuneTimer.Stop();
        _liveTuneTimer.Start();
    }

    private void LiveTuneTimer_Tick(object? sender, EventArgs e)
    {
        _liveTuneTimer.Stop();
        _ = RunSingleBestAnalysisAsync(switchToDecoded: _viewMode == "Original");
    }

    // Keyboard shortcuts matching ipi_view_best.py: C (compare), I (invert), S (save).
    private void UserControl_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBoxBase || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.C && ViewSplitButton.IsEnabled)
        {
            ShowViewMode(_viewMode == "Split" ? "Decoded" : "Split");
            e.Handled = true;
        }
        else if (e.Key == Key.I && _cachedGrayMat is not null)
        {
            InvertOutputCheckBox.IsChecked = InvertOutputCheckBox.IsChecked != true;
            e.Handled = true;
        }
        else if (e.Key == Key.S && SaveDecodedButton.IsEnabled)
        {
            SaveDecodedButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void DrawRoiToggle_Changed(object sender, RoutedEventArgs e)
    {
        var drawing = DrawRoiToggle.IsChecked == true;
        if (drawing && _originalBitmap is not null)
        {
            ShowViewMode("Original");
            RoiOverlayCanvas.IsHitTestVisible = true;
            RoiOverlayCanvas.Cursor = Cursors.Cross;
        }
        else
        {
            RoiOverlayCanvas.IsHitTestVisible = false;
            RoiOverlayCanvas.Cursor = Cursors.Arrow;
            _isDrawingRoi = false;
        }
    }

    private void AutoPortraitRoiButton_Click(object sender, RoutedEventArgs e)
    {
        if (_originalBitmap is null) return;
        _normalizedRoi = new System.Windows.Rect(0.03, 0.18, 0.30, 0.54);
        _manualFx = null;
        _manualFy = null;
        CandidatesListBox.ItemsSource = null;
        DrawRoiToggle.IsChecked = false;
        RebuildCachedMat();
        UpdateRoiStatusLabel();
        UpdateRoiOverlayRectVisual();
        _ = RunSingleBestAnalysisAsync(switchToDecoded: true);
    }

    private void ResetRoiButton_Click(object sender, RoutedEventArgs e)
    {
        _normalizedRoi = null;
        _manualFx = null;
        _manualFy = null;
        CandidatesListBox.ItemsSource = null;
        DrawRoiToggle.IsChecked = false;
        RoiSelectionRect.Visibility = Visibility.Collapsed;
        RebuildCachedMat();
        UpdateRoiStatusLabel();
        _ = RunSingleBestAnalysisAsync(switchToDecoded: true);
    }

    private void RoiOverlayCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DrawRoiToggle.IsChecked != true || MainPreviewImage.ActualWidth <= 0 || MainPreviewImage.ActualHeight <= 0) return;
        _isDrawingRoi = true;
        _roiStartPoint = e.GetPosition(RoiOverlayCanvas);
        RoiOverlayCanvas.CaptureMouse();
        Canvas.SetLeft(RoiSelectionRect, _roiStartPoint.X);
        Canvas.SetTop(RoiSelectionRect, _roiStartPoint.Y);
        RoiSelectionRect.Width = 0;
        RoiSelectionRect.Height = 0;
        RoiSelectionRect.Visibility = Visibility.Visible;
    }

    private void RoiOverlayCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDrawingRoi) return;
        var current = e.GetPosition(RoiOverlayCanvas);
        var x = Math.Clamp(Math.Min(_roiStartPoint.X, current.X), 0, RoiOverlayCanvas.ActualWidth);
        var y = Math.Clamp(Math.Min(_roiStartPoint.Y, current.Y), 0, RoiOverlayCanvas.ActualHeight);
        var w = Math.Clamp(Math.Abs(current.X - _roiStartPoint.X), 0, RoiOverlayCanvas.ActualWidth - x);
        var h = Math.Clamp(Math.Abs(current.Y - _roiStartPoint.Y), 0, RoiOverlayCanvas.ActualHeight - y);
        Canvas.SetLeft(RoiSelectionRect, x);
        Canvas.SetTop(RoiSelectionRect, y);
        RoiSelectionRect.Width = w;
        RoiSelectionRect.Height = h;
    }

    private void RoiOverlayCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDrawingRoi) return;
        _isDrawingRoi = false;
        RoiOverlayCanvas.ReleaseMouseCapture();

        var cw = RoiOverlayCanvas.ActualWidth;
        var ch = RoiOverlayCanvas.ActualHeight;
        if (cw <= 10 || ch <= 10 || RoiSelectionRect.Width < 12 || RoiSelectionRect.Height < 12)
        {
            RoiSelectionRect.Visibility = Visibility.Collapsed;
            return;
        }

        var nx = Math.Clamp(Canvas.GetLeft(RoiSelectionRect) / cw, 0, 0.98);
        var ny = Math.Clamp(Canvas.GetTop(RoiSelectionRect) / ch, 0, 0.98);
        var nw = Math.Clamp(RoiSelectionRect.Width / cw, 0.02, 1.0 - nx);
        var nh = Math.Clamp(RoiSelectionRect.Height / ch, 0.02, 1.0 - ny);

        _normalizedRoi = new System.Windows.Rect(nx, ny, nw, nh);
        _manualFx = null;
        _manualFy = null;
        CandidatesListBox.ItemsSource = null;
        DrawRoiToggle.IsChecked = false;
        RebuildCachedMat();
        UpdateRoiStatusLabel();
        _ = RunSingleBestAnalysisAsync(switchToDecoded: true);
    }

    private void UpdateRoiOverlayRectVisual()
    {
        if (_viewMode != "Original" || _normalizedRoi is not { } roi || RoiOverlayCanvas.ActualWidth <= 0 || RoiOverlayCanvas.ActualHeight <= 0)
        {
            RoiSelectionRect.Visibility = Visibility.Collapsed;
            return;
        }
        Canvas.SetLeft(RoiSelectionRect, roi.X * RoiOverlayCanvas.ActualWidth);
        Canvas.SetTop(RoiSelectionRect, roi.Y * RoiOverlayCanvas.ActualHeight);
        RoiSelectionRect.Width = roi.Width * RoiOverlayCanvas.ActualWidth;
        RoiSelectionRect.Height = roi.Height * RoiOverlayCanvas.ActualHeight;
        RoiSelectionRect.Visibility = Visibility.Visible;
    }

    private void ViewModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string mode }) ShowViewMode(mode);
    }

    private void ShowViewMode(string mode)
    {
        if (mode == "Decoded" && _decodedBitmap is null) mode = "Original";
        if (mode == "Fft" && _fftBitmap is null) mode = "Original";
        if (mode == "Split" && (_decodedBitmap is null || _roiSourceBitmap is null)) mode = "Original";

        _viewMode = mode;
        ViewOriginalButton.IsChecked = mode == "Original";
        ViewDecodedButton.IsChecked = mode == "Decoded";
        ViewFftButton.IsChecked = mode == "Fft";
        ViewSplitButton.IsChecked = mode == "Split";

        if (mode == "Split")
        {
            SingleImageScroll.Visibility = Visibility.Collapsed;
            SplitCompareGrid.Visibility = Visibility.Visible;
            SplitOriginalImage.Source = _roiSourceBitmap ?? _originalBitmap;
            SplitDecodedImage.Source = _decodedBitmap;
            EmptyPlaceholderText.Visibility = Visibility.Collapsed;
            return;
        }

        SplitCompareGrid.Visibility = Visibility.Collapsed;
        SingleImageScroll.Visibility = Visibility.Visible;

        var target = mode switch
        {
            "Decoded" => _decodedBitmap,
            "Fft" => _fftBitmap,
            _ => _originalBitmap
        };

        MainPreviewImage.Source = target;
        EmptyPlaceholderText.Visibility = target is null ? Visibility.Visible : Visibility.Collapsed;

        if (mode == "Original")
        {
            Dispatcher.BeginInvoke(UpdateRoiOverlayRectVisual, DispatcherPriority.Loaded);
        }
        else
        {
            RoiSelectionRect.Visibility = Visibility.Collapsed;
            DrawRoiToggle.IsChecked = false;
        }
    }

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom / 1.25);
    private void ZoomInButton_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom * 1.25);
    private void ZoomResetButton_Click(object sender, RoutedEventArgs e) => SetZoom(1.0);

    private void ImageScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (MainPreviewImage.Source is null) return;
        SetZoom(_zoom * (e.Delta > 0 ? 1.15 : 1.0 / 1.15));
        e.Handled = true;
    }

    private void SetZoom(double value)
    {
        _zoom = Math.Clamp(value, 0.25, 6.0);
        PreviewScaleTransform.ScaleX = _zoom;
        PreviewScaleTransform.ScaleY = _zoom;
        ZoomPercentText.Text = $"{Math.Round(_zoom * 100)}%";
    }

    private void SaveDecodedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_decodedBitmap is null) return;
        var baseName = Path.GetFileNameWithoutExtension(_selectedImagePath ?? "portrait");
        var prefix = $"{baseName}_ipi_env{EnvSigmaSlider.Value:0}_bw{BandwidthSlider.Value * 1000:000}";
        var saved = _ipiService.SaveBitmapUnique(_decodedBitmap, ResolveIpiOutputRoot(), prefix);
        _lastSavedFolder = Path.GetDirectoryName(saved);
        OpenOutputFolderButton.IsEnabled = true;
        var msg = UiText.Language == "en" ? $"Saved IPI result: {Path.GetFileName(saved)}" : $"Đã lưu ảnh IPI: {Path.GetFileName(saved)}";
        SweepStatusText.Text = msg;
        StatusNotification?.Invoke(msg);
    }

    private void SaveFftButton_Click(object sender, RoutedEventArgs e)
    {
        if (_fftBitmap is null) return;
        var baseName = Path.GetFileNameWithoutExtension(_selectedImagePath ?? "portrait");
        var saved = _ipiService.SaveBitmapUnique(_fftBitmap, ResolveIpiOutputRoot(), $"{baseName}_fft");
        _lastSavedFolder = Path.GetDirectoryName(saved);
        OpenOutputFolderButton.IsEnabled = true;
        var msg = UiText.Language == "en" ? $"Saved FFT spectrum: {Path.GetFileName(saved)}" : $"Đã lưu phổ FFT: {Path.GetFileName(saved)}";
        SweepStatusText.Text = msg;
        StatusNotification?.Invoke(msg);
    }

    private void OpenOutputFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dir = _lastSavedFolder ?? ResolveIpiOutputRoot();
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private string ResolveIpiOutputRoot()
    {
        if (Directory.Exists(PassportOcrService.ExternalEnvRoot))
        {
            return Path.Combine(PassportOcrService.ExternalEnvRoot, "outputs", "IPI");
        }
        var capture = _settingsService?.Current.CaptureFolderPath;
        return !string.IsNullOrWhiteSpace(capture)
            ? Path.Combine(capture, "IPI_Results")
            : Path.Combine(AppContext.BaseDirectory, "IPI_Results");
    }

    private void UpdateButtonsState()
    {
        ViewOriginalButton.IsEnabled = _originalBitmap is not null;
        ViewDecodedButton.IsEnabled = _decodedBitmap is not null;
        ViewFftButton.IsEnabled = _fftBitmap is not null;
        ViewSplitButton.IsEnabled = _decodedBitmap is not null && _roiSourceBitmap is not null;
        SaveDecodedButton.IsEnabled = _decodedBitmap is not null;
        SaveFftButton.IsEnabled = _fftBitmap is not null;
        OpenOutputFolderButton.IsEnabled = _decodedBitmap is not null || _lastSavedFolder is not null;
    }

    private void UpdateSliderReadouts()
    {
        if (BandwidthValueText is null) return;
        BandwidthValueText.Text = $"{BandwidthSlider.Value:0.000}";
        EnvSigmaValueText.Text = $"{EnvSigmaSlider.Value:0.1}";
        HpSigmaValueText.Text = $"{HpSigmaSlider.Value:0.1}";
        ClaheValueText.Text = $"{ClaheSlider.Value:0.1}";
    }

    private void UpdateRoiStatusLabel()
    {
        var en = UiText.Language == "en";
        if (_normalizedRoi is { } roi)
        {
            RoiStatusText.Text = en
                ? $"ROI: X={roi.X:P0}, Y={roi.Y:P0}, W={roi.Width:P0}, H={roi.Height:P0}"
                : $"Vùng ROI: X={roi.X:P0}, Y={roi.Y:P0}, Rộng={roi.Width:P0}, Cao={roi.Height:P0}";
        }
        else
        {
            RoiStatusText.Text = en ? "ROI: Full image" : "Vùng chọn: Toàn ảnh";
        }
    }

    private void SetBusy(bool busy, string statusText)
    {
        _isBusy = busy;
        AnalyzeBestButton.IsEnabled = !busy;
        RunSweepButton.IsEnabled = !busy;
        BrowseImageButton.IsEnabled = !busy;
        CreateDemoButton.IsEnabled = !busy;
        CancelSweepButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        SweepProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        SweepStatusText.Text = statusText;
    }

    private static double ParseDouble(string? text, double fallback)
    {
        return double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var val) ? val : fallback;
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

    public void SetLanguage(string language)
    {
        var en = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase);

        IpiTitleText.Text = en ? "Portrait IPI Analysis" : "Phân tích IPI Chân dung";
        IpiSubtitleText.Text = en
            ? "Complex 2D FFT baseband demodulation (ipi_view_best preset: BW=0.013, EnvSigma=14.0, HP=8.0, CLAHE=2.0)."
            : "Giải điều chế sóng mang phức 2D FFT (chuẩn ipi_view_best: BW=0.013, EnvSigma=14.0, HP=8.0, CLAHE=2.0).";
        RecentImagesLabel.Text = en ? "Recent captured images" : "Ảnh đã chụp gần đây";
        BrowseImageButton.Content = en ? "Open Image..." : "Mở ảnh...";
        CreateDemoButton.Content = en ? "Create IPI Test" : "Tạo ảnh test IPI";
        SelectedFileCaption.Text = en ? "Active image:" : "Ảnh đang phân tích:";
        if (string.IsNullOrWhiteSpace(_selectedImagePath))
        {
            SelectedFilePathText.Text = en ? "No image selected" : "Chưa chọn ảnh";
        }
        RoiHeaderLabel.Text = en ? "Portrait Region (ROI)" : "Chọn vùng chân dung (ROI)";
        DrawRoiToggle.Content = en ? "✂ Draw ROI" : "✂ Kéo ROI";
        AutoPortraitRoiButton.Content = en ? "TD3 Portrait" : "Khung TD3";
        ResetRoiButton.Content = en ? "Full Image" : "Toàn ảnh";

        CarrierConfigHeader.Text = en ? "FFT Carrier Config" : "Cấu hình sóng mang FFT";
        ResetBestPresetButton.Content = en ? "Best Preset" : "Chuẩn best";
        LockTargetCheckBox.Content = en ? "Lock around target carrier (LOCK_AROUND_TARGET)" : "Khóa quanh sóng mang chuẩn (LOCK_AROUND_TARGET)";
        SearchRadiusLabel.Text = en ? "Radius" : "Bán kính";
        SweepModeLabel.Text = en ? "Extended sweep mode" : "Chế độ rà lượt mở rộng";
        SweepBwEnvItem.Content = en ? "Sweep BW × EnvSigma around carrier" : "Rà lượt BW × EnvSigma quanh sóng mang";
        SweepMultiPeakItem.Content = en ? "Sweep top full-spectrum FFT peaks" : "Rà lượt các đỉnh FFT toàn phổ (khi xoay góc)";
        AnalyzeBestButton.Content = en ? "▶ Analyze IPI (Best Preset)" : "▶ Phân tích IPI (Chuẩn best)";
        RunSweepButton.Content = en ? "🔄 Run IPI Sweep (Top 12)" : "🔄 Chạy rà lượt IPI (Top 12)";
        CancelSweepButton.Content = en ? "Stop" : "Dừng";

        ViewOriginalButton.Content = en ? "Original" : "Ảnh gốc";
        ViewDecodedButton.Content = en ? "IPI Result" : "Kết quả IPI";
        ViewFftButton.Content = en ? "2D FFT" : "Phổ 2D FFT";
        ViewSplitButton.Content = en ? "Compare (C)" : "So sánh Gốc/IPI (C)";
        ZoomResetButton.Content = en ? "Fit" : "Vừa khung";
        SplitLeftLabel.Text = en ? "Original (ROI)" : "Ảnh gốc (ROI)";
        SplitRightLabel.Text = en ? "IPI Result" : "Kết quả IPI";
        EmptyPlaceholderText.Text = en
            ? "Select a portrait image (or click 'Create IPI Test') to run ipi_view_best analysis."
            : "Chọn 1 ảnh chân dung (hoặc bấm 'Tạo ảnh test IPI') rồi nhấn 'Phân tích IPI (Chuẩn best)'.";

        LiveTuneHeader.Text = en ? "Demodulation Fine-Tuning (ipi_view_best)" : "Tinh chỉnh tham số giải điều chế (ipi_view_best)";
        InvertOutputCheckBox.Content = en ? "Invert (I)" : "Đảo âm bản (I)";
        FftPeaksHeader.Text = en ? "2D FFT Carrier Peaks (click to select)" : "Đỉnh sóng mang 2D FFT (bấm để chọn sóng mang khác)";
        GalleryHeader.Text = en ? "Top 12 Sweep Results (click for full-res)" : "Kết quả rà lượt (Top 12 — bấm để xem full độ phân giải)";
        SaveDecodedButton.Content = en ? "Save IPI (S)" : "Lưu ảnh IPI (S)";
        SaveFftButton.Content = en ? "Save FFT" : "Lưu phổ FFT";
        OpenOutputFolderButton.Content = en ? "Open Folder" : "Mở thư mục";

        UpdateRoiStatusLabel();
        UpdateSliderReadouts();
    }
}
