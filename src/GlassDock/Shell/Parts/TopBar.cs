using System.Numerics;
using GlassDock.Graphics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// The status block at the top right, like an iPad's status bar: only what's worth a
/// glance every day — CPU / GPU, the time, this PC's battery on a laptop,
/// the microphone / camera dots — and the Control Center switch. Each opens its panel
/// right underneath. There is no bar across the screen: the rest of the strip is
/// see-through and lets clicks through, but it stays reserved so maximized windows
/// never slide their title-bar buttons under the block. The block can be dragged
/// anywhere (right-click to send it back); the panels follow it.
/// </summary>
public sealed class TopBar : ShellPart
{
    enum Item { None, Stats, Clock, ControlCenter }

    Item hover;
    // dragging
    bool pressed, dragged;
    Vector2 pressAt, pressOffset;

    public TopBar(ShellContext ctx) : base(ctx)
    {
        Strip = new Box(0, 0, ctx.Width, Height(ctx.S));
        ctx.StatusBlock = Block;
    }

    /// <summary>The strip the block lives in (set by the host from the app bar it registered).</summary>
    public Box Strip { get => strip; set { strip = value; Ctx.StatusBlock = Block; } }
    Box strip;

    public static float Height(float s) => 46 * s;

    // Only on its own: when it's set to live in the Dock, the Dock shows the time instead.
    public override bool Visible => !Ctx.StatusInDock;
    // The window goes wherever the block is (and the card of programs using too much, when it shows).
    public override Box Bounds
    {
        get
        {
            var b = Block.Inflate(16 * S);
            if (AlertCard is not { } card) return b;
            var a = card.Inflate(16 * S);
            float x = MathF.Min(b.X, a.X), y = MathF.Min(b.Y, a.Y);
            return new Box(x, y, MathF.Max(b.Right, a.Right) - x, MathF.Max(b.Bottom, a.Bottom) - y);
        }
    }
    // Only the block takes clicks (and is drawn); with room for its soft shadow. The card takes the pointer, which sends it away.
    public override IEnumerable<Box> HitAreas => AlertCard is { } card ? [Block.Inflate(12 * S), card.Inflate(2 * S)] : [Block.Inflate(12 * S)];

    UsageAlert? usage;
    UsageAlert Usage => usage ??= new UsageAlert(Ctx);

    /// <summary>Programs using too much: a card by the CPU / GPU figures, on the side the panels open to (see <see cref="UsageAlert"/>).</summary>
    Box? AlertCard
    {
        get
        {
            if (Ctx.StatusInDock || !Stats || pressed || Ctx.OpenPanel is not null || Ctx.MenuOpen()) return null;   // in the Dock, the Dock shows it
            var list = Usage.Current;
            if (list.Count == 0) return null;
            var stats = ItemBox(Item.Stats);
            var size = Usage.Size(list);
            float x = Math.Clamp(stats.CenterX - size.X / 2, 8 * S, Ctx.Width - size.X - 8 * S);
            float y = OpensUp(Ctx) ? Block.Y - 10 * S - size.Y : Block.Bottom + 10 * S;
            return new Box(x, y, size.X, size.Y);
        }
    }

    float Pad => 6 * S;
    float ItemH => 26 * S;
    bool Stats => Ctx.Config.Appearance.ShowStats;
    string StatsText => $"CPU {Ctx.Stats.CpuPercent:0}%   GPU {Ctx.Stats.GpuPercent:0}%";
    float StatsW => Stats ? Ctx.Canvas.Measure(StatsText, 12 * S, FontWeight.SemiBold) + 40 * S : 0;
    float ClockW => Ctx.Canvas.Measure(Strings.TimeOnly(Ctx.Now), 13.5f * S, FontWeight.SemiBold) + 22 * S;
    float BatteryW => Ctx.PcBattery is null ? 0 : 70 * S;
    float DotsW => (Ctx.CameraInUse ? 12 * S : 0) + (Ctx.MicInUse ? 12 * S : 0) + (Ctx.CameraInUse || Ctx.MicInUse ? 6 * S : 0);

