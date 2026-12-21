using System.Globalization;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using PowerDraw.Fun;
using PowerDraw.Model;
using Windows.Foundation;
using Windows.UI;

namespace PowerDraw.Rendering;

/// <summary>
/// Draws the live power-flow diagram: sources (charger, battery) feeding a central power bus that feeds
/// the loads (CPU, GPU, platform). Energy flows as glowing particles; lightning crackles harder as watts rise.
///
/// Everything "electric" is drawn into a command list that is composited three times (wide blur, tight blur,
/// sharp) with additive blending, which gives the neon bloom. Text is drawn last, sharp, on top.
/// </summary>
internal sealed class FlowRenderer : IPowerView
{
    private const float GaugeStart = MathF.PI * 0.75f;   // 135°: bottom-left
    private const float GaugeSweep = MathF.PI * 1.5f;    // 270° clockwise
    private const int GaugeTicks = 36;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly Random _rng = new();
    // charger→hub, battery↔hub, hub→cpu, hub→gpu, hub→platform, platform→screen, platform→fans, hub→ports
    private readonly Link[] _links = [new(), new(), new(), new(), new(), new(), new(), new()];
    private readonly List<Bolt> _bolts = new();

    private PowerSnapshot? _snapshot;
    private float _time;

    // Before the first reading (about a second after launch) the circles show glowing placeholder bars instead of
    // 0.0; then the numbers fade in over RevealSeconds while the bars fade out.
    private const float RevealSeconds = 0.4f;
    private bool _loading = true;
    private float _reveal, _canvasW;

    private readonly Smoothed _charger = new(), _battery = new(), _cpu = new(), _gpu = new(), _platform = new(), _system = new(), _soc = new(),
        _screen = new(), _fans = new(), _portsW = new();
    private Smoothed[]? _smoothedAll;
    private Smoothed[] _smoothed => _smoothedAll ??= [_charger, _battery, _cpu, _gpu, _platform, _system, _soc, _screen, _fans, _portsW];
    private float _cpuPeak = 45;

    private GaussianBlurEffect? _blurWide, _blurTight;
    private CanvasStrokeStyle? _dash, _roundCap;
    private CanvasRadialGradientBrush? _halo, _vignette;
    private int _fontKey = -1;
    private CanvasTextFormat? _valueFmt, _unitFmt, _labelFmt, _subFmt, _hubValueFmt, _satValueFmt, _satLabelFmt;
    private CanvasRenderTarget? _dot;
    private bool _spriteBatchSupported;

    // Caches, so a frame mostly re-uses GPU resources instead of rebuilding them.
    private CanvasRenderTarget? _glow, _static;
    private string? _staticKey;
    private readonly Dictionary<(int, int), CanvasGeometry> _ticks = new();
    private readonly Dictionary<(int, int), CanvasCachedGeometry> _tickStrokes = new();
    private readonly Dictionary<int, CanvasCachedGeometry> _dashRings = new();
    private CanvasCachedGeometry? _arcInner, _arcOuter;
    private float _tolerance = CanvasGeometry.DefaultFlatteningTolerance;
    private float _arcR;
    private readonly Dictionary<(string, CanvasTextFormat), CanvasTextLayout> _layouts = new();

    // Easter eggs.
    private readonly EasterEggs _eggs;
    private Vector2 _lastHubPos;
    private float _lastHubR;
    private bool _pendingOvercharge, _piDay, _newYear;
    private float _flash, _dateCheckedAt, _overchargeLeft;
    private CanvasRenderTarget? _frame, _rainAtlas;
    private ColorMatrixEffect? _green;
    private RainColumn[]? _rain;
    private CanvasTextFormat? _rainFmt, _piFmt, _hudFmt;
    private CanvasTextLayout? _hudLayout;
    private string _hudText = "";

    public void SetSnapshot(PowerSnapshot snapshot) => Volatile.Write(ref _snapshot, snapshot);

    // Circles the user can hide in settings. Hiding only affects drawing; the readings still count towards the totals.
    public bool ShowScreen { get; set; } = true;
    public bool ShowFans { get; set; } = true;
    public bool ShowPorts { get; set; } = true;

    public void CreateResources(ICanvasResourceCreator rc)
    {
        // Also called after a lost graphics device: everything tied to the old device must go.
        ClearLayouts();
        ClearGeometryCaches();
        _blurWide?.Dispose(); _blurTight?.Dispose(); _halo?.Dispose(); _vignette?.Dispose();

        _blurWide = new GaussianBlurEffect { BlurAmount = 16f, BorderMode = EffectBorderMode.Soft, Optimization = EffectOptimization.Speed };
        _blurTight = new GaussianBlurEffect { BlurAmount = 4f, BorderMode = EffectBorderMode.Soft, Optimization = EffectOptimization.Speed };
        _dash = new CanvasStrokeStyle { DashStyle = CanvasDashStyle.Dash, DashCap = CanvasCapStyle.Round };
        _roundCap = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round };

        _halo = new CanvasRadialGradientBrush(rc,
        [
            new CanvasGradientStop { Position = 0.00f, Color = Palette.Charger.WithAlpha(0f) },
            new CanvasGradientStop { Position = 0.55f, Color = Palette.Charger.WithAlpha(0f) },
            new CanvasGradientStop { Position = 0.64f, Color = Palette.Charger.WithAlpha(0.45f) },
            new CanvasGradientStop { Position = 1.00f, Color = Palette.Charger.WithAlpha(0f) },
        ]);
        _vignette = new CanvasRadialGradientBrush(rc,
        [
            new CanvasGradientStop { Position = 0f, Color = Palette.Argb(0x55, 0x0B, 0x22, 0x44) },
            new CanvasGradientStop { Position = 1f, Color = Palette.Argb(0x00, 0x04, 0x06, 0x0C) },
        ]);
        _fontKey = -1;

