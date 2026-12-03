using System.Runtime.InteropServices;
using System.Text;

namespace PowerDraw.Sensors;

internal enum PortDeviceKind { Phone, Storage, Other }

/// <summary>An external USB device (grouped by Windows "container", i.e. one physical gadget).</summary>
internal sealed record PortDevice(string Id, string Name, PortDeviceKind Kind);

/// <summary>
/// Lists external USB devices that may be drawing power from the laptop's ports: phones, drives, headsets…
///
/// Windows doesn't report how much power a port is supplying, so this only says *what* is connected;
/// the watts are worked out by <see cref="Model.PowerEstimator"/> from the battery drain. Built-in parts
/// (webcam, Bluetooth, internal keyboard) belong to the PC's own container and are skipped, as are USB hubs
/// and plain mice/keyboards (they draw a fraction of a watt). Charge-only gadgets such as power banks don't
/// identify themselves to Windows at all, so they can't be listed.
/// </summary>
internal sealed class UsbPortSensor
{
    private static readonly Guid LocalMachineContainer = new("00000000-0000-0000-ffff-ffffffffffff");
    // "rndis"/"remote ndis": a phone sharing its internet over USB (USB tethering), which shows up as a network adapter.
    private static readonly string[] PhoneHints = ["iphone", "ipad", "apple mobile", "android", "galaxy", "pixel", "phone", "adb interface",
        "rndis", "remote ndis", "internet sharing", "tether"];

