using Windows.UI;

namespace PowerDraw.Rendering;

/// <summary>The electric colour scheme shared by the canvas and the XAML panels.</summary>
public static class Palette
{
    public static readonly Color Background = Rgb(0x04, 0x06, 0x0C);
    public static readonly Color Grid = Argb(0x1A, 0x2B, 0x5C, 0x99);
    public static readonly Color Wire = Rgb(0x13, 0x26, 0x40);
    public static readonly Color Text = Rgb(0xE6, 0xFB, 0xFF);
    public static readonly Color Dim = Rgb(0x5F, 0x7A, 0x99);
    public static readonly Color Core = Rgb(0xE6, 0xFB, 0xFF);

    public static readonly Color Charger = Rgb(0x38, 0xE8, 0xFF);
    public static readonly Color Cpu = Rgb(0x3A, 0xC8, 0xFF);
    public static readonly Color Gpu = Rgb(0x9D, 0x7B, 0xFF);
    public static readonly Color Platform = Rgb(0x4C, 0x8D, 0xFF);
    public static readonly Color Screen = Rgb(0xB8, 0xF0, 0xFF);
    public static readonly Color Fans = Rgb(0x4F, 0xE3, 0xC1);
    public static readonly Color Ports = Rgb(0xFF, 0x8A, 0xD8);
    public static readonly Color Gold = Rgb(0xE8, 0xB6, 0x4C);
    public static readonly Color BatteryCharge = Rgb(0x5C, 0xFF, 0xB8);
    public static readonly Color BatteryDrain = Rgb(0xFF, 0xB5, 0x47);
    public static readonly Color BatteryIdle = Rgb(0x6E, 0xA8, 0xC8);
    public static readonly Color Hot = Rgb(0xFF, 0x4D, 0x6D);

    /// <summary>Same brightness, phosphor green (the hidden "matrix" theme).</summary>
    public static Color Greenify(Color c)
    {
        float luma = (0.3f * c.R + 0.59f * c.G + 0.11f * c.B) / 255f;
        return Color.FromArgb(c.A,
            (byte)Math.Clamp(luma * 0.15f * 255, 0, 255),
            (byte)Math.Clamp(luma * 1.2f * 255, 0, 255),
            (byte)Math.Clamp(luma * 0.35f * 255, 0, 255));
    }

    public static Color Rgb(byte r, byte g, byte b) => Color.FromArgb(0xFF, r, g, b);
    public static Color Argb(byte a, byte r, byte g, byte b) => Color.FromArgb(a, r, g, b);

    public static Color WithAlpha(this Color c, float alpha) =>
        Color.FromArgb((byte)Math.Clamp(alpha * 255f, 0f, 255f), c.R, c.G, c.B);

    public static Color Lerp(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return Color.FromArgb(
            (byte)(a.A + (b.A - a.A) * t),
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
    }
}
