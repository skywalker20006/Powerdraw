using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PowerDraw.Sensors;

/// <summary>Fan speeds in RPM, one entry per fan the laptop reports.</summary>
internal sealed record FanRaw(IReadOnlyList<(string Name, int Rpm)> Fans);

/// <summary>
/// Fan speeds on ASUS laptops, read through the ASUS ATKACPI device (the same interface G-Helper and
/// Armoury Crate use). Works without admin rights.
///
/// Only the read-only DSTS ("get device status") call is ever sent: this class never changes fan curves,
/// performance modes or anything else. On non-ASUS laptops the device doesn't exist and <see cref="Available"/> is false.
/// </summary>
internal sealed class AsusFanSensor : IDisposable
{
    private const uint IoctlAtkAcpi = 0x0022240C;
    private const uint MethodDsts = 0x53545344; // 'DSTS'
    private const int PresentFlag = 0x00010000;

    private static readonly (string Name, uint DeviceId)[] KnownFans =
    [
        ("CPU fan", 0x00110013),
        ("GPU fan", 0x00110014),
        ("Mid fan", 0x00110031),
    ];

    private readonly SafeFileHandle? _handle;
    private readonly List<(string Name, uint DeviceId)> _fans = new();

    public bool Available => _fans.Count > 0;

    public int Count => _fans.Count;

    public AsusFanSensor()
    {
        var handle = CreateFileW(@"\\.\ATKACPI", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return;
        }
        _handle = handle;

        foreach (var fan in KnownFans)
            if (Dsts(fan.DeviceId) is int v && (v & PresentFlag) != 0)
                _fans.Add(fan);
    }

    public FanRaw? Read()
    {
        if (!Available) return null;
        var list = new List<(string, int)>(_fans.Count);
        foreach (var fan in _fans)
        {
            if (Dsts(fan.DeviceId) is not int v || (v & PresentFlag) == 0) return null;
            list.Add((fan.Name, (v & 0xFFFF) * 100)); // the firmware reports hundreds of RPM
        }
        return new FanRaw(list);
    }

    private unsafe int? Dsts(uint deviceId)
    {
        if (_handle is null || _handle.IsInvalid) return null;
        uint* input = stackalloc uint[4];
        input[0] = MethodDsts;
        input[1] = 8;          // argument bytes
        input[2] = deviceId;
        input[3] = 0;
        int* output = stackalloc int[4];
        if (!DeviceIoControl(_handle, IoctlAtkAcpi, input, 16, output, 16, out _, IntPtr.Zero)) return null;
        return output[0];
    }

    public void Dispose() => _handle?.Dispose();

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool DeviceIoControl(SafeFileHandle device, uint code, void* inBuffer, int inSize,
        void* outBuffer, int outSize, out int returned, IntPtr overlapped);
}