    /// <summary>
    /// USB vendor IDs of phone makers. A phone that only shows up as a network or debug interface (e.g. "RNDIS") still
    /// reports its maker, so it's recognised as a phone and gets at least a name like "Xiaomi phone".
    /// Apple isn't listed: its ID is also on dongles and adapters, and iPhones are recognised by name anyway.
    /// </summary>
    private static readonly Dictionary<string, string> PhoneVendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["2717"] = "Xiaomi", ["04E8"] = "Samsung", ["18D1"] = "Google", ["2A70"] = "OnePlus",
        ["22D9"] = "OPPO", ["2D95"] = "vivo", ["12D1"] = "Huawei", ["22B8"] = "Motorola", ["0FCE"] = "Sony",
        ["1004"] = "LG", ["19D2"] = "ZTE", ["2A45"] = "Meizu",
    };

    private int _tick;
    private IReadOnlyList<PortDevice> _last = [];

    /// <summary>Re-enumerates every 3 seconds (device changes are rare; enumeration takes a few ms).</summary>
    public IReadOnlyList<PortDevice> Read()
    {
        if (_tick++ % 3 == 0)
        {
            try { _last = Enumerate(); }
            catch { _last = []; }
        }
        return _last;
    }

    private sealed class Group
    {
        public readonly List<(string Class, string Service, string Name, string Product, string Vid)> Nodes = new();
    }

    private static List<PortDevice> Enumerate()
    {
        var groups = new Dictionary<Guid, Group>();
        var set = SetupDiGetClassDevsW(IntPtr.Zero, "USB", IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return [];
        try
        {
            var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            var buffer = new byte[1024];
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                var container = GetGuidProperty(set, ref data, DEVPKEY_Device_ContainerId, buffer);
                if (container is null || container == LocalMachineContainer) continue;

                string service = GetRegistryString(set, ref data, SPDRP_SERVICE, buffer);
                if (service.StartsWith("usbhub", StringComparison.OrdinalIgnoreCase)) continue;

                string cls = GetRegistryString(set, ref data, SPDRP_CLASS, buffer);
                string name = GetRegistryString(set, ref data, SPDRP_FRIENDLYNAME, buffer);
                if (name.Length == 0) name = GetRegistryString(set, ref data, SPDRP_DEVICEDESC, buffer);
                string product = GetStringProperty(set, ref data, DEVPKEY_Device_BusReportedDeviceDesc, buffer);
                string hardwareIds = GetRegistryString(set, ref data, SPDRP_HARDWAREID, buffer);
                int vidAt = hardwareIds.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
                string vid = vidAt >= 0 && vidAt + 8 <= hardwareIds.Length ? hardwareIds.Substring(vidAt + 4, 4) : "";

                if (!groups.TryGetValue(container.Value, out var g)) groups[container.Value] = g = new Group();
                g.Nodes.Add((cls, service, name, product, vid));
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }

        var result = new List<PortDevice>();
        foreach (var (id, g) in groups)
        {
            bool hasHid = g.Nodes.Any(n => n.Class.Equals("HIDClass", StringComparison.OrdinalIgnoreCase));
            bool inputOnly = hasHid && g.Nodes.All(n =>
                n.Class is "HIDClass" or "Keyboard" or "Mouse" ||
                (n.Class == "USB" && n.Service.Equals("usbccgp", StringComparison.OrdinalIgnoreCase)));
            if (inputOnly) continue;

            string all = string.Join(" ", g.Nodes.Select(n => $"{n.Class} {n.Name} {n.Product}")).ToLowerInvariant();
            string? maker = g.Nodes.Select(n => PhoneVendors.GetValueOrDefault(n.Vid)).FirstOrDefault(m => m is not null);
            bool storage = g.Nodes.Any(n => n.Service.Equals("USBSTOR", StringComparison.OrdinalIgnoreCase) || n.Service.Equals("UASPStor", StringComparison.OrdinalIgnoreCase));
            var kind =
                g.Nodes.Any(n => n.Class is "WPD" or "AndroidUsbDeviceClass") || PhoneHints.Any(all.Contains) ? PortDeviceKind.Phone :
                storage ? PortDeviceKind.Storage :
                maker is not null ? PortDeviceKind.Phone : // e.g. a Samsung SSD is caught by "storage" above first
                PortDeviceKind.Other;

            // Best name first: the one File Explorer shows for phones and cameras (the WPD node, e.g. "Apple iPhone",
            // "Pixel 8"), then the product string the device reports, then driver names. Short all-caps strings like
            // "PTP" or "MTP" are the names of a device's internal interfaces, not of the device, so they're skipped.
            string display = g.Nodes.Where(n => n.Class == "WPD").Select(n => n.Name).FirstOrDefault(n => n.Length > 0 && !IsGeneric(n))
                ?? g.Nodes.Select(n => n.Product).FirstOrDefault(p => p.Length > 0 && !IsGeneric(p))
                ?? g.Nodes.Select(n => n.Name).FirstOrDefault(n => n.Length > 0 && !IsGeneric(n))
                ?? (kind == PortDeviceKind.Phone ? (maker is not null ? maker + " phone" : "Phone") : null)
                ?? g.Nodes.Select(n => n.Name).FirstOrDefault(n => n.Length > 0)
                ?? "USB device";

            result.Add(new PortDevice(id.ToString("D"), display.Trim(), kind));
        }
        return result.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool IsGeneric(string name) =>
        (name.Length <= 4 && name.All(c => char.IsUpper(c) || char.IsDigit(c))) ||   // "PTP", "MTP", "HID"…
        name.Contains("Composite", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("MTP USB Device", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("USB Input Device", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("USB Mass Storage Device", StringComparison.OrdinalIgnoreCase) ||
        // Names of a phone's internal interfaces rather than of the phone: USB tethering, debugging, serial.
        name.Contains("NDIS", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Internet Sharing", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Ethernet", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("ADB Interface", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Gadget Serial", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Android", StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ SetupAPI

    private const uint DIGCF_PRESENT = 0x2;
    private const uint DIGCF_ALLCLASSES = 0x4;
    private const uint SPDRP_DEVICEDESC = 0x0;
    private const uint SPDRP_HARDWAREID = 0x1;
    private const uint SPDRP_SERVICE = 0x4;
    private const uint SPDRP_CLASS = 0x7;
    private const uint SPDRP_FRIENDLYNAME = 0xC;

    private static readonly DEVPROPKEY DEVPKEY_Device_ContainerId = new(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
    private static readonly DEVPROPKEY DEVPKEY_Device_BusReportedDeviceDesc = new(new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), 4);

    private static string GetRegistryString(IntPtr set, ref SP_DEVINFO_DATA data, uint property, byte[] buffer)
    {
        if (!SetupDiGetDeviceRegistryPropertyW(set, ref data, property, out _, buffer, (uint)buffer.Length, out var used)) return "";
        return Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(used, (uint)buffer.Length)).TrimEnd('\0');
    }

    private static string GetStringProperty(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key, byte[] buffer)
    {
        if (!SetupDiGetDevicePropertyW(set, ref data, ref key, out _, buffer, (uint)buffer.Length, out var used, 0)) return "";
        return Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(used, (uint)buffer.Length)).TrimEnd('\0');
    }

    private static Guid? GetGuidProperty(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key, byte[] buffer)
    {
        if (!SetupDiGetDevicePropertyW(set, ref data, ref key, out _, buffer, (uint)buffer.Length, out var used, 0) || used < 16) return null;
        return new Guid(buffer.AsSpan(0, 16));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, uint property,
        out uint regType, byte[] buffer, uint bufferSize, out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key,
        out uint propertyType, byte[] buffer, uint bufferSize, out uint requiredSize, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
}
