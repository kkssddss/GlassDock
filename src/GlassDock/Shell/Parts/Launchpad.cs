using System.Numerics;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// Every launchable app on a full-screen frosted page, with search (just type),
/// pages (mouse wheel or the dots), Enter to open the first match, Esc to close.
/// It also picks apps (for a one-click launcher): clicks tick apps instead of opening
/// them, and Done hands the ticked ones back.
/// </summary>
public sealed class Launchpad : ShellPart
{
    public override bool SoftSurfaces => false;   // a full-screen page stays frosted glass in every style

    // Spread out like iPad / AirDeck: the grid takes a large part of the screen with room between apps.
    int Columns => Ctx.Width >= Ctx.Height * 2 ? 8 : 7;
    const int Rows = 5;
    int PerPage => Columns * Rows;

    Spring progress = new(0, 0.36f, 1f, 0.0005f);   // critically damped: glides in, no bounce
    List<CatalogApp> all = [];
    Task<List<CatalogApp>>? loading;
    string query = "";
    int page, hover = -1;
    // picking apps: the ticked ones (launch paths, in the order ticked) and who gets them
    readonly List<string> picked = [];
    Action<List<(string Name, string Path)>>? pickDone;
    bool Picking => pickDone is not null;
    int pickHover;   // 1 = Cancel, 2 = Done

    public Launchpad(ShellContext ctx) : base(ctx) { }

    public bool IsOpen => progress.Target > 0;
    public override bool Visible => progress.Target > 0 || progress.Value > 0.01f;
    public override bool Activatable => true;
    public override Box Bounds => new(0, 0, Ctx.Width, Ctx.Height);

    float P => Math.Clamp(progress.Value, 0, 1);
    public string DebugState => $"progress {progress.Value:0.000}/{progress.Target}, apps {all.Count}, loading {loading?.Status.ToString() ?? "none"}";

    public void Open()
    {
        progress.Target = 1;
        query = "";
        page = 0;
        hover = -1;
        if (all.Count == 0 && loading is null)
            loading = Sta.Run(Ctx.ReadCatalog);   // the shell list takes a moment the first time
        Dirty = true;
    }

    public void Close()
    {
        progress.Target = 0;
        pickDone = null;   // closed without Done: nothing is picked
        Dirty = true;
    }

    /// <summary>
    /// The next opening picks apps instead of opening them, starting with
    /// <paramref name="ticked"/> ticked; Done calls <paramref name="done"/> with the ticked
    /// ones in order (ticked paths that aren't in the list stay as they were).
    /// </summary>
    public void StartPicking(IEnumerable<string> ticked, Action<List<(string Name, string Path)>> done)
    {
        picked.Clear();
        picked.AddRange(ticked);
        pickDone = done;
    }

    bool Same(string path, CatalogApp app) => path.Equals(app.LaunchPath, StringComparison.OrdinalIgnoreCase)
        || AppLauncher.FileOf(path) is string f && string.Equals(f, AppCatalog.TargetFile(app), StringComparison.OrdinalIgnoreCase);

    bool IsPicked(CatalogApp app) => picked.Any(p => Same(p, app));

    void Toggle(CatalogApp app)
    {
        if (IsPicked(app)) picked.RemoveAll(p => Same(p, app));
        else picked.Add(app.LaunchPath);
        Dirty = true;
    }

    void FinishPicking()
    {
        var done = pickDone;
        pickDone = null;
        var result = picked.Select(p => (all.FirstOrDefault(a => Same(p, a))?.Name ?? Path.GetFileNameWithoutExtension(p), p)).ToList();
        Ctx.SetPanel(null);
        done?.Invoke(result);
    }

