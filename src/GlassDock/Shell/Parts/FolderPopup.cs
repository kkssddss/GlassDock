using System.Numerics;
using GlassDock.Apps;
using GlassDock.Graphics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// A desktop folder opened from the Dock's folder section: the folder's tree growing up
/// from its icon (see FolderTree), above everything. The Dock opens it when the pointer
/// rests on the folder (under a second) or on a click; it stays open while the pointer
/// wanders through it, and anything clicked outside closes it.
/// </summary>
public sealed class FolderPopup : ShellPart
{
    readonly FolderTree tree;
    Func<Box>? anchor, iconArea;
    int version = -1;

    public FolderPopup(ShellContext ctx) : base(ctx) => tree = new FolderTree(ctx) { Up = true };

    /// <summary>The open group's name, or null.</summary>
    public string? Group => tree.Group;

    /// <param name="at">Where the folder's icon is at rest (the tree hangs from it, following it while open).</param>
    /// <param name="icon">Where the icon is drawn right now: a click there is the Dock's (it toggles the tree), not a click outside.</param>
    public void Open(string group, List<DesktopItem> items, Func<Box> at, Func<Box> icon)
    {
        anchor = at;
        iconArea = icon;
        tree.Anchor = at();
        tree.Open(group, items);
        Dirty = true;
    }

    /// <summary>For screenshots: the first folder in it opened too.</summary>
    public void OpenFirstFolder() => tree.OpenFirstFolder();

    public void Close()
    {
        tree.Close();
        Dirty = true;
    }

    public override bool Visible => tree.Showing;
    public override Box Bounds => tree.Showing && tree.Extent() is { W: > 0 } e ? e.Inflate(28 * S) : new Box(0, 0, 1, 1);
    public override IEnumerable<Box> HitAreas => tree.Areas();

    public override void CollectGlass(List<GlassShape> shapes) => tree.CollectGlass(shapes);
    public override void Draw(Canvas c) => tree.Draw(c, GlassBrightness);

    public override bool Tick(float dt)
    {
        if (Ctx.DesktopGroups.Version != version)
        {
            version = Ctx.DesktopGroups.Version;
            tree.Follow(Ctx.DesktopGroups.Groups);
            Dirty = true;
        }
        if (tree.IsOpen && anchor is not null) tree.Anchor = anchor();
        // A click anywhere but the tree (or the folder's own icon, which toggles it) closes it.
        GlobalClicks.Listen(this, tree.IsOpen && !Ctx.Offscreen);
        foreach (var click in GlobalClicks.Take(this))
        {
            var p = click - new Vector2(Ctx.Origin.X, Ctx.Origin.Y);
            if (tree.IsOpen && !tree.Contains(p) && !tree.Anchor.Contains(p) && iconArea?.Invoke().Contains(p) != true) Close();
        }
        return tree.Tick(dt);
    }

    public override void OnPointerMove(Vector2 p) { if (tree.PointerMove(p)) Dirty = true; }
    public override void OnPointerLeave() { tree.PointerLeave(); Dirty = true; }
    public override void OnPointerUp(Vector2 p) { if (tree.Click(p)) Dirty = true; }

    public override void OnRightClick(Vector2 p)
    {
        if (!tree.RightClick(p)) Ctx.ShowMenu([(Strings.OpenInExplorer, () => AppLauncher.Open(DesktopFiles.Roots.First())), (Strings.DesktopSettings, Ctx.OpenDesktopSettings)]);
    }

}
