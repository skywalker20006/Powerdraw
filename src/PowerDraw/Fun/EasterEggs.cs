using PowerDraw.Model;
using Windows.System;

namespace PowerDraw.Fun;

/// <summary>
/// Hidden extras. Purely cosmetic: nothing here changes, hides or delays a real reading.
/// Everything lives on the UI thread (input, snapshots and drawing all happen there).
/// </summary>
internal sealed class EasterEggs
{
    private static readonly VirtualKey[] Konami =
    [
        VirtualKey.Up, VirtualKey.Up, VirtualKey.Down, VirtualKey.Down,
        VirtualKey.Left, VirtualKey.Right, VirtualKey.Left, VirtualKey.Right,
        VirtualKey.B, VirtualKey.A,
    ];

    private static readonly TimeSpan OverloadDuration = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TeslaDuration = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan CoreClickWindow = TimeSpan.FromSeconds(2);

    private readonly List<VirtualKey> _keys = new();
    private string _typed = "";
    private readonly Queue<DateTime> _coreClicks = new();
    private DateTime? _lastSnapshot;
    private bool _gigawattsShown, _over9000Shown, _newYearShown;

    // Drake references (song titles only).
    private static readonly TimeSpan SixGodDuration = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PlugInCooldown = TimeSpan.FromMinutes(10);
    private bool? _wasOnAc;
    private bool _sawBottom, _bottomShown, _takeCareShown, _lateNightShown;
    private DateTime _lastGoingHome = DateTime.MinValue;
    private HashSet<string>? _phones;

    public DateTime SixGodUntil { get; private set; } = DateTime.MinValue;
    public bool SixGodActive => DateTime.UtcNow < SixGodUntil;
    public event Action? SixGodStarted;

    public DateTime OverloadUntil { get; private set; } = DateTime.MinValue;
    public DateTime TeslaUntil { get; private set; } = DateTime.MinValue;
    public bool Matrix { get; private set; }
    public bool DebugHud { get; private set; }

    /// <summary>Joules used since launch (integrated from total system draw).</summary>
    public double SessionJoules { get; private set; }

    /// <summary>Lines shown by the debug HUD; filled in by the window once a second.</summary>
    public string DebugText { get; set; } = "";

    public bool OverloadActive => DateTime.UtcNow < OverloadUntil;
    public bool TeslaActive => DateTime.UtcNow < TeslaUntil;

    public event Action? OverloadStarted;
    public event Action? TeslaStarted;
    public event Action? Overcharge;
    public event Action<bool>? MatrixChanged;
    public event Action<string>? Toast;

    // ------------------------------------------------------------------ input

    public void OnKey(VirtualKey key, bool ctrl, bool shift)
    {
        if (ctrl && shift && key == VirtualKey.D)
        {
            DebugHud = !DebugHud;
            return;
        }
        if (ctrl) return;

        _keys.Add(key);
        if (_keys.Count > Konami.Length) _keys.RemoveAt(0);
        if (_keys.SequenceEqual(Konami))
        {
            _keys.Clear();
            OverloadUntil = DateTime.UtcNow + OverloadDuration;
            OverloadStarted?.Invoke();
        }

        if (key is >= VirtualKey.A and <= VirtualKey.Z)
        {
            _typed = (_typed + (char)('a' + (key - VirtualKey.A)));
            if (_typed.Length > 12) _typed = _typed[^12..];

            if (_typed.EndsWith("tesla", StringComparison.Ordinal))
            {
                _typed = "";
                TeslaUntil = DateTime.UtcNow + TeslaDuration;
                TeslaStarted?.Invoke();
            }
            else if (_typed.EndsWith("matrix", StringComparison.Ordinal))
            {
                _typed = "";
                Matrix = !Matrix;
                MatrixChanged?.Invoke(Matrix);
            }
            else if (_typed.EndsWith("drizzy", StringComparison.Ordinal))
            {
                _typed = "";
                SixGodUntil = DateTime.UtcNow + SixGodDuration;
                SixGodStarted?.Invoke();
            }
        }
    }

    /// <summary>Five clicks on the core within two seconds overcharges it.</summary>
    public void OnCoreClick()
    {
        var now = DateTime.UtcNow;
        _coreClicks.Enqueue(now);
        while (_coreClicks.Count > 0 && now - _coreClicks.Peek() > CoreClickWindow) _coreClicks.Dequeue();
        if (_coreClicks.Count >= 5)
        {
            _coreClicks.Clear();
            Overcharge?.Invoke();
        }
    }

