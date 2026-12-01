using FieldProbe.App.Localization;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FieldProbe.App.Hmi;
using FieldProbe.App.ViewModels;
using FieldProbe.Core;

namespace FieldProbe.App.Views;

/// <summary>
/// Test screen (HMI): the user builds a free-form panel with lamps, buttons, displays, setpoints and bars
/// bound to the connections' variables, and operates the machine through it in "Run" mode.
/// </summary>
public partial class HmiWindow : Window
{
    private const double GridSize = 10;

    private readonly MainViewModel _main;
    private readonly ObservableCollection<HmiElementViewModel> _elements = new();
    private const int MaxImageBytes = 8 * 1024 * 1024;

    private readonly Dictionary<HmiElementViewModel, List<IDisposable>> _subscriptions = new();
    private readonly DispatcherTimer _attachTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stack<HmiScreenData> _history = new();

    private bool _fullscreen;
    private WindowState _previousState;
    private bool _navigating;

    private HmiScreenData? _screen;
    private HmiElementViewModel? _selected;
    private bool _running;

    // arrastar
    private HmiElementViewModel? _dragging;
    private Point _dragStart;
    private double _dragOriginX;
    private double _dragOriginY;

    // momentary button pressed
    private HmiElementViewModel? _pulseActive;

    public HmiWindow(MainViewModel main)
    {
        InitializeComponent();
        Language = XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag); // numbers with a decimal comma
        _main = main;
        ElementsHost.ItemsSource = _elements;

        TypeBox.ItemsSource = Enum.GetValues<DataType>();
        OrderBox.ItemsSource = Enum.GetValues<ByteOrder>();
        ButtonModeBox.ItemsSource = new Dictionary<HmiButtonMode, string>
        {
            [HmiButtonMode.Alternar] = Loc.T("Hmi.Btn.Toggle"),
            [HmiButtonMode.Pulso] = Loc.T("Hmi.Btn.Pulse"),
            [HmiButtonMode.Ligar] = Loc.T("Hmi.Btn.On"),
            [HmiButtonMode.Desligar] = Loc.T("Hmi.Btn.Off"),
            [HmiButtonMode.EscreverValor] = Loc.T("Hmi.Btn.Value")
        };
        var colors = HmiColors.All.Select(c => new ColorOption(c.Key, c.Value)).ToList();
        OnColorBox.ItemsSource = colors;
        OffColorBox.ItemsSource = colors;
        ThemeBox.ItemsSource = new Dictionary<HmiTheme, string>
        {
            [HmiTheme.Claro] = Loc.T("Hmi.Theme.Light"),
            [HmiTheme.WinCC] = "Industrial",
            [HmiTheme.AltoDesempenho] = Loc.T("Hmi.Theme.Isa")
        };
        ImageFitBox.ItemsSource = new Dictionary<HmiImageFit, string>
        {
            [HmiImageFit.Ajustar] = Loc.T("Hmi.Fit.Fit"),
            [HmiImageFit.Esticar] = Loc.T("Hmi.Fit.Stretch"),
            [HmiImageFit.Original] = Loc.T("Hmi.Fit.Original")
        };
        BlinkBox.ItemsSource = new Dictionary<HmiBlink, string>
        {
            [HmiBlink.Nunca] = Loc.T("Hmi.Blink.Never"),
            [HmiBlink.EmAlarme] = Loc.T("Hmi.Blink.Alarm"),
            [HmiBlink.QuandoLigado] = Loc.T("Hmi.Blink.On")
        };
        VisibleWhenBox.ItemsSource = new Dictionary<HmiVisibleWhen, string>
        {
            [HmiVisibleWhen.Sempre] = Loc.T("Hmi.Visible.Always"),
            [HmiVisibleWhen.BitLigado] = Loc.T("Hmi.Visible.BitOn"),
            [HmiVisibleWhen.BitDesligado] = Loc.T("Hmi.Visible.BitOff")
        };
        ZoomBox.ItemsSource = new[] { 50, 75, 100, 125, 150, 200 }.Select(z => new ZoomOption(z)).ToList();
        ZoomBox.SelectedIndex = 2;
        SurfaceScroll.PreviewMouseWheel += SurfaceScroll_PreviewMouseWheel;

        _attachTimer.Tick += (_, _) => AttachSubscriptions();
        _undoTimer.Tick += (_, _) => FlushUndo();
        _clock.Tick += (_, _) =>
        {
            ClockText.Text = DateTime.Now.ToString("dd/MM/yyyy  HH:mm:ss");
            UpdateAlarmBanner();
        };
        Activated += (_, _) => RefreshSources();
        Closed += (_, _) =>
        {
            StopRuntime();
            _clock.Stop();
        };
        _main.ProjectReplaced += OnProjectReplaced;
        Closed += (_, _) => _main.ProjectReplaced -= OnProjectReplaced;

