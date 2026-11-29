using System.Numerics;
using GlassDock.Core;
using GlassDock.Graphics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// Opens from the Dock controls icon, like the Control Center: the things changed most, right there: the
/// Dock's style, its icons' size, how much they grow under the pointer and how far apart they are, the
/// Dock's width and height, how high the icons sit in it, and how high the Dock sits on the screen.
/// "More Dock settings…" opens the Dock's page of the Settings window for everything else.
/// </summary>
public sealed class DockQuick(ShellContext ctx, Dock dock) : PanelPart(ctx)
{
    enum Hit { None, Style, Tone, Slider, More }

    sealed record Slider(string Label, float Min, float Max, Func<float> Get, Action<float> Set, Func<float, string> Format);

    (Hit hit, int index) hover;
    int dragging = -1;
    Box? held;   // where the panel is while a slider is dragged: it stays put as the Dock under it changes

    DockSettings D => Ctx.Config.Dock;

    /// <summary>Only what the style uses: a width for something spanning the Dock, a height for a slab.</summary>
    Slider[] Sliders
    {
        get
        {
            var list = new List<Slider>
            {
                new(Strings.SetIconSize, 24, 160, () => D.IconSize, v => D.IconSize = v, v => $"{v:0} px"),
                new(Strings.SetMagnify, 1, 3, () => D.Magnify, v => D.Magnify = v, v => $"{v:0.00}×"),
                new(Strings.SetGap, 0, 64, () => D.Gap, v => D.Gap = v, v => $"{v:0} px"),
            };
            if (Dock.HasWidth(D.Style)) list.Add(new(Strings.SetDockWidth, 0, MathF.Floor(Ctx.Width / S), () => D.Width, v => D.Width = v, v => v < 1 ? Strings.Auto : $"{v:0} px"));
            if (Dock.HasBody(D.Style))
            {
                list.Add(new(Strings.SetDockTall, 0, 400, () => D.Height, v => D.Height = v, v => v < 1 ? Strings.Auto : $"{v:0} px"));
                list.Add(new(Strings.SetIconRise, 0, 300, () => D.IconRise, v => D.IconRise = v, v => $"{v:0} px"));
            }
            list.Add(new(Strings.SetBottom, 0, MathF.Max(120, MathF.Floor(Ctx.Height / S - 150)), () => D.BottomMargin, v => D.BottomMargin = v, v => $"{v:0} px"));
            return [.. list];
        }
    }
    int SliderCount => Sliders.Length;

    // Above the Dock controls icon (kept on the screen), unfolding up from its bottom edge.
    protected override Box Content
    {
        get
        {
            if (held is { } h) return h;
            float w = 320 * S, height = ((Soft ? 118 : 78) + 12 + 16 + SliderCount * 50 + 12 + 44) * S;
            var icon = dock.ControlBox;
            float x = Math.Clamp(icon.CenterX - w / 2, 10 * S, Ctx.Width - w - 10 * S);
            return new Box(x, MathF.Max(10 * S, dock.DockTop - 14 * S - height), w, height);
        }
    }
    protected override bool FromBottom => true;

    /// <summary>The styles, and in the soft style its tone under them.</summary>
    Box StyleTile => new(Content.X, Content.Y, Content.W, (Soft ? 118 : 78) * S);
    bool Soft => D.Style == "soft";
    Box ToneBox => new(StyleTile.X + 14 * S, StyleTile.Y + 76 * S, StyleTile.W - 28 * S, 30 * S);
    Box SliderTile => new(Content.X, StyleTile.Bottom + 12 * S, Content.W, (16 + SliderCount * 50) * S);
    Box MoreTile => new(Content.X, SliderTile.Bottom + 12 * S, Content.W, 44 * S);
    Box StyleBox => new(StyleTile.X + 14 * S, StyleTile.Y + 36 * S, StyleTile.W - 28 * S, 30 * S);
    Box RowBox(int i) => new(SliderTile.X + 14 * S, SliderTile.Y + 8 * S + i * 50 * S, SliderTile.W - 28 * S, 50 * S);
    Box Track(int i) { var r = RowBox(i); return new Box(r.X, r.Y + 26 * S, r.W, 16 * S); }

    public override void CollectGlass(List<GlassShape> shapes)
    {
        var style = GlassStyle.Panel(S);
        AddTile(shapes, StyleTile, style, 22 * S);
        AddTile(shapes, SliderTile, style, 22 * S);
        AddTile(shapes, MoreTile, style, 22 * S);
    }

