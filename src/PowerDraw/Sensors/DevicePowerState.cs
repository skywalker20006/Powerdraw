using System.Runtime.InteropServices;

namespace PowerDraw.Sensors;

/// <summary>
/// Reads a display adapter's current device power state (D0 = on, D3 = powered down) from Plug and Play,
/// which does not wake the device up. Used to avoid poking a sleeping NVIDIA or AMD graphics card on hybrid-graphics laptops.
/// </summary>
internal static class DevicePowerState
{
    public enum State { Unknown, D0, D1, D2, D3 }

    private static readonly Guid DisplayClass = new("4d36e968-e325-11ce-bfc1-08002be10318");

    /// <summary>Power state of the first present display adapter whose hardware ID contains <paramref name="vendorTag"/> (e.g. "VEN_10DE").</summary>
    public static (State State, string? Name) GetDisplayAdapterState(string vendorTag)
    {
        var classGuid = DisplayClass;
        var set = SetupDiGetClassDevsW(ref classGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return (State.Unknown, null);
        try
        {
            var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            var buffer = new byte[2048];
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                if (!SetupDiGetDeviceRegistryPropertyW(set, ref data, SPDRP_HARDWAREID, out _, buffer, (uint)buffer.Length, out var used))
                    continue;
                var ids = System.Text.Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(used, (uint)buffer.Length));
                if (!ids.Contains(vendorTag, StringComparison.OrdinalIgnoreCase)) continue;

                string? name = null;
                if (SetupDiGetDeviceRegistryPropertyW(set, ref data, SPDRP_DEVICEDESC, out _, buffer, (uint)buffer.Length, out used))
                    name = System.Text.Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(used, (uint)buffer.Length)).TrimEnd('\0');

                if (!SetupDiGetDeviceRegistryPropertyW(set, ref data, SPDRP_DEVICE_POWER_DATA, out _, buffer, (uint)buffer.Length, out used) || used < 8)
                    return (State.Unknown, name);

                // CM_POWER_DATA: DWORD PD_Size; DEVICE_POWER_STATE PD_MostRecentPowerState; ...
                int ps = BitConverter.ToInt32(buffer, 4);
                var state = ps switch
                {
                    1 => State.D0,
                    2 => State.D1,
                    3 => State.D2,
                    4 => State.D3,
                    _ => State.Unknown,
                };
                return (state, name);
            }
            return (State.Unknown, null);
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
    }

    private const uint DIGCF_PRESENT = 0x2;
    private const uint SPDRP_DEVICEDESC = 0x0;
    private const uint SPDRP_HARDWAREID = 0x1;
    private const uint SPDRP_DEVICE_POWER_DATA = 0x1E;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, uint property,
        out uint regType, byte[] buffer, uint bufferSize, out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
}
