using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using PowerDraw.Fun;
using PowerDraw.Model;
using Windows.Foundation;
using Windows.UI;

namespace PowerDraw.Rendering;

/// <summary>
/// "X-Ray": the inside of a gaming laptop seen from above. Twin fans at the rear corners, copper heat pipes from the
/// CPU and GPU, the battery pack across the front, the charger plugged into the side, the screen cable at the hinge.
/// Energy flows from the charger through the board to each part, and into or out of the battery.
/// Generic artwork inspired by the shape of gaming laptops; no brands. Layout is on the 1000 × 620 design canvas.
/// </summary>
internal sealed class XRayRenderer : SceneRenderer
{
    private const float BodyX = 190, BodyY = 95, BodyW = 620, BodyH = 470;
    private static readonly Rect BoardArea = new(250, 135, 500, 200);
    private static readonly Rect CpuDie = new(435, 195, 40, 40);
    private static readonly Rect GpuDie = new(540, 189, 60, 52);
    private static readonly Rect Battery = new(300, 360, 400, 170);
    private static readonly Rect Brick = new(60, 282, 80, 36);
    private static readonly Vector2 LeftFan = new(300, 200), RightFan = new(700, 200);
    private const float FanR = 56;

    private readonly Flow _charger, _cpuTrace, _gpuTrace, _battery, _screen, _fanL, _fanR, _usb;
    private readonly Ease _cpu = new(), _gpu = new(), _supply = new(), _batteryW = new(), _screenW = new(), _fansW = new(),
        _usbW = new(), _system = new(), _soc = new();
    private float _leftAngle, _rightAngle, _cpuPeak = 45;

    public XRayRenderer(EasterEggs eggs) : base(eggs)
    {
        _charger = new Flow(new(140, 300), new(192, 300), new(262, 300)) { Color = Palette.Charger, Width = 4 };
        _cpuTrace = new Flow(new(330, 288), new(410, 252), new(437, 236)) { Color = Palette.Cpu, Width = 2.5f };
        _gpuTrace = new Flow(new(330, 312), new(480, 325), new(545, 325), new(545, 243)) { Color = Palette.Gpu, Width = 2.5f };
        _battery = new Flow(new(300, 312), new(300, 342), new(500, 342), new(500, 362)) { Color = Palette.BatteryCharge, Width = 3 };
        _screen = new Flow(new(500, 160), new(500, 100), new(500, 80)) { Color = Palette.Screen, Width = 2.5f };
        _fanL = new Flow(new(380, 165), new(352, 182)) { Color = Palette.Fans, Width = 2 };
        _fanR = new Flow(new(620, 165), new(648, 182)) { Color = Palette.Fans, Width = 2 };
        _usb = new Flow(new(750, 300), new(810, 300), new(878, 300)) { Color = Palette.Ports, Width = 3 };
    }