    // ------------------------------------------------------------------ readings

    public void OnSnapshot(PowerSnapshot s)
    {
        if (_lastSnapshot is { } last)
        {
            double dt = Math.Clamp((s.Time - last).TotalSeconds, 0, 5);
            SessionJoules += s.SystemW * dt;
        }
        _lastSnapshot = s.Time;

        if (!_gigawattsShown && s.SystemW >= 121)
        {
            _gigawattsShown = true;
            Toast?.Invoke("1.21 gigawatts?! …no, 121 watts. Close enough.");
        }

        if (!_over9000Shown && SessionJoules > 9000)
        {
            _over9000Shown = true;
            Toast?.Invoke("IT'S OVER 9000! (joules used since launch)");
        }

        if (!_newYearShown && IsNewYearMoment(LocalNow()))
        {
            _newYearShown = true;
            Toast?.Invoke("Happy New Year ⚡");
        }

        DrakeMoments(s);
    }

    /// <summary>Song-title nods, tied to real battery, charger and USB events.</summary>
    private void DrakeMoments(PowerSnapshot s)
    {
        double? pct = s.Battery?.Percent;

        // "Hold On, We're Going Home": plugged in while the battery is under 40 %.
        if (_wasOnAc == false && s.OnAc && pct is < 40 && DateTime.UtcNow - _lastGoingHome > PlugInCooldown)
        {
            _lastGoingHome = DateTime.UtcNow;
            Toast?.Invoke("Hold On, We're Going Home 🔌");
        }

        // "Take Care": on battery and dropping under 30 % (once per discharge).
        if (!s.OnAc && pct is < 30 && !_takeCareShown)
        {
            _takeCareShown = true;
            Toast?.Invoke($"Take Care 🔋 {pct:0}% left");
        }
        if (s.OnAc) _takeCareShown = false;

        // "Started From the Bottom": seen under 20 %, then charged back up until the battery stops charging
        // (charge limit / bypass) or is full.
        if (pct is < 20) _sawBottom = true;
        if (_sawBottom && !_bottomShown && s.OnAc && pct is >= 50 &&
            (s.Mode == PowerMode.AcBypass || pct >= 99))
        {
            _bottomShown = true;
            Toast?.Invoke("Started From the Bottom 🔋");
        }

        // "Hotline Bling": a phone was plugged into a USB port (not ones already connected at launch).
        var phones = s.Ports?.Phones ?? [];
        if (_phones is not null)
        {
            var newPhone = phones.FirstOrDefault(p => !_phones.Contains(p));
            if (newPhone is not null) Toast?.Invoke($"Hotline Bling 📱 {newPhone} connected");
        }
        _phones = new HashSet<string>(phones);

        // "Marvins Room": using PowerDraw between 1 and 5 AM.
        var local = LocalNow();
        if (!_lateNightShown && local.Hour is >= 1 and < 5)
        {
            _lateNightShown = true;
            Toast?.Invoke("Marvins Room hours 🌙 Maybe get some sleep.");
        }

        _wasOnAc = s.OnAc;
    }

    /// <summary>"Nothing Was the Same": after the calibration is reset.</summary>
    public void OnCalibrationReset() => Toast?.Invoke("Nothing Was the Same.");

    // ------------------------------------------------------------------ dates

    public static DateTime LocalNow() => DateTime.Now;

    public static bool IsTeslaBirthday(DateTime local) => local.Month == 7 && local.Day == 10;

    public static bool IsPiDay(DateTime local) => local.Month == 3 && local.Day == 14;

    /// <summary>The first minute of January 1st.</summary>
    public static bool IsNewYearMoment(DateTime local) => local is { Month: 1, Day: 1, Hour: 0, Minute: 0 };

    // ------------------------------------------------------------------ release codenames

    private static readonly string[] Codenames = ["Spark", "Arc", "Surge", "Static", "Plasma", "Ion", "Volt", "Flux", "Storm"];

    /// <summary>0.1 Spark, 0.2 Arc, … 0.9 Storm, 1.0+ Lightning.</summary>
    public static string Codename(Version v) =>
        v.Major >= 1 ? "Lightning" : v.Minor is >= 1 and <= 9 ? Codenames[v.Minor - 1] : "Prototype";
}
