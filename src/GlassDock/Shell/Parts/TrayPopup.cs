using System.Numerics;
using GlassDock.Core;
using GlassDock.Graphics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// The tray, opened from the chevron right of the Dock's line: the notification-area
/// programs (Steam, Discord, Razer...) and whatever the user dropped on the Dock come
/// shooting out of the chevron one after another and land in a grid on a sheet of
/// frosted glass that grows out of it; closing pulls them back in. Click, double-click and
/// right-click a program as on the taskbar (the program hears each and does what it does: opens
/// its window, its own menu); Shift + right-click for GlassDock's menu (hide it, put it in the
/// Dock, remove it). It closes when anything else is clicked or a program's window comes up.
/// </summary>
public sealed class TrayPopup : ShellPart
{
    readonly Dock dock;
    Spring progress = new(0, 0.46f, 0.84f, 0.0005f);
    int hover = -1;
    List<Dock.TrayEntry> entries = [];
    // Dragging an icon into another place: which one, where it's held now, where it would go.
    int pressed = -1, dragTo = -1;
    bool dragging;
    Vector2 pressAt, dragAt;

    public TrayPopup(ShellContext ctx, Dock dock) : base(ctx) => this.dock = dock;

    public bool IsOpen => progress.Target > 0;
    public override bool Visible => progress.Target > 0 || progress.Value > 0.01f;
    public override bool Activatable => true;
    float P => Math.Clamp(progress.Value, 0, 1.2f);
    bool Settled => progress.AtRest && IsOpen;

    public void Open()
    {
        Apps.TrayHost.LearnFromExplorer();   // programs that never told GlassDock about their icon
        entries = dock.TrayEntries;
        hover = -1;
        progress.Target = 1;
        Dirty = true;
    }

    public void Close()
    {
        progress.Target = 0;
        hover = -1;
        handoffAt = 0;
        lastClick = null;
        Dirty = true;
    }

    // When a program's own menu was asked for: the sheet stays open under it, unfocused.
    long handoffAt;
    /// <summary>A program's menu was just asked for, so the sheet losing focus to it doesn't close it.</summary>
    public bool HandingOff => handoffAt != 0 && Environment.TickCount64 - handoffAt < 3000;

    float Pad => 12 * S;
    float HeaderH => 32 * S;
    float CellW => 72 * S;
    float CellH => 64 * S;
    float IconSize => 26 * S;
    /// <summary>How far below a cell's top its icon starts.</summary>
    float IconTop => 8 * S;
    int Columns => Math.Clamp(entries.Count, 3, 4);   // four to a row at most
    int RowCount => Math.Max(1, (entries.Count + Columns - 1) / Columns);

    /// <summary>Above the chevron, its middle lined up with it, on screen.</summary>
    Box Content
    {
        get
        {
            var icon = dock.TrayBox;
            float w = Columns * CellW + 2 * Pad, h = HeaderH + RowCount * CellH + Pad;
            float x = Math.Clamp(icon.CenterX - w / 2, 10 * S, Ctx.Width - w - 10 * S);
            float y = MathF.Max(10 * S, dock.DockTop - 12 * S - h);
            return new Box(x, y, w, h);
        }
    }

    /// <summary>Where everything comes out of: the chevron.</summary>
    Vector2 Mouth { get { var t = dock.TrayBox; return new Vector2(t.CenterX, t.CenterY); } }

    /// <summary>Where entry i sits now: while one is dragged, the others make room where it would go.</summary>
    int Place(int i)
    {
        if (!dragging || pressed < 0 || i == pressed) return i;
        if (pressed < dragTo && i > pressed && i <= dragTo) return i - 1;
        if (pressed > dragTo && i >= dragTo && i < pressed) return i + 1;
        return i;
    }

    Box Cell(int i)
    {
        var p = Content;
        return new Box(p.X + Pad + (i % Columns) * CellW, p.Y + HeaderH + (i / Columns) * CellH, CellW, CellH);
    }

    static float Ease(float t) { t = Math.Clamp(t, 0, 1); return 1 - (1 - t) * (1 - t) * (1 - t); }

    /// <summary>How far item i is on its way out (0 = in the chevron, 1 = landed): one after another.</summary>
    float Flight(int i)
    {
        float spread = MathF.Min(0.45f, 0.08f * entries.Count);
        float delay = entries.Count > 1 ? spread * i / (entries.Count - 1) : 0;
        return Math.Clamp((P - delay) / (1 - spread), 0, 1.1f);
    }

