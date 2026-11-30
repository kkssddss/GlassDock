using System.Numerics;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// The desktop folders when they're set to live on the desktop (by default they're a
/// section of the Dock instead): the desktop's files sorted by type into a few glass
/// folders in a row at the top left (Windows' own icons are hidden), in a window that
/// stays on the desktop under every other window. Resting the pointer on a folder opens
/// it as a tree growing down (see FolderTree), which goes again a moment after the
/// pointer has left the folders and the tree; a click opens it to stay, until something
/// outside is clicked. The folders can be dragged, and so can the files and folders in
/// the tree (out, as from Explorer); right-click for the desktop folder and the settings.
/// </summary>
public sealed class DesktopFolders : ShellPart
{
    readonly FolderTree tree;
    int version = -1;
    int hoverTile = -1;
    int closedByClick = -1;   // a folder closed with a click stays closed until the pointer leaves it
    float hoverTime;
    bool openedByHover;       // closes again once the pointer has left
    float away;
    // dragging the folders
    bool pressed, dragged;
    Vector2 pressAt, pressOffset;

    public DesktopFolders(ShellContext ctx) : base(ctx) => tree = new FolderTree(ctx) { Up = false };

    DesktopSettings Set => Ctx.Config.Desktop;
    List<(string Name, List<DesktopItem> Items)> Groups => Ctx.DesktopGroups.Groups;
    bool OnTheDesktop => Set.Enabled && Set.Place == "desktop";
    public override bool OnDesktop => true;
    public override bool Visible => OnTheDesktop && Groups.Count > 0;

    float TileSize => 64 * S;
    float TilePitch => 92 * S;
    float LabelH => 22 * S;
    float HoverOpen => Math.Clamp(Set.HoverSeconds, 0.2f, 5);
    int OpenTile => tree.Group is { } g ? Groups.FindIndex(x => x.Name == g) : -1;

    Vector2 Home => new(
        Math.Clamp(28 * S + Set.X * S, 0, MathF.Max(0, Ctx.Width - Groups.Count * TilePitch)),
        Math.Clamp((Ctx.StatusInDock ? 0 : TopBar.Height(S)) + 22 * S + Set.Y * S, 0, Ctx.Height - TileSize - LabelH));

    Box TileBox(int i) => new(Home.X + i * TilePitch + (TilePitch - TileSize) / 2, Home.Y, TileSize, TileSize);
    Box LabelBox(int i) { var t = TileBox(i); return new Box(t.CenterX - TilePitch / 2, t.Bottom + 2 * S, TilePitch, LabelH); }
    Box TileArea(int i) { var t = TileBox(i); return new Box(t.CenterX - TilePitch / 2, t.Y, TilePitch, t.H + 2 * S + LabelH); }
    Box Row => new(Home.X, Home.Y, MathF.Max(1, Groups.Count * TilePitch), TileSize + LabelH + 2 * S);

    /// <summary>For screenshots: the first group that has a folder opened, and that folder.</summary>
    public void Preview()
    {
        Ctx.DesktopGroups.LoadNow(Set.Groups);
        int g = Groups.FindIndex(x => x.Items.Any(i => i.IsFolder));
        if (g < 0) g = 0;
        if (g >= Groups.Count) return;
        Open(g);
        tree.OpenFirstFolder();
    }

    void Open(int g, bool byHover = false)
    {
        openedByHover = byHover;
        away = 0;
        tree.Anchor = TileArea(g);
        tree.Open(Groups[g].Name, Groups[g].Items);
        Dirty = true;
    }

    // ---------- window ----------

    public override Box Bounds
    {
        get
        {
            var b = Row;
            if (tree.Showing) { var e = tree.Extent(); if (e.W > 0) b = Union(b, e); }
            return b.Inflate(28 * S);
        }
    }

    static Box Union(Box a, Box b)
    {
        float x = MathF.Min(a.X, b.X), y = MathF.Min(a.Y, b.Y);
        return new Box(x, y, MathF.Max(a.Right, b.Right) - x, MathF.Max(a.Bottom, b.Bottom) - y);
    }

