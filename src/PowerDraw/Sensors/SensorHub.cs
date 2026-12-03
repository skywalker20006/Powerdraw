using PowerDraw.Model;

namespace PowerDraw.Sensors;

/// <summary>Polls every sensor once a second on a background thread and publishes a <see cref="PowerSnapshot"/>.</summary>
internal sealed class SensorHub : IDisposable
{
    private readonly AppSettings _settings;
    private readonly PowerEstimator _estimator;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private Task? _loop;

    private CpuSensor? _cpu;
    private NvidiaGpuSensor? _gpu;
    private BatterySensor? _battery;
    private ScreenSensor? _screen;
    private AsusFanSensor? _fans;
    private UsbPortSensor? _ports;

    public event Action<PowerSnapshot>? SnapshotReady;

    public PowerSnapshot? Latest { get; private set; }

    public SensorHub(AppSettings settings)
    {
        _settings = settings;
        _estimator = new PowerEstimator(settings);
    }

    public void Start()
    {
        _loop = Task.Run(async () =>
        {
            _cpu = new CpuSensor();
            _gpu = new NvidiaGpuSensor();
            _battery = new BatterySensor();
            _screen = new ScreenSensor();
            _fans = new AsusFanSensor();
            _ports = new UsbPortSensor();

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                try
                {
                    PowerSnapshot snap;
                    lock (_gate) snap = Sample();
                    Latest = snap;
                    SnapshotReady?.Invoke(snap);
                }
                catch (Exception ex)
                {
                    // A single bad sample must never kill the loop; just note the first one for the error report.
                    CrashLog.Note(ex, "Reading sensors");
                }
            }
            while (await timer.WaitForNextTickAsync(_cts.Token).ConfigureAwait(false));
        });
    }

    public void ResetCalibration()
    {
        lock (_gate) _estimator.ResetCalibration();
    }

    private PowerSnapshot Sample()
    {
        var cpu = _cpu!.Read();
        var gpu = _gpu!.Read(_settings.DontWakeGpu);
        var (onAc, adequate, battery) = _battery!.Read();
        var screen = _screen!.Read();
        var fans = _fans!.Read();
        var ports = _ports!.Read();
        return _estimator.Build(DateTime.Now, onAc, adequate, cpu, gpu, battery, screen, fans, ports, PowerEstimator.IsUserActive());
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(2000); } catch { }
        lock (_gate)
        {
            _estimator.Flush();
            _cpu?.Dispose();
            _gpu?.Dispose();
            _fans?.Dispose();
        }
        _cts.Dispose();
    }
}
