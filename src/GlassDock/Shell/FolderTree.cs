using System.Numerics;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using GlassDock.Shell.Parts;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell;

/// <summary>
/// An opened group of desktop files, drawn as a family tree hanging from what opened it
/// (a folder in the Dock: the tree grows up; a folder on the desktop: it grows down).
/// The group's files and folders sit in a row on a sheet of glass, joined to the parent
/// by thin square lines: straight out to halfway, across, and straight into each one.
/// Resting the pointer on a folder in a row opens its own row further out; only the
/// last few rows show (three by default), so opening one more hides the row nearest the
/// parent behind a "‹ …" crumb that steps back.
///
/// Nothing pops: a row grows out of the item it belongs to, its sheet spreading from
/// there while its files fly out to their places one after another; a row that goes
/// (another folder opened, stepping back, closing) gathers back into its parent the same
/// way, and rows that have to make room glide there. A file or folder in it can be dragged
/// out, as from Explorer (see FileDrag). Used by FolderPopup (the Dock's folders), which
/// decides when it opens and closes.
/// </summary>
public sealed class FolderTree(ShellContext ctx)
{
    sealed class Level(string title, string? folder, List<DesktopItem> items)
    {
        public string Title = title;
        public string? Folder = folder;              // null for a group (it's the desktop itself)
        public List<DesktopItem> Items = items;
        public int Open = -1;                        // the folder whose row is next out
        public Spring Appear = new(0, 0.42f, 0.95f, 0.002f);
        public Spring X = new(0, 0.38f, 0.9f, 0.05f), Y = new(0, 0.38f, 0.9f, 0.05f);   // where the sheet is, gliding to Target
        public bool Placed;
        // laid out by Layout()
        public Box Target;
        public int Columns = 1;
        public List<int> Shown = [];                 // item indices; -1 = "n more…"
        public Level? Parent;                        // the row it hangs from (null: the folder or the crumb)
        public int ParentSlot = -1;
        public float Head;                           // the name across the top (Titled), or 0
        public string HeadText = "";
        public float HeadW;                          // HeadText measured, so Layout doesn't measure every frame
        public Box Sheet => new(X.Value, Y.Value, Target.W, Target.H);
    }

    readonly List<Level> levels = [];
    readonly List<Level> leaving = [];               // rows gathering back into their parent
    (int level, int index) hoverCell = (-1, -1);
    bool hoverCrumb;
    float hoverTime;
    Spring crumbIn = new(0, 0.3f, 1f, 0.002f);
    string crumbText = "";
    readonly FolderWatch watch = new();              // what is in the folders out, read again when it changes
    // a file or folder held down: dragged far enough, it's dragged out (see DragOut)
    (int level, int index) pressCell = (-1, -1);
    Vector2 pressAt;

    float S => ctx.S;
    DesktopSettings Set => ctx.Config.Desktop;

    /// <summary>Grows up from the anchor (from the Dock) instead of down (from the desktop).</summary>
    public bool Up { get; init; }
    /// <summary>
    /// The group's own row says which group it is across its top, with how many it holds. The Dock's folder
    /// icons have no names under them, and the name over a hovered icon gives way to the tree as it opens.
    /// </summary>
    public bool Titled { get; init; }
    /// <summary>What the tree hangs from: a folder icon (and its name).</summary>
    public Box Anchor { get; set; }
    /// <summary>The open group's name, or null.</summary>
    public string? Group { get; private set; }
    public bool IsOpen => Group is not null;
    public bool Showing => IsOpen || Drawn().Any();

    float CellW => 86 * S;
    float CellH => 78 * S;
    float SheetPad => 8 * S;
    float LinkH => 30 * S;
    float Margin => 16 * S;
    float HeadH => 24 * S;
    float HeadFont => 12 * S;
    float HoverChild => MathF.Min(0.45f, Math.Clamp(Set.HoverSeconds, 0.2f, 5));
    int MaxLevels => Math.Clamp(Set.Levels, 2, 6);
    int First => Math.Max(0, levels.Count - MaxLevels);
    float Away => Up ? -1 : 1;   // the direction the rows go

    // ---------- opening and closing ----------

    public void Open(string group, List<DesktopItem> items)
    {
        Leave(levels);   // another group's tree gathers back while this one grows
        levels.Clear();
        Group = group;
        levels.Add(new Level(group, null, items));
        hoverCell = (-1, -1);
    }

