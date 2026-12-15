using System.Numerics;
using GlassDock.Core;
using GlassDock.Graphics;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// The right-click menu, made of the same glass as the rest of the shell: a frosted
/// sheet at the pointer with rounded rows, the macOS blue highlight under the pointer
/// and thin lines between groups. It opens toward wherever there's room, fades in,
/// takes the keyboard (↑ ↓ Enter, Esc closes) and closes when anything else is clicked.
/// The host decides what happens around it (see ShellHost.ShowMenu).
/// </summary>
public sealed class ContextMenu : ShellPart
{
    IReadOnlyList<(string? label, Action? action)> items = [];
    Box box;
    int hover = -1;
    bool open;
    Spring appear = new(0, 0.16f, 1f, 0.002f);
    Vector2 anchor;   // the corner the menu grows from (the pointer)

    public ContextMenu(ShellContext ctx) : base(ctx) { }

    // A row that is one of a few choices starts with one of these: its tick (or the room for it) is drawn before it.
    const char Ticked = '\u0001', Unticked = '\u0002';
    /// <summary>A row that is one of a few choices: ticked when it's the one picked now.</summary>
    public static string Choice(bool picked, string label) => (picked ? Ticked : Unticked) + label;
    static bool IsChoice(string label) => label.Length > 0 && label[0] is Ticked or Unticked;
    static string Plain(string label) => IsChoice(label) ? label[1..] : label;
    bool choices;   // some rows are choices: every row's text moves over for the ticks
    float TickRoom => choices ? 18 * S : 0;

    /// <summary>Called with the chosen item's action (the host closes the menu first).</summary>
    public Action<Action?>? Chosen { get; set; }
    /// <summary>The focused window the menu belongs to (e.g. All apps), or 0.</summary>
    public nint Owner { get; private set; }
    public bool IsOpen => open;

    public override bool Activatable => true;
    public override bool Visible => open;
    public override Box Bounds => open ? box.Inflate(28 * S) : new Box(0, 0, 1, 1);
    public override IEnumerable<Box> HitAreas => [box];

    float tight = 1;   // a long menu on a small screen: its rows closer together
    float FontSize => 13 * S * MathF.Max(0.8f, tight);
    float RowH => 28 * S * tight;
    float SeparatorH => 11 * S * tight;
    float Pad => 6 * S;
    float Radius => 13 * S;

    /// <param name="openUp">Opens upward from <paramref name="at"/> (from the Dock), its bottom edge there.</param>
    public void Open(IReadOnlyList<(string? label, Action? action)> list, Vector2 at, nint owner, bool openUp = false)
    {
        items = list;
        Owner = owner;
        hover = -1;
        choices = items.Any(i => i.label is { } l && IsChoice(l));
        float margin = 8 * S;
        tight = 1;
        float whole = items.Sum(i => i.label is null ? SeparatorH : RowH), room = Ctx.Height - 2 * margin - 2 * Pad;
        if (whole > room) tight = MathF.Max(0.5f, room / whole);
        float textW = items.Where(i => i.label is not null).Select(i => Ctx.Canvas.Measure(Plain(i.label!), FontSize)).DefaultIfEmpty(0).Max();
        float w = Math.Clamp(textW + 2 * Pad + 36 * S + TickRoom, 190 * S, 440 * S);
        float h = 2 * Pad + items.Sum(i => i.label is null ? SeparatorH : RowH);
        // Down and to the right of the pointer, flipped when that would leave the screen
        // (from the Dock it opens upward).
        float x = at.X + 2 * S, y = at.Y + 2 * S;
        if (x + w > Ctx.Width - margin) x = at.X - w - 2 * S;
        if (openUp || y + h > Ctx.Height - margin) y = at.Y - h - 2 * S;
        x = Math.Clamp(x, margin, MathF.Max(margin, Ctx.Width - w - margin));
        y = Math.Clamp(y, margin, MathF.Max(margin, Ctx.Height - h - margin));
        box = new Box(MathF.Round(x), MathF.Round(y), MathF.Ceiling(w), MathF.Ceiling(h));
        anchor = new Vector2(Math.Clamp(at.X, box.X, box.Right), Math.Clamp(at.Y, box.Y, box.Bottom));
        open = true;
        appear.Snap(0);
        appear.Target = 1;
        Dirty = true;
    }

    public void Close()
    {
        open = false;
        hover = -1;
        Dirty = true;
    }

