namespace PowerDraw.Model;

/// <summary>
/// Learns how the "platform" power (everything except CPU and discrete GPU) depends on things we can read:
///
///   platform ≈ base + screenSlope × brightness + fanCoef × fanLoad + highRefreshW × highRefresh
///
/// where brightness is 0..1, fanLoad = Σ (rpm / 1000)³ / 100 (fan power rises roughly with the cube of speed)
/// and highRefresh is 1 when the display runs above 75 Hz (e.g. 144 Hz), else 0.
///
/// It's trained only on battery, where platform = battery drain − CPU − GPU is measured. Fitting uses
/// ridge regression towards sensible priors, so with little variety in the data (e.g. brightness never changes)
/// the estimate stays close to typical laptop figures instead of going wild. Old data slowly fades out.
/// </summary>
internal sealed class PlatformModel
{
    public const int Features = 4;

    /// <summary>Panel electronics drawn even at minimum backlight. Not separable from the base, so fixed.</summary>
    public const double ScreenFloorW = 0.6;

    // Priors: base (overwritten per laptop), ~4 W of backlight at 100 %, ~2.5 W per fan at 6000 RPM,
    // ~1 W extra for a high refresh rate (panel and graphics both work harder).
    private static readonly double[] PriorMean = [12, 4.0, 1.2, 1.0];
    private static readonly double[] PriorWeight = [0.5, 30, 30, 30];

    private const double SampleWeight = 0.1;   // consecutive seconds are highly correlated
    private const double Forget = 0.9998;      // data half-life ≈ 1 hour of time on battery

    private readonly double[] _s = new double[Features * Features];
    private readonly double[] _t = new double[Features];
    private double _priorBase = PriorMean[0];

    public double[] Theta { get; } = (double[])PriorMean.Clone();

    public static double[] FeaturesFor(double? brightnessPct, double? refreshHz, IReadOnlyList<(string Name, int Rpm)>? fans)
    {
        double b = brightnessPct is { } pct ? pct / 100.0 : 0;
        double load = 0;
        if (fans is not null)
            foreach (var (_, rpm) in fans)
            {
                double k = rpm / 1000.0;
                load += k * k * k;
            }
        return [1, b, load / 100.0, IsHighRefresh(refreshHz) ? 1 : 0];
    }

    public static bool IsHighRefresh(double? hz) => hz is > 75;

    public double Predict(double[] x)
    {
        double sum = 0;
        for (int i = 0; i < Features; i++) sum += Theta[i] * x[i];
        return sum;
    }

    public double ScreenW(double brightnessPct, double? refreshHz) =>
        ScreenFloorW + Theta[1] * brightnessPct / 100.0 + (IsHighRefresh(refreshHz) ? Theta[3] : 0);

    public double FansW(double[] x) => Theta[2] * x[2];

    /// <summary>Total sample weight seen (≈ seconds × <see cref="SampleWeight"/>, with forgetting).</summary>
    public double DataWeight => _s[0];

    /// <summary>Standard deviation of feature <paramref name="i"/> across the training data (0 if unknown).</summary>
    public double Spread(int i)
    {
        double n = _s[0];
        if (n <= 1e-9) return 0;
        double mean = _s[i] / n;
        double meanSq = _s[i * Features + i] / n;
        return Math.Sqrt(Math.Max(0, meanSq - mean * mean));
    }

    public bool ScreenConfident => DataWeight > 30 && Spread(1) > 0.08;
    public bool FansConfident => DataWeight > 30 && Spread(2) > 0.05;

    public void Add(double[] x, double y)
    {
        for (int i = 0; i < Features; i++)
        {
            _t[i] = _t[i] * Forget + SampleWeight * x[i] * y;
            for (int j = 0; j < Features; j++)
                _s[i * Features + j] = _s[i * Features + j] * Forget + SampleWeight * x[i] * x[j];
        }
        Solve();
    }

    public void Load(AppSettings settings)
    {
        Array.Clear(_s);
        Array.Clear(_t);
        if (settings.ModelS is { Length: Features * Features } s && settings.ModelT is { Length: Features } t)
        {
            s.CopyTo(_s, 0);
            t.CopyTo(_t, 0);
        }
        else if (settings.ModelS is { Length: 9 } s3 && settings.ModelT is { Length: 3 } t3)
        {
            // Saved by the 3-feature version (before refresh rate): keep everything learned so far and start
            // the new refresh-rate feature with no data of its own.
            for (int i = 0; i < 3; i++)
            {
                _t[i] = t3[i];
                for (int j = 0; j < 3; j++) _s[i * Features + j] = s3[i * 3 + j];
            }
        }

        // Base prior: the laptop's previously learned single platform figure, minus a typical screen share.
        _priorBase = settings.ModelPriorBase ?? Math.Max(2, settings.PlatformW - ScreenFloorW - PriorMean[1] * 0.4);
        settings.ModelPriorBase = _priorBase;
        Solve();
    }

    public void Save(AppSettings settings)
    {
        settings.ModelS = (double[])_s.Clone();
        settings.ModelT = (double[])_t.Clone();
        settings.ModelPriorBase = _priorBase;
    }

    public void Reset(AppSettings settings)
    {
        settings.ModelS = null;
        settings.ModelT = null;
        settings.ModelPriorBase = null;
        settings.PlatformW = new AppSettings().PlatformW;
        Load(settings);
    }

    private void Solve()
    {
        var a = new double[Features * Features];
        var b = new double[Features];
        for (int i = 0; i < Features; i++)
        {
            double mu = i == 0 ? _priorBase : PriorMean[i];
            b[i] = _t[i] + PriorWeight[i] * mu;
            for (int j = 0; j < Features; j++)
                a[i * Features + j] = _s[i * Features + j] + (i == j ? PriorWeight[i] : 0);
        }

        if (!SolveLinear(a, b)) return;
        Theta[0] = Math.Clamp(b[0], 1, 80);
        Theta[1] = Math.Clamp(b[1], 0, 20);
        Theta[2] = Math.Clamp(b[2], 0, 10);
        Theta[3] = Math.Clamp(b[3], 0, 5);
    }

    /// <summary>Gaussian elimination with partial pivoting; solution is left in <paramref name="b"/>.</summary>
    private static bool SolveLinear(double[] a, double[] b)
    {
        const int n = Features;
        for (int col = 0; col < n; col++)
        {
            int pivot = col;
            for (int r = col + 1; r < n; r++)
                if (Math.Abs(a[r * n + col]) > Math.Abs(a[pivot * n + col])) pivot = r;
            if (Math.Abs(a[pivot * n + col]) < 1e-12) return false;
            if (pivot != col)
            {
                for (int k = 0; k < n; k++) (a[col * n + k], a[pivot * n + k]) = (a[pivot * n + k], a[col * n + k]);
                (b[col], b[pivot]) = (b[pivot], b[col]);
            }
            for (int r = col + 1; r < n; r++)
            {
                double f = a[r * n + col] / a[col * n + col];
                for (int k = col; k < n; k++) a[r * n + k] -= f * a[col * n + k];
                b[r] -= f * b[col];
            }
        }
        for (int r = n - 1; r >= 0; r--)
        {
            double sum = b[r];
            for (int k = r + 1; k < n; k++) sum -= a[r * n + k] * b[k];
            b[r] = sum / a[r * n + r];
        }
        return true;
    }
}