    protected override void Update(PowerSnapshot? s, float dt)
    {
        if (s is not null)
        {
            _cpu.Target = (float)(s.Cpu?.PackageW ?? 0);
            _gpu.Target = (float)(s.Gpu is { Awake: true } g ? g.PowerW ?? 0 : 0);
            _supply.Target = (float)(s.OnAc ? s.ChargerW : 0);
            _batteryW.Target = (float)s.BatteryFlowW;
            _screenW.Target = (float)(s.Screen?.Watts ?? 0);
            _fansW.Target = (float)(s.Fans?.Watts ?? 0);
            _usbW.Target = (float)(s.Ports?.Watts ?? 0);
            _system.Target = (float)s.SystemW;
            _soc.Target = (float)(s.Battery?.Percent ?? 0);
            _cpuPeak = Math.Max(_cpuPeak, _cpu.Target);
        }
        foreach (var e in new[] { _cpu, _gpu, _supply, _batteryW, _screenW, _fansW, _usbW, _system, _soc }) e.Step(dt);

        double rating = s?.ChargerRatingW ?? 240;
        double gpuMax = s?.Gpu?.MaxLimitW ?? s?.Gpu?.LimitW ?? 140;
        Set(_charger, _supply.Value, (float)(rating * 0.6));
        Set(_cpuTrace, _cpu.Value, _cpuPeak);
        Set(_gpuTrace, _gpu.Value, (float)gpuMax);
        Set(_battery, Math.Abs(_batteryW.Value), 80);
        // Into the battery while charging, out of it while it supplies power.
        _battery.Direction = _batteryW.Value > 0.5f ? 1 : _batteryW.Value < -0.5f ? -1 : 0;
        _battery.Color = _batteryW.Value > 0.5f ? Palette.BatteryCharge : Palette.BatteryDrain;
        Set(_screen, _screenW.Value, 8);
        Set(_fanL, _fansW.Value, 6);
        Set(_fanR, _fansW.Value, 6);
        Set(_usb, _usbW.Value, 15);
        _usb.Direction = s?.Ports is null ? 0 : 1;
        foreach (var f in new[] { _charger, _cpuTrace, _gpuTrace, _battery, _screen, _fanL, _fanR, _usb }) f.Update(dt);

        // Fans: the laptop's real fan speeds when it reports them (ASUS), otherwise follow the load.
        var fans = s?.Fans?.Fans;
        float RadPerSec(int index, float fallback) =>
            fans is { Count: > 0 } ? fans[Math.Min(index, fans.Count - 1)].Rpm / 400f : fallback;
        float load = Math.Clamp((_cpu.Value + _gpu.Value) / 120f, 0, 1);
        _leftAngle += dt * RadPerSec(0, 2 + 8 * load);
        _rightAngle -= dt * RadPerSec(1, 2 + 8 * load);
    }

    private static void Set(Flow f, float watts, float max)
    {
        f.Watts = watts;
        f.MaxWatts = Math.Max(1, max);
    }

    protected override string StaticKey(PowerSnapshot? s) =>
        (s?.Ports is null ? "" : "usb") + (s?.Battery is null ? "|nobat" : "") + (s?.Screen is null ? "|noscreen" : "");

    // ------------------------------------------------------------------ static artwork

