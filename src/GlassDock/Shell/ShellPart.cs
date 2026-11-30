using System.Numerics;
using GlassDock.Core;
using GlassDock.Graphics;

namespace GlassDock.Shell;

/// <summary>
/// One piece of the shell with its own window (top bar, Dock, a pull-down panel,
/// the app launcher). Everything is laid out in monitor pixels; the host moves
/// the window to <see cref="Bounds"/> and translates drawing into it.
/// </summary>
public abstract class ShellPart
{
    protected ShellContext Ctx { get; }
    protected float S => Ctx.S;

    protected ShellPart(ShellContext ctx) => Ctx = ctx;

    /// <summary>The window rectangle, in monitor pixels.</summary>
    public abstract Box Bounds { get; }
    public virtual bool Visible => true;
    /// <summary>Popups take keyboard focus and close when they lose it.</summary>
    public virtual bool Activatable => false;
    /// <summary>Lives on the desktop, under every window (desktop folders), instead of always on top.</summary>
    public virtual bool OnDesktop => false;
    /// <summary>Another window that must stay right under this part's window (Task view's wallpaper), or 0.</summary>
    public virtual nint UnderCompanion => 0;
    /// <summary>Another window that must stay right above this part's window (live thumbnails), or 0.</summary>
    public virtual nint Companion => 0;
    /// <summary>Areas that take mouse input; the rest of the window lets clicks through.</summary>
    public virtual IEnumerable<Box> HitAreas => [Bounds];
    /// <summary>
    /// The window's region follows <see cref="HitAreas"/> at once, every frame, not at most 20 times a second:
    /// for a part whose window stays put while what's drawn in it moves (the region clips the drawing too).
    /// </summary>
    public virtual bool QuickRegion => false;

    /// <summary>Set when the part needs a new frame.</summary>
    public bool Dirty { get; set; } = true;

    public abstract void CollectGlass(List<GlassShape> shapes);
    /// <summary>In the soft style its glass is drawn as soft surfaces (not for the full-screen pages, which stay frosted).</summary>
    public virtual bool SoftSurfaces => true;
    public abstract void Draw(Canvas c);

    /// <summary>Advances animations; returns true while something still moves.</summary>
    public virtual bool Tick(float dt) => false;

    public virtual void OnPointerMove(Vector2 p) { }
    public virtual void OnPointerLeave() { }
    /// <summary>Return true to keep receiving moves until release (dragging a slider).</summary>
    public virtual bool OnPointerDown(Vector2 p) => false;
    public virtual void OnPointerUp(Vector2 p) { }
    /// <summary>The window lost the mouse it kept (from OnPointerDown) before the button came up.</summary>
    public virtual void OnCaptureLost() { }
    public virtual void OnRightClick(Vector2 p) { }
    /// <summary>A click of the middle button (the wheel).</summary>
    public virtual void OnMiddleClick(Vector2 p) { }
    /// <summary>The right button went down (the click itself comes on its release, <see cref="OnRightClick"/>).</summary>
    public virtual void OnRightDown(Vector2 p) { }
    public virtual void OnWheel(Vector2 p, int delta) { }
    public virtual void OnChar(char ch) { }
    public virtual void OnKey(int vk) { }

    /// <summary>
    /// How bright a piece of glass looks over what's behind it (0..1): the backdrop under
    /// <paramref name="area"/>, after the glass's tint and its brightness cap (see Glass.hlsl).
    /// Used to pick dark or white text (Canvas.DarkInk).
    /// </summary>
    protected float GlassBrightness(Box area, float tintAlpha = 0.08f, float legibility = 1)
    {
        if (Ctx.Soft && SoftSurfaces) return SoftUI.Brightness;   // a soft surface is its own colour, whatever is behind it
        float l = Ctx.Backdrop.At(area) * (1 - tintAlpha) + 0.1f * tintAlpha;
        if (legibility > 0)
        {
            float cap = 1 + (0.66f - 1) * legibility, knee = cap * 0.6f;
            if (l > knee) l = knee + (cap - knee) * (1 - MathF.Exp(-(l - knee) / (cap - knee)));
        }
        return l;
    }
}

/// <summary>
/// A pull-down panel: unfolds straight down from the top bar's bottom edge with a
/// springy stretch and folds back up when closed. It never moves sideways or rises
/// over the bar, so the bar's text next to it stays visible. The panel's tiles are
/// separate pieces of glass. A pop-up from the Dock (FromBottom) unfolds upward instead.
/// </summary>
public abstract class PanelPart : ShellPart
{
    Spring progress = new(0, 0.5f, 0.72f, 0.0005f);
    protected float Progress => Math.Clamp(progress.Value, 0, 1.2f);
    public bool IsOpen => progress.Target > 0;

    protected PanelPart(ShellContext ctx) : base(ctx) { }

    /// <summary>The panel's content area (tiles), in monitor pixels.</summary>
    protected abstract Box Content { get; }
    /// <summary>Unfolds up from its bottom edge (a pop-up above the Dock) instead of down from its top.</summary>
    protected virtual bool FromBottom => false;
    float Edge => FromBottom ? Content.Bottom : Content.Y;
    public override Box Bounds => Content.Inflate(30 * S);
    // The window region also clips drawing: nothing of the panel (shadows included) past the edge it unfolds from.
    public override IEnumerable<Box> HitAreas => FromBottom
        ? [new Box(Bounds.X, Bounds.Y, Bounds.W, Content.Bottom - Bounds.Y)]
        : [new Box(Bounds.X, Content.Y, Bounds.W, Bounds.Bottom - Content.Y)];
    public override bool Visible => progress.Target > 0 || progress.Value > 0.01f;
    public override bool Activatable => true;

    public void Open() { progress.Target = 1; OnOpened(); Dirty = true; }
    public void Close() { progress.Target = 0; Dirty = true; }
    protected virtual void OnOpened() { }

    public override bool Tick(float dt) => progress.Step(dt);

    // Vertical only: the content is stretched away from the edge it unfolds from.
    float StretchY => 0.5f + 0.5f * Progress;

    /// <summary>Where a tile is drawn this frame: it grows from the panel's edge.</summary>
    protected Box Animated(Box b)
    {
        float top = Edge, sy = StretchY;
        return new Box(b.X, top + (b.Y - top) * sy, b.W, b.H * sy);
    }

    /// <summary>The same transform for text and icons.</summary>
    protected Matrix3x2 ContentTransform
    {
        get
        {
            float top = Edge;
            return Matrix3x2.CreateTranslation(0, -top) * Matrix3x2.CreateScale(1, StretchY) * Matrix3x2.CreateTranslation(0, top);
        }
    }

    public sealed override void Draw(Canvas c)
    {
        var saved = c.Context.Transform;
        c.Context.Transform = ContentTransform * saved;
        c.Opacity = Math.Clamp(Progress * 1.4f - 0.2f, 0, 1);
        c.Moving = MathF.Abs(progress.Value - 1) > 0.0005f;   // sharp, pixel-snapped text only once it's at rest
        c.DarkInk = Ink.IsLight(GlassBrightness(Content));   // dark text when the glass is light behind
        DrawContent(c);
        c.DarkInk = false;
        c.Moving = false;
        c.Opacity = 1;
        c.Context.Transform = saved;
    }

    protected abstract void DrawContent(Canvas c);

    protected void AddTile(List<GlassShape> shapes, Box tile, GlassStyle style, float radius)
    {
        var a = Animated(tile);
        shapes.Add(GlassShape.Create(a.X, a.Y, a.W, a.H, MathF.Min(radius, a.H / 2), style));
    }
}
