using System.Collections.ObjectModel;
using System.Globalization;
using PowerDraw.Model;
using PowerDraw.Rendering;

namespace PowerDraw.ViewModels;

public sealed class MainViewModel
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public StatCard Source { get; } = new("POWER SOURCE", Palette.Charger,
        "Mode", "Charger rating", "Charger output", "Headroom", "Charger load", "Total system draw");

    public StatCard Battery { get; } = new("BATTERY", Palette.BatteryCharge,
        "Charge", "Energy", "Design capacity", "Health", "Flow", "Voltage", "Time left");

    public StatCard Cpu { get; } = new("CPU", Palette.Cpu,
        "Package power", "Cores", "Integrated graphics", "Uncore / other", "Utilization", "Effective clock");

    public StatCard Gpu { get; } = new("GPU", Palette.Gpu,
        "Board power", "Power limit (now)", "Power limit (max)", "Load", "Temperature", "Core clock", "Memory clock", "State");

    public StatCard Platform { get; } = new("PLATFORM", Palette.Platform,
        "Total", "Screen", "Brightness", "Refresh rate", "Fans", "Fan speeds", "Everything else", "Source", "Calibration");

    public StatCard Ports { get; } = new("USB PORTS", Palette.Ports,
        "Output", "Devices", "Source");

    /// <summary>Only shown on a desktop with a smart power supply (Corsair HXi/RMi, NZXT E-series).</summary>
    public StatCard Psu { get; } = new("POWER SUPPLY", Palette.Charger,
        "Output", "From the wall", "Efficiency", "Input voltage", "+12V", "+5V", "+3.3V", "Temperature", "Fan");

    public ObservableCollection<StatCard> Cards { get; }

    public MainViewModel()
    {
        Cards = [Source, Battery, Cpu, Gpu, Platform, Ports];
    }

    public void Update(PowerSnapshot s)
    {
        // Source
        Source.Subtitle = s.OnAc ? "Plugged in" : "Unplugged";
        Source["Mode"] = ModeText(s.Mode);
        Source["Charger rating"] = W0(s.ChargerRatingW);
        Source["Charger output"] = s.OnAc ? W(s.ChargerW) + (s.Psu?.OutputW is not null ? "  measured" : "  est.") : "—";
        bool desktop = s.Battery is null;
        if (desktop) Source.Subtitle = s.Psu is { } sp ? $"Desktop · {sp.Model}" : "Desktop · no smart power supply";
        foreach (var (row, name) in new[] { ("Charger rating", " rating"), ("Charger output", " output"), ("Charger load", " load") })
            Source.Relabel(row, (desktop ? "Power supply" : "Charger") + name);
        // A desktop has no battery: its card would only ever say so.
        if (desktop) Cards.Remove(Battery);
        else if (!Cards.Contains(Battery)) Cards.Insert(Cards.IndexOf(Source) + 1, Battery);
        UpdatePsu(s.Psu);
        Source["Headroom"] = s.OnAc ? W(s.ChargerHeadroomW) : "—";
        Source["Charger load"] = s.OnAc && s.ChargerRatingW > 0 ? Pct(s.ChargerW / s.ChargerRatingW * 100) : "—";
        Source["Total system draw"] = W(s.SystemW) + (s.SystemMeasured ? "  measured" : "  est.");
        if (s.ChargerAdequate == false) Source.Subtitle = "Plugged in · charger can't keep up";

        // Battery
        var b = s.Battery;
        if (b is null)
        {
            Battery.Subtitle = "No battery detected";
        }
        else
        {
            Battery.Subtitle = b.Status;
            Battery["Charge"] = Pct(b.Percent);
            Battery["Energy"] = b.RemainingWh is { } r && b.FullWh is { } f ? $"{r.ToString("0.0", Inv)} / {f.ToString("0.0", Inv)} Wh" : "—";
            Battery["Design capacity"] = b.DesignWh is { } d ? d.ToString("0.0", Inv) + " Wh" : "—";
            Battery["Health"] = b.FullWh is { } full && b.DesignWh is > 0 ? Pct(full / b.DesignWh.Value * 100) : "—";
            Battery["Flow"] = b.RateW is { } rate ? Signed(rate) + (Math.Abs(rate) < 0.5 && s.OnAc ? "  bypass" : rate > 0 ? "  in" : "  out") : "—";
            Battery["Voltage"] = b.VoltageV is { } v ? v.ToString("0.00", Inv) + " V" : "—";
            Battery["Time left"] = !s.OnAc && b.RateW is < -0.5 && b.RemainingWh is { } rem
                ? Duration(rem / -b.RateW.Value)
                : "—";
        }

        // CPU
        var c = s.Cpu;
        if (c is not null)
        {
            Cpu.Subtitle = c.Name;
            Cpu["Package power"] = c.PackageW is null ? "Not reported"
                : c.PowerEstimated ? W(c.PackageW) + (c.EstimateConfident ? "  est." : "  learning") : W(c.PackageW);
            Cpu["Cores"] = W(c.CoresW);
            Cpu["Integrated graphics"] = W(c.GraphicsW);
            Cpu["Uncore / other"] = c.PackageW is { } p && !c.PowerEstimated ? W(Math.Max(0, p - (c.CoresW ?? 0) - (c.GraphicsW ?? 0))) : "—";
            Cpu["Utilization"] = Pct(c.UtilizationPct);
            Cpu["Effective clock"] = c.EffectiveMHz is { } mhz ? (mhz / 1000).ToString("0.00", Inv) + " GHz" : "—";
            if (c.PowerEstimated) Cpu.Subtitle = c.Name + " · power estimated (this CPU doesn't report it)";
            else if (c.PackageW is null) Cpu.Subtitle = c.Name + " · this CPU doesn't report its power";
        }

        // GPU
        var g = s.Gpu;
        if (g is null)
        {
            Gpu.Subtitle = "404: GPU not found (no NVIDIA or AMD Radeon card detected)";
        }
        else
        {
            Gpu.Subtitle = g.Name;
            Gpu["Board power"] = g.Awake ? W(g.PowerW) : "0.0 W";
            Gpu["Power limit (now)"] = W(g.LimitW);
            Gpu["Power limit (max)"] = W(g.MaxLimitW);
            Gpu["Load"] = Pct(g.UtilizationPct);
            Gpu["Temperature"] = g.TemperatureC is { } t ? t.ToString("0", Inv) + " °C" : "—";
            Gpu["Core clock"] = g.CoreMHz is { } cm ? cm.ToString("0", Inv) + " MHz" : "—";
            Gpu["Memory clock"] = g.MemoryMHz is { } mm ? mm.ToString("0", Inv) + " MHz" : "—";
            Gpu["State"] = g.Status;
        }

        // Platform
        Platform.Subtitle = "Everything except CPU and discrete GPU";
        Platform["Total"] = W(s.PlatformW);
        Platform["Screen"] = s.Screen is { } sc ? W(sc.Watts) + (sc.Confident ? "  est." : "  learning") : "—";
        Platform["Brightness"] = s.Screen is { } sb ? Pct(sb.BrightnessPct) : "—";
        Platform["Refresh rate"] = s.Screen?.RefreshHz is { } hz ? hz.ToString("0", Inv) + " Hz" : "—";
        Platform["Fans"] = s.Fans is { } fan ? W(fan.Watts) + (fan.Confident ? "  est." : "  learning") : "—";
        Platform["Fan speeds"] = s.Fans is { } fs ? string.Join(" · ", fs.Fans.Select(x => x.Rpm.ToString("0", Inv))) + " RPM" : "—";
        Platform["Everything else"] = W(s.OtherW);
        Platform["Source"] = s.SystemMeasured ? "Measured (battery − CPU − GPU)" : "Learned estimate";
        // Ports
        if (s.Ports is { } port)
        {
            Ports.Subtitle = "Power going out to charge connected devices";
            Ports["Output"] = W(port.Watts) + (port.Source == PortsSource.MeasuredOnBattery ? "" : "  est.");
            Ports["Devices"] = string.Join(", ", port.Devices);
            Ports["Source"] = port.Source switch
            {
                PortsSource.MeasuredOnBattery => "Extra battery drain",
                PortsSource.MeasuredNoBaseline => "Rough · unplug it for 30 s for a baseline",
                PortsSource.Learned => "Remembered from battery",
                _ => "Typical for this device",
            };
        }
        else
        {
            Ports.Subtitle = "No phones or USB devices detected";
            Ports["Output"] = "—";
            Ports["Devices"] = "None";
            Ports["Source"] = "—";
        }

        string calibration = s.PlatformCalibrated
            ? $"{s.CalibrationSamples} samples on battery"
            : "Default · unplug for a few minutes";
        if (s.Ports is not null && !s.OnAc) calibration += " · paused (USB device)";
        Platform["Calibration"] = calibration;
    }

    private void UpdatePsu(PsuReading? p)
    {
        // The card appears (after POWER SOURCE) only while a smart power supply is being read.
        if (p is null)
        {
            Cards.Remove(Psu);
            return;
        }
        if (!Cards.Contains(Psu)) Cards.Insert(1, Psu);

        Psu.Subtitle = p.Model + " · measures its own output";
        Psu["Output"] = W(p.OutputW) + "  measured";
        Psu["From the wall"] = p.InputW is { } i ? W(i) + "  est." : "Not reported";
        Psu["Efficiency"] = p.Efficiency is { } e ? Pct(e * 100) + "  est." : "—";
        Psu["Input voltage"] = p.InputVolts is { } v ? v.ToString("0", Inv) + " V" : "—";
        Psu["+12V"] = Rail(p, "+12V");
        Psu["+5V"] = Rail(p, "+5V");
        Psu["+3.3V"] = Rail(p, "+3.3V");
        Psu["Temperature"] = p.TemperatureC is { } t ? t.ToString("0", Inv) + " °C" : "—";
        Psu["Fan"] = p.FanRpm is { } f ? (f < 1 ? "Stopped (zero-RPM mode)" : f.ToString("0", Inv) + " RPM") : "—";
    }

    /// <summary>A rail's power and current; rails that share a voltage (NZXT's three +12V rails) are added up.</summary>
    private static string Rail(PsuReading p, string prefix)
    {
        // "+12V" matches "+12V" and "+12V CPU", but not e.g. "+12Vx".
        var rails = p.Rails.Where(r => r.Name == prefix || r.Name.StartsWith(prefix + " ", StringComparison.Ordinal)).ToList();
        if (rails.Count == 0 || rails.All(r => r.Watts is null)) return "—";
        double watts = rails.Sum(r => r.Watts ?? 0), amps = rails.Sum(r => r.Amps ?? 0);
        return amps > 0 ? $"{W(watts)} · {amps.ToString("0.0", Inv)} A" : W(watts);
    }

    public static string ModeText(PowerMode mode) => mode switch
    {
        PowerMode.Battery => "On battery",
        PowerMode.AcBypass => "AC · bypass",
        PowerMode.AcCharging => "AC · charging",
        PowerMode.AcAssist => "AC + battery assist",
        PowerMode.AcNoBattery => "AC · no battery",
        _ => "—",
    };

    private static string W(double? w) => w is { } v ? v.ToString(v >= 100 ? "0" : "0.0", Inv) + " W" : "—";
    private static string W0(double w) => w.ToString("0", Inv) + " W";
    private static string Pct(double? p) => p is { } v ? v.ToString("0", Inv) + " %" : "—";
    private static string Signed(double w) => (w >= 0 ? "+" : "−") + Math.Abs(w).ToString("0.0", Inv) + " W";

    private static string Duration(double hours)
    {
        if (!double.IsFinite(hours) || hours > 48) return "—";
        var t = TimeSpan.FromHours(hours);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{t.Minutes} min";
    }
}