    Box RowBox(int index)
    {
        float y = box.Y + Pad;
        for (int k = 0; k < index; k++) y += items[k].label is null ? SeparatorH : RowH;
        return new Box(box.X + Pad, y, box.W - 2 * Pad, items[index].label is null ? SeparatorH : RowH);
    }

    bool Selectable(int i) => i >= 0 && i < items.Count && items[i].label is not null && items[i].action is not null;

    int RowAt(Vector2 p)
    {
        if (!box.Contains(p)) return -1;
        for (int i = 0; i < items.Count; i++)
            if (Selectable(i) && RowBox(i).Contains(p)) return i;
        return -1;
    }

    // The menu grows out of the pointer by a few percent while it fades in.
    float Scale => 0.94f + 0.06f * Math.Clamp(appear.Value, 0, 1);
    Box Grown => new(anchor.X + (box.X - anchor.X) * Scale, anchor.Y + (box.Y - anchor.Y) * Scale, box.W * Scale, box.H * Scale);

    public override bool Tick(float dt) => appear.Step(dt);

    public override void CollectGlass(List<GlassShape> shapes)
    {
        if (!open) return;
        var g = Grown;
        // Panel glass, frosted and darkened further: menu text has to read over anything.
        var panel = GlassStyle.Panel(S);
        float a = Math.Clamp(appear.Value * 1.4f, 0, 1);
        var style = panel with
        {
            Frost = panel.Frost,
            Tint = new Vector4(0.07f, 0.08f, 0.13f, 0.22f * a),
            ShadowOpacity = 0,   // its window region is the menu itself (see GlassStyle.Unshadowed)
        };
        shapes.Add(GlassShape.Create(g.X, g.Y, g.W, g.H, Radius * Scale, style));
    }

    public override void Draw(Canvas c)
    {
        if (!open) return;
        var saved = c.Context.Transform;
        c.Context.Transform = Matrix3x2.CreateScale(Scale, anchor) * saved;
        c.Opacity = Math.Clamp(appear.Value * 1.4f, 0, 1);
        c.Moving = !appear.AtRest;
        c.DarkInk = Ink.IsLight(GlassBrightness(box, 0.22f));
        for (int i = 0; i < items.Count; i++)
        {
            var r = RowBox(i);
            if (items[i].label is not string label)
            {
                c.Line(new Vector2(r.X + 8 * S, r.CenterY), new Vector2(r.Right - 8 * S, r.CenterY), new Color4(1, 1, 1, 0.16f), 1 * S);
                continue;
            }
            bool enabled = Selectable(i);
            if (i == hover) c.FillRoundRect(r.X, r.Y, r.W, r.H, 7 * S, Ink.Blue);
            if (label.Length > 0 && label[0] == Ticked) Glyphs.Check(c, r.X + 12 * S + 6 * S, r.CenterY, 11 * S, enabled ? Ink.Primary : Ink.Dim, S);
            c.Text(Plain(label), r.X + 12 * S + TickRoom, r.Y, r.W - 24 * S - TickRoom, r.H, FontSize, enabled ? Ink.Primary : Ink.Dim, shadow: i != hover);
        }
        c.Moving = false;
        c.DarkInk = false;
        c.Opacity = 1;
        c.Context.Transform = saved;
    }

    // ---------- input ----------

    void Choose(int i)
    {
        if (!Selectable(i)) return;
        Chosen?.Invoke(items[i].action);
    }

    public override void OnPointerMove(Vector2 p)
    {
        int h = RowAt(p);
        if (h != hover) { hover = h; Dirty = true; }
    }

    public override void OnPointerLeave()
    {
        if (hover != -1) { hover = -1; Dirty = true; }
    }

    public override bool OnPointerDown(Vector2 p) => false;
    public override void OnPointerUp(Vector2 p) => Choose(RowAt(p));
    // Like macOS, releasing the right button on an item chooses it too.
    public override void OnRightClick(Vector2 p) => Choose(RowAt(p));

    public override void OnKey(int vk)
    {
        switch (vk)
        {
            case 0x26: Move(-1); break;            // up
            case 0x28: Move(+1); break;            // down
            case 0x0D: case 0x20: Choose(hover); break;   // Enter, Space
        }
    }

    void Move(int step)
    {
        // From nothing highlighted, ↓ starts at the top and ↑ at the bottom; skips lines.
        int i = hover >= 0 ? hover : step > 0 ? -1 : items.Count;
        for (int n = 0; n < items.Count; n++)
        {
            i = ((i + step) % items.Count + items.Count) % items.Count;
            if (Selectable(i)) { hover = i; Dirty = true; return; }
        }
    }
}