    /// <summary>For screenshots: the first folder in the group opened too, everything at rest.</summary>
    public void OpenFirstFolder()
    {
        if (levels.Count == 0) return;
        int f = levels[0].Items.FindIndex(i => i.IsFolder);
        if (f >= 0) OpenFolder(0, f);
        Layout();
        foreach (var l in levels) { l.Appear.Snap(1); l.X.Snap(l.Target.X); l.Y.Snap(l.Target.Y); }
        leaving.Clear();
    }

    void OpenFolder(int level, int index)
    {
        var item = levels[level].Items[index];
        if (!item.IsFolder) return;
        if (levels.Count > level + 1)
        {
            Leave(levels.Skip(level + 1));
            levels.RemoveRange(level + 1, levels.Count - level - 1);
        }
        levels[level].Open = index;
        levels.Add(new Level(item.Name, item.Path, DesktopFiles.List(item.Path, 300, Set.Groups)));
    }

    /// <summary>The crumb: the outermost row gathers back and the hidden one comes back out.</summary>
    void StepBack()
    {
        if (levels.Count <= 1) return;
        Leave([levels[^1]]);
        levels.RemoveAt(levels.Count - 1);
        levels[^1].Open = -1;
    }

    public void Close()
    {
        if (!IsOpen) return;
        Leave(levels);
        levels.Clear();
        Group = null;
        hoverCell = (-1, -1);
        hoverCrumb = false;
        pressCell = (-1, -1);
    }

    /// <summary>Rows on their way out: they keep where they are and gather back into their parent.</summary>
    void Leave(IEnumerable<Level> rows)
    {
        foreach (var l in rows.ToList())
        {
            if (l.Appear.Value < 0.01f) continue;
            float v = l.Appear.Value;
            l.Appear = new Spring(v, 0.24f, 1f, 0.002f) { Target = 0 };
            if (!leaving.Contains(l)) leaving.Add(l);
        }
    }

    /// <summary>The desktop changed: the open group follows (or the tree closes when the group is gone).</summary>
    public void Follow(IReadOnlyList<(string Name, List<DesktopItem> Items)> groups)
    {
        if (!IsOpen) return;
        int g = groups.ToList().FindIndex(x => x.Name == Group);
        if (g < 0) { Close(); return; }
        var top = levels[0];
        string? openPath = top.Open >= 0 && top.Open < top.Items.Count ? top.Items[top.Open].Path : null;
        top.Items = groups[g].Items;
        top.Open = openPath is null ? -1 : top.Items.FindIndex(i => i.Path == openPath);
        if (top.Open < 0 && levels.Count > 1)
        {
            Leave(levels.Skip(1));
            levels.RemoveRange(1, levels.Count - 1);
        }
    }

    // ---------- layout ----------

    bool HasCrumb => IsOpen && First > 0;

    Box Crumb
    {
        get
        {
            float w = MathF.Min(360 * S, ctx.Canvas.Measure(crumbText, 12 * S) + 28 * S), h = 26 * S;
            float x = Math.Clamp(Anchor.CenterX - w / 2, Margin, ctx.Width - w - Margin);
            float y = Up ? Anchor.Y - LinkH - h : Anchor.Bottom + LinkH;
            return new Box(x, y, w, h);
        }
    }

    /// <summary>Every row on screen: the shown ones, rows sliding out past the crumb, and rows gathering back.</summary>
    IEnumerable<Level> Drawn()
    {
        for (int k = 0; k < levels.Count; k++)
            if (k >= First || levels[k].Appear.Value > 0.01f) yield return levels[k];
        foreach (var l in leaving) yield return l;
    }

