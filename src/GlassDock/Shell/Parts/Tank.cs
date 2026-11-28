using System.Numerics;
using GlassDock.Graphics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// The aquarium behind the Dock (the "aquarium" style), in a window of its own under the Dock's:
/// only it is redrawn as the fish swim, never the Dock with its icons. It's the sea with DAVE THE
/// DIVER's fish when that art was built in (<see cref="DaveSea"/>), else the drawn tank
/// (<see cref="Aquarium"/>). A click in the water startles the fish near it.
/// </summary>
public sealed class Tank(ShellContext ctx, Dock dock) : ShellPart(ctx)
{
    readonly ITankScene aquarium = DaveDive.Available ? new DaveDive() : DaveSea.Available ? new DaveSea() : new Aquarium();

    /// <summary>How bright the tank is behind the Dock, or null when it isn't showing (see <see cref="ShellContext.SceneLight"/>): its whole loop's average when it moves, so the Dock's ink never flickers.</summary>
    public float? LightAt(Box box) => Visible ? aquarium.AverageLight ?? aquarium.LightAt(box) : null;

    public override bool Visible => dock.TankBox is not null;
    public override Box Bounds => dock.TankBox is not null ? aquarium.Area : new Box(0, 0, 1, 1);
    public override IEnumerable<Box> HitAreas => dock.TankBox is not null ? aquarium.Covered : [];
    public override void CollectGlass(List<GlassShape> shapes) { }
    public override void Draw(Canvas c) => aquarium.Draw(c);
    public override bool Tick(float dt) => dock.TankBox is { } box && aquarium.Tick(dt, Ctx.Canvas, box, S);

    public override bool OnPointerDown(Vector2 p)
    {
        aquarium.Poke(p);
        return false;
    }
}