        if (_main.HmiScreens.Count == 0)
            _main.HmiScreens.Add(new HmiScreenData { Name = Loc.F("Hmi.ScreenName", 1) });
        ScreensBox.ItemsSource = _main.HmiScreens;
        ScreensBox.SelectedIndex = 0;
        SetRunning(false);
    }

    public sealed record ColorOption(string Name, string Hex)
    {
        /// <summary>Displayed name (the value saved in the project is still <see cref="Name"/>).</summary>
        public string Label => Loc.T("Color." + Name);
    }

    private void OnProjectReplaced(object? sender, EventArgs e) => Close();

    /// <summary>Connections and items may change in the main window: refreshes the lists when coming back here.</summary>
    private void RefreshSources()
    {
        // The lists are swapped with the panel unbound from the element: changing the ItemsSource of a ComboBox
        // bound to the element would wipe the chosen connection/screen.
        var context = PropertiesPanel.DataContext;
        PropertiesPanel.DataContext = null;

        var names = _main.Connections.Select(c => c.Name).ToList();
        foreach (var name in _elements.Select(x => x.ConnectionName).Where(n => n.Length > 0 && !names.Contains(n)).Distinct().ToList())
            names.Add(name); // connection renamed/removed: the element does not lose its link
        if (ConnectionBox.ItemsSource is not List<string> current || !current.SequenceEqual(names))
        {
            ConnectionBox.ItemsSource = names;
            VisibilityConnectionBox.ItemsSource = names;
        }

        var screens = _main.HmiScreens.Select(x => x.Name).ToList();
        foreach (var target in _elements.Select(x => x.TargetScreen).Where(n => n.Length > 0 && !screens.Contains(n)).Distinct().ToList())
            screens.Add(target);
        if (TargetScreenBox.ItemsSource is not List<string> currentScreens || !currentScreens.SequenceEqual(screens))
            TargetScreenBox.ItemsSource = screens;

        WatchBox.ItemsSource = _main.WatchItems.ToList();
        PropertiesPanel.DataContext = context;
    }

    // ===================== Screens =====================

    private void ScreensBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ScreensBox.SelectedItem is HmiScreenData screen) ShowScreen(screen);
    }

    private void ShowScreen(HmiScreenData screen)
    {
        if (!_navigating && _screen is not null && _running && !ReferenceEquals(_screen, screen)) _history.Push(_screen);
        StopRuntime();
        _screen = screen;
        _elements.Clear();
        foreach (var data in screen.Elements) _elements.Add(Wrap(data));
        Surface.Width = screen.Width;
        Surface.Height = screen.Height;
        ScreenNameBox.Text = screen.Name;
        ScreenWidthBox.Text = screen.Width.ToString(CultureInfo.InvariantCulture);
        ScreenHeightBox.Text = screen.Height.ToString(CultureInfo.InvariantCulture);
        HeaderTitle.Text = screen.Name;
        ThemeBox.SelectedValue = screen.Theme;
        ImageFitBox.SelectedValue = screen.BackgroundFit;
        ApplyTheme();
        ApplyBackground();
        Select(null);
        ResetUndo();
        if (_running) StartRuntime();
        UpdateStatus();
    }

    private HmiElementViewModel Wrap(HmiElementData data)
    {
        var vm = new HmiElementViewModel(data)
        {
            IsEditMode = !_running,
            IsWinCC = _screen?.Theme is HmiTheme.WinCC or HmiTheme.AltoDesempenho,
            IsIsa = _screen?.Theme == HmiTheme.AltoDesempenho
        };
        vm.Changed += (_, _) => OnElementChanged();
        return vm;
    }

    private void NewScreen_Click(object sender, RoutedEventArgs e)
    {
        var screen = new HmiScreenData { Name = Loc.F("Hmi.ScreenName", _main.HmiScreens.Count + 1) };
        _main.HmiScreens.Add(screen);
        ScreensBox.Items.Refresh();
        ScreensBox.SelectedItem = screen;
        _main.MarkDirty();
    }

    private void ScreenName_LostFocus(object sender, RoutedEventArgs e) => RenameScreen();

    private void ScreenName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) RenameScreen();
    }

    private void RenameScreen()
    {
        var name = ScreenNameBox.Text.Trim();
        if (_screen is null || name.Length == 0 || name == _screen.Name) return;
        // buttons that navigate to this screen follow the new name
        foreach (var element in _main.HmiScreens.SelectMany(s => s.Elements).Where(e => e.TargetScreen == _screen.Name))
            element.TargetScreen = name;
        _screen.Name = name;
        HeaderTitle.Text = name;
        ScreensBox.Items.Refresh();
        _main.MarkDirty();
    }

    private void DeleteScreen_Click(object sender, RoutedEventArgs e)
    {
        if (_screen is null) return;
        if (MessageBox.Show(this, Loc.F("Hmi.DeleteScreenConfirm", _screen.Name, _screen.Elements.Count), Loc.T("Hmi.ExcluirTela"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        _main.HmiScreens.Remove(_screen);
        if (_main.HmiScreens.Count == 0) _main.HmiScreens.Add(new HmiScreenData { Name = Loc.F("Hmi.ScreenName", 1) });
        ScreensBox.Items.Refresh();
        ScreensBox.SelectedIndex = 0;
        _main.MarkDirty();
    }

    // ===================== Screen style: theme, background image, size =====================

    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_screen is null || ThemeBox.SelectedValue is not HmiTheme theme || theme == _screen.Theme) return;
        _screen.Theme = theme;
        ApplyTheme();
        _main.MarkDirty();
    }

    private void ApplyTheme()
    {
        var theme = _screen?.Theme ?? HmiTheme.Claro;
        var isa = theme == HmiTheme.AltoDesempenho;
        var industrial = theme is HmiTheme.WinCC or HmiTheme.AltoDesempenho;
        foreach (var vm in _elements)
        {
            vm.IsWinCC = industrial;
            vm.IsIsa = isa;
        }
        // ISA-101: neutral gray background (neither white nor dark) so the alarm color stands out
        Surface.Background = ToBrush(isa ? "#D9DBDE" : industrial ? "#C9D0D7" : "#FFFFFF");
        SurfaceFrame.BorderBrush = ToBrush(isa ? "#9AA0A6" : industrial ? "#5C6670" : "#D0D7DE");
        RunHeader.Background = ToBrush(isa ? "#4A5056" : industrial ? "#1E2D3D" : "#24292F");
        HeaderTitle.FontFamily = new FontFamily(industrial ? "Arial" : "Segoe UI");
    }

    private static SolidColorBrush ToBrush(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    private void BackgroundImage_Click(object sender, RoutedEventArgs e)
    {
        if (_screen is null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.T("Hmi.BackgroundTitle"),
            Filter = Loc.T("Hmi.ImageFilter")
        };
        if (dialog.ShowDialog(this) != true) return;

        byte[] bytes;
        BitmapImage image;
        try
        {
            bytes = File.ReadAllBytes(dialog.FileName);
            if (bytes.Length > MaxImageBytes)
            {
                MessageBox.Show(this, Loc.F("Hmi.ImageTooBig", bytes.Length / 1024 / 1024, MaxImageBytes / 1024 / 1024),
                    Loc.T("Hmi.ImageTooBigTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            image = LoadImage(bytes);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or FormatException)
        {
            MessageBox.Show(this, Loc.F("Hmi.ImageOpenFailed", ErrorText.Of(ex)), Loc.T("Hmi.BackgroundImage"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _screen.BackgroundImage = Convert.ToBase64String(bytes);
        var width = Math.Clamp(image.PixelWidth, 400, 3840);
        var height = Math.Clamp(image.PixelHeight, 300, 2160);
        if ((width != _screen.Width || height != _screen.Height) &&
            MessageBox.Show(this, Loc.F("Hmi.ResizeToImage", image.PixelWidth, image.PixelHeight, width, height),
                Loc.T("Hmi.BackgroundImage"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _screen.Width = width;
            _screen.Height = height;
            Surface.Width = width;
            Surface.Height = height;
            ScreenWidthBox.Text = width.ToString(CultureInfo.InvariantCulture);
            ScreenHeightBox.Text = height.ToString(CultureInfo.InvariantCulture);
        }
        ApplyBackground();
        _main.MarkDirty();
        StatusText.Text = Loc.F("Hmi.BackgroundSet", Path.GetFileName(dialog.FileName), bytes.Length / 1024);
    }

    private void RemoveImage_Click(object sender, RoutedEventArgs e)
    {
        if (_screen?.BackgroundImage is null) return;
        _screen.BackgroundImage = null;
        ApplyBackground();
        _main.MarkDirty();
    }

    private void ImageFitBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_screen is null || ImageFitBox.SelectedValue is not HmiImageFit fit || fit == _screen.BackgroundFit) return;
        _screen.BackgroundFit = fit;
        ApplyBackground();
        _main.MarkDirty();
    }

    private void ApplyBackground()
    {
        RemoveImageButton.IsEnabled = _screen?.BackgroundImage is not null;
        BgImage.Source = null;
        if (_screen?.BackgroundImage is not { Length: > 0 } base64) return;
        try
        {
            BgImage.Source = LoadImage(Convert.FromBase64String(base64));
            BgImage.Stretch = _screen.BackgroundFit switch
            {
                HmiImageFit.Esticar => Stretch.Fill,
                HmiImageFit.Original => Stretch.None,
                _ => Stretch.Uniform
            };
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or IOException)
        {
            StatusText.Text = Loc.F("Hmi.BackgroundCorrupt", ErrorText.Of(ex));
        }
    }

    private static BitmapImage LoadImage(byte[] bytes)
    {
        var image = new BitmapImage();
        using var stream = new MemoryStream(bytes);
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void ApplySize_Click(object sender, RoutedEventArgs e)
    {
        if (_screen is null) return;
        if (!int.TryParse(ScreenWidthBox.Text.Trim(), out var width) || !int.TryParse(ScreenHeightBox.Text.Trim(), out var height) ||
            width is < 400 or > 3840 || height is < 300 or > 2160)
        {
            StatusText.Text = Loc.T("Hmi.InvalidSize");
            return;
        }
        _screen.Width = width;
        _screen.Height = height;
        Surface.Width = width;
        Surface.Height = height;
        _main.MarkDirty();
        UpdateStatus();
    }

    // ===================== Navigation and full screen =====================

    private void GoToScreen(string name)
    {
        var target = _main.HmiScreens.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            StatusText.Text = name.Length == 0
                ? Loc.T("Hmi.NoTargetScreen")
                : Loc.F("Hmi.ScreenGone", name);
            return;
        }
        ScreensBox.SelectedItem = target; // ShowScreen stores the current screen in the history
    }

    private void GoBack()
    {
        while (_history.Count > 0)
        {
            var previous = _history.Pop();
            if (!_main.HmiScreens.Contains(previous)) continue;
            _navigating = true;
            try
            {
                ScreensBox.SelectedItem = previous;
            }
            finally
            {
                _navigating = false;
            }
            return;
        }
        StatusText.Text = Loc.T("Hmi.NoPreviousScreen");
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => SetFullscreen(!_fullscreen);

    private void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;
        if (on)
        {
            _previousState = WindowState;
            WindowState = WindowState.Normal; // needed to cover the taskbar when maximizing borderless
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
            TopBar.Visibility = Visibility.Collapsed;
            StatusBar.Visibility = Visibility.Collapsed;
            FitBox.Stretch = Stretch.Uniform;
            FitBox.HorizontalAlignment = HorizontalAlignment.Center;
            FitBox.VerticalAlignment = VerticalAlignment.Center;
            SurfaceScroll.Padding = new Thickness(0);
            SurfaceScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            SurfaceScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            Background = ToBrush(_screen?.Theme switch
            {
                HmiTheme.WinCC => "#5C6670",
                HmiTheme.AltoDesempenho => "#8E949A",
                _ => "#1F2328"
            });
            ShowFullscreenHint();
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _previousState;
            TopBar.Visibility = Visibility.Visible;
            StatusBar.Visibility = Visibility.Visible;
            FitBox.Stretch = Stretch.None;
            FitBox.HorizontalAlignment = HorizontalAlignment.Left;
            FitBox.VerticalAlignment = VerticalAlignment.Top;
            SurfaceScroll.Padding = new Thickness(16);
            SurfaceScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            SurfaceScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            SetResourceReference(BackgroundProperty, "WindowBackground");
            FullscreenHint.Visibility = Visibility.Collapsed;
        }
    }

    private async void ShowFullscreenHint()
    {
        FullscreenHint.Visibility = Visibility.Visible;
        await Task.Delay(3000);
        FullscreenHint.Visibility = Visibility.Collapsed;
    }

    // ===================== Edit / run mode =====================

    private void ModeButton_Changed(object sender, RoutedEventArgs e)
    {
        var running = ModeButton.IsChecked == true;
        FlushUndo();
        SetRunning(running);
    }

    private void SetRunning(bool running)
    {
        _running = running;
        foreach (var vm in _elements) vm.IsEditMode = !running;
        Toolbox.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        PropertiesHost.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        ScreenTools.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        ScreenSettingsBar.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        GridDots.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        RunHeader.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        AlarmBanner.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        ApplyZoom(running ? 1 : _editZoom);
        if (running) UpdateAlarmBanner();
        FullscreenButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        ScreensBox.IsEnabled = true;
        if (running)
        {
            ClockText.Text = DateTime.Now.ToString("dd/MM/yyyy  HH:mm:ss");
            _clock.Start();
        }
        else
        {
            _clock.Stop();
            _history.Clear();
            if (_fullscreen) SetFullscreen(false);
        }
        ModeButtonText.Text = running ? Loc.T("Hmi.ModeEdit") : Loc.T("Hmi.Executar");
        ModeText.Text = running
            ? Loc.T("Hmi.ModeRunning")
            : Loc.T("Hmi.ModeEditing");

        if (running)
        {
            Select(null);
            StartRuntime();
        }
        else
        {
            StopRuntime();
            foreach (var vm in _elements) vm.ResetLive(Loc.T("Hmi.Live.EditMode"));
        }
        UpdateStatus();
    }

    // ===================== Live reading =====================

    private void StartRuntime()
    {
        AttachSubscriptions();
        _attachTimer.Start();
    }

    private void StopRuntime()
    {
        _attachTimer.Stop();
        foreach (var subscription in _subscriptions.Values.SelectMany(s => s)) subscription.Dispose();
        _subscriptions.Clear();
        _pulseActive = null;
    }

    /// <summary>Binds each element to its variable (only on open connections) and releases those of connections that closed.</summary>
    private void AttachSubscriptions()
    {
        if (!_running) return;

        foreach (var (vm, subscriptions) in _subscriptions.ToList())
        {
            var connection = FindConnection(vm);
            var linkStale = subscriptions.OfType<ItemLink>().Any(l => !_main.WatchItems.Contains(l.Item)) || (vm.IsLinked && !subscriptions.OfType<ItemLink>().Any() && FindItem(vm) is not null);
            if (connection is { IsOpen: true } && _elements.Contains(vm) && !linkStale) continue;
            foreach (var subscription in subscriptions) subscription.Dispose();
            _subscriptions.Remove(vm);
            vm.ResetLive(connection is null ? Loc.T("Hmi.Live.ConnGone") : Loc.T("Hmi.Live.ConnClosed"));
        }

        foreach (var vm in _elements.Where(e => (e.HasBinding || e.HasVisibilityCondition) && !_subscriptions.ContainsKey(e)))
        {
            if (!vm.NeedsReading)
            {
                if (vm.HasBinding) vm.ResetLive(Loc.T("Hmi.Live.NoVariable"));
                continue;
            }
            var connection = FindConnection(vm);
            if (connection is null)
            {
                vm.ResetLive(Loc.F("Hmi.Live.ConnMissing", vm.ConnectionName));
                continue;
            }
            if (!connection.IsOpen)
            {
                vm.ResetLive(Loc.F("Hmi.Live.ConnClosedHint", connection.Name));
                continue;
            }
            try
            {
                var target = vm;
                var list = new List<IDisposable>();
                // Bound to an item: uses the item's own reading (no extra traffic), with its scale, unit and alarm
                var linkedItem = vm.IsLinked ? FindItem(vm) : null;
                if (linkedItem is not null) list.Add(new ItemLink(linkedItem, vm));
                foreach (var (index, address) in vm.ReadAddresses(includeMain: linkedItem is null))
                {
                    var i = index;
                    list.Add(connection.Driver.Subscribe(address, 500, value => Dispatcher.InvokeAsync(() => target.Apply(value, i))));
                }
                _subscriptions[vm] = list;
            }
            catch (Exception ex)
            {
                vm.ResetLive(ErrorText.Of(ex));
            }
        }
        UpdateStatus();
    }

    private ConnectionViewModel? FindConnection(HmiElementViewModel vm) =>
        _main.Connections.FirstOrDefault(c => c.Name == vm.ConnectionName);

    /// <summary>Data Access View item with the same connection and address (preferably with the same name).</summary>
    private WatchItemViewModel? FindItem(HmiElementViewModel vm)
    {
        var candidates = _main.WatchItems
            .Where(w => w.ConnectionName == vm.ConnectionName && string.Equals(w.AddressText, vm.Address, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return candidates.FirstOrDefault(w => w.Label == vm.LinkedItemName) ?? candidates.FirstOrDefault();
    }

    /// <summary>Follows a Data Access View item: every read/change of the item updates the element.</summary>
    private sealed class ItemLink : IDisposable
    {
        private static readonly HashSet<string> Watched = new()
        {
            nameof(WatchItemViewModel.Timestamp), nameof(WatchItemViewModel.Value), nameof(WatchItemViewModel.Quality),
            nameof(WatchItemViewModel.AlarmState), nameof(WatchItemViewModel.Unit), nameof(WatchItemViewModel.Scale),
            nameof(WatchItemViewModel.Offset), nameof(WatchItemViewModel.IsRunning)
        };

        private readonly HmiElementViewModel _element;

        public ItemLink(WatchItemViewModel item, HmiElementViewModel element)
        {
            Item = item;
            _element = element;
            item.PropertyChanged += OnItemChanged;
            element.ApplyFromItem(item);
        }

        public WatchItemViewModel Item { get; }

        private void OnItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is null || Watched.Contains(e.PropertyName)) _element.ApplyFromItem(Item);
        }

        public void Dispose() => Item.PropertyChanged -= OnItemChanged;
    }

    private void UpdateStatus()
    {
        if (!_running)
        {
            StatusText.Text = Loc.F("Hmi.StatusEdit", _elements.Count, Surface.Width, Surface.Height);
            return;
        }
        var bound = _elements.Count(e => e.HasBinding);
        StatusText.Text = Loc.F("Hmi.StatusRun", _subscriptions.Count, bound);
    }

    // ===================== Writing =====================

    private async Task<bool> WriteAsync(HmiElementViewModel vm, string value, bool askConfirm, bool engineering = false)
    {
        if (!vm.IsBound)
        {
            StatusText.Text = Loc.F("Hmi.NoVariableToWrite", Label(vm));
            return false;
        }
        var connection = FindConnection(vm);
        if (connection is not { IsOpen: true })
        {
            StatusText.Text = Loc.F("Hmi.NotConnected", vm.ConnectionName);
            return false;
        }
        if (askConfirm && ConfirmBox.IsChecked == true &&
            MessageBox.Show(this,
                Loc.F("Hmi.WriteConfirm", value, vm.Address, connection.Name, Label(vm)),
                Loc.T("Write.ConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return false;

        // Bound to a scaled item: the typed value is in engineering units, the device receives the raw value
        var address = vm.TagAddress;
        var raw = value;
        if (vm.IsLinked && FindItem(vm) is { } item)
        {
            address = item.Address;
            if (engineering) raw = item.ToRawText(value);
        }

        try
        {
            await connection.Driver.WriteAsync(address, raw);
            _main.AddLog(connection.Name, "WRITE", Loc.F("Hmi.WriteLog", Label(vm), vm.Address, raw, raw != value ? Loc.F("Hmi.WriteLogEng", value) : string.Empty));
            StatusText.Text = $"{Label(vm)}: {vm.Address} ← {value} ✔";
            return true;
        }
        catch (Exception ex)
        {
            _main.AddLog(connection.Name, "ERRO", Loc.F("Hmi.WriteFailedLog", vm.Address, ErrorText.Of(ex)));
            StatusText.Text = Loc.F("Write.FailedLog", vm.Address, ErrorText.Of(ex));
            return false;
        }
    }

    private static string Label(HmiElementViewModel vm) => vm.Text.Length > 0 ? vm.Text : vm.KindName;

    private static HmiElementViewModel? ElementOf(object sender) => (sender as FrameworkElement)?.DataContext as HmiElementViewModel;

    private async void HmiButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_running || ElementOf(sender) is not { } vm) return;

        if (vm.ButtonMode == HmiButtonMode.IrParaTela)
        {
            GoToScreen(vm.TargetScreen);
            return;
        }
        if (vm.ButtonMode == HmiButtonMode.Voltar)
        {
            GoBack();
            return;
        }

        var value = vm.ButtonMode switch
        {
            HmiButtonMode.Alternar => vm.IsOn ? "0" : "1",
            HmiButtonMode.Ligar => "1",
            HmiButtonMode.Desligar => "0",
            HmiButtonMode.EscreverValor => vm.WriteValue,
            _ => null // the pulse is handled on press/release
        };
        if (value is not null) await WriteAsync(vm, value, askConfirm: true, engineering: vm.ButtonMode == HmiButtonMode.EscreverValor);
    }

    private async void HmiButton_Down(object sender, MouseButtonEventArgs e)
    {
        if (!_running || ElementOf(sender) is not { ButtonMode: HmiButtonMode.Pulso } vm) return;

        if (ConfirmBox.IsChecked == true)
        {
            // With confirmation the button cannot be held: sends a 0.5 s pulse.
            e.Handled = true;
            if (!await WriteAsync(vm, "1", askConfirm: true)) return;
            await Task.Delay(500);
            await WriteAsync(vm, "0", askConfirm: false);
            return;
        }

        _pulseActive = vm;
        await WriteAsync(vm, "1", askConfirm: false);
    }

    private async void HmiButton_Up(object sender, MouseButtonEventArgs e)
    {
        if (_pulseActive is not { } vm || !ReferenceEquals(ElementOf(sender), vm)) return;
        _pulseActive = null;
        await WriteAsync(vm, "0", askConfirm: false);
    }

    private async void SendSetpoint_Click(object sender, RoutedEventArgs e)
    {
        if (ElementOf(sender) is { } vm) await SendSetpointAsync(vm);
    }

    private async void Setpoint_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ElementOf(sender) is { } vm) await SendSetpointAsync(vm);
    }

    private async Task SendSetpointAsync(HmiElementViewModel vm)
    {
        if (!_running) return;
        var text = vm.SetpointText.Trim();
        if (text.Length == 0)
        {
            StatusText.Text = Loc.T("Hmi.TypeSetpoint");
            return;
        }
        if (vm.Max > vm.Min && double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var number) &&
            (number < vm.Min || number > vm.Max))
        {
            StatusText.Text = Loc.F("Hmi.OutOfRange", text, vm.Min, vm.Max);
            return;
        }
        if (await WriteAsync(vm, text, askConfirm: true, engineering: true)) vm.SetpointText = string.Empty;
    }

    // ===================== Editing =====================

    private readonly List<HmiElementViewModel> _selection = new();
    private readonly Dictionary<HmiElementViewModel, Point> _dragOrigins = new();
    private bool _banding;
    private Point _bandStart;

    private void AddElement_Click(object sender, RoutedEventArgs e)
    {
        if (_screen is null || (sender as FrameworkElement)?.Tag is not string tag || !Enum.TryParse<HmiKind>(tag, out var kind)) return;

        var data = new HmiElementData { Kind = kind };
        (data.Width, data.Height, data.Text) = kind switch
        {
            HmiKind.Texto => (240d, 40d, Loc.T("Hmi.Default.Title")),
            HmiKind.Lampada => (120d, 130d, Loc.T("Hmi.Lampada")),
            HmiKind.Botao => (150d, 60d, Loc.T("Hmi.Botao")),
            HmiKind.Valor => (200d, 110d, Loc.T("Hmi.Default.Value")),
            HmiKind.Setpoint => (230d, 120d, "Setpoint"),
            HmiKind.Barra => (260d, 90d, Loc.T("Hmi.Default.Level")),
            HmiKind.Motor => (110d, 130d, "Motor"),
            HmiKind.Bomba => (110d, 130d, Loc.T("Hmi.Bomba")),
            HmiKind.Valvula => (110d, 130d, Loc.T("Hmi.Valvula")),
            HmiKind.Tanque => (160d, 230d, Loc.T("Hmi.Tanque")),
            HmiKind.Esteira => (280d, 115d, Loc.T("Hmi.Esteira")),
            HmiKind.Sinaleiro => (70d, 190d, string.Empty),
            HmiKind.Tubo => (200d, 22d, string.Empty),
            HmiKind.Estados => (220d, 100d, Loc.T("Hmi.Default.State")),
            HmiKind.Medidor => (180d, 170d, Loc.T("Hmi.Default.Pressure")),
            HmiKind.Tendencia => (300d, 170d, Loc.T("Hmi.Tendencia")),
            HmiKind.Painel => (320d, 220d, Loc.T("Hmi.Default.Area")),
            _ => (160d, 120d, string.Empty)
        };

        switch (kind)
        {
            case HmiKind.Tanque:
                data.OnColor = "Azul";
                data.Unit = "%";
                break;
            case HmiKind.Tubo:
                data.OnColor = "Azul";
                break;
            case HmiKind.Painel:
                data.OnColor = "Branco";
                data.FontSize = 13;
                break;
            case HmiKind.Estados:
                data.DataType = DataType.Int16;
                break;
            case HmiKind.Tendencia:
                data.Max = 0; // 0 = auto scale
                break;
            case HmiKind.Texto:
                data.FontSize = 20;
                break;
        }
        if (kind is HmiKind.Lampada or HmiKind.Botao or HmiKind.Motor or HmiKind.Bomba or HmiKind.Valvula
            or HmiKind.Esteira or HmiKind.Sinaleiro or HmiKind.Tubo)
            data.DataType = DataType.Bool;
        data.Faceplate = kind is HmiKind.Motor or HmiKind.Bomba or HmiKind.Valvula or HmiKind.Tanque or HmiKind.Esteira
            or HmiKind.Valor or HmiKind.Medidor or HmiKind.Estados or HmiKind.Lampada;

        // New piece already bound to the connection selected in the main window (if any)
        if (kind is not (HmiKind.Texto or HmiKind.Painel or HmiKind.Imagem) && _main.SelectedConnection is { } connection)
            data.ConnectionName = connection.Name;

        var step = _screen.Elements.Count % 12;
        data.X = 40 + step * 30;
        data.Y = 40 + step * 30;

        // panel and image are created behind the other elements
        var vm = Wrap(data);
        if (kind is HmiKind.Painel)
        {
            _screen.Elements.Insert(0, data);
            _elements.Insert(0, vm);
        }
        else
        {
            _screen.Elements.Add(data);
            _elements.Add(vm);
        }
        SetSelection(new[] { vm });
        FlushUndo();
        _main.MarkDirty();
        UpdateStatus();

        if (kind == HmiKind.Imagem) PickElementImage(vm);
    }

    private void Select(HmiElementViewModel? vm) =>
        SetSelection(vm is null ? Array.Empty<HmiElementViewModel>() : new[] { vm });

    private void SetSelection(IEnumerable<HmiElementViewModel> items)
    {
        var list = items.Distinct().ToList();
        _selection.Clear();
        _selection.AddRange(list);
        foreach (var element in _elements) element.IsSelected = _selection.Contains(element);
        _selected = _selection.Count == 1 ? _selection[0] : null;

        PropertiesPanel.DataContext = null;
        if (_selected is not null) RefreshSources();
        PropertiesPanel.DataContext = _selected;
        WatchBox.SelectedItem = null;

        PropertiesPanel.Visibility = _selected is null ? Visibility.Collapsed : Visibility.Visible;
        MultiSelectPanel.Visibility = _selection.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        MultiSelectText.Text = Loc.F("Hmi.MultiSelected", _selection.Count);
        NoSelectionText.Visibility = _selection.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ----- rectangle selection (drag on the background) -----

    private void Surface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_running || !ReferenceEquals(e.OriginalSource, Surface)) return;
        Keyboard.Focus(Surface);
        _banding = true;
        _bandStart = e.GetPosition(Surface);
        Canvas.SetLeft(SelectionRect, _bandStart.X);
        Canvas.SetTop(SelectionRect, _bandStart.Y);
        SelectionRect.Width = 0;
        SelectionRect.Height = 0;
        SelectionRect.Visibility = Visibility.Visible;
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) Select(null);
        Surface.CaptureMouse();
        e.Handled = true;
    }

    private void Surface_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_banding) return;
        var p = e.GetPosition(Surface);
        Canvas.SetLeft(SelectionRect, Math.Min(p.X, _bandStart.X));
        Canvas.SetTop(SelectionRect, Math.Min(p.Y, _bandStart.Y));
        SelectionRect.Width = Math.Abs(p.X - _bandStart.X);
        SelectionRect.Height = Math.Abs(p.Y - _bandStart.Y);
    }

    private void Surface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_banding) return;
        _banding = false;
        Surface.ReleaseMouseCapture();
        SelectionRect.Visibility = Visibility.Collapsed;

        var band = new Rect(Canvas.GetLeft(SelectionRect), Canvas.GetTop(SelectionRect), SelectionRect.Width, SelectionRect.Height);
        if (band.Width < 3 && band.Height < 3) return; // it was just a click on the background
        var hit = _elements.Where(x => band.IntersectsWith(new Rect(x.X, x.Y, x.Width, x.Height)));
        SetSelection(Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? _selection.Concat(hit) : hit);
    }

    // ----- mover -----

    private static double Snap(double value) => Math.Round(value / GridSize) * GridSize;

    private void Element_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_running || ElementOf(sender) is not { } vm) return;
        if (e.OriginalSource is Thumb) return; // the blue corner is the resize handle
        e.Handled = true;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            SetSelection(_selection.Contains(vm) ? _selection.Where(x => x != vm).ToList() : _selection.Append(vm).ToList());
            return;
        }
        if (!_selection.Contains(vm)) Select(vm);
        if (vm.Locked) return;

        _dragging = vm;
        _dragStart = e.GetPosition(Surface);
        _dragOrigins.Clear();
        foreach (var item in _selection.Where(x => !x.Locked)) _dragOrigins[item] = new Point(item.X, item.Y);
        ((UIElement)sender).CaptureMouse();
    }

    private void Element_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragging is null || e.LeftButton != MouseButtonState.Pressed || !_dragOrigins.TryGetValue(_dragging, out var origin)) return;
        var p = e.GetPosition(Surface);
        // the grabbed element snaps to the grid; the others move by the same amount
        var dx = Snap(origin.X + p.X - _dragStart.X) - origin.X;
        var dy = Snap(origin.Y + p.Y - _dragStart.Y) - origin.Y;
        foreach (var (item, start) in _dragOrigins)
        {
            item.X = Math.Clamp(start.X + dx, 0, Math.Max(0, Surface.Width - item.Width));
            item.Y = Math.Clamp(start.Y + dy, 0, Math.Max(0, Surface.Height - item.Height));
        }
    }

    private void Element_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging is null) return;
        _dragging = null;
        _dragOrigins.Clear();
        ((UIElement)sender).ReleaseMouseCapture();
        FlushUndo();
    }

    private void Resize_DragStarted(object sender, DragStartedEventArgs e) => FlushUndo();

    private void Resize_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (ElementOf(sender) is not { Locked: false } vm) return;
        vm.Width = Math.Round(Math.Min(vm.Width + e.HorizontalChange, Surface.Width - vm.X));
        vm.Height = Math.Round(Math.Min(vm.Height + e.VerticalChange, Surface.Height - vm.Y));
    }

    // ----- click in Run mode: faceplate -----

    private void Element_RunClick(object sender, MouseButtonEventArgs e)
    {
        if (!_running || ElementOf(sender) is not { IsClickable: true } vm) return;
        OpenFaceplate(vm);
        e.Handled = true;
    }

    // ----- propriedades -----

    private void WatchBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_selected is not { } vm || WatchBox.SelectedItem is not WatchItemViewModel item) return;
        vm.IsLinked = true;
        vm.LinkedItemName = item.Label;
        vm.ConnectionName = item.ConnectionName;
        vm.Address = item.Address.Address;
        vm.DataType = item.Address.DataType;
        vm.ByteOrder = item.Address.ByteOrder;
        vm.Length = item.Address.Length;
        // Text is still the default name (in any language): replace it with the item's name
        if (Loc.IsTranslationOf(vm.Text, "Hmi.Lampada", "Hmi.Botao", "Hmi.Default.Value", "Hmi.Setpoint", "Hmi.Default.Level", "Hmi.Motor", "Hmi.Bomba", "Hmi.Valvula", "Hmi.Tanque", "Hmi.Esteira", "Hmi.Default.State", "Hmi.Default.Pressure", "Hmi.Tendencia"))
            vm.Text = item.Label;
        StatusText.Text = Loc.F("Hmi.LinkedToItem", Label(vm), item.Label, item.ConnectionName, item.AddressText);
    }

    private void Unlink_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } vm) return;
        // Carries the item's current unit and limits over to the element, so the screen stays the same
        if (FindItem(vm) is { } item)
        {
            if (vm.Unit.Length == 0) vm.Unit = item.Unit;
            vm.AlarmHighText = item.AlarmHigh?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
            vm.AlarmLowText = item.AlarmLow?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
            if (item.HasScaling)
                StatusText.Text = Loc.F("Hmi.UnlinkScaleWarning", item.Label, item.ScalingText);
        }
        vm.IsLinked = false;
        vm.LinkedItemName = string.Empty;
    }

    private void ElementImage_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is { } vm) PickElementImage(vm);
    }

    // ----- duplicar, ordem, travar, excluir -----

    private void Duplicate_Click(object sender, RoutedEventArgs e) => DuplicateSelected();

    private void DuplicateSelected()
    {
        if (_screen is null || _selection.Count == 0) return;
        PasteData(_selection.Select(x => x.Data.Clone()).ToList(), 20);
    }

    private void BringFront_Click(object sender, RoutedEventArgs e) => Reorder(front: true);

    private void SendBack_Click(object sender, RoutedEventArgs e) => Reorder(front: false);

    private void Reorder(bool front)
    {
        if (_screen is null || _selection.Count == 0) return;
        var moving = _elements.Where(x => _selection.Contains(x)).ToList(); // keeps the relative order
        foreach (var vm in moving)
        {
            _screen.Elements.Remove(vm.Data);
            _elements.Remove(vm);
        }
        if (front)
        {
            foreach (var vm in moving)
            {
                _screen.Elements.Add(vm.Data);
                _elements.Add(vm);
            }
        }
        else
        {
            for (var i = moving.Count - 1; i >= 0; i--)
            {
                _screen.Elements.Insert(0, moving[i].Data);
                _elements.Insert(0, moving[i]);
            }
        }
        SetSelection(moving);
        FlushUndo();
        _main.MarkDirty();
    }

    private void LockAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var vm in _selection) vm.Locked = true;
        FlushUndo();
    }

    private void UnlockAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var vm in _selection) vm.Locked = false;
        FlushUndo();
    }

    private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelected();

    private void DeleteSelected()
    {
        if (_screen is null || _selection.Count == 0) return;
        foreach (var vm in _selection.ToList())
        {
            _screen.Elements.Remove(vm.Data);
            _elements.Remove(vm);
        }
        Select(null);
        FlushUndo();
        _main.MarkDirty();
        UpdateStatus();
    }

    // ----- teclado -----

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _fullscreen)
        {
            SetFullscreen(false);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F11 && _running)
        {
            SetFullscreen(!_fullscreen);
            e.Handled = true;
            return;
        }
        if (_running || Keyboard.FocusedElement is TextBox) return;

        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? GridSize : 1;
        switch (e.Key)
        {
            case Key.Z when ctrl:
                Undo();
                break;
            case Key.Y when ctrl:
                Redo();
                break;
            case Key.C when ctrl:
                CopySelection();
                break;
            case Key.V when ctrl:
                PasteClipboard();
                break;
            case Key.A when ctrl:
                SetSelection(_elements.ToList());
                break;
            case Key.D when ctrl:
                DuplicateSelected();
                break;
            case Key.Delete:
                DeleteSelected();
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down when _selection.Count > 0:
                foreach (var vm in _selection.Where(x => !x.Locked))
                {
                    if (e.Key == Key.Left) vm.X -= step;
                    if (e.Key == Key.Right) vm.X += step;
                    if (e.Key == Key.Up) vm.Y -= step;
                    if (e.Key == Key.Down) vm.Y += step;
                }
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
