using Microsoft.Win32;
using PowerDraw.Model;

namespace PowerDraw.Sensors;

/// <summary>
/// CPU power from the Windows "Energy Meter" counters, which expose the processor's own
/// RAPL energy registers without needing a kernel driver or admin rights (Intel laptops, and
/// some AMD ones). Utilization and clock speed come from "Processor Information".
/// </summary>
internal sealed class CpuSensor : IDisposable
{
    private readonly PdhQuery _pdh = new();
    private readonly string _name;

    public bool HasPower { get; }

    public CpuSensor()
    {
        _name = ReadCpuName();

        // Energy Meter "Power" values are in milliwatts.
        HasPower = _pdh.TryAdd("pkg", @"\Energy Meter(RAPL_Package0_PKG)\Power");
        _pdh.TryAdd("cores", @"\Energy Meter(RAPL_Package0_PP0)\Power");
        _pdh.TryAdd("gfx", @"\Energy Meter(RAPL_Package0_PP1)\Power");
        _pdh.TryAdd("dram", @"\Energy Meter(RAPL_Package0_DRAM)\Power");

        _pdh.TryAdd("util", @"\Processor Information(_Total)\% Processor Utility");
        _pdh.TryAdd("perf", @"\Processor Information(_Total)\% Processor Performance");
        _pdh.TryAdd("freq", @"\Processor Information(_Total)\Processor Frequency");

        _pdh.Collect(); // rate counters need a first sample to diff against
    }

    public CpuReading Read()
    {
        _pdh.Collect();

        // Discard impossible values (e.g. a glitch when the energy counter wraps): no laptop CPU draws 400 W.
        static double? Watts(double? mw) => mw is > 0 and < 400_000 ? mw / 1000.0 : null;

        double? mhz = null;
        if (_pdh.Get("freq") is { } baseMhz && _pdh.Get("perf") is { } perf)
            mhz = baseMhz * perf / 100.0;

        double? util = _pdh.Get("util");
        if (util is not null) util = Math.Clamp(util.Value, 0, 100);

        return new CpuReading(
            _name,
            Watts(_pdh.Get("pkg")),
            Watts(_pdh.Get("cores")),
            Watts(_pdh.Get("gfx")),
            Watts(_pdh.Get("dram")),
            util,
            mhz);
    }

    private static string ReadCpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var name = key?.GetValue("ProcessorNameString") as string;
            if (!string.IsNullOrWhiteSpace(name))
                return name.Replace("(R)", "").Replace("(TM)", "").Replace("  ", " ").Trim();
        }
        catch { }
        return "CPU";
    }

    public void Dispose() => _pdh.Dispose();
}
