using System.Runtime.InteropServices;

namespace PowerDraw.Sensors;

/// <summary>
/// Minimal wrapper over the Windows Performance Data Helper (the same API behind Get-Counter / perfmon).
/// Counters that don't exist on a machine are simply skipped.
/// </summary>
internal sealed class PdhQuery : IDisposable
{
    private IntPtr _query;
    private readonly Dictionary<string, IntPtr> _counters = new(StringComparer.OrdinalIgnoreCase);

    public PdhQuery()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0)
            _query = IntPtr.Zero;
    }

    /// <summary>Adds a counter by its English path. Returns false if the counter doesn't exist here.</summary>
    public bool TryAdd(string key, string englishPath)
    {
        if (_query == IntPtr.Zero) return false;
        if (PdhAddEnglishCounterW(_query, englishPath, IntPtr.Zero, out var counter) != 0) return false;
        _counters[key] = counter;
        return true;
    }

    public bool Has(string key) => _counters.ContainsKey(key);

    public bool Collect() => _query != IntPtr.Zero && PdhCollectQueryData(_query) == 0;

    public double? Get(string key)
    {
        if (!_counters.TryGetValue(key, out var counter)) return null;
        if (PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out _, out var value) != 0)
            return null;
        if (value.CStatus is not (0 or 1)) return null; // PDH_CSTATUS_VALID_DATA / NEW_DATA
        return double.IsFinite(value.DoubleValue) ? value.DoubleValue : null;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }
    }

    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint PDH_FMT_NOCAP100 = 0x00008000;

    [StructLayout(LayoutKind.Explicit)]
    private struct PDH_FMT_COUNTERVALUE
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double DoubleValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