    /// <summary>
    /// Works out where the shown rows go: each centered on the item it came from (kept on
    /// screen), its cells in up to a few lines (the outermost row gets the most), within
    /// the room there is. Cell lines fill from the parent's side, so the lines reach the
    /// nearest cells. The sheets glide to these places.
    /// </summary>
    void Layout()
    {
        if (!IsOpen) return;
        if (HasCrumb) crumbText = "‹  " + string.Join(" › ", levels.Take(First).Select(l => l.Title));
        var rows = levels.Skip(First).ToList();
        float ax = Anchor.CenterX, ay = Up ? Anchor.Y : Anchor.Bottom;
        if (HasCrumb) { var c = Crumb; ax = c.CenterX; ay = Up ? c.Y : c.Bottom; }
        float limit = Up ? (ctx.StatusInDock ? 0 : TopBar.Height(S)) + Margin : ctx.Height - ctx.DockReserved - Margin;
        int maxCols = Math.Clamp((int)((ctx.Width - 2 * Margin - 2 * SheetPad) / CellW), 1, 9);
        Level? parent = null;
        int parentSlot = -1;
        for (int k = 0; k < rows.Count; k++)
        {
            var l = rows[k];
            l.Parent = parent;
            l.ParentSlot = parentSlot;
            int count = Math.Max(1, l.Items.Count);
            int cols = Math.Min(count, maxCols);
            float near = ay + Away * LinkH;   // the sheet's edge nearest the parent
            l.Head = Titled && l.Folder is null ? HeadH : 0;
            if (l.Head > 0)
            {
                string head = $"{l.Title}  {l.Items.Count}";
                if (head != l.HeadText) { l.HeadText = head; l.HeadW = ctx.Canvas.Measure(head, HeadFont, FontWeight.SemiBold) + 16 * S; }
            }
            // Room for this row, keeping a line of cells for each row still further out.
            int further = rows.Count - 1 - k;
            float room = MathF.Abs(limit - near) - 2 * SheetPad - l.Head - further * (CellH + LinkH + 2 * SheetPad);
            int fit = Math.Max(1, (int)(room / CellH));
            int lines = Math.Min(Math.Min((count + cols - 1) / cols, k == rows.Count - 1 ? 3 : 2), fit);
            int capacity = cols * lines;
            l.Columns = cols;
            l.Shown = Enumerable.Range(0, Math.Min(l.Items.Count, capacity)).ToList();
            if (l.Items.Count > capacity)
            {
                l.Shown = Enumerable.Range(0, capacity - 1).ToList();
                if (l.Open >= capacity - 1 && capacity >= 2) l.Shown[^1] = l.Open;   // the open folder stays in sight
                l.Shown.Add(-1);
            }
            float w = MathF.Max(cols * CellW, l.Head > 0 ? l.HeadW : 0) + 2 * SheetPad, h = lines * CellH + 2 * SheetPad + l.Head;
            float x = Math.Clamp(ax - w / 2, Margin, ctx.Width - w - Margin);
            l.Target = new Box(x, Up ? near - h : near, w, h);
            if (!l.Placed) { l.X.Snap(l.Target.X); l.Y.Snap(l.Target.Y); l.Placed = true; }
            else { l.X.Target = l.Target.X; l.Y.Target = l.Target.Y; }
            int at = l.Shown.IndexOf(l.Open);
            if (at < 0) break;
            var cell = CellAt(l, at, l.Target);
            ax = cell.CenterX;
            ay = Up ? l.Target.Y : l.Target.Bottom;
            parent = l;
            parentSlot = at;
        }
    }

    /// <summary>Cell <paramref name="slot"/>: lines from the parent's side, centered when a long name made the sheet wider, under the name.</summary>
    Box CellAt(Level l, int slot, Box sheet)
    {
        int line = slot / l.Columns;
        float spare = MathF.Max(0, sheet.W - 2 * SheetPad - l.Columns * CellW) / 2;
        float x = sheet.X + SheetPad + spare + (slot % l.Columns) * CellW;
        float y = Up ? sheet.Bottom - SheetPad - (line + 1) * CellH : sheet.Y + SheetPad + l.Head + line * CellH;
        return new Box(x, y, CellW, CellH);
    }

    Box Cell(Level l, int slot) => CellAt(l, slot, l.Sheet);

    /// <summary>Where a row's lines start (and it grows out of): the edge of the item it came from, the crumb, or the folder.</summary>
    Vector2 Root(Level l)
    {
        if (l.Parent is { } p && l.ParentSlot >= 0 && l.ParentSlot < p.Shown.Count && (levels.Contains(p) || leaving.Contains(p)) && p.Appear.Value > 0.01f)
        {
            var cell = Cell(p, l.ParentSlot);
            return new Vector2(cell.CenterX, Up ? p.Sheet.Y : p.Sheet.Bottom);
        }
        if (HasCrumb && levels.Contains(l)) { var c = Crumb; return new Vector2(c.CenterX, Up ? c.Y : c.Bottom); }
        return new Vector2(Anchor.CenterX, Up ? Anchor.Y : Anchor.Bottom);
    }

