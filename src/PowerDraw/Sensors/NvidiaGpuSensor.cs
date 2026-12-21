using System.Runtime.InteropServices;
using PowerDraw.Model;

namespace PowerDraw.Sensors;

/// <summary>
/// NVIDIA GPU power, limits, temperature, load and clocks via NVML (nvml.dll, installed with the NVIDIA driver).
///
/// On hybrid-graphics laptops the discrete GPU powers off when idle. Every NVML call made while it sleeps wakes it
/// for about a second, nvmlShutdown included (measured on an RTX 4070 laptop); an open NVML session that isn't
/// being called doesn't. Waking it every second costs ~20 W on battery, so this sensor:
///  * checks the GPU's power state through Plug and Play first (doesn't wake it) and makes no NVML call while it sleeps;
///  * only starts reading once the GPU has stayed awake a few seconds, i.e. something else is using it. Brief wakes
///    (Windows checking on it, an app listing the GPUs) are over before then, and reading during one would extend it;
///  * keeps the NVML session open instead of closing it when the GPU sleeps, since closing it wakes the GPU again;
///  * stops sampling for a while after the GPU has been idle for a few seconds, giving it a chance to sleep.
/// </summary>
internal sealed unsafe class NvidiaGpuSensor : IDisposable
{
    private const int NVML_SUCCESS = 0;
    private const int IdleSamplesBeforeBackoff = 5;
    private const int AwakeSamplesBeforeReading = 3;
    private static readonly TimeSpan BackoffDuration = TimeSpan.FromSeconds(20);

    private IntPtr _lib;
    private bool _initialized;
    private IntPtr _device;
    private string _name = "NVIDIA GPU";
    private double? _maxLimitW;
    private int _idleSamples;
    private int _awakeSamples;
    private DateTime _backoffUntil = DateTime.MinValue;
    private GpuReading? _last;

    private delegate* unmanaged<int> _init;
    private delegate* unmanaged<int> _shutdown;
    private delegate* unmanaged<uint, IntPtr*, int> _getHandleByIndex;
    private delegate* unmanaged<IntPtr, byte*, uint, int> _getName;
    private delegate* unmanaged<IntPtr, uint*, int> _getPowerUsage;
    private delegate* unmanaged<IntPtr, uint*, int> _getEnforcedLimit;
    private delegate* unmanaged<IntPtr, uint*, uint*, int> _getLimitConstraints;
    private delegate* unmanaged<IntPtr, int, uint*, int> _getTemperature;
    private delegate* unmanaged<IntPtr, uint*, int> _getUtilization;
    private delegate* unmanaged<IntPtr, int, uint*, int> _getClock;

    /// <summary>True if an NVIDIA driver with NVML is installed.</summary>
    public bool Available { get; }

    public NvidiaGpuSensor()
    {
        Available = LoadLibrary();
    }

