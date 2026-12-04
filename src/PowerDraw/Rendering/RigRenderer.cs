using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using PowerDraw.Fun;
using PowerDraw.Model;
using Windows.Foundation;
using Windows.UI;

namespace PowerDraw.Rendering;

/// <summary>
/// "Rig": a gaming PC seen through its glass side panel. The power supply sits in the basement, the graphics card in
/// its slot, the CPU cooler on the motherboard; energy flows along the real power cables (PCIe to the GPU, EPS to the
/// CPU, 24-pin to the board, the cord from the wall) and parts glow brighter as they draw more. Fans spin with load.
/// Original artwork, no brands. Layout is on the 1000 × 620 design canvas (case front on the right).
/// </summary>
internal sealed class RigRenderer : SceneRenderer
{
    // Case and parts (design units).
    private const float CaseX = 300, CaseY = 18, CaseW = 400, CaseH = 584;
    private static readonly Rect Board = new(325, 45, 275, 375);
    private static readonly Rect Cooler = new(395, 95, 100, 100);
    private static readonly Rect Gpu = new(322, 268, 278, 70);
    private static readonly Rect Psu = new(315, 482, 160, 108);
    private static readonly Rect Shroud = new(300, 455, 400, 147);
    private static readonly Rect M2 = new(400, 238, 90, 12);
    private static readonly Vector2[] FrontFans = [new(662, 100), new(662, 205), new(662, 400)];
    private static readonly Vector2[] GpuFans = [new(375, 303), new(461, 303), new(547, 303)];
    private static readonly Vector2 PsuFan = new(395, 536);

    private readonly Flow _gpuCable, _cpuCable, _cpuTrace, _boardCable, _boardTrace, _ramTrace, _wallCord, _usbCable;
    private readonly Ease _cpu = new(), _gpu = new(), _platform = new(), _system = new(), _supply = new(), _usb = new();
    private float _frontAngle, _gpuAngle, _psuAngle, _cpuPeak = 45;

    public RigRenderer(EasterEggs eggs) : base(eggs)
    {
        _gpuCable = new Flow(new(470, 505), new(609, 505), new(609, 258), new(585, 258), new(585, 268)) { Color = Palette.Gpu, Width = 4 };
        _boardCable = new Flow(new(450, 495), new(618, 495), new(618, 215), new(600, 215)) { Color = Palette.Platform, Width = 5 };
        _cpuCable = new Flow(new(360, 488), new(311, 488), new(311, 32), new(350, 32), new(350, 52)) { Color = Palette.Cpu, Width = 4 };
        _cpuTrace = new Flow(new(350, 64), new(350, 145), new(395, 145)) { Color = Palette.Cpu, Width = 2 };
        _boardTrace = new Flow(new(590, 228), new(560, 228), new(560, 244), new(490, 244)) { Color = Palette.Platform, Width = 2 };
        _ramTrace = new Flow(new(590, 200), new(545, 200), new(545, 232)) { Color = Palette.Platform, Width = 2 };
        _wallCord = new Flow(new(70, 548), new(240, 548), new(300, 536)) { Color = Palette.Charger, Width = 4 };
        _usbCable = new Flow(new(300, 112), new(230, 112), new(150, 112)) { Color = Palette.Ports, Width = 3 };
    }

