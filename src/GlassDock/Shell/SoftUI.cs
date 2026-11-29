using GlassDock.Graphics;
using Vortice.Mathematics;

namespace GlassDock.Shell;

/// <summary>
/// Neumorphism ("soft UI"): surfaces the colour of what they lie on, raised out of it by two soft shadows,
/// a dark one to the bottom right and a light one to the top left, as if lit from the top left; or pressed
/// into it, the same two shadows falling inside instead. A soft shadow is a stack of rounded rectangles, each
/// a little larger and as faint, which together fade out like a blur.
/// </summary>
public static class SoftUI
{
    /// <summary>The surface: a cool light grey (#E6E9EF).</summary>
    public static readonly Color4 Surface = new(0.902f, 0.914f, 0.937f, 1);
    /// <summary>The shadow away from the light (#A6ABBD) and the highlight toward it.</summary>
    static readonly Color4 Dark = new(0.651f, 0.671f, 0.741f, 1), Light = new(1, 1, 1, 1);
    /// <summary>For what's on: a calm blue; a quieter mark: grey-blue.</summary>
    public static readonly Color4 Accent = new(0.29f, 0.56f, 0.89f, 1), Mark = new(0.55f, 0.58f, 0.66f, 1);

    const int Steps = 8;

    /// <summary>
    /// A surface raised out of the one under it: its two shadows outside it (<paramref name="dark"/> and
    /// <paramref name="light"/>: how strong each is), then itself, a hint lighter at the top.
    /// </summary>
    public static void Raised(Canvas c, Box b, float radius, float offset, float blur, float dark = 0.85f, float light = 0.95f, bool pressed = false)
    {
        if (pressed) { Pressed(c, b, radius, offset, blur); return; }
        bool ink = c.DarkInk;
        c.DarkInk = false;   // the shadows' white must stay white
        Shadow(c, b, radius, offset, blur, Dark, dark);
        Shadow(c, b, radius, -offset, blur, Light, light);
        c.FillRoundRectShaded(b.X, b.Y, b.W, b.H, radius, Canvas.Lighter(Surface, 0.35f), Canvas.Darker(Surface, 0.02f));
        c.DarkInk = ink;
    }

    /// <summary>A surface pressed into the one under it: a little darker, with the two shadows falling inside its edges.</summary>
    public static void Pressed(Canvas c, Box b, float radius, float offset, float blur)
    {
        bool ink = c.DarkInk;
        c.DarkInk = false;
        c.FillRoundRect(b.X, b.Y, b.W, b.H, radius, Canvas.Darker(Surface, 0.05f));
        using var shape = c.RoundedShape(b.X, b.Y, b.W, b.H, radius);
        c.PushClip(shape);
        Inner(c, b, radius, offset, blur, Dark, 0.9f);
        Inner(c, b, radius, -offset, blur, Light, 0.9f);
        c.PopClip();
        c.DarkInk = ink;
    }

    /// <summary>
    /// The soft style in place of glass: each of a part's glass shapes drawn as a raised surface, its shadows
    /// faint (it lies on the desktop, not on its own grey). A shape fading in or out fades too.
    /// </summary>
    public static void Surfaces(Canvas c, IReadOnlyList<GlassShape> shapes, float s)
    {
        float opacity = c.Opacity;
        foreach (var sh in shapes)
        {
            c.Opacity = opacity * sh.Extra.Y;
            if (c.Opacity <= 0.01f) continue;
            Raised(c, new Box(sh.Rect.X, sh.Rect.Y, sh.Rect.Z, sh.Rect.W), sh.Geometry.X, 5 * s, 14 * s, dark: 0.5f, light: 0.45f);
        }
        c.Opacity = opacity;
    }

    /// <summary>A groove pressed into the surface (a divider): a dark line with a light one beside it.</summary>
    public static void Groove(Canvas c, System.Numerics.Vector2 a, System.Numerics.Vector2 b, float s)
    {
        bool ink = c.DarkInk;
        c.DarkInk = false;
        var side = new System.Numerics.Vector2(1.2f * s, 0);
        c.Line(a, b, new Color4(Dark.R, Dark.G, Dark.B, 0.7f), 1.4f * s);
        c.Line(a + side, b + side, new Color4(1, 1, 1, 0.95f), 1.2f * s);
        c.DarkInk = ink;
    }

    /// <summary>Each of the stack's rectangles adds a little, so together they fade from <paramref name="opacity"/> at the edge to nothing <paramref name="blur"/> beyond it.</summary>
    static float Layer(float opacity) => 1 - MathF.Pow(1 - opacity, 1f / Steps);

    static void Shadow(Canvas c, Box b, float radius, float offset, float blur, Color4 color, float opacity)
    {
        var layer = new Color4(color.R, color.G, color.B, Layer(opacity));
        for (int i = 1; i <= Steps; i++)
        {
            float grow = blur * i / Steps;
            c.FillRoundRect(b.X + offset - grow, b.Y + offset - grow, b.W + 2 * grow, b.H + 2 * grow, radius + grow, layer);
        }
    }

    /// <summary>
    /// A shadow inside the shape (the caller clips to it): everything outside the shape moved by
    /// <paramref name="offset"/> and shrunk a little more for each layer, so it's darkest along the edges the
    /// offset moves away from and fades inward. A wide stroke round the moved, shrunk outline covers exactly that.
    /// </summary>
    static void Inner(Canvas c, Box b, float radius, float offset, float blur, Color4 color, float opacity)
    {
        var layer = new Color4(color.R, color.G, color.B, Layer(opacity));
        float wide = 2 * (MathF.Abs(offset) + blur) + 4;
        for (int i = 0; i < Steps; i++)
        {
            float shrink = blur * i / Steps;
            var inner = new Box(b.X + offset + shrink, b.Y + offset + shrink, b.W - 2 * shrink, b.H - 2 * shrink);
            if (inner.W <= 0 || inner.H <= 0) break;
            float r = MathF.Max(0, radius - shrink) + wide / 2;
            c.StrokeRoundRect(inner.X - wide / 2, inner.Y - wide / 2, inner.W + wide, inner.H + wide, r, layer, wide);
        }
    }
}
