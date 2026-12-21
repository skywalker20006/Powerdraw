using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using PowerDraw.Model;
using PowerDraw.Rendering;
using PowerDraw.ViewModels;
using Windows.Foundation;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace PowerDraw.Views;

/// <summary>
/// The report shown after a recording: headline numbers, power over time, where the energy went, the power source,
/// detailed stats and a few fun comparisons. Built in code (like the help page); can be saved as a PNG to share.
/// </summary>
public sealed class SessionReport : UserControl
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly FontFamily VoltFont = new("Bahnschrift");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");
    private static readonly Color CardBg = Color.FromArgb(0xFF, 0x08, 0x10, 0x1E);
    private static readonly Color CardBorder = Color.FromArgb(0x22, 0x38, 0xE8, 0xFF);
    private static readonly Color BodyText = Color.FromArgb(0xFF, 0xA9, 0xBE, 0xD6);

    private readonly ScrollViewer _scroller;
    private readonly StackPanel _body;
    private readonly Button _closeButton, _csvButton, _imageButton;
    private readonly TextBlock _status;
    private RecordedSession? _session;

    public event EventHandler? CloseRequested;

    public SessionReport()
    {
        var root = new Grid
        {
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            BorderBrush = Brush(Color.FromArgb(0x55, 0x38, 0xE8, 0xFF)), Background = Brush(Color.FromArgb(0xFF, 0x05, 0x0A, 0x14)),
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Header: title, actions, close.
        var header = new Grid
        {
            Padding = new Thickness(24, 12, 12, 12), BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Brush(CardBorder),
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new FontIcon { Glyph = ((char)0xE7C8).ToString(), FontSize = 16, Foreground = Brush(Palette.Hot) });
        title.Children.Add(Label("SESSION REPORT", 16, Palette.Text, spacing: 260));
        _status = new TextBlock { FontSize = 12, Foreground = Brush(Palette.Dim), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        title.Children.Add(_status);
        header.Children.Add(title);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _imageButton = new Button { Content = "Save as image" };
        _imageButton.Click += async (_, _) => await SaveImageAsync();
        _csvButton = new Button { Content = "Open CSV" };
        _csvButton.Click += (_, _) => OpenCsv();
        _closeButton = new Button
        {
            Content = new FontIcon { Glyph = ((char)0xE711).ToString(), FontSize = 14 }, Background = Brush(Colors.Transparent), BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 6, 10, 6),
        };
        ToolTipService.SetToolTip(_closeButton, "Close (Esc)");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_closeButton, "Close report");
        _closeButton.Click += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);
        _closeButton.KeyboardAccelerators.Add(new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape });
        actions.Children.Add(_imageButton);
        actions.Children.Add(_csvButton);
        actions.Children.Add(_closeButton);
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        root.Children.Add(header);

        // Body: this panel is what "Save as image" captures, so it carries its own background.
        _body = new StackPanel { Padding = new Thickness(24, 20, 12, 12), Spacing = 0, Background = Brush(Color.FromArgb(0xFF, 0x05, 0x0A, 0x14)) };
        _scroller = new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(_scroller, 1);
        root.Children.Add(_scroller);

        Content = root;
    }

    /// <summary>Fills the report for a recording and scrolls to the top.</summary>
    public void Show(RecordedSession session)
    {
        _session = session;
        _status.Text = "";
        _csvButton.IsEnabled = session.CsvPath is not null && File.Exists(session.CsvPath);
        _body.Children.Clear();

        var st = new SessionStats(session.Samples);
        if (st.SampleCount < 5)
        {
            _imageButton.IsEnabled = false;
            _body.Children.Add(new TextBlock
            {
                Text = "This recording is too short to say much. Record for at least a few seconds (ideally a few minutes, " +
                       "while you game or work), then stop it to see the report.",
                TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = Brush(BodyText), Margin = new Thickness(0, 0, 12, 12),
            });
            return;
        }
        _imageButton.IsEnabled = true;

        BuildHeadline(st);
        BuildTiles(st);
        BuildTimeline(st);
        BuildEnergyAndSource(st);
        BuildDetails(st);
        BuildFunFacts(st);
        BuildFooter(st);

        _scroller.ChangeView(null, 0, null, disableAnimation: true);
        _closeButton.Focus(FocusState.Pointer);
    }

    // ------------------------------------------------------------------ sections

    private void BuildHeadline(SessionStats st)
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 12, 18) };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        line.Children.Add(new FontIcon { Glyph = ((char)0xE945).ToString(), FontSize = 22, Foreground = Brush(Palette.Charger) });
        line.Children.Add(Label("POWERDRAW SESSION", 22, Palette.Text, spacing: 300));
        panel.Children.Add(line);

        // The name given in Settings, so a saved image says what the session was.
        if (_session?.CsvPath is { } csv && Recorder.NameOf(csv) is { } name)
            panel.Children.Add(new TextBlock { Text = name, FontSize = 17, Foreground = Brush(Palette.Charger), TextTrimming = TextTrimming.CharacterEllipsis });

        string span = st.Start.Date == st.End.Date
            ? $"{st.Start.ToString("ddd d MMM yyyy", Inv)} · {st.Start:HH:mm} – {st.End:HH:mm}"
            : $"{st.Start.ToString("d MMM HH:mm", Inv)} – {st.End.ToString("d MMM HH:mm", Inv)}";
        string model = CrashLog.LaptopModel();
        panel.Children.Add(new TextBlock
        {
            Text = span + " · " + Duration(st.Duration) + (model.Length > 0 ? " · " + model : ""),
            FontSize = 13, Foreground = Brush(Palette.Dim),
        });
        _body.Children.Add(panel);
    }

    private void BuildTiles(SessionStats st)
    {
        var grid = EqualColumns(5);
        string est = st.EstimatedShare >= 0.999 ? (IsDesktop(st) ? "estimated (no smart PSU)" : "estimated (on AC)")
            : st.EstimatedShare > 0.001 ? "partly estimated"
            : IsDesktop(st) ? "measured by the power supply" : "measured on battery";

        AddAt(grid, 0, Tile("ENERGY USED", Wh(st.SystemWh), PhoneCharges(st.SystemWh), Palette.Charger));
        AddAt(grid, 1, Tile("AVERAGE DRAW", W(st.System!.Avg), est, Palette.Core));
        AddAt(grid, 2, Tile("PEAK DRAW", W(st.System.Peak), $"{W(st.SustainedPeakW)} over 30 s", Palette.Hot));
        AddAt(grid, 3, Tile("DURATION", Clock(st.Duration), $"{st.SampleCount.ToString("N0", Inv)} samples", Palette.Gold));

        if (st.BatteryStartPct is { } b0 && st.BatteryEndPct is { } b1 && st.Modes.Any(m => m.Mode is PowerMode.Battery or PowerMode.AcAssist))
            AddAt(grid, 4, Tile("BATTERY", $"{b0:0} → {b1:0} %", $"{Wh(st.BatteryDrainedWh)} drained", Palette.BatteryDrain));
        else if (st.Charger is { } ch)
            AddAt(grid, 4, Tile(IsDesktop(st) ? "POWER SUPPLY" : "CHARGER", W(ch.Avg), $"avg · peak {W(ch.Peak)} of {W(st.ChargerRatingW)}", Palette.BatteryCharge));
        else
            AddAt(grid, 4, Tile("BATTERY", "—", "", Palette.BatteryDrain));

        _body.Children.Add(grid);
    }

    private void BuildTimeline(SessionStats st)
    {
        var content = new StackPanel { Spacing = 8 };
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
        legend.Children.Add(LegendDot("System", Palette.Core));
        if (st.HasCpuPower) legend.Children.Add(LegendDot("CPU", Palette.Cpu));
        if (st.HasGpu) legend.Children.Add(LegendDot("GPU", Palette.Gpu));
        legend.Children.Add(new TextBlock { Text = "Strip below: power source", FontSize = 12, Foreground = Brush(Palette.Dim), VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(legend);

        var host = new Canvas { Height = 240, Background = Brush(Colors.Transparent) };
        host.SizeChanged += (_, e) => DrawTimeline(host, st, (float)e.NewSize.Width);
        content.Children.Add(host);

        _body.Children.Add(Card("POWER OVER TIME", content));
    }

    private void BuildEnergyAndSource(SessionStats st)
    {
        var grid = EqualColumns(2);

        // Where the energy went: donut + list.
        var energy = new Grid { ColumnSpacing = 24 };
        energy.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        energy.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        energy.Children.Add(Donut(st));
        var list = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (var slice in st.Breakdown.OrderByDescending(x => x.Wh))
        {
            var row = Row3(slice.Name, Wh(slice.Wh), $"{slice.Share * 100:0} %", SliceColor(slice.Name));
            list.Children.Add(row);
        }
        list.Children.Add(new TextBlock
        {
            Text = "Screen, fans, other and USB are estimates.", FontSize = 11, Foreground = Brush(Palette.Dim), Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(list, 1);
        energy.Children.Add(list);
        AddAt(grid, 0, Card("WHERE THE ENERGY WENT", energy));

        // Power source: time in each mode + charger and battery numbers.
        var source = new StackPanel { Spacing = 10 };
        var bar = new Grid { Height = 18, CornerRadius = new CornerRadius(4) };
        foreach (var (mode, share) in st.Modes)
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
            var r = new Rectangle { Fill = Brush(ModeColor(mode)) };
            Grid.SetColumn(r, bar.ColumnDefinitions.Count - 1);
            bar.Children.Add(r);
        }
        source.Children.Add(bar);
        var modes = new StackPanel { Spacing = 4 };
        foreach (var (mode, share) in st.Modes.OrderByDescending(m => m.Share))
            modes.Children.Add(Row3(MainViewModel.ModeText(mode), Duration(TimeSpan.FromSeconds(st.Duration.TotalSeconds * share)), $"{share * 100:0} %", ModeColor(mode)));
        source.Children.Add(modes);

        var facts = new StackPanel { Spacing = 4, Margin = new Thickness(0, 6, 0, 0) };
        if (st.Charger is { } ch)
        {
            string supplyName = IsDesktop(st) ? "Power supply" : "Charger";
            facts.Children.Add(KeyValue($"{supplyName} output{(st.EstimatedShare < 0.001 ? "" : " (est.)")}", $"avg {W(ch.Avg)} · peak {W(ch.Peak)}"));
            facts.Children.Add(KeyValue($"Peak {supplyName.ToLowerInvariant()} load", $"{ch.Peak / Math.Max(1, st.ChargerRatingW) * 100:0} % of {W(st.ChargerRatingW)}"));
            double maxed = st.ChargerMaxedShare * 100;
            facts.Children.Add(KeyValue($"{supplyName} at its limit", (maxed is > 0 and < 0.5 ? "under 1" : maxed.ToString("0")) + (IsDesktop(st) ? " % of the time" : " % of the time on AC")));
        }
        if (st.BatteryDrainedWh > 0.01) facts.Children.Add(KeyValue("Drawn from the battery", Wh(st.BatteryDrainedWh)));
        if (st.BatteryChargedWh > 0.01) facts.Children.Add(KeyValue("Put into the battery", Wh(st.BatteryChargedWh)));
        if (st.BatteryStartPct is { } b0 && st.BatteryEndPct is { } b1) facts.Children.Add(KeyValue("Battery level", $"{b0:0} % → {b1:0} %"));
        source.Children.Add(facts);
        AddAt(grid, 1, Card("POWER SOURCE", source));

        _body.Children.Add(grid);
    }

    private void BuildDetails(SessionStats st)
    {
        var grid = EqualColumns(2);

        // Power table.
        var table = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
        foreach (var w in new[] { 1.4, 1, 1, 1, 1 })
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        AddTableRow(table, ["", "AVERAGE", "PEAK", "LOWEST", "ENERGY"], header: true);
        AddPowerRow(table, "System", st.System, st.SystemWh, Palette.Core);
        if (st.HasCpuPower) AddPowerRow(table, "CPU", st.Cpu, Slice(st, "CPU"), Palette.Cpu);
        if (st.HasGpu) AddPowerRow(table, "GPU", st.Gpu, Slice(st, "GPU"), Palette.Gpu);
        AddPowerRow(table, "Platform", st.Platform, Slice(st, "Screen") + Slice(st, "Fans") + Slice(st, "Other"), Palette.Platform);
        if (st.Usb is { Peak: > 0.05 }) AddPowerRow(table, "USB ports", st.Usb, Slice(st, "USB ports"), Palette.Ports);
        if (st.Charger is { } ch) AddPowerRow(table, "Charger", ch, st.ChargerWh, Palette.Charger);
        AddAt(grid, 0, Card("POWER", table));

        // Performance and temperatures.
        var perf = new StackPanel { Spacing = 4 };
        if (st.CpuLoad is { } cl) perf.Children.Add(KeyValue("CPU load", $"avg {cl.Avg:0} % · peak {cl.Peak:0} %"));
        if (st.CpuClock is { } cc) perf.Children.Add(KeyValue("CPU clock", $"avg {GHz(cc.Avg)} · peak {GHz(cc.Peak)}"));
        if (st.HasGpu)
        {
            perf.Children.Add(KeyValue("GPU awake", $"{st.GpuAwakeShare * 100:0} % of the time"));
            if (st.GpuLoad is { } gl) perf.Children.Add(KeyValue("GPU load (awake)", $"avg {gl.Avg:0} % · peak {gl.Peak:0} %"));
            if (st.GpuTemp is { } gt) perf.Children.Add(KeyValue("GPU temperature", $"avg {gt.Avg:0} °C · peak {gt.Peak:0} °C"));
            if (st.GpuClock is { } gc) perf.Children.Add(KeyValue("GPU clock", $"avg {gc.Avg:0} MHz · peak {gc.Peak:0} MHz"));
        }
        var fans = Stat.Of(st.Samples, st.Dt, x => x.FanRpm);
        if (fans is not null) perf.Children.Add(KeyValue("Fastest fan", $"avg {fans.Avg:0} RPM · peak {fans.Peak:0} RPM"));
        var brightness = Stat.Of(st.Samples, st.Dt, x => x.BrightnessPct);
        if (brightness is not null) perf.Children.Add(KeyValue("Screen brightness", $"avg {brightness.Avg:0} %"));
        if (perf.Children.Count == 0) perf.Children.Add(new TextBlock { Text = "No performance readings in this recording.", Foreground = Brush(Palette.Dim), FontSize = 12.5 });
        AddAt(grid, 1, Card("PERFORMANCE & TEMPERATURES", perf));

        _body.Children.Add(grid);
    }

    private void BuildFunFacts(SessionStats st)
    {
        var facts = new List<(string Glyph, string Text)>();
        double wh = st.SystemWh;

        facts.Add((((char)0xE8EA).ToString(), wh >= 15
            ? $"That's enough energy to charge a phone about {wh / 15:0.#} times (15 Wh each)."
            : $"That's about {wh / 15 * 100:0} % of a full phone charge (15 Wh)."));
        facts.Add((((char)0xEA80).ToString(), $"It would keep a 9 W LED bulb lit for {Duration(TimeSpan.FromHours(wh / 9))}."));

        if (st.BatteryStartPct is { } b0 && st.BatteryEndPct is { } b1 && b0 - b1 >= 3 && st.BatteryDrainedWh > 0)
        {
            double fullWh = st.BatteryDrainedWh / ((b0 - b1) / 100);
            double avgDrain = st.BatteryDrainedWh / st.Duration.TotalHours;
            if (avgDrain > 0.5) facts.Add((((char)0xE83F).ToString(), $"At this pace a full battery would last about {Duration(TimeSpan.FromHours(fullWh / avgDrain))}."));
        }

        double cpu = Slice(st, "CPU"), gpu = Slice(st, "GPU");
        if (cpu > 0.01 && gpu > 0.01)
            facts.Add((((char)0xE7FC).ToString(), gpu >= cpu
                ? $"The GPU used {gpu / cpu:0.0}× as much energy as the CPU."
                : $"The CPU used {cpu / gpu:0.0}× as much energy as the GPU."));

        if (st.Charger is { } ch && st.ChargerRatingW > 0)
        {
            // Only say the battery helped when it really did ("AC + battery assist"), not just because the peak was high.
            double assist = st.Modes.FirstOrDefault(m => m.Mode == PowerMode.AcAssist).Share;
            string rating = W(st.ChargerRatingW) + (IsDesktop(st) ? " power supply" : " charger");
            string text = assist > 0
                ? $"The load went past what the {rating} could supply for {Duration(TimeSpan.FromSeconds(st.Duration.TotalSeconds * assist))}, so the battery had to help."
                : ch.Peak >= st.ChargerRatingW * 0.9
                    ? $"At its peak the {rating} was at {ch.Peak / st.ChargerRatingW * 100:0} % of its rating"
                      + (st.BatteryChargedWh > 0.1 ? " (it was also charging the battery)" : "") + ", but it kept up: the battery never had to help."
                    : $"Even at the peak, the {rating} had {W(st.ChargerRatingW - ch.Peak)} to spare.";
            facts.Add((((char)0xE945).ToString(), text));
        }

        var grid = EqualColumns(2);
        grid.RowSpacing = 10;
        for (int i = 0; i < facts.Count; i++)
        {
            if (i / 2 >= grid.RowDefinitions.Count) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 0, 12, 0) };
            row.Children.Add(new FontIcon { Glyph = facts[i].Glyph, FontSize = 18, Foreground = Brush(Palette.Gold), VerticalAlignment = VerticalAlignment.Top });
            row.Children.Add(new TextBlock { Text = facts[i].Text, FontSize = 13, Foreground = Brush(Palette.Text), TextWrapping = TextWrapping.Wrap, MaxWidth = 440 });
            Grid.SetRow(row, i / 2);
            Grid.SetColumn(row, i % 2);
            grid.Children.Add(row);
        }
        _body.Children.Add(Card("FUN FACTS", grid));
    }

    private void BuildFooter(SessionStats st)
    {
        var version = typeof(SessionReport).Assembly.GetName().Version;
        string note = st.EstimatedShare > 0.001
            ? $"On AC the total is estimated (CPU + GPU + learned platform), so {st.EstimatedShare * 100:0} % of this session is estimated. On battery it's measured. "
            : IsDesktop(st) ? "The power supply measured the totals for the whole session. "
            : "The whole session was on battery, so the totals are measured. ";
        _body.Children.Add(new TextBlock
        {
            Text = note + $"Recorded with PowerDraw v{version?.ToString(3)}. One sample a second.",
            FontSize = 11.5, Foreground = Brush(Palette.Dim), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 12, 8),
        });
    }

    // ------------------------------------------------------------------ charts

    private static void DrawTimeline(Canvas c, SessionStats st, float width)
    {
        c.Children.Clear();
        if (width < 100) return;
        const float left = 50, right = 8, top = 6, strip = 10, axis = 20;
        float plotH = (float)c.Height - top - strip - axis - 8;
        float plotW = width - left - right;
        var s = st.Samples;

        // Elapsed recorded time at each sample (gaps removed), mapped to x.
        var t = new double[s.Count];
        for (int i = 1; i < s.Count; i++) t[i] = t[i - 1] + st.Dt[i];
        double total = Math.Max(1, t[^1]);
        float X(double secs) => left + plotW * (float)(secs / total);

        double max = Math.Max(10, s.Max(x => Math.Max(x.SystemW, Math.Max(x.CpuW ?? 0, x.GpuW ?? 0))));
        double step = NiceStep(max / 4);
        max = Math.Ceiling(max * 1.05 / step) * step;
        float Y(double v) => top + plotH * (float)(1 - v / max);

        for (double v = 0; v <= max + 1e-6; v += step)
        {
            c.Children.Add(new Line { X1 = left, X2 = width - right, Y1 = Y(v), Y2 = Y(v), Stroke = Brush(Palette.Grid), StrokeThickness = 1 });
            Place(c, new TextBlock { Text = $"{v:0} W", FontSize = 11, Foreground = Brush(Palette.Dim), Width = left - 8, TextAlignment = TextAlignment.Right }, 0, Y(v) - 8);
        }

        // Average each pixel-ish bucket so long sessions stay light.
        int buckets = Math.Clamp((int)(plotW / 2), 2, Math.Max(2, s.Count));
        void Series(Func<RecordSample, double?> get, Color color, double thickness)
        {
            var line = new Polyline { Stroke = Brush(color), StrokeThickness = thickness, StrokeLineJoin = PenLineJoin.Round };
            for (int b = 0; b < buckets; b++)
            {
                int i0 = (int)((long)b * s.Count / buckets), i1 = Math.Max(i0 + 1, (int)((long)(b + 1) * s.Count / buckets));
                double sum = 0; int n = 0;
                for (int i = i0; i < i1 && i < s.Count; i++) if (get(s[i]) is { } v) { sum += v; n++; }
                if (n == 0) continue;
                line.Points.Add(new Point(X(t[Math.Min((i0 + i1) / 2, s.Count - 1)]), Y(sum / n)));
            }
            c.Children.Add(line);
        }
        if (st.HasCpuPower) Series(x => x.CpuW, Palette.Cpu, 1.4);
        if (st.HasGpu) Series(x => x.GpuW, Palette.Gpu, 1.4);
        Series(x => x.SystemW, Palette.Core, 2);

        // Power-source strip: one rectangle per run of the same mode.
        float stripY = top + plotH + 6;
        int start = 0;
        for (int i = 1; i <= s.Count; i++)
        {
            if (i < s.Count && s[i].Mode == s[start].Mode) continue;
            float x0 = X(t[start]), x1 = X(i < s.Count ? t[i] : total);
            var rect = new Rectangle { Width = Math.Max(1, x1 - x0), Height = strip, Fill = Brush(ModeColor(s[start].Mode).WithAlpha(0.85f)) };
            Place(c, rect, x0, stripY);
            start = i;
        }

        // Time labels: start, end and three in between, as clock times.
        for (int k = 0; k <= 4; k++)
        {
            double secs = total * k / 4;
            int idx = Array.FindIndex(t, x => x >= secs - 1e-6);
            var time = s[idx < 0 ? s.Count - 1 : idx].Time;
            var label = new TextBlock
            {
                Text = time.ToString(total >= 3600 * 20 ? "d MMM HH:mm" : "HH:mm:ss", Inv), FontSize = 11, Foreground = Brush(Palette.Dim), Width = 120,
                TextAlignment = k == 0 ? TextAlignment.Left : k == 4 ? TextAlignment.Right : TextAlignment.Center,
            };
            float x = X(secs);
            Place(c, label, k == 0 ? x : k == 4 ? x - 120 : x - 60, stripY + strip + 4);
        }
    }

    private static FrameworkElement Donut(SessionStats st)
    {
        const double size = 170, thick = 24, r = (size - thick) / 2, cx = size / 2, cy = size / 2;
        var c = new Canvas { Width = size, Height = size };
        double angle = -90;
        foreach (var slice in st.Breakdown)
        {
            double sweep = slice.Share * 360;
            var color = SliceColor(slice.Name);
            if (sweep >= 359.5)
            {
                Place(c, new Ellipse { Width = size, Height = size, Stroke = Brush(color), StrokeThickness = thick }, 0, 0);
                break;
            }
            double gap = Math.Min(1.5, sweep / 3);
            double a0 = (angle + gap / 2) * Math.PI / 180, a1 = (angle + sweep - gap / 2) * Math.PI / 180;
            var fig = new PathFigure { StartPoint = new Point(cx + r * Math.Cos(a0), cy + r * Math.Sin(a0)) };
            fig.Segments.Add(new ArcSegment
            {
                Point = new Point(cx + r * Math.Cos(a1), cy + r * Math.Sin(a1)), Size = new Size(r, r),
                IsLargeArc = sweep - gap > 180, SweepDirection = SweepDirection.Clockwise,
            });
            var geo = new PathGeometry();
            geo.Figures.Add(fig);
            c.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = geo, Stroke = Brush(color), StrokeThickness = thick });
            angle += sweep;
        }

        var center = new StackPanel { Width = size, VerticalAlignment = VerticalAlignment.Center };
        center.Children.Add(new TextBlock { Text = Wh(st.SystemWh), FontFamily = VoltFont, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Brush(Palette.Text), HorizontalAlignment = HorizontalAlignment.Center });
        center.Children.Add(new TextBlock { Text = "TOTAL", FontFamily = VoltFont, FontSize = 10.5, CharacterSpacing = 200, Foreground = Brush(Palette.Dim), HorizontalAlignment = HorizontalAlignment.Center });
        Place(c, center, 0, size / 2 - 22);
        return c;
    }

    // ------------------------------------------------------------------ save / open

    private async Task SaveImageAsync()
    {
        if (_session is null) return;
        try
        {
            _imageButton.IsEnabled = false;
            var rtb = new RenderTargetBitmap();
            await rtb.RenderAsync(_body);
            var pixels = (await rtb.GetPixelsAsync()).ToArray();

            Directory.CreateDirectory(Recorder.FolderPath);
            string name = _session.CsvPath is { } csv
                ? System.IO.Path.GetFileNameWithoutExtension(csv)
                : $"PowerDraw-{DateTime.Now:yyyy-MM-dd-HHmmss}";
            string path = System.IO.Path.Combine(Recorder.FolderPath, name + ".png");

            using var bitmap = CanvasBitmap.CreateFromBytes(CanvasDevice.GetSharedDevice(), pixels, rtb.PixelWidth, rtb.PixelHeight,
                Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized);
            await bitmap.SaveAsync(path, CanvasBitmapFileFormat.Png);

            _status.Text = "Image saved";
            ShellOpen.ShowInFolder(path);
        }
        catch (Exception ex)
        {
            _status.Text = "Couldn't save the image";
            CrashLog.Note(ex, "Saving the session image");
        }
        finally
        {
            _imageButton.IsEnabled = true;
        }
    }

    private void OpenCsv()
    {
        if (_session?.CsvPath is not { } path || !File.Exists(path)) return;
        // Open it in the user's spreadsheet or text app; if nothing is set up for .csv, show it in its folder instead.
        if (!ShellOpen.Open(path)) ShellOpen.ShowInFolder(path);
    }

    // ------------------------------------------------------------------ building blocks

    private static Grid EqualColumns(int n)
    {
        var g = new Grid { ColumnSpacing = 0 };
        for (int i = 0; i < n; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return g;
    }

    private static void AddAt(Grid g, int column, FrameworkElement e)
    {
        Grid.SetColumn(e, column);
        g.Children.Add(e);
    }

    private static Border Card(string title, UIElement content)
    {
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Label(title, 13, Palette.Charger, spacing: 220));
        panel.Children.Add(content);
        return new Border
        {
            Background = Brush(CardBg), BorderBrush = Brush(CardBorder), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(18, 14, 18, 16), Margin = new Thickness(0, 0, 12, 12), Child = panel,
        };
    }

    private static Border Tile(string label, string value, string sub, Color accent)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(Label(label, 11.5, accent, spacing: 200));
        panel.Children.Add(new TextBlock { Text = value, FontFamily = VoltFont, FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = Brush(Palette.Text) });
        panel.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = Brush(Palette.Dim), TextTrimming = TextTrimming.CharacterEllipsis });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new Rectangle { Fill = Brush(accent), RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(0, 4, 0, 4) });
        panel.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(panel, 1);
        grid.Children.Add(panel);

        return new Border
        {
            Background = Brush(CardBg), BorderBrush = Brush(accent.WithAlpha(0.35f)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 12, 14, 14), Margin = new Thickness(0, 0, 12, 12), Child = grid,
        };
    }

    private static TextBlock Label(string text, double size, Color color, int spacing) => new()
    {
        Text = text, FontFamily = VoltFont, FontSize = size, FontWeight = FontWeights.SemiBold, CharacterSpacing = spacing,
        Foreground = Brush(color), VerticalAlignment = VerticalAlignment.Center,
    };

    private static StackPanel LegendDot(string text, Color color)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        p.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Brush(color), VerticalAlignment = VerticalAlignment.Center });
        p.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = Brush(Palette.Text), VerticalAlignment = VerticalAlignment.Center });
        return p;
    }

    /// <summary>Coloured dot, name, then two right-hand values.</summary>
    private static Grid Row3(string name, string a, string b, Color color)
    {
        var g = new Grid { ColumnSpacing = 10 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        g.Children.Add(new Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2, Fill = Brush(color), VerticalAlignment = VerticalAlignment.Center });
        AddCell(g, 1, new TextBlock { Text = name, FontSize = 12.5, Foreground = Brush(BodyText) });
        AddCell(g, 2, new TextBlock { Text = a, FontSize = 12.5, FontFamily = MonoFont, Foreground = Brush(Palette.Text) });
        AddCell(g, 3, new TextBlock { Text = b, FontSize = 12.5, FontFamily = MonoFont, Foreground = Brush(Palette.Dim), TextAlignment = TextAlignment.Right });
        return g;
    }

    private static Grid KeyValue(string key, string value)
    {
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = key, FontSize = 12.5, Foreground = Brush(BodyText) });
        AddCell(g, 1, new TextBlock { Text = value, FontSize = 12.5, FontFamily = MonoFont, Foreground = Brush(Palette.Text) });
        return g;
    }

    private static void AddCell(Grid g, int column, FrameworkElement e)
    {
        e.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(e, column);
        g.Children.Add(e);
    }

    private static void AddTableRow(Grid table, string[] cells, bool header, Color? accent = null)
    {
        int row = table.RowDefinitions.Count;
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < cells.Length; i++)
        {
            var tb = header
                ? Label(cells[i], 10.5, Palette.Dim, spacing: 160)
                : new TextBlock
                {
                    Text = cells[i], FontSize = 12.5,
                    FontFamily = i == 0 ? new FontFamily("Segoe UI Variable Text, Segoe UI") : MonoFont,
                    Foreground = Brush(i == 0 ? accent ?? BodyText : Palette.Text),
                };
            if (i > 0) tb.TextAlignment = TextAlignment.Right;
            if (i > 0) tb.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetRow(tb, row);
            Grid.SetColumn(tb, i);
            table.Children.Add(tb);
        }
    }

    private static void AddPowerRow(Grid table, string name, Stat? s, double wh, Color color)
    {
        if (s is null) return;
        AddTableRow(table, [name, W(s.Avg), W(s.Peak), W(s.Min), Wh(wh)], header: false, accent: color);
    }

    /// <summary>Recorded on a machine without a battery: a desktop, whose "charger" is its power supply.</summary>
    private static bool IsDesktop(SessionStats st) => st.Modes.Count > 0 && st.Modes.All(m => m.Mode == PowerMode.AcNoBattery);

    private static double Slice(SessionStats st, string name) => st.Breakdown.FirstOrDefault(x => x.Name == name)?.Wh ?? 0;

    private static Color SliceColor(string name) => name switch
    {
        "CPU" => Palette.Cpu,
        "GPU" => Palette.Gpu,
        "Screen" => Palette.Screen,
        "Fans" => Palette.Fans,
        "USB ports" => Palette.Ports,
        _ => Palette.Platform,
    };

    private static Color ModeColor(PowerMode m) => m switch
    {
        PowerMode.Battery => Palette.BatteryDrain,
        PowerMode.AcCharging => Palette.BatteryCharge,
        PowerMode.AcAssist => Palette.Hot,
        PowerMode.AcNoBattery => Palette.Platform,
        _ => Palette.Charger,
    };

    private static void Place(Canvas c, UIElement e, double x, double y)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        c.Children.Add(e);
    }

    private static SolidColorBrush Brush(Color c) => new(c);

    private static double NiceStep(double raw)
    {
        double mag = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(raw, 1e-6))));
        double n = raw / mag;
        return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * mag;
    }

    // ------------------------------------------------------------------ formatting

    private static string W(double w) => w.ToString(Math.Abs(w) >= 100 ? "0" : "0.0", Inv) + " W";

    private static string Wh(double wh) => wh.ToString(wh >= 100 ? "0" : wh >= 1 ? "0.0" : "0.00", Inv) + " Wh";

    private static string GHz(double mhz) => (mhz / 1000).ToString("0.00", Inv) + " GHz";

    private static string PhoneCharges(double wh) =>
        wh >= 15 ? $"≈ {(wh / 15).ToString("0.#", Inv)} phone charges" : $"≈ {(wh / 15 * 100).ToString("0", Inv)} % of a phone charge";

    private static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : t.ToString("m\\:ss", Inv);

    private static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min"
        : t.TotalMinutes >= 1 ? $"{t.Minutes} min {t.Seconds:00} s"
        : $"{Math.Max(0, t.Seconds)} s";
}