    protected override void DrawStatic(CanvasDrawingSession ds, PowerSnapshot? s)
    {
        var edge = Palette.Charger.WithAlpha(0.35f);
        var dark = Color.FromArgb(0xFF, 0x07, 0x0D, 0x18);
        var darker = Color.FromArgb(0xFF, 0x05, 0x09, 0x11);

        // Base: body, hinge strip with two hinges, rear and side vents.
        RoundedBox(ds, BodyX, BodyY, BodyW, BodyH, 26, darker, edge, 2);
        ds.FillRectangle(new Rect(BodyX + 20, BodyY + 2, BodyW - 40, 22), dark);
        RoundedBox(ds, 262, BodyY + 4, 70, 18, 4, Color.FromArgb(0xFF, 0x0E, 0x16, 0x24), edge);
        RoundedBox(ds, 668, BodyY + 4, 70, 18, 4, Color.FromArgb(0xFF, 0x0E, 0x16, 0x24), edge);
        for (float x = 205; x < 340; x += 7) ds.DrawLine(x, BodyY + 28, x, BodyY + 40, Palette.Grid, 2);
        for (float x = 662; x < 797; x += 7) ds.DrawLine(x, BodyY + 28, x, BodyY + 40, Palette.Grid, 2);
        for (float y = 150; y < 260; y += 7)
        {
            ds.DrawLine(BodyX + 2, y, BodyX + 10, y, Palette.Grid, 2);
            ds.DrawLine(BodyX + BodyW - 10, y, BodyX + BodyW - 2, y, Palette.Grid, 2);
        }

        // Mainboard, with RAM, SSD, power stages (by the charger port) and the video memory around the GPU.
        RoundedBox(ds, (float)BoardArea.X, (float)BoardArea.Y, (float)BoardArea.Width, (float)BoardArea.Height, 10,
            Color.FromArgb(0xFF, 0x0A, 0x13, 0x22), Palette.Platform.WithAlpha(0.3f));
        for (int i = 0; i < 6; i++) ds.DrawLine(370, 150 + i * 9, 420, 150 + i * 9, Palette.Platform.WithAlpha(0.08f), 1);
        RoundedBox(ds, 360, 268, 110, 14, 2, dark, Palette.Platform.WithAlpha(0.4f));
        RoundedBox(ds, 360, 290, 110, 14, 2, dark, Palette.Platform.WithAlpha(0.4f));
        RoundedBox(ds, 560, 280, 120, 16, 2, Color.FromArgb(0xFF, 0x10, 0x1C, 0x30), Palette.Platform.WithAlpha(0.45f));
        for (int i = 0; i < 4; i++) RoundedBox(ds, 266 + i * 16, 290, 12, 12, 2, dark, Palette.Charger.WithAlpha(0.3f));
        foreach (var (x, y) in new[] { (528f, 180f), (604f, 180f), (528f, 240f), (604f, 240f), (566f, 172f), (566f, 246f) })
            ds.FillRectangle(new Rect(x, y, 10, 8), Color.FromArgb(0xFF, 0x14, 0x1A, 0x2E));

        // Fan housings.
        ds.FillCircle(LeftFan, FanR + 6, darker);
        ds.DrawCircle(LeftFan, FanR + 6, edge, 1.5f);
        ds.FillCircle(RightFan, FanR + 6, darker);
        ds.DrawCircle(RightFan, FanR + 6, edge, 1.5f);

        // Heat pipes (copper), drawn under the dies.
        var copper = Color.FromArgb(0xFF, 0x5A, 0x38, 0x1C);
        foreach (var pipe in HeatPipes)
            for (int i = 1; i < pipe.Length; i++) ds.DrawLine(pipe[i - 1], pipe[i], copper, 7);

        // The dies.
        RoundedBox(ds, (float)CpuDie.X, (float)CpuDie.Y, (float)CpuDie.Width, (float)CpuDie.Height, 4, Color.FromArgb(0xFF, 0x10, 0x1A, 0x2C), Palette.Cpu.WithAlpha(0.6f));
        RoundedBox(ds, (float)GpuDie.X, (float)GpuDie.Y, (float)GpuDie.Width, (float)GpuDie.Height, 4, Color.FromArgb(0xFF, 0x12, 0x14, 0x2C), Palette.Gpu.WithAlpha(0.6f));

        // Battery pack: cells.
        if (s?.Battery is not null || s is null)
        {
            RoundedBox(ds, (float)Battery.X, (float)Battery.Y, (float)Battery.Width, (float)Battery.Height, 10, Color.FromArgb(0xFF, 0x08, 0x10, 0x1C), Palette.BatteryIdle.WithAlpha(0.45f), 1.5f);
            for (int i = 1; i < 4; i++) ds.DrawLine((float)Battery.X + i * 100, (float)Battery.Y + 8, (float)Battery.X + i * 100, (float)(Battery.Y + Battery.Height - 8), Palette.BatteryIdle.WithAlpha(0.15f), 1);
            ds.DrawLine((float)Battery.X + 8, (float)(Battery.Y + Battery.Height / 2), (float)(Battery.X + Battery.Width - 8), (float)(Battery.Y + Battery.Height / 2), Palette.BatteryIdle.WithAlpha(0.15f), 1);
        }

        // Charger brick outside, its cable and the port on the side.
        RoundedBox(ds, (float)Brick.X, (float)Brick.Y, (float)Brick.Width, (float)Brick.Height, 6, dark, Palette.Charger.WithAlpha(0.5f));
        var sleeve = Color.FromArgb(0xFF, 0x12, 0x1C, 0x2E);
        _charger.DrawCable(ds, sleeve);
        RoundedBox(ds, BodyX - 4, 292, 10, 16, 2, dark, Palette.Charger.WithAlpha(0.6f));

        if (s?.Ports is not null)
        {
            _usb.DrawCable(ds, sleeve);
            RoundedBox(ds, BodyX + BodyW - 6, 293, 10, 14, 2, dark, Palette.Ports.WithAlpha(0.6f));
            RoundedBox(ds, 878, 278, 24, 44, 5, Color.FromArgb(0xFF, 0x0B, 0x12, 0x1E), Palette.Ports.WithAlpha(0.7f));
        }
    }

