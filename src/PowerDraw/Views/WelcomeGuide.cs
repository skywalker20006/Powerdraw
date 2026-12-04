using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PowerDraw.Rendering;
using Windows.System;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace PowerDraw.Views;

/// <summary>
/// The welcome guide: a few short pages that walk a new user through the app. Shown automatically the first time
/// PowerDraw is opened on a PC, and again from Settings whenever wanted. Arrow keys / Enter page through it, Esc closes.
/// </summary>
public sealed class WelcomeGuide : UserControl
{
    private static readonly FontFamily VoltFont = new("Bahnschrift");
    private static readonly Color BodyText = Color.FromArgb(0xFF, 0xA9, 0xBE, 0xD6);

    /// <param name="AskRating">The page that asks for the charger's (or desktop power supply's) rating; its text depends on the PC.</param>
    private sealed record Page(char Glyph, Color Color, string Kicker, string Title, string Body, string[] Points, bool AskRating = false);

    private static readonly Page[] Pages =
    [
        new((char)0xE76E, Palette.Charger, "WELCOME", "See exactly where every watt goes",
            "PowerDraw shows, live, how much power your PC is using and what's using it: from the charger or battery, through the system, to the CPU, graphics card, screen, fans and USB ports.",
            ["No admin rights, no drivers, no internet.", "Light on your battery: it never wakes a sleeping graphics card."]),
        new((char)0xE945, Palette.Gold, "", "", "", [], AskRating: true), // text set in ShowRatingText, by PC type
        new((char)0xE8D4, Palette.Cpu, "THE POWER FLOW", "Read the diagram from left to right",
            "Power comes in from the charger (or the battery, or a desktop's power supply), meets in the SYSTEM core in the middle, and flows out to everything that uses it.",
            ["Each circle shows watts right now. The ring fills up as it works harder.",
             "Glowing particles show which way power is flowing; lightning crackles when the watts climb.",
             "PLATFORM is everything else: screen, SSD, RAM, fans, Wi-Fi and so on.",
             "Prefer another look? The view button in the title bar switches to Rig (inside a desktop), X-Ray (inside a laptop) or Simple."]),
        new((char)0xE83F, Palette.BatteryCharge, "MEASURED VS ESTIMATED", "Honest about every number",
            "CPU and graphics card watts are measured by the chips themselves. Anything PowerDraw has to work out is marked \"est.\", so you always know which is which.",
            ["Laptop: run on battery for a few minutes now and then. The battery's drain is the true total, so PowerDraw learns your laptop and gets more accurate.",
             "Desktop: a smart power supply (Corsair HXi/RMi, NZXT E-series) measures the total for you."]),
        new((char)0xE7C8, Palette.Hot, "RECORD A SESSION", "Record your gaming sessions",
            "Press the record button in the title bar, go and play, then press it again. You'll get a full report: energy used, average and peak power, what used the most, temperatures and a few fun facts.",
            ["It keeps recording while PowerDraw is in the background or minimized.",
             "Save the report as an image to share, or open the CSV in Excel.",
             "Past recordings are in Settings."]),
        new((char)0xE9D2, Palette.Gpu, "READOUTS & HISTORY", "Every detail, and the last five minutes",
            "The panels on the right list every number in detail, and the chart at the bottom shows the last five minutes of system, charger, CPU, graphics card and battery power.",
            ["Battery health, charge rate and time left.", "CPU and graphics card load, clocks and temperature."]),
        new((char)0xE713, Palette.Gold, "HELP & SETTINGS", "Questions? Two buttons have the answers",
            "The ? button explains exactly how each number is measured, and shows what your PC supports. Settings has your charger or power supply rating, your device details, recordings and reports.",
            ["Settings → Hardware report: send it with feedback to help support more PCs.",
             "You can open this guide again any time from Settings."]),
    ];

    private readonly Border _iconRing;
    private readonly FontIcon _icon;
    private readonly TextBlock _kicker, _title, _body, _step;
    private readonly StackPanel _points, _dots;
    private readonly Button _back, _next, _skip;
    private int _page;
    private long _changedAt;

    // The rating page: what kind of PC this is, and the box to type the rating into.
    private readonly StackPanel _ratingRow;
    private readonly NumberBox _ratingBox;
    private bool _desktop, _settingRating;
    private string? _psuModel;
    private double? _psuRating;

