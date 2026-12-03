using PowerDraw.Sensors;

namespace PowerDraw.Model;

/// <summary>
/// Turns raw sensor readings into a full power-flow picture.
///
/// Windows doesn't report how many watts the charger is delivering, so on AC we estimate it:
///   charger = CPU + GPU + platform + battery charging
/// where "platform" (screen, fans, SSD, RAM, Wi-Fi, conversion losses) comes from a <see cref="PlatformModel"/>
/// learned while on battery: there the battery's discharge rate IS the true total draw, so
/// platform = total − CPU − GPU, and the model learns how that depends on screen brightness and fan speed.
/// </summary>
internal sealed class PowerEstimator
{
    private const int WindowSize = 15;          // seconds of history averaged before trusting a residual
    private const double MinDrainW = 1.0;
    private static readonly TimeSpan MaxIdle = TimeSpan.FromSeconds(60);

    private readonly AppSettings _settings;
    private PlatformModel _model = new();
    private readonly PortsEstimator _ports;

    // CPU+GPU watts smoothed to roughly match how slowly the battery's reported rate responds (~6 s).
    private const double PartsLagAlpha = 0.15;
    private double _partsLagged = double.NaN;
    private readonly Queue<(double Parts, double Drain, double[] X)> _window = new();

    // Steadiness check for the USB ports baseline.
    private const int SteadyWindow = 10;                                       // seconds of battery readings
    private const double SteadyRangeW = 3;                                     // max swing within that window
    private static readonly TimeSpan SettleAfterUnplug = TimeSpan.FromSeconds(25);
    private readonly Queue<double> _drainWindow = new();
    private DateTime? _onBatterySince;
    private DateTime _lastSave = DateTime.UtcNow;
    private bool _dirty;

    public PowerEstimator(AppSettings settings)
    {
        _settings = settings;
        _model.Load(settings);
        _ports = new PortsEstimator(settings, () => _dirty = true);
    }

    /// <summary>True when the CPU doesn't report its power and PowerDraw estimates it (see <see cref="PlatformModel"/>).</summary>
    public bool EstimatingCpu => _model.WithCpu;

    public bool CpuEstimateConfident => _model.CpuConfident;

    /// <summary>
    /// Called once the sensors are up: a CPU without power counters switches to the model "with CPU".
    /// Decided per machine rather than per reading, so a one-off bad reading can't flip models.
    /// </summary>
    public void SetCpuPowerReported(bool reported)
    {
        if (reported != _model.WithCpu) return;
        _window.Clear();
        _model = new PlatformModel(withCpu: !reported);
        _model.Load(_settings);
    }