    static Box Union(Box a, Box b)
    {
        if (b.W <= 0) return a;
        if (a.W <= 0) return b;
        float x = MathF.Min(a.X, b.X), y = MathF.Min(a.Y, b.Y);
        return new Box(x, y, MathF.Max(a.Right, b.Right) - x, MathF.Max(a.Bottom, b.Bottom) - y);
    }

    static Box Span(float x0, float y0, float x1, float y1) =>
        new(MathF.Min(x0, x1), MathF.Min(y0, y1), MathF.Abs(x1 - x0), MathF.Abs(y1 - y0));

    /// <summary>
    /// The sheets, the lines into them and the crumb, where they are and where they're
    /// going: what takes the mouse (the window region also clips drawing to it).
    /// </summary>
    public List<Box> Areas()
    {
        Layout();
        var areas = new List<Box>();
        foreach (var l in Drawn())
        {
            var root = Root(l);
            var reach = Union(Union(l.Sheet, l.Target), Span(root.X - 2 * S, root.Y, root.X + 2 * S, root.Y + Away));
            areas.Add(Union(reach, Span(MathF.Min(root.X, l.Sheet.X), root.Y, MathF.Max(root.X, l.Sheet.Right), Up ? l.Sheet.Bottom : l.Sheet.Y)).Inflate(6 * S));
        }
        if (HasCrumb)
        {
            var c = Crumb;
            areas.Add(c.Inflate(4 * S));
            areas.Add(Span(MathF.Min(Anchor.CenterX, c.X) - 2 * S, Up ? Anchor.Y : Anchor.Bottom, MathF.Max(Anchor.CenterX, c.Right) + 2 * S, Up ? c.Bottom : c.Y));
        }
        return areas;
    }

    public Box Extent() => Areas().Aggregate(new Box(0, 0, 0, 0), Union);

    public bool Contains(Vector2 p) => Areas().Any(a => a.Contains(p));

    // ---------- glass and drawing ----------

