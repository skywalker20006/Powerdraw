using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Win32;
using PowerDraw.Model;
using Windows.UI;

namespace PowerDraw;

/// <summary>
/// "Live watts in the taskbar": an icon in the notification area (next to the clock) that shows the total watts,
/// updated with every reading. Hover for details; click to open PowerDraw; right-click for a small menu.
///
/// WinUI has no tray icon of its own, so this uses Windows' Shell_NotifyIcon with a small hidden window to receive
/// its clicks. The number is drawn with Win2D and turned into an icon each time it changes.
/// </summary>
internal sealed class TrayWatts : IDisposable
{
    private const uint CallbackMessage = 0x8000 + 1; // WM_APP + 1
    private const uint IconId = 1;
    private const int MenuOpen = 1, MenuHide = 2, MenuExit = 3;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly IntPtr _window;
    private readonly WndProc _wndProc; // kept alive: Windows calls it
    private readonly uint _taskbarCreated;
    private IntPtr _icon;
    private string _iconKey = "";
    private bool _added;

    public event Action? OpenRequested;
    public event Action? HideRequested;
    public event Action? ExitRequested;

    public TrayWatts()
    {
        _wndProc = WindowProc;
        var cls = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = "PowerDrawTrayWatts",
        };
        RegisterClassExW(ref cls); // fails harmlessly if already registered
        // A hidden top-level window (not message-only, so it also hears "TaskbarCreated" when Explorer restarts).
        _window = CreateWindowExW(WS_EX_TOOLWINDOW, "PowerDrawTrayWatts", "PowerDraw", WS_POPUP, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, cls.hInstance, IntPtr.Zero);
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    }

    /// <summary>Shows the latest reading. Call on the UI thread, once a second.</summary>
    public void Update(PowerSnapshot s)
    {
        if (_window == IntPtr.Zero) return;

        double w = s.SystemW;
        string text = w >= 999.5 ? (w / 1000).ToString("0.0", Inv) + "k" : Math.Round(w).ToString("0", Inv);
        bool onBattery = s.Mode == PowerMode.Battery;
        bool light = TaskbarIsLight();
        string key = $"{text}|{onBattery}|{light}|{IconSize()}";
        if (key != _iconKey)
        {
            var newIcon = RenderIcon(text, onBattery, light);
            if (newIcon != IntPtr.Zero)
            {
                SetIcon(newIcon, Tooltip(s));
                if (_icon != IntPtr.Zero) DestroyIcon(_icon);
                _icon = newIcon;
                _iconKey = key;
                return;
            }
        }
        SetIcon(_icon, Tooltip(s));
    }

    private static string Tooltip(PowerSnapshot s)
    {
        static string W(double? v) => v is { } x ? x.ToString(x >= 100 ? "0" : "0.0", Inv) + " W" : "—";
        string tip = $"PowerDraw · {W(s.SystemW)} total{(s.SystemMeasured ? "" : " (est.)")}\nCPU {W(s.Cpu?.PackageW)}";
        if (s.Gpu is { } g) tip += g.Awake ? $" · GPU {W(g.PowerW)}" : " · GPU asleep";
        if (s.Battery?.Percent is { } pct) tip += $"\nBattery {pct:0} % · {MainViewModelText(s.Mode)}";
        else if (s.Psu is { } psu) tip += $"\n{psu.Model}";
        return tip.Length > 127 ? tip[..127] : tip; // the tooltip holds at most 127 characters
    }

    private static string MainViewModelText(PowerMode mode) => ViewModels.MainViewModel.ModeText(mode);

    private void SetIcon(IntPtr icon, string tip)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _window,
            uID = IconId,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP,
            uCallbackMessage = CallbackMessage,
            hIcon = icon,
            szTip = tip,
            szInfo = "",
            szInfoTitle = "",
        };
        if (!_added)
        {
            if (!Shell_NotifyIconW(NIM_ADD, ref data)) return;
            data.uTimeoutOrVersion = NOTIFYICON_VERSION_4;
            Shell_NotifyIconW(NIM_SETVERSION, ref data);
            _added = true;
        }
        else if (!Shell_NotifyIconW(NIM_MODIFY, ref data))
        {
            _added = false; // Explorer restarted or the icon vanished: add it again next time
        }
    }

    /// <summary>The number on a transparent background, sized for the tray at the current display scale.</summary>
    private static IntPtr RenderIcon(string text, bool onBattery, bool lightTaskbar)
    {
        int size = IconSize();
        try
        {
            Color color = (onBattery, lightTaskbar) switch
            {
                (true, false) => Color.FromArgb(255, 0xFF, 0xB5, 0x47),  // orange: on battery
                (true, true) => Color.FromArgb(255, 0xB0, 0x5A, 0x00),
                (false, false) => Color.FromArgb(255, 0x38, 0xE8, 0xFF), // cyan: on AC
                (false, true) => Color.FromArgb(255, 0x00, 0x5E, 0x78),
            };
            var device = CanvasDevice.GetSharedDevice();
            using var target = new CanvasRenderTarget(device, size, size, 96);
            using (var ds = target.CreateDrawingSession())
            {
                ds.Clear(Color.FromArgb(0, 0, 0, 0));
                ds.TextAntialiasing = CanvasTextAntialiasing.Grayscale;
                DrawNumberWithUnit(ds, device, text, size, color);
            }
            return CreateIcon(target.GetPixelBytes(), size);
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    /// <summary>
    /// Draws e.g. "40" with a smaller "W" on the same baseline ("40W"), as large as fits the icon, centred on the ink
    /// (the shapes actually drawn) rather than on the text boxes, so it uses every pixel of a tiny tray icon.
    /// </summary>
    private static void DrawNumberWithUnit(CanvasDrawingSession ds, CanvasDevice device, string number, int size, Color color)
    {
        const float UnitScale = 0.58f, Gap = 0.5f;
        float fontSize = size * 1.05f;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            using var numberFormat = Format(fontSize);
            using var unitFormat = Format(fontSize * UnitScale);
            using var numberLayout = new CanvasTextLayout(device, number, numberFormat, 1000, 1000);
            using var unitLayout = new CanvasTextLayout(device, "W", unitFormat, 1000, 1000);
            var n = numberLayout.DrawBounds;
            var u = unitLayout.DrawBounds;
            float width = (float)(n.Width + Gap + u.Width);
            float height = (float)n.Height;
            float scale = Math.Min((size - 0.5f) / width, (size - 1f) / height);
            if (scale < 0.99f && attempt < 3)
            {
                fontSize *= scale; // too big: shrink and measure again
                continue;
            }

            // Centre the ink; put the W on the number's baseline.
            float x = (float)((size - width) / 2 - n.X);
            float y = (float)(size / 2.0 - (n.Y + n.Height / 2));
            float baselineNumber = numberLayout.LineMetrics[0].Baseline;
            float baselineUnit = unitLayout.LineMetrics[0].Baseline;
            float unitX = (float)(x + n.X + n.Width + Gap - u.X);
            float unitY = y + baselineNumber - baselineUnit;
            ds.DrawTextLayout(numberLayout, x, y, color);
            ds.DrawTextLayout(unitLayout, unitX, unitY, color);
            return;
        }
    }

    private static CanvasTextFormat Format(float fontSize) => new()
    {
        FontFamily = "Bahnschrift", FontSize = fontSize, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        FontStretch = Windows.UI.Text.FontStretch.Condensed, WordWrapping = CanvasWordWrapping.NoWrap,
    };

    /// <summary>A 32-bit icon from premultiplied BGRA pixels (converted to the straight alpha icons use).</summary>
    private static unsafe IntPtr CreateIcon(byte[] bgra, int size)
    {
        var header = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = size, biHeight = -size, // top-down
            biPlanes = 1, biBitCount = 32,
        };
        IntPtr color = CreateDIBSection(IntPtr.Zero, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (color == IntPtr.Zero) return IntPtr.Zero;
        IntPtr mask = CreateBitmap(size, size, 1, 1, IntPtr.Zero);
        try
        {
            byte* p = (byte*)bits;
            for (int i = 0; i < size * size * 4; i += 4)
            {
                byte a = bgra[i + 3];
                p[i + 3] = a;
                for (int c = 0; c < 3; c++) p[i + c] = a == 0 ? (byte)0 : (byte)Math.Min(255, bgra[i + c] * 255 / a);
            }
            var info = new ICONINFO { fIcon = true, hbmMask = mask, hbmColor = color };
            return CreateIconIndirect(ref info);
        }
        finally
        {
            DeleteObject(color);
            DeleteObject(mask);
        }
    }

    private static int IconSize() => Math.Clamp(GetSystemMetricsForDpi(SM_CXSMICON, GetDpiForSystem()), 16, 64);

    /// <summary>Whether the taskbar uses the light theme (Settings > Personalization > Colors), so the number stays readable.</summary>
    private static bool TaskbarIsLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: false);
            return key?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
        catch
        {
            return false;
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == CallbackMessage)
        {
            switch ((uint)(lParam.ToInt64() & 0xFFFF))
            {
                case NIN_SELECT or NIN_KEYSELECT or WM_LBUTTONUP:
                    OpenRequested?.Invoke();
                    break;
                case WM_CONTEXTMENU or WM_RBUTTONUP:
                    ShowMenu();
                    break;
            }
            return IntPtr.Zero;
        }
        if (msg == _taskbarCreated && _taskbarCreated != 0)
        {
            // Explorer restarted: its tray forgot every icon. Add ours back with the next reading.
            _added = false;
            _iconKey = "";
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            AppendMenuW(menu, MF_STRING, MenuOpen, "Open PowerDraw");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, MenuHide, "Hide live watts");
            AppendMenuW(menu, MF_STRING, MenuExit, "Exit PowerDraw");
            GetCursorPos(out var pt);
            SetForegroundWindow(_window); // so the menu closes when clicking elsewhere
            int choice = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, pt.X, pt.Y, _window, IntPtr.Zero);
            PostMessageW(_window, 0, IntPtr.Zero, IntPtr.Zero); // WM_NULL, as Windows' docs advise after a tray menu
            switch (choice)
            {
                case MenuOpen: OpenRequested?.Invoke(); break;
                case MenuHide: HideRequested?.Invoke(); break;
                case MenuExit: ExitRequested?.Invoke(); break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = new NOTIFYICONDATAW { cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(), hWnd = _window, uID = IconId, szTip = "", szInfo = "", szInfoTitle = "" };
            Shell_NotifyIconW(NIM_DELETE, ref data);
            _added = false;
        }
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _icon = IntPtr.Zero;
        if (_window != IntPtr.Zero) DestroyWindow(_window);
    }

    // ------------------------------------------------------------------ Win32

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4, NOTIFYICON_VERSION_4 = 4;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_SHOWTIP = 0x80;
    private const uint NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401, WM_LBUTTONUP = 0x202, WM_RBUTTONUP = 0x205, WM_CONTEXTMENU = 0x7B;
    private const uint WS_POPUP = 0x80000000, WS_EX_TOOLWINDOW = 0x80;
    private const uint MF_STRING = 0, MF_SEPARATOR = 0x800;
    private const uint TPM_RETURNCMD = 0x100, TPM_RIGHTBUTTON = 0x2, TPM_BOTTOMALIGN = 0x20;
    private const int SM_CXSMICON = 49;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)] public bool fIcon;
        public int xHotspot, yHotspot;
        public IntPtr hbmMask, hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEXW cls);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr menu, uint flags, int id, string? text);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref ICONINFO info);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER header, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateBitmap(int w, int h, uint planes, uint bitCount, IntPtr bits);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
}
