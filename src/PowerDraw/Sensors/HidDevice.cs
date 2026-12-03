using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PowerDraw.Sensors;

/// <summary>
/// Minimal USB HID access through Windows' own HID driver (no extra drivers, no admin for vendor-defined devices
/// such as power supplies). Used to talk to smart PSUs: write one request report, wait for the matching reply.
/// Every wait has a timeout, so a device that never answers can't hang the sensor loop.
/// </summary>
internal sealed class HidDevice : IDisposable
{
    private readonly SafeFileHandle _handle;
    private readonly FileStream _stream;
    private readonly int _inputLength, _outputLength;

    public ushort VendorId { get; }
    public ushort ProductId { get; }

    private HidDevice(SafeFileHandle handle, ushort vid, ushort pid, int inputLength, int outputLength)
    {
        _handle = handle;
        VendorId = vid;
        ProductId = pid;
        _inputLength = inputLength;
        _outputLength = outputLength;
        _stream = new FileStream(handle, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);
    }

    /// <summary>Present HID interfaces: device path, vendor ID and product ID.</summary>
    public static List<(string Path, ushort Vid, ushort Pid)> Enumerate()
    {
        var list = new List<(string, ushort, ushort)>();
        HidD_GetHidGuid(out var hidGuid);
        var set = SetupDiGetClassDevsW(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return list;
        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            IntPtr detail = Marshal.AllocHGlobal(2048);
            try
            {
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref data); i++)
                {
                    // SP_DEVICE_INTERFACE_DETAIL_DATA_W: DWORD cbSize, then the path. cbSize is 8 on 64-bit, 6 on 32-bit.
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref data, detail, 2048, out _, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringUni(detail + 4) ?? "";
                    if (TryParseIds(path, out ushort vid, out ushort pid)) list.Add((path, vid, pid));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(detail);
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
        return list;
    }

    public static HidDevice? Open(string path, ushort vid, ushort pid)
    {
        var handle = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero,
            OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }
        if (!HidD_GetPreparsedData(handle, out var preparsed))
        {
            handle.Dispose();
            return null;
        }
        try
        {
            if (HidP_GetCaps(preparsed, out var caps) != HIDP_STATUS_SUCCESS || caps.InputReportByteLength < 2 || caps.OutputReportByteLength < 2)
            {
                handle.Dispose();
                return null;
            }
            return new HidDevice(handle, vid, pid, caps.InputReportByteLength, caps.OutputReportByteLength);
        }
        finally
        {
            HidD_FreePreparsedData(preparsed);
        }
    }

    /// <summary>
    /// Sends <paramref name="request"/> (without a report ID: report 0 is added) and returns the first reply
    /// <paramref name="isReply"/> accepts, without its report ID; null on timeout. Replies meant for another program
    /// talking to the same device (e.g. the maker's own app) are skipped by <paramref name="isReply"/>.
    /// </summary>
    public byte[]? Exchange(ReadOnlySpan<byte> request, Func<byte[], bool> isReply, int timeoutMs = 250)
    {
        HidD_FlushQueue(_handle); // drop stale replies left over from earlier requests

        var output = new byte[_outputLength];
        request[..Math.Min(request.Length, _outputLength - 1)].CopyTo(output.AsSpan(1));
        _stream.Write(output, 0, output.Length);

        var deadline = Environment.TickCount64 + timeoutMs;
        var input = new byte[_inputLength];
        while (true)
        {
            long left = deadline - Environment.TickCount64;
            if (left <= 0) return null;
            int read;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(left));
                read = _stream.ReadAsync(input, 0, input.Length, cts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            if (read < 2) continue;
            var reply = input.AsSpan(1, read - 1).ToArray();
            if (isReply(reply)) return reply;
        }
    }

    public void Dispose()
    {
        _stream.Dispose();
        _handle.Dispose();
    }

    private static bool TryParseIds(string path, out ushort vid, out ushort pid)
    {
        vid = pid = 0;
        int v = path.IndexOf("vid_", StringComparison.OrdinalIgnoreCase);
        int p = path.IndexOf("pid_", StringComparison.OrdinalIgnoreCase);
        return v >= 0 && p >= 0 && v + 8 <= path.Length && p + 8 <= path.Length &&
               ushort.TryParse(path.AsSpan(v + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out vid) &&
               ushort.TryParse(path.AsSpan(p + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out pid);
    }

    // ------------------------------------------------------------------ Win32

    private const uint DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
    private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
    private const int HIDP_STATUS_SUCCESS = 0x00110000;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
            NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
            NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr preparsed);
    [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr preparsed);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr preparsed, out HIDP_CAPS caps);
    [DllImport("hid.dll")] private static extern bool HidD_FlushQueue(SafeFileHandle device);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid interfaceGuid, uint index, ref SP_DEVICE_INTERFACE_DATA data);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail,
        int detailSize, out int requiredSize, IntPtr devInfo);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
}
