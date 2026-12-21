using System.Runtime.InteropServices;
using System.Text;
using PowerDraw.Model;

namespace PowerDraw.Sensors;

/// <summary>An AMD graphics adapter as ADL lists it (one entry per physical GPU).</summary>
internal sealed record AmdAdapter(int Index, string Name, string PciTag, bool IsBuiltIn);

/// <summary>
/// AMD Radeon GPU power, temperature, load and clocks through ADL (atiadlxx.dll, installed with AMD's graphics
/// driver). Plain C functions with fixed structures, the same interface LibreHardwareMonitor uses. Read-only:
/// only "get" calls are made.
///
/// Only a separate Radeon card is shown as the GPU. Built-in Radeon graphics (in Ryzen chips) are part of the CPU's
/// power, like Intel's. As with NVIDIA, the card's power state is checked first (through Plug and Play, which doesn't
/// wake it), and sampling backs off while it's idle so a hybrid-graphics laptop can power it down.
///
/// Sensor numbers and structure layouts are from AMD's ADL SDK (adl_defines.h, adl_structures.h).
/// </summary>
internal sealed unsafe class AmdGpuSensor : IDisposable
{
    private const int AdlOk = 0;
    private const int AdapterInfoSize = 1572;   // sizeof(AdapterInfo) on Windows
    private const int PmLogSize = 4 + 256 * 8;  // sizeof(ADLPMLogDataOutput): int size + 256 × {int supported, int value}
    private const int PmLogBufferSize = 16384;  // generous, in case a driver writes more than the SDK's struct

    // ADL_PMLOG_* sensor numbers (identical in AMD's header and LibreHardwareMonitor).
    public const int ClkGfx = 1, ClkMem = 2, TempEdge = 8, FanRpm = 14, SocPower = 17, ActivityGfx = 19, AsicPower = 23,
        TempHotspot = 27, GfxPower = 30, TempCpu = 32, CpuPower = 33, ClkCpu = 34, BoardPower = 73;

    private const int IdleSamplesBeforeBackoff = 5;
    private const int AwakeSamplesBeforeReading = 3; // see NvidiaGpuSensor: don't extend brief wakes
    private static readonly TimeSpan BackoffDuration = TimeSpan.FromSeconds(20);

    private IntPtr _lib, _context;
    private IntPtr _pmlog;
    private int _idleSamples;
    private int _awakeSamples;
    private DateTime _backoffUntil = DateTime.MinValue;
    private GpuReading? _last;

    private delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr*, int> _create;
    private delegate* unmanaged[Cdecl]<IntPtr, int> _destroy;
    private delegate* unmanaged[Cdecl]<IntPtr, int*, int> _numberOfAdapters;
    private delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int> _adapterInfo;
    private delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr, int> _queryPmLog;

    /// <summary>Every physical AMD adapter found (built-in and separate).</summary>
    public IReadOnlyList<AmdAdapter> Adapters { get; } = [];

    /// <summary>The separate Radeon card shown as the GPU, or null.</summary>
    public AmdAdapter? Card { get; }

    /// <summary>True if AMD's driver library is installed and found a separate Radeon card.</summary>
    public bool Available => Card is not null;

    public AmdGpuSensor()
    {
        try
        {
            if (!Load()) return;
            Adapters = ListAdapters();
            Card = Adapters.FirstOrDefault(a => !a.IsBuiltIn);
            _pmlog = Marshal.AllocHGlobal(PmLogBufferSize);
        }
        catch
        {
            Close();
        }
    }

    public GpuReading? Read(bool dontWake)
    {
        if (Card is not { } card) return null;

        var (state, _) = DevicePowerState.GetDisplayAdapterState(card.PciTag);
        bool asleep = state is DevicePowerState.State.D3 or DevicePowerState.State.D2 or DevicePowerState.State.D1;
        if (dontWake && asleep)
        {
            _idleSamples = 0;
            _awakeSamples = 0;
            _backoffUntil = DateTime.MinValue;
            return _last = new GpuReading(card.Name, false, 0, null, null, null, 0, null, null, "Asleep · powered off");
        }

        if (dontWake && DateTime.UtcNow < _backoffUntil)
        {
            var l = _last;
            return new GpuReading(card.Name, true, l?.PowerW, null, null, l?.TemperatureC, 0, null, null, "Idle · letting it sleep");
        }

        if (dontWake && ++_awakeSamples < AwakeSamplesBeforeReading)
        {
            var l = _last;
            return new GpuReading(card.Name, true, l?.PowerW, null, null, l?.TemperatureC, 0, null, null, "Waking up");
        }

        var s = Query(card.Index);
        if (s is null) return new GpuReading(card.Name, !asleep, null, null, null, null, null, null, null, "No data");

        // Total board power where the driver reports it (newer drivers), otherwise the GPU chip's own power.
        double? power = Value(s, BoardPower) is { } board and > 0 ? board : Value(s, AsicPower);
        if (power is < 0 or > 500) power = _last?.PowerW; // implausible for a laptop GPU: keep the last good value
        double? util = Value(s, ActivityGfx);

        _last = new GpuReading(card.Name, true, power, null, null,
            Value(s, TempEdge) ?? Value(s, TempHotspot), util, Value(s, ClkGfx), Value(s, ClkMem), "Active");

        if (dontWake && util is 0.0)
        {
            if (++_idleSamples >= IdleSamplesBeforeBackoff)
            {
                _idleSamples = 0;
                _backoffUntil = DateTime.UtcNow + BackoffDuration;
            }
        }
        else
        {
            _idleSamples = 0;
        }
        return _last;
    }

