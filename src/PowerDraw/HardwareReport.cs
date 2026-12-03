using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using PowerDraw.Model;
using PowerDraw.Sensors;
using PowerDraw.ViewModels;

namespace PowerDraw;

/// <summary>
/// A plain-text report of what PowerDraw can and can't read on this laptop, for testers to send to the developer.
/// Holds hardware names, the Windows interfaces available and the current readings: no user name, PC name or
/// serial numbers. Only lists what exists; nothing is sent to any device or driver.
/// </summary>
internal static class HardwareReport
{
    private const int MaxReports = 5;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Builds and saves a report (slow-ish: WMI queries, so call it off the UI thread). Returns its path, or null.</summary>
    public static string? Save(SensorStatus? status, PowerSnapshot? latest, bool cpuEstimateConfident)
    {
        string text = Build(status, latest, cpuEstimateConfident);
        try
        {
            Directory.CreateDirectory(CrashLog.FolderPath);
            string path = Path.Combine(CrashLog.FolderPath, $"hardware-report-{DateTime.Now:yyyy-MM-dd-HHmmss}.txt");
            File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)); // BOM: older Notepads guess right
            foreach (var old in new DirectoryInfo(CrashLog.FolderPath).GetFiles("hardware-report-*.txt")
                         .OrderByDescending(f => f.LastWriteTimeUtc).Skip(MaxReports))
            {
                try { old.Delete(); } catch { }
            }
            return path;
        }
        catch
        {
            return null;
        }
    }

    public static string Build(SensorStatus? st, PowerSnapshot? s, bool cpuEstimateConfident)
    {
        var sb = new StringBuilder();
        void Line(string label, string value) => sb.AppendLine($"  {label,-14}{value}");
        void Section(string title) { sb.AppendLine(); sb.AppendLine(title); }

        var version = typeof(HardwareReport).Assembly.GetName().Version;
        const string bios = "HARDWARE\\DESCRIPTION\\System\\BIOS";
        sb.AppendLine("PowerDraw hardware report");
        sb.AppendLine("=========================");
        Line("Created", DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm zzz", Inv));
        Line("App", $"PowerDraw {version?.ToString(3)} ({RuntimeInformation.ProcessArchitecture})");
        Line("Windows", CrashLog.WindowsVersion());
        Line("Laptop", CrashLog.LaptopModel());
        Line("BIOS", $"{CrashLog.ReadHklm(bios, "BIOSVendor")} {CrashLog.ReadHklm(bios, "BIOSVersion")} {CrashLog.ReadHklm(bios, "BIOSReleaseDate")}".Trim());
        Line("CPU", $"{CrashLog.ReadHklm("HARDWARE\\DESCRIPTION\\System\\CentralProcessor\\0", "ProcessorNameString").Trim()} ({Environment.ProcessorCount} threads)");
        if (st?.Simulated is { } sim) Line("Simulated", $"POWERDRAW_SIMULATE={sim} (sensors hidden for testing)");

        Section("WHAT POWERDRAW CAN READ HERE");
        if (st is null)
        {
            sb.AppendLine("  (sensors hadn't started yet; try again in a few seconds)");
        }
        else
        {
            Line("CPU power", st.CpuPowerReported ? "Measured (Windows Energy Meter counters)"
                : st.CpuLoadReported ? "Estimated: this CPU doesn't report its power, so it's learned on battery from CPU load and clock ("
                    + (cpuEstimateConfident ? "learned" : "still learning") + ")"
                : "Not available: no power counters and no CPU load");
            Line("GPU power", st.GpuName is { } gpu ? $"Measured ({gpu}, through {st.GpuSource})"
                : "Not available: no supported graphics card found (NVIDIA and AMD Radeon are supported)");
            Line("Battery", st.HasBattery ? "Measured (Windows battery API)" : "No battery found");
            Line("Screen", st.HasScreen ? "Brightness read; watts estimated" : "Not available (no built-in display with brightness control)");
            Line("Fans", st.FanCount > 0 ? $"Speeds read: ASUS, {st.FanCount} fan(s); watts estimated" : "Not available: fan speeds are only read on ASUS laptops so far");
            Line("USB ports", "Devices listed by Windows; watts estimated");
            Line(st.HasBattery ? "Charger" : "Power supply", st.PsuModel is { } psu
                ? $"Measured output ({psu}); power from the wall estimated"
                : st.HasBattery ? "Estimated on AC (Windows can't read charger watts)" : "Estimated: no smart power supply found");
        }

        Section("GRAPHICS ADAPTERS");
        var adapters = st?.DisplayAdapters ?? HardwareInfo.DisplayAdapters();
        if (adapters.Count == 0) sb.AppendLine("  none found");
        foreach (var a in adapters)
            sb.AppendLine($"  {a.Name}  [{a.Vendor} {a.VendorId}:{a.DeviceId}{(a.DriverVersion is { } d ? ", driver " + d : "")}]");

        Section("WINDOWS POWER COUNTERS");
        foreach (var counterSet in new[] { "Energy Meter", "Power Meter" })
        {
            var instances = HardwareInfo.CounterInstances(counterSet);
            Line(counterSet, instances.Count > 0 ? string.Join(", ", instances) : "none");
        }

        Section("GPU MONITORING LIBRARIES INSTALLED");
        var libs = HardwareInfo.GpuLibraries();
        sb.AppendLine(libs.Count > 0 ? "  " + string.Join(", ", libs) : "  none");

        if (File.Exists(Path.Combine(Environment.SystemDirectory, "atiadlxx.dll")))
        {
            Section("AMD DRIVER SENSORS (ADL)");
            AppendAmd(sb);
        }

        Section("SMART POWER SUPPLY (USB)");
        try
        {
            var found = HidDevice.Enumerate()
                .Where(d => d.Vid is CorsairPsu.VendorId or NzxtPsu.VendorId)
                .Select(d => (d.Vid, d.Pid)).Distinct().ToList();
            var psus = found.Where(d => d.Vid == CorsairPsu.VendorId && CorsairPsu.Models.ContainsKey(d.Pid) ||
                                        d.Vid == NzxtPsu.VendorId && NzxtPsu.Models.ContainsKey(d.Pid)).ToList();
            sb.AppendLine(psus.Count > 0
                ? "  " + string.Join(", ", psus.Select(d => (d.Vid == CorsairPsu.VendorId ? CorsairPsu.Models[d.Pid].Name : NzxtPsu.Models[d.Pid].Name) + $" [{d.Vid:X4}:{d.Pid:X4}]"))
                : "  none found");
            // Other Corsair/NZXT USB devices: may be a PSU model PowerDraw doesn't know yet.
            var others = found.Except(psus).Select(d => $"{d.Vid:X4}:{d.Pid:X4}").ToList();
            if (others.Count > 0) sb.AppendLine("  other Corsair/NZXT USB devices: " + string.Join(", ", others));
        }
        catch
        {
            sb.AppendLine("  couldn't list USB devices");
        }

        Section("FAN INTERFACES");
        Line("ASUS ATKACPI", st is { FanCount: > 0 } ? $"found, {st.FanCount} fan(s)" : "not found");
        var acpiFans = HardwareInfo.AcpiFans();
        Line("ACPI fans", acpiFans.Count > 0 ? string.Join("; ", acpiFans) : "none");
        var classes = HardwareInfo.VendorWmiClasses();
        Line("Maker WMI", classes.Count > 0 ? string.Join(", ", classes) : "none");

        Section("CURRENT READINGS");
        if (s is null)
        {
            sb.AppendLine("  (none yet)");
        }
        else
        {
            static string W(double? w) => w is { } v ? v.ToString("0.0", Inv) + " W" : "—";
            Line("Power mode", MainViewModel.ModeText(s.Mode) + (s.ChargerAdequate == false ? " (Windows says the charger is too weak)" : ""));
            Line("System", $"{W(s.SystemW)} ({(s.SystemMeasured ? "measured" : "estimated")})");
            if (s.OnAc) Line(s.Battery is null ? "Power supply" : "Charger",
                $"{W(s.ChargerW)} of {s.ChargerRatingW:0} W rating ({(s.Psu?.OutputW is not null ? "measured" : "estimated")})");
            if (s.Cpu is { } c)
                Line("CPU", $"{W(c.PackageW)}{(c.PowerEstimated ? " est." : "")}, load {c.UtilizationPct?.ToString("0", Inv) ?? "—"} %, " +
                            $"clock {(c.EffectiveMHz is { } mhz ? (mhz / 1000).ToString("0.00", Inv) + " GHz" : "—")}");
            if (s.Gpu is { } g)
                Line("GPU", g.Awake
                    ? $"{W(g.PowerW)}, {g.TemperatureC?.ToString("0", Inv) ?? "—"} °C, load {g.UtilizationPct?.ToString("0", Inv) ?? "—"} %, limit {W(g.LimitW)}"
                    : "asleep");
            if (s.Battery is { } b)
                Line("Battery", $"{b.Percent?.ToString("0", Inv) ?? "—"} %, {W(b.RateW)}, {b.RemainingWh?.ToString("0.0", Inv) ?? "—"} / " +
                                $"{b.FullWh?.ToString("0.0", Inv) ?? "—"} Wh (design {b.DesignWh?.ToString("0.0", Inv) ?? "—"} Wh), {b.VoltageV?.ToString("0.00", Inv) ?? "—"} V, {b.Status}");
            Line("Platform", $"{W(s.PlatformW)} (screen {W(s.Screen?.Watts)}, fans {W(s.Fans?.Watts)}, other {W(s.OtherW)})");
            if (s.Screen is { } sc) Line("Screen", $"{sc.BrightnessPct:0} % brightness, {sc.RefreshHz?.ToString("0", Inv) ?? "—"} Hz");
            if (s.Fans is { } f) Line("Fans", string.Join(", ", f.Fans.Select(x => $"{x.Name} {x.Rpm} RPM")));
            if (s.Ports is { } p) Line("USB ports", $"{W(p.Watts)} ({p.Devices.Count} device(s), {p.Source})");
            if (s.Psu is { } psu)
                Line("PSU", $"{psu.Model}: output {W(psu.OutputW)} (measured), from wall {W(psu.InputW)} (est.), " +
                            $"{psu.InputVolts?.ToString("0", Inv) ?? "—"} V in, {psu.TemperatureC?.ToString("0", Inv) ?? "—"} °C, fan {psu.FanRpm?.ToString("0", Inv) ?? "—"} RPM; " +
                            string.Join(", ", psu.Rails.Select(r => $"{r.Name} {r.Volts?.ToString("0.00", Inv) ?? "—"} V {W(r.Watts)}")));
            Line("Calibration", $"{s.CalibrationSamples} sample(s) learned from a measured total (battery or PSU)");
        }

        sb.AppendLine();
        sb.AppendLine("No user name, PC name or serial numbers are included.");
        return sb.ToString();
    }

    private static readonly Dictionary<int, string> AmdSensorNames = new()
    {
        [AmdGpuSensor.ClkGfx] = "GPU clock (MHz)", [AmdGpuSensor.ClkMem] = "memory clock (MHz)", [3] = "SoC clock (MHz)",
        [AmdGpuSensor.TempEdge] = "edge temp (C)", [9] = "memory temp (C)", [AmdGpuSensor.FanRpm] = "fan (RPM)", [15] = "fan (%)",
        [16] = "SoC voltage (mV)", [AmdGpuSensor.SocPower] = "SoC power (W)", [18] = "SoC current", [AmdGpuSensor.ActivityGfx] = "GPU load (%)",
        [20] = "memory load (%)", [21] = "GPU voltage (mV)", [AmdGpuSensor.AsicPower] = "chip power (W)", [AmdGpuSensor.TempHotspot] = "hotspot temp (C)",
        [28] = "GFX temp (C)", [29] = "SoC temp (C)", [AmdGpuSensor.GfxPower] = "GFX power (W)", [AmdGpuSensor.TempCpu] = "CPU temp (C)",
        [AmdGpuSensor.CpuPower] = "CPU power (W)", [AmdGpuSensor.ClkCpu] = "CPU clock (MHz)", [38] = "SmartShift CPU", [39] = "SmartShift GPU",
        [46] = "APU power (W)", [47] = "total power limit (W)", [48] = "APU power limit (W)", [49] = "dGPU power limit (W)",
        [AmdGpuSensor.BoardPower] = "board power (W)",
    };

    /// <summary>Every sensor AMD's driver reports, per adapter: tells us what Radeon cards and Ryzen chips offer.</summary>
    private static void AppendAmd(StringBuilder sb)
    {
        try
        {
            using var amd = new AmdGpuSensor();
            if (amd.Adapters.Count == 0)
            {
                sb.AppendLine("  library installed, but it found no AMD adapters");
                return;
            }
            foreach (var a in amd.Adapters)
            {
                sb.AppendLine($"  {a.Name}  [{a.PciTag}, {(a.IsBuiltIn ? "built-in" : "separate card")}]");
                var (state, _) = DevicePowerState.GetDisplayAdapterState(a.PciTag);
                if (!a.IsBuiltIn && state is DevicePowerState.State.D3 or DevicePowerState.State.D2 or DevicePowerState.State.D1)
                {
                    sb.AppendLine("    asleep: not queried, so it isn't woken up. Run a game, then create the report again.");
                    continue;
                }
                var sensors = amd.Query(a.Index);
                if (sensors is null)
                {
                    sb.AppendLine("    couldn't read its sensors");
                    continue;
                }
                sb.AppendLine("    " + (sensors.Count == 0 ? "no sensors reported" :
                    string.Join(", ", sensors.OrderBy(kv => kv.Key).Select(kv =>
                        $"{(AmdSensorNames.TryGetValue(kv.Key, out var n) ? n : "sensor " + kv.Key)} = {kv.Value}"))));
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("  error reading ADL: " + ex.GetType().Name);
        }
    }
}
