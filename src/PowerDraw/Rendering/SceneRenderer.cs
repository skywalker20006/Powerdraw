using System.Globalization;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using PowerDraw.Fun;
using PowerDraw.Model;
using Windows.Foundation;
using Windows.UI;

namespace PowerDraw.Rendering;

/// <summary>A way of drawing the live power picture on the main canvas (Power Flow, Rig, X-Ray).</summary>
internal interface IPowerView : IDisposable
{
    void SetSnapshot(PowerSnapshot snapshot);
    void CreateResources(ICanvasResourceCreator rc);
    void Draw(CanvasDrawingSession ds, ICanvasResourceCreatorWithDpi rc, Size size, float dt);
}

/// <summary>
/// Shared machinery for the illustrated views (Rig, X-Ray). Each scene is drawn on a fixed 1000 × 620 design canvas
/// and scaled to fit, in three layers:
///  * static: the case or chassis artwork, drawn once per window size and reused;
///  * glow: bright parts (energy particles, hot components), blurred and added on top for the neon look;
///  * foreground: sharp details and labels.
/// Energy flows are particles moving along polylines, more and faster as the watts rise.
/// </summary>
internal abstract class SceneRenderer : IPowerView
{
    protected const float DesignW = 1000, DesignH = 620;
    protected static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly EasterEggs _eggs;
    private PowerSnapshot? _snapshot;
    private CanvasRenderTarget? _static, _glow;
    private string _staticKey = "";
    private GaussianBlurEffect? _blur;
    private readonly Dictionary<(float, bool, CanvasHorizontalAlignment), CanvasTextFormat> _formats = new();
    private CanvasTextFormat? _hudFormat;
    private bool _disposed;

    protected float Time { get; private set; }

    protected SceneRenderer(EasterEggs eggs) => _eggs = eggs;

    public void SetSnapshot(PowerSnapshot snapshot) => Volatile.Write(ref _snapshot, snapshot);

    public void CreateResources(ICanvasResourceCreator rc)
    {
        // Also after a lost graphics device: drop everything tied to the old one.
        _static?.Dispose(); _static = null; _staticKey = "";
        _glow?.Dispose(); _glow = null;
        _blur?.Dispose();
        _blur = new GaussianBlurEffect { BlurAmount = 7f, BorderMode = EffectBorderMode.Soft, Optimization = EffectOptimization.Speed };
        foreach (var f in _formats.Values) f.Dispose();
        _formats.Clear();
    }

    public void Draw(CanvasDrawingSession ds, ICanvasResourceCreatorWithDpi rc, Size size, float dt)
    {
        if (_disposed) return;
        if (_blur is null) CreateResources(rc);
        dt = Math.Clamp(dt, 0f, 0.1f);
        Time += dt;
        float w = (float)size.Width, h = (float)size.Height;
        if (w < 50 || h < 50) return;

        var s = Volatile.Read(ref _snapshot);
        Update(s, dt);

        float k = MathF.Min(w / DesignW, h / DesignH);
        var transform = Matrix3x2.CreateScale(k) * Matrix3x2.CreateTranslation((w - DesignW * k) / 2, (h - DesignH * k) / 2);

        // Static artwork: only redrawn when the window size changes.
        string key = $"{w:0}x{h:0}|{rc.Dpi}|{StaticKey(s)}";
        if (_static is null || key != _staticKey)
        {
            _static?.Dispose();
            _static = new CanvasRenderTarget(rc, w, h);
            using var sds = _static.CreateDrawingSession();
            sds.Clear(Color.FromArgb(0, 0, 0, 0));
            sds.Transform = transform;
            DrawStatic(sds, s);
            _staticKey = key;
        }
        ds.DrawImage(_static);

        // Glow layer: blurred and added, plus the sharp version, for the neon look.
        if (_glow is null || Math.Abs(_glow.Size.Width - w) > 0.5 || Math.Abs(_glow.Size.Height - h) > 0.5)
        {
            _glow?.Dispose();
            _glow = new CanvasRenderTarget(rc, w, h);
        }
        using (var gds = _glow.CreateDrawingSession())
        {
            gds.Clear(Color.FromArgb(0, 0, 0, 0));
            gds.Transform = transform;
            DrawGlow(gds, s);
        }
        _blur!.Source = _glow;
        var blend = ds.Blend;
        ds.Blend = CanvasBlend.Add;
        ds.DrawImage(_blur);
        ds.DrawImage(_blur);
        ds.Blend = blend;
        ds.DrawImage(_glow);

        ds.Transform = transform;
        DrawForeground(ds, s);
        ds.Transform = Matrix3x2.Identity;

        if (_eggs.DebugHud && _eggs.DebugText.Length > 0)
        {
            _hudFormat ??= new CanvasTextFormat { FontFamily = "Consolas", FontSize = 12.5f };
            ds.FillRoundedRectangle(new Rect(12, 12, 290, 112), 6, 6, Color.FromArgb(0xCC, 0x04, 0x08, 0x10));
            ds.DrawText(_eggs.DebugText, new Rect(22, 18, 280, 100), Palette.Text, _hudFormat);
        }
    }

