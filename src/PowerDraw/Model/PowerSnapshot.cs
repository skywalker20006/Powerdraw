namespace PowerDraw.Model;

/// <summary>What the laptop is doing with power right now.</summary>
public enum PowerMode
{
    /// <summary>Running from the battery.</summary>
    Battery,
    /// <summary>Plugged in, battery neither charging nor discharging (charge limit / bypass).</summary>
    AcBypass,
    /// <summary>Plugged in and the charger is also filling the battery.</summary>
    AcCharging,
    /// <summary>Plugged in but the battery is still discharging to help (load above what the charger supplies).</summary>
    AcAssist,
    /// <summary>Plugged in, no battery present.</summary>
    AcNoBattery,
}

public sealed record CpuReading(
    string Name,
    double? PackageW,
    double? CoresW,
    double? GraphicsW,
    double? DramW,
    double? UtilizationPct,
    double? EffectiveMHz,
    /// <summary>True when <see cref="PackageW"/> is PowerDraw's learned estimate (the CPU doesn't report its power).</summary>
    bool PowerEstimated = false,
    /// <summary>The estimate has learned enough on battery to be trusted (otherwise it's still "learning").</summary>
    bool EstimateConfident = false);

public sealed record GpuReading(
    string Name,
    bool Awake,
    double? PowerW,
    double? LimitW,
    double? MaxLimitW,
    double? TemperatureC,
    double? UtilizationPct,
    double? CoreMHz,
    double? MemoryMHz,
    string Status);

public sealed record BatteryReading(
    double? Percent,
    double? RemainingWh,
    double? FullWh,
    double? DesignWh,
    /// <summary>Signed watts at the battery terminals: positive = charging, negative = discharging.</summary>
    double? RateW,
    double? VoltageV,
    string Status);

/// <summary>Built-in screen: brightness and refresh rate are read; watts are estimated by the platform model.</summary>
public sealed record ScreenReading(double BrightnessPct, double? RefreshHz, double Watts, bool Confident);

/// <summary>Fans: speeds are read (ASUS); watts are estimated by the platform model.</summary>
public sealed record FanReading(IReadOnlyList<(string Name, int Rpm)> Fans, double Watts, bool Confident);

/// <summary>
/// Power going out through the USB ports to connected devices. Never read directly: on battery it's the drain left
/// over above what the platform model expects; on AC it's each device's remembered (or typical) draw.
/// </summary>
public sealed record PortsReading(IReadOnlyList<string> Devices, double Watts, PortsSource Source, IReadOnlyList<string> Phones);

/// <summary>One output rail of a smart power supply (e.g. +12V), as the PSU itself measures it.</summary>
public sealed record PsuRail(string Name, double? Volts, double? Amps, double? Watts);

/// <summary>
/// A "smart" desktop power supply that reports its own readings over USB (Corsair HXi/RMi, NZXT E-series).
/// Output power is measured by the PSU. Power drawn from the wall isn't reported by these PSUs, so
/// <see cref="InputW"/> is estimated from the maker's published efficiency curve (null if there isn't one).
/// </summary>
public sealed record PsuReading(
    string Model,
    double? OutputW,
    double? InputW,
    double? InputVolts,
    double? TemperatureC,
    double? FanRpm,
    IReadOnlyList<PsuRail> Rails,
    double? RatingW)
{
    public double? Efficiency => OutputW is { } o && InputW is { } i && i > 0 ? Math.Clamp(o / i, 0, 1) : null;
}

public enum PortsSource
{
    /// <summary>On battery, measured as the rise in drain above a steady "without the device" baseline.</summary>
    MeasuredOnBattery,
    /// <summary>On battery, but no valid baseline yet (e.g. plugged in before PowerDraw saw the laptop without it): rough.</summary>
    MeasuredNoBaseline,
    Learned,
    Typical,
}

public sealed record PowerSnapshot(
    DateTime Time,
    bool OnAc,
    bool? ChargerAdequate,
    PowerMode Mode,
    CpuReading? Cpu,
    GpuReading? Gpu,
    BatteryReading? Battery,
    /// <summary>Everything that isn't CPU or discrete GPU: screen, SSD, RAM, fans, Wi-Fi, conversion losses.</summary>
    double PlatformW,
    bool PlatformCalibrated,
    int CalibrationSamples,
    /// <summary>Total power the laptop is consuming.</summary>
    double SystemW,
    /// <summary>True when <see cref="SystemW"/> is measured (on battery); false when estimated (on AC).</summary>
    bool SystemMeasured,
    /// <summary>Estimated watts coming out of the charger (0 when unplugged).</summary>
    double ChargerW,
    double ChargerRatingW,
    /// <summary>Watts flowing into the battery (negative = out of the battery).</summary>
    double BatteryFlowW,
    ScreenReading? Screen,
    FanReading? Fans,
    /// <summary>Platform power not attributed to the screen or fans (SSD, RAM, Wi-Fi, losses…).</summary>
    double OtherW,
    /// <summary>Null when no external USB device is connected.</summary>
    PortsReading? Ports,
    /// <summary>A smart desktop power supply, or null.</summary>
    PsuReading? Psu = null)
{
    public double ChargerHeadroomW => OnAc ? Math.Max(0, ChargerRatingW - ChargerW) : 0;
}
