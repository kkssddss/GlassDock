using System.Numerics;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using GlassDock.Native;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// GlassDock's own task view, like Mission Control: the windows on screen give way to the
/// bare desktop (the live wallpaper, Wallpaper Engine's too, as after Win+D, but nothing
/// is minimized: it's a picture laid over them), and every open window flies into a grid
/// as a live thumbnail with its app's icon underneath. The pointer on one rings it and
/// shows its title; click it to go there; click the background or press Esc to go back.
///
/// The wallpaper and the thumbnails are DWM thumbnails, drawn by Windows on two
/// click-through windows: the wallpaper just under this page, the windows just above it.
/// Minimized windows have no picture: their card shows the app's icon. Without a
/// wallpaper picture the page frosts the screen instead.
/// </summary>
public sealed class TaskOverview : ShellPart
{
    public override bool SoftSurfaces => false;   // a full-screen page stays frosted glass in every style

    sealed class Item
    {
        public nint Hwnd;
        public string Title = "";
        public string IconKey = "";
        public bool Minimized;
        public Box From, To;
        public nint Thumb;
    }

    Spring progress = new(0, 0.36f, 1f, 0.0005f);   // critically damped: glides in, no bounce
    readonly List<Item> items = [];
    int hover = -1;
    bool hostShown;

    public TaskOverview(ShellContext ctx) : base(ctx) { }

    /// <summary>Live thumbnails need a real screen; offscreen screenshots leave them out.</summary>
    public bool UseThumbnails { get; set; }

    public bool IsOpen => progress.Target > 0;
    public override bool Visible => progress.Target > 0 || progress.Value > 0.01f;
    public override bool Activatable => true;
    public override Box Bounds => new(0, 0, Ctx.Width, Ctx.Height);
    float P => Math.Clamp(progress.Value, 0, 1.1f);
    float Smooth { get { float p = Math.Clamp(P, 0, 1); return p * p * (3 - 2 * p); } }
    bool HasWallpaper => wallThumb != 0;

    float BadgeSize => 30 * S;
    float BelowRoom => 50 * S;   // under each window: its app's icon, and the title on the pointer

    // ---------- open / close ----------

    public void Open()
    {
        RemoveThumbnails();
        items.Clear();
        hover = -1;
        foreach (var app in Ctx.Apps)
            foreach (var hwnd in app.Windows)
            {
                if (!Win32.IsWindow(hwnd)) continue;
                var item = new Item
                {
                    Hwnd = hwnd,
                    Title = Win32.WindowText(hwnd),
                    IconKey = app.Shortcut ?? app.Path,
                    Minimized = Win32.IsIconic(hwnd),
                };
                Win32.GetWindowRect(hwnd, out var r);
                item.From = item.Minimized
                    ? new Box(Ctx.Width / 2f - 40 * S, Ctx.Height - 60 * S, 80 * S, 50 * S)   // out of the Dock
                    : new Box(r.Left - Ctx.Origin.X, r.Top - Ctx.Origin.Y, r.Width, r.Height);
                items.Add(item);
            }
        Layout();
        if (UseThumbnails) { AddThumbnails(); hostShown = true; }
        progress.Target = 1;
        Dirty = true;
    }

    public void Close()
    {
        progress.Target = 0;
        Dirty = true;
    }

    // ---------- layout ----------

    /// <summary>
    /// Picks the number of columns that makes the windows largest overall, then centers
    /// each window (keeping its shape) in its cell, with room for its icon and title below.
    /// </summary>
    void Layout()
    {
        if (items.Count == 0) return;
        float top = (Ctx.StatusInDock ? 0 : TopBar.Height(S)) + 44 * S, bottom = Ctx.Height - Ctx.DockReserved - 20 * S;
        var area = new Box(70 * S, top, Ctx.Width - 140 * S, Math.Max(100 * S, bottom - top));
        float gap = 44 * S, label = BelowRoom;
        int n = items.Count, bestCols = 1;
        double bestScore = -1;
        for (int cols = 1; cols <= n; cols++)
        {
            int rows = (n + cols - 1) / cols;
            float cw = (area.W - (cols - 1) * gap) / cols, ch = (area.H - (rows - 1) * gap) / rows - label;
            if (cw <= 0 || ch <= 0) continue;
            double score = items.Sum(it => { var (w, h) = SizeOf(it); float k = MathF.Min(1, MathF.Min(cw / w, ch / h)); return (double)w * h * k * k; });
            if (score > bestScore) { bestScore = score; bestCols = cols; }
        }
        int rowsN = (n + bestCols - 1) / bestCols;
        float cellW = (area.W - (bestCols - 1) * gap) / bestCols, cellH = (area.H - (rowsN - 1) * gap) / rowsN;
        // The rows sit together in the middle of the area rather than spread to its edges.
        float used = 0;
        var sizes = new List<(float w, float h)>();
        for (int i = 0; i < n; i++)
        {
            var (w, h) = SizeOf(items[i]);
            float k = MathF.Min(1, MathF.Min(cellW / w, (cellH - label) / h));
            sizes.Add((w * k, h * k));
        }
        var rowHeights = Enumerable.Range(0, rowsN).Select(r => sizes.Skip(r * bestCols).Take(bestCols).Max(x => x.h) + label).ToList();
        used = rowHeights.Sum() + (rowsN - 1) * gap;
        float y = area.Y + MathF.Max(0, (area.H - used) / 2);
        for (int row = 0; row < rowsN; row++)
        {
            int start = row * bestCols, inRow = Math.Min(bestCols, n - start);
            float rowW = Enumerable.Range(start, inRow).Sum(i => sizes[i].w) + (inRow - 1) * gap;
            float x = area.X + (area.W - rowW) / 2;
            float rowH = rowHeights[row] - label;
            for (int i = start; i < start + inRow; i++)
            {
                var (w, h) = sizes[i];
                items[i].To = new Box(x, y + rowH - h, w, h);   // bottoms lined up, like on a shelf
                x += w + gap;
            }
            y += rowHeights[row] + gap;
        }
    }

