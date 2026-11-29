using System.Numerics;
using GlassDock.Graphics;
using Vortice.Mathematics;

namespace GlassDock.Shell;

/// <summary>Small line icons drawn with Direct2D (no icon font needed).</summary>
public static class Glyphs
{
    public static void WindowsLogo(Canvas c, float cx, float cy, float size, Color4 color)
    {
        float g = size * 0.08f, q = (size - g) / 2, r = size * 0.08f;
        c.FillRoundRect(cx - size / 2, cy - size / 2, q, q, r, color);
        c.FillRoundRect(cx + g / 2, cy - size / 2, q, q, r, color);
        c.FillRoundRect(cx - size / 2, cy + g / 2, q, q, r, color);
        c.FillRoundRect(cx + g / 2, cy + g / 2, q, q, r, color);
    }

    /// <summary>The colorful Start tile used in the Dock.</summary>
    public static void StartTile(Canvas c, Box slot)
    {
        float size = slot.W * 0.72f, g = size * 0.06f, q = (size - g) / 2, r = size * 0.06f;
        float x = slot.CenterX - size / 2, y = slot.CenterY - size / 2;
        var top = new Color4(0.50f, 0.82f, 1f, 1);
        var bottom = new Color4(0.04f, 0.42f, 0.88f, 1);
        c.FillRoundRect(x, y, q, q, r, top);
        c.FillRoundRect(x + q + g, y, q, q, r, top);
        c.FillRoundRect(x, y + q + g, q, q, r, bottom);
        c.FillRoundRect(x + q + g, y + q + g, q, q, r, bottom);
    }

    /// <summary>All apps, in black and white: nine rounded squares in the Dock's ink (white, or near-black over a light background).</summary>
    public static void AllAppsTile(Canvas c, Box slot)
    {
        float size = slot.W * 0.66f, cell = size / 3, dot = cell * 0.7f;
        float x0 = slot.CenterX - size / 2, y0 = slot.CenterY - size / 2;
        var ink = c.DarkInk ? new Color4(0.07f, 0.07f, 0.09f, 0.9f) : new Color4(1, 1, 1, 0.95f);
        for (int i = 0; i < 9; i++)
            c.FillRoundRect(x0 + (i % 3) * cell + (cell - dot) / 2, y0 + (i / 3) * cell + (cell - dot) / 2, dot, dot, dot * 0.32f, ink);
    }

    /// <summary>The Dock's own controls: a small Dock with three sliders over it.</summary>
    public static void DockControlTile(Canvas c, Box slot, float s)
    {
        float w = slot.W * 0.62f, x = slot.CenterX - w / 2, top = slot.CenterY - slot.H * 0.26f, sw = 2.4f * s;
        for (int i = 0; i < 3; i++)
        {
            float y = top + i * slot.H * 0.15f, knob = x + w * (i == 0 ? 0.68f : i == 1 ? 0.3f : 0.52f);
            c.Line(new Vector2(x, y), new Vector2(x + w, y), new Color4(Ink.Primary.R, Ink.Primary.G, Ink.Primary.B, 0.55f), sw);
            c.FillCircle(knob, y, 3.6f * s, Ink.Primary);
        }
        float dw = slot.W * 0.7f, dh = slot.H * 0.16f, dy = slot.CenterY + slot.H * 0.2f;
        c.FillRoundRect(slot.CenterX - dw / 2, dy, dw, dh, dh / 2, new Color4(1, 1, 1, 0.35f));
        c.StrokeRoundRect(slot.CenterX - dw / 2, dy, dw, dh, dh / 2, Ink.Primary, sw * 0.8f);
    }

    public static void TaskViewTile(Canvas c, Box slot, float s)
    {
        float w = slot.W * 0.52f, h = slot.H * 0.44f, r = 5 * s, sw = 2.6f * s;
        c.FillRoundRect(slot.CenterX - w * 0.72f, slot.CenterY - h * 0.62f, w, h, r, new Color4(1, 1, 1, 0.25f));
        c.StrokeRoundRect(slot.CenterX - w * 0.72f, slot.CenterY - h * 0.62f, w, h, r, Ink.Primary, sw);
        c.FillRoundRect(slot.CenterX - w * 0.28f, slot.CenterY - h * 0.38f, w, h, r, new Color4(1, 1, 1, 0.55f));
        c.StrokeRoundRect(slot.CenterX - w * 0.28f, slot.CenterY - h * 0.38f, w, h, r, Ink.Primary, sw);
    }