    /// <summary>The glass block: right-aligned in the strip, or where the user dragged it.</summary>
    Box Block
    {
        get
        {
            float w = 2 * Pad + DotsW + BatteryW + StatsW + ClockW + 36 * S, h = 34 * S;
            var a = Ctx.Config.Appearance;
            float x = Math.Clamp(Strip.Right - 10 * S - w + a.StatusX * S, 0, Ctx.Width - w);
            float y = Math.Clamp(Strip.Y + 6 * S + a.StatusY * S, 0, Ctx.Height - h);
            return new Box(x, y, w, h);
        }
    }

    /// <summary>
    /// Where a panel of this size opens from the block: just under it, right edges lined
    /// up, on screen; from the time in the Dock, just above it instead.
    /// </summary>
    /// <summary>
    /// The status block's panels open upward when it's in the Dock or in the lower half of the screen (taken out
    /// of the Dock and left low), else they drop down from it.
    /// </summary>
    public static bool OpensUp(ShellContext ctx) => ctx.StatusInDock || ctx.StatusBlock.CenterY > ctx.Height / 2f;

    public static Box PanelSpot(ShellContext ctx, float width, float height)
    {
        var b = ctx.StatusBlock;
        float x = Math.Clamp(b.Right - width, 10 * ctx.S, ctx.Width - width - 10 * ctx.S);
        float y = OpensUp(ctx)
            ? MathF.Max(10 * ctx.S, b.Y - 14 * ctx.S - height)
            : Math.Clamp(b.Bottom + 6 * ctx.S, 0, MathF.Max(0, ctx.Height - height - 10 * ctx.S));
        return new Box(x, y, width, height);
    }

    public override bool Tick(float dt)
    {
        if (!Ctx.StatusInDock) Ctx.StatusBlock = Block;   // for the panels (in the Dock, the Dock sets it)
        return false;
    }

    Box ItemBox(Item item)
    {
        var b = Block;
        float cy = b.CenterY, right = b.Right - Pad;
        var cc = new Box(right - 36 * S, cy - ItemH / 2, 36 * S, ItemH);
        var clock = new Box(cc.X - ClockW, cy - ItemH / 2, ClockW, ItemH);
        var stats = new Box(clock.X - StatsW, cy - ItemH / 2, StatsW, ItemH);
        return item switch { Item.ControlCenter => cc, Item.Clock => clock, Item.Stats => stats, _ => default };
    }

    Item HitTest(Vector2 p)
    {
        foreach (var item in new[] { Item.Stats, Item.Clock, Item.ControlCenter })
            if (ItemBox(item) is { W: > 0 } b && b.Contains(p)) return item;
        return Item.None;
    }

    bool IsOpen(Item item) => (item, Ctx.OpenPanel) switch
    {
        (Item.Clock, "time") or (Item.Stats, "sys") or (Item.ControlCenter, "cc") => true,
        _ => false,
    };

    public override void CollectGlass(List<GlassShape> shapes)
    {
        // Darker, calmer glass than the Dock (its darkness is a setting), so white text reads on any wallpaper.
        float tint = Math.Clamp(Ctx.Config.Appearance.BarTint, 0, 1);
        var clear = GlassStyle.Clear(S);
        var style = clear with
        {
            Tint = new Vector4(0.04f, 0.04f, 0.07f, 0.12f + 0.55f * tint),
            RimLight = GlassStyle.Reflection * (0.85f - 0.4f * tint),
            Frost = Math.Max(clear.Frost, 0.25f * tint),
            ShadowOpacity = 0.12f,
            ShadowSize = 8 * S,
        };
        var b = Block;
        shapes.Add(GlassShape.Create(b.X, b.Y, b.W, b.H, b.H / 2, style));
        if (AlertCard is { } card) Usage.CollectGlass(shapes, card);
    }

