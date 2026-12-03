using Microsoft.UI.Xaml;

namespace PowerDraw;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        CrashLog.Install();
        UnhandledException += (_, e) =>
        {
            // e.Message keeps the original error text even when e.Exception has lost it crossing into XAML.
            e.Handled = true;
            if (CrashLog.Report(e.Exception, e.Message, "UI thread")) Environment.Exit(1);
        };
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();

        // For checking the crash report: "PowerDraw.exe --crash-test" (UI thread) or "--crash-test-bg" (background thread).
        var cmd = Environment.GetCommandLineArgs();
        if (cmd.Contains("--crash-test"))
            _window.DispatcherQueue.TryEnqueue(() => CrashLog.Guard(
                () => throw new InvalidOperationException("Crash test requested with --crash-test."), "Crash test"));
        else if (cmd.Contains("--crash-test-bg"))
            new Thread(() => throw new InvalidOperationException("Crash test requested with --crash-test-bg.")) { IsBackground = true }.Start();
    }
}
