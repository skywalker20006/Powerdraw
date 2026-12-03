using PowerDraw.Sensors;

namespace PowerDraw.Model;

/// <summary>
/// Works out how much power is going out through the USB ports to connected devices.
///
/// Windows doesn't report port output, so:
///  * on battery, it's how much the drain rose when the device was plugged in. While nothing is plugged in,
///    PowerDraw records how far the platform model is off (the "baseline"); with a device connected, the
///    leftover above that baseline is port power. The baseline is only recorded while the laptop is steady,
///    and is thrown away if the screen's brightness or refresh rate changes, because then it no longer applies;
///  * each device's typical draw is remembered (by Windows container ID) and reused on AC, where there's
///    nothing to measure against. Unknown devices start from a typical figure for their kind;
///  * every figure is capped at what a laptop USB port can realistically supply.
/// </summary>
internal sealed class PortsEstimator
{
    private const double EmaAlpha = 0.08;          // ~12 s to settle after a change
    private const double LearnAlpha = 0.03;
    private const double DeadbandW = 0.4;          // below this it's indistinguishable from model noise
    private const double BiasAlpha = 0.05;         // ~20 s memory of the model's current error
    private const int MaxRemembered = 64;
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(20);

    private readonly AppSettings _settings;
    private readonly Action _changed;
    private double _bias = double.NaN;
    private string _biasScreenKey = "";
    private string _signature = "";
    private double _ema;
    private DateTime _since;

    public PortsEstimator(AppSettings settings, Action changed)
    {
        _settings = settings;
        _changed = changed;
    }

    /// <summary>
    /// On battery. <paramref name="excessW"/> is the measured leftover minus the platform model's prediction;
    /// <paramref name="steady"/> says the drain has settled; <paramref name="screenKey"/> identifies the screen's
    /// current brightness band and refresh mode.
    /// </summary>
    public (double Watts, PortsSource Source) UpdateOnBattery(IReadOnlyList<PortDevice> devices, double excessW,
        bool userActive, bool steady, string screenKey)
    {
        if (devices.Count == 0)
        {
            // Nothing plugged in: any leftover is just how far off the platform model is right now.
            // Record it (only while steady) so that once a device connects only the *rise* counts.
            if (screenKey != _biasScreenKey)
            {
                _bias = double.NaN;            // screen changed: the old baseline no longer applies
                _biasScreenKey = screenKey;
            }
            if (steady)
            {
                _bias = double.IsNaN(_bias) ? excessW : _bias + BiasAlpha * (excessW - _bias);
                _bias = Math.Clamp(_bias, -15, 15);
            }
            _signature = "";
            return (0, PortsSource.MeasuredOnBattery);
        }

        bool baseline = !double.IsNaN(_bias) && screenKey == _biasScreenKey;
        if (baseline) excessW -= _bias;

        string signature = string.Join("|", devices.Select(d => d.Id));
        if (signature != _signature)
        {
            // New set of devices: start from what we remember about them, then follow the measurement.
            _signature = signature;
            _ema = Sum(devices).Watts;
            _since = DateTime.UtcNow;
        }

        double cap = devices.Sum(d => MaxW(d.Kind));
        _ema += EmaAlpha * (Math.Clamp(excessW, 0, cap) - _ema);

        // Only learn a device's typical draw from a trustworthy measurement: a valid baseline, a steady
        // laptop, one device (otherwise we can't tell them apart), settled readings and an active user
        // (screen dimming would skew the leftover).
        if (baseline && steady && devices.Count == 1 && userActive && DateTime.UtcNow - _since > SettleTime)
        {
            var d = devices[0];
            double old = _settings.PortLearnedW.TryGetValue(d.Id, out var v) ? v : Typical(d.Kind);
            if (_settings.PortLearnedW.Count >= MaxRemembered && !_settings.PortLearnedW.ContainsKey(d.Id))
                _settings.PortLearnedW.Clear();
            _settings.PortLearnedW[d.Id] = Math.Clamp(old + LearnAlpha * (_ema - old), 0, MaxW(d.Kind));
            _changed();
        }

        double watts = _ema < DeadbandW ? 0 : _ema;
        return (watts, baseline ? PortsSource.MeasuredOnBattery : PortsSource.MeasuredNoBaseline);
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
            if (_settings.PortLearnedW.TryGetValue(d.Id, out var w)) total += Math.Min(w, MaxW(d.Kind));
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

    /// <summary>The most a laptop USB port realistically supplies to one device of this kind.</summary>
    private static double MaxW(PortDeviceKind kind) => kind switch
    {
        PortDeviceKind.Phone => 15.0,    // USB-C at 5 V × 3 A
        PortDeviceKind.Storage => 4.5,   // USB 3 bus power
        _ => 15.0,
    };
}