    public GpuReading? Read(bool dontWake)
    {
        if (!Available) return null;

        var (state, pnpName) = DevicePowerState.GetDisplayAdapterState("VEN_10DE");
        if (!_initialized && _last is null && pnpName is not null) _name = pnpName;
        bool asleep = state is DevicePowerState.State.D3 or DevicePowerState.State.D2 or DevicePowerState.State.D1;

        if (dontWake && asleep)
        {
            // No Shutdown() here: nvmlShutdown would wake the GPU we're trying to leave alone.
            _idleSamples = 0;
            _awakeSamples = 0;
            _backoffUntil = DateTime.MinValue;
            return _last = new GpuReading(_name, false, 0, _last?.LimitW, _maxLimitW, null, 0, null, null, "Asleep · powered off");
        }

        if (dontWake && DateTime.UtcNow < _backoffUntil)
        {
            // Idle and giving the GPU a chance to power down; keep showing the last idle values.
            var l = _last;
            return new GpuReading(_name, true, l?.PowerW, l?.LimitW, _maxLimitW, l?.TemperatureC, 0, null, null, "Idle · letting it sleep");
        }

        if (dontWake && ++_awakeSamples < AwakeSamplesBeforeReading)
        {
            // Just woke up. Wait to see whether something is really using it or it's about to drop back to sleep.
            var l = _last;
            return new GpuReading(_name, true, l?.PowerW, l?.LimitW, _maxLimitW, l?.TemperatureC, 0, null, null, "Waking up");
        }

        if (!EnsureInitialized()) return new GpuReading(_name, !asleep, null, null, null, null, null, null, null, "NVML unavailable");

        uint mw = 0, limit = 0, temp = 0, core = 0, mem = 0;
        uint* util = stackalloc uint[2];

        double? power = _getPowerUsage(_device, &mw) == NVML_SUCCESS ? mw / 1000.0 : null;
        double? limitW = _getEnforcedLimit(_device, &limit) == NVML_SUCCESS ? limit / 1000.0 : null;
        double? tempC = _getTemperature(_device, 0, &temp) == NVML_SUCCESS ? temp : null;
        double? utilPct = _getUtilization(_device, util) == NVML_SUCCESS ? util[0] : null;
        double? coreMhz = _getClock(_device, 0, &core) == NVML_SUCCESS ? core : null;
        double? memMhz = _getClock(_device, 2, &mem) == NVML_SUCCESS ? mem : null;

        // NVML occasionally returns a nonsense power value (e.g. hundreds of watts on a 140 W laptop GPU),
        // typically right as the GPU wakes. Drop anything well above the card's own maximum limit.
        double plausibleMax = (_maxLimitW ?? limitW ?? 250) * 1.25;
        if (power is > 0 && power > plausibleMax) power = _last?.PowerW;

        if (power is null && tempC is null)
        {
            // Device handle went stale (driver reset, GPU hot-unplugged by the firmware...). Re-init next time.
            Shutdown();
            return new GpuReading(_name, !asleep, null, null, _maxLimitW, null, null, null, null, "No data");
        }

        _last = new GpuReading(_name, true, power, limitW, _maxLimitW, tempC, utilPct, coreMhz, memMhz, "Active");

        if (dontWake && utilPct is 0.0)
        {
            if (++_idleSamples >= IdleSamplesBeforeBackoff)
            {
                // Stop calling NVML; the session stays open (closing it would wake the GPU once more).
                _idleSamples = 0;
                _backoffUntil = DateTime.UtcNow + BackoffDuration;
            }
        }
        else
        {
            _idleSamples = 0;
        }

        return _last;
    }

    private bool LoadLibrary()
    {
        string[] candidates =
        [
            "nvml.dll",
            Path.Combine(Environment.SystemDirectory, "nvml.dll"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll"),
        ];
        foreach (var path in candidates)
        {
            if (NativeLibrary.TryLoad(path, out _lib)) break;
        }
        if (_lib == IntPtr.Zero) return false;

        try
        {
            _init = (delegate* unmanaged<int>)NativeLibrary.GetExport(_lib, "nvmlInit_v2");
            _shutdown = (delegate* unmanaged<int>)NativeLibrary.GetExport(_lib, "nvmlShutdown");
            _getHandleByIndex = (delegate* unmanaged<uint, IntPtr*, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetHandleByIndex_v2");
            _getName = (delegate* unmanaged<IntPtr, byte*, uint, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetName");
            _getPowerUsage = (delegate* unmanaged<IntPtr, uint*, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetPowerUsage");
            _getEnforcedLimit = (delegate* unmanaged<IntPtr, uint*, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetEnforcedPowerLimit");
            _getLimitConstraints = (delegate* unmanaged<IntPtr, uint*, uint*, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetPowerManagementLimitConstraints");
            _getTemperature = (delegate* unmanaged<IntPtr, int, uint*, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetTemperature");
            _getUtilization = (delegate* unmanaged<IntPtr, uint*, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetUtilizationRates");
            _getClock = (delegate* unmanaged<IntPtr, int, uint*, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetClockInfo");
            return true;
        }
        catch
        {
            NativeLibrary.Free(_lib);
            _lib = IntPtr.Zero;
            return false;
        }
    }

    private bool EnsureInitialized()
    {
        if (_initialized) return true;
        if (_init() != NVML_SUCCESS) return false;

        IntPtr dev;
        if (_getHandleByIndex(0, &dev) != NVML_SUCCESS)
        {
            _shutdown();
            return false;
        }
        _device = dev;
        _initialized = true;

        byte* name = stackalloc byte[96];
        if (_getName(_device, name, 96) == NVML_SUCCESS)
            _name = Marshal.PtrToStringUTF8((IntPtr)name) ?? _name;

        uint min, max;
        if (_getLimitConstraints(_device, &min, &max) == NVML_SUCCESS && max > 0)
            _maxLimitW = max / 1000.0;

        return true;
    }

    private void Shutdown()
    {
        if (!_initialized) return;
        _shutdown();
        _initialized = false;
        _device = IntPtr.Zero;
    }

    public void Dispose()
    {
        Shutdown();
        if (_lib != IntPtr.Zero)
        {
            NativeLibrary.Free(_lib);
            _lib = IntPtr.Zero;
        }
    }
}
