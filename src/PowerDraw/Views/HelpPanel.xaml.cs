using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PowerDraw.Rendering;
using Windows.Foundation;
using Windows.UI;

namespace PowerDraw.Views;

/// <summary>
/// The "How PowerDraw measures" page: two diagrams (where each number comes from, and how the totals are
/// worked out on battery vs on AC) plus short explanations. Built in code so the boxes and arrows share one style.
/// </summary>
public sealed partial class HelpPanel : UserControl
{
    private static readonly Color Measured = Palette.Charger;
    private static readonly Color Estimated = Palette.BatteryDrain;
    private static readonly FontFamily VoltFont = new("Bahnschrift");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");

    public event EventHandler? CloseRequested;

    public HelpPanel()
    {
        InitializeComponent();
        BuildLegend();
        BuildSourcesDiagram();
        BuildTotalsDiagram();
    }

    /// <summary>Called each time the page opens: start at the top, with focus on Close so Esc/Enter work.</summary>
    public void FocusClose()
    {
        Scroller.ChangeView(null, 0, null, disableAnimation: true);
        // Pointer focus moves focus into the page without popping up the button's tooltip.
        CloseButton.Focus(FocusState.Pointer);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    // ------------------------------------------------------------------ on this laptop

    private enum Support { Measured, Estimated, Missing }

    /// <summary>Fills "On this laptop": which readings this machine supports, and how.</summary>
    internal void ShowLaptop(Sensors.SensorStatus? st, bool cpuEstimateConfident)
    {
        LaptopGrid.Children.Clear();
        LaptopGrid.RowDefinitions.Clear();
        LaptopGrid.ColumnDefinitions.Clear();
        LaptopGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        LaptopGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(124) });
        LaptopGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (st is null)
        {
            LaptopName.Text = "Still starting up: open this page again in a few seconds.";
            return;
        }
        LaptopName.Text = (st.Maker.Length > 0 ? st.Maker + " · " : "") + st.CpuName
            + (st.GpuName is { } gpu ? " · " + gpu : "")
            + (st.Simulated is { } sim ? $"  (testing mode: {sim})" : "");

        AddLaptopRow("CPU power",
            st.CpuPowerReported ? Support.Measured : st.CpuLoadReported ? Support.Estimated : Support.Missing,
            st.CpuPowerReported ? "Reported by the CPU itself (Windows Energy Meter counters)."
            : st.CpuLoadReported ? "This CPU doesn't report its power, so PowerDraw estimates it from CPU load and clock speed, learned on battery"
                + (cpuEstimateConfident ? "." : ". Still learning: use the laptop on battery for a while, with the CPU both busy and idle.")
            : "This CPU reports neither its power nor its load.");

        var cards = st.DisplayAdapters.Where(a => !a.IsBuiltIn).Select(a => a.Name).ToList();
        AddLaptopRow("GPU power", st.GpuName is not null ? Support.Measured : Support.Missing,
            st.GpuName is { } name ? $"{name}, through {st.GpuSource ?? "its driver"}."
            : cards.Count > 0 ? $"Found {string.Join(", ", cards)}, but its power can't be read: NVIDIA and AMD Radeon cards are supported so far."
            : "No separate graphics card found. Built-in graphics are counted in the CPU's power.");

