namespace PowerDraw.Model;

/// <summary>
/// Turns raw sensor readings into a full power-flow picture.
///
/// Windows doesn't report how many watts the charger is delivering, so on AC we estimate it:
///   charger = CPU + GPU + platform + battery charging
/// where "platform" (screen, SSD, RAM, fans, Wi-Fi, conversion losses) is learned while on battery:
/// there the battery's discharge rate IS the true total draw, so platform = total − CPU − GPU.
/// </summary>
internal sealed class PowerEstimator
{
    private const int WindowSize = 15;          // seconds of history averaged before trusting a residual
    private const double MinDrainW = 1.0;

    private readonly AppSettings _settings;
    private readonly Queue<(double Parts, double Drain)> _window = new();
    private DateTime _lastSave = DateTime.UtcNow;
    private bool _dirty;

    public PowerEstimator(AppSettings settings) => _settings = settings;

    public PowerSnapshot Build(DateTime now, bool onAc, bool? adequate, CpuReading? cpu, GpuReading? gpu, BatteryReading? battery)
    {
        double cpuW = cpu?.PackageW ?? 0;
        double gpuW = gpu is { Awake: true } ? gpu.PowerW ?? 0 : 0;
        double parts = cpuW + gpuW;
        bool partsKnown = cpu?.PackageW is not null && (gpu is null || !gpu.Awake || gpu.PowerW is not null);

        bool hasBattery = battery is not null;
        double rate = battery?.RateW ?? 0; // + into battery, − out of battery

        Calibrate(onAc, hasBattery, rate, parts, partsKnown);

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
            platform = _settings.PlatformW;
            system = parts + platform;
            measured = false;
            charger = onAc ? Math.Max(0, system + rate) : 0;
        }

        return new PowerSnapshot(
            now, onAc, adequate, mode, cpu, gpu, battery,
            platform, _settings.CalibrationSamples > 0, _settings.CalibrationSamples,
            system, measured, charger, _settings.ChargerRatingW,
            hasBattery ? rate : 0);
    }

    public void ResetCalibration()
    {
        _window.Clear();
        _settings.PlatformW = new AppSettings().PlatformW;
        _settings.CalibrationSamples = 0;
        _settings.Save();
    }

    private void Calibrate(bool onAc, bool hasBattery, double rate, double parts, bool partsKnown)
    {
        if (onAc || !hasBattery || !partsKnown || rate > -MinDrainW)
        {
            _window.Clear();
            return;
        }

        _window.Enqueue((parts, -rate));
        if (_window.Count > WindowSize) _window.Dequeue();
        if (_window.Count < WindowSize) return;

        // Battery rate is averaged by the firmware, so compare averages over the same window.
        double avgParts = _window.Average(w => w.Parts);
        double avgDrain = _window.Average(w => w.Drain);
        double residual = Math.Clamp(avgDrain - avgParts, 2, 80);

        double alpha = _settings.CalibrationSamples < 60 ? 0.1 : 0.02;
        _settings.PlatformW += alpha * (residual - _settings.PlatformW);
        _settings.CalibrationSamples++;
        _dirty = true;

        if (DateTime.UtcNow - _lastSave > TimeSpan.FromSeconds(60))
            Flush();
    }

    public void Flush()
    {
        if (!_dirty) return;
        _settings.Save();
        _dirty = false;
        _lastSave = DateTime.UtcNow;
    }
}