    protected override void Update(PowerSnapshot? s, float dt)
    {
        if (s is not null)
        {
            _cpu.Target = (float)(s.Cpu?.PackageW ?? 0);
            _gpu.Target = (float)(s.Gpu is { Awake: true } g ? g.PowerW ?? 0 : 0);
            _platform.Target = (float)s.PlatformW;
            _system.Target = (float)s.SystemW;
            _supply.Target = (float)(s.OnAc ? s.ChargerW : s.SystemW);
            _usb.Target = (float)(s.Ports?.Watts ?? 0);
            _cpuPeak = Math.Max(_cpuPeak, _cpu.Target);
        }
        foreach (var e in new[] { _cpu, _gpu, _platform, _system, _supply, _usb }) e.Step(dt);

        double rating = s?.ChargerRatingW ?? 240;
        double gpuMax = s?.Gpu?.MaxLimitW ?? s?.Gpu?.LimitW ?? 250;
        Set(_gpuCable, _gpu.Value, (float)gpuMax);
        Set(_cpuCable, _cpu.Value, _cpuPeak);
        Set(_cpuTrace, _cpu.Value, _cpuPeak);
        Set(_boardCable, _platform.Value, 120);
        Set(_boardTrace, _platform.Value, 120);
        Set(_ramTrace, _platform.Value, 120);
        Set(_wallCord, _supply.Value, (float)rating);
        Set(_usbCable, _usb.Value, 15);
        _usbCable.Direction = s?.Ports is null ? 0 : 1;
        foreach (var f in new[] { _gpuCable, _cpuCable, _cpuTrace, _boardCable, _boardTrace, _ramTrace, _wallCord, _usbCable }) f.Update(dt);

        // Fans: front intakes follow the total load; GPU fans stop when the card is cool (zero-RPM), like real cards;
        // the PSU fan follows the PSU's own reading when there is one.
        float systemLoad = Math.Clamp(_system.Value / (float)Math.Max(60, rating * 0.6), 0, 1);
        _frontAngle += dt * (1.5f + 9 * systemLoad);
        var gpu = s?.Gpu;
        bool gpuSpinning = gpu is { Awake: true } && (gpu.TemperatureC ?? 0) >= 50;
        _gpuAngle += dt * (gpuSpinning ? 3 + 10 * (float)((gpu!.UtilizationPct ?? 30) / 100) : 0);
        float psuSpeed = s?.Psu?.FanRpm is { } rpm ? (float)rpm / 150 : 2.5f;
        _psuAngle += dt * psuSpeed;
    }

    private static void Set(Flow f, float watts, float max)
    {
        f.Watts = watts;
        f.MaxWatts = Math.Max(1, max);
    }

    // ------------------------------------------------------------------ static artwork

    protected override void DrawStatic(CanvasDrawingSession ds, PowerSnapshot? s)
    {
        var edge = Palette.Charger.WithAlpha(0.35f);
        var dark = Color.FromArgb(0xFF, 0x07, 0x0D, 0x18);
        var darker = Color.FromArgb(0xFF, 0x05, 0x09, 0x11);

        // Case: body, glass sheen, front mesh strip, feet.
        RoundedBox(ds, CaseX, CaseY, CaseW, CaseH, 18, darker, edge, 2);
        ds.FillRectangle(new Rect(CaseX + CaseW - 30, CaseY + 12, 22, CaseH - 24), Color.FromArgb(0xFF, 0x08, 0x10, 0x1C));
        for (float y = CaseY + 20; y < CaseY + CaseH - 20; y += 9)
            ds.DrawLine(CaseX + CaseW - 28, y, CaseX + CaseW - 10, y, Palette.Grid, 1);
        ds.FillRectangle(new Rect(CaseX + 30, CaseY + CaseH, 40, 8), dark);
        ds.FillRectangle(new Rect(CaseX + CaseW - 70, CaseY + CaseH, 40, 8), dark);
        // Glass reflection: a soft diagonal band.
        ds.FillGeometry(Microsoft.Graphics.Canvas.Geometry.CanvasGeometry.CreatePolygon(ds,
            [new(CaseX + 40, CaseY + 6), new(CaseX + 110, CaseY + 6), new(CaseX + 20, CaseY + 200), new(CaseX + 6, CaseY + 200)]),
            Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF));

        // Rear I/O and expansion slot covers (left = back of the case).
        ds.FillRectangle(new Rect(CaseX + 2, 60, 22, 92), dark);
        for (float y = 68; y < 146; y += 13) ds.FillRectangle(new Rect(CaseX + 7, y, 12, 6), Palette.Wire);
        for (float y = 300; y < 425; y += 16) ds.DrawLine(CaseX + 4, y, CaseX + 20, y, Palette.Wire, 3);