    /// <summary>Raised when the rating is changed on the rating page (watts), so it can be saved straight away.</summary>
    public event Action<double>? RatingChanged;

    /// <summary>Raised when the guide is finished or skipped.</summary>
    public event EventHandler? Closed;

    public WelcomeGuide()
    {
        _icon = new FontIcon { FontSize = 34, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _iconRing = new Border
        {
            Width = 84, Height = 84, CornerRadius = new CornerRadius(42), BorderThickness = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Left, Child = _icon,
        };
        _kicker = new TextBlock { FontFamily = VoltFont, FontSize = 12.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 260, Margin = new Thickness(0, 20, 0, 0) };
        _title = new TextBlock
        {
            FontFamily = VoltFont, FontSize = 28, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
            Foreground = Brush(Palette.Text), Margin = new Thickness(0, 6, 0, 0),
        };
        _body = new TextBlock { FontSize = 15, LineHeight = 23, TextWrapping = TextWrapping.Wrap, Foreground = Brush(BodyText), Margin = new Thickness(0, 12, 0, 0) };
        _points = new StackPanel { Spacing = 8, Margin = new Thickness(0, 16, 0, 0) };

        _ratingBox = new NumberBox
        {
            Width = 170, Minimum = 15, Maximum = 2000, SmallChange = 5, LargeChange = 20, Value = 240,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_ratingBox, "Rating in watts");
        _ratingBox.ValueChanged += (_, e) =>
        {
            if (_settingRating || double.IsNaN(e.NewValue)) return;
            RatingChanged?.Invoke(Math.Clamp(e.NewValue, 15, 2000));
        };
        _ratingRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 18, 0, 0), Visibility = Visibility.Collapsed };
        _ratingRow.Children.Add(_ratingBox);
        _ratingRow.Children.Add(new TextBlock { Text = "watts", FontSize = 15, Foreground = Brush(BodyText), VerticalAlignment = VerticalAlignment.Center });

        _dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        _step = new TextBlock { FontSize = 12, Foreground = Brush(Palette.Dim), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };

