using GlassDock.Core;
using GlassDock.Graphics;
using Vortice.Mathematics;

namespace GlassDock.Shell;

/// <summary>
/// The colour of the Dock's text, as the user set it (see <see cref="DockSettings.TextColor"/>): automatic, see-through,
/// one of a few fixed colours, or a colour of their own, each as opaque as they like.
/// </summary>
public static class TextColors
{
    /// <summary>The fixed colours, in the order the settings offer them (after automatic and see-through, before their own).</summary>
    public static readonly string[] Presets = ["#FFFFFF", "#1C1D22", "#34405A", "#3A78E0", "#E2609A", "#D89A2B"];

    /// <summary>What the settings offer: automatic, see-through, the fixed colours, the user's own.</summary>
    public static string[] Choices => ["auto", "clear", .. Presets, "custom"];

    public static int Index(string value)
    {
        int i = Array.FindIndex(Choices, c => c.Equals(value, StringComparison.OrdinalIgnoreCase));
        return i >= 0 ? i : 0;
    }

    /// <summary>A colour from its hue (0 to 360), how vivid it is and how light (0 to 1).</summary>
    public static Color4 Hsl(float hue, float saturation, float lightness)
    {
        float h = ((hue % 360) + 360) % 360 / 60, c = (1 - MathF.Abs(2 * lightness - 1)) * saturation;
        float x = c * (1 - MathF.Abs(h % 2 - 1)), m = lightness - c / 2;
        var (r, g, b) = (int)h switch { 0 => (c, x, 0f), 1 => (x, c, 0f), 2 => (0f, c, x), 3 => (0f, x, c), 4 => (x, 0f, c), _ => (c, 0f, x) };
        return new Color4(r + m, g + m, b + m, 1);
    }

    /// <summary>The user's own colour: its hue, from dark (shade 0) through full (0.5) to light (1).</summary>
    public static Color4 Custom(float hue, float shade) => Hsl(hue, 0.78f, 0.1f + 0.8f * Math.Clamp(shade, 0, 1));

    public static Color4? Parse(string value)
    {
        if (value.Length != 7 || value[0] != '#' || !int.TryParse(value.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out int rgb)) return null;
        return new Color4(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);
    }

    /// <summary>The swatch of choice <paramref name="i"/> (see <see cref="Choices"/>) in the settings.</summary>
    public static Color4 Swatch(DockSettings d, int i) => Choices[i] switch
    {
        "custom" => Custom(d.TextHue, d.TextShade),
        var v => Parse(v) ?? new Color4(1, 1, 1, 1),
    };

    /// <summary>The look the Dock's text takes (null: automatic), on the soft style's surface or on glass.</summary>
    public static Canvas.TextLook? Look(DockSettings d, bool soft)
    {
        switch (d.TextColor)
        {
            case "clear":
                // on the soft surface: pressed into it; on glass: a faint face with a dark upper edge and a light lower one
                return soft ? SoftUI.CarvedText : new Canvas.TextLook(new Color4(1, 1, 1, 0.28f), true, new Color4(1, 1, 1, 0.55f), new Color4(0, 0, 0, 0.45f));
            case "custom":
                return new Canvas.TextLook(Custom(d.TextHue, d.TextShade));
            default:
                return Parse(d.TextColor) is { } color ? new Canvas.TextLook(color) : null;
        }
    }

    /// <summary>Sets the canvas up for the Dock's text (and back with <see cref="Reset"/>).</summary>
    public static void Apply(Canvas c, DockSettings d, bool soft)
    {
        c.Look = Look(d, soft);
        c.TextOpacity = Math.Clamp(d.TextOpacity, 0.2f, 1);
    }

    public static void Reset(Canvas c)
    {
        c.Look = null;
        c.TextOpacity = 1;
    }
}