    /// <summary>
    /// Every sensor ADL reports as supported for an adapter, by ADL_PMLOG number: for the hardware report.
    /// Null if it couldn't be read. Callers must not query a sleeping separate card (it would wake it).
    /// </summary>
    public IReadOnlyDictionary<int, int>? Query(int adapterIndex)
    {
        if (_context == IntPtr.Zero || _pmlog == IntPtr.Zero) return null;
        new Span<byte>((void*)_pmlog, PmLogBufferSize).Clear();
        *(int*)_pmlog = PmLogSize;
        if (_queryPmLog(_context, adapterIndex, _pmlog) != AdlOk) return null;

        var result = new Dictionary<int, int>();
        for (int i = 0; i < 256; i++)
        {
            int* entry = (int*)(_pmlog + 4 + i * 8);
            if (entry[0] != 0) result[i] = entry[1];
        }
        return result;
    }

    private static double? Value(IReadOnlyDictionary<int, int> s, int sensor) => s.TryGetValue(sensor, out int v) ? v : null;

    private bool Load()
    {
        if (!NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, "atiadlxx.dll"), out _lib)) return false;
        _create = (delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr*, int>)NativeLibrary.GetExport(_lib, "ADL2_Main_Control_Create");
        _destroy = (delegate* unmanaged[Cdecl]<IntPtr, int>)NativeLibrary.GetExport(_lib, "ADL2_Main_Control_Destroy");
        _numberOfAdapters = (delegate* unmanaged[Cdecl]<IntPtr, int*, int>)NativeLibrary.GetExport(_lib, "ADL2_Adapter_NumberOfAdapters_Get");
        _adapterInfo = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int>)NativeLibrary.GetExport(_lib, "ADL2_Adapter_AdapterInfo_Get");
        _queryPmLog = (delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr, int>)NativeLibrary.GetExport(_lib, "ADL2_New_QueryPMLogData_Get");

        IntPtr context;
        // 1 = enumerate only adapters that are connected.
        if (_create((IntPtr)(delegate* unmanaged[Cdecl]<int, IntPtr>)&Alloc, 1, &context) != AdlOk || context == IntPtr.Zero)
        {
            Close();
            return false;
        }
        _context = context;
        return true;
    }

    /// <summary>ADL allocates some of its results through this; Marshal.AllocHGlobal, as the SDK samples do.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static IntPtr Alloc(int size) => Marshal.AllocHGlobal(size);

    /// <summary>Physical AMD adapters. ADL lists one entry per display output, so entries are merged by PCI location.</summary>
    private List<AmdAdapter> ListAdapters()
    {
        var list = new List<AmdAdapter>();
        int count = 0;
        if (_numberOfAdapters(_context, &count) != AdlOk || count <= 0 || count > 250) return list;

        IntPtr buffer = Marshal.AllocHGlobal(count * AdapterInfoSize);
        try
        {
            new Span<byte>((void*)buffer, count * AdapterInfoSize).Clear();
            if (_adapterInfo(_context, buffer, count * AdapterInfoSize) != AdlOk) return list;

            var seen = new HashSet<(int, int, int)>();
            for (int i = 0; i < count; i++)
            {
                byte* a = (byte*)buffer + i * AdapterInfoSize;
                int index = *(int*)(a + 4);
                int bus = *(int*)(a + 264), device = *(int*)(a + 268), function = *(int*)(a + 272);
                string udid = Ansi(a + 8), name = Ansi(a + 280), pnp = Ansi(a + 1312);

                string ids = (pnp + " " + udid).ToUpperInvariant();
                int dev = ids.IndexOf("DEV_", StringComparison.Ordinal);
                if (!ids.Contains("VEN_1002") || dev < 0 || dev + 8 > ids.Length) continue;
                if (!seen.Add((bus, device, function))) continue;

                string tag = "VEN_1002&" + ids.Substring(dev, 8);
                var shown = new DisplayAdapter(name, "1002", ids.Substring(dev + 4, 4), null);
                list.Add(new AmdAdapter(index, name.Length > 0 ? name : "AMD Radeon", tag, shown.IsBuiltIn));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return list;
    }

    private static string Ansi(byte* p)
    {
        int n = 0;
        while (n < 256 && p[n] != 0) n++;
        return Encoding.Latin1.GetString(p, n).Trim();
    }

    private void Close()
    {
        if (_context != IntPtr.Zero && _destroy != null) _destroy(_context);
        _context = IntPtr.Zero;
        if (_lib != IntPtr.Zero) NativeLibrary.Free(_lib);
        _lib = IntPtr.Zero;
    }

    public void Dispose()
    {
        Close();
        if (_pmlog != IntPtr.Zero) Marshal.FreeHGlobal(_pmlog);
        _pmlog = IntPtr.Zero;
    }
}