    /// <summary>The power symbol: a ring open at the top with a bar through the gap.</summary>
    public static void Power(Canvas c, float cx, float cy, float size, Color4 color, float s)
    {
        float r = size * 0.42f;
        c.Arc(new Vector2(cx, cy), r, -50, 230, color, 1.8f * s);   // open at the top (0 = right, clockwise)
        c.Line(new Vector2(cx, cy - r - 1.5f * s), new Vector2(cx, cy - r * 0.1f), color, 1.8f * s);
    }

    public static void ControlCenter(Canvas c, float cx, float cy, float size, float s)
    {
        float w = size, h = size * 0.34f, sw = 1.6f * s;
        c.StrokeRoundRect(cx - w / 2, cy - h - 1.5f * s, w, h, h / 2, Ink.Primary, sw);
        c.FillCircle(cx + w / 2 - h / 2, cy - h / 2 - 1.5f * s, h * 0.27f, Ink.Primary);
        c.StrokeRoundRect(cx - w / 2, cy + 1.5f * s, w, h, h / 2, Ink.Primary, sw);
        c.FillCircle(cx - w / 2 + h / 2, cy + h / 2 + 1.5f * s, h * 0.27f, Ink.Primary);
    }

    public static void Wifi(Canvas c, float cx, float cy, float size, float s)
    {
        var center = new Vector2(cx, cy + size * 0.42f);
        float sw = 1.7f * s;
        c.Arc(center, size * 0.75f, 225, 315, Ink.Primary, sw);
        c.Arc(center, size * 0.50f, 225, 315, Ink.Primary, sw);
        c.Arc(center, size * 0.25f, 225, 315, Ink.Primary, sw);
        c.FillCircle(center.X, center.Y - 0.5f * s, 1.6f * s, Ink.Primary);
    }

    public static void Chip(Canvas c, float cx, float cy, float size, float s, Color4 color)
    {
        float body = size * 0.6f, sw = 1.5f * s;
        c.StrokeRoundRect(cx - body / 2, cy - body / 2, body, body, 2 * s, color, sw);
        for (int i = -1; i <= 1; i += 2)
        {
            float o = i * body * 0.22f;
            c.Line(new Vector2(cx + o, cy - size / 2), new Vector2(cx + o, cy - body / 2), color, sw);
            c.Line(new Vector2(cx + o, cy + body / 2), new Vector2(cx + o, cy + size / 2), color, sw);
            c.Line(new Vector2(cx - size / 2, cy + o), new Vector2(cx - body / 2, cy + o), color, sw);
            c.Line(new Vector2(cx + body / 2, cy + o), new Vector2(cx + size / 2, cy + o), color, sw);
        }
    }

    public static void Speaker(Canvas c, float cx, float cy, float size, bool muted, Color4 color, float s)
    {
        float sw = 1.8f * s, h = size * 0.5f;
        var a = new Vector2(cx - size * 0.45f, cy - h * 0.35f);
        c.FillRoundRect(a.X, a.Y, size * 0.2f, h * 0.7f, 1.5f * s, color);
        c.Line(new Vector2(cx - size * 0.25f, cy - h * 0.35f), new Vector2(cx, cy - h), color, sw);
        c.Line(new Vector2(cx, cy - h), new Vector2(cx, cy + h), color, sw);
        c.Line(new Vector2(cx, cy + h), new Vector2(cx - size * 0.25f, cy + h * 0.35f), color, sw);
        if (muted)
        {
            c.Line(new Vector2(cx + size * 0.18f, cy - h * 0.4f), new Vector2(cx + size * 0.5f, cy + h * 0.4f), color, sw);
            c.Line(new Vector2(cx + size * 0.5f, cy - h * 0.4f), new Vector2(cx + size * 0.18f, cy + h * 0.4f), color, sw);
        }
        else
        {
            c.Arc(new Vector2(cx, cy), size * 0.28f, -45, 45, color, sw);
            c.Arc(new Vector2(cx, cy), size * 0.48f, -45, 45, color, sw);
        }
    }

    public static void Mic(Canvas c, float cx, float cy, float size, bool muted, Color4 color, float s)
    {
        float sw = 1.8f * s, w = size * 0.32f, h = size * 0.55f;
        c.StrokeRoundRect(cx - w / 2, cy - size * 0.5f, w, h, w / 2, color, sw);
        c.Arc(new Vector2(cx, cy - size * 0.05f), size * 0.3f, 0, 180, color, sw);
        c.Line(new Vector2(cx, cy + size * 0.25f), new Vector2(cx, cy + size * 0.45f), color, sw);
        if (muted)
            c.Line(new Vector2(cx - size * 0.42f, cy - size * 0.45f), new Vector2(cx + size * 0.42f, cy + size * 0.45f), color, sw);
    }

