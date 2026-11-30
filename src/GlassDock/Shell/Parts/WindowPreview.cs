using System.Numerics;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using GlassDock.Native;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// Hover a running app in the Dock and its windows pop up above the icon as live
/// thumbnails, one card each with the window's title: click a card to go to that
/// window, × to close it, scroll for more when there are many. It goes away shortly
/// after the pointer leaves both the icon and the cards. Going from app to app, its window
/// stays where it is and the live pictures change in place, so nothing flashes.
/// </summary>
public sealed class WindowPreview : ShellPart
{
    sealed class Card
    {
        public nint Hwnd;
        public string Title = "";
        public nint Thumb;
        public float Aspect = 1.6f;
        /// <summary>Its program runs as administrator and GlassDock doesn't: Windows won't let GlassDock bring it up.</summary>
        public bool Admin;
    }

    Spring reveal = new(0, 0.42f, 0.82f, 0.002f);
    readonly List<Card> cards = [];
    DockApp? app;
    Box anchor;
    int page, hover = -1;
    bool hoverClose, hostShown;
    float away;
    ThumbnailHost? host;

    public WindowPreview(ShellContext ctx) : base(ctx) { }

    /// <summary>Live thumbnails need a real screen; offscreen screenshots leave them out.</summary>
    public bool UseThumbnails { get; set; }
    public bool IsOpen => app is not null;
    public override bool Visible => reveal.Target > 0 || reveal.Value > 0.01f;
    public override nint Companion => host?.Hwnd ?? 0;

    const int PerPage = 4;
    float ThumbH => 128 * S;
    float TitleH => 30 * S;
    float Pad => 10 * S;
    float Gap => 10 * S;
    int Pages => Math.Max(1, (cards.Count + PerPage - 1) / PerPage);
    IEnumerable<Card> Shown => cards.Skip(page * PerPage).Take(PerPage);

    // ---------- open / close ----------

    /// <summary>Shows the windows of <paramref name="forApp"/> above <paramref name="icon"/> (or just follows the icon).</summary>
    public void ShowFor(DockApp forApp, Box icon)
    {
        if (icon != anchor) { anchor = icon; Dirty = true; }   // only when the icon moved: each redraw also places the live thumbnails
        away = 0;
        // The taskbar's apps are read anew every second: the same program with the same windows keeps its
        // cards and live thumbnails (making them again made the preview flash).
        if (app is not null && cards.Count > 0 && string.Equals(app.Path, forApp.Path, StringComparison.OrdinalIgnoreCase)
            && forApp.Windows.Where(Win32.IsWindow).ToHashSet().SetEquals(cards.Select(c => c.Hwnd)))
        {
            app = forApp;
            return;
        }
        var old = cards.ToList();
        cards.Clear();
        page = 0;
        hover = -1;
        app = forApp;
        foreach (var w in forApp.Windows)
        {
            if (!Win32.IsWindow(w)) continue;
            Win32.GetWindowThreadProcessId(w, out uint pid);
            var card = new Card { Hwnd = w, Title = Win32.WindowText(w), Admin = !WindowOps.SelfElevated && WindowOps.IsElevated(pid) };
            if (!Win32.IsIconic(w) && Win32.GetWindowRect(w, out var r) && r.Height > 0) card.Aspect = Math.Clamp(r.Width / (float)r.Height, 0.6f, 2.4f);
            cards.Add(card);
        }
        if (cards.Count == 0) { Unregister(old); Hide(); return; }
        if (UseThumbnails) AddThumbnails();
        Unregister(old);   // the new pictures are in place first: no moment without any
        reveal.Target = 1;
        Dirty = true;
    }

    public void Hide()
    {
        if (app is null && reveal.Target == 0) return;
        app = null;
        reveal.Target = 0;
        Dirty = true;
    }

    // ---------- layout ----------

    float CardW(Card c) => ThumbH * c.Aspect + 2 * Pad;
    float CardH => TitleH + ThumbH + Pad;
    float Footer => Pages > 1 ? 22 * S : 0;

    /// <summary>The glass panel with the cards, centered over the icon and kept on screen.</summary>
    Box Panel
    {
        get
        {
            float w = Gap + Shown.Sum(c => CardW(c) + Gap), h = CardH + 2 * Gap + Footer;
            float x = Math.Clamp(anchor.CenterX - w / 2, 8 * S, Ctx.Width - w - 8 * S);
            return new Box(x, anchor.Y - 14 * S - h, w, h);
        }
    }