    static float Ease(float t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
    static float EaseOut(float t) { t = Math.Clamp(t, 0, 1); return 1 - (1 - t) * (1 - t) * (1 - t); }

    /// <summary>The sheet as it spreads out of its root (0) to its place (1).</summary>
    Box Grown(Level l)
    {
        var root = Root(l);
        var s = l.Sheet;
        float e = Ease(l.Appear.Value * 1.1f);
        return new Box(root.X + (s.X - root.X) * e, root.Y + (s.Y - root.Y) * e, MathF.Max(1, s.W * e), MathF.Max(1, s.H * e));
    }

    /// <summary>How far cell <paramref name="slot"/> is on its way out: the ones nearest the root first.</summary>
    static float Flight(Level l, int slot)
    {
        int n = l.Shown.Count;
        float spread = MathF.Min(0.5f, 0.04f * n);
        float delay = n > 1 ? spread * slot / (n - 1) : 0;
        return Math.Clamp((l.Appear.Value - delay) / (1 - spread), 0, 1);
    }

    public void CollectGlass(List<GlassShape> shapes)
    {
        Layout();
        foreach (var l in Drawn())
        {
            var g = Grown(l);
            if (g.W < 4 || g.H < 4) continue;
            shapes.Add(GlassShape.Create(g.X, g.Y, g.W, g.H, MathF.Min(16 * S, MathF.Min(g.W, g.H) / 2),
                GlassStyle.Panel(S).Unshadowed with { Opacity = Math.Clamp(l.Appear.Value * 1.6f, 0, 1) }));   // regions: the sheets and 6 px
        }
        if (crumbIn.Value > 0.01f)
        {
            var c = Crumb;
            shapes.Add(GlassShape.Create(c.X, c.Y, c.W, c.H, c.H / 2, GlassStyle.Panel(S).Unshadowed with { Opacity = Math.Clamp(crumbIn.Value, 0, 1) }));
        }
    }

    /// <param name="glassBrightness">How bright a piece of glass looks over what's behind it (ShellPart.GlassBrightness).</param>
    public void Draw(Canvas c, Func<Box, float, float, float> glassBrightness)
    {
        Layout();
        if (crumbIn.Value > 0.01f)
        {
            var crumb = Crumb;
            float a = Math.Clamp(crumbIn.Value, 0, 1);
            Link(c, Anchor.CenterX, Up ? Anchor.Y : Anchor.Bottom, [crumb.CenterX], Up ? crumb.Bottom : crumb.Y, a, glassBrightness);
            c.Opacity = a;
            c.DarkInk = Ink.IsLight(glassBrightness(crumb, 0.08f, 1));
            if (hoverCrumb) c.FillRoundRect(crumb.X, crumb.Y, crumb.W, crumb.H, crumb.H / 2, Ink.Hover);
            c.Text(crumbText, crumb.X + 14 * S, crumb.Y, crumb.W - 28 * S, crumb.H, 12 * S, Ink.Secondary, align: TextAlignment.Center);
            c.DarkInk = false;
            c.Opacity = 1;
        }
        foreach (var l in Drawn()) DrawLevel(c, l, glassBrightness);
    }

    /// <summary>
    /// The square lines from a parent to a row: straight out to halfway, across over the
    /// row's nearest cells, and straight into each of them.
    /// </summary>
    void Link(Canvas c, float fromX, float fromY, IReadOnlyList<float> toXs, float toY, float alpha, Func<Box, float, float, float> glassBrightness)
    {
        if (toXs.Count == 0 || alpha <= 0.01f) return;
        float mid = MathF.Round((fromY + toY) / 2);
        float left = MathF.Min(fromX, toXs.Min()), right = MathF.Max(fromX, toXs.Max());
        c.DarkInk = Ink.IsLight(glassBrightness(Span(left - 2 * S, fromY, right + 2 * S, toY), 0, 0));
        var color = new Color4(1, 1, 1, 0.7f * alpha);
        float w = 1.2f * S, half = w / 2 * MathF.Sign(toY - fromY);
        c.Line(new Vector2(fromX, fromY), new Vector2(fromX, mid + half), color, w);
        if (right - left > 1) c.Line(new Vector2(left - w / 2, mid), new Vector2(right + w / 2, mid), color, w);
        foreach (float x in toXs) c.Line(new Vector2(x, mid - half), new Vector2(x, toY), color, w);
        c.DarkInk = false;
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

    /// <summary>Resting on a folder: a thin bar fills up until it opens.</summary>
    public static void Progress(Canvas c, float x, float y, float w, float t, float s)
    {
        c.FillRoundRect(x, y, w, 3 * s, 1.5f * s, new Color4(1, 1, 1, 0.25f));
        c.FillRoundRect(x, y, MathF.Max(3 * s, w * Math.Clamp(t, 0, 1)), 3 * s, 1.5f * s, Ink.Blue);
    }

    void DrawLevel(Canvas c, Level l, Func<Box, float, float, float> glassBrightness)
    {
        float a = Math.Clamp(l.Appear.Value, 0, 1);
        if (a <= 0.01f) return;
        int index = levels.IndexOf(l);
        bool live = index >= First && index >= 0;
        var root = Root(l);
        var sheet = l.Sheet;
        // The lines come in as the row arrives, to the cells nearest the parent.
        var nearest = Enumerable.Range(0, Math.Min(l.Columns, l.Shown.Count)).Select(slot => Cell(l, slot).CenterX).ToList();
        Link(c, root.X, root.Y, nearest, Up ? sheet.Bottom : sheet.Y, a * a, glassBrightness);

        var saved = c.Context.Transform;
        c.Moving = !l.Appear.AtRest || !l.X.AtRest || !l.Y.AtRest;
        c.DarkInk = Ink.IsLight(glassBrightness(sheet, 0.08f, 1));
        for (int slot = 0; slot < l.Shown.Count; slot++)
        {
            var cell = Cell(l, slot);
            float t = Flight(l, slot), e = EaseOut(t);
            if (t <= 0.001f) continue;
            // Out of the root, along the way the lines go, onto its place, growing as it goes.
            var home = new Vector2(cell.CenterX, cell.CenterY);
            var at = Vector2.Lerp(root, home, e);
            float scale = 0.35f + 0.65f * e;
            c.Context.Transform = Matrix3x2.CreateScale(scale, home) * Matrix3x2.CreateTranslation(at - home) * saved;
            c.Opacity = Math.Clamp(t * 2.5f, 0, 1);
            int item = l.Shown[slot];
            bool hovered = live && hoverCell == (index, slot);
            bool isOpen = item >= 0 && item == l.Open;
            if (isOpen || hovered) c.FillRoundRect(cell.X + 3 * S, cell.Y + 2 * S, cell.W - 6 * S, cell.H - 4 * S, 12 * S, isOpen ? new Color4(1, 1, 1, 0.26f) : Ink.Hover);
            if (item < 0)
            {
                c.Text(Strings.DesktopMore(l.Items.Count - (l.Shown.Count - 1)), cell.X + 4 * S, cell.Y, cell.W - 8 * S, cell.H, 11.5f * S, Ink.Secondary, align: TextAlignment.Center);
                continue;
            }
            var it = l.Items[item];
            float size = 38 * S;
            if (ctx.Icons.Get(it.Path, 96) is { } bitmap) c.Image(bitmap, cell.CenterX - size / 2, cell.Y + 8 * S, size, size);
            else c.FillRoundRect(cell.CenterX - size / 2, cell.Y + 8 * S, size, size, 9 * S, Ink.Fill);
            if (hovered && it.IsFolder && !isOpen && hoverTime > 0.05f)
                Progress(c, cell.X + 18 * S, cell.Y + 50 * S, cell.W - 36 * S, hoverTime / HoverChild, S);
            c.Opacity *= Math.Clamp((t - 0.55f) / 0.45f, 0, 1);   // names once they've landed
            c.Text(it.Name, cell.X + 4 * S, cell.Y + 52 * S, cell.W - 8 * S, 22 * S, 11.5f * S, hovered || isOpen ? Ink.Primary : Ink.Secondary, align: TextAlignment.Center);
        }
        c.Context.Transform = saved;
        if (l.Head > 0)
        {
            c.Opacity = a * Math.Clamp((a - 0.55f) / 0.45f, 0, 1);   // once the sheet has spread to it
            c.Text(l.HeadText, sheet.X + SheetPad, sheet.Y + SheetPad, sheet.W - 2 * SheetPad, l.Head, HeadFont, Ink.Secondary, FontWeight.SemiBold, TextAlignment.Center);
        }
        c.Opacity = a;
        if (l.Items.Count == 0)
            c.Text(Strings.DesktopEmpty, sheet.X, sheet.Y + l.Head, sheet.W, sheet.H - l.Head, 12 * S, Ink.Secondary, align: TextAlignment.Center);
        c.DarkInk = false;
        c.Moving = false;
        c.Opacity = 1;
    }

    // ---------- time and input ----------

    /// <summary>Animations, and resting on a folder until its row opens. Returns true while something moves.</summary>
    public bool Tick(float dt)
    {
        bool moving = false;
        if (watch.Tick(dt, levels.Where(l => l.Folder is not null).Select(l => l.Folder!), Set.Groups) is { } fresh)
            for (int k = 0; k < levels.Count; k++)
            {
                var l = levels[k];
                if (l.Folder is null || !fresh.TryGetValue(l.Folder, out var items) || items.SequenceEqual(l.Items)) continue;
                string? open = l.Open >= 0 && l.Open < l.Items.Count ? l.Items[l.Open].Path : null;
                l.Items = items;
                l.Open = open is null ? -1 : items.FindIndex(i => i.Path == open);
                if (l.Open < 0 && levels.Count > k + 1) { Leave(levels.Skip(k + 1)); levels.RemoveRange(k + 1, levels.Count - k - 1); }
                moving = true;
            }
        if (IsOpen && !RenameBox.IsOpen && CellItem(hoverCell) is { IsFolder: true } && levels[hoverCell.level].Open != levels[hoverCell.level].Shown[hoverCell.index])
        {
            hoverTime += dt;
            if (hoverTime >= HoverChild) { OpenFolder(hoverCell.level, levels[hoverCell.level].Shown[hoverCell.index]); hoverTime = 0; }
            moving = true;
        }
        Layout();
        for (int k = 0; k < levels.Count; k++)
        {
            var l = levels[k];
            l.Appear.Target = k >= First ? 1 : 0;   // the row nearest the parent slides out past the crumb
            moving |= l.Appear.Step(dt) | l.X.Step(dt) | l.Y.Step(dt);
        }
        foreach (var l in leaving) moving |= l.Appear.Step(dt) | l.X.Step(dt) | l.Y.Step(dt);
        int gone = leaving.RemoveAll(l => l.Appear.Value < 0.01f && l.Appear.Target == 0);
        crumbIn.Target = HasCrumb ? 1 : 0;
        moving |= crumbIn.Step(dt) || gone > 0;
        return moving;
    }

    DesktopItem? CellItem((int level, int index) cell)
    {
        if (cell.level < 0 || cell.level >= levels.Count) return null;
        var l = levels[cell.level];
        if (cell.index < 0 || cell.index >= l.Shown.Count || l.Shown[cell.index] < 0) return null;
        return l.Items[l.Shown[cell.index]];
    }

    (int level, int index) CellUnder(Vector2 p)
    {
        if (!IsOpen) return (-1, -1);
        Layout();
        for (int k = First; k < levels.Count; k++)
        {
            var l = levels[k];
            if (l.Appear.Value < 0.6f || !l.Sheet.Contains(p)) continue;
            for (int slot = 0; slot < l.Shown.Count; slot++)
                if (Cell(l, slot).Contains(p)) return (k, slot);
        }
        return (-1, -1);
    }

    /// <summary>Returns true when what's under the pointer changed (redraw).</summary>
    public bool PointerMove(Vector2 p)
    {
        var cell = CellUnder(p);
        bool crumb = HasCrumb && Crumb.Contains(p);
        if (cell == hoverCell && crumb == hoverCrumb) return false;
        hoverCell = cell;
        hoverCrumb = crumb;
        hoverTime = 0;
        return true;
    }

    public void PointerLeave()
    {
        hoverCell = (-1, -1);
        hoverCrumb = false;
        hoverTime = 0;
    }

    /// <summary>The pointer went down on the tree: true on a file or folder (it may be dragged out, see <see cref="DragOut"/>).</summary>
    public bool PointerDown(Vector2 p)
    {
        var cell = CellUnder(p);
        pressCell = CellItem(cell) is null ? (-1, -1) : cell;
        pressAt = p;
        return pressCell.level >= 0;
    }

    /// <summary>While one is held: its path, once, when it's been dragged far enough to drag it out of the tree.</summary>
    public string? DragOut(Vector2 p)
    {
        if (pressCell.level < 0 || Vector2.Distance(p, pressAt) < 6 * S) return null;
        var item = CellItem(pressCell);
        pressCell = (-1, -1);
        hoverTime = 0;
        return item?.Path;
    }

    /// <summary>Let go (or the mouse went elsewhere): nothing held any more.</summary>
    public void PointerUp() => pressCell = (-1, -1);

    /// <summary>A click on the tree: a file opens, a folder opens its row (or itself in Explorer when already open). False when it wasn't on the tree.</summary>
    public bool Click(Vector2 p)
    {
        if (!IsOpen) return false;
        if (HasCrumb && Crumb.Contains(p)) { StepBack(); return true; }
        var cell = CellUnder(p);
        if (cell.level < 0) return Contains(p);
        var l = levels[cell.level];
        int item = l.Shown[cell.index];
        if (item < 0) { AppLauncher.Open(l.Folder ?? DesktopFiles.Roots.First()); return true; }   // "n more…": the folder itself
        var it = l.Items[item];
        if (it.IsFolder && l.Open != item) OpenFolder(cell.level, item);
        else AppLauncher.Open(it.Path);
        hoverTime = 0;
        return true;
    }

    /// <summary>Right-click on a file or folder in the tree: its menu. False when it wasn't on one.</summary>
    public bool RightClick(Vector2 p)
    {
        var under = CellUnder(p);
        if (CellItem(under) is not { } it) return false;
        void Rename()
        {
            if (CellItem(under) != it) return;   // something else is there by now
            var cell = Cell(levels[under.level], under.index);
            FileMenu.Rename(ctx, it, new Box(cell.X, cell.Bottom - 24 * S, cell.W, 22 * S), watch.Now);
        }
        ctx.ShowAppMenu([.. FileMenu.Of(ctx, it, () => AppLauncher.Open(it.Path), Rename, watch.Now), .. FileMenu.End(ctx, it)]);
        return true;
    }
}