    public PowerSnapshot Build(DateTime now, bool onAc, bool? adequate, CpuReading? cpu, GpuReading? gpu,
        BatteryReading? battery, ScreenRaw? screen, FanRaw? fans, IReadOnlyList<PortDevice> portDevices, bool userActive,
        PsuReading? psu = null)
    {
        // A smart desktop PSU measures what it delivers: that's the true total, like a laptop's battery drain.
        double? psuOutput = battery is null ? psu?.OutputW : null;
        var x = _model.FeaturesFor(screen?.BrightnessPct, screen?.RefreshHz, fans?.Fans, cpu?.UtilizationPct, cpu?.EffectiveMHz);
        bool gpuKnown = gpu is null || !gpu.Awake || gpu.PowerW is not null;
        double gpuW = gpu is { Awake: true } ? gpu.PowerW ?? 0 : 0;

        // Without CPU power counters, fill in the learned estimate (only possible when the CPU's load is known).
        if (_model.WithCpu && cpu is { UtilizationPct: not null })
            cpu = cpu with { PackageW = _model.PredictCpu(x), CoresW = null, GraphicsW = null, DramW = null, PowerEstimated = true, EstimateConfident = _model.CpuConfident };

        double cpuW = cpu?.PackageW ?? 0;
        double parts = cpuW + gpuW;
        bool partsKnown = cpu?.PackageW is not null && gpuKnown;

        // What the model learns from: platform = drain − CPU − GPU normally; drain − GPU when it's also learning the CPU.
        double trainParts = _model.WithCpu ? gpuW : parts;
        bool trainKnown = _model.WithCpu ? cpu?.UtilizationPct is not null && gpuKnown : partsKnown;

        bool hasBattery = battery is not null;
        double rate = battery?.RateW ?? 0; // + into battery, − out of battery
        bool anyPorts = portDevices.Count > 0;
        _partsLagged = double.IsNaN(_partsLagged) ? parts : _partsLagged + PartsLagAlpha * (parts - _partsLagged);

        // "Steady" = on battery for a while and the drain not swinging around. Right after unplugging, Windows
        // dims the screen, drops the refresh rate and throttles the CPU, and the battery's reading lags behind,
        // so nothing measured in that window is a trustworthy baseline.
        bool onBatteryNow = !onAc && hasBattery;
        if (onBatteryNow) _onBatterySince ??= DateTime.UtcNow;
        else
        {
            _onBatterySince = null;
            _drainWindow.Clear();
        }
        if (onBatteryNow && rate < -0.1)
        {
            _drainWindow.Enqueue(-rate);
            if (_drainWindow.Count > SteadyWindow) _drainWindow.Dequeue();
        }
        bool steady = _onBatterySince is { } since && DateTime.UtcNow - since > SettleAfterUnplug &&
                      _drainWindow.Count >= SteadyWindow && _drainWindow.Max() - _drainWindow.Min() < SteadyRangeW;

        // Anything that changes the screen's power invalidates a "without the phone" baseline.
        string screenKey = screen is null ? "" :
            $"{Math.Round(screen.BrightnessPct / 10)}|{PlatformModel.IsHighRefresh(screen.RefreshHz)}";
        // Learn from a measured total: battery drain while unplugged, or a smart PSU's output on a desktop.
        // While a USB device is plugged in, the leftover includes its charging, so don't learn from it.
        double? measuredTotal = !onAc && hasBattery && rate < -MinDrainW ? -rate : psuOutput;
        Calibrate(measuredTotal, trainParts, trainKnown, x, userActive && !anyPorts);

        PowerMode mode;
        if (!onAc) mode = PowerMode.Battery;
        else if (!hasBattery) mode = PowerMode.AcNoBattery;
        else if (rate > 0.5) mode = PowerMode.AcCharging;
        else if (rate < -0.5) mode = PowerMode.AcAssist;
        else mode = PowerMode.AcBypass;

        double platform, system, charger, portsW;
        bool measured;
        PortsSource portsSource;

        if (psuOutput is { } psuW)
        {
            // Desktop with a smart PSU: its measured output is the total; what CPU, GPU and USB devices don't
            // account for is the rest of the PC (motherboard, RAM, drives, fans, lighting, VRM losses).
            (portsW, portsSource) = _ports.Remembered(portDevices);
            system = Math.Max(psuW, parts);
            platform = Math.Max(0, system - parts - portsW);
            measured = true;
            charger = system;
        }
        else if (mode == PowerMode.Battery && rate < -0.1)
        {
            // Battery drain is the real total; whatever CPU+GPU don't account for is platform (+ ports).
            system = Math.Max(-rate, parts);
            double leftover = system - parts;
            // The battery reports its drain a few seconds late, while CPU/GPU watts are instant. Compare the drain
            // with equally delayed CPU/GPU figures, or a load that just stopped would look like port power.
            double laggedLeftover = -rate - _partsLagged;
            (portsW, portsSource) = _ports.UpdateOnBattery(portDevices, laggedLeftover - _model.Predict(x), userActive, steady, screenKey);
            platform = Math.Max(0, leftover - portsW);
            measured = true;
            charger = 0;
        }
        else
        {
            (portsW, portsSource) = _ports.Remembered(portDevices);
            platform = _model.Predict(x);
            system = parts + platform + portsW;
            measured = false;
            charger = onAc ? Math.Max(0, system + rate) : 0;
        }

        // Split the platform into screen, fans and everything else.
        ScreenReading? screenReading = screen is null ? null
            : new ScreenReading(screen.BrightnessPct, screen.RefreshHz, _model.ScreenW(screen.BrightnessPct, screen.RefreshHz), _model.ScreenConfident);
        FanReading? fanReading = fans is null ? null
            : new FanReading(fans.Fans, _model.FansW(x), _model.FansConfident);

        double attributed = (screenReading?.Watts ?? 0) + (fanReading?.Watts ?? 0);
        if (attributed > platform && attributed > 0)
        {
            // Measured platform can dip below the model for a moment (battery rate lag); scale to fit.
            double k = platform / attributed;
            if (screenReading is not null) screenReading = screenReading with { Watts = screenReading.Watts * k };
            if (fanReading is not null) fanReading = fanReading with { Watts = fanReading.Watts * k };
            attributed = platform;
        }

        // Port learning doesn't go through Calibrate, so save its progress here too.
        if (_dirty && DateTime.UtcNow - _lastSave > TimeSpan.FromSeconds(60)) Flush();

        return new PowerSnapshot(
            now, onAc, adequate, mode, cpu, gpu, battery,
            platform, _settings.CalibrationSamples > 0, _settings.CalibrationSamples,
            system, measured, charger, psu?.RatingW ?? _settings.ChargerRatingW,
            hasBattery ? rate : 0,
            screenReading, fanReading, Math.Max(0, platform - attributed),
            anyPorts
                ? new PortsReading(portDevices.Select(d => d.Name).ToList(), portsW, portsSource,
                    portDevices.Where(d => d.Kind == PortDeviceKind.Phone).Select(d => d.Name).ToList())
                : null,
            psu);
    }

    public void ResetCalibration()
    {
        _window.Clear();
        _model.Reset(_settings);
        _settings.PortLearnedW.Clear();
        _settings.CalibrationSamples = 0;
        _settings.Save();
    }

    private void Calibrate(double? measuredTotal, double parts, bool partsKnown, double[] x, bool userActive)
    {
        // Skip while idle too: the screen may be dimmed or off even though brightness still reads the same.
        if (measuredTotal is not { } total || !partsKnown || !userActive || total < MinDrainW)
        {
            _window.Clear();
            return;
        }

        _window.Enqueue((parts, total, x));
        if (_window.Count > WindowSize) _window.Dequeue();
        if (_window.Count < WindowSize) return;

        // Battery rate is averaged by the firmware, so compare averages over the same window.
        double avgParts = _window.Average(w => w.Parts);
        double avgDrain = _window.Average(w => w.Drain);
        var avgX = new double[_model.Features];
        foreach (var w in _window)
            for (int i = 0; i < avgX.Length; i++) avgX[i] += w.X[i] / _window.Count;

        // Desktops' "rest of the PC" can be well over 100 W, hence the generous upper limit.
        double residual = Math.Clamp(avgDrain - avgParts, 2, _model.WithCpu ? 400 : 300);
        _model.Add(avgX, residual);
        _settings.PlatformW = _model.Predict(avgX);
        _settings.CalibrationSamples++;
        _dirty = true;

        if (DateTime.UtcNow - _lastSave > TimeSpan.FromSeconds(60))
            Flush();
    }

    public void Flush()
    {
        if (!_dirty) return;
        _model.Save(_settings);
        _settings.Save();
        _dirty = false;
        _lastSave = DateTime.UtcNow;
    }

    public static bool IsUserActive() => UserActivity.IdleTime() < MaxIdle;
}