    /// <summary>
    /// A battery like the macOS menu bar one, <paramref name="width"/> wide, starting at x:
    /// green while charging, red below 20 %, white otherwise; an empty outline when unknown.
    /// </summary>
    public static void Battery(Canvas c, float x, float cy, float width, int? percent, bool charging, float s)
    {
        float h = width * 0.48f, sw = 1.2f * s;
        var outline = new Color4(1, 1, 1, 0.55f);
        c.StrokeRoundRect(x, cy - h / 2, width - 2.5f * s, h, h * 0.3f, outline, sw);
        c.FillRoundRect(x + width - 2 * s, cy - h * 0.2f, 2 * s, h * 0.4f, 1 * s, outline);
        if (percent is not int p) return;
        var fill = charging ? Ink.Green : p < 20 ? Ink.Red : Ink.Primary;
        float inner = width - 2.5f * s - 4 * s;
        c.FillRoundRect(x + 2 * s, cy - h / 2 + 2 * s, MathF.Max(1.5f * s, inner * Math.Clamp(p, 0, 100) / 100f), h - 4 * s, h * 0.18f, fill);
    }

    public static void Sun(Canvas c, float cx, float cy, float size, Color4 color, float s)
    {
        float sw = MathF.Max(1.4f * s, size / 14);
        c.StrokeRoundRect(cx - size * 0.2f, cy - size * 0.2f, size * 0.4f, size * 0.4f, size * 0.2f, color, sw);
        for (int i = 0; i < 8; i++)
        {
            float a = i * MathF.PI / 4;
            var d = new Vector2(MathF.Cos(a), MathF.Sin(a));
            c.Line(new Vector2(cx, cy) + d * size * 0.34f, new Vector2(cx, cy) + d * size * 0.47f, color, sw);
        }
    }

    /// <summary>A crescent outline: the part of a circle outside a second, offset circle.</summary>
    public static void Moon(Canvas c, float cx, float cy, float size, Color4 color, float s)
    {
        float r = size * 0.45f, r2 = r * 0.82f;
        var center = new Vector2(cx, cy);
        var cut = new Vector2(r * 0.62f, -r * 0.5f);   // the second circle's center, relative to the first
        float away = MathF.Atan2(cut.Y, cut.X);
        const int n = 72;
        // The outer arc, starting from the cut so the kept points are one run.
        var outer = new List<Vector2>();
        for (int i = 0; i <= n; i++)
        {
            float a = away + i * MathF.Tau / n;
            var p = new Vector2(MathF.Cos(a), MathF.Sin(a)) * r;
            if (Vector2.Distance(p, cut) >= r2) outer.Add(p);
        }
        // The inner arc: the second circle inside the first, starting from its far side.
        var inner = new List<Vector2>();
        for (int i = 0; i <= n; i++)
        {
            float a = away + i * MathF.Tau / n;
            var p = cut + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r2;
            if (p.Length() <= r) inner.Add(p);
        }
        if (outer.Count < 2 || inner.Count < 2) return;
        if (Vector2.Distance(inner[0], outer[^1]) > Vector2.Distance(inner[^1], outer[^1])) inner.Reverse();
        var pts = new List<Vector2>(outer.Count + inner.Count + 1);
        foreach (var p in outer) pts.Add(center + p);
        foreach (var p in inner) pts.Add(center + p);
        pts.Add(pts[0]);
        c.Polyline(pts.ToArray(), color, MathF.Max(1.4f * s, size / 12));
    }

    public static void Cloud(Canvas c, float cx, float cy, float size, Color4 color, float s)
    {
        float sw = MathF.Max(1.4f * s, size / 14);
        c.Arc(new Vector2(cx - size * 0.12f, cy), size * 0.22f, 150, 290, color, sw);
        c.Arc(new Vector2(cx + size * 0.08f, cy - size * 0.05f), size * 0.25f, 200, 360, color, sw);
        c.Arc(new Vector2(cx + size * 0.28f, cy + size * 0.1f), size * 0.12f, 270, 450, color, sw);
        c.Line(new Vector2(cx - size * 0.32f, cy + size * 0.22f), new Vector2(cx + size * 0.28f, cy + size * 0.22f), color, sw);
        c.Arc(new Vector2(cx - size * 0.28f, cy + size * 0.1f), size * 0.12f, 90, 230, color, sw);
    }

