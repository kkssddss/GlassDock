using System.Numerics;
using GlassDock.Graphics;
using Vortice.Mathematics;

namespace GlassDock.Shell;

/// <summary>
/// The home fish tank round the aquarium's scenes (<see cref="DaveSea"/>, <see cref="DaveDive"/>): black
/// frames round its rim and base, a black lid with its lamp, glass ends catching the light, the water's
/// surface moving under the lid.
/// </summary>
static class TankLook
{
    /// <summary>The water inside the tank: under the lid and the rim's frame, above the base's.</summary>
    public static Box Water(Box tank, float u) => new(tank.X + 1.6f * u, tank.Y + 7.5f * u, tank.W - 3.2f * u, tank.H - 11.5f * u);

    static Color4 Rgb(float r, float g, float b, float a = 1) => new(r, g, b, a);

    /// <summary>
    /// In front of the water: the glass's ends catching the light with the silicone seams inside them,
    /// the black frames round the rim and the base, the black lid with its lamp's LEDs and their glow on
    /// the water, and reflections on the front glass.
    /// </summary>
    public static void Front(Canvas c, Box tank, float u)
    {
        var water = Water(tank, u);
        float WaterLeft = water.X, WaterRight = water.Right, Surface = water.Y, WaterBottom = water.Bottom;
        foreach (float x in new[] { tank.X + 0.8f * u, tank.Right - 0.8f * u })
        {
            c.Line(new Vector2(x, tank.Y + 5 * u), new Vector2(x, tank.Bottom - 3 * u), Rgb(0.7f, 0.94f, 0.9f, 0.75f), 1.6f * u);
            c.Line(new Vector2(x, tank.Y + 5 * u), new Vector2(x, tank.Bottom - 3 * u), Rgb(1, 1, 1, 0.7f), 0.35f * u);
        }
        foreach (float x in new[] { WaterLeft + 0.3f * u, WaterRight - 0.3f * u })
            c.Line(new Vector2(x, Surface), new Vector2(x, WaterBottom), Rgb(0.08f, 0.1f, 0.1f, 0.55f), 0.45f * u);

        // the black frames: the base the tank stands on, and the one round its rim
        c.FillRoundRectShaded(tank.X - 0.3f * u, WaterBottom, tank.W + 0.6f * u, tank.Bottom - WaterBottom, 0.5f * u, Rgb(0.2f, 0.21f, 0.22f), Rgb(0.04f, 0.04f, 0.05f));
        c.Line(new Vector2(tank.X, WaterBottom + 0.3f * u), new Vector2(tank.Right, WaterBottom + 0.3f * u), Rgb(1, 1, 1, 0.3f), 0.3f * u);
        c.FillRoundRectShaded(tank.X - 0.3f * u, tank.Y + 4 * u, tank.W + 0.6f * u, 2.8f * u, 0.5f * u, Rgb(0.22f, 0.23f, 0.24f), Rgb(0.05f, 0.05f, 0.06f));
        c.Line(new Vector2(tank.X, tank.Y + 4.3f * u), new Vector2(tank.Right, tank.Y + 4.3f * u), Rgb(1, 1, 1, 0.28f), 0.3f * u);

        // the lid: black, glossy on top, its lamp's LEDs along its underside and their glow on the water
        c.Glow((tank.X + tank.Right) / 2, Surface, tank.W * 0.5f, 3.5f * u, Rgb(0.92f, 0.98f, 1, 0.3f));
        c.FillRoundRectShaded(tank.X + 0.5f * u, tank.Y, tank.W - 1 * u, 4.2f * u, 1 * u, Rgb(0.26f, 0.27f, 0.29f), Rgb(0.07f, 0.07f, 0.08f));
        c.Line(new Vector2(tank.X + 2 * u, tank.Y + 0.5f * u), new Vector2(tank.Right - 2 * u, tank.Y + 0.5f * u), Rgb(1, 1, 1, 0.4f), 0.3f * u);
        c.Line(new Vector2(tank.X + 3 * u, tank.Y + 3.9f * u), new Vector2(tank.Right - 3 * u, tank.Y + 3.9f * u), Rgb(0.95f, 0.99f, 1, 0.9f), 0.45f * u);
        for (float x = tank.X + 4 * u; x < tank.Right - 4 * u; x += 3.2f * u)
            c.Glow(x, tank.Y + 3.9f * u, 1.2f * u, 0.7f * u, Rgb(1, 1, 1, 0.95f));

        // reflections on the front glass: a broad soft band and a thin bright streak
        var saved = c.Context.Transform;
        c.Context.Transform = Matrix3x2.CreateRotation(-0.5f, new Vector2(tank.X + tank.W * 0.18f, tank.Y + tank.H * 0.5f)) * saved;
        c.Glow(tank.X + tank.W * 0.18f, tank.Y + tank.H * 0.5f, tank.H * 0.18f, tank.H * 0.9f, Rgb(1, 1, 1, 0.08f));
        c.Context.Transform = saved;
        c.Line(new Vector2(tank.Right - tank.W * 0.06f, Surface + 2 * u), new Vector2(tank.Right - tank.W * 0.075f, WaterBottom - 2 * u), Rgb(1, 1, 1, 0.13f), 0.6f * u);
    }

    /// <summary>The water's surface under the lid, gently moving.</summary>
    public static void Surface(Canvas c, Box tank, float u, float clock)
    {
        var water = Water(tank, u);
        Span<Vector2> wave = stackalloc Vector2[65];
        for (int i = 0; i < wave.Length; i++)
        {
            float t = i / (wave.Length - 1f), x = water.X + water.W * t;
            wave[i] = new Vector2(x, water.Y + 0.45f * u * MathF.Sin(t * 40 + clock * 1.6f) + 0.25f * u * MathF.Sin(t * 97 - clock * 2.3f));
        }
        c.Polyline(wave, Rgb(1, 1, 1, 0.6f), 0.45f * u);
    }
}
