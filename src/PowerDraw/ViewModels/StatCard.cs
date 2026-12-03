using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace PowerDraw.ViewModels;

public abstract class Bindable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

public sealed class StatRow : Bindable
{
    private string _value = "—";

    public StatRow(string label) => Label = label;

    private string _label = "";

    /// <summary>Shown label. Rows are still looked up by their original label (see <see cref="StatCard.Relabel"/>).</summary>
    public string Label
    {
        get => _label;
        set => Set(ref _label, value);
    }

    public string Value
    {
        get => _value;
        set => Set(ref _value, value);
    }
}

public sealed class StatCard : Bindable
{
    private readonly Dictionary<string, StatRow> _byLabel = new();
    private string _subtitle = "";

    private readonly Color _accent;

    /// <summary>Switches the card's accent between its own colour and the hidden green theme.</summary>
    public void SetGreen(bool green)
    {
        var c = green ? PowerDraw.Rendering.Palette.Greenify(_accent) : _accent;
        AccentBrush.Color = c;
        FaintBrush.Color = Color.FromArgb(0x40, c.R, c.G, c.B);
    }

    public StatCard(string title, Color accent, params string[] rows)
    {
        _accent = accent;
        Title = title;
        AccentBrush = new SolidColorBrush(accent);
        FaintBrush = new SolidColorBrush(Color.FromArgb(0x40, accent.R, accent.G, accent.B));
        foreach (var label in rows)
        {
            var row = new StatRow(label);
            _byLabel[label] = row;
            Rows.Add(row);
        }
    }

    public string Title { get; }
    public SolidColorBrush AccentBrush { get; }
    public SolidColorBrush FaintBrush { get; }
    public ObservableCollection<StatRow> Rows { get; } = new();

    public string Subtitle
    {
        get => _subtitle;
        set => Set(ref _subtitle, value);
    }

    public string this[string label]
    {
        set { if (_byLabel.TryGetValue(label, out var row)) row.Value = value; }
    }

    /// <summary>Changes what a row shows as its label; it's still set through its original one.</summary>
    public void Relabel(string label, string shown)
    {
        if (_byLabel.TryGetValue(label, out var row)) row.Label = shown;
    }
}