    public override IEnumerable<Box> HitAreas
    {
        get
        {
            var areas = new List<Box>();
            for (int i = 0; i < Groups.Count; i++) areas.Add(TileArea(i).Inflate(6 * S));
            if (tree.Showing) areas.AddRange(tree.Areas());
            return areas;
        }
    }

    // ---------- glass and drawing ----------

    public override void CollectGlass(List<GlassShape> shapes)
    {
        var tileStyle = GlassStyle.Clear(S) with { ShadowOpacity = 0.16f, ShadowSize = 10 * S };
        for (int i = 0; i < Groups.Count && shapes.Count < 16; i++)
        {
            var t = TileBox(i);
            shapes.Add(GlassShape.Create(t.X, t.Y, t.W, t.H, 18 * S, tileStyle));
        }
        tree.CollectGlass(shapes);
    }

    public override void Draw(Canvas c)
    {
        int open = OpenTile;
        for (int i = 0; i < Groups.Count; i++)
        {
            var t = TileBox(i);
            if (i == open || i == hoverTile) c.FillRoundRect(t.X, t.Y, t.W, t.H, 18 * S, i == open ? new Color4(1, 1, 1, 0.22f) : Ink.Hover);
            Folder(c, Ctx, t, Groups[i].Items);
            // Resting on it: a thin bar fills up until it opens.
            if (i == hoverTile && i != open && hoverTime > 0.05f) Progress(c, t.X + 10 * S, t.Bottom - 7 * S, t.W - 20 * S, hoverTime / HoverOpen, S);
            var label = LabelBox(i);
            c.DarkInk = Ink.IsLight(GlassBrightness(label, 0, 0));
            c.Text($"{Groups[i].Name}  {Groups[i].Items.Count}", label.X, label.Y, label.W, label.H, 12 * S, Ink.Primary, FontWeight.SemiBold, TextAlignment.Center);
            c.DarkInk = false;
        }
        tree.Draw(c, GlassBrightness);
    }

    /// <summary>A folder's picture: what's inside in miniature, three by three, like an iOS folder.</summary>
    public static void Folder(Canvas c, ShellContext ctx, Box t, List<DesktopItem> items)
    {
        float pad = t.W * 0.15f, gap = t.W * 0.05f, cell = (t.W - 2 * pad - 2 * gap) / 3;
        for (int k = 0; k < Math.Min(9, items.Count); k++)
        {
            float x = t.X + pad + (k % 3) * (cell + gap), y = t.Y + pad + (k / 3) * (cell + gap);
            if (ctx.Icons.Get(items[k].Path, 96) is { } bitmap) c.Image(bitmap, x, y, cell, cell);
            else c.FillRoundRect(x, y, cell, cell, cell * 0.25f, Ink.Fill);
        }
    }

    public static void Progress(Canvas c, float x, float y, float w, float t, float s)
    {
        c.FillRoundRect(x, y, w, 3 * s, 1.5f * s, new Color4(1, 1, 1, 0.25f));
        c.FillRoundRect(x, y, MathF.Max(3 * s, w * Math.Clamp(t, 0, 1)), 3 * s, 1.5f * s, Ink.Blue);
    }

    // ---------- time ----------

