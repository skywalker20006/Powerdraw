using System.Runtime.InteropServices;
using System.Text;

namespace PowerDraw;

/// <summary>
/// Opens files and folders through the Windows shell, and works out where files really are.
///
/// When PowerDraw is started by a packaged (MSIX) app, e.g. from a button in another Store app, Windows can
/// quietly redirect everything it writes under %LOCALAPPDATA% to that app's private
/// %LOCALAPPDATA%\Packages\&lt;app&gt;\LocalCache\Local folder. PowerDraw itself still sees the normal path, but
/// Explorer and Excel don't ("Location is not available"), so paths go through <see cref="RealPath"/> first.
/// </summary>
internal static class ShellOpen
{
    /// <summary>
    /// Opens Explorer at the file's folder with the file selected. The shell call runs on its own STA thread:
    /// on WinUI's UI thread it can block forever waiting on Explorer. <paramref name="wait"/> is for the crash
    /// handler, which exits the process right afterwards.
    /// </summary>
    public static void ShowInFolder(string path, bool wait = false)
    {
        var thread = new Thread(() => ShowInFolderNow(path)) { IsBackground = true, Name = "Show in folder" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (wait) thread.Join(TimeSpan.FromSeconds(5));
    }

    private static void ShowInFolderNow(string path)
    {
        path = RealPath(path);
        IntPtr pidl = IntPtr.Zero;
        try
        {
            if (SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out _) == 0 && pidl != IntPtr.Zero &&
                SHOpenFolderAndSelectItems(pidl, 0, null, 0) == 0)
                return;
        }
        catch
        {
            // Fall through to opening the folder.
        }
        finally
        {
            if (pidl != IntPtr.Zero) ILFree(pidl);
        }
        Open(Path.GetDirectoryName(path) ?? path);
    }

    /// <summary>Opens a folder in Explorer: with its newest file selected if it has any, so the user sees the latest one.</summary>
    public static void ShowFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var newest = new DirectoryInfo(folder).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (newest is not null) ShowInFolder(newest.FullName);
            else Open(folder);
        }
        catch
        {
        }
    }

    /// <summary>Opens a file or folder with its default app (a .csv in Excel or Notepad, a folder in Explorer).</summary>
    public static bool Open(string path)
    {
        path = RealPath(path);
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Where a file or folder really is, as other programs (Explorer, Excel) see it. Normally the path unchanged;
    /// when Windows has redirected PowerDraw's writes (see the class summary), the redirected location. Found by
    /// opening a handle that can't read or change anything and asking for its final path.
    /// </summary>
    public static string RealPath(string path)
    {
        const uint ShareAll = 7, OpenExisting = 3, BackupSemantics = 0x02000000; // BackupSemantics: lets it open folders
        IntPtr handle = CreateFileW(path, 0, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics, IntPtr.Zero);
        if (handle == new IntPtr(-1)) return path;
        try
        {
            var sb = new StringBuilder(1024);
            uint n = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
            if (n == 0 || n >= sb.Capacity) return path;
            string real = sb.ToString();
            if (real.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + real[8..];
            if (real.StartsWith(@"\\?\", StringComparison.Ordinal)) return real[4..];
            return real;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(IntPtr handle, StringBuilder path, uint length, uint flags);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindingContext, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint cidl, IntPtr[]? apidl, uint flags);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);
}
