using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace H08Multispectral;

public partial class MainWindow
{
    private readonly MainWindow? _controllerWindow;
    private readonly List<MainWindow> _displayWindows = new();
    private readonly DispatcherTimer _displayChangeTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _sharedUiTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private Dictionary<string, FrameworkElement> _sharedControls = new();
    private Dictionary<FrameworkElement, string> _sharedControlKeys = new();
    private bool _synchronizingSharedUi;
    private string? _displayName;
    private HwndSource? _displaySource;
    private bool _displaysInitialized;
    private string _lastDisplayLanguage = string.Empty;
    private string _settingsLayoutKey = string.Empty;
    private MainWindow? _interactionDisplay;
    private Window InteractionDisplay => _interactionDisplay ?? this;

    private void InitializeDisplaySupport()
    {
        SourceInitialized += (_, _) =>
        {
            _displaySource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            _displaySource?.AddHook(DisplayMessage);
            var monitor = DisplayMonitor.GetAll().FirstOrDefault(item => item.Name == _displayName)
                ?? DisplayMonitor.GetAll().FirstOrDefault(item => item.Primary);
            if (monitor is not null) FitDisplay(monitor);
        };
        Closed += (_, _) =>
        {
            _displaySource?.RemoveHook(DisplayMessage);
            _sharedUiTimer.Stop();
            _displayChangeTimer.Stop();
            if (_controllerWindow is not null) _controllerWindow._displayWindows.Remove(this);
        };
        _displayChangeTimer.Tick += (_, _) =>
        {
            _displayChangeTimer.Stop();
            ReconcileDisplays();
        };
        _sharedUiTimer.Tick += (_, _) => SynchronizeDisplayWindows();
    }

