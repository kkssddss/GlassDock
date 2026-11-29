using GlassDock.Graphics;
using Vortice.Mathematics;

namespace GlassDock.Shell;

/// <summary>
/// Neumorphism ("soft UI"): surfaces the colour of what they lie on, raised out of it by two soft shadows,
/// a dark one to the bottom right and a light one to the top left, as if lit from the top left; or pressed
/// into it, the same two shadows falling inside instead. A soft shadow is a stack of rounded rectangles, each
/// a little larger and as faint, which together fade out like a blur.
///
/// Two tones (light grey, or dark for dark wallpapers) and a depth (how strongly things rise), from the
/// settings (see <see cref="Use"/>).
/// </summary>
public static class SoftUI
{
    // The light tone: a neutral mid grey (#CCCCCF), its shadow a deep grey and its highlight a light grey, not white (which glares).
    static readonly Color4 LightSurface = new(0.8f, 0.8f, 0.81f, 1), LightShade = new(0.5f, 0.5f, 0.53f, 1), LightGlow = new(0.93f, 0.93f, 0.94f, 1);
    static readonly Color4 DarkSurface = new(0.18f, 0.196f, 0.224f, 1), DarkShade = new(0.1f, 0.11f, 0.125f, 1), DarkGlow = new(0.27f, 0.29f, 0.33f, 1);
    /// <summary>Text on the light tone: a charcoal, a little softer than black.</summary>
    static readonly Color4 Slate = new(0.12f, 0.12f, 0.13f, 1);

    /// <summary>The surface, the shadow away from the light and the highlight toward it, in the tone chosen.</summary>
    public static Color4 Surface { get; private set; } = LightSurface;
    static Color4 Shade = LightShade, Glow = LightGlow;
    static float depth = 1;
    /// <summary>The dark tone: light text on it.</summary>
    public static bool DarkTone { get; private set; }
    /// <summary>For what's on: a calm blue; a quieter mark: grey-blue.</summary>
    public static readonly Color4 Accent = new(0.29f, 0.56f, 0.89f, 1), Mark = new(0.38f, 0.38f, 0.41f, 1);

    const int Steps = 8;

    /// <summary>Takes the tone and depth from the settings; in the soft style's light tone, dark text is slate.</summary>
    public static void Use(Core.DockSettings d)
    {
        DarkTone = d.SoftTone == "dark";
        depth = Math.Clamp(d.SoftDepth, 0, 1.5f);
        Surface = DarkTone ? DarkSurface : LightSurface;
        Shade = DarkTone ? DarkShade : LightShade;
        Glow = DarkTone ? DarkGlow : LightGlow;
        Canvas.DarkText = d.Style == "soft" ? Slate : Canvas.PlainDarkText;
    }

    /// <summary>How light a soft surface is, for picking its text colour.</summary>
    public static float Brightness => DarkTone ? 0.2f : 0.9f;

    /// <summary>
    /// A surface raised out of the one under it: its two shadows outside it (<paramref name="dark"/> and
    /// <paramref name="light"/>: how strong each is), then itself, a hint lighter at the top.
    /// </summary>
    public static void Raised(Canvas c, Box b, float radius, float offset, float blur, float dark = 0.85f, float light = 0.95f, bool pressed = false)
    {
        if (pressed) { Pressed(c, b, radius, offset, blur); return; }
        bool ink = c.DarkInk;
        c.DarkInk = false;   // the shadows' white must stay white
        if (depth > 0.02f)
        {
            float k = MathF.Min(1, depth);
            Shadow(c, b, radius, offset * depth, blur * depth, Shade, dark * k);
            Shadow(c, b, radius, -offset * depth, blur * depth, Glow, light * k);
        }
        c.FillRoundRectShaded(b.X, b.Y, b.W, b.H, radius, Canvas.Lighter(Surface, DarkTone ? 0.05f : 0.12f), Canvas.Darker(Surface, 0.03f));
        c.DarkInk = ink;
    }

    /// <summary>A surface pressed into the one under it: a little darker, with the two shadows falling inside its edges.</summary>
    public static void Pressed(Canvas c, Box b, float radius, float offset, float blur)
    {
        bool ink = c.DarkInk;
        c.DarkInk = false;
        c.FillRoundRect(b.X, b.Y, b.W, b.H, radius, Canvas.Darker(Surface, 0.05f));
        if (depth > 0.02f)
        {
            using var shape = c.RoundedShape(b.X, b.Y, b.W, b.H, radius);
            c.PushClip(shape);
            float k = MathF.Min(1, depth);
            Inner(c, b, radius, offset * depth, blur * depth, Shade, 0.9f * k);
            Inner(c, b, radius, -offset * depth, blur * depth, Glow, 0.9f * k);
            c.PopClip();
        }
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
            Raised(c, new Box(sh.Rect.X, sh.Rect.Y, sh.Rect.Z, sh.Rect.W), sh.Geometry.X, 5 * s, 9 * s, dark: 0.55f, light: 0.25f);
        }
        c.Opacity = opacity;
    }

    /// <summary>A groove pressed into the surface (a divider): a dark line with a light one beside it.</summary>
    public static void Groove(Canvas c, System.Numerics.Vector2 a, System.Numerics.Vector2 b, float s)
    {
        bool ink = c.DarkInk;
        c.DarkInk = false;
        var side = new System.Numerics.Vector2(1.2f * s, 0);
        c.Line(a, b, new Color4(Shade.R, Shade.G, Shade.B, 0.7f), 1.4f * s);
        c.Line(a + side, b + side, new Color4(Glow.R, Glow.G, Glow.B, 0.95f), 1.2f * s);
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