    Box CardBox(int i)
    {
        var panel = Panel;
        float x = panel.X + Gap;
        foreach (var c in Shown.Take(i)) x += CardW(c) + Gap;
        return new Box(x, panel.Y + Gap, CardW(Shown.ElementAt(i)), CardH);
    }

    Box ThumbBox(int i) { var b = CardBox(i); return new Box(b.X + Pad, b.Y + TitleH, b.W - 2 * Pad, ThumbH); }
    Box CloseBox(int i) { var b = CardBox(i); return new Box(b.Right - 26 * S, b.Y + 5 * S, 20 * S, 20 * S); }

    /// <summary>
    /// The window: a strip as wide as the screen, from the Dock's icons up past the tallest the cards can be over
    /// the most magnified icon. It stays put as the pointer goes from app to app (a window that moved or changed
    /// size as the cards did would flash); its region, the cards' panel, follows at once.
    /// </summary>
    public override Box Bounds
    {
        get
        {
            var d = Ctx.Config.Dock;
            float iconMax = Math.Clamp(d.IconSize, 24, 160) * S * Math.Clamp(d.Magnify, 1, 3) * 1.4f;
            float top = anchor.Bottom - iconMax - 14 * S - (CardH + 2 * Gap + 22 * S) - 30 * S;
            float y = MathF.Min(top, Panel.Y - 30 * S);
            return new Box(0, y, Ctx.Width, anchor.Bottom + 30 * S - y);
        }
    }
    public override IEnumerable<Box> HitAreas => [Panel];
    public override bool QuickRegion => true;

    float Rise => (1 - Math.Clamp(reveal.Value, 0, 1)) * 10 * S;

    // ---------- frame ----------

    public override bool Tick(float dt)
    {
        if (!Visible)
        {
            if (hostShown) RemoveThumbnails();
            return false;
        }
        bool moving = reveal.Step(dt);
        if (app is not null)
        {
            // Stay while the pointer is on the cards, on the icon, or crossing the gap between them.
            var panel = Panel;
            var keep = new Box(Math.Min(panel.X, anchor.X) - 6 * S, panel.Y - 6 * S,
                Math.Max(panel.Right, anchor.Right) - Math.Min(panel.X, anchor.X) + 12 * S, anchor.Bottom - panel.Y + 12 * S);
            if (keep.Contains(Ctx.Cursor)) away = 0;
            else if ((away += dt) > 0.35f) Hide();
            if (cards.RemoveAll(c => !Win32.IsWindow(c.Hwnd)) > 0)
            {
                page = Math.Min(page, Pages - 1);
                if (cards.Count == 0) Hide();
                Dirty = true;
            }
        }
        if (hostShown && host is not null && (moving || Dirty))
        {
            host.Show(Panel);
            var shown = Shown.ToList();
            float opacity = Math.Clamp(reveal.Value * 1.5f, 0, 1);
            foreach (var c in cards) if (!shown.Contains(c)) host.Place(c.Thumb, default, 0);
            for (int i = 0; i < shown.Count; i++) host.Place(shown[i].Thumb, Fit(ThumbBox(i).Offset(0, Rise), shown[i]), opacity);
        }
        return moving;
    }

    /// <summary>The thumbnail keeps the window's own shape inside its box.</summary>
    Box Fit(Box box, Card c)
    {
        if (ThumbnailHost.SourceSize(c.Thumb) is not { } size) return box;
        var (w, h) = size;
        float k = MathF.Min(box.W / w, box.H / h);
        return new Box(box.CenterX - w * k / 2, box.CenterY - h * k / 2, w * k, h * k);
    }

    public override void CollectGlass(List<GlassShape> shapes)
    {
        var p = Panel.Offset(0, Rise);
        float r = Math.Clamp(reveal.Value, 0, 1);
        shapes.Add(GlassShape.Create(p.X, p.Y, p.W, p.H, 18 * S, GlassStyle.Panel(S) with { ShadowOpacity = 0.3f * r }));
    }

