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
    private readonly PlatformModel _model = new();
    private readonly Queue<(double Parts, double Drain, double[] X)> _window = new();
    private DateTime _lastSave = DateTime.UtcNow;
    private bool _dirty;

    public PowerEstimator(AppSettings settings)
    {
        _settings = settings;
        _model.Load(settings);
    }

    public PowerSnapshot Build(DateTime now, bool onAc, bool? adequate, CpuReading? cpu, GpuReading? gpu,
        BatteryReading? battery, ScreenRaw? screen, FanRaw? fans, bool userActive)
    {
        double cpuW = cpu?.PackageW ?? 0;
        double gpuW = gpu is { Awake: true } ? gpu.PowerW ?? 0 : 0;
        double parts = cpuW + gpuW;
        bool partsKnown = cpu?.PackageW is not null && (gpu is null || !gpu.Awake || gpu.PowerW is not null);

        bool hasBattery = battery is not null;
        double rate = battery?.RateW ?? 0; // + into battery, − out of battery

        var x = PlatformModel.FeaturesFor(screen?.BrightnessPct, fans?.Fans);
        Calibrate(onAc, hasBattery, rate, parts, partsKnown, x, userActive);

        PowerMode mode;
        if (!onAc) mode = PowerMode.Battery;
        else if (!hasBattery) mode = PowerMode.AcNoBattery;
        else if (rate > 0.5) mode = PowerMode.AcCharging;
        else if (rate < -0.5) mode = PowerMode.AcAssist;
        else mode = PowerMode.AcBypass;

        double platform, system, charger;
        bool measured;

        if (mode == PowerMode.Battery && rate < -0.1)
        {
            // Battery drain is the real total; whatever CPU+GPU don't account for is the platform.
            system = Math.Max(-rate, parts);
            platform = system - parts;
            measured = true;
            charger = 0;
        }
        else
        {
            platform = _model.Predict(x);
            system = parts + platform;
            measured = false;
            charger = onAc ? Math.Max(0, system + rate) : 0;
        }

        // Split the platform into screen, fans and everything else.
        ScreenReading? screenReading = screen is null ? null
            : new ScreenReading(screen.BrightnessPct, screen.RefreshHz, _model.ScreenW(screen.BrightnessPct), _model.ScreenConfident);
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

        return new PowerSnapshot(
            now, onAc, adequate, mode, cpu, gpu, battery,
            platform, _settings.CalibrationSamples > 0, _settings.CalibrationSamples,
            system, measured, charger, _settings.ChargerRatingW,
            hasBattery ? rate : 0,
            screenReading, fanReading, Math.Max(0, platform - attributed));
    }

    public void ResetCalibration()
    {
        _window.Clear();
        _model.Reset(_settings);
        _settings.CalibrationSamples = 0;
        _settings.Save();
    }

    private void Calibrate(bool onAc, bool hasBattery, double rate, double parts, bool partsKnown, double[] x, bool userActive)
    {
        // Skip while idle too: the screen may be dimmed or off even though brightness still reads the same.
        if (onAc || !hasBattery || !partsKnown || !userActive || rate > -MinDrainW)
        {
            _window.Clear();
            return;
        }

        _window.Enqueue((parts, -rate, x));
        if (_window.Count > WindowSize) _window.Dequeue();
        if (_window.Count < WindowSize) return;

        // Battery rate is averaged by the firmware, so compare averages over the same window.
        double avgParts = _window.Average(w => w.Parts);
        double avgDrain = _window.Average(w => w.Drain);
        var avgX = new double[PlatformModel.Features];
        foreach (var w in _window)
            for (int i = 0; i < avgX.Length; i++) avgX[i] += w.X[i] / _window.Count;

        double residual = Math.Clamp(avgDrain - avgParts, 2, 80);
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