    public static void Rain(Canvas c, float cx, float cy, float size, Color4 color, float s)
    {
        Cloud(c, cx, cy - size * 0.12f, size, color, s);
        float sw = MathF.Max(1.4f * s, size / 14);
        for (int i = -1; i <= 1; i++)
            c.Line(new Vector2(cx + i * size * 0.18f, cy + size * 0.2f), new Vector2(cx + i * size * 0.18f - size * 0.06f, cy + size * 0.38f), color, sw);
    }

    public static void Snow(Canvas c, float cx, float cy, float size, Color4 color, float s)
    {
        Cloud(c, cx, cy - size * 0.12f, size, color, s);
        for (int i = -1; i <= 1; i++)
            c.FillCircle(cx + i * size * 0.18f, cy + size * 0.32f, size * 0.035f, color);
    }

    public static void Thunder(Canvas c, float cx, float cy, float size, Color4 color, float s)
    {
        Cloud(c, cx, cy - size * 0.12f, size, color, s);
        float sw = MathF.Max(1.4f * s, size / 14);
        c.Line(new Vector2(cx + size * 0.02f, cy + size * 0.12f), new Vector2(cx - size * 0.08f, cy + size * 0.3f), color, sw);
        c.Line(new Vector2(cx - size * 0.08f, cy + size * 0.3f), new Vector2(cx + size * 0.06f, cy + size * 0.3f), color, sw);
        c.Line(new Vector2(cx + size * 0.06f, cy + size * 0.3f), new Vector2(cx - size * 0.04f, cy + size * 0.46f), color, sw);
    }

    /// <summary>Weather icon for a WMO weather code.</summary>
    public static void Weather(Canvas c, int code, float cx, float cy, float size, Color4 color, float s)
    {
        switch (code)
        {
            case 0 or 1: Sun(c, cx, cy, size, color, s); break;
            case 2:
                Sun(c, cx - size * 0.15f, cy - size * 0.15f, size * 0.7f, color, s);
                Cloud(c, cx + size * 0.08f, cy + size * 0.05f, size * 0.8f, color, s);
                break;
            case >= 51 and <= 67 or >= 80 and <= 82: Rain(c, cx, cy, size, color, s); break;
            case >= 71 and <= 77 or 85 or 86: Snow(c, cx, cy, size, color, s); break;
            case >= 95: Thunder(c, cx, cy, size, color, s); break;
            default: Cloud(c, cx, cy, size, color, s); break;
        }
    }

    public static void Chevron(Canvas c, Vector2 center, float size, bool up, float s)
    {
        float d = up ? -1 : 1, sw = 1.6f * s;
        c.Line(center + new Vector2(-size, -d * size * 0.5f), center + new Vector2(0, d * size * 0.5f), Ink.Secondary, sw);
        c.Line(center + new Vector2(0, d * size * 0.5f), center + new Vector2(size, -d * size * 0.5f), Ink.Secondary, sw);
    }

    public static void ChevronSide(Canvas c, Vector2 center, float size, bool left, float s, Color4 color)
    {
        float d = left ? 1 : -1, sw = 1.7f * s;
        c.Line(center + new Vector2(d * size * 0.5f, -size), center + new Vector2(-d * size * 0.5f, 0), color, sw);
        c.Line(center + new Vector2(-d * size * 0.5f, 0), center + new Vector2(d * size * 0.5f, size), color, sw);
    }

    public static void Search(Canvas c, float cx, float cy, float size, Color4 color, float s)
    {
        float sw = 1.6f * s;
        c.StrokeRoundRect(cx - size * 0.45f, cy - size * 0.45f, size * 0.65f, size * 0.65f, size * 0.33f, color, sw);
        c.Line(new Vector2(cx + size * 0.12f, cy + size * 0.12f), new Vector2(cx + size * 0.45f, cy + size * 0.45f), color, sw);
    }

    public static void Check(Canvas c, float cx, float cy, float size, Color4 color, float s)
    {
        float sw = 1.8f * s;
        c.Line(new Vector2(cx - size * 0.4f, cy), new Vector2(cx - size * 0.1f, cy + size * 0.3f), color, sw);
        c.Line(new Vector2(cx - size * 0.1f, cy + size * 0.3f), new Vector2(cx + size * 0.45f, cy - size * 0.35f), color, sw);
    }
}
