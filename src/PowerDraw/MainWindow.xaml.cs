using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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
    private readonly FlowRenderer _flow = new();
    private readonly HistoryRenderer _history = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _frameTimer;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private TimeSpan _lastFrame;
    private bool _loadingSettings;

    public MainViewModel ViewModel { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        SetupWindow();

        _loadingSettings = true;
        ChargerRatingBox.Value = _settings.ChargerRatingW;
        DontWakeGpuToggle.IsOn = _settings.DontWakeGpu;
        _loadingSettings = false;

        // The diagram is redrawn by a plain timer rather than a game loop: the process only wakes when it
        // actually draws (a game loop wakes on every display refresh, e.g. 144 times a second).
        // 30 fps while focused, 15 fps in the background (e.g. while gaming), stopped when minimized.
        _frameTimer = DispatcherQueue.CreateTimer();
        _frameTimer.Interval = TimeSpan.FromSeconds(1.0 / 30);
        _frameTimer.Tick += (_, _) => FlowCanvas.Invalidate();
        _frameTimer.Start();

        _hub = new SensorHub(_settings);
        _hub.SnapshotReady += OnSnapshot;
        _hub.Start();

        VisibilityChanged += (_, e) =>
        {
            if (e.Visible && HelpOverlay.Visibility != Visibility.Visible) _frameTimer.Start();
            else _frameTimer.Stop();
        };
        Activated += (_, e) => _frameTimer.Interval = TimeSpan.FromSeconds(
            e.WindowActivationState == WindowActivationState.Deactivated ? 1.0 / 15 : 1.0 / 30);
        Closed += OnClosed;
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
            ViewModel.Update(s);
            _history.Add(s);
            ChartCanvas.Invalidate();
            UpdateModePill(s);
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

        ModeText.Text = MainViewModel.ModeText(s.Mode).ToUpperInvariant();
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

    private void ResetCalibration_Click(object sender, RoutedEventArgs e) => _hub.ResetCalibration();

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
