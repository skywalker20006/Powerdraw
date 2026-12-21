using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PowerDraw.Fun;
using PowerDraw.Model;
using PowerDraw.Rendering;
using PowerDraw.Sensors;
using PowerDraw.ViewModels;
using Windows.Graphics;
using Windows.UI;

namespace PowerDraw;

public sealed partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly SensorHub _hub;
    private readonly EasterEggs _eggs = new();
    private readonly FlowRenderer _flow;
    private RigRenderer? _rig;
    private XRayRenderer? _xray;
    private readonly HistoryRenderer _history = new();
    private readonly Recorder _recorder = new();
    private TrayWatts? _tray;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _frameTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _toastTimer;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private TimeSpan _lastFrame;
    private bool _loadingSettings;
    private PowerSnapshot? _latest;

    // Debug HUD bookkeeping.
    private readonly System.Diagnostics.Process _self = System.Diagnostics.Process.GetCurrentProcess();
    private int _frames;
    private double _drawMs;
    private TimeSpan _lastCpu;
    private TimeSpan _lastHudAt;

    // Frame rates, as measured on an i7-13620H (PowerDraw's CPU use in brackets, % of the whole CPU):
    //  * plugged in (or a desktop) and in front: 30 fps (~0.8 %), or 60 fps with Smooth animation on (~1.5 %);
    //    these use a 1 ms timer resolution, only while in this state;
    //  * on battery and in front: ~18 fps on Windows' normal 15.6 ms timer (~0.7 %);
    //  * in the background (e.g. while gaming): ~11 fps; minimized or covered by help/report: not drawn at all.
    private static readonly TimeSpan PluggedInFrameInterval = TimeSpan.FromMilliseconds(1000.0 / 30);
    private static readonly TimeSpan SmoothFrameInterval = TimeSpan.FromMilliseconds(1000.0 / 60);
    private static readonly TimeSpan BatteryFrameInterval = TimeSpan.FromMilliseconds(15.625 * 3);
    private static readonly TimeSpan BackgroundFrameInterval = TimeSpan.FromMilliseconds(15.625 * 5);
    private bool _windowVisible = true, _windowFocused = true, _preciseTimer;

    public MainViewModel ViewModel { get; } = new();

    public MainWindow()
    {
        _flow = new FlowRenderer(_eggs);
        InitializeComponent();
        SetupWindow();
        SetupEasterEggs();
        Welcome.RatingChanged += OnWelcomeRatingChanged;

        // First time PowerDraw is opened on this PC: show the welcome guide once the window is up.
        // (POWERDRAW_SIMULATE=firstrun shows it anyway, for testing.)
        bool simulateFirstRun = Environment.GetEnvironmentVariable("POWERDRAW_SIMULATE")?.Contains("firstrun", StringComparison.OrdinalIgnoreCase) == true;
        if (_settings.IsFirstRun && !_settings.WelcomeShown || simulateFirstRun)
            RootGrid.Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, ShowWelcome);

        _loadingSettings = true;
        ChargerRatingBox.Value = _settings.ChargerRatingW;
        DontWakeGpuToggle.IsOn = _settings.DontWakeGpu;
        TrayWattsToggle.IsOn = _settings.ShowTrayWatts;
        SmoothAnimationToggle.IsOn = _settings.SmoothAnimation;
        ApplyTrayWatts();
        ShowScreenBox.IsChecked = _settings.ShowScreen;
        ShowFansBox.IsChecked = _settings.ShowFans;
        ShowUsbPortsBox.IsChecked = _settings.ShowUsbPorts;
        ApplyCircleVisibility();
        _loadingSettings = false;

        // The diagram is redrawn by a plain timer rather than a game loop: the process only wakes when it
        // actually draws (a game loop wakes on every display refresh, e.g. 144 times a second).
        // UpdateFrameRate picks the rate (see the intervals above).
        _frameTimer = DispatcherQueue.CreateTimer();
        _frameTimer.Tick += (_, _) => CrashLog.Guard(FlowCanvas.Invalidate, "Frame timer");
        ApplyView(); // the saved view; also starts the frame timer (unless it's Simple)

        _toastTimer = DispatcherQueue.CreateTimer();
        _toastTimer.Interval = TimeSpan.FromSeconds(4.5);
        _toastTimer.IsRepeating = false;
        _toastTimer.Tick += (_, _) => CrashLog.Guard(() =>
        {
            // Show the next queued message, or fade out.
            if (_toastQueue.Count > 0)
            {
                ToastText.Text = _toastQueue.Dequeue();
                _toastTimer.Start();
            }
            else
            {
                ToastHost.Opacity = 0;
            }
        }, "Toast timer");

        _hub = new SensorHub(_settings);
        _hub.SnapshotReady += OnSnapshot;
        _hub.Start();

        VisibilityChanged += (_, e) =>
        {
            _windowVisible = e.Visible;
            UpdateFrameRate();
        };
        Activated += (_, e) =>
        {
            _windowFocused = e.WindowActivationState != WindowActivationState.Deactivated;
            UpdateFrameRate();
            // Keep keyboard focus on the diagram so typed easter-egg codes are heard. (Pointer focus: no focus
            // rectangle drawn around anything just because the window was activated.)
            if (e.WindowActivationState != WindowActivationState.Deactivated && !OverlayOpen && !WelcomeOpen)
                FlowCanvas.Focus(FocusState.Pointer);
        };
        Closed += OnClosed;
    }

    // ------------------------------------------------------------------ easter eggs

    private void SetupEasterEggs()
    {
        ToastHost.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(350) };

        var version = typeof(MainWindow).Assembly.GetName().Version ?? new Version(0, 1, 0);
        AboutText.Text = $"PowerDraw v{version.Major}.{version.Minor}.{version.Build} · “{EasterEggs.Codename(version)}”";
        BirthdayText.Visibility = EasterEggs.IsTeslaBirthday(EasterEggs.LocalNow()) ? Visibility.Visible : Visibility.Collapsed;

        RootGrid.AddHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler(OnAnyKeyDown), handledEventsToo: true);

        // On launch the window activates before the diagram has loaded, so Windows would otherwise give
        // focus (and a focus rectangle) to the first button. Hand it to the diagram once it exists.
        FlowCanvas.Loaded += (_, _) => { if (!WelcomeOpen) FlowCanvas.Focus(FocusState.Pointer); };

        // Arrow keys on the diagram are for the Konami code, not for moving keyboard focus around the window.
        FlowCanvas.KeyDown += (_, e) =>
        {
            if (e.Key is Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down or Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right)
                e.Handled = true;
        };

        _eggs.OverloadStarted += () => { if (_latest is not null) UpdateModePill(_latest); };
        _eggs.Overcharge += _flow.TriggerOvercharge;
        _eggs.Toast += ShowToast;
        _eggs.MatrixChanged += ApplyGreenTheme;
    }

    private void OnAnyKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        static bool Down(Windows.System.VirtualKey k) =>
            Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        _eggs.OnKey(e.Key, Down(Windows.System.VirtualKey.Control), Down(Windows.System.VirtualKey.Shift));
    }

    // PointerPressed rather than Tapped: rapid clicks would otherwise be merged into double-taps.
    private void FlowCanvas_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        FlowCanvas.Focus(FocusState.Pointer);
        var p = e.GetCurrentPoint(FlowCanvas).Position;
        if (_settings.View == PowerViewKind.PowerFlow && _flow.HitCore(new System.Numerics.Vector2((float)p.X, (float)p.Y))) _eggs.OnCoreClick();
    }

    private readonly Queue<string> _toastQueue = new();

    private void ShowToast(string message)
    {
        if (_toastTimer.IsRunning)
        {
            // One is already showing: queue this one so neither gets lost.
            if (_toastQueue.Count < 5) _toastQueue.Enqueue(message);
            return;
        }
        ToastText.Text = message;
        ToastHost.Opacity = 1;
        _toastTimer.Start();
    }

    private static readonly string[] ThemedBrushes = ["VoltBgBrush", "VoltPanelBrush", "VoltCyanBrush", "VoltDimBrush", "VoltTextBrush"];
    private readonly Dictionary<string, Color> _originalBrushColors = new();

    /// <summary>The hidden "matrix" theme: every accent turns phosphor green (typing "matrix" again switches back).</summary>
    private void ApplyGreenTheme(bool green)
    {
        foreach (var key in ThemedBrushes)
        {
            if (Application.Current.Resources[key] is not SolidColorBrush brush) continue;
            if (!_originalBrushColors.ContainsKey(key)) _originalBrushColors[key] = brush.Color;
            brush.Color = green ? Palette.Greenify(_originalBrushColors[key]) : _originalBrushColors[key];
        }
        foreach (var card in ViewModel.Cards) card.SetGreen(green);
        ViewModel.Psu.SetGreen(green); // also when it isn't showing yet
        _history.Green = green;
        ChartCanvas.Invalidate();
        if (_latest is not null) UpdateModePill(_latest);
    }

    private void UpdateDebugHud()
    {
        var now = _clock.Elapsed;
        double seconds = (now - _lastHudAt).TotalSeconds;
        if (seconds < 0.5) return;

        _self.Refresh();
        var cpu = _self.TotalProcessorTime;
        double cpuPct = _lastHudAt == TimeSpan.Zero ? 0 : (cpu - _lastCpu).TotalSeconds / seconds * 100;
        double fps = _frames / seconds;
        double drawMs = _frames > 0 ? _drawMs / _frames : 0;

        _eggs.DebugText =
            $"FPS        {fps,6:0.0}\n" +
            $"Draw (CPU) {drawMs,6:0.00} ms\n" +
            $"App CPU    {cpuPct,6:0.0} % of one core\n" +
            $"Memory     {_self.WorkingSet64 / 1048576.0,6:0} MB\n" +
            $"Energy     {_eggs.SessionJoules / 3600,6:0.00} Wh since launch\n" +
            "Ctrl+Shift+D to hide";

        _lastHudAt = now;
        _lastCpu = cpu;
        _frames = 0;
        _drawMs = 0;
    }

    private void SetupWindow()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleDragArea);

        var appWindow = AppWindow;
        var tb = appWindow.TitleBar;
        tb.PreferredHeightOption = TitleBarHeightOption.Tall;
        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        tb.ButtonForegroundColor = Color.FromArgb(0xFF, 0x9F, 0xC4, 0xE0);
        tb.ButtonHoverBackgroundColor = Color.FromArgb(0x30, 0x38, 0xE8, 0xFF);
        tb.ButtonPressedBackgroundColor = Color.FromArgb(0x50, 0x38, 0xE8, 0xFF);

        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "PowerDraw.ico");
        if (File.Exists(icon)) appWindow.SetIcon(icon);

        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (appWindow.Presenter is OverlappedPresenter p)
        {
            p.PreferredMinimumWidth = (int)(1100 * scale);
            p.PreferredMinimumHeight = (int)(700 * scale);
        }

        // Reopen where it was last closed, if that's still on a screen; otherwise size it for the display and centre it.
        if (_settings.Window is { Width: > 0, Height: > 0 } w && SavedBoundsOnScreen(w) is { } saved)
        {
            appWindow.MoveAndResize(saved);
            if (w.Maximized && appWindow.Presenter is OverlappedPresenter op) op.Maximize();
        }
        else
        {
            var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int width = Math.Min((int)(1440 * scale), area.Width);
            int height = Math.Min((int)(900 * scale), area.Height);
            appWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        }

        // Keep track of the normal (not maximized or minimized) bounds, which is what gets saved on close.
        _normalBounds = new RectInt32(appWindow.Position.X, appWindow.Position.Y, appWindow.Size.Width, appWindow.Size.Height);
        appWindow.Changed += (sender, e) =>
        {
            if (!(e.DidPositionChange || e.DidSizeChange || e.DidPresenterChange)) return;
            if (sender.Presenter is not OverlappedPresenter op) return;
            if (op.State == OverlappedPresenterState.Restored)
                _normalBounds = new RectInt32(sender.Position.X, sender.Position.Y, sender.Size.Width, sender.Size.Height);
            if (op.State != OverlappedPresenterState.Minimized) _maximized = op.State == OverlappedPresenterState.Maximized;
        };
    }

    private RectInt32 _normalBounds;
    private bool _maximized;

    /// <summary>
    /// The saved window bounds, moved and shrunk to fit inside the screen they're on. Null if they aren't on any
    /// screen now (e.g. the monitor it was on has been unplugged).
    /// </summary>
    private static RectInt32? SavedBoundsOnScreen(WindowPlacement w)
    {
        var bounds = new RectInt32(w.X, w.Y, w.Width, w.Height);
        var display = DisplayArea.GetFromRect(bounds, DisplayAreaFallback.None);
        if (display is null) return null;
        var area = display.WorkArea;
        int width = Math.Min(w.Width, area.Width);
        int height = Math.Min(w.Height, area.Height);
        int x = Math.Clamp(w.X, area.X, area.X + area.Width - width);
        int y = Math.Clamp(w.Y, area.Y, area.Y + area.Height - height);
        return new RectInt32(x, y, width, height);
    }

    private void SaveWindowPlacement()
    {
        if (_normalBounds.Width <= 0 || _normalBounds.Height <= 0) return;
        _settings.Window = new WindowPlacement
        {
            X = _normalBounds.X, Y = _normalBounds.Y, Width = _normalBounds.Width, Height = _normalBounds.Height, Maximized = _maximized,
        };
    }

    private void OnSnapshot(PowerSnapshot s)
    {
        _flow.SetSnapshot(s);
        _rig?.SetSnapshot(s);
        _xray?.SetSnapshot(s);
        DispatcherQueue.TryEnqueue(() => CrashLog.Guard(() =>
        {
            _latest = s;
            _tray?.Update(s);
            UpdateFrameRate(); // plugging in or unplugging changes it
            if (_settings.View == PowerViewKind.Simple) Simple.Update(s);
            if (WelcomeOpen) TellWelcomeAboutDevice(); // the first reading shows whether this is a desktop
            ViewModel.Update(s);
            _history.Add(s);
            ChartCanvas.Invalidate();
            UpdateModePill(s);
            _eggs.OnSnapshot(s);
            BirthdayText.Visibility = EasterEggs.IsTeslaBirthday(EasterEggs.LocalNow()) ? Visibility.Visible : Visibility.Collapsed;
            if (_eggs.DebugHud) UpdateDebugHud();
            if (_recorder.IsRecording)
            {
                // Recording carries on while the window is in the background or minimized (e.g. while gaming).
                if (!_recorder.Add(s)) StopRecording();
                else UpdateRecordButton();
            }
        }, "Updating the readouts"));
    }

    private void UpdateModePill(PowerSnapshot s)
    {
        var (color, detail) = s.Mode switch
        {
            PowerMode.Battery => (Palette.BatteryDrain, "Total draw measured from battery discharge"),
            PowerMode.AcBypass => (Palette.Charger, "Charger powers the system directly · battery idle"),
            PowerMode.AcCharging => (Palette.BatteryCharge, "Charger powers the system and charges the battery"),
            PowerMode.AcAssist => (Palette.Hot, "Load exceeds charger output · battery is helping"),
            _ => (Palette.Charger, "Running on AC"),
        };
        if (s.ChargerAdequate == false) detail = "Windows reports the charger can't supply enough power";

        string text = MainViewModel.ModeText(s.Mode).ToUpperInvariant();
        if (_eggs.OverloadActive)
        {
            (color, text, detail) = (Palette.Hot, "⚠ CORE OVERLOAD", "Containment failing… just kidding. Readings are unaffected.");
        }
        if (_eggs.Matrix) color = Palette.Greenify(color);

        ModeText.Text = text;
        ModeText.Foreground = new SolidColorBrush(color);
        ModePill.BorderBrush = new SolidColorBrush(color);
        ModePill.Background = new SolidColorBrush(Color.FromArgb(0x18, color.R, color.G, color.B));
        ModeDetail.Text = detail;
    }

    private void FlowCanvas_CreateResources(CanvasControl sender, CanvasCreateResourcesEventArgs args)
    {
        _flow.CreateResources(sender);
        _rig?.CreateResources(sender);
        _xray?.CreateResources(sender);
    }

    private void FlowCanvas_Draw(CanvasControl sender, CanvasDrawEventArgs args) => CrashLog.Guard(() =>
    {
        if (_closing) return; // a frame still queued while the window closes: its resources are going away
        var now = _clock.Elapsed;
        float dt = (float)(now - _lastFrame).TotalSeconds;
        _lastFrame = now;
        ActiveView.Draw(args.DrawingSession, sender, sender.Size, dt);
        _frames++;
        _drawMs += (_clock.Elapsed - now).TotalMilliseconds;
    }, "Drawing the power-flow diagram");

    private void ChartCanvas_Draw(CanvasControl sender, CanvasDrawEventArgs args)
        => CrashLog.Guard(() => { if (!_closing) _history.Draw(args.DrawingSession, sender, sender.Size); }, "Drawing the history chart");

    private void ChargerRatingBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loadingSettings || double.IsNaN(args.NewValue)) return;
        _settings.ChargerRatingW = Math.Clamp(args.NewValue, 15, 2000);
        _settings.Save();
    }

    // ------------------------------------------------------------------ live watts in the taskbar

    private void SmoothAnimationToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _settings.SmoothAnimation = SmoothAnimationToggle.IsOn;
        _settings.Save();
        UpdateFrameRate();
    }

    private void TrayWattsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _settings.ShowTrayWatts = TrayWattsToggle.IsOn;
        _settings.Save();
        ApplyTrayWatts();
    }

    private void ApplyTrayWatts()
    {
        if (_settings.ShowTrayWatts && _tray is null)
        {
            _tray = new TrayWatts();
            _tray.OpenRequested += BringToFront;
            _tray.HideRequested += () => TrayWattsToggle.IsOn = false; // goes through TrayWattsToggle_Toggled
            _tray.ExitRequested += Close;
            if (_latest is not null) _tray.Update(_latest);
        }
        else if (!_settings.ShowTrayWatts && _tray is not null)
        {
            _tray.Dispose();
            _tray = null;
        }
    }

    /// <summary>Shows the window again, restoring it if it was minimized (e.g. from the taskbar watts icon).</summary>
    private void BringToFront()
    {
        if (AppWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized) p.Restore();
        AppWindow.Show();
        Activate();
    }

    private void DontWakeGpuToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _settings.DontWakeGpu = DontWakeGpuToggle.IsOn;
        _settings.Save();
    }

    private void ShowCircle_Click(object sender, RoutedEventArgs e)
    {
        _settings.ShowScreen = ShowScreenBox.IsChecked == true;
        _settings.ShowFans = ShowFansBox.IsChecked == true;
        _settings.ShowUsbPorts = ShowUsbPortsBox.IsChecked == true;
        _settings.Save();
        ApplyCircleVisibility();
    }

    private void ApplyCircleVisibility()
    {
        _flow.ShowScreen = _settings.ShowScreen;
        _flow.ShowFans = _settings.ShowFans;
        _flow.ShowPorts = _settings.ShowUsbPorts;
    }

    // ------------------------------------------------------------------ crash reports (settings)

    private void SettingsFlyout_Opening(object? sender, object e)
    {
        FillRecordingsList();
        _ = FillDeviceInfoAsync();

        // A desktop has a power supply, not a charger; a smart PSU knows its own rating.
        if (_latest?.Psu is { RatingW: { } psuRating } psu)
        {
            ChargerRatingBox.Header = $"Power supply rating: {psuRating:0} W (from your {psu.Model})";
            ChargerRatingBox.IsEnabled = false;
        }
        else
        {
            ChargerRatingBox.Header = _latest is { Battery: null } ? "Power supply rating (watts)" : "Charger rating (watts)";
            ChargerRatingBox.IsEnabled = true;
        }

        var reports = CrashLog.ListReports();
        int crashes = reports.Count(CrashLog.IsCrash), errors = reports.Count - crashes;
        string found = (crashes, errors) switch
        {
            (0, 0) => "",
            (_, 0) => $"{Plural(crashes, "crash")} saved.",
            (0, _) => $"No crashes, but PowerDraw recovered from {Plural(errors, "error")}.",
            _ => $"{Plural(crashes, "crash")} saved, and PowerDraw recovered from {Plural(errors, "error")}.",
        };
        CrashReportsText.Text = reports.Count == 0
            ? "No crashes so far. If PowerDraw ever crashes, a short report is saved so you can send it to the developer."
            : found + " Click one to read it, or open the folder to send it to the developer.";

        CrashReportsList.Children.Clear();
        foreach (var report in reports.Take(5))
        {
            string kind = CrashLog.IsCrash(report) ? "Crash" : "Error (kept running)";
            var link = new HyperlinkButton
            {
                Content = $"{kind} · {report.LastWriteTime:d MMM yyyy, HH:mm}",
                Padding = new Thickness(0, 2, 0, 2),
                FontSize = 12,
            };
            ToolTipService.SetToolTip(link, report.FullName);
            link.Click += (_, _) => CrashLog.Open(report);
            CrashReportsList.Children.Add(link);
        }
    }

    // ------------------------------------------------------------------ about my device (settings)

    private IReadOnlyList<HardwareInfo.DeviceItem>? _deviceItems;
    private bool _deviceLoading;

    private async Task FillDeviceInfoAsync()
    {
        if (_deviceItems is null)
        {
            if (_deviceLoading) return;
            _deviceLoading = true;
            try { _deviceItems = await Task.Run(HardwareInfo.DeviceSummary); }
            catch (Exception ex) { CrashLog.Note(ex, "Reading device details"); _deviceItems = []; }
            finally { _deviceLoading = false; }
        }

        var items = _deviceItems.ToList();
        // The battery changes as it ages, so it comes from the latest reading rather than the cached list.
        if (_latest?.Battery is { DesignWh: { } design } b)
            items.Add(new HardwareInfo.DeviceItem("Battery", $"{design:0.#} Wh design capacity",
                b.FullWh is { } full ? $"Holds {full:0.#} Wh now · {full / design * 100:0} % health" : null));

        DevicePanel.Children.Clear();
        DevicePanel2.Children.Clear();
        var groups = items.GroupBy(i => i.Label).ToList();
        // Two columns: the first half of the groups (by number of lines) on the left, the rest on the right.
        int lines = groups.Sum(g => g.Count()), leftLines = 0;
        foreach (var group in groups)
        {
            var panel = new StackPanel { Spacing = 1 };
            panel.Children.Add(new TextBlock
            {
                Text = group.Key.ToUpperInvariant(), FontFamily = new FontFamily("Bahnschrift"), FontSize = 11,
                CharacterSpacing = 120, Foreground = (Brush)Application.Current.Resources["VoltDimBrush"],
            });
            foreach (var item in group)
            {
                panel.Children.Add(new TextBlock { Text = item.Value, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                if (!string.IsNullOrEmpty(item.Detail))
                    panel.Children.Add(new TextBlock { Text = item.Detail, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.Resources["VoltDimBrush"] });
            }
            (leftLines < (lines + 1) / 2 ? DevicePanel : DevicePanel2).Children.Add(panel);
            leftLines += group.Count();
        }
        DeviceLoadingText.Visibility = items.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (items.Count == 0) DeviceLoadingText.Text = "Couldn't read your device's details.";
    }

    private static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}{(word.EndsWith('h') ? "es" : "s")}";

    /// <summary>Shows the chosen Settings section (General, Diagram, My device, Reports).</summary>
    private void SettingsTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        // Can fire while the window is still being built (General starts selected), before the sections exist.
        if (GeneralSection is null || DiagramSection is null || DeviceSection is null || ReportsSection is null) return;
        int index = sender.Items.IndexOf(sender.SelectedItem);
        Grid[] sections = [GeneralSection, DiagramSection, DeviceSection, ReportsSection];
        for (int i = 0; i < sections.Length; i++)
            sections[i].Visibility = i == Math.Max(0, index) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenCrashFolder_Click(object sender, RoutedEventArgs e)
    {
        SettingsFlyout.Hide(); // so it isn't left covering the Explorer window
        CrashLog.OpenFolder();
    }

    private async void HardwareReport_Click(object sender, RoutedEventArgs e)
    {
        HardwareReportButton.IsEnabled = false;
        HardwareReportText.Visibility = Visibility.Visible;
        HardwareReportText.Text = "Checking your laptop…";
        var (status, latest, confident) = (_hub.Status, _hub.Latest, _hub.CpuEstimateConfident);
        // WMI and counter queries take a moment: keep them off the UI thread.
        string? path = await Task.Run(() => HardwareReport.Save(status, latest, confident));
        HardwareReportButton.IsEnabled = true;
        if (path is null)
        {
            HardwareReportText.Text = "Couldn't save the report.";
            return;
        }
        HardwareReportText.Text = "Saved. The folder is open so you can send the file.";
        ShellOpen.ShowInFolder(path);
    }

    private void ResetCalibration_Click(object sender, RoutedEventArgs e)
    {
        _hub.ResetCalibration();
        _eggs.OnCalibrationReset();
    }

    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        bool show = HelpOverlay.Visibility != Visibility.Visible;
        HelpOverlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        // The diagram behind is hidden anyway; stop animating it while the help is open.
        UpdateFrameRate();
        if (show)
        {
            Help.ShowLaptop(_hub.Status, _hub.CpuEstimateConfident);
            Help.FocusClose();
        }
    }

    private void Help_CloseRequested(object? sender, EventArgs e) => CloseHelp();

    private void HelpOverlay_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        // Only a click on the dimmed backdrop closes it, not clicks inside the panel.
        if (ReferenceEquals(e.OriginalSource, HelpOverlay)) CloseHelp();
    }

    private void CloseHelp()
    {
        HelpOverlay.Visibility = Visibility.Collapsed;
        UpdateFrameRate();
    }

    // ------------------------------------------------------------------ welcome guide

    private bool WelcomeOpen => WelcomeOverlay.Visibility == Visibility.Visible;

    private void ShowWelcome()
    {
        TellWelcomeAboutDevice();
        WelcomeOverlay.Visibility = Visibility.Visible;
        Welcome.Start();
    }

    /// <summary>Laptop (charger) or desktop (power supply), and a smart PSU's own rating, for the guide's rating page.</summary>
    private void TellWelcomeAboutDevice() =>
        Welcome.SetDevice(_latest is { Battery: null }, _settings.ChargerRatingW, _latest?.Psu?.Model, _latest?.Psu?.RatingW);

    /// <summary>A rating typed in the welcome guide: saved straight away, and shown in Settings too.</summary>
    private void OnWelcomeRatingChanged(double watts)
    {
        _settings.ChargerRatingW = watts;
        _settings.Save();
        _loadingSettings = true;
        ChargerRatingBox.Value = watts;
        _loadingSettings = false;
    }

    private void ShowWelcome_Click(object sender, RoutedEventArgs e)
    {
        SettingsFlyout.Hide();
        ShowWelcome();
    }

    private void Welcome_Closed(object? sender, EventArgs e)
    {
        WelcomeOverlay.Visibility = Visibility.Collapsed;
        if (!_settings.WelcomeShown)
        {
            _settings.WelcomeShown = true;
            _settings.Save(); // straight away, so it won't show again even if PowerDraw doesn't close normally
        }
        FlowCanvas.Focus(FocusState.Pointer);
    }

    // ------------------------------------------------------------------ views

    /// <summary>The drawn view for the canvas (Simple has none). Rig and X-Ray are created the first time they're chosen.</summary>
    private IPowerView ActiveView => _settings.View switch
    {
        PowerViewKind.Rig => _rig ??= NewView(new RigRenderer(_eggs)),
        PowerViewKind.XRay => _xray ??= NewView(new XRayRenderer(_eggs)),
        _ => _flow,
    };

    private T NewView<T>(T view) where T : IPowerView
    {
        if (_latest is not null) view.SetSnapshot(_latest);
        return view;
    }

    private void ViewItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<PowerViewKind>(tag, out var view))
        {
            _settings.View = view;
            _settings.Save();
            ApplyView();
        }
    }

    /// <summary>Shows the chosen view: the canvas for the drawn ones, the Simple panel otherwise.</summary>
    private void ApplyView()
    {
        var view = _settings.View;
        ViewText.Text = view switch
        {
            PowerViewKind.Rig => "RIG",
            PowerViewKind.XRay => "X-RAY",
            PowerViewKind.Simple => "SIMPLE",
            _ => "POWER FLOW",
        };
        ViewFlowItem.IsChecked = view == PowerViewKind.PowerFlow;
        ViewRigItem.IsChecked = view == PowerViewKind.Rig;
        ViewXRayItem.IsChecked = view == PowerViewKind.XRay;
        ViewSimpleItem.IsChecked = view == PowerViewKind.Simple;

        bool simple = view == PowerViewKind.Simple;
        FlowCanvas.Visibility = simple ? Visibility.Collapsed : Visibility.Visible;
        Simple.Visibility = simple ? Visibility.Visible : Visibility.Collapsed;
        if (simple && _latest is not null) Simple.Update(_latest);
        UpdateFrameRate();
        if (!simple) FlowCanvas.Invalidate();
    }

    // ------------------------------------------------------------------ frame rate

    /// <summary>Chooses how often the diagram is redrawn (see the intervals at the top), and starts or stops it.</summary>
    private void UpdateFrameRate()
    {
        // Simple view draws nothing per frame: its bars animate on the compositor.
        if (!_windowVisible || OverlayOpen || _settings.View == PowerViewKind.Simple)
        {
            _frameTimer.Stop();
            SetPreciseTimer(false);
            return;
        }

        bool pluggedIn = _latest?.OnAc ?? true; // desktops count as plugged in
        TimeSpan interval;
        if (_windowFocused && pluggedIn)
        {
            interval = _settings.SmoothAnimation ? SmoothFrameInterval : PluggedInFrameInterval;
            SetPreciseTimer(true);
        }
        else
        {
            interval = _windowFocused ? BatteryFrameInterval : BackgroundFrameInterval;
            SetPreciseTimer(false);
        }

        if (_frameTimer.Interval != interval) _frameTimer.Interval = interval;
        if (!_frameTimer.IsRunning) _frameTimer.Start();
    }

    /// <summary>
    /// Windows' timers normally tick every 15.6 ms, too coarse for 30 or 60 fps. A 1 ms resolution is requested only
    /// while plugged in and in front. Since Windows 10 2004 it only affects PowerDraw's own timers.
    /// </summary>
    private void SetPreciseTimer(bool on)
    {
        if (on == _preciseTimer) return;
        if (on) timeBeginPeriod(1); else timeEndPeriod(1);
        _preciseTimer = on;
    }

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);

    private bool OverlayOpen => HelpOverlay.Visibility == Visibility.Visible || ReportOverlay.Visibility == Visibility.Visible;

    // ------------------------------------------------------------------ recording a session

    private void RecordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_recorder.IsRecording)
        {
            StopRecording();
            return;
        }
        _recorder.Start();
        UpdateRecordButton();
        ShowToast("● Recording. Go and play; click the button again to see your report.");
    }

    private void StopRecording()
    {
        var session = _recorder.Stop();
        UpdateRecordButton();
        ShowReport(session);
    }

    private void UpdateRecordButton()
    {
        bool rec = _recorder.IsRecording;
        RecordIcon.Glyph = rec ? ((char)0xE71A).ToString() : ((char)0xE7C8).ToString(); // stop : record
        RecordIcon.Foreground = rec ? new SolidColorBrush(Palette.Hot) : (Brush)Application.Current.Resources["VoltDimBrush"];
        RecordText.Visibility = rec ? Visibility.Visible : Visibility.Collapsed;
        if (rec)
        {
            var t = _recorder.Elapsed;
            RecordText.Text = "REC " + (t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : t.ToString(@"m\:ss"));
            RecordText.Foreground = new SolidColorBrush(Palette.Hot);
        }
        string tip = rec ? "Stop recording and see the report" : "Record a session (e.g. while you game), then see a full report";
        ToolTipService.SetToolTip(RecordButton, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RecordButton, rec ? "Stop recording" : "Record a session");
    }

    private void ShowReport(RecordedSession session)
    {
        HelpOverlay.Visibility = Visibility.Collapsed;
        ReportOverlay.Visibility = Visibility.Visible;
        UpdateFrameRate();
        Report.Show(session);
    }

    private void Report_CloseRequested(object? sender, EventArgs e) => CloseReport();

    private void ReportOverlay_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, ReportOverlay)) CloseReport();
    }

    private void CloseReport()
    {
        ReportOverlay.Visibility = Visibility.Collapsed;
        UpdateFrameRate();
        FlowCanvas.Focus(FocusState.Pointer);
    }

    private void OpenRecordingsFolder_Click(object sender, RoutedEventArgs e)
    {
        SettingsFlyout.Hide(); // so it isn't left covering the Explorer window
        ShellOpen.ShowFolder(Recorder.FolderPath);
    }

    private void FillRecordingsList()
    {
        var files = Recorder.ListRecordings().Where(f => !_recorder.IsRecording || f.FullName != _recorder.CsvPath).ToList();
        RecordingsText.Text = files.Count == 0
            ? "Press the record button (next to ?) to record a session, e.g. while you game. When you stop, you get a full report."
            : "Click one to see its report again, or the pencil to name it.";

        RecordingsList.Children.Clear();
        foreach (var file in files.Take(5))
        {
            // One row a second, so the row count is the length. Shared read: works while Excel has the file open.
            int? seconds;
            try
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                int lines = 0;
                while (reader.ReadLine() is not null) lines++;
                seconds = Math.Max(0, lines - 1);
            }
            catch { seconds = null; }
            string length = seconds is not { } secs ? "—"
                : secs >= 3600 ? $"{secs / 3600} h {secs / 60 % 60:00} min" : secs >= 60 ? $"{secs / 60} min" : $"{secs} s";
            string when = $"{file.CreationTime:d MMM yyyy, HH:mm} · {length}";
            RecordingsList.Children.Add(RecordingRow(file, Recorder.NameOf(file.FullName), when));
        }
    }

    /// <summary>One recording in Settings: click to open its report, or the pencil to name it.</summary>
    private Grid RecordingRow(FileInfo file, string? name, string when)
    {
        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        object content = when;
        if (name is not null)
        {
            var lines = new StackPanel();
            lines.Children.Add(new TextBlock { Text = name, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
            lines.Children.Add(new TextBlock { Text = when, FontSize = 11, Foreground = (Brush)Application.Current.Resources["VoltDimBrush"] });
            content = lines;
        }
        var link = new HyperlinkButton { Content = content, Padding = new Thickness(0, 2, 0, 2), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left };
        ToolTipService.SetToolTip(link, file.FullName);
        link.Click += (_, _) =>
        {
            SettingsFlyout.Hide();
            try { ShowReport(RecordingCsv.Load(file.FullName)); }
            catch (Exception ex) { CrashLog.Note(ex, "Opening a recording"); ShowToast("Couldn't open that recording."); }
        };
        row.Children.Add(link);

        var edit = SmallIconButton(0xE70F, name is null ? "Name this recording" : "Rename this recording");
        edit.Click += (_, _) => StartRenaming(row, file, name, when);
        Grid.SetColumn(edit, 1);
        row.Children.Add(edit);
        return row;
    }

    /// <summary>Swaps a recording's row for a name box. Enter or ✓ saves, Esc or ✕ cancels, an empty name goes back to the date.</summary>
    private void StartRenaming(Grid row, FileInfo file, string? name, string when)
    {
        row.Children.Clear();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var box = new TextBox
        {
            Text = name ?? "", PlaceholderText = when, MaxLength = Recorder.MaxNameLength, FontSize = 12,
            MinWidth = 0, Padding = new Thickness(8, 4, 8, 4), MinHeight = 0,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Recording name");
        ToolTipService.SetToolTip(box, "Leave empty to use the date");
        // File names can't contain \ / : * ? " < > |, so those are dropped as they're typed or pasted.
        box.TextChanging += (s, _) =>
        {
            string t = s.Text;
            if (t.IndexOfAny(Path.GetInvalidFileNameChars()) < 0) return;
            int caret = s.SelectionStart;
            string clean = new(t.Where(c => Array.IndexOf(Path.GetInvalidFileNameChars(), c) < 0).ToArray());
            s.Text = clean;
            s.SelectionStart = Math.Max(0, Math.Min(clean.Length, caret - (t.Length - clean.Length)));
        };

        bool done = false;
        void Finish(bool save)
        {
            if (done) return;
            done = true;
            if (save)
            {
                try
                {
                    Recorder.Rename(file.FullName, box.Text);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    ShowToast("Couldn't rename it. Is the recording open in another app, like Excel?");
                }
                catch (Exception ex)
                {
                    CrashLog.Note(ex, "Renaming a recording");
                    ShowToast("Couldn't rename that recording.");
                }
            }
            FillRecordingsList();
        }

        box.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Finish(save: true); }
            else if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; Finish(save: false); } // not the whole Settings panel
        };

        var save = SmallIconButton(0xE73E, "Save name");
        save.Click += (_, _) => Finish(save: true);
        var cancel = SmallIconButton(0xE711, "Cancel");
        cancel.Click += (_, _) => Finish(save: false);
        Grid.SetColumn(save, 1);
        Grid.SetColumn(cancel, 2);
        row.Children.Add(box);
        row.Children.Add(save);
        row.Children.Add(cancel);

        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
    }

    private static Button SmallIconButton(int glyph, string label)
    {
        var b = new Button
        {
            Content = new FontIcon { Glyph = ((char)glyph).ToString(), FontSize = 12 },
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 5, 8, 5), VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(b, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, label);
        return b;
    }

    private bool _closing;

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closing = true;
        _frameTimer.Stop();
        SetPreciseTimer(false);
        _tray?.Dispose();
        _tray = null;
        if (_recorder.IsRecording) _recorder.Stop();
        _recorder.Dispose();
        _hub.SnapshotReady -= OnSnapshot;
        _hub.Dispose();
        SaveWindowPlacement();
        _settings.Save();
        FlowCanvas.RemoveFromVisualTree();
        ChartCanvas.RemoveFromVisualTree();
        _flow.Dispose();
        _rig?.Dispose();
        _xray?.Dispose();
        _history.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
