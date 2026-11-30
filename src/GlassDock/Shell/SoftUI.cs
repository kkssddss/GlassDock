using GlassDock.Graphics;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace GlassDock.Shell;

/// <summary>
/// Neumorphism ("soft UI"): buttons the colour of what they lie on, raised out of it by two soft shadows, a
/// dark one to the bottom right and a light one to the top left, as if lit from the top left; or pressed into
/// it, the same two shadows falling inside instead. A soft shadow is a stack of rounded rectangles, each a
/// little larger and as faint, which together fade out like a blur.
///
/// What lies on the desktop itself (the Dock's slab, the panels, the labels) has no shadows: on a wallpaper
/// rather than its own grey they only looked like dirt round it.
///
/// The look is the user's (see <see cref="Use"/>): a blue-white, light grey or dark tone, how white it is,
/// how much of the desktop shows through (frosted, like the glass), how strongly the buttons rise, and how
/// round things are.
/// </summary>
public static class SoftUI
{
    /// <summary>Text on the light tone: a charcoal, a little softer than black; on the blue-white one, a dark slate.</summary>
    static readonly Color4 Charcoal = new(0.12f, 0.12f, 0.13f, 1), Slate = new(0.2f, 0.24f, 0.34f, 1);

    /// <summary>The tones, in the order the settings offer them: a pale blue-white, a light grey, a dark one.</summary>
    public static readonly string[] Tones = ["blue", "light", "dark"];
    public static int ToneIndex(string tone) => Math.Max(0, Array.IndexOf(Tones, tone));

    /// <summary>The surface, the shadow away from the light and the highlight toward it, in the tone chosen.</summary>
    public static Color4 Surface { get; private set; } = new(0.79f, 0.79f, 0.8f, 1);
    static Color4 Shade = new(0.5f, 0.5f, 0.53f, 1), Glow = new(0.93f, 0.93f, 0.94f, 1);
    static float depth = 1;
    /// <summary>See-through text on the surface: the surface's own colour, its upper edges in shadow and its lower ones lit, as if pressed in.</summary>
    public static Canvas.TextLook CarvedText => new(Canvas.Darker(Surface, 0.07f), true, Glow, Shade);
    /// <summary>The tone chosen (see <see cref="Tones"/>).</summary>
    public static string Tone { get; private set; } = "blue";
    /// <summary>The dark tone: light text on it.</summary>
    public static bool DarkTone => Tone == "dark";
    static bool BlueTone => Tone == "blue";
    /// <summary>How much of the desktop shows through the surfaces (0 solid, at most 0.8).</summary>
    public static float Clear { get; private set; }
    /// <summary>How round corners are, as a share of a button's size: from almost square (0.05) to round (0.5).</summary>
    public static float Corner { get; private set; } = 0.2f;
    /// <summary>A slider's filled part: dark on the light tone, light on the dark one.</summary>
    public static Color4 Filled => DarkTone ? new Color4(0.82f, 0.82f, 0.84f, 0.9f)
        : BlueTone ? new Color4(0.36f, 0.56f, 0.88f, 0.9f) : new Color4(0.22f, 0.22f, 0.24f, 0.85f);
    /// <summary>For what's on: a calm blue.</summary>
    public static readonly Color4 Accent = new(0.29f, 0.56f, 0.89f, 1);
    /// <summary>A quieter mark (a running app's dot): grey, or on the blue-white tone a soft blue.</summary>
    public static Color4 Mark => BlueTone ? new Color4(0.45f, 0.62f, 0.92f, 1) : new Color4(0.38f, 0.38f, 0.41f, 1);

    const int Steps = 8;

    /// <summary>Takes the look from the settings; in the soft style's light tone, dark text is charcoal.</summary>
    public static void Use(Core.DockSettings d)
    {
        Tone = Tones.Contains(d.SoftTone) ? d.SoftTone : "blue";
        depth = Math.Clamp(d.SoftDepth, 0, 1.5f);
        Clear = Math.Clamp(d.SoftClear, 0, 0.8f);
        Corner = 0.05f + 0.45f * Math.Clamp(d.SoftRound, 0, 1);
        // how white: the light tone from a mid grey to nearly white, the dark one from nearly black to a slate
        float white = Math.Clamp(d.SoftLight, 0, 1);
        if (BlueTone)
        {
            // a pale white with a little blue in it, lit by pure white and shaded a blue-grey (#A6ABBD in the middle)
            float b = 0.885f + 0.09f * white;
            Surface = new Color4(b - 0.035f, b - 0.02f, b + 0.015f, 1);
            Shade = new Color4(b - 0.25f, b - 0.23f, b - 0.16f, 1);
            Glow = new Color4(1, 1, 1, 1);
        }
        else
        {
            float v = DarkTone ? 0.1f + 0.22f * white : 0.62f + 0.34f * white;
            Surface = new Color4(v, v, v + 0.012f, 1);
            Shade = DarkTone ? new Color4(v * 0.55f, v * 0.55f, v * 0.6f, 1) : new Color4(v - 0.29f, v - 0.29f, v - 0.27f, 1);
            Glow = DarkTone ? new Color4(v + 0.09f, v + 0.09f, v + 0.1f, 1) : new Color4(MathF.Min(1, v + 0.14f), MathF.Min(1, v + 0.14f), MathF.Min(1, v + 0.15f), 1);
        }
        Canvas.DarkText = d.Style != "soft" ? Canvas.PlainDarkText : BlueTone ? Slate : Charcoal;
    }

    /// <summary>How light a soft surface is, for picking its text colour.</summary>
    public static float Brightness => Surface.R;

