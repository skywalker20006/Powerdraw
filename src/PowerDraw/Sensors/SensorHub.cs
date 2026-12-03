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
    private AmdGpuSensor? _amd;
    private BatterySensor? _battery;
    private ScreenSensor? _screen;
    private AsusFanSensor? _fans;
    private UsbPortSensor? _ports;

    public event Action<PowerSnapshot>? SnapshotReady;

    public PowerSnapshot? Latest { get; private set; }

    /// <summary>What was found on this laptop. Null until the sensors have started and taken a first reading.</summary>
    public SensorStatus? Status { get; private set; }

    /// <summary>The CPU estimate has learned enough on battery to be trusted (only meaningful while estimating).</summary>
    public bool CpuEstimateConfident { get { lock (_gate) return _estimator.CpuEstimateConfident; } }

    // For testing on hardware that has these sensors: POWERDRAW_SIMULATE=nocpu,nogpu,nofans hides them.
    private static readonly string? Simulate = Environment.GetEnvironmentVariable("POWERDRAW_SIMULATE")?.ToLowerInvariant();
    private static bool Hide(string what) => Simulate?.Contains(what) == true;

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
            // AMD's library is only loaded on laptops without an NVIDIA GPU.
            if (!_gpu.Available) _amd = new AmdGpuSensor();
            _battery = new BatterySensor();
            _screen = new ScreenSensor();
            _fans = new AsusFanSensor();
            _ports = new UsbPortSensor();
            bool cpuPower = _cpu.HasPower && !Hide("nocpu");
            lock (_gate) _estimator.SetCpuPowerReported(cpuPower);
            var adapters = HardwareInfo.DisplayAdapters();
            bool statusSet = false;

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                try
                {
                    PowerSnapshot snap;
                    lock (_gate) snap = Sample();
                    Latest = snap;
                    if (!statusSet)
                    {
                        Status = new SensorStatus(snap.Cpu?.Name ?? "CPU", cpuPower, snap.Cpu?.UtilizationPct is not null,
                            Hide("nogpu") ? null : _gpu.Available ? snap.Gpu?.Name ?? "NVIDIA GPU" : _amd?.Card?.Name,
                            Hide("nogpu") ? null : _gpu.Available ? "NVIDIA's driver (NVML)" : _amd?.Available == true ? "AMD's driver (ADL)" : null,
                            adapters, Hide("nofans") ? 0 : _fans.Count, snap.Battery is not null, snap.Screen is not null,
                            CrashLog.LaptopModel(), Simulate);
                        statusSet = true;
                    }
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
        if (Hide("nocpu")) cpu = cpu with { PackageW = null, CoresW = null, GraphicsW = null, DramW = null };
        var gpu = Hide("nogpu") ? null : _gpu!.Available ? _gpu.Read(_settings.DontWakeGpu) : _amd?.Read(_settings.DontWakeGpu);
        var (onAc, adequate, battery) = _battery!.Read();
        var screen = _screen!.Read();
        var fans = Hide("nofans") ? null : _fans!.Read();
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
            _amd?.Dispose();
            _fans?.Dispose();
        }
        _cts.Dispose();
    }
}
