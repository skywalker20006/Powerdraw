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
    private readonly HistoryRenderer _history = new();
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

    private static readonly TimeSpan FocusedFrameInterval = TimeSpan.FromMilliseconds(15.625 * 3);
    private static readonly TimeSpan BackgroundFrameInterval = TimeSpan.FromMilliseconds(15.625 * 5);

    public MainViewModel ViewModel { get; } = new();

    public MainWindow()
    {
        _flow = new FlowRenderer(_eggs);
        InitializeComponent();
        SetupWindow();
        SetupEasterEggs();

        _loadingSettings = true;
        ChargerRatingBox.Value = _settings.ChargerRatingW;
        DontWakeGpuToggle.IsOn = _settings.DontWakeGpu;
        _loadingSettings = false;

        // The diagram is redrawn by a plain timer rather than a game loop: the process only wakes when it
        // actually draws (a game loop wakes on every display refresh, e.g. 144 times a second).
        // Windows timers tick in 15.625 ms steps, so intervals are whole multiples of that:
        // 3 ticks ≈ 21 fps while focused, 5 ticks ≈ 13 fps in the background (e.g. while gaming),
        // and stopped when minimized.
        _frameTimer = DispatcherQueue.CreateTimer();
        _frameTimer.Interval = FocusedFrameInterval;
        _frameTimer.Tick += (_, _) => FlowCanvas.Invalidate();
        _frameTimer.Start();

        _toastTimer = DispatcherQueue.CreateTimer();
        _toastTimer.Interval = TimeSpan.FromSeconds(4.5);
        _toastTimer.IsRepeating = false;
        _toastTimer.Tick += (_, _) =>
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
        };

        _hub = new SensorHub(_settings);
        _hub.SnapshotReady += OnSnapshot;
        _hub.Start();

        VisibilityChanged += (_, e) =>
        {
            if (e.Visible && HelpOverlay.Visibility != Visibility.Visible) _frameTimer.Start();
            else _frameTimer.Stop();
        };
        Activated += (_, e) =>
        {
            _frameTimer.Interval = e.WindowActivationState == WindowActivationState.Deactivated ? BackgroundFrameInterval : FocusedFrameInterval;
            // Keep keyboard focus on the diagram so typed easter-egg codes are heard. (Pointer focus: no focus
            // rectangle drawn around anything just because the window was activated.)
            if (e.WindowActivationState != WindowActivationState.Deactivated && HelpOverlay.Visibility != Visibility.Visible)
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
        FlowCanvas.Loaded += (_, _) => FlowCanvas.Focus(FocusState.Pointer);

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
        if (_flow.HitCore(new System.Numerics.Vector2((float)p.X, (float)p.Y))) _eggs.OnCoreClick();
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

        // Size the window for the current display scale and centre it.
        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min((int)(1440 * scale), area.Width);
        int height = Math.Min((int)(900 * scale), area.Height);
        appWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));

        if (appWindow.Presenter is OverlappedPresenter p)
        {
            p.PreferredMinimumWidth = (int)(1100 * scale);
            p.PreferredMinimumHeight = (int)(700 * scale);
        }
    }

    private void OnSnapshot(PowerSnapshot s)
    {
        _flow.SetSnapshot(s);
        DispatcherQueue.TryEnqueue(() =>
        {
            _latest = s;
            ViewModel.Update(s);
            _history.Add(s);
            ChartCanvas.Invalidate();
            UpdateModePill(s);
            _eggs.OnSnapshot(s);
            BirthdayText.Visibility = EasterEggs.IsTeslaBirthday(EasterEggs.LocalNow()) ? Visibility.Visible : Visibility.Collapsed;
            if (_eggs.DebugHud) UpdateDebugHud();
        });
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
        => _flow.CreateResources(sender);

    private void FlowCanvas_Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var now = _clock.Elapsed;
        float dt = (float)(now - _lastFrame).TotalSeconds;
        _lastFrame = now;
        _flow.Draw(args.DrawingSession, sender, sender.Size, dt);
        _frames++;
        _drawMs += (_clock.Elapsed - now).TotalMilliseconds;
    }

    private void ChartCanvas_Draw(CanvasControl sender, CanvasDrawEventArgs args)
        => _history.Draw(args.DrawingSession, sender, sender.Size);

    private void ChargerRatingBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loadingSettings || double.IsNaN(args.NewValue)) return;
        _settings.ChargerRatingW = Math.Clamp(args.NewValue, 15, 500);
        _settings.Save();
    }

    private void DontWakeGpuToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _settings.DontWakeGpu = DontWakeGpuToggle.IsOn;
        _settings.Save();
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
        if (show) _frameTimer.Stop(); else _frameTimer.Start();
        if (show) Help.FocusClose();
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
        _frameTimer.Start();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _frameTimer.Stop();
        _hub.SnapshotReady -= OnSnapshot;
        _hub.Dispose();
        _settings.Save();
        FlowCanvas.RemoveFromVisualTree();
        ChartCanvas.RemoveFromVisualTree();
        _flow.Dispose();
        _history.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