        // Motherboard with a few traces.
        RoundedBox(ds, (float)Board.X, (float)Board.Y, (float)Board.Width, (float)Board.Height, 6,
            Color.FromArgb(0xFF, 0x0A, 0x13, 0x22), Palette.Platform.WithAlpha(0.35f));
        for (int i = 0; i < 9; i++)
        {
            float y = (float)Board.Y + 210 + i * 14;
            ds.DrawLine((float)Board.X + 12, y, (float)Board.X + 160 + (i % 3) * 30, y, Palette.Platform.WithAlpha(0.10f), 1);
        }
        // Chipset heatsink, M.2 slot, 24-pin and EPS sockets.
        RoundedBox(ds, 480, 360, 60, 40, 4, dark, Palette.Platform.WithAlpha(0.3f));
        RoundedBox(ds, (float)M2.X, (float)M2.Y, (float)M2.Width, (float)M2.Height, 2, Color.FromArgb(0xFF, 0x10, 0x1C, 0x30), Palette.Platform.WithAlpha(0.45f));
        RoundedBox(ds, 590, 180, 10, 70, 2, dark, Palette.Platform.WithAlpha(0.5f));
        RoundedBox(ds, 335, 52, 30, 12, 2, dark, Palette.Cpu.WithAlpha(0.5f));

        // CPU cooler: heatsink fins under a top cap.
        RoundedBox(ds, (float)Cooler.X, (float)Cooler.Y, (float)Cooler.Width, (float)Cooler.Height, 6, Color.FromArgb(0xFF, 0x0C, 0x16, 0x26), Palette.Cpu.WithAlpha(0.45f));
        for (float x = (float)Cooler.X + 10; x < Cooler.X + Cooler.Width - 6; x += 7)
            ds.DrawLine(x, (float)Cooler.Y + 16, x, (float)(Cooler.Y + Cooler.Height - 8), Palette.Cpu.WithAlpha(0.16f), 2);

        // RAM sticks.
        for (int i = 0; i < 4; i++)
            RoundedBox(ds, 515 + i * 15, 80, 10, 150, 2, Color.FromArgb(0xFF, 0x0C, 0x14, 0x22), Palette.Platform.WithAlpha(0.35f));

        // Graphics card: shroud, backplate edge, fan openings.
        RoundedBox(ds, (float)Gpu.X, (float)Gpu.Y, (float)Gpu.Width, (float)Gpu.Height, 8, Color.FromArgb(0xFF, 0x0D, 0x12, 0x22), Palette.Gpu.WithAlpha(0.5f), 1.5f);
        ds.FillRectangle(new Rect(Gpu.X + 8, Gpu.Y - 5, Gpu.Width - 16, 5), Color.FromArgb(0xFF, 0x14, 0x18, 0x2C));
        RoundedBox(ds, 575, 262, 20, 7, 2, dark, Palette.Gpu.WithAlpha(0.6f));

        // Basement shroud with vents, and the power supply.
        RoundedBox(ds, (float)Shroud.X + 2, (float)Shroud.Y, (float)Shroud.Width - 4, (float)Shroud.Height - 2, 6, Color.FromArgb(0xFF, 0x06, 0x0B, 0x15), edge);
        for (float x = 500; x < 680; x += 12)
            for (float y = 480; y < 590; y += 12)
                ds.FillCircle(x, y, 2, Palette.Grid);
        RoundedBox(ds, (float)Psu.X, (float)Psu.Y, (float)Psu.Width, (float)Psu.Height, 6, Color.FromArgb(0xFF, 0x0B, 0x14, 0x22), Palette.Charger.WithAlpha(0.45f));

