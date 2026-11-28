using System.Numerics;
using GlassDock.Graphics;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace GlassDock.Shell;

/// <summary>
/// The All apps button in 3D: a three-by-three grid of raised, glossy colorful tiles, each
/// with its own side, a gradient face, a highlight and a soft shadow, nothing printed on
/// them and nothing behind them (no base, no border). Drawn once into a large picture,
/// then only scaled.
/// </summary>
public static class Icons3D
{
    public enum Icon { AllApps }

    const int Size = 256;
    static readonly Dictionary<Icon, ID2D1Bitmap1> pictures = new();

    static Color4 Hex(int rgb, float a = 1) => new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, a);

    /// <summary>Draws the pictures that aren't made yet. Only between frames (outside Canvas.Begin/End).</summary>
    public static void Prepare(Canvas c)
    {
        foreach (var icon in Enum.GetValues<Icon>())
        {
            if (pictures.ContainsKey(icon)) continue;
            var bitmap = c.CreateTargetBitmap(Size, Size);
            c.DrawInto(bitmap, Matrix3x2.CreateScale(Size / 100f), () => Paint(c, icon));
            pictures[icon] = bitmap;
        }
    }

    /// <summary>Draws the icon into <paramref name="slot"/>; false until <see cref="Prepare"/> has made it.</summary>
    public static bool Draw(Canvas c, Icon icon, Box slot)
    {
        if (!pictures.TryGetValue(icon, out var bitmap)) return false;
        c.Image(bitmap, slot.X, slot.Y, slot.W, slot.H);
        return true;
    }

    // ---------- painting, on a 100 x 100 square ----------

    static void Paint(Canvas c, Icon icon)
    {
        switch (icon)
        {
            case Icon.AllApps:
                Color4[] colors =
                [
                    Hex(0xff922b), Hex(0xffd43b), Hex(0x9775fa),
                    Hex(0x51cf66), Hex(0xf1f3f5), Hex(0xff6b6b),
                    Hex(0x22b8cf), Hex(0xf06595), Hex(0x4dabf7),
                ];
                Grid(c, colors);
                break;
        }
    }

    /// <summary>Nine raised tiles, three by three, filling about the same square as the other Dock buttons.</summary>
    static void Grid(Canvas c, Color4[] colors)
    {
        const float left = 13, top = 11, span = 74, gap = 6.5f, tile = (span - 2 * gap) / 3;
        for (int i = 0; i < 9; i++)
            Tile(c, left + (i % 3) * (tile + gap), top + (i / 3) * (tile + gap), tile, colors[i]);
    }

    /// <summary>One raised tile: a soft shadow under it, its side, a gradient face and a glossy top half.</summary>
    static void Tile(Canvas c, float x, float y, float size, Color4 color)
    {
        float r = size * 0.27f, depth = size * 0.14f;
        c.SoftShadow(x + size / 2 + 0.5f, y + size + depth + 0.5f, size * 0.55f, size * 0.16f, 0.35f);
        c.FillRoundRectShaded(x, y + depth, size, size, r, Canvas.Darker(color, 0.25f), Canvas.Darker(color, 0.4f));
        c.FillRoundRectShaded(x, y, size, size, r, Canvas.Lighter(color, 0.3f), color);
        c.FillRoundRectShaded(x + size * 0.1f, y + size * 0.07f, size * 0.8f, size * 0.42f, r * 0.8f, new Color4(1, 1, 1, 0.55f), new Color4(1, 1, 1, 0));
    }
}