    static (float w, float h) SizeOf(Item it) => it.Minimized ? (480, 300) : (MathF.Max(160, it.From.W), MathF.Max(100, it.From.H));

    Box Current(Item it)
    {
        float p = P;
        return new Box(it.From.X + (it.To.X - it.From.X) * p, it.From.Y + (it.To.Y - it.From.Y) * p,
            it.From.W + (it.To.W - it.From.W) * p, it.From.H + (it.To.H - it.From.H) * p);
    }

    Box BadgeBox(Box r) => new(r.CenterX - BadgeSize / 2, r.Bottom + 10 * S, BadgeSize, BadgeSize);

    Box TitleBox(Item it, Box r)
    {
        float w = MathF.Min(MathF.Max(r.W, 200 * S), Ctx.Canvas.Measure(it.Title, 13 * S, FontWeight.SemiBold) + BadgeSize + 34 * S);
        return new Box(r.CenterX - w / 2, r.Bottom + 8 * S, w, BadgeSize + 4 * S);
    }

    // ---------- frame ----------

    public override bool Tick(float dt)
    {
        if (!Visible)
        {
            if (hostShown) RemoveThumbnails();
            return false;
        }
        bool moving = progress.Step(dt);
        if (UseThumbnails) UpdateThumbnails();
        return moving;
    }

    public override void CollectGlass(List<GlassShape> shapes)
    {
        float p = Math.Clamp(P, 0, 1);
        // No wallpaper picture: the whole screen frosts over instead, fading in.
        if (!HasWallpaper)
            shapes.Add(GlassShape.Create(0, 0, Ctx.Width, Ctx.Height, 0,
                new GlassStyle(0, 0, 0, 1.2f * p, 0, 0, 0, new Vector4(0.02f, 0.03f, 0.06f, 0.3f), Legibility: 0.6f, Opacity: Smooth)));
        // The title of the window under the pointer, on a glass pill.
        if (hover >= 0 && hover < items.Count && !items[hover].Minimized)
        {
            var t = TitleBox(items[hover], Current(items[hover]));
            shapes.Add(GlassShape.Create(t.X, t.Y, t.W, t.H, t.H / 2, GlassStyle.Panel(S) with { ShadowOpacity = 0.15f, Opacity = Smooth }));
        }
    }