    /// <summary>Advances animations and smoothed values.</summary>
    protected abstract void Update(PowerSnapshot? s, float dt);

    /// <summary>Things that change the static artwork (e.g. a battery appearing), beyond the window size.</summary>
    protected virtual string StaticKey(PowerSnapshot? s) => "";

    protected abstract void DrawStatic(CanvasDrawingSession ds, PowerSnapshot? s);
    protected abstract void DrawGlow(CanvasDrawingSession ds, PowerSnapshot? s);
    protected abstract void DrawForeground(CanvasDrawingSession ds, PowerSnapshot? s);

    // ------------------------------------------------------------------ helpers

    protected CanvasTextFormat Format(float size, bool bold = false, CanvasHorizontalAlignment align = CanvasHorizontalAlignment.Left)
    {
        if (!_formats.TryGetValue((size, bold, align), out var f))
        {
            f = new CanvasTextFormat
            {
                FontFamily = "Bahnschrift", FontSize = size, HorizontalAlignment = align,
                FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                WordWrapping = CanvasWordWrapping.NoWrap,
            };
            _formats[(size, bold, align)] = f;
        }
        return f;
    }

    protected void Text(CanvasDrawingSession ds, string text, float x, float y, float size, Color color, bool bold = false,
        CanvasHorizontalAlignment align = CanvasHorizontalAlignment.Left)
    {
        float boxX = align switch { CanvasHorizontalAlignment.Center => x - 200, CanvasHorizontalAlignment.Right => x - 400, _ => x };
        ds.DrawText(text, new Rect(boxX, y, 400, size * 1.6f), color, Format(size, bold, align));
    }

    /// <summary>A callout: small coloured caps title, big watts, and a dim detail line underneath.</summary>
    protected void Label(CanvasDrawingSession ds, float x, float y, string title, string value, string detail, Color color,
        CanvasHorizontalAlignment align = CanvasHorizontalAlignment.Left, bool dimmed = false)
    {
        Text(ds, title, x, y, 12.5f, dimmed ? Palette.Dim : color, bold: true, align);
        Text(ds, value, x, y + 15, 26, dimmed ? Palette.Dim : Palette.Text, bold: true, align);
        if (detail.Length > 0) Text(ds, detail, x, y + 49, 11.5f, Palette.Dim, align: align);
    }

    protected static string Watts(double? w) => w is { } v ? v.ToString(Math.Abs(v) >= 100 ? "0" : "0.0", Inv) + " W" : "—";

    /// <summary>A fan seen from the front: frame, hub and blades, rotated by <paramref name="angle"/>.</summary>
    protected static void DrawFan(CanvasDrawingSession ds, Vector2 c, float r, float angle, Color color, float alpha, int blades = 7)
    {
        ds.DrawCircle(c, r, color.WithAlpha(0.35f * alpha), 1.5f);
        for (int i = 0; i < blades; i++)
        {
            float a = angle + i * MathF.Tau / blades;
            var inner = c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r * 0.28f;
            var outer = c + new Vector2(MathF.Cos(a + 0.55f), MathF.Sin(a + 0.55f)) * r * 0.88f;
            var mid = c + new Vector2(MathF.Cos(a + 0.2f), MathF.Sin(a + 0.2f)) * r * 0.66f;
            ds.DrawLine(inner, mid, color.WithAlpha(0.55f * alpha), 3f);
            ds.DrawLine(mid, outer, color.WithAlpha(0.45f * alpha), 2.5f);
        }
        ds.FillCircle(c, r * 0.24f, Color.FromArgb(0xFF, 0x0A, 0x12, 0x1E));
        ds.DrawCircle(c, r * 0.24f, color.WithAlpha(0.5f * alpha), 1.2f);
    }

