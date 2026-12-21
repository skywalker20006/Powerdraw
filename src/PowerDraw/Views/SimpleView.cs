using System.Globalization;
using System.Numerics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PowerDraw.Model;
using PowerDraw.Rendering;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace PowerDraw.Views;

/// <summary>
/// The "Simple" view: the total, a one-line summary and a bar per part. The lightest view: no drawing canvas and no
/// frame timer. It changes once a second, and the bars glide to their new size with a short compositor animation
/// (an implicit Scale transition). Kept short on purpose: while anything animates, WinUI redraws the window at the
/// screen's full refresh rate, so on a 144 Hz screen an 0.8 s glide every second cost about 0.6 % CPU (measured),
/// a 0.25 s glide about a third of that.
/// </summary>
public sealed class SimpleView : UserControl
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly FontFamily VoltFont = new("Bahnschrift");
    private static readonly Color Track = Color.FromArgb(0xFF, 0x0C, 0x16, 0x26);

    private readonly TextBlock _total, _status, _summary;
    private readonly Ellipse _liveDot;
    private readonly Row _cpu, _gpu, _screen, _fans, _other, _usb, _battery, _supply;
    private bool _pulse;

    private sealed class Row
    {
        public required Grid Root;
        public required TextBlock Label, Value;
        public required Rectangle Bar;

        public void Set(bool visible, double fraction, string value, string? label = null)
        {
            Root.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) return;
            // Scale from the left edge; the implicit ScaleTransition animates it on the compositor.
            Bar.Scale = new Vector3((float)Math.Clamp(fraction, 0.002, 1), 1, 1);
            Value.Text = value;
            if (label is not null) Label.Text = label;
        }
    }

    public SimpleView()
    {
        var root = new Grid { Padding = new Thickness(44, 28, 44, 20), RowSpacing = 26 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header: total, measured/estimated, summary.
        var header = new StackPanel { Spacing = 2 };
        var kicker = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _liveDot = new Ellipse
        {
            Width = 8, Height = 8, Fill = Brush(Palette.Charger), VerticalAlignment = VerticalAlignment.Center,
            // Blinks rather than fades: a fade would keep the window redrawing (see the class summary).
        };
        kicker.Children.Add(_liveDot);
        kicker.Children.Add(new TextBlock { Text = "TOTAL POWER", FontFamily = VoltFont, FontSize = 13, FontWeight = FontWeights.SemiBold, CharacterSpacing = 240, Foreground = Brush(Palette.Dim) });
        header.Children.Add(kicker);
        var totalLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        _total = new TextBlock { Text = "—", FontFamily = VoltFont, FontSize = 76, FontWeight = FontWeights.SemiBold, Foreground = Brush(Palette.Text) };
        _status = new TextBlock { FontFamily = VoltFont, FontSize = 14, FontWeight = FontWeights.SemiBold, CharacterSpacing = 160, Foreground = Brush(Palette.Charger), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 20) };
        totalLine.Children.Add(_total);
        totalLine.Children.Add(_status);
        header.Children.Add(totalLine);
        _summary = new TextBlock { FontSize = 15, Foreground = Brush(Color.FromArgb(0xFF, 0xA9, 0xBE, 0xD6)), TextWrapping = TextWrapping.Wrap };
        header.Children.Add(_summary);
        root.Children.Add(header);

        // Where the power goes.
        var parts = new StackPanel { Spacing = 14 };
        parts.Children.Add(Kicker("WHERE IT GOES"));
        parts.Children.Add((_cpu = MakeRow("CPU", Palette.Cpu)).Root);
        parts.Children.Add((_gpu = MakeRow("GPU", Palette.Gpu)).Root);
        parts.Children.Add((_screen = MakeRow("Screen", Palette.Screen)).Root);
        parts.Children.Add((_fans = MakeRow("Fans", Palette.Fans)).Root);
        parts.Children.Add((_other = MakeRow("Rest of the PC", Palette.Platform,
            "Everything not listed above: memory, the SSD, Wi-Fi, speakers, keyboard lighting, the motherboard's chips, " +
            "and the power lost converting voltages inside the PC.\n\n" +
            "Windows can't measure these one by one. On battery, this is what's left of the measured total after the parts " +
            "above. Plugged in, it's estimated from what PowerDraw learned while on battery.")).Root);
        parts.Children.Add((_usb = MakeRow("USB devices", Palette.Ports)).Root);
        Grid.SetRow(parts, 1);
        root.Children.Add(parts);

        // Power source.
        var source = new StackPanel { Spacing = 14 };
        source.Children.Add(Kicker("POWER SOURCE"));
        source.Children.Add((_supply = MakeRow("Charger", Palette.Charger)).Root);
        source.Children.Add((_battery = MakeRow("Battery", Palette.BatteryIdle)).Root);
        Grid.SetRow(source, 2);
        root.Children.Add(source);

        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>Shows a new reading (once a second).</summary>
    public void Update(PowerSnapshot s)
    {
        double total = Math.Max(0.1, s.SystemW);
        _total.Text = W(s.SystemW);
        _status.Text = s.SystemMeasured ? "MEASURED" : "ESTIMATED";
        _status.Foreground = Brush(s.SystemMeasured ? Palette.Charger : Palette.BatteryDrain);
        _pulse = !_pulse;
        _liveDot.Opacity = _pulse ? 1 : 0.3;
        _summary.Text = Summary(s);

        string Share(double w, bool est = false) => $"{W(w)}  ·  {w / total * 100:0} %" + (est ? "  est." : "");
        var cpu = s.Cpu;
        _cpu.Set(cpu?.PackageW is not null, (cpu?.PackageW ?? 0) / total, Share(cpu?.PackageW ?? 0, cpu?.PowerEstimated == true));
        var gpu = s.Gpu;
        double gpuW = gpu is { Awake: true } ? gpu.PowerW ?? 0 : 0;
        _gpu.Set(gpu is not null, gpuW / total, gpu is { Awake: false } ? "Asleep" : Share(gpuW));
        _screen.Set(s.Screen is not null, (s.Screen?.Watts ?? 0) / total, Share(s.Screen?.Watts ?? 0, true));
        _fans.Set(s.Fans is not null, (s.Fans?.Watts ?? 0) / total, Share(s.Fans?.Watts ?? 0, true));
        double other = s.Screen is null && s.Fans is null ? s.PlatformW : s.OtherW;
        _other.Set(true, other / total, Share(other, !s.SystemMeasured));
        _usb.Set(s.Ports is not null, (s.Ports?.Watts ?? 0) / total, Share(s.Ports?.Watts ?? 0, s.Ports?.Source != PortsSource.MeasuredOnBattery));

        bool desktop = s.Battery is null;
        string supplyName = desktop ? "Power supply" : "Charger";
        _supply.Set(s.OnAc, s.ChargerW / Math.Max(1, s.ChargerRatingW),
            $"{W(s.ChargerW)} of {s.ChargerRatingW:0} W" + (s.Psu?.OutputW is not null ? "" : "  est."), supplyName);
        if (s.Battery is { } b)
        {
            string flow = s.BatteryFlowW > 0.5 ? $"charging +{W(s.BatteryFlowW)}" : s.BatteryFlowW < -0.5 ? $"supplying {W(-s.BatteryFlowW)}" : "idle";
            _battery.Bar.Fill = Brush(s.BatteryFlowW > 0.5 ? Palette.BatteryCharge : s.BatteryFlowW < -0.5 ? Palette.BatteryDrain : Palette.BatteryIdle);
            _battery.Set(true, (b.Percent ?? 0) / 100, $"{b.Percent ?? 0:0} %  ·  {flow}");
        }
        else
        {
            _battery.Set(false, 0, "");
        }
    }

    private static string Summary(PowerSnapshot s)
    {
        if (s.Battery is null)
            return s.Psu is { } psu
                ? $"Desktop · {psu.Model}" + (psu.InputW is { } wall ? $" · ≈ {wall:0} W from the wall" : "")
                : "Desktop · no smart power supply, so the total is an estimate";
        if (!s.OnAc)
        {
            string left = s.Battery.RemainingWh is { } wh && s.SystemW > 1 ? $" · about {Hours(wh / s.SystemW)} left" : "";
            return $"On battery · {s.Battery.Percent ?? 0:0} %{left}";
        }
        return $"Plugged in · charger at {W(s.ChargerW)} of {s.ChargerRatingW:0} W · {Math.Max(0, s.ChargerRatingW - s.ChargerW):0} W spare";
    }

    private static string Hours(double h)
    {
        var t = TimeSpan.FromHours(Math.Clamp(h, 0, 99));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{t.Minutes} min";
    }

    private static Row MakeRow(string label, Color color, string? help = null)
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // Wide enough for the longest value, "100 %  ·  charging +99.9 W" (26 characters of Cascadia Mono at 14 px).
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });

        var name = new TextBlock { Text = label, FontSize = 15, Foreground = Brush(Palette.Text), VerticalAlignment = VerticalAlignment.Center };
        FrameworkElement nameCell = name;
        if (help is not null)
        {
            // A small "?" that explains the row when hovered (or focused with the keyboard).
            var mark = new Border
            {
                Width = 17, Height = 17, CornerRadius = new CornerRadius(8.5), BorderThickness = new Thickness(1),
                BorderBrush = Brush(Palette.Dim), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "?", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brush(Palette.Dim),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    TextLineBounds = TextLineBounds.Tight,
                },
            };
            var cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center, Background = Brush(Colors.Transparent) };
            cell.Children.Add(name);
            cell.Children.Add(mark);
            ToolTipService.SetToolTip(cell, new ToolTip { Content = new TextBlock { Text = help, TextWrapping = TextWrapping.Wrap, MaxWidth = 340 } });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(cell, help);
            nameCell = cell;
        }
        var track = new Border { Height = 14, CornerRadius = new CornerRadius(7), Background = Brush(Track), VerticalAlignment = VerticalAlignment.Center };
        var bar = new Rectangle
        {
            Fill = Brush(color), RadiusX = 7, RadiusY = 7, HorizontalAlignment = HorizontalAlignment.Stretch,
            ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(250) },
            Scale = new Vector3(0.002f, 1, 1),
        };
        track.Child = bar;
        var value = new TextBlock { FontSize = 14, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = Brush(Palette.Text), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };

        Grid.SetColumn(track, 1);
        Grid.SetColumn(value, 2);
        grid.Children.Add(nameCell);
        grid.Children.Add(track);
        grid.Children.Add(value);
        return new Row { Root = grid, Label = name, Value = value, Bar = bar };
    }

    private static TextBlock Kicker(string text) => new()
    {
        Text = text, FontFamily = VoltFont, FontSize = 12.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 220, Foreground = Brush(Palette.Dim),
    };

    private static string W(double w) => w.ToString(Math.Abs(w) >= 100 ? "0" : "0.0", Inv) + " W";

    private static SolidColorBrush Brush(Color c) => new(c);
}
