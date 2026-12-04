using System.Globalization;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using PowerDraw.Model;
using Windows.Foundation;
using Windows.UI;

namespace PowerDraw.Rendering;

/// <summary>Rolling 5-minute chart of system, charger, CPU, GPU and battery power. One sample a second; redrawn once per sample.</summary>
internal sealed class HistoryRenderer : IDisposable
{
    private const int Capacity = 300;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly (string Name, Color Color, Func<PowerSnapshot, double> Get)[] _series =
    [
        ("SYSTEM", Palette.Core, s => s.SystemW),
        ("CHARGER", Palette.Charger, s => s.ChargerW),
        ("CPU", Palette.Cpu, s => s.Cpu?.PackageW ?? 0),
        ("GPU", Palette.Gpu, s => s.Gpu is { Awake: true } g ? g.PowerW ?? 0 : 0),
        ("BATTERY", Palette.BatteryCharge, s => s.BatteryFlowW),
    ];

    private readonly Queue<PowerSnapshot> _samples = new();
    private GaussianBlurEffect? _blur;
    private CanvasTextFormat? _axisFmt, _legendFmt, _timeFmt;

    /// <summary>Hidden "matrix" theme.</summary>
    public bool Green { get; set; }

    private Color Tint(Color c) => Green ? Palette.Greenify(c) : c;

    public void Add(PowerSnapshot s)
    {
        _samples.Enqueue(s);
        while (_samples.Count > Capacity) _samples.Dequeue();
    }

    public void Draw(CanvasDrawingSession ds, ICanvasResourceCreator rc, Size size)
    {
        if (_disposed) return; // a frame queued just before the window closed
        _blur ??= new GaussianBlurEffect { BlurAmount = 5f, BorderMode = EffectBorderMode.Soft };
        _axisFmt ??= new CanvasTextFormat { FontFamily = "Bahnschrift", FontSize = 11, HorizontalAlignment = CanvasHorizontalAlignment.Right, VerticalAlignment = CanvasVerticalAlignment.Center };
        _legendFmt ??= new CanvasTextFormat { FontFamily = "Bahnschrift", FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        _timeFmt ??= new CanvasTextFormat { FontFamily = "Bahnschrift", FontSize = 11 };

        float w = (float)size.Width, h = (float)size.Height;
        ds.Clear(Color.FromArgb(0, 0, 0, 0));
        if (w < 80 || h < 60) return;

        const float left = 50, right = 12, top = 30, bottom = 26;
        float pw = w - left - right, ph = h - top - bottom;

        var samples = _samples.ToArray();
        double max = 20, min = 0;
        foreach (var s in samples)
            foreach (var (_, _, get) in _series)
            {
                double v = get(s);
                max = Math.Max(max, v);
                min = Math.Min(min, v);
            }
        max = NiceCeiling(max * 1.1);
        min = min < 0 ? -NiceCeiling(-min * 1.1) : 0;
        double range = max - min;

        float Y(double v) => top + ph * (float)(1 - (v - min) / range);
        float X(int i) => left + pw * (i + Capacity - samples.Length) / (Capacity - 1f);

        // Grid + axis labels.
        double step = NiceStep(range / 4);
        for (double v = Math.Ceiling(min / step) * step; v <= max + 1e-6; v += step)
        {
            float y = Y(v);
            ds.DrawLine(left, y, w - right, y, Tint(Math.Abs(v) < 1e-6 ? Palette.Dim.WithAlpha(0.5f) : Palette.Grid), 1);
            ds.DrawText((Math.Abs(v) < 1e-6 ? 0 : v).ToString("0", Inv) + " W", new Rect(0, y - 8, left - 8, 16), Palette.Dim, _axisFmt);
        }

        // Time axis: one sample a second, so the chart spans the last five minutes, with "now" at the right edge.
        for (int m = 0; m <= Capacity / 60; m++)
        {
            float x = left + pw * (1 - m * 60f / (Capacity - 1f));
            x = Math.Max(x, left);
            if (m > 0) ds.DrawLine(x, top, x, h - bottom, Tint(Palette.Grid), 1);
            string label = m == 0 ? "now" : $"{m} min ago";
            using var layout = new CanvasTextLayout(rc, label, _timeFmt, 200, 20);
            float tw = (float)layout.LayoutBounds.Width;
            float tx = Math.Clamp(x - tw / 2, left, w - right - tw);
            ds.DrawTextLayout(layout, tx, h - bottom + 6, Palette.Dim);
        }

        // Charger limit, when the chart scale gets near it.
        var latest = samples.Length > 0 ? samples[^1] : null;
        if (latest is { OnAc: true } && latest.ChargerRatingW <= max)
        {
            float y = Y(latest.ChargerRatingW);
            using var dash = new CanvasStrokeStyle { DashStyle = CanvasDashStyle.Dash };
            ds.DrawLine(left, y, w - right, y, Palette.Hot.WithAlpha(0.7f), 1, dash);
        }

        // Legend.
        float lx = left;
        foreach (var (name, color, get) in _series)
        {
            ds.FillCircle(lx + 4, 12, 3.5f, Tint(color));
            string label = latest is null ? name : $"{name} {get(latest).ToString("0.0", Inv)} W";
            using var layout = new CanvasTextLayout(rc, label, _legendFmt, 300, 20);
            ds.DrawTextLayout(layout, lx + 12, 4, Palette.Text.WithAlpha(0.85f));
            lx += 12 + (float)layout.LayoutBounds.Width + 18;
        }

        // What the chart shows, at the top right.
        using (var caption = new CanvasTextLayout(rc, "WATTS · LAST 5 MINUTES", _timeFmt, 300, 20))
        {
            float cw = (float)caption.LayoutBounds.Width;
            if (w - right - cw > lx) ds.DrawTextLayout(caption, w - right - cw, 4, Palette.Dim);
        }

        if (samples.Length < 2) return;

        using var glow = new CanvasCommandList(rc);
        using (var g = glow.CreateDrawingSession())
        {
            foreach (var (_, color, get) in _series)
            {
                using var pb = new CanvasPathBuilder(rc);
                pb.BeginFigure(new Vector2(X(0), Y(get(samples[0]))));
                for (int i = 1; i < samples.Length; i++) pb.AddLine(new Vector2(X(i), Y(get(samples[i]))));
                pb.EndFigure(CanvasFigureLoop.Open);
                using var geo = CanvasGeometry.CreatePath(pb);
                g.DrawGeometry(geo, Tint(color).WithAlpha(0.9f), 1.6f);
            }
        }
        _blur.Source = glow;
        ds.Blend = CanvasBlend.Add;
        ds.DrawImage(_blur);
        ds.DrawImage(glow);
        ds.Blend = CanvasBlend.SourceOver;
    }

    private static double NiceStep(double raw)
    {
        double mag = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(raw, 1e-6))));
        double n = raw / mag;
        return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * mag;
    }

    private static double NiceCeiling(double v) => Math.Ceiling(v / NiceStep(v / 4)) * NiceStep(v / 4);

    private bool _disposed;

    public void Dispose()
    {
        _disposed = true;
        _blur?.Dispose();
        _axisFmt?.Dispose();
        _legendFmt?.Dispose();
        _timeFmt?.Dispose();
    }
}