    public override void Draw(Canvas c)
    {
        // White on its dark glass; on a soft surface, the text colour that surface wants.
        c.DarkInk = Ctx.Soft && SoftSurfaces && Ink.IsLight(SoftUI.Brightness);
        foreach (var item in new[] { Item.Stats, Item.Clock, Item.ControlCenter })
        {
            if (item != hover && !IsOpen(item)) continue;
            var b = ItemBox(item);
            if (b.W > 0) c.FillRoundRect(b.X, b.Y, b.W, b.H, b.H / 2, IsOpen(item) ? new Color4(1, 1, 1, 0.24f) : Ink.Hover);
        }

        var clock = ItemBox(Item.Clock);
        c.Text(Strings.TimeOnly(Ctx.Now), clock.X, clock.Y, clock.W, clock.H, 13.5f * S, Ink.Primary, FontWeight.SemiBold, TextAlignment.Center);

        var stats = ItemBox(Item.Stats);
        if (stats.W > 0)
        {
            Glyphs.Chip(c, stats.X + 16 * S, stats.CenterY, 14 * S, S, Ink.Secondary);
            // Orange while a program uses too much, also after its card was sent away.
            var ink = Ctx.Stats.Programs.High.Count == 0 ? Ink.Primary : c.DarkInk ? new Color4(0.78f, 0.33f, 0f, 1) : Ink.Orange;
            c.Text(StatsText, stats.X + 30 * S, stats.Y, stats.W - 30 * S, stats.H, 12 * S, ink, FontWeight.SemiBold);
        }

        float x = stats.X;
        if (Ctx.PcBattery is { } battery)
        {
            var (percent, charging) = battery;
            Glyphs.Battery(c, x - 30 * S, stats.CenterY, 24 * S, percent, charging, S);
            c.Text($"{percent}%", x - 72 * S, stats.Y, 40 * S, stats.H, 12 * S, Ink.Primary, FontWeight.SemiBold, TextAlignment.Trailing);
            x -= BatteryW;
        }
        // iPhone-style privacy dots: orange = microphone in use, green = camera in use.
        float dotX = x - 8 * S;
        if (Ctx.CameraInUse) { c.FillCircle(dotX, stats.CenterY, 4 * S, Ink.Green); dotX -= 12 * S; }
        if (Ctx.MicInUse) c.FillCircle(dotX, stats.CenterY, 4 * S, Ink.Orange);

        var cc = ItemBox(Item.ControlCenter);
        Glyphs.ControlCenter(c, cc.CenterX, cc.CenterY, 18 * S, S);
        c.DarkInk = false;
        if (AlertCard is { } card) Usage.Draw(c, card, Usage.Current, Ink.IsLight(GlassBrightness(card)));
    }

    public override void OnPointerMove(Vector2 p)
    {
        if (pressed)
        {
            if (!dragged && Vector2.Distance(p, pressAt) > 5 * S) { dragged = true; Ctx.SetPanel(null); }
            if (dragged)
            {
                var a = Ctx.Config.Appearance;
                a.StatusX = pressOffset.X + (p.X - pressAt.X) / S;
                a.StatusY = MathF.Max(0, pressOffset.Y + (p.Y - pressAt.Y) / S);
                Ctx.StatusBlock = Block;
                Dirty = true;
            }
            return;
        }
        if (AlertCard is { } card && card.Inflate(2 * S).Contains(p)) { Usage.Dismiss(); Dirty = true; }
        var h = HitTest(p);
        if (h != hover) { hover = h; Dirty = true; }
    }

    public override void OnPointerLeave()
    {
        if (hover != Item.None) { hover = Item.None; Dirty = true; }
    }

    public override bool OnPointerDown(Vector2 p)
    {
        pressed = true;
        dragged = false;
        pressAt = p;
        pressOffset = new Vector2(Ctx.Config.Appearance.StatusX, Ctx.Config.Appearance.StatusY);
        return true;   // keep the mouse while dragging
    }

    public override void OnPointerUp(Vector2 p)
    {
        bool wasDrag = dragged;
        pressed = dragged = false;
        if (wasDrag) { Ctx.Store.Save(); Dirty = true; return; }
        switch (HitTest(p))
        {
            case Item.Clock: Ctx.TogglePanel("time"); break;
            case Item.Stats: Ctx.TogglePanel("sys"); break;
            case Item.ControlCenter: Ctx.TogglePanel("cc"); break;
            default: Ctx.SetPanel(null); break;
        }
        Dirty = true;
    }

    public override void OnRightClick(Vector2 p) =>
        Ctx.ShowMenu([(Strings.StatusToDock, () => { Ctx.Config.Appearance.StatusPlace = "dock"; Ctx.SetPanel(null); Ctx.Store.Save(); Ctx.ApplySettings(true); }),
            (Strings.StatusHome, () => { Ctx.Config.Appearance.StatusX = 0; Ctx.Config.Appearance.StatusY = 0; Ctx.Store.Save(); Dirty = true; }), (null, null)]);
}