    public override bool Tick(float dt)
    {
        bool moving = false;
        if (Ctx.DesktopGroups.Version != version)
        {
            version = Ctx.DesktopGroups.Version;
            tree.Follow(Groups);
            Dirty = true;
        }
        if (!OnTheDesktop) { if (tree.IsOpen) tree.Close(); return false; }
        if (OpenTile is int o and >= 0) tree.Anchor = TileArea(o);

        // Resting the pointer on a folder until it opens (and stays open).
        if (hoverTile >= 0 && hoverTile != OpenTile && hoverTile != closedByClick && !pressed)
        {
            hoverTime += dt;
            if (hoverTime >= HoverOpen) { Open(hoverTile, byHover: true); hoverTime = 0; }
            moving = true;
        }
        // Opened by resting on it: it goes a moment after the pointer has left the folders and the tree.
        if (tree.IsOpen && openedByHover && !pressed && !Ctx.MenuOpen())
        {
            if (HitAreas.Any(a => a.Contains(Ctx.Cursor))) away = 0;
            else if ((away += dt) > 0.4f) tree.Close();
        }
        // Pinned: a click anywhere else (another window, the empty desktop) closes it.
        GlobalClicks.Listen(this, tree.IsOpen && !Ctx.Offscreen);
        foreach (var click in GlobalClicks.Take(this))
        {
            var p = click - new Vector2(Ctx.Origin.X, Ctx.Origin.Y);
            if (tree.IsOpen && !HitAreas.Any(a => a.Contains(p))) tree.Close();
        }
        moving |= tree.Tick(dt);
        return moving;
    }

    // ---------- input ----------

    int TileAt(Vector2 p)
    {
        for (int i = 0; i < Groups.Count; i++) if (TileArea(i).Contains(p)) return i;
        return -1;
    }

    public override void OnPointerMove(Vector2 p)
    {
        if (pressed)
        {
            if (!dragged && Vector2.Distance(p, pressAt) > 5 * S) { dragged = true; tree.Close(); }
            if (dragged)
            {
                var off = pressOffset + (p - pressAt) / S;
                Set.X = off.X;
                Set.Y = MathF.Max(-TopBar.Height(S) / S, off.Y);
                Dirty = true;
            }
            return;
        }
        if (tree.DragOut(p) is string path) { FileDrag.Start(GlassWindow.HwndOf(this), path); Dirty = true; return; }
        int tile = TileAt(p);
        bool changed = tree.PointerMove(p);
        if (tile != hoverTile) { hoverTile = tile; hoverTime = 0; closedByClick = -1; changed = true; }
        if (changed) Dirty = true;
    }

    public override void OnPointerLeave()
    {
        if (pressed) return;
        hoverTile = -1;
        hoverTime = 0;
        closedByClick = -1;
        tree.PointerLeave();
        Dirty = true;
    }

    public override bool OnPointerDown(Vector2 p)
    {
        if (TileAt(p) < 0) return tree.PointerDown(p);   // a file or folder in the tree: it may be dragged out
        pressed = true;
        dragged = false;
        pressAt = p;
        pressOffset = new Vector2(Set.X, Set.Y);
        return true;   // keep the mouse: dragging moves the folders
    }

    public override void OnPointerUp(Vector2 p)
    {
        bool wasPressed = pressed, wasDrag = dragged;
        pressed = dragged = false;
        if (wasDrag) { Ctx.Store.Save(); Dirty = true; return; }
        if (wasPressed && TileAt(p) is int tile and >= 0)
        {
            // A click opens it right away (no waiting); on the open one, closes it.
            if (tile == OpenTile) { tree.Close(); closedByClick = tile; }
            else Open(tile);
            hoverTime = 0;
            Dirty = true;
            return;
        }
        if (tree.Click(p)) Dirty = true;
        tree.PointerUp();
    }

    /// <summary>The mouse went elsewhere while held: the folders stay where they were dragged to.</summary>
    public override void OnCaptureLost()
    {
        tree.PointerUp();
        if (!pressed) return;
        if (dragged) Ctx.Store.Save();
        pressed = dragged = false;
    }

    public override void OnRightClick(Vector2 p)
    {
        if (tree.RightClick(p)) return;
        Ctx.ShowMenu([
            (Strings.OpenInExplorer, () => AppLauncher.Open(DesktopFiles.Roots.First())),
            (Strings.FoldersToDock, () => { Set.Place = "dock"; tree.Close(); Ctx.Store.Save(); Ctx.ApplySettings(true); }),
            (Strings.DesktopToCorner, Set.X != 0 || Set.Y != 0 ? () => { Set.X = 0; Set.Y = 0; Ctx.Store.Save(); Dirty = true; } : null),
            (null, null),
            (Strings.DesktopSettings, Ctx.OpenDesktopSettings),
        ]);
    }

}