    public override void Draw(Canvas c)
    {
        c.Opacity = Math.Clamp(reveal.Value * 1.4f - 0.2f, 0, 1);
        var shown = Shown.ToList();
        for (int i = 0; i < shown.Count; i++)
        {
            var card = CardBox(i).Offset(0, Rise);
            var thumb = ThumbBox(i).Offset(0, Rise);
            if (i == hover) c.FillRoundRect(card.X, card.Y, card.W, card.H, 12 * S, new Color4(1, 1, 1, 0.14f));
            var icon = app is null ? null : Ctx.Icons.Get(app.Shortcut ?? app.Path);
            if (icon is not null) c.Image(icon, card.X + Pad, card.Y + 7 * S, 16 * S, 16 * S);
            float badge = 0;
            if (shown[i].Admin)
            {
                // runs as administrator: a small orange tag (a click that can't bring it up opens the setting for it)
                badge = Ctx.Canvas.Measure(Strings.AdminBadge, 10.5f * S, FontWeight.SemiBold) + 12 * S;
                float bx = card.Right - Pad - 26 * S - badge, by = card.Y + 7 * S;
                c.FillRoundRect(bx, by, badge, 17 * S, 8.5f * S, new Color4(0.95f, 0.55f, 0.12f, 0.9f));
                c.Text(Strings.AdminBadge, bx, by, badge, 17 * S, 10.5f * S, Ink.Primary, FontWeight.SemiBold, TextAlignment.Center, shadow: false);
                badge += 6 * S;
            }
            c.Text(shown[i].Title, card.X + Pad + 22 * S, card.Y + 2 * S, card.W - 2 * Pad - 48 * S - badge, TitleH - 4 * S, 12 * S, Ink.Primary, FontWeight.SemiBold);
            if (i == hover)
            {
                var x = CloseBox(i).Offset(0, Rise);
                c.FillCircle(x.CenterX, x.CenterY, x.W / 2, hoverClose ? new Color4(1, 0.35f, 0.33f, 0.95f) : new Color4(1, 1, 1, 0.2f));
                float k = 4 * S;
                c.Line(new Vector2(x.CenterX - k, x.CenterY - k), new Vector2(x.CenterX + k, x.CenterY + k), Ink.Primary, 1.5f * S);
                c.Line(new Vector2(x.CenterX + k, x.CenterY - k), new Vector2(x.CenterX - k, x.CenterY + k), Ink.Primary, 1.5f * S);
            }
            // Under the live picture: the app's icon, which is what shows when Windows has no picture (minimized windows).
            c.FillRoundRect(thumb.X, thumb.Y, thumb.W, thumb.H, 8 * S, new Color4(0, 0, 0, 0.18f));
            if (icon is not null && shown[i].Thumb == 0) c.Image(icon, thumb.CenterX - 24 * S, thumb.CenterY - 24 * S, 48 * S, 48 * S);
        }
        if (Pages > 1)
        {
            var p = Panel.Offset(0, Rise);
            c.Text($"{page + 1}/{Pages}", p.X, p.Bottom - Footer - 4 * S, p.W, Footer, 11.5f * S, Ink.Secondary, align: TextAlignment.Center);
        }
        c.Opacity = 1;
    }

    // ---------- input ----------

    int HitCard(Vector2 p)
    {
        int n = Shown.Count();
        for (int i = 0; i < n; i++) if (CardBox(i).Contains(p)) return i;
        return -1;
    }

    public override void OnPointerMove(Vector2 p)
    {
        int h = HitCard(p);
        bool close = h >= 0 && CloseBox(h).Inflate(3 * S).Contains(p);
        if (h != hover || close != hoverClose) { hover = h; hoverClose = close; Dirty = true; }
        away = 0;
    }

    public override void OnPointerLeave()
    {
        if (hover != -1) { hover = -1; hoverClose = false; Dirty = true; }
    }

    public override void OnPointerUp(Vector2 p)
    {
        int i = HitCard(p);
        if (i < 0) return;
        var card = Shown.ElementAt(i);
        if (CloseBox(i).Inflate(3 * S).Contains(p))
        {
            Win32.PostMessageW(card.Hwnd, Win32.WM_CLOSE, 0, 0);   // the card goes once the window is gone
            return;
        }
        Hide();
        WindowOps.Focus(card.Hwnd);
        Ctx.CheckSwitched(card.Hwnd);
    }

    public override void OnWheel(Vector2 p, int delta)
    {
        int next = Math.Clamp(page + (delta < 0 ? 1 : -1), 0, Pages - 1);
        if (next != page) { page = next; hover = -1; Dirty = true; }
    }

    // ---------- live thumbnails ----------

    void AddThumbnails()
    {
        host ??= new ThumbnailHost(Ctx.Origin);
        foreach (var c in cards) c.Thumb = host.Register(c.Hwnd);
        host.Show(Panel);
        hostShown = true;
    }

    void RemoveThumbnails()
    {
        Unregister(cards);
        host?.Hide();
        hostShown = false;
    }

    static void Unregister(IEnumerable<Card> list)
    {
        foreach (var c in list) { ThumbnailHost.Unregister(c.Thumb); c.Thumb = 0; }
    }
}
