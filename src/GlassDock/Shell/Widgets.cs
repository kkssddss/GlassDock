using System.Numerics;
using GlassDock.Graphics;
using Vortice.Mathematics;

namespace GlassDock.Shell;

/// <summary>Colors shared by every part.</summary>
public static class Ink
{
    public static readonly Color4 Primary = new(1, 1, 1, 1);
    public static readonly Color4 Secondary = new(1, 1, 1, 0.72f);
    public static readonly Color4 Dim = new(1, 1, 1, 0.38f);
    public static readonly Color4 Hover = new(1, 1, 1, 0.20f);
    public static readonly Color4 Fill = new(1, 1, 1, 0.12f);
    public static readonly Color4 Red = new(1, 0.27f, 0.23f, 1);
    public static readonly Color4 Green = new(0.19f, 0.82f, 0.35f, 1);
    public static readonly Color4 Blue = new(0.04f, 0.52f, 1f, 1);
    public static readonly Color4 Orange = new(1f, 0.62f, 0.04f, 1);

    /// <summary>A backdrop light enough that near-black text reads better than white (brightness 0..1).</summary>
    public static bool IsLight(float backdrop) => backdrop > 0.55f;
    /// <summary>Text for straight on a blurred backdrop: white on dark, near-black on light.</summary>
    public static Color4 TextOn(float backdrop) => IsLight(backdrop) ? new Color4(0.05f, 0.05f, 0.07f, 0.9f) : Primary;
    public static Color4 SecondaryOn(float backdrop) => IsLight(backdrop) ? new Color4(0.05f, 0.05f, 0.07f, 0.62f) : Secondary;
}

public static class BoxExtensions
{
    public static Box Inflate(this Box b, float d) => new(b.X - d, b.Y - d, b.W + 2 * d, b.H + 2 * d);
    public static bool Contains(this Box b, Vector2 p) => p.X >= b.X && p.X < b.Right && p.Y >= b.Y && p.Y < b.Bottom;
    public static Box Offset(this Box b, float dx, float dy) => new(b.X + dx, b.Y + dy, b.W, b.H);
}

/// <summary>
/// Control Center style sliders, buttons and segmented controls. In the soft style (<see cref="Soft"/>, set
/// while a part with soft surfaces is drawn) they're soft too: tracks pressed into the surface, knobs and the
/// chosen segment raised out of it.
/// </summary>
public static class Widgets
{
    /// <summary>Draw the soft style's controls (the host sets it for each part it draws).</summary>
    public static bool Soft { get; set; }

    /// <summary>Thick iOS slider: white fill from the left, value 0..1.</summary>
    public static void ThickSlider(Canvas c, Box b, float value)
    {
        if (Soft)
        {
            float rr = MathF.Min(b.H / 2, b.H * SoftUI.Corner * 2);
            SoftUI.Raised(c, b, rr, b.H * 0.08f, b.H * 0.16f, pressed: true);
            float fill = Math.Max(b.H, b.W * Math.Clamp(value, 0, 1));
            SoftUI.Raised(c, new Box(b.X, b.Y, fill, b.H), rr, b.H * 0.06f, b.H * 0.12f);
            return;
        }
        float r = b.H / 2;
        c.FillRoundRect(b.X, b.Y, b.W, b.H, r, Ink.Fill);
        float w = Math.Max(b.H, b.W * Math.Clamp(value, 0, 1));
        c.FillRoundRect(b.X, b.Y, w, b.H, r, new Color4(1, 1, 1, 0.95f));
        c.StrokeRoundRect(b.X, b.Y, b.W, b.H, r, new Color4(1, 1, 1, 0.3f), 1);
    }

    /// <summary>Thin slider with a knob, value 0..1.</summary>
    public static void ThinSlider(Canvas c, Box b, float value, bool enabled = true)
    {
        if (Soft)
        {
            // a groove, its filled part dark, and a raised round knob
            float gh = MathF.Max(6, b.H * 0.45f), gy = b.CenterY - gh / 2;
            SoftUI.Raised(c, new Box(b.X, gy, b.W, gh), gh / 2, gh * 0.2f, gh * 0.35f, pressed: true);
            float kx = b.X + b.W * Math.Clamp(value, 0, 1);
            if (kx - b.X > gh) c.FillRoundRect(b.X + 1, gy + 1, kx - b.X - 2, gh - 2, (gh - 2) / 2, enabled ? SoftUI.Filled : Ink.Dim);
            float k = b.H * 1.15f;
            SoftUI.Raised(c, new Box(kx - k / 2, b.CenterY - k / 2, k, k), k / 2, k * 0.1f, k * 0.18f);
            return;
        }
        float h = Math.Max(4, b.H * 0.28f), y = b.CenterY - h / 2;
        c.FillRoundRect(b.X, y, b.W, h, h / 2, Ink.Fill);
        float x = b.X + b.W * Math.Clamp(value, 0, 1);
        c.FillRoundRect(b.X, y, x - b.X, h, h / 2, enabled ? new Color4(1, 1, 1, 0.9f) : Ink.Dim);
        float kw = b.H * 1.3f, kh = b.H;
        c.SoftShadow(x, b.CenterY + kh * 0.25f, kw * 0.55f, kh * 0.45f, 0.25f);
        c.FillRoundRect(x - kw / 2, b.CenterY - kh / 2, kw, kh, kh / 2, enabled ? new Color4(1, 1, 1, 0.97f) : Ink.Dim);
    }

    /// <summary>Slider value under the pointer (0..1).</summary>
    public static float ValueAt(Box b, Vector2 p) => Math.Clamp((p.X - b.X) / b.W, 0, 1);