    private nint DisplayMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0024)
        {
            DisplayMonitor.SetMaximizedBounds(window, lParam);
            handled = true;
        }
        else if (message is 0x007E or 0x02E0 or 0x001A)
        {
            // Let WPF process per-monitor DPI first, then recheck work areas.
            var owner = _controllerWindow ?? this;
            if (!owner._isClosing)
            {
                owner._displayChangeTimer.Stop();
                owner._displayChangeTimer.Start();
            }
        }
        return 0;
    }

    private void FitDisplay(DisplayMonitor monitor)
    {
        _displayName = monitor.Name;
        WindowState = WindowState.Normal;
        DisplayMonitor.Place(new WindowInteropHelper(this).Handle, monitor);
        WindowState = WindowState.Maximized;
    }

    private void StartDisplayWindows()
    {
        BuildSharedControlMap();
        _displaysInitialized = true;
        if (_controllerWindow is not null)
        {
            _controllerWindow.CopyStateToDisplay(this);
            return;
        }
        ReconcileDisplays();
        _sharedUiTimer.Start();
    }

    private void ReconcileDisplays()
    {
        if (_controllerWindow is not null || _isClosing || !_displaysInitialized) return;
        var monitors = DisplayMonitor.GetAll();
        var primary = monitors.FirstOrDefault(item => item.Primary) ?? monitors.FirstOrDefault();
        if (primary is null) return;
        FitDisplay(primary);
        foreach (var display in _displayWindows.ToArray())
        {
            var target = monitors.FirstOrDefault(item => !item.Primary && item.Name == display._displayName);
            if (target is null) display.Close();
            else display.FitDisplay(target);
        }
        foreach (var target in monitors.Where(item => item.Name != primary.Name))
        {
            if (_displayWindows.Any(display => display._displayName == target.Name)) continue;
            var display = new MainWindow(_settingsService, _currentUser, this) { _displayName = target.Name, ShowInTaskbar = false, Owner = this };
            _displayWindows.Add(display);
            display.Show();
        }
    }

    private void ApplyResponsiveLayout(double width, double height)
    {
        if (HomeTabContent is null) return;
        var compact = width < 1150;
        RecentCapturesPanel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        RecentCapturesColumn.MinWidth = 0;
        RecentCapturesColumn.Width = compact ? new GridLength(0) : new GridLength(Math.Clamp(width * 0.17, 190, 264));
        PreviewColumn.MinWidth = 0;
        LightControlsColumn.MinWidth = 0;
        LightControlsColumn.Width = new GridLength(Math.Clamp(width * 0.26, 254, 340));
        HomeTabContent.Margin = new Thickness(compact ? 8 : 12);
        LiveCameraPanel.Margin = new Thickness(0, 0, compact ? 8 : 12, 0);
        LiveCameraPanel.Padding = new Thickness(compact ? 8 : 12);
        foreach (var button in CameraToolbar.Children.OfType<Button>()) button.Height = 48;
        foreach (var button in _lightButtons) button.Height = 44;
        StorageSidebarColumn.Width = new GridLength(Math.Clamp(width * 0.28, 250, 340));
        var settingsColumns = width < 850 ? 1 : width < 1250 ? 2 : 3;
        var cards = CameraSettingsGrid.Children.OfType<Border>().Where(card => card.Visibility != Visibility.Collapsed).ToArray();
        var settingsKey = $"{settingsColumns}:{_maintenanceMode}:{cards.Length}";
        if (_settingsLayoutKey != settingsKey)
        {
            _settingsLayoutKey = settingsKey;
            CameraSettingsGrid.ColumnDefinitions.Clear();
            CameraSettingsGrid.RowDefinitions.Clear();
            for (var column = 0; column < settingsColumns; column++) CameraSettingsGrid.ColumnDefinitions.Add(new ColumnDefinition());
            for (var row = 0; row < (cards.Length + settingsColumns - 1) / settingsColumns; row++)
                CameraSettingsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var index = 0; index < cards.Length; index++)
            {
                Grid.SetRow(cards[index], index / settingsColumns);
                Grid.SetColumn(cards[index], index % settingsColumns);
                Grid.SetColumnSpan(cards[index], 1);
                cards[index].Margin = new Thickness(0, 0, index % settingsColumns == settingsColumns - 1 ? 0 : 8, 8);
            }
        }
        if (width < 900)
        {
            HomeTabButton.MinWidth = 76;
            CameraSettingsTabButton.MinWidth = 86;
            ImageStorageTabButton.MinWidth = 92;
            OcrTabButton.MinWidth = 92;
            IpiTabButton.MinWidth = 88;
            GuideTabButton.MinWidth = 76;
        }
        else
        {
            HomeTabButton.MinWidth = CameraSettingsTabButton.MinWidth = 100;
            ImageStorageTabButton.MinWidth = 112;
            OcrTabButton.MinWidth = 114;
            IpiTabButton.MinWidth = 108;
            GuideTabButton.MinWidth = 96;
        }
    }

    private static IEnumerable<FrameworkElement> SharedElements(DependencyObject root)
    {
        foreach (var item in LogicalTreeHelper.GetChildren(root))
        {
            if (item is not DependencyObject dependency) continue;
            if (item is FrameworkElement element) yield return element;
            if (item is ImageReviewControl or OcrAnalysisControl or IpiAnalysisControl) continue;
            foreach (var descendant in SharedElements(dependency)) yield return descendant;
        }
    }

    private void BuildSharedControlMap()
    {
        _sharedControls = new Dictionary<string, FrameworkElement>();
        _sharedControlKeys = new Dictionary<FrameworkElement, string>();
        foreach (var element in SharedElements(this))
        {
            var key = !string.IsNullOrEmpty(element.Name) ? "name:" + element.Name
                : element.Tag is LightChannel light ? "light:" + light.Id
                : element.Tag is not null ? element.GetType().Name + ":tag:" + element.Tag
                : null;
            if (key is null) continue;
            _sharedControls.TryAdd(key, element);
            _sharedControlKeys.TryAdd(element, key);
            if (element is TextBox textBox) textBox.TextChanged += SharedTextChanged;
        }
    }

    private void SharedTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_synchronizingSharedUi || _controllerWindow is null || !IsLoaded) return;
        CopyInputToController(sender);
    }

    private void CopyInputToController(object sender)
    {
        if (_controllerWindow is null || sender is not FrameworkElement source
            || !_sharedControlKeys.TryGetValue(source, out var key)
            || !_controllerWindow._sharedControls.TryGetValue(key, out var target)) return;
        _controllerWindow._synchronizingSharedUi = true;
        try { CopyElementState(source, target, inputsOnly: true); }
        finally { _controllerWindow._synchronizingSharedUi = false; }
    }

    // All displays execute actions through one controller window. They share the
    // existing hardware services and model collections; only the owner starts,
    // reconnects or disposes devices. Synchronization never replays hardware commands.
    private bool ForwardDisplayAction(string handler, object sender, EventArgs args)
    {
        if (_synchronizingSharedUi) return true;
        if (_controllerWindow is null) return false;
        if (!IsLoaded || _controllerWindow._isClosing) return true;
        CopyInputToController(sender);
        object targetSender = sender;
        if (sender is FrameworkElement source && _sharedControlKeys.TryGetValue(source, out var key)
            && _controllerWindow._sharedControls.TryGetValue(key, out var target)) targetSender = target;
        var method = typeof(MainWindow).GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(handler);
        var previousDisplay = _controllerWindow._interactionDisplay;
        _controllerWindow._interactionDisplay = this;
        try { method.Invoke(_controllerWindow, new[] { targetSender, args }); }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); }
        finally { _controllerWindow._interactionDisplay = previousDisplay; }
        _controllerWindow.SynchronizeDisplayWindows();
        return true;
    }

    private void SynchronizeDisplayWindows()
    {
        foreach (var display in _displayWindows.ToArray())
            if (display.IsLoaded) CopyStateToDisplay(display);
    }

    private void CopyStateToDisplay(MainWindow display)
    {
        display._synchronizingSharedUi = true;
        try
        {
            var modeChanged = display._maintenanceMode != _maintenanceMode || display._lastDisplayLanguage != _settingsService.Current.UiLanguage;
            display._maintenanceMode = _maintenanceMode;
            display._cameraReady = _cameraReady;
            display._cameraCommandInProgress = _cameraCommandInProgress;
            display._lightReady = _lightReady;
            display.activeLight = activeLight;
            display.selectedLight = selectedLight;
            display.motorIsOn = motorIsOn;
            display._cameraFreezeEnabled = _cameraFreezeEnabled;
            display._cameraIcrEnabled = _cameraIcrEnabled;
            if (modeChanged)
            {
                display._lastDisplayLanguage = _settingsService.Current.UiLanguage;
                display.ApplyLanguage(_settingsService.Current.UiLanguage);
            }
            foreach (var (key, source) in _sharedControls)
            {
                if (source.Name is "HomeTabButton" or "CameraSettingsTabButton" or "ImageStorageTabButton" or "OcrTabButton" or "IpiTabButton" or "GuideTabButton" or "ReviewTabButton"
                    or "HomeTabContent" or "CameraSettingsTabContent" or "ImageStorageTabContent" or "OcrTabContent" or "IpiTabContent" or "GuideTabContent" or "ReviewTabContent" or "ReviewImages" or "OcrAnalysisPanel" or "IpiAnalysisPanel") continue;
                if (!display._sharedControls.TryGetValue(key, out var target)) continue;
                if (target is TextBox { IsKeyboardFocusWithin: true } or ComboBox { IsDropDownOpen: true }) continue;
                CopyElementState(source, target, inputsOnly: false);
            }
            display.RefreshLightUI();
            display.RefreshMotorUI();
            display.UpdateOperatorAvailability();
            display.RefreshCaptureFeedback();
            display.ApplyResponsiveLayout(display.ActualWidth, display.ActualHeight);
        }
        finally { display._synchronizingSharedUi = false; }
    }

    private static void CopyElementState(FrameworkElement source, FrameworkElement target, bool inputsOnly)
    {
        switch (source)
        {
            case TextBox text when target is TextBox other:
                if (other.Text != text.Text) other.Text = text.Text;
                break;
            case ComboBox combo when target is ComboBox other:
                if (!ReferenceEquals(other.ItemsSource, combo.ItemsSource)) other.ItemsSource = combo.ItemsSource;
                if (other.SelectedIndex != combo.SelectedIndex) other.SelectedIndex = combo.SelectedIndex;
                break;
            case Slider slider when target is Slider other:
                if (other.Value != slider.Value) other.Value = slider.Value;
                break;
            case ToggleButton toggle when target is ToggleButton other:
                other.IsChecked = toggle.IsChecked;
                if (toggle.Content is string content) other.Content = content;
                break;
            case ListBox list when target is ListBox other:
                other.SelectedItem = list.SelectedItem;
                break;
        }
        if (inputsOnly) return;
        // A few layout elements intentionally differ between small and large panels.
        if (source.Name is not ("RecentCapturesPanel" or "LiveCameraPanel" or "HomeTabContent")) target.Visibility = source.Visibility;
        if (source.Name == "HomeTabContent") target.Visibility = source.Visibility;
        if (source is TextBlock textBlock && target is TextBlock otherText)
        {
            otherText.Text = textBlock.Text;
            otherText.Foreground = textBlock.Foreground;
        }
        if (source is Image image && target is Image otherImage)
        {
            otherImage.Source = image.Source;
            otherImage.LayoutTransform = image.LayoutTransform;
            otherImage.RenderTransform = image.RenderTransform;
            otherImage.RenderTransformOrigin = image.RenderTransformOrigin;
        }
        if (source is Control control && target is Control otherControl)
        {
            otherControl.IsEnabled = control.IsEnabled;
            if (control is Button button && otherControl is Button otherButton && button.Content is string textContent)
                otherButton.Content = textContent;
        }
    }
}