    List<CatalogApp> Matches => query.Length == 0 ? all
        : all.Where(a => a.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

    int Pages => Math.Max(1, (Matches.Count + PerPage - 1) / PerPage);

    // ---------- layout ----------

    // The search field on top (clear of the island's ball), then the grid down to just above the
    // Dock. Picking apps, a title with Cancel and Done comes first.
    Box ClockBox => new(0, TopBar.Height(S) + 14 * S, Ctx.Width, Picking ? 104 * S : 0);
    Box SearchBox => new((Ctx.Width - 320 * S) / 2, ClockBox.Bottom + (Picking ? 34 : 64) * S, 320 * S, 36 * S);
    float GridTop => SearchBox.Bottom + 40 * S;
    float GridRoom => Ctx.Height - Ctx.DockReserved - 64 * S - GridTop;
    float CellH => Math.Clamp(GridRoom / Rows, 108 * S, 196 * S);
    float CellW => Math.Clamp(CellH * 1.55f, 118 * S, 300 * S);
    float IconSize => MathF.Min(80 * S, CellH * 0.52f);
    Box GridBox => new((Ctx.Width - Columns * CellW) / 2, GridTop + MathF.Max(0, (GridRoom - Rows * CellH) / 2), Columns * CellW, Rows * CellH);
    Box Cell(int i) => new(GridBox.X + (i % Columns) * CellW, GridBox.Y + (i / Columns) * CellH, CellW, CellH);
    Box Dot(int i) => new(Ctx.Width / 2 - Pages * 9 * S + i * 18 * S, GridBox.Bottom + 24 * S, 18 * S, 18 * S);
    // Picking: a title in place of the clock, with Cancel and Done under it.
    Box CancelBox => new(Ctx.Width / 2f - 136 * S, ClockBox.Y + 62 * S, 128 * S, 36 * S);
    Box DoneBox => new(Ctx.Width / 2f + 8 * S, ClockBox.Y + 62 * S, 128 * S, 36 * S);

    // The page is just the screen blurred beyond recognition (no darkening); the text on it
    // picks white or near-black for what's behind it. The search field is a lighter pill.
    const float PageTint = 0.06f, SearchTint = 0.16f;

    public override void CollectGlass(List<GlassShape> shapes)
    {
        // The page fades in while its blur deepens, so the screen never jumps to a copy of itself.
        float ease = P * P * (3 - 2 * P);
        var backdrop = new GlassStyle(0, 0, 0, 2 * P, 0, 0, 0, new Vector4(0.03f, 0.05f, 0.1f, PageTint), Opacity: ease);
        shapes.Add(GlassShape.Create(0, 0, Ctx.Width, Ctx.Height, 0, backdrop));
        var sb = SearchBox;
        shapes.Add(GlassShape.Create(sb.X, sb.Y, sb.W, sb.H, sb.H / 2, GlassStyle.Clear(S) with { Frost = 2, ShadowOpacity = 0.12f, Tint = new Vector4(1, 1, 1, SearchTint), Opacity = ease }));
        if (Picking)
        {
            var cb = CancelBox;
            shapes.Add(GlassShape.Create(cb.X, cb.Y, cb.W, cb.H, cb.H / 2, GlassStyle.Clear(S) with { Frost = 2, ShadowOpacity = 0.12f, Tint = new Vector4(1, 1, 1, SearchTint), Opacity = ease }));
            var db = DoneBox;
            shapes.Add(GlassShape.Create(db.X, db.Y, db.W, db.H, db.H / 2, GlassStyle.Clear(S) with { Frost = 2, ShadowOpacity = 0.12f, Tint = new Vector4(0.04f, 0.52f, 1f, 0.75f), Opacity = ease }));
        }
    }

    /// <summary>How bright the page is behind an area, after its own tint.</summary>
    float PageLuma(Box area) => Ctx.Backdrop.At(area) * (1 - PageTint) + 0.05f * PageTint;

    public override void Draw(Canvas c)
    {
        if (loading is { IsCompleted: true })
        {
            all = loading.Result;
            loading = null;
        }

        var saved = c.Context.Transform;
        float k = 1.06f - 0.06f * P;
        var center = new Vector2(Ctx.Width / 2f, Ctx.Height / 2f);
        c.Context.Transform = Matrix3x2.CreateTranslation(-center) * Matrix3x2.CreateScale(k) * Matrix3x2.CreateTranslation(center) * saved;
        c.Opacity = P;

        var clockBox = ClockBox;
        float clockLuma = PageLuma(new Box(Ctx.Width / 2f - 200 * S, clockBox.Y, 400 * S, clockBox.H));
        bool clockDark = Ink.IsLight(clockLuma);
        if (Picking)
        {
            // What this is for, how many are ticked, and Cancel / Done.
            c.Text(Strings.PickTitle, clockBox.X, clockBox.Y, clockBox.W, 34 * S, 24 * S, Ink.TextOn(clockLuma), FontWeight.SemiBold, TextAlignment.Center, shadow: !clockDark);
            c.Text(Strings.PickCount(picked.Count), clockBox.X, clockBox.Y + 34 * S, clockBox.W, 22 * S, 13 * S, Ink.SecondaryOn(clockLuma), align: TextAlignment.Center, shadow: !clockDark);
            var cb = CancelBox;
            float cl = PageLuma(cb) * (1 - SearchTint) + SearchTint;
            if (pickHover == 1) c.FillRoundRect(cb.X, cb.Y, cb.W, cb.H, cb.H / 2, Ink.Hover);
            c.Text(Strings.PickCancel, cb.X, cb.Y, cb.W, cb.H, 13.5f * S, Ink.TextOn(cl), FontWeight.SemiBold, TextAlignment.Center, shadow: !Ink.IsLight(cl));
            var db = DoneBox;
            if (pickHover == 2) c.FillRoundRect(db.X, db.Y, db.W, db.H, db.H / 2, Ink.Hover);
            c.Text(Strings.PickDone, db.X, db.Y, db.W, db.H, 13.5f * S, Ink.Primary, FontWeight.SemiBold, TextAlignment.Center);
        }

        var sb = SearchBox;
        float searchLuma = PageLuma(sb) * (1 - SearchTint) + SearchTint;
        Glyphs.Search(c, sb.X + 20 * S, sb.CenterY, 14 * S, Ink.SecondaryOn(searchLuma), S);
        float textX = sb.X + 36 * S;
        c.Text(query.Length == 0 ? Strings.Search : query, textX, sb.Y, sb.W - 48 * S, sb.H, 13.5f * S,
            query.Length == 0 ? Ink.SecondaryOn(searchLuma) : Ink.TextOn(searchLuma), shadow: !Ink.IsLight(searchLuma));
        // The text cursor: typing goes here (there's nothing to click first), so it shows where.
        if (CaretOn)
        {
            float x = MathF.Min(textX + (query.Length == 0 ? 0 : c.Measure(query, 13.5f * S, FontWeight.Normal)) + 1 * S, sb.Right - 14 * S);
            c.FillRoundRect(x, sb.CenterY - 9 * S, 1.6f * S, 18 * S, 0.8f * S, Ink.TextOn(searchLuma));
        }

        var matches = Matches;
        page = Math.Clamp(page, 0, Pages - 1);
        var shown = matches.Skip(page * PerPage).Take(PerPage).ToList();
        if (matches.Count == 0 && loading is null)
        {
            float l = PageLuma(new Box(GridBox.X, GridBox.Y, GridBox.W, 40 * S));
            c.Text(Strings.NoResults, GridBox.X, GridBox.Y, GridBox.W, 40 * S, 14 * S, Ink.SecondaryOn(l), align: TextAlignment.Center, shadow: !Ink.IsLight(l));
        }
        for (int i = 0; i < shown.Count; i++)
        {
            var cell = Cell(i);
            float baseSize = IconSize, size = baseSize * (hover == i ? 1.06f : 1);
            float top = cell.CenterY - (baseSize + 30 * S) / 2;   // icon and name centered in the cell together
            float x = cell.CenterX - size / 2, y = top + (baseSize - size);
            c.SoftShadow(cell.CenterX, top + baseSize * 0.95f, size * 0.4f, 8 * S, 0.3f);
            var icon = Ctx.Icons.Get(shown[i].LaunchPath, 128);
            if (icon is not null) c.Image(icon, x, y, size, size);
            else c.FillRoundRect(x + 8 * S, y + 8 * S, size - 16 * S, size - 16 * S, 16 * S, Ink.Fill);
            var label = new Box(cell.X + 8 * S, top + baseSize + 8 * S, cell.W - 16 * S, 20 * S);
            float labelLuma = PageLuma(label);
            c.Text(shown[i].Name, label.X, label.Y, label.W, label.H, 12.5f * S, Ink.TextOn(labelLuma), align: TextAlignment.Center, shadow: !Ink.IsLight(labelLuma));
            if (Picking)
            {
                // A tick in the icon's corner: a blue disc with a white check when picked, an empty ring when not.
                float r = 11 * S, cx = x + size - r * 0.4f, cy = y + r * 0.4f;
                if (IsPicked(shown[i]))
                {
                    c.FillCircle(cx, cy, r + 1.5f * S, new Color4(1, 1, 1, 0.95f));
                    c.FillCircle(cx, cy, r, Ink.Blue);
                    c.Polyline([new Vector2(cx - r * 0.45f, cy + r * 0.02f), new Vector2(cx - r * 0.1f, cy + r * 0.36f), new Vector2(cx + r * 0.48f, cy - r * 0.32f)], new Color4(1, 1, 1, 1), 2.2f * S);
                }
                else
                {
                    c.FillCircle(cx, cy, r, new Color4(0, 0, 0, 0.25f));
                    c.StrokeRoundRect(cx - r, cy - r, 2 * r, 2 * r, r, new Color4(1, 1, 1, 0.9f), 1.6f * S);
                }
            }
        }
        for (int i = 0; i < Pages && Pages > 1; i++)
        {
            var d = Dot(i);
            var ink = Ink.TextOn(PageLuma(d));
            c.FillCircle(d.CenterX, d.CenterY, 3.5f * S, i == page ? ink : new Color4(ink.R, ink.G, ink.B, 0.35f));
        }

        c.Opacity = 1;
        c.Context.Transform = saved;
    }

    // The cursor blinks (on half of every 1.06 s), and stays on for a moment after each key.
    long typedAt;
    bool caretShown;
    bool CaretOn => IsOpen && (Environment.TickCount64 - typedAt < 530 || Environment.TickCount64 / 530 % 2 == 0);

    public override bool Tick(float dt)
    {
        if (CaretOn != caretShown) { caretShown = CaretOn; Dirty = true; }
        bool moving = progress.Step(dt);
        return moving || loading is not null;   // keep redrawing until the list arrives
    }

    int HitCell(Vector2 p)
    {
        if (!GridBox.Contains(p)) return -1;
        int col = (int)((p.X - GridBox.X) / CellW), row = (int)((p.Y - GridBox.Y) / CellH);
        int i = row * Columns + col;
        return i < Matches.Count - page * PerPage ? i : -1;
    }

    public override void OnPointerMove(Vector2 p)
    {
        int h = HitCell(p);
        int b = Picking ? CancelBox.Contains(p) ? 1 : DoneBox.Contains(p) ? 2 : 0 : 0;
        if (h != hover || b != pickHover) { hover = h; pickHover = b; Dirty = true; }
    }

    public override void OnPointerUp(Vector2 p)
    {
        if (Picking && CancelBox.Contains(p)) { Ctx.SetPanel(null); return; }
        if (Picking && DoneBox.Contains(p)) { FinishPicking(); return; }
        int i = HitCell(p);
        if (i >= 0)
        {
            if (Picking) Toggle(Matches[page * PerPage + i]);
            else Launch(Matches[page * PerPage + i]);
            return;
        }
        for (int d = 0; d < Pages; d++)
            if (Dot(d).Contains(p)) { page = d; Dirty = true; return; }
        if (!SearchBox.Contains(p) && !Picking) Ctx.SetPanel(null);   // while picking, only Cancel / Esc leave
    }

    /// <summary>Like a Mac's Launchpad: a running app comes forward (its own window), one that isn't starts.</summary>
    void Launch(CatalogApp app)
    {
        Ctx.SetPanel(null);
        if (WindowOps.ShowRunning(AppCatalog.TargetFile(app))) return;
        AppLauncher.Open(app.LaunchPath);
    }

    /// <summary>Open, run as administrator, show in Explorer, keep in / remove from the Dock.</summary>
    public override void OnRightClick(Vector2 p)
    {
        int i = HitCell(p);
        if (i < 0 || Picking) return;
        var app = Matches[page * PerPage + i];
        string? file = AppCatalog.TargetFile(app);
        var items = new List<(string?, Action?)> { (Strings.Open, () => Launch(app)) };
        if (WindowOps.IsRunningFile(file)) items.Add((Strings.NewWindow, () => { Ctx.SetPanel(null); AppLauncher.Open(app.LaunchPath); }));   // another one, on purpose
        if (file is not null)
        {
            if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            items.Add((Strings.ShowInExplorer, () => { AppLauncher.ShowInExplorer(file); Ctx.SetPanel(null); }));
        }
        items.Add((null, null));
        items.Add(DockItem(app, file));
        Ctx.ShowAppMenu(items);
    }

    (string?, Action?) DockItem(CatalogApp app, string? file)
    {
        var config = Ctx.Config;
        bool Same(string? path) => path is not null && (path.Equals(app.LaunchPath, StringComparison.OrdinalIgnoreCase)
            || file is not null && string.Equals(AppLauncher.FileOf(path), file, StringComparison.OrdinalIgnoreCase));

        // Pinned to the taskbar (so already in the Dock unless removed from it).
        if (Ctx.Apps.FirstOrDefault(a => a.Pinned && Same(a.Path)) is { } pinned)
        {
            bool hidden = config.Dock.Hidden.Contains(pinned.Path, StringComparer.OrdinalIgnoreCase);
            return hidden
                ? (Strings.KeepInDock, () => { config.Dock.Hidden.RemoveAll(h => h.Equals(pinned.Path, StringComparison.OrdinalIgnoreCase)); SaveDock(); })
                : (Strings.RemoveFromDock, () => { config.Dock.Hidden.Add(pinned.Path); SaveDock(); });
        }
        if (config.DockExtras.FirstOrDefault(e => Same(e.Path)) is { } extra)
            return (Strings.RemoveFromDock, () => { config.DockExtras.Remove(extra); SaveDock(); });
        return (Strings.KeepInDock, () =>
        {
            config.DockExtras.Add(new DockExtra
            {
                Name = config.UniqueExtraName(app.Name),
                Path = app.LaunchPath,   // launches exactly like the Start menu entry
                Process = file is null ? null : Path.GetFileNameWithoutExtension(file),
            });
            SaveDock();
        });
    }

    void SaveDock()
    {
        Ctx.Store.Save();
        Ctx.ApplySettings(true);   // rebuilds the Dock
    }

    public override void OnWheel(Vector2 p, int delta)
    {
        page = Math.Clamp(page + (delta < 0 ? 1 : -1), 0, Pages - 1);
        Dirty = true;
    }

    public override void OnChar(char ch)
    {
        typedAt = Environment.TickCount64;
        if (ch == '\b') { if (query.Length > 0) query = query[..^1]; }
        else if (ch == '\r')
        {
            if (Picking) FinishPicking();
            else if (Matches.Count > 0) Launch(Matches[0]);
            return;
        }
        else if (ch == 27) { Ctx.SetPanel(null); return; }
        else if (!char.IsControl(ch)) query += ch;
        page = 0;
        hover = -1;
        Dirty = true;
    }

    public override void OnKey(int vk)
    {
        if (vk == 0x21) page = Math.Max(0, page - 1);                 // Page Up
        else if (vk == 0x22) page = Math.Min(Pages - 1, page + 1);    // Page Down
        Dirty = true;
    }
}