    private static readonly Vector2[][] HeatPipes =
    [
        [new(437, 212), new(400, 205), new(352, 200)],
        [new(455, 228), new(520, 226), new(600, 220), new(648, 205)],
        [new(600, 205), new(632, 200), new(648, 196)],
    ];

    // ------------------------------------------------------------------ live parts

    protected override void DrawGlow(CanvasDrawingSession ds, PowerSnapshot? s)
    {
        float cpuLoad = Math.Clamp(_cpu.Value / _cpuPeak, 0, 1);
        float gpuLoad = _gpuTrace.Load;
        bool gpuAwake = s?.Gpu is { Awake: true };

        // Heat pipes warm up with the load: dull copper to glowing orange.
        float heat = Math.Max(cpuLoad, gpuAwake ? gpuLoad : 0);
        var hot = Palette.Lerp(Color.FromArgb(255, 0xB8, 0x73, 0x33), Palette.Hot, Math.Clamp((heat - 0.6f) / 0.4f, 0, 1));
        foreach (var pipe in HeatPipes)
            for (int i = 1; i < pipe.Length; i++) ds.DrawLine(pipe[i - 1], pipe[i], hot.WithAlpha(0.12f + 0.55f * heat), 3);

        var cpuColor = Palette.Lerp(Palette.Cpu, Palette.Hot, Math.Clamp((cpuLoad - 0.7f) / 0.3f, 0, 1));
        ds.FillRectangle(new Rect(CpuDie.X + 8, CpuDie.Y + 8, CpuDie.Width - 16, CpuDie.Height - 16), cpuColor.WithAlpha(0.25f + 0.7f * cpuLoad));
        var gpuColor = Palette.Lerp(Palette.Gpu, Palette.Hot, Math.Clamp((gpuLoad - 0.75f) / 0.25f, 0, 1));
        ds.FillRectangle(new Rect(GpuDie.X + 10, GpuDie.Y + 10, GpuDie.Width - 20, GpuDie.Height - 20), gpuColor.WithAlpha(gpuAwake ? 0.25f + 0.7f * gpuLoad : 0.05f));

        // Battery charge level.
        if (s?.Battery is not null)
        {
            float level = Math.Clamp(_soc.Value / 100f, 0, 1);
            var color = _batteryW.Value > 0.5f ? Palette.BatteryCharge : _batteryW.Value < -0.5f ? Palette.BatteryDrain : Palette.BatteryIdle;
            // Only the level's edge glows; the fill itself is drawn in the foreground, so it isn't washed out by the blur.
            ds.DrawLine((float)(Battery.X + 6 + (Battery.Width - 12) * level), (float)Battery.Y + 10,
                (float)(Battery.X + 6 + (Battery.Width - 12) * level), (float)(Battery.Y + Battery.Height - 10), color.WithAlpha(0.6f), 2);
            ds.DrawRoundedRectangle(Battery, 10, 10, color.WithAlpha(0.3f + 0.5f * _battery.Load), 2);
        }

        _charger.DrawEnergy(ds);
        _cpuTrace.DrawEnergy(ds);
        _gpuTrace.DrawEnergy(ds);
        if (s?.Battery is not null) _battery.DrawEnergy(ds);
        if (s?.Screen is not null) _screen.DrawEnergy(ds);
        if (s?.Fans is not null)
        {
            _fanL.DrawEnergy(ds);
            _fanR.DrawEnergy(ds);
        }
        if (s?.Ports is not null) _usb.DrawEnergy(ds);
    }