        // Cables (sleeves): drawn under their glowing energy.
        var sleeve = Color.FromArgb(0xFF, 0x12, 0x1C, 0x2E);
        _gpuCable.DrawCable(ds, sleeve);
        _boardCable.DrawCable(ds, sleeve);
        _cpuCable.DrawCable(ds, sleeve);
        _wallCord.DrawCable(ds, sleeve);
        if (s?.Ports is not null) _usbCable.DrawCable(ds, sleeve);

        // Wall socket.
        RoundedBox(ds, 30, 528, 40, 40, 6, dark, Palette.Charger.WithAlpha(0.5f));
        ds.FillRectangle(new Rect(42, 540, 4, 12), Palette.Charger.WithAlpha(0.6f));
        ds.FillRectangle(new Rect(54, 540, 4, 12), Palette.Charger.WithAlpha(0.6f));
    }

    protected override string StaticKey(PowerSnapshot? s) => s?.Ports is null ? "" : "usb";

    // ------------------------------------------------------------------ live parts

    protected override void DrawGlow(CanvasDrawingSession ds, PowerSnapshot? s)
    {
        float cpuLoad = Math.Clamp(_cpu.Value / _cpuPeak, 0, 1);
        float gpuLoad = _gpuCable.Load;
        bool gpuAwake = s?.Gpu is { Awake: true };

        // Components light up with their watts, shifting towards hot red near the top of their range.
        var cpuColor = Palette.Lerp(Palette.Cpu, Palette.Hot, Math.Clamp((cpuLoad - 0.7f) / 0.3f, 0, 1));
        ds.DrawRoundedRectangle(Cooler, 6, 6, cpuColor.WithAlpha(0.25f + 0.65f * cpuLoad), 2.5f);
        ds.FillRectangle(new Rect(Cooler.X + 6, Cooler.Y + 6, Cooler.Width - 12, 5), cpuColor.WithAlpha(0.4f + 0.5f * cpuLoad));

        var gpuColor = Palette.Lerp(Palette.Gpu, Palette.Hot, Math.Clamp((gpuLoad - 0.75f) / 0.25f, 0, 1));
        float gpuAlpha = gpuAwake ? 0.25f + 0.7f * gpuLoad : 0.08f;
        ds.DrawRoundedRectangle(Gpu, 8, 8, gpuColor.WithAlpha(gpuAlpha), 2.5f);
        ds.FillRectangle(new Rect(Gpu.X + 14, Gpu.Y + Gpu.Height - 6, Gpu.Width - 28, 3), gpuColor.WithAlpha(gpuAlpha));

        ds.DrawRoundedRectangle(Psu, 6, 6, Palette.Charger.WithAlpha(0.25f + 0.6f * _wallCord.Load), 2f);
        ds.DrawRoundedRectangle(M2, 2, 2, Palette.Platform.WithAlpha(0.2f + 0.5f * _boardCable.Load), 1.5f);

        // RAM lighting: a slow colour cycle along the four sticks.
        for (int i = 0; i < 4; i++)
        {
            float hue = (Time * 0.06f + i * 0.08f) % 1f;
            ds.FillRectangle(new Rect(515 + i * 15, 80, 10, 6), Hsv(hue, 0.65f, 1f).WithAlpha(0.85f));
        }

        // Energy along the cables.
        _wallCord.DrawEnergy(ds);
        _gpuCable.DrawEnergy(ds);
        _boardCable.DrawEnergy(ds);
        _cpuCable.DrawEnergy(ds);
        _cpuTrace.DrawEnergy(ds);
        _boardTrace.DrawEnergy(ds);
        _ramTrace.DrawEnergy(ds);
        if (s?.Ports is not null) _usbCable.DrawEnergy(ds);
    }

    protected override void DrawForeground(CanvasDrawingSession ds, PowerSnapshot? s)
    {
        bool gpuAwake = s?.Gpu is { Awake: true };
        foreach (var c in FrontFans) DrawFan(ds, c, 36, _frontAngle, Palette.Fans, 1f);
        foreach (var c in GpuFans) DrawFan(ds, c, 26, _gpuAngle, Palette.Gpu, gpuAwake ? 1f : 0.45f, 9);
        DrawFan(ds, PsuFan, 32, _psuAngle, Palette.Charger, 0.8f, 9);

        // Callouts with leader lines.
        var lead = Palette.Dim.WithAlpha(0.6f);
        var cpu = s?.Cpu;
        string cpuDetail = cpu is null ? "" : (cpu.UtilizationPct is { } u ? $"{u:0} % LOAD" : "") +
            (cpu.EffectiveMHz is { } mhz ? $" · {mhz / 1000:0.0} GHZ" : "") + (cpu.PowerEstimated ? " · EST" : "");
        ds.DrawLine((float)(Cooler.X + Cooler.Width), (float)Cooler.Y + 30, 728, 92, lead, 1);
        Label(ds, 735, 70, "CPU", Watts(_cpu.Value), cpuDetail, Palette.Cpu);

        var g = s?.Gpu;
        string gpuDetail = g is null ? "NOT FOUND" : !g.Awake ? "ASLEEP"
            : $"{g.TemperatureC?.ToString("0", Inv) ?? "—"} °C · {g.UtilizationPct?.ToString("0", Inv) ?? "—"} %";
        ds.DrawLine((float)(Gpu.X + Gpu.Width), (float)Gpu.Y + 20, 728, 247, lead, 1);
        Label(ds, 735, 225, "GPU", g is null ? "—" : Watts(_gpu.Value), gpuDetail, Palette.Gpu, dimmed: g is null || !g.Awake);

        ds.DrawLine(540, 380, 728, 375, lead, 1);
        Label(ds, 735, 353, "REST OF THE PC", Watts(_platform.Value), "BOARD · RAM · DRIVES · FANS" + (s?.SystemMeasured == true ? "" : " · EST"), Palette.Platform);

        Label(ds, 735, 480, "TOTAL", Watts(_system.Value), s is null ? "" : s.SystemMeasured ? "MEASURED" : "ESTIMATED", Palette.Core);

        // Left: power coming in (power supply, or a laptop's charger) and any USB device.
        bool desktop = s is { Battery: null };
        string supplyTitle = (desktop ? "POWER SUPPLY" : "CHARGER") + $" · {(s?.ChargerRatingW ?? 240):0} W";
        string supplyDetail = s?.Psu is { } psu
            ? (psu.InputW is { } wall ? $"≈ {wall:0} W FROM THE WALL · {psu.Efficiency * 100:0} %" : "MEASURED")
            : s is { OnAc: false } ? "UNPLUGGED · ON BATTERY" : "EST";
        ds.DrawLine(300, 470, 286, 455, lead, 1);
        Label(ds, 280, 433, supplyTitle, Watts(_supply.Value), supplyDetail, Palette.Charger, CanvasHorizontalAlignment.Right, dimmed: s is { OnAc: false });

        if (s?.Ports is { } ports)
        {
            RoundedBox(ds, 128, 96, 22, 36, 4, Color.FromArgb(0xFF, 0x0B, 0x12, 0x1E), Palette.Ports.WithAlpha(0.7f));
            string name = ports.Devices.Count == 1 ? ports.Devices[0] : $"{ports.Devices.Count} devices";
            Label(ds, 118, 76, "USB", Watts(_usb.Value), name.ToUpperInvariant() + (ports.Source == PortsSource.MeasuredOnBattery ? "" : " · EST"),
                Palette.Ports, CanvasHorizontalAlignment.Right);
        }
    }

    private static Color Hsv(float h, float s, float v)
    {
        float r = Math.Abs(h * 6 - 3) - 1, g = 2 - Math.Abs(h * 6 - 2), b = 2 - Math.Abs(h * 6 - 4);
        static byte C(float x, float s, float v) => (byte)(Math.Clamp(((Math.Clamp(x, 0, 1) - 1) * s + 1) * v, 0, 1) * 255);
        return Color.FromArgb(255, C(r, s, v), C(g, s, v), C(b, s, v));
    }
}