    public static void RoundButton(Canvas c, Box b, bool on, bool hover)
    {
        if (Soft) { SoftUI.Raised(c, b, b.W / 2, b.W * 0.08f, b.W * 0.14f, pressed: !on); return; }
        var fill = on ? new Color4(1, 1, 1, 0.95f) : hover ? new Color4(1, 1, 1, 0.26f) : new Color4(1, 1, 1, 0.16f);
        c.FillCircle(b.CenterX, b.CenterY, b.W / 2, fill);
        c.StrokeRoundRect(b.X, b.Y, b.W, b.H, b.W / 2, new Color4(1, 1, 1, 0.3f), 1);
    }

    /// <summary>Segmented control; returns the box of each segment for hit testing.</summary>
    public static Box[] Segmented(Canvas c, Box b, string[] labels, int selected, float s)
    {
        if (Soft) return SoftSegmented(c, b, labels, selected, s);
        c.FillRoundRect(b.X, b.Y, b.W, b.H, b.H / 2, new Color4(0, 0, 0, 0.16f));
        var boxes = new Box[labels.Length];
        float w = (b.W - 6 * s) / labels.Length;
        for (int i = 0; i < labels.Length; i++)
        {
            var seg = new Box(b.X + 3 * s + i * w, b.Y + 3 * s, w, b.H - 6 * s);
            boxes[i] = seg;
            if (i == selected)
            {
                c.FillRoundRect(seg.X, seg.Y, seg.W, seg.H, seg.H / 2, new Color4(1, 1, 1, 0.92f));
                c.Text(labels[i], seg.X, seg.Y, seg.W, seg.H, 12 * s, new Color4(0.11f, 0.11f, 0.12f, 1), Vortice.DirectWrite.FontWeight.SemiBold, Vortice.DirectWrite.TextAlignment.Center, shadow: false);
            }
            else
            {
                c.Text(labels[i], seg.X, seg.Y, seg.W, seg.H, 12 * s, Ink.Secondary, align: Vortice.DirectWrite.TextAlignment.Center);
            }
        }
        return boxes;
    }

    /// <summary>The soft segmented control: a track pressed into the surface, the chosen segment raised out of it.</summary>
    static Box[] SoftSegmented(Canvas c, Box b, string[] labels, int selected, float s)
    {
        SoftUI.Raised(c, b, MathF.Min(b.H / 2, b.H * SoftUI.Corner * 2), b.H * 0.08f, b.H * 0.16f, pressed: true);
        var boxes = new Box[labels.Length];
        float w = (b.W - 6 * s) / labels.Length;
        for (int i = 0; i < labels.Length; i++)
        {
            var seg = new Box(b.X + 3 * s + i * w, b.Y + 3 * s, w, b.H - 6 * s);
            boxes[i] = seg;
            if (i == selected) SoftUI.Raised(c, seg, MathF.Min(seg.H / 2, seg.H * SoftUI.Corner * 2), seg.H * 0.08f, seg.H * 0.16f);
            c.Text(labels[i], seg.X, seg.Y, seg.W, seg.H, 12 * s, i == selected ? Ink.Primary : Ink.Secondary,
                i == selected ? Vortice.DirectWrite.FontWeight.SemiBold : Vortice.DirectWrite.FontWeight.Normal, Vortice.DirectWrite.TextAlignment.Center, shadow: false);
        }
        return boxes;
    }

    /// <summary>A soft switch: a track pressed into the surface (tinted when on) and a raised round knob.</summary>
    public static void SoftSwitch(Canvas c, Box b, bool on)
    {
        SoftUI.Raised(c, b, b.H / 2, b.H * 0.1f, b.H * 0.18f, pressed: true);
        if (on) c.FillRoundRect(b.X + 2, b.Y + 2, b.W - 4, b.H - 4, (b.H - 4) / 2, new Color4(SoftUI.Accent.R, SoftUI.Accent.G, SoftUI.Accent.B, 0.75f));
        float k = b.H - 6, x = on ? b.Right - 3 - k : b.X + 3;
        SoftUI.Raised(c, new Box(x, b.Y + 3, k, k), k / 2, k * 0.08f, k * 0.14f);
    }

    /// <summary>A soft push button with its text.</summary>
    public static void SoftButton(Canvas c, Box b, string text, bool down, float s)
    {
        SoftUI.Raised(c, b, MathF.Min(b.H / 2, b.H * SoftUI.Corner * 2), b.H * 0.1f, b.H * 0.16f, pressed: down);
        c.Text(text, b.X, b.Y, b.W, b.H, 12.5f * s, Ink.Primary, align: Vortice.DirectWrite.TextAlignment.Center, shadow: false);
    }

    /// <summary>A pill row like a dropdown: label on the left, chevron on the right.</summary>
    public static void PickerRow(Canvas c, Box b, string text, bool open, bool hover, float s)
    {
        if (Soft) SoftUI.Raised(c, b, MathF.Min(b.H / 2, b.H * SoftUI.Corner * 2), b.H * 0.08f, b.H * 0.14f, pressed: open);
        else
        {
            c.FillRoundRect(b.X, b.Y, b.W, b.H, b.H / 2, hover ? new Color4(1, 1, 1, 0.2f) : Ink.Fill);
            c.StrokeRoundRect(b.X, b.Y, b.W, b.H, b.H / 2, new Color4(1, 1, 1, 0.28f), 1);
        }
        c.Text(text, b.X + 14 * s, b.Y, b.W - 44 * s, b.H, 12.5f * s, Ink.Primary);
        Glyphs.Chevron(c, new Vector2(b.Right - 18 * s, b.CenterY), 4.5f * s, open, s);
    }
}