        AddLaptopRow("Battery", st.HasBattery ? Support.Measured : Support.Missing,
            st.HasBattery ? "Charge, discharge, health and voltage from Windows."
            : st.PsuModel is not null ? "No battery (a desktop). Not needed: the power supply measures the total."
            : "No battery found, so the total can't be measured.");
        AddLaptopRow("Screen", st.HasScreen ? Support.Estimated : Support.Missing,
            st.HasScreen ? "Brightness and refresh rate are read; watts are learned." : "No built-in display with brightness control.");
        AddLaptopRow("Fans", st.FanCount > 0 ? Support.Estimated : Support.Missing,
            st.FanCount > 0 ? $"{st.FanCount} fan speed(s) read from ASUS's interface; watts are learned."
            : "Fan speeds are only read on ASUS laptops so far. Fan power still counts, under PLATFORM.");
        if (st.PsuModel is { } psu)
            AddLaptopRow("Power supply", Support.Measured,
                $"{psu} measures its own output, so the total is measured. Power from the wall is estimated from its efficiency curve.");
        else if (!st.HasBattery)
            AddLaptopRow("Power supply", Support.Estimated,
                "No smart power supply found, so the total is CPU + GPU + a learned estimate. Corsair HXi/RMi and NZXT E-series PSUs report their own power.");
        else
            AddLaptopRow("Charger", Support.Estimated, "Windows can't read charger watts; worked out on AC.");
    }

    private void AddLaptopRow(string name, Support support, string detail)
    {
        int row = LaptopGrid.RowDefinitions.Count;
        LaptopGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var (label, color) = support switch
        {
            Support.Measured => ("MEASURED", Measured),
            Support.Estimated => ("ESTIMATED", Estimated),
            _ => ("NOT AVAILABLE", Palette.Dim),
        };
        var title = new TextBlock { Text = name, FontSize = 13, Foreground = new SolidColorBrush(Palette.Text), VerticalAlignment = VerticalAlignment.Center };
        var chip = Badge(label, color);
        chip.VerticalAlignment = VerticalAlignment.Center;
        var text = new TextBlock
        {
            Text = detail, FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xA9, 0xBE, 0xD6)),
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var (e, col) in new (FrameworkElement, int)[] { (title, 0), (chip, 1), (text, 2) })
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, col);
            LaptopGrid.Children.Add(e);
        }
    }

    // ------------------------------------------------------------------ legend

    private void BuildLegend()
    {
        Legend.Children.Add(LegendItem(Measured, dashed: false, "MEASURED", "read directly from hardware"));
        Legend.Children.Add(LegendItem(Estimated, dashed: true, "ESTIMATED", "calculated or learned"));
    }

    private static StackPanel LegendItem(Color color, bool dashed, string label, string detail)
    {
        var swatch = new Rectangle
        {
            Width = 26, Height = 14, RadiusX = 3, RadiusY = 3,
            Stroke = new SolidColorBrush(color), StrokeThickness = 1.4,
            Fill = new SolidColorBrush(color.WithAlpha(0.12f)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (dashed) swatch.StrokeDashArray = [3, 2];

        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(swatch);
        panel.Children.Add(new TextBlock
        {
            Text = label, FontFamily = VoltFont, FontSize = 12, FontWeight = FontWeights.SemiBold, CharacterSpacing = 160,
            Foreground = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = detail, FontSize = 12, Foreground = new SolidColorBrush(Palette.Dim), VerticalAlignment = VerticalAlignment.Center,
        });
        return panel;
    }

    // ------------------------------------------------------------------ diagram 1: sources

    private void BuildSourcesDiagram()
    {
        var c = SourcesCanvas;
        const double width = 920, rowH = 58, gap = 14, top = 26;

        (string Source, string How, string Shown, string ShownDetail, Color Color, bool IsMeasured, string Note)[] rows =
        [
            ("CPU energy counters (Intel RAPL)", "Windows Energy Meter counters", "CPU", "package · cores · iGPU", Palette.Cpu, true, "Reported by the CPU itself"),
            ("Graphics driver (NVIDIA NVML / AMD ADL)", "Only polled while the GPU is awake", "GPU", "board power · temp · load", Palette.Gpu, true, "Reported by the GPU itself"),
            ("Battery fuel gauge", "Windows battery API + WMI", "BATTERY", "charge / discharge W · health", Palette.BatteryCharge, true, "Smoothed by the battery firmware"),
            ("Brightness + refresh rate", "Windows display settings", "SCREEN", "watts from the learned model", Palette.Screen, false, "Brightness read, watts learned"),
            ("ASUS fan controller (ACPI)", "Fan RPM, read-only", "FANS", "watts from the learned model", Palette.Fans, false, "Speed read, watts learned"),
            ("USB devices (Windows Plug and Play)", "Phones, drives, headsets; not mice", "USB PORTS", "watts from extra battery drain", Palette.Ports, false, "Device seen, watts worked out"),
            ("Smart power supply (USB, desktops)", "Corsair HXi/RMi, NZXT E-series; read-only", "POWER SUPPLY", "output · rails · temp · fan", Palette.Charger, true, "Reported by the PSU itself"),
        ];

        AddHeader(c, "SOURCE", 0, 0);
        AddHeader(c, "SHOWN IN THE APP", 400, 0);
        AddHeader(c, "TYPE", 660, 0);

        for (int i = 0; i < rows.Length; i++)
        {
            var r = rows[i];
            double y = top + i * (rowH + gap);
            Place(c, Box(r.Source, r.How, Palette.Dim, Palette.Text, dashed: false, 330, rowH), 0, y);
            Arrow(c, new Point(334, y + rowH / 2), new Point(394, y + rowH / 2), r.IsMeasured ? Measured : Estimated, dashed: !r.IsMeasured);
            Place(c, Box(r.Shown, r.ShownDetail, r.Color, r.Color, dashed: !r.IsMeasured, 230, rowH), 400, y);
            Place(c, TypeChip(r.IsMeasured ? "MEASURED" : "ESTIMATED", r.Note, r.IsMeasured ? Measured : Estimated), 660, y + 8);
        }

        c.Width = width;
        c.Height = top + rows.Length * (rowH + gap);
    }

    // ------------------------------------------------------------------ diagram 2: totals

    private void BuildTotalsDiagram()
    {
        var c = TotalsCanvas;
        const double laneW = 400, boxH = 62, step = 92, top = 34, rightX = 520;

        AddLaneTitle(c, "ON BATTERY", "true total known · learning", Palette.BatteryDrain, 0);
        AddLaneTitle(c, "ON AC", "battery idle or charging · estimating", Palette.Charger, rightX);

        (string Title, string Formula, bool IsMeasured)[] battery =
        [
            ("SYSTEM total", "= battery discharge rate", true),
            ("LEFTOVER", "= SYSTEM − CPU − GPU", true),
            ("USB PORTS (if a device is plugged in)", "= LEFTOVER − model prediction", false),
            ("Learn the platform model (no USB devices)", "≈ base + a·brightness + b·fan speed³", false),
        ];
        (string Title, string Formula, bool IsMeasured)[] ac =
        [
            ("PLATFORM", "≈ model(brightness, fan speed)", false),
            ("USB PORTS", "≈ each device's remembered draw", false),
            ("SYSTEM total", "= CPU + GPU + PLATFORM + PORTS", false),
            ("CHARGER output", "= SYSTEM + battery charging", false),
            ("HEADROOM", "= charger rating − CHARGER", false),
        ];

        for (int i = 0; i < battery.Length; i++)
        {
            var b = battery[i];
            var color = b.IsMeasured ? Measured : Estimated;
            Place(c, Box(b.Title, b.Formula, color, color, dashed: !b.IsMeasured, laneW, boxH, mono: true), 0, top + i * step);
            if (i > 0) Arrow(c, new Point(laneW / 2, top + (i - 1) * step + boxH + 2), new Point(laneW / 2, top + i * step - 2), color, dashed: !b.IsMeasured);
        }

        for (int i = 0; i < ac.Length; i++)
        {
            var a = ac[i];
            Place(c, Box(a.Title, a.Formula, Estimated, Estimated, dashed: true, laneW, boxH, mono: true), rightX, top + i * step);
            if (i > 0) Arrow(c, new Point(rightX + laneW / 2, top + (i - 1) * step + boxH + 2), new Point(rightX + laneW / 2, top + i * step - 2), Estimated, dashed: true);
        }

        // The learned model (bottom of the battery lane) feeds the first AC box.
        int learnRow = battery.Length - 1;
        var from = new Point(laneW + 4, top + learnRow * step + boxH / 2);
        var to = new Point(rightX - 4, top + boxH / 2);
        Curve(c, from, new Point(from.X + 70, from.Y), new Point(to.X - 70, to.Y), to, Estimated);
        var note = new TextBlock
        {
            Text = "saved, then\nreused on AC", FontSize = 11,
            Foreground = new SolidColorBrush(Estimated), Width = 100,
        };
        // Just below where the curve leaves the battery lane, clear of the line itself.
        Place(c, note, laneW + 10, top + learnRow * step + boxH / 2 + 8);

        // Live CPU/GPU feed both lanes.
        var live = new TextBlock
        {
            Text = "CPU and GPU watts are always measured live, in both modes.",
            FontSize = 12, Foreground = new SolidColorBrush(Palette.Dim),
        };
        Place(c, live, rightX, top + ac.Length * step - 18);

        c.Width = rightX + laneW;
        c.Height = top + ac.Length * step;
    }

    private static void AddLaneTitle(Canvas c, string title, string detail, Color color, double x)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = title, FontFamily = VoltFont, FontSize = 13, FontWeight = FontWeights.SemiBold, CharacterSpacing = 180,
            Foreground = new SolidColorBrush(color),
        });
        panel.Children.Add(new TextBlock { Text = detail, FontSize = 12, Foreground = new SolidColorBrush(Palette.Dim) });
        Place(c, panel, x, 0);
    }

    // ------------------------------------------------------------------ building blocks

    private static void AddHeader(Canvas c, string text, double x, double y) =>
        Place(c, new TextBlock
        {
            Text = text, FontFamily = VoltFont, FontSize = 11, FontWeight = FontWeights.SemiBold, CharacterSpacing = 200,
            Foreground = new SolidColorBrush(Palette.Dim),
        }, x, y);

    private static Grid Box(string title, string detail, Color accent, Color titleColor, bool dashed, double w, double h, bool mono = false)
    {
        var g = new Grid { Width = w, Height = h };

        var frame = new Rectangle
        {
            RadiusX = 6, RadiusY = 6, StrokeThickness = 1.2,
            Stroke = new SolidColorBrush(accent.WithAlpha(0.75f)),
            Fill = new SolidColorBrush(Color.FromArgb(0xFF, 0x08, 0x10, 0x1E)),
        };
        if (dashed) frame.StrokeDashArray = [4, 3];
        g.Children.Add(frame);

        g.Children.Add(new Rectangle
        {
            Width = 3, RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(0, 12, 0, 12),
            HorizontalAlignment = HorizontalAlignment.Left, Fill = new SolidColorBrush(accent),
        });

        var text = new StackPanel { Margin = new Thickness(16, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
        text.Children.Add(new TextBlock
        {
            Text = title, FontFamily = VoltFont, FontSize = 14.5, FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(titleColor), TextTrimming = TextTrimming.CharacterEllipsis,
        });
        text.Children.Add(new TextBlock
        {
            Text = detail, FontSize = mono ? 12.5 : 12, FontFamily = mono ? MonoFont : new FontFamily("Segoe UI Variable Text, Segoe UI"),
            Foreground = new SolidColorBrush(mono ? Palette.Text : Palette.Dim), TextTrimming = TextTrimming.CharacterEllipsis,
        });
        g.Children.Add(text);
        return g;
    }

    private static StackPanel TypeChip(string label, string note, Color color)
    {
        var panel = new StackPanel { Spacing = 4, Width = 260 };
        panel.Children.Add(Badge(label, color));
        panel.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = new SolidColorBrush(Palette.Dim) });
        return panel;
    }

    // Letter spacing of the badge text, in 1/1000 em. It's added after every letter, the last one too.
    private const int BadgeLetterSpacing = 150;
    private const double BadgeFontSize = 11;

    /// <summary>A MEASURED / ESTIMATED pill with its label centred on the letters themselves.</summary>
    private static Border Badge(string label, Color color)
    {
        // Tight line bounds: the text box hugs the capitals instead of leaving room for descenders below them,
        // which made the all-caps label sit high. The space letter spacing leaves after the last letter is taken
        // off the right padding, so the label isn't pushed left.
        double trailing = BadgeLetterSpacing / 1000.0 * BadgeFontSize;
        return new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(10, 6, 10 - trailing, 6),
            BorderBrush = new SolidColorBrush(color), Background = new SolidColorBrush(color.WithAlpha(0.12f)),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = label, FontFamily = VoltFont, FontSize = BadgeFontSize, FontWeight = FontWeights.SemiBold,
                CharacterSpacing = BadgeLetterSpacing, TextLineBounds = TextLineBounds.Tight, Foreground = new SolidColorBrush(color),
            },
        };
    }

    private static void Arrow(Canvas c, Point a, Point b, Color color, bool dashed)
    {
        var line = new Line
        {
            X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, StrokeThickness = 1.6,
            Stroke = new SolidColorBrush(color.WithAlpha(0.9f)),
        };
        if (dashed) line.StrokeDashArray = [3, 2];
        c.Children.Add(line);
        ArrowHead(c, a, b, color);
    }

    private static void Curve(Canvas c, Point a, Point c1, Point c2, Point b, Color color)
    {
        var figure = new PathFigure { StartPoint = a };
        figure.Segments.Add(new BezierSegment { Point1 = c1, Point2 = c2, Point3 = b });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        c.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = geometry, StrokeThickness = 1.6, StrokeDashArray = [3, 2],
            Stroke = new SolidColorBrush(color.WithAlpha(0.9f)),
        });
        ArrowHead(c, c2, b, color);
    }

    private static void ArrowHead(Canvas c, Point from, Point tip, Color color)
    {
        double dx = tip.X - from.X, dy = tip.Y - from.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-3) return;
        dx /= len; dy /= len;
        const double size = 8, half = 4.5;
        var head = new Polygon { Fill = new SolidColorBrush(color) };
        head.Points.Add(tip);
        head.Points.Add(new Point(tip.X - dx * size - dy * half, tip.Y - dy * size + dx * half));
        head.Points.Add(new Point(tip.X - dx * size + dy * half, tip.Y - dy * size - dx * half));
        c.Children.Add(head);
    }

    private static void Place(Canvas c, UIElement e, double x, double y)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        c.Children.Add(e);
    }
}
