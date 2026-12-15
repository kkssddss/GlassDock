using System.Numerics;
using GlassDock.Graphics;
using GlassDock.SystemInfo;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// The card by the CPU / GPU figures that says which programs use too much (see <see cref="ProcessUsage.High"/>):
/// each program's name and its figure, nothing more. It stays until the pointer passes over it; after that only a
/// program that newly uses too much (or one that quietened down and came back) brings it back. Used by the Dock
/// and by the status block at the top, whichever holds the figures.
/// </summary>
public sealed class UsageAlert(ShellContext ctx)
{
    readonly HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
    float S => ctx.S;
    const float Line = 20, Head = 30, Foot = 8;

    /// <summary>The programs to list, or none when there is nothing new to say.</summary>
    public IReadOnlyList<ProgramAlert> Current
    {
        get
        {
            var high = ctx.Stats.Programs.High;
            if (seen.Count > 0) seen.IntersectWith(high.Select(a => a.Key));   // quiet again: it may alert again later
            return high.Any(a => !seen.Contains(a.Key)) ? high : [];
        }
    }

    /// <summary>The pointer passed over the card: it goes, until something new uses too much.</summary>
    public void Dismiss() => seen.UnionWith(ctx.Stats.Programs.High.Select(a => a.Key));

    static string Figures(ProgramAlert a) =>
        string.Join("  ", new[] { a.Cpu is float c ? $"CPU {c:0}%" : null, a.Gpu is float g ? $"GPU {g:0}%" : null }.Where(x => x is not null));

    float Width(string text) => ctx.Canvas.Measure(text, 12.5f * S, FontWeight.SemiBold);

    /// <summary>The card's size for these programs (a long name is cut at 200).</summary>
    public Vector2 Size(IReadOnlyList<ProgramAlert> list)
    {
        float title = ctx.Canvas.Measure(Strings.HighUse, 11.5f * S, FontWeight.SemiBold) + 14 * S;
        // with a little to spare: the Dock's own text colours can draw a touch wider than measured
        float rows = MathF.Min(200 * S, list.Max(a => Width(a.Name))) + 26 * S + list.Max(a => Width(Figures(a)));
        return new Vector2(MathF.Max(title, rows) + 28 * S, (Head + list.Count * Line + Foot) * S);
    }

    public void CollectGlass(List<GlassShape> shapes, Box card) =>
        shapes.Add(GlassShape.Create(card.X, card.Y, card.W, card.H, 14 * S, GlassStyle.Panel(S).Unshadowed));

    public void Draw(Canvas c, Box card, IReadOnlyList<ProgramAlert> list, bool darkInk)
    {
        c.DarkInk = darkInk;
        var hot = darkInk ? new Color4(0.78f, 0.33f, 0f, 1) : Ink.Orange;   // orange that still reads on light glass
        float pad = 14 * S, y = card.Y + 9 * S;
        c.FillCircle(card.X + pad + 4 * S, y + 9 * S, 4 * S, hot);
        c.Text(Strings.HighUse, card.X + pad + 14 * S, y, card.W - 2 * pad - 14 * S, 18 * S, 11.5f * S, Ink.Secondary, FontWeight.SemiBold);
        y = card.Y + Head * S;
        foreach (var a in list)
        {
            string figures = Figures(a);
            float nameW = card.W - 2 * pad - Width(figures) - 12 * S;   // the row less its figures
            c.Text(a.Name, card.X + pad, y, nameW, Line * S, 12.5f * S, Ink.Primary, FontWeight.SemiBold);
            c.Text(figures, card.X + pad, y, card.W - 2 * pad, Line * S, 12.5f * S, hot, FontWeight.SemiBold, TextAlignment.Trailing);
            y += Line * S;
        }
        c.DarkInk = false;
    }
}