        _skip = new Button { Content = "Skip", Background = Brush(Colors.Transparent), BorderThickness = new Thickness(0), Foreground = Brush(Palette.Dim) };
        _skip.Click += (_, _) => Finish();
        _back = new Button { Content = "Back", MinWidth = 90 };
        _back.Click += (_, _) => { if (Settled) Go(_page - 1); };
        _next = new Button { MinWidth = 120, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        _next.Click += (_, _) =>
        {
            if (!Settled) return;
            if (_page == Pages.Length - 1) Finish(); else Go(_page + 1);
        };

        var footer = new Grid { Margin = new Thickness(0, 28, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var progress = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        progress.Children.Add(_dots);
        progress.Children.Add(_step);
        footer.Children.Add(progress);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(_skip);
        buttons.Children.Add(_back);
        buttons.Children.Add(_next);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);

        var content = new StackPanel();
        content.Children.Add(_iconRing);
        content.Children.Add(_kicker);
        content.Children.Add(_title);
        content.Children.Add(_body);
        content.Children.Add(_points);
        content.Children.Add(_ratingRow);
        content.Children.Add(footer);

        Content = new Border
        {
            Width = 640, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            BorderBrush = Brush(Color.FromArgb(0x66, 0x38, 0xE8, 0xFF)), Background = Brush(Color.FromArgb(0xFA, 0x06, 0x0C, 0x18)),
            Padding = new Thickness(40, 36, 32, 28), Child = content,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };

        KeyDown += OnKeyDown;
        Go(0);
    }

    /// <summary>
    /// Tells the guide what kind of PC this is, for the rating page: a laptop (charger), a desktop (power supply), or a
    /// desktop with a smart power supply (which reports its own rating, so there's nothing to type).
    /// Safe to call on every reading; it only redraws when something changed.
    /// </summary>
    public void SetDevice(bool desktop, double rating, string? psuModel, double? psuRating)
    {
        bool changed = desktop != _desktop || psuModel != _psuModel || psuRating != _psuRating;
        _desktop = desktop;
        _psuModel = psuModel;
        _psuRating = psuRating;
        // Don't overwrite what someone is typing.
        if (_ratingBox.FocusState == FocusState.Unfocused)
        {
            _settingRating = true;
            _ratingBox.Value = psuRating ?? rating;
            _settingRating = false;
        }
        if (changed && Pages[_page].AskRating) ShowRatingText();
    }

    private void ShowRatingText()
    {
        string thing = _desktop ? "power supply" : "charger";
        _kicker.Text = _desktop ? "YOUR POWER SUPPLY" : "YOUR CHARGER";
        _points.Children.Clear();
        if (_psuModel is not null && _psuRating is { } psuRating)
        {
            _title.Text = "Your power supply reports its own rating";
            _body.Text = $"Your {_psuModel} is a smart power supply, so PowerDraw reads its rating ({psuRating:0} W) and its real output straight from it. Nothing to enter here.";
            _ratingRow.Visibility = Visibility.Collapsed;
            return;
        }
        _title.Text = $"How powerful is your {thing}?";
        _body.Text = _desktop
            ? "PowerDraw uses this to show how hard your power supply is working and how much it has to spare. It's on the label on the side of the power supply, or on its box, for example 650 W or 850 W."
            : "PowerDraw uses this to show how hard your charger is working and how much it has to spare. It's printed on the charger or its label, for example 180 W or 240 W.";
        AddPoint("Not sure? Leave it as it is. You can change it any time in Settings.", Pages[_page].Color);
        _ratingRow.Visibility = Visibility.Visible;
    }

    private void AddPoint(string point, Color color)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = Brush(color), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0) });
        var text = new TextBlock { Text = point, FontSize = 14, LineHeight = 21, TextWrapping = TextWrapping.Wrap, Foreground = Brush(Palette.Text) };
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        _points.Children.Add(row);
    }

    /// <summary>Starts again from the first page and takes keyboard focus.</summary>
    public void Start()
    {
        Go(0);
        _next.Focus(FocusState.Programmatic);
    }

    private void Go(int page)
    {
        _page = Math.Clamp(page, 0, Pages.Length - 1);
        _changedAt = Environment.TickCount64;
        var p = Pages[_page];

        _icon.Glyph = p.Glyph.ToString();
        _icon.Foreground = Brush(p.Color);
        _iconRing.BorderBrush = Brush(p.Color);
        _iconRing.Background = Brush(p.Color.WithAlpha(0.10f));
        _kicker.Text = p.Kicker;
        _kicker.Foreground = Brush(p.Color);
        _title.Text = p.Title;
        _body.Text = p.Body;

        _points.Children.Clear();
        foreach (var point in p.Points) AddPoint(point, p.Color);
        _ratingRow.Visibility = Visibility.Collapsed;
        if (p.AskRating) ShowRatingText();

        _dots.Children.Clear();
        for (int i = 0; i < Pages.Length; i++)
            _dots.Children.Add(new Rectangle
            {
                Width = i == _page ? 22 : 8, Height = 8, RadiusX = 4, RadiusY = 4,
                Fill = Brush(i == _page ? p.Color : Palette.Dim.WithAlpha(0.45f)),
            });
        _step.Text = $"{_page + 1} of {Pages.Length}";

        bool last = _page == Pages.Length - 1;
        _back.Visibility = _page == 0 ? Visibility.Collapsed : Visibility.Visible;
        _skip.Visibility = last ? Visibility.Collapsed : Visibility.Visible;
        _next.Content = last ? "Get started" : "Next";
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Enter is left to the focused button (Next / Get started starts focused). While typing in the rating box,
        // the arrow keys move the cursor instead of turning the page.
        if (e.OriginalSource is TextBox && e.Key is VirtualKey.Left or VirtualKey.Right) return;
        switch (e.Key)
        {
            case VirtualKey.Right:
                Go(_page + 1);
                e.Handled = true;
                break;
            case VirtualKey.Left:
                Go(_page - 1);
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                Finish();
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// A button press right after the guide opened or turned a page is ignored: it's a key still held down
    /// (e.g. Enter from the installer's Finish button, or auto-repeat), not a decision to move on.
    /// </summary>
    private bool Settled => Environment.TickCount64 - _changedAt > 350;

    private void Finish() => Closed?.Invoke(this, EventArgs.Empty);

    private static SolidColorBrush Brush(Color c) => new(c);
}