    static Color4 WithAlpha(Color4 c, float a) => new(c.R, c.G, c.B, a);

    /// <summary>
    /// A button raised out of the surface under it: its two shadows outside it (<paramref name="dark"/> and
    /// <paramref name="light"/>: how strong each is), then itself, a hint lighter at the top. When the surfaces
    /// are see-through, the shadows are kept outside it so they don't show through.
    /// </summary>
    public static void Raised(Canvas c, Box b, float radius, float offset, float blur, float dark = 0.85f, float light = 0.95f, bool pressed = false)
    {
        if (pressed) { Pressed(c, b, radius, offset, blur); return; }
        bool ink = c.DarkInk;
        c.DarkInk = false;   // the shadows' white must stay white
        if (depth > 0.02f && (dark > 0 || light > 0))
        {
            float k = MathF.Min(1, depth), o = offset * depth, bl = blur * depth;
            ID2D1Geometry? outside = null;
            if (Clear > 0.01f)
            {
                float reach = MathF.Abs(o) + bl + 2;
                using var shape = c.RoundedShape(b.X, b.Y, b.W, b.H, radius);
                outside = c.Outside(b.X - reach, b.Y - reach, b.W + 2 * reach, b.H + 2 * reach, shape);
                c.PushClip(outside);
            }
            Shadow(c, b, radius, o, bl, Shade, dark * k);
            Shadow(c, b, radius, -o, bl, Glow, light * k);
            if (outside is not null) { c.PopClip(); outside.Dispose(); }
        }
        Fill(c, b, radius);
        c.DarkInk = ink;
    }

    /// <summary>The surface itself: a hint lighter at the top, as see-through as the user wants.</summary>
    static void Fill(Canvas c, Box b, float radius)
    {
        float a = 1 - Clear;
        c.FillRoundRectShaded(b.X, b.Y, b.W, b.H, radius, WithAlpha(Canvas.Lighter(Surface, DarkTone ? 0.05f : 0.12f), a), WithAlpha(Canvas.Darker(Surface, 0.03f), a));
    }

    /// <summary>A button pressed into the surface under it: a little darker, with the two shadows falling inside its edges.</summary>
    public static void Pressed(Canvas c, Box b, float radius, float offset, float blur)
    {
        bool ink = c.DarkInk;
        c.DarkInk = false;
        c.FillRoundRect(b.X, b.Y, b.W, b.H, radius, WithAlpha(Canvas.Darker(Surface, 0.05f), 1 - Clear));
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
    /// The soft style in place of glass: each of a part's glass shapes drawn as a plain surface, its corners as
    /// round as the user wants, with no shadows round it (it lies on the desktop). A shape fading in or out
    /// fades too.
    /// </summary>
    public static void Surfaces(Canvas c, IReadOnlyList<GlassShape> shapes, float s)
    {
        float opacity = c.Opacity;
        bool ink = c.DarkInk;
        c.DarkInk = false;
        foreach (var sh in shapes)
        {
            c.Opacity = opacity * sh.Extra.Y;
            if (c.Opacity <= 0.01f) continue;
            var b = new Box(sh.Rect.X, sh.Rect.Y, sh.Rect.Z, sh.Rect.W);
            Fill(c, b, Rounded(sh));
        }
        c.Opacity = opacity;
        c.DarkInk = ink;
    }

    /// <summary>A glass shape's corners as round as the user wants (0.2: the corners the shapes were drawn for).</summary>
    static float Rounded(GlassShape sh) => MathF.Min(MathF.Min(sh.Rect.Z, sh.Rect.W) / 2, sh.Geometry.X * Corner / 0.2f);

    /// <summary>
    /// For see-through surfaces: the glass shapes made plain frosted glass (no bending, rims, tint or shadow),
    /// to lie under the soft surfaces so what shows through them is blurred, as through the glass.
    /// </summary>
    public static GlassShape[] Frosted(IReadOnlyList<GlassShape> shapes)
    {
        var frosted = new GlassShape[shapes.Count];
        for (int i = 0; i < shapes.Count; i++)
        {
            var sh = shapes[i];
            sh.Geometry.X = Rounded(sh);
            sh.Geometry.Z = 0;   // refraction
            sh.Geometry.W = 0;   // dispersion
            sh.Surface = new System.Numerics.Vector4(1, 0, 0, 0);   // frost; no rim light, no shadow
            sh.Tint = default;
            frosted[i] = sh;
        }
        return frosted;
    }

    /// <summary>A groove pressed into the surface (a divider): a dark line with a light one beside it.</summary>
    public static void Groove(Canvas c, System.Numerics.Vector2 a, System.Numerics.Vector2 b, float s)
    {
        bool ink = c.DarkInk;
        c.DarkInk = false;
        var side = new System.Numerics.Vector2(1.2f * s, 0);
        c.Line(a, b, WithAlpha(Shade, 0.7f), 1.4f * s);
        c.Line(a + side, b + side, WithAlpha(Glow, 0.95f), 1.2f * s);
        c.DarkInk = ink;
    }

    /// <summary>Each of the stack's rectangles adds a little, so together they fade from <paramref name="opacity"/> at the edge to nothing <paramref name="blur"/> beyond it.</summary>
    static float Layer(float opacity) => 1 - MathF.Pow(1 - opacity, 1f / Steps);

    static void Shadow(Canvas c, Box b, float radius, float offset, float blur, Color4 color, float opacity)
    {
        if (opacity <= 0) return;
        var layer = WithAlpha(color, Layer(opacity));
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
        var layer = WithAlpha(color, Layer(opacity));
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
