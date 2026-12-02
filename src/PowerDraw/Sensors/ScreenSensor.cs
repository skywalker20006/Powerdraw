using System.Management;
using System.Runtime.InteropServices;

namespace PowerDraw.Sensors;

/// <summary>Raw screen state: built-in panel brightness and the primary display's refresh rate.</summary>
internal sealed record ScreenRaw(double BrightnessPct, double? RefreshHz);

/// <summary>
/// Reads the built-in panel's brightness (WMI, works without admin) and the current refresh rate.
/// Returns null when there is no brightness-controllable built-in panel (desktop, lid closed on an external monitor).
/// </summary>
internal sealed class ScreenSensor
{
    private int _tick;
    private double? _brightness;

    public ScreenRaw? Read()
    {
        // Brightness changes rarely; a WMI query every 3 s is plenty.
        if (_tick++ % 3 == 0) _brightness = ReadBrightness();
        if (_brightness is null) return null;
        return new ScreenRaw(_brightness.Value, ReadRefreshHz());
    }

    private static double? ReadBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi",
                "SELECT CurrentBrightness, Active FROM WmiMonitorBrightness");
            foreach (ManagementObject mo in searcher.Get())
            {
                using (mo)
                {
                    if (mo["Active"] is bool active && !active) continue;
                    if (mo["CurrentBrightness"] is byte b) return Math.Clamp((double)b, 0, 100);
                }
            }
        }
        catch
        {
            // No WMI brightness provider on this machine.
        }
        return null;
    }

    private static double? ReadRefreshHz()
    {
        var dm = new DEVMODEW { dmSize = (short)Marshal.SizeOf<DEVMODEW>() };
        if (!EnumDisplaySettingsW(null, ENUM_CURRENT_SETTINGS, ref dm)) return null;
        return dm.dmDisplayFrequency > 1 ? dm.dmDisplayFrequency : null;
    }

    private const int ENUM_CURRENT_SETTINGS = -1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY;
        public int dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsW(string? deviceName, int modeNum, ref DEVMODEW devMode);
}
