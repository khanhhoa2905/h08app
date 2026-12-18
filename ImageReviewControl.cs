using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace H08Multispectral;

/// <summary>Local review state; every display can inspect and compare shared captures.</summary>
public sealed class ImageReviewControl : UserControl
{
    private enum CompareMode
    {
        SideBySide = 0,
        CurtainWipe = 1,
        DifferenceHeatmap = 2,
        FalseColor = 3
    }

    private readonly ObservableCollection<RecentImageItem> _choices = new();
    private ObservableCollection<RecentImageItem>? _images;
    private readonly ComboBox _selectA = new() { DisplayMemberPath = "FileName", MinHeight = 42 };
    private readonly ComboBox _selectB = new() { DisplayMemberPath = "FileName", MinHeight = 42 };
    private readonly ToggleButton _compare = new() { Content = UiText.Text("So sánh hai ảnh"), MinHeight = 42, Padding = new Thickness(14, 4, 14, 4) };
    private readonly ComboBox _compareModeBox = new() { MinHeight = 42, MinWidth = 190, Margin = new Thickness(6, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Border _curtainBar = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(1) };
    private readonly Slider _curtainSlider = new() { Minimum = 0, Maximum = 100, Value = 50, MinHeight = 32, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _curtainPctText = new() { Text = "50%", Width = 44, TextAlignment = TextAlignment.Right, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _metaBanner = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(1) };
    private readonly TextBlock _metaText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _restoreSetupBtn;
    private CaptureMetadata? _currentMeta;
    private readonly TextBlock _count = new() { FontSize = 12, Margin = new Thickness(0, 3, 0, 0) };
    private readonly TextBlock _zoomText = new() { Text = UiText.Text("Vừa khung"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
    private readonly ReviewPane _paneA = new();
    private readonly ReviewPane _paneB = new();
    private readonly Grid _panes = new();
    private readonly StackPanel _selectionB = new();
    private readonly ScrollViewer _thumbStripScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Margin = new Thickness(0, 8, 0, 0),
        PanningMode = PanningMode.HorizontalOnly
    };
    private readonly StackPanel _thumbStrip = new() { Orientation = Orientation.Horizontal };
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly Button _edit;
    private readonly Button _reportBtn;
    private double _zoom = 1;
    private bool _refreshing;
    private string? _pathA;
    private string? _pathB;

    public event EventHandler<string>? EditImageRequested;
    public event EventHandler<CaptureMetadata>? RestoreSetupRequested;
    public event EventHandler<string?>? ExportReportRequested;

    public bool IsComparing => _compare.IsChecked == true;
    public string? SelectedImagePath => _pathA;
    public double ZoomFactor => _zoom;

    private CompareMode CurrentCompareMode => (CompareMode)Math.Clamp(_compareModeBox.SelectedIndex, 0, 3);

    public ImageReviewControl()
    {
        _count.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        _zoomText.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
        _metaBanner.SetResourceReference(Border.BackgroundProperty, "PanelAltBrush");
        _metaBanner.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        _metaText.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        _curtainBar.SetResourceReference(Border.BackgroundProperty, "PanelAltBrush");
        _curtainBar.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        _curtainPctText.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");

        PopulateCompareModes();

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(actions, Dock.Right);
        actions.Children.Add(MakeButton(UiText.Text("Ảnh mới nhất"), (_, _) => OpenLatest()));
        _compare.Margin = new Thickness(6, 0, 0, 0);
        _compare.ToolTip = UiText.Text("Đặt hai ảnh cạnh nhau hoặc chồng lớp để đối chiếu đa phổ.");
        ToolTipService.SetShowOnDisabled(_compare, true);
        actions.Children.Add(_compare);
        actions.Children.Add(_compareModeBox);
        _reportBtn = MakeButton("📄 " + (UiText.Language == "en" ? "Export Report" : "Xuất báo cáo"), (_, _) => ExportReportRequested?.Invoke(this, _pathA));
        _reportBtn.Margin = new Thickness(6, 0, 0, 0);
        actions.Children.Add(_reportBtn);
        heading.Children.Add(actions);

        var title = new StackPanel();
        var titleBlock = new TextBlock { Text = UiText.Text("Ảnh đã chụp"), FontSize = 18, FontWeight = FontWeights.SemiBold };
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
        title.Children.Add(titleBlock);
        title.Children.Add(_count);
        heading.Children.Add(title);
        root.Children.Add(heading);

        var selectors = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        selectors.ColumnDefinitions.Add(new ColumnDefinition());
        selectors.ColumnDefinitions.Add(new ColumnDefinition());
        var selectionA = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
        var labelA = new TextBlock { Text = UiText.Text("Ảnh A"), Margin = new Thickness(0, 0, 0, 4), FontWeight = FontWeights.Medium };
        labelA.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        selectionA.Children.Add(labelA);
        selectionA.Children.Add(_selectA);
        _selectionB.Margin = new Thickness(6, 0, 0, 0);
        var labelB = new TextBlock { Text = UiText.Text("Ảnh B"), Margin = new Thickness(0, 0, 0, 4), FontWeight = FontWeights.Medium };
        labelB.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        _selectionB.Children.Add(labelB);
        _selectionB.Children.Add(_selectB);
        Grid.SetColumn(_selectionB, 1);
        selectors.Children.Add(selectionA);
        selectors.Children.Add(_selectionB);
        Grid.SetRow(selectors, 1);
        root.Children.Add(selectors);

        // Metadata bar + 1-click Restore Setup button
        var metaGrid = new Grid();
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition());
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        metaGrid.Children.Add(_metaText);
        _restoreSetupBtn = new Button
        {
            Content = UiText.Language == "en" ? "↺ Restore Setup" : "↺ Khôi phục thông số chụp",
            MinHeight = 30,
            Height = 30,
            Padding = new Thickness(10, 2, 10, 2),
            Margin = new Thickness(10, 0, 0, 0),
            FontSize = 11.5
        };
        _restoreSetupBtn.Click += (_, _) => { if (_currentMeta is not null) RestoreSetupRequested?.Invoke(this, _currentMeta); };
        Grid.SetColumn(_restoreSetupBtn, 1);
        metaGrid.Children.Add(_restoreSetupBtn);
        _metaBanner.Child = metaGrid;
        Grid.SetRow(_metaBanner, 2);
        root.Children.Add(_metaBanner);

        // Curtain Wipe slider bar
        var curtainGrid = new Grid();
        curtainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        curtainGrid.ColumnDefinitions.Add(new ColumnDefinition());
        curtainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var curtainLabel = new TextBlock
        {
            Text = UiText.Language == "en" ? "Curtain Wipe (A ↔ B):" : "Thanh kéo rèm chồng ảnh (A ↔ B):",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
            FontSize = 12,
            FontWeight = FontWeights.Medium
        };
        curtainLabel.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
        curtainGrid.Children.Add(curtainLabel);
        Grid.SetColumn(_curtainSlider, 1);
        curtainGrid.Children.Add(_curtainSlider);
        Grid.SetColumn(_curtainPctText, 2);
        curtainGrid.Children.Add(_curtainPctText);
        _curtainBar.Child = curtainGrid;
        Grid.SetRow(_curtainBar, 3);
        root.Children.Add(_curtainBar);

        _panes.ColumnDefinitions.Add(new ColumnDefinition());
        _panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        _panes.Children.Add(_paneA.Root);
        _panes.Children.Add(_paneB.Root);
        Grid.SetColumn(_paneB.Root, 1);
        Grid.SetRow(_panes, 4);
        root.Children.Add(_panes);

        _paneA.WheelZoomRequested += delta => SetZoom(_zoom * (delta > 0 ? 1.15 : 1.0 / 1.15));
        _paneB.WheelZoomRequested += delta => SetZoom(_zoom * (delta > 0 ? 1.15 : 1.0 / 1.15));
        _paneA.PanChanged += (xRatio, yRatio) => { if (IsComparing && CurrentCompareMode == CompareMode.SideBySide) _paneB.SyncPan(xRatio, yRatio); };
        _paneB.PanChanged += (xRatio, yRatio) => { if (IsComparing && CurrentCompareMode == CompareMode.SideBySide) _paneA.SyncPan(xRatio, yRatio); };

        _thumbStripScroll.Content = _thumbStrip;
        Grid.SetRow(_thumbStripScroll, 5);
        root.Children.Add(_thumbStripScroll);

        var footer = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(MakeButton(UiText.Text("Thu nhỏ"), (_, _) => SetZoom(_zoom / 1.25)));
        footer.Children.Add(_zoomText);
        footer.Children.Add(MakeButton(UiText.Text("Phóng to"), (_, _) => SetZoom(_zoom * 1.25)));
        footer.Children.Add(MakeButton(UiText.Text("Vừa khung"), (_, _) => SetZoom(1)));
        _edit = MakeButton(UiText.Text("Chỉnh ảnh A"), (_, _) => { if (_pathA is not null) EditImageRequested?.Invoke(this, _pathA); });
        footer.Children.Add(_edit);
        var hintBlock = new TextBlock
        {
            Text = UiText.Text("Kéo ảnh để di chuyển • Cuộn chuột để phóng to/thu nhỏ"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            FontSize = 12
        };
        hintBlock.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        footer.Children.Add(hintBlock);
        Grid.SetRow(footer, 6);
        root.Children.Add(footer);

        var card = new Border
        {
            Margin = new Thickness(12),
            Padding = new Thickness(16),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Child = root
        };
        card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrushDark");
        Content = card;

        _selectA.ItemsSource = _choices;
        _selectB.ItemsSource = _choices;
        System.Windows.Automation.AutomationProperties.SetName(_selectA, UiText.Text("Chọn ảnh A"));
        System.Windows.Automation.AutomationProperties.SetName(_selectB, UiText.Text("Chọn ảnh B"));
        _selectA.SelectionChanged += (_, _) => { if (!_refreshing) { _pathA = (_selectA.SelectedItem as RecentImageItem)?.Path; LoadSelected(); RebuildThumbStrip(_choices); } };
        _selectB.SelectionChanged += (_, _) => { if (!_refreshing) { _pathB = (_selectB.SelectedItem as RecentImageItem)?.Path; LoadSelected(); } };
        _compare.Checked += (_, _) => UpdateComparison();
        _compare.Unchecked += (_, _) => UpdateComparison();
        _compareModeBox.SelectionChanged += (_, _) => { if (!_refreshing) UpdateComparison(); };
        _curtainSlider.ValueChanged += (_, _) =>
        {
            _curtainPctText.Text = $"{Math.Round(_curtainSlider.Value):0}%";
            _paneA.SetCurtainRatio(_curtainSlider.Value / 100.0);
        };
        _refreshTimer.Tick += (_, _) => { _refreshTimer.Stop(); RefreshChoices(); };
        PreviewMouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            SetZoom(e.Delta > 0 ? _zoom * 1.25 : _zoom / 1.25);
            e.Handled = true;
        };
        UpdateComparison();
        RefreshChoices();
        Unloaded += (_, _) => _refreshTimer.Stop();
        Loaded += (_, _) => RefreshChoices();
    }

    private void PopulateCompareModes()
    {
        var idx = Math.Max(0, _compareModeBox.SelectedIndex);
        var en = UiText.Language == "en";
        _compareModeBox.Items.Clear();
        _compareModeBox.Items.Add(en ? "◫ Side by Side (A | B)" : "◫ Đặt cạnh nhau (A | B)");
        _compareModeBox.Items.Add(en ? "◧ Curtain Wipe Overlay" : "◧ Kéo rèm chồng lớp");
        _compareModeBox.Items.Add(en ? "🔥 Spectral Difference Heatmap" : "🔥 Bản đồ khác biệt phổ");
        _compareModeBox.Items.Add(en ? "🌈 Multispectral False-Color" : "🌈 Tổ hợp màu giả đa phổ");
        _compareModeBox.SelectedIndex = idx;
    }

    private static Button MakeButton(string text, RoutedEventHandler action)
    {
        var button = new Button { Content = text, MinHeight = 42, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 0) };
        button.Click += action;
        return button;
    }

    public void SetImages(ObservableCollection<RecentImageItem> images)
    {
        if (_images is not null) _images.CollectionChanged -= ImagesChanged;
        _images = images;
        _images.CollectionChanged += ImagesChanged;
        RefreshChoices();
    }

    public void Release()
    {
        if (_images is not null) _images.CollectionChanged -= ImagesChanged;
        _refreshTimer.Stop();
    }

    public void SetLanguage(string language)
    {
        var prevRefreshing = _refreshing;
        _refreshing = true;
        try
        {
            PopulateCompareModes();
            _reportBtn.Content = "📄 " + (language == "en" ? "Export Report" : "Xuất báo cáo");
            _restoreSetupBtn.Content = language == "en" ? "↺ Restore Setup" : "↺ Khôi phục thông số chụp";
        }
        finally { _refreshing = prevRefreshing; }
        UiText.LocalizeTree(this);
        RefreshChoices();
        SetZoom(_zoom);
    }

    private void ImagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    public void OpenLatest()
    {
        if (_images?.FirstOrDefault() is { } item) OpenImage(item.Path);
    }

    public void OpenImage(string path)
    {
        _pathA = path;
        _compare.IsChecked = false;
        SetZoom(1);
        RefreshChoices();
    }

    public void SetComparison(bool enabled)
    {
        _compare.IsChecked = enabled && _choices.Count >= 2;
    }

    private void RefreshChoices()
    {
        _refreshing = true;
        try
        {
            var items = _images?.ToList() ?? new List<RecentImageItem>();
            foreach (var path in new[] { _pathA, _pathB }.Where(path => path is not null))
            {
                if (items.Any(item => item.Path == path) || !File.Exists(path)) continue;
                try { items.Add(RecentImageItem.FromPath(path!)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
            }
            _choices.Clear();
            foreach (var item in items) _choices.Add(item);
            _selectA.SelectedItem = items.FirstOrDefault(item => item.Path == _pathA) ?? items.FirstOrDefault();
            _selectB.SelectedItem = items.FirstOrDefault(item => item.Path == _pathB) ?? items.Skip(1).FirstOrDefault() ?? items.FirstOrDefault();
            _pathA = (_selectA.SelectedItem as RecentImageItem)?.Path;
            _pathB = (_selectB.SelectedItem as RecentImageItem)?.Path;
            _compare.IsEnabled = items.Count >= 2;
            _compare.ToolTip = items.Count >= 2 ? UiText.Text("Đặt hai ảnh cạnh nhau để đối chiếu") : UiText.Text("Cần ít nhất hai ảnh để so sánh");
            if (items.Count < 2) _compare.IsChecked = false;
            _reportBtn.IsEnabled = items.Count > 0;
            _count.Text = items.Count == 0 ? UiText.Text("Chụp ảnh ở trang Vận hành để xem lại tại đây.") : UiText.Text($"{items.Count} ảnh • Mỗi màn có thể xem ảnh riêng");
            RebuildThumbStrip(items);
        }
        finally { _refreshing = false; }
        UpdateComparison();
    }

    private void RebuildThumbStrip(IReadOnlyList<RecentImageItem> items)
    {
        _thumbStrip.Children.Clear();
        _thumbStripScroll.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in items)
        {
            var isSelected = string.Equals(item.Path, _pathA, StringComparison.OrdinalIgnoreCase);
            var stack = new StackPanel { Width = 88 };
            stack.Children.Add(new Border
            {
                Width = 84,
                Height = 52,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
                ClipToBounds = true,
                Child = new Image
                {
                    Source = item.Thumbnail,
                    Stretch = Stretch.UniformToFill
                }
            });
            var label = new TextBlock
            {
                Text = item.LightId,
                FontSize = 10.5,
                FontWeight = isSelected ? FontWeights.Bold : FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0)
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, isSelected ? "AccentBadgeForegroundBrush" : "MutedTextBrush");
            stack.Children.Add(label);

            var btn = new Button
            {
                Content = stack,
                Padding = new Thickness(4),
                Margin = new Thickness(0, 0, 7, 0),
                BorderThickness = new Thickness(isSelected ? 2 : 1),
                ToolTip = $"{item.FileName} ({item.CapturedAt})"
            };
            if (isSelected)
            {
                btn.SetResourceReference(Control.BorderBrushProperty, "SelectedLightBrush");
                btn.SetResourceReference(Control.BackgroundProperty, "AccentBadgeBackgroundBrush");
            }
            var capturedItem = item;
            btn.Click += (_, _) =>
            {
                _selectA.SelectedItem = capturedItem;
            };
            _thumbStrip.Children.Add(btn);
        }
    }

    private void UpdateComparison()
    {
        var compare = IsComparing;
        _selectionB.Visibility = compare ? Visibility.Visible : Visibility.Collapsed;
        _compareModeBox.Visibility = compare ? Visibility.Visible : Visibility.Collapsed;

        var mode = CurrentCompareMode;
        var showDualPanes = compare && mode == CompareMode.SideBySide;
        _paneB.Root.Visibility = showDualPanes ? Visibility.Visible : Visibility.Collapsed;
        _panes.ColumnDefinitions[1].Width = showDualPanes ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        _curtainBar.Visibility = compare && mode == CompareMode.CurtainWipe ? Visibility.Visible : Visibility.Collapsed;

        LoadSelected();
    }

    private void LoadSelected()
    {
        _paneA.ClearOverlay();
        _paneA.Load(_pathA);

        _currentMeta = CaptureMetadata.TryLoadForImage(_pathA);
        if (_currentMeta is not null)
        {
            _metaText.Text = "ℹ " + _currentMeta.ToSummaryLine(UiText.Language == "en");
            _metaBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _metaBanner.Visibility = Visibility.Collapsed;
        }

        if (IsComparing)
        {
            _paneB.Load(_pathB);
            var mode = CurrentCompareMode;
            if (mode == CompareMode.CurtainWipe && _paneA.Bitmap is not null && _paneB.Bitmap is not null)
            {
                _paneA.SetCurtainOverlay(_paneB.Bitmap, _curtainSlider.Value / 100.0);
            }
            else if (mode == CompareMode.DifferenceHeatmap && _paneA.Bitmap is not null && _paneB.Bitmap is not null)
            {
                _paneA.SetComputedBitmap(ImageEditorService.CreateDifferenceHeatmap(_paneA.Bitmap, _paneB.Bitmap));
            }
            else if (mode == CompareMode.FalseColor && _paneA.Bitmap is not null && _paneB.Bitmap is not null)
            {
                _paneA.SetComputedBitmap(ImageEditorService.CreateFalseColorComposite(_paneA.Bitmap, _paneB.Bitmap));
            }
        }

        _edit.IsEnabled = _pathA is not null && _paneA.HasImage;
        _paneA.SetZoom(_zoom);
        _paneB.SetZoom(_zoom);
    }

    public void SetZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, 0.25, 8);
        _zoomText.Text = Math.Abs(_zoom - 1) < 0.001 ? UiText.Text("Vừa khung") : $"{_zoom:P0}";
        _paneA.SetZoom(_zoom);
        _paneB.SetZoom(_zoom);
    }

    private sealed class ReviewPane
    {
        public Border Root { get; } = new() { Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)), BorderBrush = new SolidColorBrush(Color.FromRgb(30, 41, 59)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Margin = new Thickness(4), ClipToBounds = true };
        private readonly Grid _canvasGrid = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly Image _image = new() { Stretch = Stretch.Uniform };
        private readonly Image _overlayImage = new() { Stretch = Stretch.Fill, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        private readonly Rectangle _curtainLine = new() { Width = 2, Fill = new SolidColorBrush(Color.FromRgb(56, 189, 248)), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        private readonly TextBlock _empty = new() { Text = UiText.Text("Chưa có ảnh"), Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16) };
        private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, PanningMode = PanningMode.Both };
        private string? _loadedPath;
        private DateTime _loadedWriteTime;
        private BitmapSource? _bitmap;
        private BitmapSource? _displayBitmap;
        private double _zoom = 1;
        private double _curtainRatio = 0.5;
        private bool _hasCurtain;
        private Point? _drag;
        private double _startX, _startY;
        private bool _syncingPan;

        public BitmapSource? Bitmap => _bitmap;
        public bool HasImage => _bitmap is not null;
        public event Action<int>? WheelZoomRequested;
        public event Action<double, double>? PanChanged;

        public ReviewPane()
        {
            _canvasGrid.Children.Add(_image);
            _canvasGrid.Children.Add(_overlayImage);
            _canvasGrid.Children.Add(_curtainLine);
            var grid = new Grid();
            _scroll.Content = _canvasGrid;
            grid.Children.Add(_scroll);
            grid.Children.Add(_empty);
            Root.Child = grid;
            Root.SizeChanged += (_, _) => Fit();
            Root.PreviewMouseWheel += (_, e) =>
            {
                if (_bitmap is null) return;
                WheelZoomRequested?.Invoke(e.Delta);
                e.Handled = true;
            };
            _scroll.ScrollChanged += (_, _) =>
            {
                if (_syncingPan || _scroll.ScrollableWidth <= 0 && _scroll.ScrollableHeight <= 0) return;
                var rx = _scroll.ScrollableWidth > 0 ? _scroll.HorizontalOffset / _scroll.ScrollableWidth : 0;
                var ry = _scroll.ScrollableHeight > 0 ? _scroll.VerticalOffset / _scroll.ScrollableHeight : 0;
                PanChanged?.Invoke(rx, ry);
            };
            _canvasGrid.MouseLeftButtonDown += (_, e) =>
            {
                if (_zoom <= 1) return;
                _drag = e.GetPosition(Root); _startX = _scroll.HorizontalOffset; _startY = _scroll.VerticalOffset;
                _canvasGrid.CaptureMouse(); _canvasGrid.Cursor = Cursors.Hand; e.Handled = true;
            };
            _canvasGrid.MouseMove += (_, e) =>
            {
                if (_drag is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
                var point = e.GetPosition(Root);
                _scroll.ScrollToHorizontalOffset(_startX + start.X - point.X);
                _scroll.ScrollToVerticalOffset(_startY + start.Y - point.Y);
            };
            _canvasGrid.MouseLeftButtonUp += (_, _) => { _drag = null; _canvasGrid.ReleaseMouseCapture(); _canvasGrid.Cursor = Cursors.Arrow; };
        }

        public void SyncPan(double xRatio, double yRatio)
        {
            if (_syncingPan) return;
            _syncingPan = true;
            try
            {
                if (_scroll.ScrollableWidth > 0) _scroll.ScrollToHorizontalOffset(xRatio * _scroll.ScrollableWidth);
                if (_scroll.ScrollableHeight > 0) _scroll.ScrollToVerticalOffset(yRatio * _scroll.ScrollableHeight);
            }
            finally { _syncingPan = false; }
        }

        public void ClearOverlay()
        {
            _hasCurtain = false;
            _overlayImage.Source = null;
            _overlayImage.Visibility = Visibility.Collapsed;
            _curtainLine.Visibility = Visibility.Collapsed;
            if (_bitmap is not null)
            {
                _displayBitmap = _bitmap;
                _image.Source = _bitmap;
            }
        }

        public void SetComputedBitmap(BitmapSource computed)
        {
            _hasCurtain = false;
            _overlayImage.Visibility = Visibility.Collapsed;
            _curtainLine.Visibility = Visibility.Collapsed;
            _displayBitmap = computed;
            _image.Source = computed;
            Fit();
        }

        public void SetCurtainOverlay(BitmapSource overlay, double ratio)
        {
            _hasCurtain = true;
            _curtainRatio = Math.Clamp(ratio, 0, 1);
            _overlayImage.Source = overlay;
            _overlayImage.Visibility = Visibility.Visible;
            _curtainLine.Visibility = Visibility.Visible;
            Fit();
        }

        public void SetCurtainRatio(double ratio)
        {
            if (!_hasCurtain) return;
            _curtainRatio = Math.Clamp(ratio, 0, 1);
            UpdateCurtainClip();
        }

        public void Load(string? path)
        {
            if (path == _loadedPath && _bitmap is not null && path is not null && File.Exists(path) && File.GetLastWriteTimeUtc(path) == _loadedWriteTime)
            {
                _displayBitmap = _bitmap;
                _image.Source = _bitmap;
                return;
            }
            _loadedPath = path;
            _bitmap = null;
            _displayBitmap = null;
            _image.Source = null;
            _empty.Visibility = Visibility.Visible;
            _empty.Text = UiText.Text("Chưa có ảnh");
            if (path is null) return;
            try
            {
                var image = new BitmapImage();
                image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                image.UriSource = new Uri(path, UriKind.Absolute); image.EndInit(); image.Freeze();
                _bitmap = image;
                _displayBitmap = image;
                _image.Source = image;
                _empty.Visibility = Visibility.Collapsed;
                _loadedWriteTime = File.GetLastWriteTimeUtc(path);
                Fit();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
            { _empty.Text = UiText.Text("Không mở được ảnh. Kiểm tra tệp ảnh còn trong thư mục lưu."); }
        }

        public void SetZoom(double zoom)
        {
            _zoom = zoom;
            Fit();
            if (zoom <= 1)
            {
                _scroll.ScrollToHorizontalOffset(0);
                _scroll.ScrollToVerticalOffset(0);
            }
        }

        private void Fit()
        {
            var bmp = _displayBitmap ?? _bitmap;
            if (bmp is null) return;
            var factor = Math.Min(Math.Max(1, Root.ActualWidth - 20) / bmp.PixelWidth, Math.Max(1, Root.ActualHeight - 20) / bmp.PixelHeight);
            var w = bmp.PixelWidth * factor * _zoom;
            var h = bmp.PixelHeight * factor * _zoom;
            _canvasGrid.Width = w;
            _canvasGrid.Height = h;
            _image.Width = w;
            _image.Height = h;
            _overlayImage.Width = w;
            _overlayImage.Height = h;
            UpdateCurtainClip();
        }

        private void UpdateCurtainClip()
        {
            if (!_hasCurtain || _canvasGrid.Width <= 0 || double.IsNaN(_canvasGrid.Width)) return;
            var splitX = _canvasGrid.Width * _curtainRatio;
            // Show Image A on the left (0..splitX) and Image B on the right (splitX..Width)
            _overlayImage.Clip = new RectangleGeometry(new Rect(splitX, 0, Math.Max(0, _canvasGrid.Width - splitX), _canvasGrid.Height));
            _curtainLine.Height = _canvasGrid.Height;
            _curtainLine.Margin = new Thickness(Math.Clamp(splitX - 1, 0, Math.Max(0, _canvasGrid.Width - 2)), 0, 0, 0);
        }
    }
}
