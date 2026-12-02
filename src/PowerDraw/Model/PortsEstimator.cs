using PowerDraw.Sensors;

namespace PowerDraw.Model;

/// <summary>
/// Works out how much power is going out through the USB ports to connected devices.
///
/// Windows doesn't report port output, so:
///  * on battery, it's the drain left over above what the platform model expects (smoothed, since the
///    battery's rate is averaged by its firmware and a phone's charging current changes slowly);
///  * each device's typical draw is remembered (by Windows container ID) and reused on AC, where there's
///    nothing to measure against. Unknown devices start from a typical figure for their kind.
/// </summary>
internal sealed class PortsEstimator
{
    private const double EmaAlpha = 0.08;          // ~12 s to settle after a change
    private const double LearnAlpha = 0.03;
    private const double DeadbandW = 0.4;          // below this it's indistinguishable from model noise
    private const int MaxRemembered = 64;
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(20);

    private readonly AppSettings _settings;
    private readonly Action _changed;
    private const double BiasAlpha = 0.03;         // ~30 s memory of the model's current error
    private double _bias = double.NaN;
    private string _signature = "";
    private double _ema;
    private DateTime _since;

    public PortsEstimator(AppSettings settings, Action changed)
    {
        _settings = settings;
        _changed = changed;
    }

    /// <summary>On battery: <paramref name="excessW"/> is measured leftover minus the platform model's prediction.</summary>
    public double UpdateOnBattery(IReadOnlyList<PortDevice> devices, double excessW, bool userActive)
    {
        if (devices.Count == 0)
        {
            // Nothing plugged in: any leftover is just how far off the platform model is right now.
            // Track it, so that once a device connects only the *change* counts as port power.
            _bias = double.IsNaN(_bias) ? excessW : _bias + BiasAlpha * (excessW - _bias);
            _bias = Math.Clamp(_bias, -10, 10);
            _signature = "";
            return 0;
        }
        if (!double.IsNaN(_bias)) excessW -= _bias;

        string signature = string.Join("|", devices.Select(d => d.Id));
        if (signature != _signature)
        {
            // New set of devices: start from what we remember about them, then follow the measurement.
            _signature = signature;
            _ema = Sum(devices).Watts;
            _since = DateTime.UtcNow;
        }

        _ema += EmaAlpha * (Math.Clamp(excessW, 0, 100) - _ema);

        // Only learn per-device figures when one device is connected (otherwise we can't tell them apart),
        // the reading has settled, and the user is active (screen dimming would skew the leftover).
        if (devices.Count == 1 && userActive && DateTime.UtcNow - _since > SettleTime)
        {
            var d = devices[0];
            double old = _settings.PortLearnedW.TryGetValue(d.Id, out var v) ? v : Typical(d.Kind);
            if (_settings.PortLearnedW.Count >= MaxRemembered && !_settings.PortLearnedW.ContainsKey(d.Id))
                _settings.PortLearnedW.Clear();
            _settings.PortLearnedW[d.Id] = old + LearnAlpha * (_ema - old);
            _changed();
        }

        return _ema < DeadbandW ? 0 : _ema;
    }

    /// <summary>On AC: the sum of each device's remembered draw, or a typical figure for devices never seen on battery.</summary>
    public (double Watts, PortsSource Source) Remembered(IReadOnlyList<PortDevice> devices)
    {
        _signature = ""; // re-seed from remembered values next time we're on battery
        return Sum(devices);
    }

    private (double Watts, PortsSource Source) Sum(IReadOnlyList<PortDevice> devices)
    {
        double total = 0;
        bool allLearned = devices.Count > 0;
        foreach (var d in devices)
        {
            if (_settings.PortLearnedW.TryGetValue(d.Id, out var w)) total += w;
            else
            {
                total += Typical(d.Kind);
                allLearned = false;
            }
        }
        return (total, allLearned ? PortsSource.Learned : PortsSource.Typical);
    }

    private static double Typical(PortDeviceKind kind) => kind switch
    {
        PortDeviceKind.Phone => 5.0,     // a phone charging from a USB port: roughly 2.5–7.5 W
        PortDeviceKind.Storage => 1.0,
        _ => 1.0,
    };
}