    /// <summary>The sheet of glass as it grows out of the chevron.</summary>
    Box Sheet
    {
        get
        {
            var c = Content;
            var m = Mouth;
            float e = Ease(P * 1.15f);
            return new Box(m.X + (c.X - m.X) * e, m.Y + (c.Y - m.Y) * e, c.W * e, c.H * e);
        }
    }

    /// <summary>While an icon is dragged: from just over the sheet down to the screen's bottom, so it can be carried onto the Dock.</summary>
    Box DragArea
    {
        get
        {
            float top = MathF.Max(0, Content.Y - 60 * S);
            return new Box(0, top, Ctx.Width, Ctx.Height - top);
        }
    }

    public override Box Bounds
    {
        get
        {
            if (dragging) return DragArea;
            var c = Content;
            var t = dock.TrayBox;
            float x = MathF.Min(c.X, t.X), y = MathF.Min(c.Y, t.Y);
            return new Box(x, y, MathF.Max(c.Right, t.Right) - x, MathF.Max(c.Bottom, t.Bottom) - y).Inflate(30 * S);
        }
    }

    // Settled, only the sheet takes clicks; while things fly the window also covers their way down to the chevron.
    public override IEnumerable<Box> HitAreas
    {
        get
        {
            var c = Content;
            if (dragging) return [DragArea];
            if (Settled) return [c.Inflate(6 * S)];
            var t = dock.TrayBox;
            float x = MathF.Min(c.X, t.X), y = MathF.Min(c.Y, t.Y);
            return [new Box(x, y, MathF.Max(c.Right, t.Right) - x, MathF.Max(c.Bottom, t.Bottom) - y).Inflate(6 * S)];
        }
    }

    public override bool Tick(float dt)
    {
        // Programs come and go while it's open.
        if (IsOpen && !ReferenceEquals(entries, dock.TrayEntries)) { entries = dock.TrayEntries; Dirty = true; }
        if (checkRelease is { } release && Environment.TickCount64 >= release.Due) { checkRelease = null; OnRightClick(release.At); }
        // Under a program's menu the sheet isn't focused, so no focus change closes it: a click
        // elsewhere does (not one in the menu, nor on the chevron, which toggles it itself).
        GlobalClicks.Listen(this, IsOpen && handoffAt != 0 && !Ctx.Offscreen);
        foreach (var click in GlobalClicks.Take(this))
        {
            var p = click - new Vector2(Ctx.Origin.X, Ctx.Origin.Y);
            if (Content.Inflate(6 * S).Contains(p) || dock.TrayBox.Contains(p)) continue;
            if (Apps.TrayHost.OtherMenuOpen() || Apps.TrayHost.MenuShowing()) continue;
            Ctx.SetPanel(null);
        }
        return progress.Step(dt);
    }

    public override void CollectGlass(List<GlassShape> shapes)
    {
        var s = Sheet;
        if (s.W < 2 || s.H < 2) return;
        shapes.Add(GlassShape.Create(s.X, s.Y, s.W, s.H, MathF.Min(18 * S, MathF.Min(s.W, s.H) / 2),
            GlassStyle.Panel(S).Unshadowed with { Opacity = Math.Clamp(P * 2, 0, 1) }));   // its region is the sheet and 6 px
    }