    protected static void RoundedBox(CanvasDrawingSession ds, float x, float y, float w, float h, float r, Color fill, Color stroke, float strokeWidth = 1.2f)
    {
        var rect = new Rect(x, y, w, h);
        ds.FillRoundedRectangle(rect, r, r, fill);
        ds.DrawRoundedRectangle(rect, r, r, stroke, strokeWidth);
    }

    public void Dispose()
    {
        _disposed = true;
        _static?.Dispose();
        _glow?.Dispose();
        _blur?.Dispose();
        _hudFormat?.Dispose();
        foreach (var f in _formats.Values) f.Dispose();
        _formats.Clear();
    }

    // ------------------------------------------------------------------ building blocks

    /// <summary>A value that eases towards its target, so readings glide instead of jumping once a second.</summary>
    protected sealed class Ease
    {
        public float Value, Target;
        public void Step(float dt) => Value += (Target - Value) * (1 - MathF.Exp(-dt * 4f));
    }

    /// <summary>
    /// Energy flowing along a cable or trace: particles move along a polyline, more and faster as the watts rise.
    /// <see cref="Direction"/> +1 flows from the first point to the last, −1 the other way, 0 nothing.
    /// </summary>
    protected sealed class Flow
    {
        private readonly Vector2[] _points;
        private readonly float[] _lengths; // cumulative
        private readonly List<float> _particles = new();
        private readonly Random _rng = new();
        private float _spawn;

        public Color Color;
        public float Watts, MaxWatts = 100;
        public int Direction = 1;
        public float Width = 3f;
        public float Length { get; }

        public Flow(params Vector2[] points)
        {
            _points = points;
            _lengths = new float[points.Length];
            for (int i = 1; i < points.Length; i++) _lengths[i] = _lengths[i - 1] + Vector2.Distance(points[i - 1], points[i]);
            Length = _lengths[^1];
        }

        public float Load => Math.Clamp(Watts / Math.Max(1, MaxWatts), 0, 1);

        public void Update(float dt)
        {
            float load = Load;
            float speed = 90 + 260 * load;          // design units per second
            if (Direction != 0 && Watts > 0.3f)
            {
                _spawn += dt * (3 + 22 * load);      // particles per second
                while (_spawn >= 1)
                {
                    _spawn -= 1;
                    if (_particles.Count < 60) _particles.Add(Direction > 0 ? _rng.NextSingle() * 6 : Length - _rng.NextSingle() * 6);
                }
            }
            for (int i = _particles.Count - 1; i >= 0; i--)
            {
                float p = _particles[i] + speed * dt * (Direction >= 0 ? 1 : -1);
                if (p < 0 || p > Length || Direction == 0) _particles.RemoveAt(i);
                else _particles[i] = p;
            }
        }

        public Vector2 PointAt(float d)
        {
            d = Math.Clamp(d, 0, Length);
            for (int i = 1; i < _points.Length; i++)
            {
                if (d <= _lengths[i])
                {
                    float seg = _lengths[i] - _lengths[i - 1];
                    float t = seg <= 0 ? 0 : (d - _lengths[i - 1]) / seg;
                    return Vector2.Lerp(_points[i - 1], _points[i], t);
                }
            }
            return _points[^1];
        }

        /// <summary>The cable itself (static layer): a dark sleeve.</summary>
        public void DrawCable(CanvasDrawingSession ds, Color sleeve)
        {
            for (int i = 1; i < _points.Length; i++)
                ds.DrawLine(_points[i - 1], _points[i], sleeve, Width + 2.5f, RoundCap);
        }

        /// <summary>The live part (glow layer): the cable lighting up with load, plus the particles.</summary>
        public void DrawEnergy(CanvasDrawingSession ds)
        {
            float load = Load;
            if (Watts > 0.3f)
                for (int i = 1; i < _points.Length; i++)
                    ds.DrawLine(_points[i - 1], _points[i], Color.WithAlpha(0.12f + 0.35f * load), Width * 0.6f, RoundCap);
            foreach (var p in _particles)
            {
                var pos = PointAt(p);
                ds.FillCircle(pos, 2.2f + 1.6f * load, Color.WithAlpha(0.95f));
                // A short tail behind each particle.
                var tail = PointAt(p - 10 * (Direction >= 0 ? 1 : -1));
                ds.DrawLine(tail, pos, Color.WithAlpha(0.45f), 2f, RoundCap);
            }
        }

        private static CanvasStrokeStyle? _roundCap;
        private static CanvasStrokeStyle RoundCap => _roundCap ??= new CanvasStrokeStyle
        {
            StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round,
        };
    }
}