        // Soft round dot used for every particle.
        _dot?.Dispose();
        var device = rc.Device;
        _spriteBatchSupported = CanvasSpriteBatch.IsSupported(device);
        _dot = new CanvasRenderTarget(device, 32, 32, 96);
        using (var dds = _dot.CreateDrawingSession())
        {
            dds.Clear(Color.FromArgb(0, 0, 0, 0));
            using var brush = new CanvasRadialGradientBrush(device,
            [
                new CanvasGradientStop { Position = 0.0f, Color = Color.FromArgb(255, 255, 255, 255) },
                new CanvasGradientStop { Position = 0.4f, Color = Color.FromArgb(200, 255, 255, 255) },
                new CanvasGradientStop { Position = 1.0f, Color = Color.FromArgb(0, 255, 255, 255) },
            ])
            { Center = new Vector2(16, 16), RadiusX = 16, RadiusY = 16 };
            dds.FillCircle(16, 16, 16, brush);
        }
    }

    public FlowRenderer(EasterEggs eggs) => _eggs = eggs;

    /// <summary>True if a click at <paramref name="p"/> (in canvas DIPs) lands on the SYSTEM core.</summary>
    public bool HitCore(Vector2 p) => _lastHubR > 0 && Vector2.Distance(p, _lastHubPos) <= _lastHubR + 10;

    /// <summary>Easter egg: a burst of arcs out of the core and a quick white flash.</summary>
    public void TriggerOvercharge() => _pendingOvercharge = true;

    public void Draw(CanvasDrawingSession ds, ICanvasResourceCreatorWithDpi rc, Size size, float dt)
    {
        if (_disposed) return; // a frame queued just before the window closed
        if (_blurWide is null) CreateResources(rc);
        dt = Math.Clamp(dt, 0f, 0.1f);
        _time += dt;

        float w = (float)size.Width, h = (float)size.Height;
        if (w < 50 || h < 50) return;

        // Date checks once a second is plenty.
        if (_time - _dateCheckedAt > 1 || _dateCheckedAt == 0)
        {
            _dateCheckedAt = _time;
            var local = EasterEggs.LocalNow();
            _piDay = EasterEggs.IsPiDay(local);
            _newYear = EasterEggs.IsNewYearMoment(local);
        }

        var s = Volatile.Read(ref _snapshot);
        _loading = s is null;
        if (!_loading && _reveal < 1) _reveal = Math.Min(1, _reveal + dt / RevealSeconds);
        _canvasW = w;
        UpdateTargets(s, dt);

        var nodes = Layout(s, w, h);
        _lastHubPos = nodes.Hub.Pos;
        _lastHubR = nodes.Hub.R;
        UpdateLinks(s, nodes);
        UpdateParticles(dt);
        SpawnBolts(nodes, dt, w, h);
        EnsureFonts(nodes.R);
        EnsureTargets(rc, w, h);
        foreach (var link in _links) EnsureGeometry(rc, link);
        EnsureStaticLayer(rc, nodes, w, h);
        _tolerance = CanvasGeometry.ComputeFlatteningTolerance(rc.Dpi, 1f);

        if (_pendingOvercharge)
        {
            _pendingOvercharge = false;
            _overchargeLeft = 1.1f;
            _flash = 1;
        }
        if (_overchargeLeft > 0)
        {
            // About a second of arcs bursting out of the core, strongest at the start.
            _overchargeLeft -= dt;
            int burst = (int)MathF.Ceiling(40 * dt * (0.5f + _overchargeLeft));
            for (int i = 0; i < burst; i++)
                _bolts.Add(RadialBolt(nodes.Hub, _rng.Next(3) == 0 ? Palette.Charger : Palette.Core, 0.5f, 1.9f, life: 0.3f));
        }

        if (_eggs.Matrix)
        {
            // Green theme: draw the scene offscreen, then recolour it on the way to the screen.
            EnsureFrameTarget(rc, w, h);
            using (var fs = _frame!.CreateDrawingSession())
            {
                fs.Clear(Palette.Background);
                DrawScene(fs, rc, nodes, w, h, dt);
            }
            ds.DrawImage(_green!);
        }
        else
        {
            DrawScene(ds, rc, nodes, w, h, dt);
        }

        DrawOverlays(ds, w, h, dt);
    }

    private void DrawScene(CanvasDrawingSession ds, ICanvasResourceCreatorWithDpi rc, Nodes nodes, float w, float h, float dt)
    {
        // Core overload: the whole scene shakes a little.
        var savedTransform = ds.Transform;
        if (_eggs.OverloadActive)
            ds.Transform = Matrix3x2.CreateTranslation(((float)_rng.NextDouble() - 0.5f) * 5, ((float)_rng.NextDouble() - 0.5f) * 5) * savedTransform;

        // ---- base layer: cached background + a few animated pieces ----
        ds.DrawImage(_static!);
        if (_eggs.Matrix)
        {
            DrawRain(ds, w, h, dt);
            foreach (var n in nodes.All.Append(nodes.Hub))
                if (n.Visible) ds.FillCircle(n.Pos, n.R, Palette.Argb(0xF0, 0x06, 0x0B, 0x16));
        }
        DrawHubHalo(ds, nodes);
        foreach (var n in nodes.All) if (n.Visible) DrawNodeRings(ds, rc, n);
        DrawNodeRings(ds, rc, nodes.Hub);

        // ---- glow layer: drawn into a reused offscreen target, then bloomed ----
        using (var g = _glow!.CreateDrawingSession())
        {
            g.Clear(Color.FromArgb(0, 0, 0, 0));
            foreach (var link in _links)
                if (link.Visible && link.Intensity > 0.01f)
                    g.DrawCachedGeometry(LinkStroke(link, 1.2f + 2.2f * link.Intensity), link.Color.WithAlpha(0.18f + 0.6f * link.Intensity));

            DrawParticles(g);
            foreach (var n in nodes.All) if (n.Visible) DrawNodeGlow(g, rc, n);
            DrawHubGlow(g, rc, nodes.Hub);
            if (_eggs.SixGodActive) DrawSixGodGlow(g, rc, nodes.Hub);
            foreach (var b in _bolts) DrawBolt(g, b);

            // Neon copies of the numbers.
            foreach (var n in nodes.All) if (n.Visible) DrawValue(g, n, n.Color, glowPass: true);
            DrawValue(g, nodes.Hub, nodes.Hub.Color, glowPass: true);
        }

        ds.Blend = CanvasBlend.Add;
        ds.DrawImage(_blurWide!);
        ds.DrawImage(_blurTight!);
        ds.DrawImage(_glow!);
        ds.Blend = CanvasBlend.SourceOver;

        // ---- sharp text ----
        foreach (var n in nodes.All) if (n.Visible) DrawLabels(ds, n);
        DrawLabels(ds, nodes.Hub);
        if (_eggs.SixGodActive) DrawOwl(ds, rc, nodes.Hub, glowPass: false);

        ds.Transform = savedTransform;
    }

    // ------------------------------------------------------------------ "drizzy": 6 GOD mode

    /// <summary>Seconds since 6 GOD mode started (it lasts 10 s).</summary>
    private float SixGodElapsed => 10f - (float)(_eggs.SixGodUntil - DateTime.UtcNow).TotalSeconds;

    /// <summary>Gold rings rippling out of the core, plus the owl's glow.</summary>
    private void DrawSixGodGlow(CanvasDrawingSession g, ICanvasResourceCreator rc, Node hub)
    {
        for (int k = 0; k < 3; k++)
        {
            float phase = (_time * 0.7f + k / 3f) % 1f;
            g.DrawCircle(hub.Pos, hub.R * (1.05f + 1.3f * phase), Palette.Gold.WithAlpha(0.75f * (1 - phase)), 2.2f);
        }
        DrawOwl(g, rc, hub, glowPass: true);
    }

    /// <summary>
    /// An original line-art owl (not anyone's logo) perched on top of the core: ear tufts, big round eyes,
    /// a small beak, folded wings and a few chest feathers. It pops in over a third of a second.
    /// </summary>
    private void DrawOwl(CanvasDrawingSession ds, ICanvasResourceCreator rc, Node hub, bool glowPass)
    {
        float pop = Math.Clamp(SixGodElapsed / 0.3f, 0, 1);
        float fade = Math.Clamp((float)(_eggs.SixGodUntil - DateTime.UtcNow).TotalSeconds / 0.5f, 0, 1);
        float s = hub.R * 0.9f * (0.6f + 0.4f * pop);
        var b = hub.Pos - new Vector2(0, hub.R + 2); // feet on the top of the ring
        Vector2 P(float x, float y) => b + new Vector2(x * s, -y * s);

        var gold = Palette.Gold.WithAlpha((glowPass ? 0.8f : 1f) * fade);
        float width = glowPass ? 2.6f : 1.6f;

        if (!glowPass)
        {
            // Dark body so the owl reads clearly over the arcs behind it.
            ds.FillEllipse(P(0, 0.5f), 0.33f * s, 0.46f * s, Palette.Argb((byte)(240 * fade), 0x0A, 0x08, 0x05));
        }

        using var pb = new CanvasPathBuilder(rc);

        // Body outline with ear tufts: one closed figure.
        pb.BeginFigure(P(0, 0.02f));
        pb.AddCubicBezier(P(0.36f, 0.04f), P(0.36f, 0.62f), P(0.27f, 0.78f));
        pb.AddLine(P(0.22f, 0.98f));                       // right tuft tip
        pb.AddLine(P(0.10f, 0.84f));
        pb.AddCubicBezier(P(0.05f, 0.86f), P(-0.05f, 0.86f), P(-0.10f, 0.84f));
        pb.AddLine(P(-0.22f, 0.98f));                      // left tuft tip
        pb.AddLine(P(-0.27f, 0.78f));
        pb.AddCubicBezier(P(-0.36f, 0.62f), P(-0.36f, 0.04f), P(0, 0.02f));
        pb.EndFigure(CanvasFigureLoop.Closed);

        // Folded wings.
        pb.BeginFigure(P(-0.27f, 0.55f));
        pb.AddCubicBezier(P(-0.17f, 0.45f), P(-0.15f, 0.25f), P(-0.20f, 0.10f));
        pb.EndFigure(CanvasFigureLoop.Open);
        pb.BeginFigure(P(0.27f, 0.55f));
        pb.AddCubicBezier(P(0.17f, 0.45f), P(0.15f, 0.25f), P(0.20f, 0.10f));
        pb.EndFigure(CanvasFigureLoop.Open);

        // Beak.
        pb.BeginFigure(P(-0.045f, 0.60f));
        pb.AddLine(P(0, 0.50f));
        pb.AddLine(P(0.045f, 0.60f));
        pb.EndFigure(CanvasFigureLoop.Open);

        // Chest feathers: three small chevrons.
        foreach (var (x, y) in new[] { (-0.07f, 0.36f), (0.07f, 0.36f), (0f, 0.24f) })
        {
            pb.BeginFigure(P(x - 0.04f, y + 0.03f));
            pb.AddLine(P(x, y));
            pb.AddLine(P(x + 0.04f, y + 0.03f));
            pb.EndFigure(CanvasFigureLoop.Open);
        }

        // Feet gripping the ring.
        foreach (float fx in new[] { -0.09f, 0.09f })
        {
            pb.BeginFigure(P(fx - 0.04f, -0.02f));
            pb.AddLine(P(fx, 0.04f));
            pb.AddLine(P(fx + 0.04f, -0.02f));
            pb.EndFigure(CanvasFigureLoop.Open);
        }

        using var geo = CanvasGeometry.CreatePath(pb);
        ds.DrawGeometry(geo, gold, width, _roundCap);

        // Big round eyes that blink once in a while.
        bool blink = (_time % 3.2f) < 0.12f;
        foreach (float ex in new[] { -0.12f, 0.12f })
        {
            var eye = P(ex, 0.66f);
            ds.DrawCircle(eye, 0.10f * s, gold, width);
            if (blink) ds.DrawLine(eye - new Vector2(0.07f * s, 0), eye + new Vector2(0.07f * s, 0), gold, width);
            else ds.FillCircle(eye, 0.04f * s, glowPass ? gold : Palette.Core.WithAlpha(fade));
        }
    }

    // ------------------------------------------------------------------ easter-egg overlays

    private void DrawOverlays(CanvasDrawingSession ds, float w, float h, float dt)
    {
        if (_flash > 0)
        {
            ds.FillRectangle(0, 0, w, h, Color.FromArgb((byte)(110 * _flash * _flash), 230, 251, 255));
            _flash = Math.Max(0, _flash - dt * 1.6f);
        }

        if (_eggs.DebugHud && _eggs.DebugText.Length > 0)
        {
            if (_hudLayout is null || _hudText != _eggs.DebugText)
            {
                _hudLayout?.Dispose();
                _hudText = _eggs.DebugText;
                _hudFmt ??= new CanvasTextFormat { FontFamily = "Consolas", FontSize = 12.5f };
                _hudLayout = new CanvasTextLayout(ds, _hudText, _hudFmt, 400, 200);
            }
            var b = _hudLayout.LayoutBounds;
            ds.FillRoundedRectangle(10, 10, (float)b.Width + 20, (float)b.Height + 14, 6, 6, Palette.Argb(0xD8, 0x02, 0x05, 0x0A));
            ds.DrawRoundedRectangle(10, 10, (float)b.Width + 20, (float)b.Height + 14, 6, 6, Palette.Charger.WithAlpha(0.4f), 1);
            ds.DrawTextLayout(_hudLayout, 20, 17, Palette.Charger);
        }
    }

    private void EnsureFrameTarget(ICanvasResourceCreatorWithDpi rc, float w, float h)
    {
        if (_frame is not null && Math.Abs(_frame.Size.Width - w) < 0.5 && Math.Abs(_frame.Size.Height - h) < 0.5 && Math.Abs(_frame.Dpi - rc.Dpi) < 0.1f)
            return;
        _frame?.Dispose();
        _frame = new CanvasRenderTarget(rc, w, h, rc.Dpi);
        // Luminance → green: every colour keeps its brightness but becomes phosphor green.
        _green ??= new ColorMatrixEffect();
        _green.ColorMatrix = new Matrix5x4
        {
            M11 = 0.045f, M21 = 0.0885f, M31 = 0.0165f,
            M12 = 0.36f, M22 = 0.71f, M32 = 0.13f,
            M13 = 0.105f, M23 = 0.2065f, M33 = 0.0385f,
            M44 = 1,
        };
        _green.Source = _frame;
        _rain = null; // re-seed columns for the new size
    }

    private const string RainGlyphs = "ｱｲｳｴｵｶｷｸｹｺｻｼｽｾｿﾀﾁﾂﾃﾄﾅﾆﾇﾈﾉﾊﾋﾌﾍﾎﾏﾐﾑﾒﾓﾔﾕﾖﾗﾘﾙﾚﾛﾜ0123456789⚡";

    private sealed class RainColumn
    {
        public float X, Y, Speed;
        public char[] Glyphs = [];
    }

    private const int AtlasCell = 20;

    /// <summary>Every rain glyph pre-rendered once (white) into one strip, so the rain is a single sprite-batch draw.</summary>
    private void EnsureRainAtlas(ICanvasResourceCreator rc)
    {
        if (_rainAtlas is not null) return;
        _rainFmt ??= new CanvasTextFormat
        {
            FontFamily = "Consolas", FontSize = 15,
            HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center,
        };
        _rainAtlas = new CanvasRenderTarget(rc, RainGlyphs.Length * AtlasCell, AtlasCell, 96);
        using var ads = _rainAtlas.CreateDrawingSession();
        ads.Clear(Color.FromArgb(0, 0, 0, 0));
        for (int i = 0; i < RainGlyphs.Length; i++)
            ads.DrawText(RainGlyphs[i].ToString(), new Rect(i * AtlasCell, 0, AtlasCell, AtlasCell), Color.FromArgb(255, 255, 255, 255), _rainFmt);
    }

    /// <summary>Falling glyph columns behind the diagram (green theme only).</summary>
    private void DrawRain(CanvasDrawingSession ds, float w, float h, float dt)
    {
        const float cell = 18;
        const int trail = 10;
        EnsureRainAtlas(ds);

        if (_rain is null)
        {
            int cols = Math.Max(4, (int)(w / 26));
            _rain = new RainColumn[cols];
            for (int i = 0; i < cols; i++)
            {
                _rain[i] = new RainColumn
                {
                    X = (i + 0.5f) * w / cols,
                    Y = (float)_rng.NextDouble() * h,
                    Speed = 50 + (float)_rng.NextDouble() * 110,
                    Glyphs = Enumerable.Range(0, trail).Select(_ => RainGlyphs[_rng.Next(RainGlyphs.Length)]).ToArray(),
                };
            }
        }

        bool batch = _spriteBatchSupported;
        using var sb = batch ? ds.CreateSpriteBatch(CanvasSpriteSortMode.None, CanvasImageInterpolation.Linear) : null;
        var head = new Vector4(0.9f, 1f, 0.9f, 0.75f);

        foreach (var col in _rain)
        {
            col.Y += col.Speed * dt;
            if (col.Y - trail * cell > h)
            {
                col.Y = -(float)_rng.NextDouble() * h * 0.5f;
                col.Speed = 50 + (float)_rng.NextDouble() * 110;
            }
            if (_rng.NextDouble() < 0.08) col.Glyphs[_rng.Next(trail)] = RainGlyphs[_rng.Next(RainGlyphs.Length)];

            for (int k = 0; k < trail; k++)
            {
                float y = col.Y - k * cell;
                if (y < -cell || y > h + cell) continue;
                int gi = RainGlyphs.IndexOf(col.Glyphs[k]);
                var dest = new Rect(col.X - AtlasCell / 2f, y - AtlasCell / 2f, AtlasCell, AtlasCell);
                var src = new Rect(gi * AtlasCell, 0, AtlasCell, AtlasCell);
                var tint = k == 0 ? head : new Vector4(0.22f, 1f, 0.42f, 0.43f * (1 - k / (float)trail));
                if (sb is not null) sb.DrawFromSpriteSheet(_rainAtlas!, dest, src, tint);
                else ds.DrawImage(_rainAtlas!, dest, src, tint.W);
            }
        }
    }

    // ------------------------------------------------------------------ state

    private void UpdateTargets(PowerSnapshot? s, float dt)
    {
        if (s is not null)
        {
            _charger.Target = (float)s.ChargerW;
            _battery.Target = (float)s.BatteryFlowW;
            _cpu.Target = (float)(s.Cpu?.PackageW ?? 0);
            _gpu.Target = (float)(s.Gpu is { Awake: true } g ? g.PowerW ?? 0 : 0);
            _platform.Target = (float)s.PlatformW;
            _system.Target = (float)s.SystemW;
            _soc.Target = (float)(s.Battery?.Percent ?? 0);
            _screen.Target = (float)(s.Screen?.Watts ?? 0);
            _fans.Target = (float)(s.Fans?.Watts ?? 0);
            _portsW.Target = (float)(s.Ports?.Watts ?? 0);
            _cpuPeak = Math.Max(_cpuPeak, _cpu.Target);
        }
        foreach (var v in _smoothed) v.Step(dt);
    }

    private Nodes Layout(PowerSnapshot? s, float w, float h)
    {
        // Each node needs ~2.9 r of height including label, gauge ticks and sub-label; three stack on the right.
        float r = Math.Clamp(MathF.Min(w * 0.062f, h * 0.085f), 28f, 80f);
        bool hasGpu = s?.Gpu is not null;
        bool hasBattery = s is null || s.Battery is not null;
        bool onAc = s?.OnAc ?? true;
        var mode = s?.Mode ?? PowerMode.AcBypass;

        var hub = new Node
        {
            Kind = NodeKind.Hub, Pos = new(w * 0.46f, h * 0.52f), R = r * 1.3f, Visible = true,
            Label = _eggs.SixGodActive ? "6 GOD" : "SYSTEM",
            Value = _system.Value, Fraction = (float)Math.Clamp(_system.Value / (s?.ChargerRatingW ?? 240), 0, 1),
            // The owl perches where this label normally sits, so it steps aside in 6 GOD mode.
            Sub = _eggs.SixGodActive ? "" : s is null ? "READING SENSORS" : s.SystemMeasured ? "MEASURED" : "ESTIMATED",
            Color = _eggs.SixGodActive ? Palette.Gold : Palette.Charger,
        };

        float ratingW = (float)(s?.ChargerRatingW ?? 240);
        var charger = new Node
        {
            Kind = NodeKind.Charger, Pos = new(w * 0.13f, hasBattery ? h * 0.30f : h * 0.52f), R = r, Visible = true,
            // A desktop has a power supply rather than a charger; a smart one measures its own output.
            // The rating and whether it's plugged in aren't known until the first reading.
            Label = s is null ? "CHARGER" : $"{(hasBattery ? "CHARGER" : "POWER SUPPLY")} · {ratingW.ToString("0", Inv)} W",
            Value = _charger.Value, Fraction = _charger.Value / Math.Max(1, ratingW),
            Sub = s is null ? "" : !onAc ? "UNPLUGGED" : s.ChargerAdequate == false ? "TOO WEAK"
                : s?.Psu is { } psu ? (psu.InputW is { } wall ? $"≈ {wall.ToString("0", Inv)} W FROM WALL" : "MEASURED")
                : $"{Math.Max(0, ratingW - _charger.Value).ToString("0", Inv)} W SPARE · EST",
            Color = onAc ? Palette.Charger : Palette.Dim, Dimmed = !onAc,
        };

        var batteryColor = mode switch
        {
            PowerMode.AcCharging => Palette.BatteryCharge,
            PowerMode.Battery or PowerMode.AcAssist => Palette.BatteryDrain,
            _ => Palette.BatteryIdle,
        };
        var b = s?.Battery;
        var battery = new Node
        {
            Kind = NodeKind.Battery, Pos = new(w * 0.13f, h * 0.76f), R = r, Visible = hasBattery,
            Label = "BATTERY", Value = MathF.Abs(_battery.Value), Signed = _battery.Value, Fraction = _soc.Value / 100f,
            Sub = b is null ? "" : $"{(b.Percent ?? 0).ToString("0", Inv)} % · " + mode switch
            {
                PowerMode.AcCharging => "CHARGING",
                PowerMode.AcBypass => "BYPASS",
                PowerMode.AcAssist => "ASSISTING",
                PowerMode.Battery => "DISCHARGING",
                _ => "",
            },
            Color = batteryColor,
        };

        bool hasScreen = ShowScreen && s?.Screen is not null;
        bool hasFans = ShowFans && s?.Fans is not null;
        bool satellites = hasScreen || hasFans;
        // OTHER is the platform minus the circles drawn beside it, so a hidden circle's watts fold back into it.
        double otherW = s is null ? 0 : s.OtherW + (hasScreen ? 0 : s.Screen?.Watts ?? 0) + (hasFans ? 0 : s.Fans?.Watts ?? 0);

        float loadX = satellites ? w * 0.74f : w * 0.82f;
        var cpu = new Node
        {
            Kind = NodeKind.Cpu, Pos = new(loadX, hasGpu ? h * 0.18f : h * 0.32f), R = r, Visible = true,
            Label = "CPU", Value = _cpu.Value, Fraction = _cpu.Value / _cpuPeak,
            Sub = (s?.Cpu?.UtilizationPct is { } u ? $"{u.ToString("0", Inv)} % LOAD" : "")
                + (s?.Cpu is { PowerEstimated: true } ? " · EST" : s?.Cpu is { PackageW: null } ? " · NO WATTS" : ""),
            Color = Palette.Cpu,
            // This CPU reports no power and its load is unknown too, so there's nothing to estimate from.
            NoValue = s?.Cpu is { PackageW: null }, Dimmed = s?.Cpu is { PackageW: null },
        };

        var gs = s?.Gpu;
        float gpuMax = (float)(gs?.MaxLimitW ?? gs?.LimitW ?? 140);
        var gpu = new Node
        {
            Kind = NodeKind.Gpu, Pos = new(loadX, satellites ? h * 0.485f : h * 0.52f), R = r, Visible = hasGpu,
            Label = "GPU", Value = _gpu.Value, Fraction = _gpu.Value / Math.Max(1, gpuMax),
            Sub = gs is null ? "" : !gs.Awake ? "ASLEEP" :
                gs.TemperatureC is { } t ? $"{t.ToString("0", Inv)} °C · {(gs.UtilizationPct ?? 0).ToString("0", Inv)} %" : gs.Status.ToUpperInvariant(),
            Color = Palette.Gpu, Dimmed = gs is { Awake: false },
        };

        var platform = new Node
        {
            Kind = NodeKind.Platform, Pos = new(loadX, hasGpu ? (satellites ? h * 0.80f : h * 0.83f) : h * 0.72f), R = r, Visible = true,
            // A desktop's motherboard, drives, fans and lighting draw far more than a laptop's.
            Label = "PLATFORM", Value = _platform.Value, Fraction = _platform.Value / (hasBattery ? 40f : 150f),
            Sub = s is null ? "" : satellites
                ? $"OTHER {otherW.ToString("0.0", Inv)} W" + (s.SystemMeasured ? "" : " · EST")
                : s.SystemMeasured ? "SCREEN · SSD · FANS" : "SCREEN · SSD · EST",
            Color = Palette.Platform,
        };

        // Satellites hanging off the platform: screen above-right, fans below-right.
        float satX = w * 0.925f;
        float satR = Math.Max(22f, r * 0.62f);
        float screenY = hasFans ? platform.Pos.Y - h * 0.155f : platform.Pos.Y;
        float fansY = hasScreen ? platform.Pos.Y + h * 0.105f : platform.Pos.Y;

        var sc = s?.Screen;
        var screen = new Node
        {
            Kind = NodeKind.Screen, Pos = new(satX, screenY), R = satR, Visible = hasScreen,
            Label = "SCREEN", Value = _screen.Value, Fraction = _screen.Value / 8f,
            Sub = sc is null ? "" : $"{sc.BrightnessPct.ToString("0", Inv)} %" + (sc.RefreshHz is { } hz ? $" · {hz.ToString("0", Inv)} HZ" : ""),
            Color = Palette.Screen,
        };

        var fs = s?.Fans;
        bool fansStopped = fs is not null && fs.Fans.All(f => f.Rpm == 0);
        var fans = new Node
        {
            Kind = NodeKind.Fans, Pos = new(satX, fansY), R = satR, Visible = hasFans,
            Label = "FANS", Value = _fans.Value, Fraction = _fans.Value / 6f,
            Sub = fs is null ? "" : fansStopped ? "STOPPED" : string.Join(" · ", fs.Fans.Select(f => f.Rpm.ToString("0", Inv))) + " RPM",
            Color = Palette.Fans, Dimmed = fansStopped,
        };

        // Ports hang below the core: power leaving the laptop to charge phones and other USB devices.
        var ps = s?.Ports;
        var ports = new Node
        {
            Kind = NodeKind.Ports, Pos = new(hub.Pos.X, h * 0.88f), R = satR, Visible = ShowPorts && ps is not null,
            Label = "USB PORTS", Value = _portsW.Value, Fraction = _portsW.Value / 15f,
            Sub = ps is null ? "" : (ps.Devices.Count == 1 ? Shorten(ps.Devices[0], 22) : $"{ps.Devices.Count} DEVICES").ToUpperInvariant()
                + (ps.Source == PortsSource.MeasuredOnBattery ? "" : " · EST"),
            Color = Palette.Ports, Dimmed = ps is { Watts: < 0.05 },
        };

        foreach (var n in new[] { charger, battery, cpu, gpu, platform, screen, fans, ports, hub })
        {
            n.Fraction = Math.Clamp(n.Fraction, 0, 1);
            if (n.Kind != NodeKind.Battery && n.Fraction > 0.85f) n.Color = Palette.Lerp(n.Color, Palette.Hot, (n.Fraction - 0.85f) / 0.15f);
            if (_eggs.OverloadActive) n.Color = Palette.Lerp(n.Color, Palette.Hot, 0.75f);
        }

        return new Nodes(hub, charger, battery, cpu, gpu, platform, screen, fans, ports, r);
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";

    private void UpdateLinks(PowerSnapshot? s, Nodes n)
    {
        var mode = s?.Mode ?? PowerMode.AcBypass;
        float rating = (float)(s?.ChargerRatingW ?? 240);
        float gpuMax = (float)(s?.Gpu?.MaxLimitW ?? 140);

        Connect(_links[0], n.Charger, n.Hub, sourceSide: true, _charger.Value, rating * 0.6f, 1, n.Charger.Color, n.Charger.Visible);

        int battDir = mode switch
        {
            PowerMode.AcCharging => -1,
            PowerMode.Battery or PowerMode.AcAssist => 1,
            _ => 0,
        };
        Connect(_links[1], n.Battery, n.Hub, sourceSide: true, MathF.Abs(_battery.Value), 80, battDir, n.Battery.Color, n.Battery.Visible);
        Connect(_links[2], n.Hub, n.Cpu, sourceSide: false, _cpu.Value, _cpuPeak, 1, n.Cpu.Color, n.Cpu.Visible);
        Connect(_links[3], n.Hub, n.Gpu, sourceSide: false, _gpu.Value, gpuMax, 1, n.Gpu.Color, n.Gpu.Visible);
        Connect(_links[4], n.Hub, n.Platform, sourceSide: false, _platform.Value, n.Battery.Visible ? 40 : 150, 1, n.Platform.Color, n.Platform.Visible);
        ConnectSatellite(_links[5], n.Platform, n.Screen, _screen.Value, 8);
        ConnectSatellite(_links[6], n.Platform, n.Fans, _fans.Value, 6);
        ConnectStraight(_links[7], n.Hub, n.Ports, _portsW.Value, 15);
    }

    /// <summary>A gently curved wire straight from one node to another (used for hub → ports, directly below).</summary>
    private static void ConnectStraight(Link l, Node from, Node to, float watts, float max)
    {
        var dir = Vector2.Normalize(to.Pos - from.Pos + new Vector2(1e-3f, 0));
        var start = from.Pos + dir * (from.R + 14);
        var end = to.Pos - dir * (to.R + 14);
        float dist = Vector2.Distance(start, end);
        l.P0 = start;
        l.P1 = start + dir * dist * 0.33f;
        l.P2 = end - dir * dist * 0.33f;
        l.P3 = end;

        l.Watts = watts;
        l.Intensity = watts < 0.1f ? 0 : Math.Clamp(0.15f + 0.85f * watts / max, 0, 1);
        l.Dir = watts < 0.1f ? 0 : 1;
        l.Color = to.Color;
        l.Visible = to.Visible;
    }

    /// <summary>Short wire from a parent node out to one of its satellites, entering the satellite from the left.</summary>
    private static void ConnectSatellite(Link l, Node parent, Node child, float watts, float max)
    {
        var dir = Vector2.Normalize(child.Pos - parent.Pos + new Vector2(1e-3f, 0));
        var start = parent.Pos + dir * (parent.R + 14);
        var end = child.Pos - new Vector2(child.R + 14, 0);
        float dist = Vector2.Distance(start, end);
        l.P0 = start;
        l.P1 = start + dir * dist * 0.35f;
        l.P2 = end - new Vector2(dist * 0.45f, 0);
        l.P3 = end;

        l.Watts = watts;
        l.Intensity = watts < 0.1f ? 0 : Math.Clamp(0.15f + 0.85f * watts / max, 0, 1);
        l.Dir = watts < 0.1f ? 0 : 1;
        l.Color = child.Color;
        l.Visible = child.Visible;
    }

    private static void Connect(Link l, Node a, Node b, bool sourceSide, float watts, float max, int dir, Color color, bool visible)
    {
        // Leave the side node horizontally; meet the hub radially.
        Node side = sourceSide ? a : b, hub = sourceSide ? b : a;
        var toHub = Vector2.Normalize(hub.Pos - side.Pos);
        var sideOut = new Vector2(MathF.Sign(hub.Pos.X - side.Pos.X), 0);
        var sidePt = side.Pos + sideOut * (side.R + 16);
        var hubPt = hub.Pos - toHub * (hub.R + 14);
        float dx = MathF.Abs(hubPt.X - sidePt.X);
        var sideCtl = sidePt + sideOut * dx * 0.55f;
        var hubCtl = hubPt - toHub * dx * 0.35f;

        if (sourceSide) { l.P0 = sidePt; l.P1 = sideCtl; l.P2 = hubCtl; l.P3 = hubPt; }
        else { l.P0 = hubPt; l.P1 = hubCtl; l.P2 = sideCtl; l.P3 = sidePt; }

        l.Watts = watts;
        l.Intensity = watts < 0.3f ? 0 : Math.Clamp(0.15f + 0.85f * watts / Math.Max(1, max), 0, 1);
        l.Dir = watts < 0.3f ? 0 : dir;
        l.Color = color;
        l.Visible = visible;
    }

    private void UpdateParticles(float dt)
    {
        float boost = _eggs.OverloadActive ? 3f : 1f;
        foreach (var l in _links)
        {
            if (l.Visible && l.Dir != 0)
            {
                l.SpawnAcc += Math.Clamp(l.Watts * 0.7f + 2f, 0, 90) * boost * dt;
                while (l.SpawnAcc >= 1)
                {
                    l.SpawnAcc -= 1;
                    l.Particles.Add(new Particle
                    {
                        T = l.Dir > 0 ? 0 : 1,
                        Dir = l.Dir,
                        Speed = (0.28f + 0.55f * l.Intensity) * (0.8f + 0.4f * (float)_rng.NextDouble()),
                        Size = 1.3f + 2.2f * l.Intensity * (float)_rng.NextDouble(),
                        Offset = ((float)_rng.NextDouble() - 0.5f) * 5f,
                    });
                }
            }

            for (int i = l.Particles.Count - 1; i >= 0; i--)
            {
                var p = l.Particles[i];
                p.T += p.Speed * dt * p.Dir;
                if (p.T < 0 || p.T > 1 || !l.Visible) l.Particles.RemoveAt(i);
                else l.Particles[i] = p;
            }
        }
    }

    private void SpawnBolts(Nodes n, float dt, float w, float h)
    {
        for (int i = _bolts.Count - 1; i >= 0; i--)
        {
            _bolts[i].Life -= dt;
            if (_bolts[i].Life <= 0) _bolts.RemoveAt(i);
        }

        bool overload = _eggs.OverloadActive;
        bool tesla = _eggs.TeslaActive;
        int cap = overload || tesla || _newYear || _overchargeLeft > 0 ? 180 : 60;
        if (_bolts.Count > cap) return;
        float boost = overload ? 6f : 1f;

        // Arcs along the wires: more watts, more crackle.
        foreach (var l in _links)
        {
            if (!l.Visible || (l.Watts < 3 && !overload)) continue;
            float perSecond = Math.Min(10, 0.3f + l.Watts / 18f) * boost;
            if (_rng.NextDouble() < perSecond * dt) _bolts.Add(WireBolt(l));
        }

        // Crackle around the core.
        float coreRate = (0.6f + _system.Value / 22f) * boost;
        if (_rng.NextDouble() < coreRate * dt) _bolts.Add(RadialBolt(n.Hub, overload ? Palette.Hot : Palette.Core, 0.25f, overload ? 1.2f : 0.75f));

        // Overloaded nodes spark (and during a core overload, everything does).
        foreach (var node in n.All)
        {
            if (!node.Visible || node.Kind == NodeKind.Battery && !overload) continue;
            float rate = overload ? 3f : node.Fraction > 0.7f ? (node.Fraction - 0.6f) * 12 : 0;
            if (_rng.NextDouble() < rate * dt) _bolts.Add(RadialBolt(node, node.Color, 0.15f, 0.45f));
        }

        // Tesla coil: arcs leap between circles.
        if (tesla && _rng.NextDouble() < 7 * dt)
        {
            var visible = n.All.Append(n.Hub).Where(x => x.Visible).ToArray();
            if (visible.Length >= 2)
            {
                var a = visible[_rng.Next(visible.Length)];
                var b = visible[_rng.Next(visible.Length)];
                if (!ReferenceEquals(a, b)) _bolts.Add(ArcBetween(a, b));
            }
        }

        // New Year: fireworks made of lightning.
        if (_newYear && _rng.NextDouble() < 4 * dt) Firework(w, h);
    }

    private Bolt ArcBetween(Node a, Node b)
    {
        const int N = 24;
        var dir = Vector2.Normalize(b.Pos - a.Pos);
        var normal = new Vector2(-dir.Y, dir.X);
        var start = a.Pos + dir * (a.R + 4);
        var end = b.Pos - dir * (b.R + 4);
        float len = Vector2.Distance(start, end);
        float amp = Math.Clamp(len * 0.08f, 8, 30);
        var pts = new Vector2[N + 1];
        for (int i = 0; i <= N; i++)
        {
            float u = i / (float)N;
            pts[i] = Vector2.Lerp(start, end, u) + normal * ((float)_rng.NextDouble() * 2 - 1) * amp * MathF.Sin(MathF.PI * u);
        }
        float life = 0.12f + (float)_rng.NextDouble() * 0.14f;
        return new Bolt { Points = pts, Life = life, MaxLife = life, Color = Palette.Lerp(a.Color, b.Color, 0.5f), Width = 1.6f };
    }

    private static readonly Color[] FireworkColors = [Palette.Charger, Palette.Gpu, Palette.BatteryCharge, Palette.BatteryDrain, Palette.Ports, Palette.Core];

    private void Firework(float w, float h)
    {
        var center = new Vector2(w * (0.1f + 0.8f * (float)_rng.NextDouble()), h * (0.08f + 0.5f * (float)_rng.NextDouble()));
        var color = FireworkColors[_rng.Next(FireworkColors.Length)];
        int rays = 12 + _rng.Next(6);
        for (int r = 0; r < rays; r++)
        {
            float angle = r * MathF.PI * 2 / rays + (float)_rng.NextDouble() * 0.3f;
            var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            var normal = new Vector2(-dir.Y, dir.X);
            float length = 40 + (float)_rng.NextDouble() * 60;
            var pts = new Vector2[7];
            for (int i = 0; i < pts.Length; i++)
            {
                float u = i / (float)(pts.Length - 1);
                pts[i] = center + dir * length * u + normal * ((float)_rng.NextDouble() * 2 - 1) * 4 * u;
            }
            float life = 0.5f + (float)_rng.NextDouble() * 0.4f;
            _bolts.Add(new Bolt { Points = pts, Life = life, MaxLife = life, Color = color, Width = 1.3f });
        }
    }

    private Bolt WireBolt(Link l)
    {
        const int N = 14;
        float t0 = (float)_rng.NextDouble() * 0.7f;
        float len = 0.12f + (float)_rng.NextDouble() * 0.3f;
        float amp = 4 + 12 * l.Intensity;
        var pts = new Vector2[N + 1];
        for (int i = 0; i <= N; i++)
        {
            float u = i / (float)N;
            float t = Math.Clamp(t0 + len * u, 0, 1);
            var tan = Vector2.Normalize(BezierTangent(l, t) + new Vector2(1e-4f, 0));
            var normal = new Vector2(-tan.Y, tan.X);
            pts[i] = Bezier(l, t) + normal * ((float)_rng.NextDouble() * 2 - 1) * amp * MathF.Sin(MathF.PI * u);
        }
        float life = 0.07f + (float)_rng.NextDouble() * 0.12f;
        return new Bolt { Points = pts, Life = life, MaxLife = life, Color = l.Color, Width = 1f + l.Intensity };
    }

    private Bolt RadialBolt(Node node, Color color, float minLen, float maxLen, float? life = null)
    {
        const int N = 9;
        float angle = (float)(_rng.NextDouble() * Math.PI * 2);
        var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        var normal = new Vector2(-dir.Y, dir.X);
        var start = node.Pos + dir * (node.R + 2);
        float length = node.R * (minLen + (float)_rng.NextDouble() * (maxLen - minLen));
        var pts = new Vector2[N + 1];
        for (int i = 0; i <= N; i++)
        {
            float u = i / (float)N;
            float bend = MathF.Sin(MathF.PI * u) * node.R * 0.12f;
            pts[i] = start + dir * length * u + normal * ((float)_rng.NextDouble() * 2 - 1) * bend;
        }
        float l = life ?? 0.06f + (float)_rng.NextDouble() * 0.1f;
        return new Bolt { Points = pts, Life = l, MaxLife = l, Color = color, Width = 1.2f };
    }

    // ------------------------------------------------------------------ drawing

    private void DrawBackground(CanvasDrawingSession ds, Nodes n, float w, float h)
    {
        _vignette!.Center = n.Hub.Pos;
        _vignette.RadiusX = w * 0.55f;
        _vignette.RadiusY = h * 0.75f;
        ds.FillRectangle(0, 0, w, h, _vignette);

        const float step = 32;
        var grid = Palette.Grid;
        for (float x = (w / 2) % step; x < w; x += step) ds.DrawLine(x, 0, x, h, grid, 1);
        for (float y = (h / 2) % step; y < h; y += step) ds.DrawLine(0, y, w, y, grid, 1);
    }

    private void DrawHubHalo(CanvasDrawingSession ds, Nodes n)
    {
        var hub = n.Hub;
        float pulse = Pulse();
        _halo!.Center = hub.Pos;
        _halo.RadiusX = _halo.RadiusY = hub.R * (1.55f + 0.08f * pulse);
        _halo.Opacity = 0.35f + 0.4f * pulse * Math.Clamp(_system.Value / 60f, 0.3f, 1f);
        ds.FillCircle(hub.Pos, hub.R * 1.7f, _halo);
    }

    private void EnsureTargets(ICanvasResourceCreatorWithDpi rc, float w, float h)
    {
        if (_glow is not null && _static is not null &&
            Math.Abs(_glow.Size.Width - w) < 0.5 && Math.Abs(_glow.Size.Height - h) < 0.5 && Math.Abs(_glow.Dpi - rc.Dpi) < 0.1f)
            return;

        _glow?.Dispose();
        _static?.Dispose();
        _glow = new CanvasRenderTarget(rc, w, h, rc.Dpi);
        _static = new CanvasRenderTarget(rc, w, h, rc.Dpi);
        _staticKey = null;

        // The blur sources never change object, so Direct2D can keep the effect graph realized.
        _blurWide!.Source = _glow;
        _blurTight!.Source = _glow;
    }

    /// <summary>Background, grid, dim wires, node plates and gauge tracks only change on resize or layout change.</summary>
    private void EnsureStaticLayer(ICanvasResourceCreator rc, Nodes nodes, float w, float h)
    {
        var key = $"{w:0}x{h:0}|{nodes.Battery.Visible}|{nodes.Gpu.Visible}|{nodes.Screen.Visible}|{nodes.Fans.Visible}|{nodes.Ports.Visible}|{nodes.R:0.0}|{_piDay}";
        if (key == _staticKey) return;
        _staticKey = key;

        using var ds = _static!.CreateDrawingSession();
        ds.Clear(Palette.Background);
        DrawBackground(ds, nodes, w, h);
        foreach (var link in _links)
            if (link.Visible) ds.DrawGeometry(link.Geometry, Palette.Wire, 3f);

        foreach (var n in nodes.All.Append(nodes.Hub))
        {
            if (!n.Visible) continue;
            ds.FillCircle(n.Pos, n.R, Palette.Argb(0xF0, 0x06, 0x0B, 0x16));
            if (_piDay) DrawPiTicks(ds, n, 0, GaugeTicks, Palette.Wire);
            else ds.DrawGeometry(Ticks(rc, n.R, GaugeTicks), n.Pos, Palette.Wire, 2.5f, _roundCap);
        }
    }

    /// <summary>Pi Day (March 14): gauge ticks become little π symbols.</summary>
    private void DrawPiTicks(CanvasDrawingSession ds, Node n, int from, int to, Color color)
    {
        _piFmt ??= new CanvasTextFormat
        {
            FontFamily = "Bahnschrift", FontSize = 10, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center,
        };
        for (int i = from; i < to; i++)
        {
            float a = GaugeStart + GaugeSweep * (i + 0.5f) / GaugeTicks;
            DrawCentered(ds, "π", n.Pos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * (n.R + 9), _piFmt, color);
        }
    }

    private void DrawNodeRings(CanvasDrawingSession ds, ICanvasResourceCreator rc, Node n)
    {
        ds.DrawCircle(n.Pos, n.R, n.Color.WithAlpha(n.Dimmed ? 0.15f : 0.3f), 1.5f);

        // Slowly rotating dashed inner ring; spins faster under load.
        int key = (int)(n.R * 10);
        if (!_dashRings.TryGetValue(key, out var ring))
        {
            using var circle = CanvasGeometry.CreateCircle(rc, Vector2.Zero, n.R - 7);
            ring = CanvasCachedGeometry.CreateStroke(circle, 1.2f, _dash, _tolerance);
            _dashRings[key] = ring;
        }
        float angle = _time * (0.08f + 0.9f * n.Fraction) * (n.Kind == NodeKind.Hub ? -1 : 1);
        var saved = ds.Transform;
        ds.Transform = Matrix3x2.CreateRotation(angle) * Matrix3x2.CreateTranslation(n.Pos) * saved;
        ds.DrawCachedGeometry(ring, n.Color.WithAlpha(n.Dimmed ? 0.12f : 0.35f));
        ds.Transform = saved;
    }

    private CanvasCachedGeometry LinkStroke(Link l, float width)
    {
        int q = (int)MathF.Round(width * 4);
        if (!l.Strokes.TryGetValue(q, out var cached))
        {
            cached = CanvasCachedGeometry.CreateStroke(l.Geometry, q / 4f, _roundCap, _tolerance);
            l.Strokes[q] = cached;
        }
        return cached;
    }

    private void DrawNodeGlow(CanvasDrawingSession g, ICanvasResourceCreator rc, Node n)
    {
        if (n.Dimmed)
        {
            // Sleeping / unplugged: a slow breathing ring only.
            float breathe = 0.12f + 0.1f * (0.5f + 0.5f * MathF.Sin(_time * 1.3f));
            g.DrawCircle(n.Pos, n.R, n.Color.WithAlpha(breathe), 1.5f);
            return;
        }

        g.DrawCircle(n.Pos, n.R, n.Color.WithAlpha(0.55f), 1.8f);
        DrawLitTicks(g, rc, n, n.Color.WithAlpha(0.8f), Palette.Lerp(n.Color, Palette.Core, 0.6f));
    }

    private void DrawLitTicks(CanvasDrawingSession g, ICanvasResourceCreator rc, Node n, Color color, Color tip)
    {
        int lit = (int)MathF.Round(n.Fraction * GaugeTicks);
        if (n.Fraction > 0.005f) lit = Math.Max(lit, 1);
        if (lit == 0) return;
        if (_piDay)
        {
            DrawPiTicks(g, n, 0, lit - 1, color);
            DrawPiTicks(g, n, lit - 1, lit, tip);
            return;
        }
        if (lit > 1)
        {
            var key = ((int)(n.R * 10), lit - 1);
            if (!_tickStrokes.TryGetValue(key, out var ticks))
            {
                ticks = CanvasCachedGeometry.CreateStroke(Ticks(rc, n.R, lit - 1), 2.5f, _roundCap, _tolerance);
                _tickStrokes[key] = ticks;
            }
            g.DrawCachedGeometry(ticks, n.Pos, color);
        }

        float a = GaugeStart + GaugeSweep * (lit - 0.5f) / GaugeTicks;
        var d = new Vector2(MathF.Cos(a), MathF.Sin(a));
        g.DrawLine(n.Pos + d * (n.R + 6), n.Pos + d * (n.R + 12), tip, 2.5f, _roundCap);
    }

    private void DrawHubGlow(CanvasDrawingSession g, ICanvasResourceCreator rc, Node hub)
    {
        float pulse = Pulse();
        g.DrawCircle(hub.Pos, hub.R, Palette.Lerp(hub.Color, Palette.Core, 0.3f * pulse), 2.2f + 1.6f * pulse);

        // Three pairs of counter-rotating arc segments (cached geometry, rotated by transform).
        EnsureArcs(rc, hub.R);
        float load = Math.Clamp(_system.Value / 120f, 0.05f, 1f);
        var saved = g.Transform;
        for (int k = 0; k < 3; k++)
        {
            float a0 = _time * (0.4f + 1.6f * load) + k * MathF.PI * 2 / 3;
            g.Transform = Matrix3x2.CreateRotation(a0) * Matrix3x2.CreateTranslation(hub.Pos) * saved;
            g.DrawCachedGeometry(_arcInner, hub.Color.WithAlpha(0.7f));
            float a1 = -_time * (0.25f + 1f * load) + k * MathF.PI * 2 / 3 + 0.5f;
            g.Transform = Matrix3x2.CreateRotation(a1) * Matrix3x2.CreateTranslation(hub.Pos) * saved;
            g.DrawCachedGeometry(_arcOuter, Palette.Platform.WithAlpha(0.6f));
        }
        g.Transform = saved;

        DrawLitTicks(g, rc, hub, hub.Color.WithAlpha(0.8f), Palette.Core);
    }

    private void EnsureArcs(ICanvasResourceCreator rc, float hubR)
    {
        if (_arcInner is not null && Math.Abs(_arcR - hubR) < 0.01f) return;
        _arcInner?.Dispose();
        _arcOuter?.Dispose();
        _arcR = hubR;
        _arcInner = Arc(rc, hubR + 20, MathF.PI / 4.5f, 2f);
        _arcOuter = Arc(rc, hubR + 28, MathF.PI / 9f, 1.2f);

        CanvasCachedGeometry Arc(ICanvasResourceCreator rc, float r, float sweep, float width)
        {
            using var pb = new CanvasPathBuilder(rc);
            pb.BeginFigure(new Vector2(r, 0));
            pb.AddArc(Vector2.Zero, r, r, 0, sweep);
            pb.EndFigure(CanvasFigureLoop.Open);
            using var geo = CanvasGeometry.CreatePath(pb);
            return CanvasCachedGeometry.CreateStroke(geo, width, _roundCap, _tolerance);
        }
    }

    /// <summary>Gauge ticks 0..count-1 around a ring of radius r, centred on the origin. Cached.</summary>
    private CanvasGeometry Ticks(ICanvasResourceCreator rc, float r, int count)
    {
        var key = ((int)(r * 10), count);
        if (_ticks.TryGetValue(key, out var geo)) return geo;

        using var pb = new CanvasPathBuilder(rc);
        for (int i = 0; i < count; i++)
        {
            float a = GaugeStart + GaugeSweep * (i + 0.5f) / GaugeTicks;
            var d = new Vector2(MathF.Cos(a), MathF.Sin(a));
            pb.BeginFigure(d * (r + 6));
            pb.AddLine(d * (r + 12));
            pb.EndFigure(CanvasFigureLoop.Open);
        }
        geo = CanvasGeometry.CreatePath(pb);
        _ticks[key] = geo;
        return geo;
    }

    private static void EnsureGeometry(ICanvasResourceCreator rc, Link l)
    {
        if (l.Geometry is not null && l.GeoP0 == l.P0 && l.GeoP3 == l.P3 && l.GeoP1 == l.P1 && l.GeoP2 == l.P2) return;
        l.Geometry?.Dispose();
        foreach (var c in l.Strokes.Values) c.Dispose();
        l.Strokes.Clear();
        using var pb = new CanvasPathBuilder(rc);
        pb.BeginFigure(l.P0);
        pb.AddCubicBezier(l.P1, l.P2, l.P3);
        pb.EndFigure(CanvasFigureLoop.Open);
        l.Geometry = CanvasGeometry.CreatePath(pb);
        (l.GeoP0, l.GeoP1, l.GeoP2, l.GeoP3) = (l.P0, l.P1, l.P2, l.P3);
    }

    /// <summary>All particles go out in one sprite-batch draw call (a soft dot bitmap, tinted per particle).</summary>
    private void DrawParticles(CanvasDrawingSession g)
    {
        if (_dot is null) return;
        bool batch = _spriteBatchSupported;
        using var sb = batch ? g.CreateSpriteBatch(CanvasSpriteSortMode.None, CanvasImageInterpolation.Linear) : null;

        foreach (var l in _links)
        {
            if (!l.Visible) continue;
            var tint = new Vector4(l.Color.R / 255f, l.Color.G / 255f, l.Color.B / 255f, 1f);
            foreach (var p in l.Particles)
            {
                var tan = Vector2.Normalize(BezierTangent(l, p.T) + new Vector2(1e-4f, 0));
                var pos = Bezier(l, p.T) + new Vector2(-tan.Y, tan.X) * p.Offset;
                float fade = MathF.Min(1, MathF.Min(p.T, 1 - p.T) * 8);
                float outer = p.Size * 2.2f, inner = p.Size * 0.9f;
                var outerRect = new Rect(pos.X - outer, pos.Y - outer, outer * 2, outer * 2);
                var innerRect = new Rect(pos.X - inner, pos.Y - inner, inner * 2, inner * 2);
                if (sb is not null)
                {
                    sb.Draw(_dot, outerRect, tint with { W = 0.95f * fade });
                    sb.Draw(_dot, innerRect, new Vector4(1, 1, 1, fade));
                }
                else
                {
                    g.FillCircle(pos, p.Size, l.Color.WithAlpha(0.9f * fade));
                    g.FillCircle(pos, p.Size * 0.45f, Palette.Core.WithAlpha(fade));
                }
            }
        }
    }

    private static void DrawBolt(CanvasDrawingSession g, Bolt b)
    {
        float a = Math.Clamp(b.Life / b.MaxLife, 0, 1);
        for (int i = 0; i < b.Points.Length - 1; i++)
        {
            g.DrawLine(b.Points[i], b.Points[i + 1], b.Color.WithAlpha(0.85f * a), b.Width + 1.5f);
            g.DrawLine(b.Points[i], b.Points[i + 1], Palette.Core.WithAlpha(a), b.Width * 0.5f);
        }
    }

    private void DrawValue(CanvasDrawingSession ds, Node n, Color color, bool glowPass)
    {
        var fmt = n.Kind switch
        {
            NodeKind.Hub => _hubValueFmt!,
            NodeKind.Screen or NodeKind.Fans or NodeKind.Ports => _satValueFmt!,
            _ => _valueFmt!,
        };
        var center = n.Pos + new Vector2(0, -n.R * 0.06f);
        if (_reveal < 1) DrawPlaceholder(ds, n, center, fmt.FontSize, color, glowPass, 1 - _reveal);
        if (_loading) return;

        string text = n.NoValue ? "—" : FormatW(n.Kind == NodeKind.Battery ? n.Signed : n.Value, n.Kind == NodeKind.Battery);
        var c = glowPass ? color.WithAlpha(n.Dimmed ? 0.2f : 0.75f) : (n.Dimmed ? Palette.Dim : Palette.Text);
        DrawCentered(ds, text, center, fmt, Faded(c, _reveal));
    }

    /// <summary>
    /// The loading placeholder where a number will be: a rounded bar in the circle's colour, brightened by a soft
    /// highlight that sweeps across the whole diagram from left to right.
    /// </summary>
    private void DrawPlaceholder(CanvasDrawingSession ds, Node n, Vector2 center, float fontSize, Color color, bool glowPass, float opacity)
    {
        float width = n.R * (n.Kind == NodeKind.Hub ? 0.95f : 0.85f);
        float height = Math.Max(6f, fontSize * 0.42f);
        float sweepX = ((_time * 0.55f) % 1.4f - 0.2f) * Math.Max(1, _canvasW);
        float d = (center.X - sweepX) / Math.Max(1, _canvasW * 0.14f);
        float highlight = MathF.Exp(-d * d);
        float alpha = (glowPass ? 0.10f + 0.45f * highlight : 0.16f + 0.34f * highlight) * opacity;
        ds.FillRoundedRectangle(new Rect(center.X - width / 2, center.Y - height / 2, width, height), height / 2, height / 2, color.WithAlpha(alpha));
    }

    private static Color Faded(Color c, float k) => k >= 1 ? c : Color.FromArgb((byte)(c.A * Math.Clamp(k, 0, 1)), c.R, c.G, c.B);

    private void DrawLabels(CanvasDrawingSession ds, Node n)
    {
        DrawValue(ds, n, n.Color, glowPass: false);
        bool satellite = n.Kind is NodeKind.Screen or NodeKind.Fans or NodeKind.Ports;
        if (!_loading)
            DrawCentered(ds, "W", n.Pos + new Vector2(0, n.R * (satellite ? 0.45f : 0.38f)), satellite ? _subFmt! : _unitFmt!,
                Faded(n.Color.WithAlpha(n.Dimmed ? 0.4f : 0.85f), _reveal));

        if (n.Kind == NodeKind.Ports)
        {
            // The wire comes in from above, so the labels sit beside the circle instead.
            var side = n.Pos + new Vector2(n.R + 62, 0);
            DrawCentered(ds, n.Label, side + new Vector2(0, -9), _satLabelFmt!, n.Dimmed ? Palette.Dim : n.Color);
            DrawCentered(ds, n.Sub, side + new Vector2(0, 9), _subFmt!, Palette.Dim);
            return;
        }

        if (satellite)
        {
            DrawCentered(ds, n.Label, n.Pos + new Vector2(0, -n.R - 22), _satLabelFmt!, n.Dimmed ? Palette.Dim : n.Color);
            DrawCentered(ds, n.Sub, n.Pos + new Vector2(0, n.R + 13), _subFmt!, Palette.Dim);
            return;
        }

        if (n.Kind == NodeKind.Hub)
        {
            DrawCentered(ds, n.Label, n.Pos + new Vector2(0, -n.R * 0.48f), _labelFmt!, _eggs.SixGodActive ? Palette.Gold : Palette.Dim);
            // Above the core, so the wire down to USB PORTS never runs through it.
            DrawCentered(ds, n.Sub, n.Pos + new Vector2(0, -n.R - 46), _subFmt!, n.Color.WithAlpha(0.8f));
            return;
        }

        DrawCentered(ds, n.Label, n.Pos + new Vector2(0, -n.R - 24), _labelFmt!, n.Dimmed ? Palette.Dim : n.Color);
        DrawCentered(ds, n.Sub, n.Pos + new Vector2(0, n.R + 14), _subFmt!, Palette.Dim);
    }

    /// <summary>Draws text centred on a point, reusing laid-out text (DirectWrite layout is the expensive part).</summary>
    private void DrawCentered(CanvasDrawingSession ds, string text, Vector2 center, CanvasTextFormat fmt, Color color)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (!_layouts.TryGetValue((text, fmt), out var layout))
        {
            if (_layouts.Count > 400) ClearLayouts();
            layout = new CanvasTextLayout(ds, text, fmt, 400, 80);
            _layouts[(text, fmt)] = layout;
        }
        ds.DrawTextLayout(layout, center.X - 200, center.Y - 40, color);
    }

    private void ClearLayouts()
    {
        foreach (var l in _layouts.Values) l.Dispose();
        _layouts.Clear();
    }

    private void ClearGeometryCaches()
    {
        foreach (var g in _ticks.Values) g.Dispose();
        _ticks.Clear();
        foreach (var g in _tickStrokes.Values) g.Dispose();
        _tickStrokes.Clear();
        foreach (var g in _dashRings.Values) g.Dispose();
        _dashRings.Clear();
        _arcInner?.Dispose(); _arcOuter?.Dispose();
        _arcInner = _arcOuter = null;
        foreach (var l in _links)
        {
            l.Geometry?.Dispose();
            l.Geometry = null;
            foreach (var c in l.Strokes.Values) c.Dispose();
            l.Strokes.Clear();
        }
        _glow?.Dispose(); _static?.Dispose(); _frame?.Dispose(); _rainAtlas?.Dispose();
        _glow = _static = _frame = _rainAtlas = null;
        _hudLayout?.Dispose();
        _hudLayout = null;
        _staticKey = null;
    }

    private void EnsureFonts(float r)
    {
        int key = (int)r;
        if (key == _fontKey) return;
        _fontKey = key;
        ClearLayouts();

        static CanvasTextFormat F(float size, Windows.UI.Text.FontWeight weight) => new()
        {
            FontFamily = "Bahnschrift",
            FontSize = size,
            FontWeight = weight,
            HorizontalAlignment = CanvasHorizontalAlignment.Center,
            VerticalAlignment = CanvasVerticalAlignment.Center,
            WordWrapping = CanvasWordWrapping.NoWrap,
        };

        _valueFmt?.Dispose(); _unitFmt?.Dispose(); _labelFmt?.Dispose(); _subFmt?.Dispose(); _hubValueFmt?.Dispose();
        _satValueFmt?.Dispose(); _satLabelFmt?.Dispose();
        _valueFmt = F(r * 0.46f, Microsoft.UI.Text.FontWeights.SemiBold);
        _satValueFmt = F(Math.Max(22f, r * 0.62f) * 0.5f, Microsoft.UI.Text.FontWeights.SemiBold);
        _satLabelFmt = F(Math.Max(10, r * 0.18f), Microsoft.UI.Text.FontWeights.SemiBold);
        _hubValueFmt = F(r * 1.3f * 0.46f, Microsoft.UI.Text.FontWeights.SemiBold);
        _unitFmt = F(Math.Max(10, r * 0.2f), Microsoft.UI.Text.FontWeights.Normal);
        _labelFmt = F(Math.Max(11, r * 0.2f), Microsoft.UI.Text.FontWeights.SemiBold);
        _subFmt = F(Math.Max(10, r * 0.17f), Microsoft.UI.Text.FontWeights.Normal);
    }

    private float Pulse() => 0.5f + 0.5f * MathF.Sin(_time * (2f + _system.Value / 25f));

    private static string FormatW(float w, bool signed)
    {
        float a = MathF.Abs(w);
        string body = a >= 100 ? a.ToString("0", Inv) : a.ToString("0.0", Inv);
        if (!signed || a < 0.05f) return body;
        return (w > 0 ? "+" : "−") + body;
    }

    private static Vector2 Bezier(Link l, float t)
    {
        float u = 1 - t;
        return u * u * u * l.P0 + 3 * u * u * t * l.P1 + 3 * u * t * t * l.P2 + t * t * t * l.P3;
    }

    private static Vector2 BezierTangent(Link l, float t)
    {
        float u = 1 - t;
        return 3 * u * u * (l.P1 - l.P0) + 6 * u * t * (l.P2 - l.P1) + 3 * t * t * (l.P3 - l.P2);
    }

    private bool _disposed;

    public void Dispose()
    {
        _disposed = true;
        _blurWide?.Dispose(); _blurTight?.Dispose();
        _dash?.Dispose(); _roundCap?.Dispose();
        _halo?.Dispose(); _vignette?.Dispose();
        _valueFmt?.Dispose(); _unitFmt?.Dispose(); _labelFmt?.Dispose(); _subFmt?.Dispose(); _hubValueFmt?.Dispose();
        _satValueFmt?.Dispose(); _satLabelFmt?.Dispose();
        ClearLayouts();
        ClearGeometryCaches();
        _dot?.Dispose();
        _green?.Dispose();
        _rainFmt?.Dispose(); _piFmt?.Dispose(); _hudFmt?.Dispose();
    }

    // ------------------------------------------------------------------ types

    private enum NodeKind { Hub, Charger, Battery, Cpu, Gpu, Platform, Screen, Fans, Ports }

    private sealed class Node
    {
        public NodeKind Kind;
        public Vector2 Pos;
        public float R;
        public bool Visible;
        public bool Dimmed;
        /// <summary>No reading at all: draw "—" instead of a number.</summary>
        public bool NoValue;
        public string Label = "";
        public string Sub = "";
        public float Value;
        public float Signed;
        public float Fraction;
        public Color Color;
    }

    private sealed record Nodes(Node Hub, Node Charger, Node Battery, Node Cpu, Node Gpu, Node Platform, Node Screen, Node Fans, Node Ports, float R)
    {
        public Node[] All { get; } = [Charger, Battery, Cpu, Gpu, Platform, Screen, Fans, Ports];
    }

    private sealed class Link
    {
        public Vector2 P0, P1, P2, P3;
        public float Watts, Intensity, SpawnAcc;
        public int Dir;
        public bool Visible;
        public Color Color;
        public readonly List<Particle> Particles = new();
        public CanvasGeometry? Geometry;
        public Vector2 GeoP0, GeoP1, GeoP2, GeoP3;
        public readonly Dictionary<int, CanvasCachedGeometry> Strokes = new();
    }

    private struct Particle
    {
        public float T, Speed, Size, Offset;
        public int Dir;
    }

    private sealed class Bolt
    {
        public Vector2[] Points = [];
        public float Life, MaxLife, Width;
        public Color Color;
    }

    private sealed class Smoothed
    {
        public float Value, Target;
        public void Step(float dt) => Value += (Target - Value) * (1 - MathF.Exp(-5f * dt));
    }
}
