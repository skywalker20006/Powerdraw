namespace PowerDraw.Model;

/// <summary>Average, peak and minimum of one reading over a session (time-weighted).</summary>
public sealed record Stat(double Avg, double Peak, double Min)
{
    public static Stat? Of(IReadOnlyList<RecordSample> samples, IReadOnlyList<double> dt, Func<RecordSample, double?> get)
    {
        double sum = 0, time = 0, peak = double.MinValue, min = double.MaxValue;
        for (int i = 0; i < samples.Count; i++)
        {
            if (get(samples[i]) is not { } v || !double.IsFinite(v)) continue;
            sum += v * dt[i];
            time += dt[i];
            peak = Math.Max(peak, v);
            min = Math.Min(min, v);
        }
        return time > 0 ? new Stat(sum / time, peak, min) : null;
    }
}

/// <summary>Where a session's energy went: one slice of the breakdown.</summary>
public sealed record EnergySlice(string Name, double Wh, double Share);

/// <summary>Everything the session report shows, worked out from a recording.</summary>
public sealed class SessionStats
{
    /// <summary>Gaps longer than this (sleep, hibernate, a stalled sample) don't count as recorded time.</summary>
    private const double MaxGapSeconds = 5;

    public int SampleCount { get; }
    public DateTime Start { get; }
    public DateTime End { get; }
    /// <summary>Time actually recorded (sleep and other gaps left out).</summary>
    public TimeSpan Duration { get; }

    public Stat? System { get; }
    public Stat? Cpu { get; }
    public Stat? Gpu { get; }
    public Stat? Platform { get; }
    public Stat? Charger { get; }
    public Stat? Usb { get; }
    /// <summary>Highest system draw averaged over 30 seconds: what a sustained load really pulls.</summary>
    public double SustainedPeakW { get; }

    public Stat? CpuLoad { get; }
    public Stat? CpuClock { get; }
    public Stat? GpuLoad { get; }
    public Stat? GpuTemp { get; }
    public Stat? GpuClock { get; }
    public double GpuAwakeShare { get; }
    public bool HasGpu { get; }
    public bool HasCpuPower { get; }

    public double SystemWh { get; }
    public double ChargerWh { get; }
    public double BatteryDrainedWh { get; }
    public double BatteryChargedWh { get; }
    public double? BatteryStartPct { get; }
    public double? BatteryEndPct { get; }
    public IReadOnlyList<EnergySlice> Breakdown { get; }

    /// <summary>Share of recorded time spent in each power mode (only modes that occurred).</summary>
    public IReadOnlyList<(PowerMode Mode, double Share)> Modes { get; }
    /// <summary>Share of time where the total was estimated rather than measured (on AC).</summary>
    public double EstimatedShare { get; }

    public double ChargerRatingW { get; }
    /// <summary>Share of time on AC where the charger was above 90% of its rating, or the battery had to help.</summary>
    public double ChargerMaxedShare { get; }

    /// <summary>Per-sample seconds, for charts that want to skip gaps.</summary>
    public IReadOnlyList<double> Dt { get; }
    public IReadOnlyList<RecordSample> Samples { get; }

