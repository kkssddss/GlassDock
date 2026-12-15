using System.Numerics;
using GlassDock.Graphics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// The Dock's ice and the animals on it, in a window of their own right over the Dock: the ice is
/// glass (it's redrawn when what's behind it changes, this small window rather than the Dock), and
/// the animals move often (only they are redrawn, never the Dock with all its icons). Clicks go
/// straight through it to the Dock (see the host: it answers HTTRANSPARENT).
/// </summary>
public sealed class IceScene(ShellContext ctx, Dock dock) : ShellPart(ctx)
{
    // When the Dock hides, the scene falls after it (Dock.SceneDrop below its place). Its window then reaches down
    // to the screen's bottom all along, so it never moves or changes size on the way: only its region does.
    public override bool Visible => dock.Rink.HasScene && !dock.SceneGone;
    public override Box Bounds
    {
        get
        {
            var b = dock.Rink.SceneBounds;
            if (!Ctx.Config.Dock.AutoHide && !dock.SceneMoving) return b;
            return new Box(b.X, b.Y, b.W, MathF.Max(b.H, Ctx.Height - b.Y));
        }
    }
    public override IEnumerable<Box> HitAreas
    {
        get
        {
            if (!dock.SceneMoving) return dock.Rink.SceneAreas;
            // On the move: the whole scene where it is now, with room for a frame or two (clicks go through it anyway).
            var b = dock.Rink.SceneBounds;
            float lead = 48 * S;
            return [new Box(b.X, b.Y + dock.SceneDrop - lead, b.W, b.H + 2 * lead)];
        }
    }
    public override bool QuickRegion => dock.SceneMoving;
    public override void CollectGlass(List<GlassShape> shapes)
    {
        int first = shapes.Count;
        dock.Rink.CollectGlass(shapes);
        float y = dock.SceneDrop;
        if (y == 0) return;
        for (int i = first; i < shapes.Count; i++)
        {
            var g = shapes[i];
            g.Rect.Y += y;
            shapes[i] = g;
        }
    }
    public override void Draw(Canvas c)
    {
        float y = dock.SceneDrop;
        if (y == 0) { dock.Rink.DrawScene(c); return; }
        var saved = c.Context.Transform;
        c.Context.Transform = Matrix3x2.CreateTranslation(0, y) * saved;
        try { dock.Rink.DrawScene(c); }
        finally { c.Context.Transform = saved; }
    }
    // The Dock moves the animals on (it knows where the ice is); this window only shows them.
    public override bool Tick(float dt) => dock.Rink.AnimalsMoved || dock.Rink.IceChanged || dock.SceneMoving;
}