    protected override void DrawContent(Canvas c)
    {
        float pad = 14 * S;
        var st = StyleTile;
        c.Text(Strings.SetDockStyle, st.X + pad, st.Y + pad - 4 * S, st.W - 2 * pad, 20 * S, 12 * S, Ink.Secondary, FontWeight.SemiBold);
        Widgets.Segmented(c, StyleBox, Strings.DockStyleNames, Math.Max(0, Array.IndexOf(Dock.Styles, D.Style)), S);
        if (Soft) Widgets.Segmented(c, ToneBox, Strings.SoftTones, SoftUI.ToneIndex(D.SoftTone), S);

        var sliders = Sliders;
        for (int i = 0; i < sliders.Length; i++)
        {
            var r = RowBox(i);
            var s = sliders[i];
            c.Text(s.Label, r.X, r.Y + 2 * S, r.W - 74 * S, 20 * S, 12.5f * S, Ink.Primary);
            c.Text(s.Format(s.Get()), r.Right - 74 * S, r.Y + 2 * S, 74 * S, 20 * S, 12 * S, Ink.Secondary, align: TextAlignment.Trailing);
            Widgets.ThinSlider(c, Track(i), (s.Get() - s.Min) / (s.Max - s.Min));
        }

        var m = MoreTile;
        if (hover.hit == Hit.More) c.FillRoundRect(m.X, m.Y, m.W, m.H, 22 * S, new Color4(1, 1, 1, 0.12f));
        Glyphs.ControlCenter(c, m.X + 30 * S, m.CenterY, 16 * S, S);
        c.Text(Strings.MoreDockSettings, m.X + 52 * S, m.Y, m.W - 64 * S, m.H, 13 * S, Ink.Primary, FontWeight.SemiBold);
    }

    // ---------- input ----------

    (Hit, int) HitTest(Vector2 p)
    {
        if (StyleBox.Contains(p)) return (Hit.Style, Math.Clamp((int)((p.X - StyleBox.X) / (StyleBox.W / Dock.Styles.Length)), 0, Dock.Styles.Length - 1));
        if (Soft && ToneBox.Contains(p)) return (Hit.Tone, Math.Clamp((int)((p.X - ToneBox.X) / (ToneBox.W / SoftUI.Tones.Length)), 0, SoftUI.Tones.Length - 1));
        for (int i = 0; i < SliderCount; i++)
            if (Track(i).Inflate(6 * S).Contains(p)) return (Hit.Slider, i);
        if (MoreTile.Contains(p)) return (Hit.More, 0);
        return (Hit.None, 0);
    }

    public override void OnPointerMove(Vector2 p)
    {
        if (dragging >= 0) { SetSlider(dragging, p); return; }
        var h = HitTest(p);
        if (h != hover) { hover = h; Dirty = true; }
    }

    public override void OnPointerLeave()
    {
        if (dragging >= 0) return;
        hover = (Hit.None, 0);
        Dirty = true;
    }

    public override bool OnPointerDown(Vector2 p)
    {
        var (hit, i) = HitTest(p);
        if (hit != Hit.Slider) return false;
        held = Content;
        dragging = i;
        SetSlider(i, p);
        return true;
    }

    void SetSlider(int i, Vector2 p)
    {
        var s = Sliders[i];
        s.Set(s.Min + Widgets.ValueAt(Track(i), p) * (s.Max - s.Min));
        Ctx.ApplySettings(false);
        Dirty = true;
    }

    void EndDrag()
    {
        dragging = -1;
        held = null;
        Ctx.ApplySettings(true);
        Ctx.Store.Save();
        Dirty = true;
    }

    public override void OnPointerUp(Vector2 p)
    {
        if (dragging >= 0) { EndDrag(); return; }
        var (hit, i) = HitTest(p);
        switch (hit)
        {
            case Hit.Style:
                if (D.Style == Dock.Styles[i]) break;
                D.Style = Dock.Styles[i];
                Ctx.ApplySettings(true);
                Ctx.Store.Save();
                break;
            case Hit.Tone:
                D.SoftTone = SoftUI.Tones[i];
                Ctx.ApplySettings(true);
                Ctx.Store.Save();
                break;
            case Hit.More:
                Ctx.SetPanel(null);
                Ctx.OpenDockSettings();
                break;
        }
        Dirty = true;
    }

    public override void OnCaptureLost()
    {
        if (dragging >= 0) EndDrag();
    }

    /// <summary>The wheel over a slider nudges it.</summary>
    public override void OnWheel(Vector2 p, int delta)
    {
        for (int i = 0; i < SliderCount; i++)
        {
            if (!Track(i).Inflate(10 * S).Contains(p)) continue;
            var s = Sliders[i];
            s.Set(Math.Clamp(s.Get() + delta / 120f * (s.Max - s.Min) * 0.02f, s.Min, s.Max));
            Ctx.ApplySettings(true);
            Ctx.Store.Save();
            Dirty = true;
            return;
        }
    }
}
