using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace H08Multispectral;

/// <summary>Local review state; every display can inspect different shared captures.</summary>
public sealed class ImageReviewControl : UserControl
{
    private readonly ObservableCollection<RecentImageItem> _choices = new();
    private ObservableCollection<RecentImageItem>? _images;
    private readonly ComboBox _selectA = new() { DisplayMemberPath = "FileName", MinHeight = 44 };
    private readonly ComboBox _selectB = new() { DisplayMemberPath = "FileName", MinHeight = 44 };
    private readonly ToggleButton _compare = new() { Content = UiText.Text("So sánh hai ảnh"), MinHeight = 48, Padding = new Thickness(12, 4, 12, 4) };
    private readonly TextBlock _count = new() { Foreground = Brushes.SlateGray, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _zoomText = new() { Text = UiText.Text("Vừa khung"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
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
    private readonly Button _ocr;
    private readonly Button _ipi;
    private double _zoom = 1;
    private bool _refreshing;
    private string? _pathA;
    private string? _pathB;

    public event EventHandler<string>? EditImageRequested;
    public event EventHandler<string>? OcrImageRequested;
    public event EventHandler<string>? IpiImageRequested;
    public bool IsComparing => _compare.IsChecked == true;
    public string? SelectedImagePath => _pathA;
    public double ZoomFactor => _zoom;

    public ImageReviewControl()
    {
        var root = new Grid { Margin = new Thickness(10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(actions, Dock.Right);
        actions.Children.Add(MakeButton(UiText.Text("Ảnh mới nhất"), (_, _) => OpenLatest()));
        _compare.Margin = new Thickness(6, 0, 0, 0);
        _compare.ToolTip = UiText.Text("Đặt hai ảnh cạnh nhau để đối chiếu. Mỗi màn có thể chọn ảnh riêng.");
        ToolTipService.SetShowOnDisabled(_compare, true);
        actions.Children.Add(_compare);
        heading.Children.Add(actions);
        var title = new StackPanel();
        title.Children.Add(new TextBlock { Text = UiText.Text("Ảnh đã chụp"), FontSize = 18, FontWeight = FontWeights.SemiBold });
        title.Children.Add(_count);
        heading.Children.Add(title);
        root.Children.Add(heading);
        var selectors = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        selectors.ColumnDefinitions.Add(new ColumnDefinition());
        selectors.ColumnDefinitions.Add(new ColumnDefinition());
        var selectionA = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
        selectionA.Children.Add(new TextBlock { Text = UiText.Text("Ảnh A"), Margin = new Thickness(0, 0, 0, 4) });
        selectionA.Children.Add(_selectA);
        _selectionB.Margin = new Thickness(6, 0, 0, 0);
        _selectionB.Children.Add(new TextBlock { Text = UiText.Text("Ảnh B"), Margin = new Thickness(0, 0, 0, 4) });
        _selectionB.Children.Add(_selectB);
        Grid.SetColumn(_selectionB, 1);
        selectors.Children.Add(selectionA);
        selectors.Children.Add(_selectionB);
        Grid.SetRow(selectors, 1);
        root.Children.Add(selectors);
        _panes.ColumnDefinitions.Add(new ColumnDefinition());
        _panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        _panes.Children.Add(_paneA.Root);
        _panes.Children.Add(_paneB.Root);
        Grid.SetColumn(_paneB.Root, 1);
        Grid.SetRow(_panes, 2);
        root.Children.Add(_panes);
        _paneA.WheelZoomRequested += delta => SetZoom(_zoom * (delta > 0 ? 1.15 : 1.0 / 1.15));
        _paneB.WheelZoomRequested += delta => SetZoom(_zoom * (delta > 0 ? 1.15 : 1.0 / 1.15));
        _paneA.PanChanged += (xRatio, yRatio) => { if (IsComparing) _paneB.SyncPan(xRatio, yRatio); };
        _paneB.PanChanged += (xRatio, yRatio) => { if (IsComparing) _paneA.SyncPan(xRatio, yRatio); };
        _thumbStripScroll.Content = _thumbStrip;
        Grid.SetRow(_thumbStripScroll, 3);
        root.Children.Add(_thumbStripScroll);
        var footer = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(MakeButton(UiText.Text("Thu nhỏ"), (_, _) => SetZoom(_zoom / 1.25)));
        footer.Children.Add(_zoomText);
        footer.Children.Add(MakeButton(UiText.Text("Phóng to"), (_, _) => SetZoom(_zoom * 1.25)));
        footer.Children.Add(MakeButton(UiText.Text("Vừa khung"), (_, _) => SetZoom(1)));
        _edit = MakeButton(UiText.Text("Chỉnh ảnh A"), (_, _) => { if (_pathA is not null) EditImageRequested?.Invoke(this, _pathA); });
        footer.Children.Add(_edit);
        _ocr = MakeButton(UiText.Text("Phân tích OCR ảnh A"), (_, _) => { if (_pathA is not null) OcrImageRequested?.Invoke(this, _pathA); });
        footer.Children.Add(_ocr);
        _ipi = MakeButton(UiText.Text("Phân tích IPI ảnh A"), (_, _) => { if (_pathA is not null) IpiImageRequested?.Invoke(this, _pathA); });
        footer.Children.Add(_ipi);
        footer.Children.Add(new TextBlock { Text = UiText.Text("Kéo ảnh để di chuyển • Cuộn chuột để phóng to/thu nhỏ"), Foreground = Brushes.SlateGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) });
        Grid.SetRow(footer, 4);
        root.Children.Add(footer);
        Content = root;
        _selectA.ItemsSource = _choices;
        _selectB.ItemsSource = _choices;
        System.Windows.Automation.AutomationProperties.SetName(_selectA, UiText.Text("Chọn ảnh A"));
        System.Windows.Automation.AutomationProperties.SetName(_selectB, UiText.Text("Chọn ảnh B"));
        _selectA.SelectionChanged += (_, _) => { if (!_refreshing) { _pathA = (_selectA.SelectedItem as RecentImageItem)?.Path; LoadSelected(); } };
        _selectB.SelectionChanged += (_, _) => { if (!_refreshing) { _pathB = (_selectB.SelectedItem as RecentImageItem)?.Path; LoadSelected(); } };
        _compare.Checked += (_, _) => UpdateComparison();
        _compare.Unchecked += (_, _) => UpdateComparison();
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

    private static Button MakeButton(string text, RoutedEventHandler action)
    {
        var button = new Button { Content = text, MinHeight = 48, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 0) };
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
            _count.Text = items.Count == 0 ? UiText.Text("Chụp ảnh ở trang Vận hành để xem lại tại đây.") : UiText.Text($"{items.Count} ảnh • Mỗi màn có thể xem ảnh riêng");
            RebuildThumbStrip(items);
        }
        finally { _refreshing = false; }
        LoadSelected();
    }

    private void RebuildThumbStrip(IReadOnlyList<RecentImageItem> items)
    {
        _thumbStrip.Children.Clear();
        _thumbStripScroll.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in items)
        {
            var isSelected = string.Equals(item.Path, _pathA, StringComparison.OrdinalIgnoreCase);
            var stack = new StackPanel { Width = 86 };
            stack.Children.Add(new Image
            {
                Source = item.Thumbnail,
                Width = 82,
                Height = 50,
                Stretch = Stretch.UniformToFill
            });
            stack.Children.Add(new TextBlock
            {
                Text = item.LightId,
                FontSize = 10,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0)
            });

            var btn = new Button
            {
                Content = stack,
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 6, 0),
                BorderThickness = new Thickness(isSelected ? 2 : 1),
                ToolTip = $"{item.FileName} ({item.CapturedAt})"
            };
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
        _paneB.Root.Visibility = _selectionB.Visibility = compare ? Visibility.Visible : Visibility.Collapsed;
        _panes.ColumnDefinitions[1].Width = compare ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        LoadSelected();
    }

    private void LoadSelected()
    {
        _paneA.Load(_pathA);
        if (IsComparing) _paneB.Load(_pathB);
        _edit.IsEnabled = _pathA is not null && _paneA.HasImage;
        _ocr.IsEnabled = _pathA is not null && _paneA.HasImage;
        _ipi.IsEnabled = _pathA is not null && _paneA.HasImage;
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
        public Border Root { get; } = new() { Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)), CornerRadius = new CornerRadius(6), Margin = new Thickness(3), ClipToBounds = true };
        private readonly Image _image = new() { Stretch = Stretch.Uniform };
        private readonly TextBlock _empty = new() { Text = UiText.Text("Chưa có ảnh"), Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16) };
        private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, PanningMode = PanningMode.Both };
        private string? _loadedPath;
        private DateTime _loadedWriteTime;
        private BitmapSource? _bitmap;
        private double _zoom = 1;
        private Point? _drag;
        private double _startX, _startY;
        private bool _syncingPan;
        public bool HasImage => _bitmap is not null;
        public event Action<int>? WheelZoomRequested;
        public event Action<double, double>? PanChanged;

        public ReviewPane()
        {
            var grid = new Grid();
            _scroll.Content = _image;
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
            _image.MouseLeftButtonDown += (_, e) =>
            {
                if (_zoom <= 1) return;
                _drag = e.GetPosition(Root); _startX = _scroll.HorizontalOffset; _startY = _scroll.VerticalOffset;
                _image.CaptureMouse(); _image.Cursor = Cursors.Hand; e.Handled = true;
            };
            _image.MouseMove += (_, e) =>
            {
                if (_drag is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
                var point = e.GetPosition(Root);
                _scroll.ScrollToHorizontalOffset(_startX + start.X - point.X);
                _scroll.ScrollToVerticalOffset(_startY + start.Y - point.Y);
            };
            _image.MouseLeftButtonUp += (_, _) => { _drag = null; _image.ReleaseMouseCapture(); _image.Cursor = Cursors.Arrow; };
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

        public void Load(string? path)
        {
            if (path == _loadedPath && _bitmap is not null && File.GetLastWriteTimeUtc(path!) == _loadedWriteTime) return;
            _loadedPath = path;
            _bitmap = null;
            _image.Source = null;
            _empty.Visibility = Visibility.Visible;
            _empty.Text = UiText.Text("Chưa có ảnh");
            if (path is null) return;
            try
            {
                var image = new BitmapImage();
                image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                image.UriSource = new Uri(path, UriKind.Absolute); image.EndInit(); image.Freeze();
                _bitmap = image; _image.Source = image; _empty.Visibility = Visibility.Collapsed;
                _loadedWriteTime = File.GetLastWriteTimeUtc(path);
                Fit();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
            { _empty.Text = UiText.Text("Không mở được ảnh. Kiểm tra tệp ảnh còn trong thư mục lưu."); }
        }

        public void SetZoom(double zoom) { _zoom = zoom; Fit(); if (zoom <= 1) { _scroll.ScrollToHorizontalOffset(0); _scroll.ScrollToVerticalOffset(0); } }
        private void Fit()
        {
            if (_bitmap is null) return;
            var factor = Math.Min(Math.Max(1, Root.ActualWidth - 20) / _bitmap.PixelWidth, Math.Max(1, Root.ActualHeight - 20) / _bitmap.PixelHeight);
            _image.Width = _bitmap.PixelWidth * factor * _zoom;
            _image.Height = _bitmap.PixelHeight * factor * _zoom;
        }
    }
}