    public override void Draw(Canvas c)
    {
        var p = Content;
        var mouth = Mouth;
        c.Moving = !progress.AtRest;
        c.DarkInk = Ink.IsLight(GlassBrightness(p));
        float settled = Math.Clamp((P - 0.6f) / 0.4f, 0, 1);
        c.Opacity = settled;
        c.Text(Strings.TrayTitle, p.X + Pad + 4 * S, p.Y + 6 * S, p.W - 2 * Pad, HeaderH - 6 * S, 12.5f * S, Ink.Secondary, FontWeight.SemiBold);
        if (entries.Count == 0)
            c.Text(Strings.TrayEmpty, p.X + Pad, p.Y + HeaderH, p.W - 2 * Pad, CellH, 12.5f * S, Ink.Secondary, align: TextAlignment.Center);
        for (int i = 0; i < entries.Count; i++)
        {
            var cell = Cell(Place(i));
            float t = Flight(i), e = Ease(t);
            if (t <= 0) continue;
            if (dragging && i == pressed) continue;   // drawn under the pointer instead
            // Out of the chevron, up in an arc, onto its place.
            var to = new Vector2(cell.CenterX, cell.Y + IconTop + IconSize / 2);
            var at = Vector2.Lerp(mouth, to, e) + new Vector2(0, -MathF.Sin(MathF.PI * Math.Clamp(t, 0, 1)) * 26 * S);
            float size = IconSize * (0.45f + 0.55f * e);
            c.Opacity = Math.Clamp(t * 3, 0, 1);
            if (Widgets.Soft)   // in the soft style each on a button of its own, as in the Dock
            {
                float b = size * 1.45f;
                SoftUI.Raised(c, new Box(at.X - b / 2, at.Y - b / 2, b, b), b * SoftUI.Corner, b * 0.09f, b * 0.11f, pressed: i == pressed && !dragging && Landed);
            }
            else if (i == hover && Landed) c.FillRoundRect(cell.X + 3 * S, cell.Y + 2 * S, cell.W - 6 * S, cell.H - 4 * S, 12 * S, Ink.Hover);
            if (dock.EntryIcon(entries[i]) is { } bitmap) c.Image(bitmap, at.X - size / 2, at.Y - size / 2, size, size);
            else c.FillRoundRect(at.X - size / 2, at.Y - size / 2, size, size, 8 * S, Ink.Fill);
            c.Opacity = Math.Clamp((t - 0.7f) / 0.3f, 0, 1);
            c.Text(entries[i].Name, cell.X + 3 * S, cell.Y + 43 * S, cell.W - 6 * S, 19 * S, 11 * S, i == hover ? Ink.Primary : Ink.Secondary, align: TextAlignment.Center);
        }
        if (dragging && pressed >= 0 && pressed < entries.Count)
        {
            float size = IconSize * 1.12f;
            if (dock.Over(dragAt))
            {
                c.Opacity = 1;
                c.Glow(dragAt.X, dragAt.Y, size, size, new Color4(1, 1, 1, 0.35f));
            }
            c.Opacity = 0.92f;
            if (dock.EntryIcon(entries[pressed]) is { } held) c.Image(held, dragAt.X - size / 2, dragAt.Y - size / 2, size, size);
            else c.FillRoundRect(dragAt.X - size / 2, dragAt.Y - size / 2, size, size, 8 * S, Ink.Fill);
        }
        c.Opacity = 1;
        c.DarkInk = false;
        c.Moving = false;
    }

    public override bool OnPointerDown(Vector2 pt)
    {
        pressed = At(pt);
        pressAt = dragAt = pt;
        dragging = false;
        if (pressed >= 0) Dirty = true;   // a soft button goes in while it's held
        return pressed >= 0;   // keeps the mouse while the button is down, so a drag can leave the cell
    }

    public override void OnCaptureLost()
    {
        if (dragging) { dragging = false; Dirty = true; }
        pressed = -1;
    }

    /// <summary>The icons have landed (the sheet may still be easing in): clicks count from here.</summary>
    bool Landed => IsOpen && P >= 0.9f;

    int At(Vector2 pt)
    {
        if (!Landed) return -1;
        for (int i = 0; i < entries.Count; i++) if (Cell(i).Contains(pt)) return i;
        return -1;
    }

    public override void OnPointerMove(Vector2 pt)
    {
        if (pressed >= 0 && !dragging && Vector2.Distance(pt, pressAt) > 6 * S) { dragging = true; hover = -1; }
        if (dragging)
        {
            dragAt = pt;
            if (Content.Inflate(6 * S).Contains(pt)) dragTo = Math.Clamp(Nearest(pt), 0, entries.Count - 1);
            else dragTo = pressed;   // out of the sheet: the others close up again until it comes back or is let go on the Dock
            Dirty = true;
            return;
        }
        int h = At(pt);
        if (h != hover) { hover = h; Dirty = true; }
    }

    public override void OnPointerLeave()
    {
        if (hover != -1) { hover = -1; Dirty = true; }
    }

    /// <summary>The cell nearest a point (for where a dragged icon would go).</summary>
    int Nearest(Vector2 pt)
    {
        int best = 0;
        float d = float.MaxValue;
        for (int i = 0; i < entries.Count; i++)
        {
            var c = Cell(i);
            float e = Vector2.DistanceSquared(pt, new Vector2(c.CenterX, c.CenterY));
            if (e < d) { d = e; best = i; }
        }
        return best;
    }