    protected override void DrawForeground(CanvasDrawingSession ds, PowerSnapshot? s)
    {
        if (s?.Battery is not null)
        {
            float level = Math.Clamp(_soc.Value / 100f, 0, 1);
            var color = _batteryW.Value > 0.5f ? Palette.BatteryCharge : _batteryW.Value < -0.5f ? Palette.BatteryDrain : Palette.BatteryIdle;
            ds.FillRoundedRectangle(new Rect(Battery.X + 6, Battery.Y + 6, (Battery.Width - 12) * level, Battery.Height - 12), 6, 6, color.WithAlpha(0.10f));
        }
        DrawFan(ds, LeftFan, FanR, _leftAngle, Palette.Fans, 1f, 11);
        DrawFan(ds, RightFan, FanR, _rightAngle, Palette.Fans, 1f, 11);

        var lead = Palette.Dim.WithAlpha(0.6f);
        var center = CanvasHorizontalAlignment.Center;

        // Across the top: CPU, screen, GPU.
        var cpu = s?.Cpu;
        ds.DrawLine(455, 195, 380, 78, lead, 1);
        Label(ds, 370, 0, "CPU", Watts(_cpu.Value),
            cpu is null ? "" : (cpu.UtilizationPct is { } u ? $"{u:0} % LOAD" : "") + (cpu.PowerEstimated ? " · EST" : ""), Palette.Cpu, center);
        var g = s?.Gpu;
        ds.DrawLine(570, 189, 640, 78, lead, 1);
        Label(ds, 650, 0, "GPU", g is null ? "—" : Watts(_gpu.Value),
            g is null ? "NOT FOUND" : !g.Awake ? "ASLEEP" : $"{g.TemperatureC?.ToString("0", Inv) ?? "—"} °C · {g.UtilizationPct?.ToString("0", Inv) ?? "—"} %",
            Palette.Gpu, center, dimmed: g is null || !g.Awake);
        if (s?.Screen is { } sc)
            Label(ds, 510, 0, "SCREEN", Watts(_screenW.Value), $"{sc.BrightnessPct:0} % · EST", Palette.Screen, center);

        // Left: the charger.
        string chargerDetail = s is { OnAc: false } ? "UNPLUGGED" : s?.ChargerAdequate == false ? "TOO WEAK"
            : $"{Math.Max(0, (s?.ChargerRatingW ?? 240) - _supply.Value):0} W SPARE · EST";
        Label(ds, 140, 200, $"CHARGER · {(s?.ChargerRatingW ?? 240):0} W", s is { OnAc: false } ? "—" : Watts(_supply.Value),
            chargerDetail, Palette.Charger, CanvasHorizontalAlignment.Right, dimmed: s is { OnAc: false });

        // The battery, labelled inside the pack.
        if (s?.Battery is { } b)
        {
            string state = s.Mode switch
            {
                PowerMode.AcCharging => "CHARGING", PowerMode.AcBypass => "BYPASS", PowerMode.AcAssist => "ASSISTING",
                PowerMode.Battery => "DISCHARGING", _ => "",
            };
            float w = _batteryW.Value;
            Label(ds, 500, 400, "BATTERY", (w > 0 ? "+" : w < 0 ? "−" : "") + Watts(Math.Abs(w)),
                $"{(b.Percent ?? 0):0} % · {state}", w > 0.5f ? Palette.BatteryCharge : w < -0.5f ? Palette.BatteryDrain : Palette.BatteryIdle, center);
        }

        // Right: fans, USB, total.
        if (s?.Fans is { } f)
            Label(ds, 830, 120, "FANS", Watts(_fansW.Value),
                f.Fans.All(x => x.Rpm == 0) ? "STOPPED" : string.Join(" · ", f.Fans.Select(x => x.Rpm.ToString("0", Inv))) + " RPM", Palette.Fans);
        if (s?.Ports is { } p)
            Label(ds, 830, 330, "USB", Watts(_usbW.Value), (p.Devices.Count == 1 ? p.Devices[0] : $"{p.Devices.Count} devices").ToUpperInvariant() +
                (p.Source == PortsSource.MeasuredOnBattery ? "" : " · EST"), Palette.Ports);
        Label(ds, 830, 470, "TOTAL", Watts(_system.Value), s is null ? "" : s.SystemMeasured ? "MEASURED" : "ESTIMATED", Palette.Core);
    }
}