    public override void Draw(Canvas c)
    {
        float fade = Math.Clamp(P * 1.6f - 0.4f, 0, 1);
        // Over the wallpaper, a touch darker so the windows stand out.
        if (HasWallpaper) c.FillRoundRect(0, 0, Ctx.Width, Ctx.Height, 0, new Color4(0, 0, 0, 0.14f * Smooth));
        if (items.Count == 0)
        {
            c.Opacity = fade;
            c.Text(Strings.NoWindows, 0, Ctx.Height / 2f - 20 * S, Ctx.Width, 40 * S, 16 * S, Ink.Secondary, align: TextAlignment.Center);
            c.Opacity = 1;
            return;
        }
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var r = Current(it);
            bool hovered = i == hover;
            c.Opacity = fade;
            // Minimized windows (and any without a picture): a card with the app's icon.
            if (it.Minimized || it.Thumb == 0)
            {
                c.FillRoundRect(r.X, r.Y, r.W, r.H, 14 * S, new Color4(1, 1, 1, 0.14f));
                float size = MathF.Min(96 * S, MathF.Min(r.W, r.H) * 0.5f);
                if (Ctx.Icons.Get(it.IconKey, 128) is { } big) c.Image(big, r.CenterX - size / 2, r.CenterY - size / 2, size, size);
            }
            // The pointer on it: a ring round the window (the picture itself sits on a window above this page).
            if (hovered) c.StrokeRoundRect(r.X - 6 * S, r.Y - 6 * S, r.W + 12 * S, r.H + 12 * S, 14 * S, new Color4(0.35f, 0.62f, 1f, 0.95f), 3.5f * S);
            if (hovered && !it.Minimized)
            {
                var t = TitleBox(it, r);
                c.DarkInk = Ink.IsLight(GlassBrightness(t));
                if (Ctx.Icons.Get(it.IconKey, 128) is { } icon) c.Image(icon, t.X + 10 * S, t.CenterY - BadgeSize / 2 + 1 * S, BadgeSize - 2 * S, BadgeSize - 2 * S);
                c.Text(it.Title, t.X + BadgeSize + 16 * S, t.Y, t.W - BadgeSize - 28 * S, t.H, 13 * S, Ink.Primary, FontWeight.SemiBold);
                c.DarkInk = false;
            }
            else
            {
                // The app's icon under the window, as on a Mac; minimized ones keep their title too.
                var b = BadgeBox(r);
                c.SoftShadow(b.CenterX, b.Bottom, b.W * 0.4f, 3 * S, 0.3f);
                if (Ctx.Icons.Get(it.IconKey, 128) is { } icon) c.Image(icon, b.X, b.Y, b.W, b.H);
                if (it.Minimized)
                    c.Text(it.Title, r.X, b.Bottom + 2 * S, r.W, 20 * S, 12 * S, Ink.Secondary, align: TextAlignment.Center);
            }
        }
        c.Opacity = 1;
    }

    // ---------- input ----------

    int HitItem(Vector2 p)
    {
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var r = Current(items[i]);
            if (new Box(r.X, r.Y, r.W, r.H + BelowRoom).Contains(p)) return i;
        }
        return -1;
    }

    public override void OnPointerMove(Vector2 p)
    {
        int h = HitItem(p);
        if (h != hover) { hover = h; Dirty = true; }
    }

    public override void OnPointerLeave()
    {
        if (hover != -1) { hover = -1; Dirty = true; }
    }

    public override void OnPointerUp(Vector2 p)
    {
        int i = HitItem(p);
        nint target = i >= 0 ? items[i].Hwnd : 0;
        Ctx.SetPanel(null);
        if (target != 0) WindowOps.Focus(target);
    }

    // ---------- live thumbnails ----------

    ThumbnailHost? host, wallHost;
    nint wallThumb;
    Win32.RECT wallSource;

    /// <summary>The window with the thumbnails, kept right above this page (see the restack in ShellHost).</summary>
    public override nint Companion => host?.Hwnd ?? 0;
    /// <summary>The window with the wallpaper, kept right under this page.</summary>
    public override nint UnderCompanion => wallThumb != 0 ? wallHost?.Hwnd ?? 0 : 0;

    void AddThumbnails()
    {
        // The bare desktop first: the part of the wallpaper's window that's on this screen.
        wallHost ??= new ThumbnailHost(Ctx.Origin, capturable: true);
        nint wallpaper = DesktopLayer.WallpaperWindow();
        if (wallpaper != 0 && Win32.GetWindowRect(wallpaper, out var wr))
        {
            wallThumb = wallHost.Register(wallpaper);
            wallSource = new Win32.RECT { Left = Ctx.Origin.X - wr.Left, Top = Ctx.Origin.Y - wr.Top, Right = Ctx.Origin.X - wr.Left + Ctx.Width, Bottom = Ctx.Origin.Y - wr.Top + Ctx.Height };
            if (wallThumb != 0 && ThumbnailHost.SourceSize(wallThumb) is null) { ThumbnailHost.Unregister(wallThumb); wallThumb = 0; }
            if (wallThumb != 0) wallHost.Show(new Box(0, 0, Ctx.Width, Ctx.Height));
            else Log.Write("task view: no picture of the wallpaper window");
        }
        host ??= new ThumbnailHost(Ctx.Origin);
        foreach (var it in items)
            if (!it.Minimized) it.Thumb = host.Register(it.Hwnd);
        host.Show(new Box(0, 0, Ctx.Width, Ctx.Height));
    }

    void UpdateThumbnails()
    {
        if (host is null) return;
        if (wallThumb != 0) wallHost?.Place(wallThumb, new Box(0, 0, Ctx.Width, Ctx.Height), Smooth, wallSource);
        foreach (var it in items) host.Place(it.Thumb, Current(it), P * 3);
    }

    void RemoveThumbnails()
    {
        foreach (var it in items) { ThumbnailHost.Unregister(it.Thumb); it.Thumb = 0; }
        ThumbnailHost.Unregister(wallThumb);
        wallThumb = 0;
        host?.Hide();
        wallHost?.Hide();
        hostShown = false;
    }
}
