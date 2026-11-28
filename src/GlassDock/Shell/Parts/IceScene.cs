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
    public override bool Visible => dock.Rink.HasScene;
    public override Box Bounds => dock.Rink.SceneBounds;
    public override IEnumerable<Box> HitAreas => dock.Rink.SceneAreas;
    public override void CollectGlass(List<GlassShape> shapes) => dock.Rink.CollectGlass(shapes);
    public override void Draw(Canvas c) => dock.Rink.DrawScene(c);
    // The Dock moves the animals on (it knows where the ice is); this window only shows them.
    public override bool Tick(float dt) => dock.Rink.AnimalsMoved || dock.Rink.IceChanged;
}