    public override void OnPointerUp(Vector2 pt)
    {
        if (dragging)
        {
            // let go: the icons keep their new order (remembered in the config, dock.trayOrder)
            dragging = false;
            if (pressed >= 0 && pressed < entries.Count && !Content.Inflate(6 * S).Contains(pt))
            {
                // carried out of the sheet: onto the Dock it's kept there; anywhere else it goes back
                if (dock.Over(pt)) dock.KeepFromTray(entries[pressed], pt);
            }
            else if (pressed >= 0 && dragTo >= 0 && dragTo != pressed) dock.MoveTrayEntry(pressed, dragTo);
            entries = dock.TrayEntries;
            pressed = -1;
            Dirty = true;
            return;
        }
        pressed = -1;
        int i = At(pt);
        if (i < 0)
        {
            if (!Content.Contains(pt)) Ctx.SetPanel(null);   // the chevron under the flying icons: closes it
            return;
        }
        var entry = entries[i];
        var anchor = OnScreen(Cell(i));
        if (entry.App is null) { Ctx.SetPanel(null); dock.OpenEntry(entry, anchor); return; }   // a dropped file or folder: opened, like a desktop icon
        // A program: the click is its own, as on the taskbar's tray, and the sheet stays until the program's window
        // takes the keyboard (then it closes, as the taskbar's does) or something else is clicked. A second click
        // on it within Windows' double-click time is a double-click (older programs open their window on one).
        long now = Environment.TickCount64;
        if (lastClick is { } last && last.Entry == i && now - last.At <= GetDoubleClickTime())
        {
            lastClick = null;
            dock.DoubleClickEntry(entry);
            return;
        }
        lastClick = (i, now);
        dock.OpenEntry(entry, anchor);
    }

    // The last click on a program (for a double-click).
    (int Entry, long At)? lastClick;

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetDoubleClickTime();

    /// <summary>A cell's icon on screen: where programs are told their icon is (they place menus by it).</summary>
    Native.Win32.RECT OnScreen(Box cell)
    {
        float top = cell.Y + IconTop;
        return new Native.Win32.RECT
        {
            Left = (int)(Ctx.Origin.X + cell.CenterX - IconSize / 2), Top = (int)(Ctx.Origin.Y + top),
            Right = (int)(Ctx.Origin.X + cell.CenterX + IconSize / 2), Bottom = (int)(Ctx.Origin.Y + top + IconSize),
        };
    }

    // A check from outside: the release of its right-click, a tenth of a second after the press.
    (Vector2 At, long Due)? checkRelease;

    /// <summary>A check from outside: the pointer onto entry <paramref name="i"/>, then a right-click on it as by hand.</summary>
    public void CheckRightClick(int i)
    {
        if (i < 0 || i >= entries.Count || !Landed) { Core.Log.Write($"check: no tray entry {i} ({entries.Count} entries, landed {Landed})"); return; }
        var cell = Cell(i);
        var at = new Vector2(cell.CenterX, cell.Y + IconTop + IconSize / 2);
        Core.Log.Write($"check: right-click on tray entry {i}, {entries[i].Name}");
        Native.Win32.SetCursorPos((int)(Ctx.Origin.X + at.X), (int)(Ctx.Origin.Y + at.Y));
        OnRightDown(at);
        checkRelease = (at, Environment.TickCount64 + 100);
    }

    // The entry whose program heard the right button go down (-1: none).
    int rightDown = -1;

    /// <summary>
    /// The right button going down on a program: it hears it at once, as from the taskbar, and
    /// the release follows on <see cref="OnRightClick"/>. The sheet stays open under its menu.
    /// </summary>
    public override void OnRightDown(Vector2 pt)
    {
        rightDown = -1;
        int i = At(pt);
        if (i < 0 || Native.Win32.GetKeyState(0x10 /* VK_SHIFT */) < 0 || entries[i].App is not { } app) return;
        handoffAt = Environment.TickCount64;
        if (Apps.TrayHost.RightDown(app.Pids, OnScreen(Cell(i)))) rightDown = i;
        else handoffAt = 0;
    }

    public override void OnRightClick(Vector2 pt)
    {
        int i = At(pt);
        if (rightDown >= 0)
        {
            // The program's own menu, as on the taskbar, in front of the sheet, which stays open.
            rightDown = -1;
            handoffAt = Environment.TickCount64;
            Apps.TrayHost.RightUp();
            return;
        }
        if (i < 0) { Ctx.ShowAppMenu([(Strings.DockSettings, Ctx.OpenDockSettings)]); return; }
        var entry = entries[i];
        Ctx.ShowAppMenu(dock.EntryMenu(entry));
    }
}