    public SessionStats(IReadOnlyList<RecordSample> s)
    {
        Samples = s;
        SampleCount = s.Count;
        if (s.Count == 0)
        {
            Dt = [];
            Breakdown = [];
            Modes = [];
            return;
        }

        Start = s[0].Time;
        End = s[^1].Time;

        // Each sample stands for the second before it; the first one for a nominal second.
        var dt = new double[s.Count];
        dt[0] = 1;
        for (int i = 1; i < s.Count; i++)
        {
            double gap = (s[i].Time - s[i - 1].Time).TotalSeconds;
            dt[i] = gap > 0 && gap <= MaxGapSeconds ? gap : 1;
        }
        Dt = dt;
        double total = dt.Sum();
        Duration = TimeSpan.FromSeconds(total);

        System = Stat.Of(s, dt, x => x.SystemW);
        Cpu = Stat.Of(s, dt, x => x.CpuW);
        Gpu = Stat.Of(s, dt, x => x.GpuW);
        Platform = Stat.Of(s, dt, x => x.PlatformW);
        Usb = Stat.Of(s, dt, x => x.UsbW);
        Charger = Stat.Of(s, dt, x => x.Mode == PowerMode.Battery ? null : x.ChargerW);
        CpuLoad = Stat.Of(s, dt, x => x.CpuLoadPct);
        CpuClock = Stat.Of(s, dt, x => x.CpuMHz);
        GpuLoad = Stat.Of(s, dt, x => x.GpuLoadPct);
        GpuTemp = Stat.Of(s, dt, x => x.GpuTempC);
        GpuClock = Stat.Of(s, dt, x => x.GpuMHz);
        HasGpu = s.Any(x => x.GpuW is not null);
        HasCpuPower = s.Any(x => x.CpuW is not null);
        GpuAwakeShare = HasGpu ? Weighted(s, dt, x => x.GpuAwake) / total : 0;

        // Sustained peak: best 30-second window of system draw.
        double best = 0, windowSum = 0, windowTime = 0;
        for (int i = 0, j = 0; i < s.Count; i++)
        {
            windowSum += s[i].SystemW * dt[i];
            windowTime += dt[i];
            while (windowTime - dt[j] >= 30) { windowSum -= s[j].SystemW * dt[j]; windowTime -= dt[j]; j++; }
            if (windowTime >= Math.Min(30, total) - 1e-6) best = Math.Max(best, windowSum / windowTime);
        }
        SustainedPeakW = best;

        double Wh(Func<RecordSample, double> get)
        {
            double j = 0;
            for (int i = 0; i < s.Count; i++) j += Math.Max(0, get(s[i])) * dt[i];
            return j / 3600;
        }

        SystemWh = Wh(x => x.SystemW);
        ChargerWh = Wh(x => x.ChargerW);
        BatteryDrainedWh = Wh(x => -x.BatteryFlowW);
        BatteryChargedWh = Wh(x => x.BatteryFlowW);
        BatteryStartPct = s.FirstOrDefault(x => x.BatteryPct is not null).BatteryPct;
        BatteryEndPct = s.LastOrDefault(x => x.BatteryPct is not null).BatteryPct;

        // System = CPU + GPU + screen + fans + other + USB, so the slices add up to the total.
        var slices = new (string Name, double Wh)[]
        {
            ("CPU", Wh(x => x.CpuW ?? 0)),
            ("GPU", Wh(x => x.GpuW ?? 0)),
            ("Screen", Wh(x => x.ScreenW)),
            ("Fans", Wh(x => x.FansW)),
            ("Other", Wh(x => x.OtherW)),
            ("USB ports", Wh(x => x.UsbW)),
        };
        double sliceSum = Math.Max(1e-9, slices.Sum(x => x.Wh));
        Breakdown = slices.Where(x => x.Wh / sliceSum >= 0.005).Select(x => new EnergySlice(x.Name, x.Wh, x.Wh / sliceSum)).ToList();

        Modes = Enum.GetValues<PowerMode>()
            .Select(m => (m, Weighted(s, dt, x => x.Mode == m) / total))
            .Where(x => x.Item2 > 0)
            .ToList();
        EstimatedShare = Weighted(s, dt, x => !x.SystemMeasured) / total;

        ChargerRatingW = s[^1].ChargerRatingW;
        double acTime = Weighted(s, dt, x => x.Mode != PowerMode.Battery);
        ChargerMaxedShare = acTime > 0
            ? Weighted(s, dt, x => x.Mode == PowerMode.AcAssist || x.Mode != PowerMode.Battery && x.ChargerW >= 0.9 * x.ChargerRatingW) / acTime
            : 0;
    }

    private static double Weighted(IReadOnlyList<RecordSample> s, double[] dt, Func<RecordSample, bool> pred)
    {
        double t = 0;
        for (int i = 0; i < s.Count; i++) if (pred(s[i])) t += dt[i];
        return t;
    }
}
