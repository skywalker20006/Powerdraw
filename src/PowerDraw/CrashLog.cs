using System.Runtime.InteropServices;
using System.Text;

namespace PowerDraw;

/// <summary>
/// Writes a short plain-text report to %LOCALAPPDATA%\PowerDraw when the app crashes, then tells the user
/// where it is so they can send it to the developer. The report holds the app and Windows versions, the
/// laptop model and CPU, and the error itself: no user name, machine name or other personal data.
/// </summary>
internal static class CrashLog
{
    private const int MaxReports = 10;
    private static int _handled, _noted;

    public static string FolderPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerDraw");

    /// <summary>
    /// Catches crashes on background threads. Crashes in XAML event handlers come through App.UnhandledException;
    /// those in DispatcherQueue callbacks (timers, TryEnqueue) reach neither, so wrap them in <see cref="Guard"/>.
    /// </summary>
    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Report(e.ExceptionObject as Exception, e.ExceptionObject?.ToString(), "Background thread");

        // A forgotten Task that failed isn't fatal; note it, but don't bother the user.
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            e.SetObserved();
            Note(e.Exception, "Unobserved task");
        };
    }

    /// <summary>
    /// Runs a DispatcherQueue callback. An exception there would otherwise fail-fast inside Windows App SDK
    /// without reaching any .NET handler, so no report would be written.
    /// </summary>
    public static void Guard(Action action, string where)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            // While the message box is open its message loop keeps running timers, which may fail again: ignore those.
            if (Report(ex, null, where)) Environment.Exit(1);
        }
    }

    /// <summary>Saves a report of a non-fatal error (the first one per run only), without telling the user.</summary>
    public static void Note(Exception ex, string where)
    {
        if (Interlocked.Exchange(ref _noted, 1) == 1) return;
        TryWrite(BuildReport(ex, null, where + " (not fatal, PowerDraw kept running)"), "error");
    }

    /// <summary>
    /// Saves a report and shows the "PowerDraw has to close" message. Only the first crash is reported:
    /// returns false, without doing anything, if a report is already being shown.
    /// </summary>
    public static bool Report(Exception? ex, string? message, string where)
    {
        if (Interlocked.Exchange(ref _handled, 1) == 1) return false;

        string? path = TryWrite(BuildReport(ex, message, where), "crash");

        string text = path is not null
            ? "Sorry, PowerDraw ran into a problem and has to close.\n\n" +
              "A short error report was saved here:\n" + ShellOpen.RealPath(path) + "\n\n" +
              "If you send this file to the developer, they can find out what went wrong. " +
              "It only contains the error and basic details about your PC (Windows version, laptop model, CPU), nothing personal.\n\n" +
              "Open the folder now?"
            : "Sorry, PowerDraw ran into a problem and has to close.\n\n" +
              "The error report couldn't be saved. The error was:\n\n" + Shorten(ex?.Message ?? message ?? "unknown", 400);

        uint flags = MB_ICONERROR | MB_SETFOREGROUND | MB_TOPMOST | (path is not null ? MB_YESNO : MB_OK);
        if (MessageBoxW(IntPtr.Zero, text, "PowerDraw crashed", flags) == IDYES && path is not null)
        {
            ShellOpen.ShowInFolder(path, wait: true);
        }
        return true;
    }

    /// <summary>Saved reports, newest first: crashes ("crash-…") and errors PowerDraw survived ("error-…").</summary>
    public static IReadOnlyList<FileInfo> ListReports()
    {
        try
        {
            var dir = new DirectoryInfo(FolderPath);
            if (!dir.Exists) return [];
            return dir.GetFiles("crash-*.txt").Concat(dir.GetFiles("error-*.txt"))
                .OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        }
        catch
        {
            return [];
        }
    }

    public static bool IsCrash(FileInfo report) => report.Name.StartsWith("crash-", StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens a report in the user's text editor (Notepad, normally).</summary>
    public static void Open(FileInfo report)
    {
        ShellOpen.Open(report.FullName);
    }

    /// <summary>Opens the reports folder in File Explorer, with the newest report selected if there is one.</summary>
    public static void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(FolderPath);
            var newest = ListReports().FirstOrDefault();
            if (newest is not null) ShellOpen.ShowInFolder(newest.FullName);
            else ShellOpen.Open(FolderPath);
        }
        catch { }
    }

    private static string BuildReport(Exception? ex, string? message, string where)
    {
        var version = typeof(CrashLog).Assembly.GetName().Version;
        var sb = new StringBuilder();
        sb.AppendLine("PowerDraw crash report");
        sb.AppendLine("======================");
        sb.AppendLine($"Time:        {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"App:         PowerDraw {version?.ToString(3) ?? "?"} ({RuntimeInformation.ProcessArchitecture})");
        sb.AppendLine($"Windows:     {WindowsVersion()}");
        sb.AppendLine($".NET:        {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"Laptop:      {ReadHklm("HARDWARE\\DESCRIPTION\\System\\BIOS", "SystemManufacturer")} {ReadHklm("HARDWARE\\DESCRIPTION\\System\\BIOS", "SystemProductName")}".TrimEnd());
        sb.AppendLine($"CPU:         {ReadHklm("HARDWARE\\DESCRIPTION\\System\\CentralProcessor\\0", "ProcessorNameString").Trim()}");
        sb.AppendLine($"Running for: {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime):hh\\:mm\\:ss}");
        sb.AppendLine($"Where:       {where}");
        if (message is not null && ex is not null && message != ex.Message) sb.AppendLine($"Message:     {message}");
        sb.AppendLine();
        sb.AppendLine(ex?.ToString() ?? message ?? "(no details)");
        return sb.ToString();
    }

    private static string? TryWrite(string report, string prefix)
    {
        try
        {
            Directory.CreateDirectory(FolderPath);
            var path = Path.Combine(FolderPath, $"{prefix}-{DateTime.Now:yyyy-MM-dd-HHmmss}.txt");
            File.WriteAllText(path, report);

            // Keep only the newest reports.
            foreach (var old in new DirectoryInfo(FolderPath).GetFiles($"{prefix}-*.txt")
                         .OrderByDescending(f => f.LastWriteTimeUtc).Skip(MaxReports))
            {
                try { old.Delete(); } catch { }
            }
            return path;
        }
        catch
        {
            return null;
        }
    }

    internal static string WindowsVersion()
    {
        const string key = "SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion";
        string display = ReadHklm(key, "DisplayVersion");
        string build = ReadHklm(key, "CurrentBuildNumber");
        string ubr = ReadHklm(key, "UBR");
        // ProductName still says "Windows 10" on Windows 11; the build number tells them apart.
        string name = int.TryParse(build, out int b) && b >= 22000 ? "Windows 11" : "Windows 10";
        return $"{name} {display} (build {build}{(ubr.Length > 0 ? "." + ubr : "")})";
    }

    /// <summary>The laptop's maker and model as the firmware reports them, e.g. "ASUSTeK COMPUTER INC. ASUS TUF Gaming F15".</summary>
    public static string LaptopModel() =>
        $"{ReadHklm("HARDWARE\\DESCRIPTION\\System\\BIOS", "SystemManufacturer")} {ReadHklm("HARDWARE\\DESCRIPTION\\System\\BIOS", "SystemProductName")}".Trim();

    /// <summary>Reads one value from HKEY_LOCAL_MACHINE (read-only), or "" if it isn't there.</summary>
    internal static string ReadHklm(string path, string name)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(path, writable: false);
            return k?.GetValue(name)?.ToString() ?? "";
        }
        catch
        {
            return "";
        }
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private const uint MB_OK = 0x0, MB_YESNO = 0x4, MB_ICONERROR = 0x10, MB_SETFOREGROUND = 0x10000, MB_TOPMOST = 0x40000;
    private const int IDYES = 6;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
