using System.Numerics;
using GlassDock.Graphics;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace GlassDock.Shell;

/// <summary>
/// The Dock's aquarium: a home fish tank behind the icons, like the ones in a shop. A glass box
/// with black frames at its top and bottom and a black lid with an LED strip over it; bright blue
/// water lit from above; a bed of mixed gravel; broad-leaved sword plants, grasses and green and red
/// stem plants swaying in the current, a bright green carpet, driftwood with moss and ferns, stones;
/// a school of neon tetras, guppies with big colourful tails, orange platies, two angelfish and red
/// cherry shrimp on the gravel; an air pump on the lid whose tube feeds an air stone at the right
/// end, a column of bubbles rising from it, swelling as they go and bursting at the surface, and a
/// fine mist from a CO2 diffuser; the lamp's LEDs, light rays and caustics rippling over the
/// gravel. A click in the water startles the fish nearby. When a photo of a planted tank's
/// underwater was built in (Textures/aquarium.jpg; see <see cref="BuiltInPictures"/>), it is the
/// scenery behind the fish instead of the drawn plants, stones and gravel, with grass swaying in
/// front of it.
///
/// Everything lives in 3D: x along the tank, y down from the surface, z from the front glass (0) to
/// the back (1). Farther things are smaller and a little bluer, and a fish swimming toward or away
/// from you narrows to its edge, so they swim in depth. What never moves (the water's back, the
/// gravel, wood, stones, swords, carpet; the glass, the frames, the lid) is painted once into two
/// pictures; each frame (20 a second) draws only what moves.
/// </summary>
public sealed class Aquarium : ITankScene
{
    const float FrameTime = 1 / 20f;
    const float Far = 0.7f;   // how big things are at the back glass

    Box tank;
    float u = 1, clock, sinceFrame;
    string key = "";
    bool failed;
    ID2D1Bitmap1? back, front, causticPicture, scenery;
    ID2D1BitmapBrush1? caustics;
    ID2D1PathGeometry? floor;
    ID2D1LinearGradientBrush? roundness, roundnessTall;   // shading that makes a fish look round: dark along its back, light along its belly
    readonly Dictionary<string, ID2D1PathGeometry> shapes = new();
    readonly List<Fish> fish = [];
    readonly List<Plant> plants = [];
    readonly List<Bubble> bubbles = [];
    readonly Random rng = new(11);
    float airClock, mistClock;

    /// <summary>Where the pictures go: the tank with room for its lid and the air pump above and its shadow below.</summary>
    public Box Area => new(tank.X - 4 * u, tank.Y - 10 * u, tank.W + 8 * u, tank.H + 18 * u);

    /// <summary>
    /// What the pictures cover, for the window's region (which takes clicks and clips drawing): the
    /// tank with its shadow, and the air pump standing on its lid, not the empty strip beside the pump.
    /// </summary>
    public IEnumerable<Box> Covered
    {
        get
        {
            var a = Area;
            float top = tank.Y - 2 * u;
            yield return new Box(a.X, top, a.W, a.Bottom - top);
            yield return Pump.Inflate(1.5f * u);
        }
    }

    /// <summary>The air pump on the lid at the right end.</summary>
    Box Pump => new(tank.Right - 26 * u, tank.Y + 0.4f * u - 8 * u, 18 * u, 8 * u);

    // ---- the air pump's air stone: on the gravel at the right end, near the front ----
    const float StoneZ = 0.3f;
    float StoneX => Right - 9 * u;
    float StoneY => FloorY(StoneZ) - 0.8f * u;

    // ---- the tank's inside, in the screen's pixels ----
    float Left => tank.X + 1.6f * u;
    float Right => tank.Right - 1.6f * u;
    /// <summary>The water's surface, under the lid and the top frame.</summary>
    float Surface => tank.Y + 7.5f * u;
    /// <summary>The inside of the glass bottom, above the bottom frame.</summary>
    float Bottom => tank.Bottom - 4 * u;
    /// <summary>The top of the gravel against the front glass.</summary>
    float SoilFront => Bottom - 8 * u;
    float Width => Right - Left;
    /// <summary>Front to back, in the same pixels as across (for how fast things move in depth).</summary>
    float Depth => (Bottom - Surface) * 1.3f;
    Vector2 Vanish => new((Left + Right) / 2, Surface + (Bottom - Surface) * 0.3f);
    static float Scale(float z) => 1 - (1 - Far) * z;
    /// <summary>A point at front-glass position (x, y), z of the way to the back, on screen (a long, shallow tank narrows little toward the back; its floor is seen from a little above).</summary>
    Vector2 Project(float x, float y, float z) => new(Vanish.X + (x - Vanish.X) * (1 - 0.05f * z), Vanish.Y + (y - Vanish.Y) * Scale(z));
    /// <summary>The top of the gravel z of the way back (it rises a little toward the back).</summary>
    float FloorY(float z) => SoilFront - 3 * u * z;

    static Color4 Rgb(float r, float g, float b, float a = 1) => new(r, g, b, a);
    static Color4 Mix(Color4 a, Color4 b, float t) => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, a.A + (b.A - a.A) * t);
    Color4 water = Rgb(0.32f, 0.62f, 0.82f);
    /// <summary>A colour seen through the water z of the way back: a little more the colour of the water.</summary>
    Color4 Fog(Color4 c, float z) => Mix(c, new Color4(water.R, water.G, water.B, c.A), 0.04f + 0.3f * z);

    static readonly Color4[] Gravel =
    [
        Rgb(0.87f, 0.81f, 0.67f), Rgb(0.76f, 0.63f, 0.46f), Rgb(0.56f, 0.43f, 0.3f), Rgb(0.94f, 0.93f, 0.9f),
        Rgb(0.6f, 0.6f, 0.58f), Rgb(0.22f, 0.2f, 0.19f), Rgb(0.82f, 0.56f, 0.36f), Rgb(0.68f, 0.7f, 0.72f),
    ];

    float Between(float a, float b) => a + (float)rng.NextDouble() * (b - a);

    /// <summary>Moves everything on; true when a new frame is due. <paramref name="box"/>: the tank (glass and frames), on screen.</summary>
    public bool Tick(float dt, Canvas c, Box box, float s)
    {
        u = s * 1.8f;
        tank = box;
        string layout = $"{box.X:0},{box.Y:0},{box.W:0},{box.H:0},{u:0.00}";
        if (layout != key)
        {
            key = layout;
            Build(c);
        }
        if (failed) return false;
        clock += dt;
        foreach (var f in fish) Swim(f, dt);
        MoveBubbles(dt);
        sinceFrame += dt;
        if (sinceFrame < FrameTime) return false;
        sinceFrame = 0;
        return true;
    }

    /// <summary>A click in the water: the fish near it dart away.</summary>
    public void Poke(Vector2 at)
    {
        foreach (var f in fish)
        {
            float z = f.Pos.Z / Depth;
            var p = Project(f.Pos.X, f.Pos.Y, z);
            var away = p - at;
            if (away.Length() > 40 * u) continue;
            if (away.LengthSquared() < 1) away = new Vector2(1, 0);
            away = Vector2.Normalize(away);
            f.Vel += new Vector3(away.X, away.Y, Between(-0.5f, 0.5f)) * f.Length * 6;
            f.Startled = 1.2f;
        }
    }

    // ================= setting it up =================

    void Build(Canvas c)
    {
        Release();
        fish.Clear();
        plants.Clear();
        bubbles.Clear();
        pops.Clear();
        try
        {
            scenery = BuiltInPictures.Get("Textures/aquarium.jpg") is { } photo ? c.CreateBitmap(photo) : null;
            water = scenery is null ? Rgb(0.32f, 0.62f, 0.82f) : Rgb(0.2f, 0.42f, 0.46f);   // the photo's water is a clear teal
            back = Paint(c, PaintBack);
            front = Paint(c, PaintFront);
            causticPicture = c.CreateBitmap(CausticTexture(256));
            caustics = c.Context.CreateBitmapBrush(causticPicture, new BitmapBrushProperties1(ExtendMode.Wrap, ExtendMode.Wrap, InterpolationMode.Linear));
            floor = c.Shape([new Vector2(Left, SoilFront), new Vector2(Right, SoilFront), Project(Right, FloorY(1), 1), Project(Left, FloorY(1), 1)]);
            MakeShapes(c);
        }
        catch (Exception e)
        {
            Core.Log.Write("aquarium: " + e.Message);
            failed = true;
            return;
        }
        Stock();
        Garden();
    }

    ID2D1Bitmap1 Paint(Canvas c, Action<Canvas> paint)
    {
        var a = Area;
        var bitmap = c.CreateTargetBitmap((int)MathF.Ceiling(a.W), (int)MathF.Ceiling(a.H));
        c.DrawInto(bitmap, Matrix3x2.CreateTranslation(-a.X, -a.Y), () => paint(c));
        return bitmap;
    }

    /// <summary>The fish: a school of neon tetras, guppies, platies, two angelfish, cherry shrimp on the gravel.</summary>
    void Stock()
    {
        Color4[] tails = [Rgb(0.98f, 0.42f, 0.16f), Rgb(0.25f, 0.45f, 0.98f), Rgb(0.98f, 0.72f, 0.12f), Rgb(0.92f, 0.16f, 0.22f), Rgb(0.62f, 0.3f, 0.88f)];
        void Add(Species kind, int count, float length, int school)
        {
            var home = new Vector3(Between(Left + Width * 0.2f, Right - Width * 0.2f), Between(Surface + 8 * u, SoilFront - 12 * u), Between(0.3f, 0.7f) * Depth);
            for (int i = 0; i < count; i++)
            {
                var f = new Fish
                {
                    Kind = kind, School = school, Length = length * Between(0.9f, 1.1f), Phase = Between(0, 6.3f),
                    Pos = home + new Vector3(Between(-12, 12) * u, Between(-5, 5) * u, Between(-0.1f, 0.1f) * Depth),
                    Vel = new Vector3(Between(-1, 1), Between(-0.2f, 0.2f), Between(-0.5f, 0.5f)) * length * 2,
                    Color = tails[rng.Next(tails.Length)],
                };
                if (kind == Species.Shrimp) f.Pos = new Vector3(Between(Left + 10 * u, Right - 10 * u), 0, Between(0.15f, 0.85f) * Depth);
                f.Goal = f.Pos;
                fish.Add(f);
            }
        }
        Add(Species.Neon, 10, 13 * u, 1);
        Add(Species.Neon, 10, 13 * u, 4);
        Add(Species.Guppy, 6, 13 * u, 2);
        Add(Species.Platy, 5, 14 * u, 3);
        Add(Species.Angel, 2, 28 * u, 0);
        Add(Species.Shrimp, 4, 7 * u, 0);
    }

    /// <summary>The plants that sway: clumps of tall grass and stem plants, at the back and the sides, and a few blades right at the front.</summary>
    void Garden()
    {
        void Grass(float x, float z, int count, float spread, bool front = false, float low = -1, float high = -1)
        {
            if (low < 0) (low, high) = front ? (0.35f, 0.6f) : (0.65f, 0.95f);
            for (int i = 0; i < count; i++)
                plants.Add(new Plant
                {
                    Grass = true, Front = front, X = x + Between(-spread, spread) * u, Z = Math.Clamp(z + Between(-0.05f, 0.05f), 0, 1),
                    Height = (Bottom - Surface) * Between(low, high), Lean = Between(-6, 6) * u, Phase = Between(0, 6.3f),
                    Color = Rgb(Between(0.2f, 0.36f), Between(0.6f, 0.82f), Between(0.18f, 0.28f)),
                });
        }
        if (scenery is not null)
        {
            // the photo has its own plants; in front of it, ribbons of grass at the ends of the tank and two
            // clumps rising behind the icons, swaying in the current
            Grass(Left + 6 * u, 0.08f, 7, 3, front: true, 0.55f, 0.9f);
            Grass(Right - 20 * u, 0.12f, 5, 2, front: true, 0.5f, 0.8f);
            Grass(Left + Width * 0.3f, 0.55f, 5, 6);
            Grass(Left + Width * 0.62f, 0.6f, 5, 6);
            plants.Sort((a, b) => b.Z.CompareTo(a.Z));
            return;
        }
        void Stems(float x, float z, int count, bool red)
        {
            for (int i = 0; i < count; i++)
                plants.Add(new Plant
                {
                    X = x + Between(-4, 4) * u, Z = Math.Clamp(z + Between(-0.05f, 0.05f), 0, 1), Height = (Bottom - Surface) * Between(0.45f, 0.8f),
                    Lean = Between(-3, 3) * u, Phase = Between(0, 6.3f), Red = red && i % 3 != 2,
                    Color = Rgb(Between(0.28f, 0.42f), Between(0.66f, 0.84f), Between(0.2f, 0.3f)),
                });
        }
        Grass(Left + Width * 0.05f, 0.85f, 8, 5);
        Grass(Right - Width * 0.06f, 0.9f, 8, 5);
        Grass(Left + Width * 0.47f, 0.97f, 6, 9);
        Stems(Left + Width * 0.15f, 0.72f, 5, true);
        Stems(Right - Width * 0.2f, 0.68f, 5, false);
        Stems(Left + Width * 0.7f, 0.85f, 4, true);
        Grass(Left + Width * 0.03f, 0.06f, 4, 2, front: true);
        Grass(Right - Width * 0.04f, 0.08f, 4, 2, front: true);
        plants.Sort((a, b) => b.Z.CompareTo(a.Z));
    }

    // ================= the pictures painted once =================

    /// <summary>A pebble of the gravel: its shadow, itself, the light on its top.</summary>
    static void Pebble(Canvas c, float x, float y, float rx, float ry, Color4 col)
    {
        c.FillEllipse(x + rx * 0.18f, y + ry * 0.3f, rx, ry, Rgb(0, 0, 0, 0.28f));
        c.FillEllipse(x, y, rx, ry, col);
        c.FillEllipse(x - rx * 0.3f, y - ry * 0.35f, rx * 0.42f, ry * 0.32f, Rgb(1, 1, 1, 0.38f));
    }

    /// <summary>
    /// Behind everything that moves: the water lit from above, the back corners, plants against the
    /// back, sword plants, the gravel floor, the air stone and its tube, the CO2 diffuser, the
    /// driftwood with moss and ferns, the stones, the carpet, the bright band under the surface.
    /// </summary>
    void PaintBack(Canvas c)
    {
        var r = new Random(3);
        float R(float a, float b) => a + (float)r.NextDouble() * (b - a);
        float h = Bottom - Surface;

        if (scenery is not null)
        {
            // the photo of a planted tank's underwater: stones, plants and the gravel bed, under a bright band of surface
            c.Image(scenery, Left, Surface, Width, h);
            c.FillRoundRectShaded(Left, Surface, Width, 4 * u, 0, Rgb(0.85f, 0.97f, 1, 0.4f), Rgb(1, 1, 1, 0));
            AirStone(c);
            return;
        }
        c.FillRoundRectShaded(Left, Surface, Width, h, 0, Rgb(0.6f, 0.88f, 0.97f), Rgb(0.12f, 0.38f, 0.6f));
        c.Glow((Left + Right) / 2, Surface + h * 0.2f, Width * 0.6f, h * 0.6f, Rgb(0.9f, 1, 1, 0.35f));
        var edge = Rgb(0.08f, 0.2f, 0.3f, 0.22f);
        c.Line(Project(Left, Surface, 1), Project(Left, FloorY(1), 1), edge, 0.5f * u);
        c.Line(Project(Right, Surface, 1), Project(Right, FloorY(1), 1), edge, 0.5f * u);

        // plants against the back: clumps of grass, bushy stems, here and there a red one
        for (float x = Left + R(2, 6) * u; x < Right - 2 * u; x += R(6, 12) * u)
        {
            float z = R(0.92f, 1);
            if (r.NextDouble() < 0.55)
            {
                for (int k = 0; k < r.Next(6, 10); k++)
                {
                    float height = R(0.3f, 0.8f) * h, lean = R(-6, 6) * u, bx = x + R(-2.5f, 2.5f) * u;
                    var prev = Project(bx, FloorY(z), z);
                    var leaf = Fog(Rgb(R(0.16f, 0.28f), R(0.5f, 0.7f), R(0.16f, 0.24f)), z);
                    for (int j = 1; j <= 6; j++)
                    {
                        float t = j / 6f;
                        var pt = Project(bx + lean * t * t, FloorY(z) - height * t, z);
                        c.Line(prev, pt, leaf, (1.8f - 1.2f * t) * u * Scale(z));
                        prev = pt;
                    }
                }
            }
            else
            {
                bool red = r.NextDouble() < 0.4;
                for (int k = 0; k < r.Next(3, 6); k++)
                {
                    float height = R(0.35f, 0.75f) * h, bx = x + R(-3, 3) * u;
                    var foot = Project(bx, FloorY(z), z);
                    var top = Project(bx + R(-2, 2) * u, FloorY(z) - height, z);
                    c.Line(foot, top, Fog(Rgb(0.3f, 0.45f, 0.22f), z), 0.4f * u);
                    for (float t = 0.08f; t <= 1; t += 0.08f)
                    {
                        var at = Vector2.Lerp(foot, top, t);
                        var col = Fog(red && t > 0.45f ? Rgb(0.88f, R(0.22f, 0.38f), 0.22f) : Rgb(R(0.26f, 0.4f), R(0.62f, 0.8f), 0.22f), z);
                        float lw = (1.8f - 0.7f * t) * u * Scale(z);
                        c.FillEllipse(at.X - lw * 0.6f, at.Y, lw, 0.55f * u, col);
                        c.FillEllipse(at.X + lw * 0.6f, at.Y, lw, 0.55f * u, col);
                    }
                }
            }
        }

        // the gravel floor: mixed pebbles, smaller toward the back
        c.FillPolygon([new Vector2(Left, SoilFront), new Vector2(Right, SoilFront), Project(Right, FloorY(1), 1), Project(Left, FloorY(1), 1)], Rgb(0.6f, 0.53f, 0.43f));
        var pebbles = new List<(float z, Vector2 p)>();
        for (int i = 0; i < (int)(Width / u * 8); i++)
        {
            float z = R(0, 1);
            pebbles.Add((z, Project(R(Left, Right), FloorY(z) + R(-0.4f, 0.4f) * u, z)));
        }
        foreach (var (z, p) in pebbles.OrderByDescending(q => q.z))
        {
            float s = Scale(z), rx = R(0.5f, 1.1f) * u * s;
            Pebble(c, p.X, p.Y, rx, rx * R(0.45f, 0.65f), Fog(Gravel[r.Next(Gravel.Length)], z));
        }

        // sword plants: rosettes of broad leaves fanning up from the gravel
        foreach (var (fx, z, size) in new[] { (0.36f, 0.82f, 13f), (0.58f, 0.88f, 15f), (0.86f, 0.75f, 11f) })
            Sword(c, Left + Width * fx, z, size, r);

        // the air stone and its tube
        // the CO2 diffuser at the back right: a glass bell on a little stand
        var co2 = Project(Right - 14 * u, FloorY(0.85f) - 6 * u, 0.85f);
        c.Line(co2, co2 + new Vector2(0, 6 * u * Scale(0.85f)), Rgb(0.88f, 0.94f, 0.94f, 0.45f), 0.4f * u);
        c.FillCircle(co2.X, co2.Y, 1.6f * u, Rgb(0.92f, 0.97f, 0.99f, 0.4f));
        c.FillCircle(co2.X, co2.Y, 1.1f * u, Rgb(0.96f, 0.96f, 0.93f, 0.6f));

        PaintWood(c, r);
        PaintStones(c, r);
        AirStone(c);

        // patches of bright green carpet over the gravel
        foreach (var (fx, fz, rw) in new[] { (0.12f, 0.55f, 0.1f), (0.5f, 0.6f, 0.14f), (0.8f, 0.45f, 0.1f), (0.3f, 0.3f, 0.07f) })
        {
            var leaves = new List<(Vector2 p, float s, Color4 c)>();
            for (int i = 0; i < (int)(Width * rw / u * 14); i++)
            {
                float z = Math.Clamp(fz + R(-0.25f, 0.25f), 0.05f, 1), x = Left + Width * (fx + R(-rw, rw));
                float s = Scale(z);
                leaves.Add((Project(x, FloorY(z) - R(0, 1.4f) * u, z), s, Fog(Rgb(R(0.3f, 0.5f), R(0.68f, 0.88f), R(0.18f, 0.28f)), z)));
            }
            foreach (var (p, s, col) in leaves.OrderBy(l => l.s))
                c.FillEllipse(p.X, p.Y, 1.0f * u * s, 0.55f * u * s, col);
        }

        c.FillRoundRectShaded(Left, Surface, Width, 3.5f * u, 0, Rgb(1, 1, 1, 0.35f), Rgb(1, 1, 1, 0));   // the bright band just under the surface
    }

    /// <summary>
    /// The air pump's tube coming down the back glass at the right end (held by suction cups) and along
    /// the gravel to the air stone: a porous grey cylinder lying on the gravel near the front.
    /// </summary>
    void AirStone(Canvas c)
    {
        var tube = Rgb(0.86f, 0.95f, 0.95f, 0.5f);
        var rim = Project(StoneX + 3 * u, Surface - 2 * u, 0.95f);
        var foot = Project(StoneX + 3 * u, FloorY(0.95f) - 0.6f * u, 0.95f);
        var stone = Project(StoneX, StoneY, StoneZ);
        c.Line(rim, foot, tube, 0.7f * u);
        c.Line(rim + new Vector2(-0.15f * u, 0), foot + new Vector2(-0.15f * u, 0), Rgb(1, 1, 1, 0.55f), 0.18f * u);
        foreach (float t in new[] { 0.3f, 0.65f })
        {
            var cup = Vector2.Lerp(rim, foot, t);
            c.FillEllipse(cup.X, cup.Y, 1.1f * u, 0.7f * u, Rgb(0.9f, 0.96f, 0.97f, 0.35f));
        }
        c.Line(foot, stone + new Vector2(3.2f * u, 0), tube, 0.6f * u);
        c.SoftShadow(stone.X + 0.5f * u, stone.Y + 1.4f * u, 4.5f * u, 1 * u, 0.45f);
        c.FillRoundRectShaded(stone.X - 3.5f * u, stone.Y - 1.5f * u, 7 * u, 3 * u, 1.5f * u, Rgb(0.66f, 0.7f, 0.75f), Rgb(0.3f, 0.33f, 0.38f));
        var r = new Random(8);
        for (int i = 0; i < 40; i++)
            c.FillCircle(stone.X + (float)(r.NextDouble() * 2 - 1) * 3.1f * u, stone.Y + (float)(r.NextDouble() * 2 - 1) * 1.2f * u, 0.14f * u, Rgb(0.2f, 0.22f, 0.25f, 0.6f));
        c.Line(stone + new Vector2(-2.9f * u, -1.15f * u), stone + new Vector2(2.7f * u, -1.15f * u), Rgb(1, 1, 1, 0.4f), 0.3f * u);
    }

    /// <summary>A sword plant: broad leaves with a pale midrib, fanning up from one point on the gravel.</summary>
    void Sword(Canvas c, float x, float z, float size, Random r)
    {
        float R(float a, float b) => a + (float)r.NextDouble() * (b - a);
        var saved = c.Context.Transform;
        var foot = Project(x, FloorY(z), z);
        float s = Scale(z);
        int leaves = r.Next(9, 13);
        for (int i = 0; i < leaves; i++)
        {
            float a = -MathF.PI / 2 + (i / (leaves - 1f) - 0.5f) * 2.4f + R(-0.15f, 0.15f);
            float len = size * R(0.7f, 1.1f) * u * s, wid = len * R(0.2f, 0.26f);
            var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            var mid = foot + dir * len * 0.5f;
            var col = Fog(Rgb(R(0.14f, 0.26f), R(0.5f, 0.68f), R(0.16f, 0.24f)), z);
            c.Context.Transform = Matrix3x2.CreateRotation(a, mid) * saved;
            c.FillEllipse(mid.X, mid.Y, len / 2, wid / 2, col);
            c.FillEllipse(mid.X - len * 0.05f, mid.Y - wid * 0.12f, len * 0.4f, wid * 0.25f, Rgb(1, 1, 1, 0.1f));
            c.Line(new Vector2(mid.X - len / 2, mid.Y), new Vector2(mid.X + len * 0.45f, mid.Y), Rgb(0.7f, 0.85f, 0.55f, 0.5f), 0.25f * u * s);
        }
        c.Context.Transform = saved;
    }

    /// <summary>A piece of branchy driftwood rising from the gravel left of the middle, with moss on it and ferns at its foot.</summary>
    void PaintWood(Canvas c, Random r)
    {
        float R(float a, float b) => a + (float)r.NextDouble() * (b - a);
        var bark = Rgb(0.46f, 0.3f, 0.17f);
        void Branch(Vector3 from, Vector3 to, float width, int depth)
        {
            int steps = 8;
            var prev = Project(from.X, from.Y, from.Z);
            var bend = new Vector3(R(-6, 6) * u, R(-4, 4) * u, 0);
            for (int i = 1; i <= steps; i++)
            {
                float t = i / (float)steps;
                var p3 = Vector3.Lerp(from, to, t) + bend * 4 * t * (1 - t);
                var p = Project(p3.X, p3.Y, p3.Z);
                float w = width * (1 - 0.6f * t) * Scale(p3.Z);
                c.Line(prev, p, Fog(bark, p3.Z * 0.5f), w);
                c.Line(prev + new Vector2(w * 0.15f, w * 0.25f), p + new Vector2(w * 0.15f, w * 0.25f), Rgb(0.14f, 0.08f, 0.04f, 0.35f), w * 0.4f);
                c.Line(prev + new Vector2(-w * 0.2f, -w * 0.28f), p + new Vector2(-w * 0.2f, -w * 0.28f), Rgb(0.75f, 0.58f, 0.4f, 0.5f), w * 0.22f);
                if (i % 3 == 0 && r.NextDouble() < 0.7)
                    for (int m = 0; m < 4; m++)
                        c.FillCircle(p.X + R(-w, w), p.Y - R(0, w * 0.8f), R(0.4f, 0.9f) * u * Scale(p3.Z), Rgb(R(0.22f, 0.36f), R(0.5f, 0.66f), 0.18f, 0.95f));
                prev = p;
            }
            if (depth <= 0) return;
            for (int k = 0; k < 2; k++)
            {
                var start = Vector3.Lerp(from, to, R(0.35f, 0.8f));
                var end = start + new Vector3(R(-18, 22) * u, -R(8, 22) * u, R(-0.1f, 0.1f));
                end.Z = Math.Clamp(end.Z, 0.3f, 0.95f);
                end.Y = MathF.Max(end.Y, Surface + 4 * u);
                Branch(start, end, width * 0.55f, depth - 1);
            }
        }
        float baseX = Left + Width * 0.26f;
        var foot = new Vector3(baseX, FloorY(0.6f), 0.6f);
        Branch(foot, new Vector3(baseX + Width * 0.16f, Surface + (Bottom - Surface) * 0.22f, 0.7f), 5.5f * u, 2);
        Branch(foot + new Vector3(4 * u, 0, -0.05f), new Vector3(baseX - Width * 0.08f, Surface + (Bottom - Surface) * 0.35f, 0.65f), 4 * u, 2);
        // ferns at its foot: long dark leaves with a midrib
        var saved = c.Context.Transform;
        for (int i = 0; i < 11; i++)
        {
            float z = R(0.5f, 0.62f), s = Scale(z);
            var p = Project(baseX + R(-8, 10) * u, FloorY(z) - R(0, 2) * u, z);
            float angle = R(-2.3f, -0.8f), len = R(5, 8) * u * s;
            c.Context.Transform = Matrix3x2.CreateRotation(angle, p) * saved;
            c.FillEllipse(p.X + len / 2, p.Y, len / 2, 1.0f * u * s, Fog(Rgb(0.14f, R(0.4f, 0.5f), 0.16f), z * 0.5f));
            c.Line(p, p + new Vector2(len, 0), Rgb(0.4f, 0.62f, 0.3f, 0.6f), 0.2f * u);
        }
        c.Context.Transform = saved;
    }

    /// <summary>Grey stones on the right of the middle, lit from above, with fine lines and moss at their feet.</summary>
    void PaintStones(Canvas c, Random r)
    {
        float R(float a, float b) => a + (float)r.NextDouble() * (b - a);
        foreach (var (fx, z, size) in new[] { (0.66f, 0.55f, 14f), (0.77f, 0.45f, 10f), (0.56f, 0.35f, 7f), (0.92f, 0.6f, 8f) })
        {
            float s = Scale(z), x = Left + Width * fx, w = size * u * s, hgt = size * 0.85f * u * s;
            var foot = Project(x, FloorY(z), z);
            var outline = new Vector2[10];
            for (int i = 0; i < 10; i++)
            {
                float a = MathF.PI + i / 9f * MathF.PI;   // over the top, left to right
                outline[i] = foot + new Vector2(MathF.Cos(a) * w * R(0.85f, 1.05f), MathF.Sin(a) * hgt * R(0.75f, 1.0f) + 0.4f * u);
            }
            c.FillPolygon(outline, Fog(Rgb(0.56f, 0.56f, 0.53f), z * 0.5f));
            c.FillPolygon([outline[5], outline[6], outline[7], outline[8], outline[9], foot + new Vector2(w * 0.1f, 0.4f * u)], Rgb(0.1f, 0.12f, 0.12f, 0.35f));   // the shaded side
            c.FillPolygon([outline[1], outline[2], outline[3], outline[4], foot + new Vector2(-w * 0.2f, -hgt * 0.5f)], Rgb(1, 1, 1, 0.16f));   // the lit top
            for (int i = 0; i < 4; i++)
            {
                var a0 = foot + new Vector2(R(-w * 0.6f, w * 0.3f), -R(hgt * 0.3f, hgt * 0.8f));
                c.Line(a0, a0 + new Vector2(R(2, 5) * u * s, R(1, 3) * u * s), Rgb(0.2f, 0.2f, 0.2f, 0.35f), 0.22f * u);
            }
            for (int i = 0; i < 14; i++)
                c.FillCircle(foot.X + R(-w, w), foot.Y - R(0, 1.4f) * u, R(0.4f, 0.9f) * u * s, Rgb(0.26f, R(0.55f, 0.7f), 0.2f, 0.95f));
        }
    }

    /// <summary>
    /// In front of everything that moves: the gravel behind the front glass, the glass's ends, the
    /// black frames at the top and the bottom, the black lid with its LED strip, the reflections.
    /// </summary>
    void PaintFront(Canvas c)
    {
        var r = new Random(4);
        float R(float a, float b) => a + (float)r.NextDouble() * (b - a);
        c.SoftShadow((tank.X + tank.Right) / 2, tank.Bottom + 2 * u, tank.W * 0.52f, 4 * u, 0.4f);

        // the gravel against the front glass: pebbles packed together (the photo has its own)
        if (scenery is null)
        {
            c.FillRoundRectShaded(Left, SoilFront, Width, Bottom - SoilFront, 0, Rgb(0.5f, 0.43f, 0.34f), Rgb(0.3f, 0.25f, 0.2f));
            for (int i = 0; i < (int)(Width / u * 6); i++)
            {
                float rx = R(0.55f, 1.3f) * u;
                Pebble(c, R(Left + rx, Right - rx), R(SoilFront + 0.6f * u, Bottom - 0.4f * u), rx, rx * R(0.55f, 0.8f), Gravel[r.Next(Gravel.Length)]);
            }
        }

        // the glass's ends: its edge catching the light, the seam of silicone inside it
        foreach (float x in new[] { tank.X + 0.8f * u, tank.Right - 0.8f * u })
        {
            c.Line(new Vector2(x, tank.Y + 5 * u), new Vector2(x, tank.Bottom - 3 * u), Rgb(0.7f, 0.94f, 0.9f, 0.75f), 1.6f * u);
            c.Line(new Vector2(x, tank.Y + 5 * u), new Vector2(x, tank.Bottom - 3 * u), Rgb(1, 1, 1, 0.7f), 0.35f * u);
        }
        foreach (float x in new[] { Left + 0.3f * u, Right - 0.3f * u })
            c.Line(new Vector2(x, Surface), new Vector2(x, Bottom), Rgb(0.08f, 0.1f, 0.1f, 0.55f), 0.45f * u);

        // the black frames: the bottom one the tank stands on, the top one round its rim
        c.FillRoundRectShaded(tank.X - 0.3f * u, Bottom, tank.W + 0.6f * u, tank.Bottom - Bottom, 0.5f * u, Rgb(0.2f, 0.21f, 0.22f), Rgb(0.04f, 0.04f, 0.05f));
        c.Line(new Vector2(tank.X, Bottom + 0.3f * u), new Vector2(tank.Right, Bottom + 0.3f * u), Rgb(1, 1, 1, 0.3f), 0.3f * u);
        c.FillRoundRectShaded(tank.X - 0.3f * u, tank.Y + 4 * u, tank.W + 0.6f * u, 2.8f * u, 0.5f * u, Rgb(0.22f, 0.23f, 0.24f), Rgb(0.05f, 0.05f, 0.06f));
        c.Line(new Vector2(tank.X, tank.Y + 4.3f * u), new Vector2(tank.Right, tank.Y + 4.3f * u), Rgb(1, 1, 1, 0.28f), 0.3f * u);

        // the lid: black, glossy on top, the LED strip's glow on the water below it
        c.Glow((tank.X + tank.Right) / 2, Surface, tank.W * 0.5f, 3.5f * u, Rgb(0.92f, 0.98f, 1, 0.3f));
        c.FillRoundRectShaded(tank.X + 0.5f * u, tank.Y, tank.W - 1 * u, 4.2f * u, 1 * u, Rgb(0.26f, 0.27f, 0.29f), Rgb(0.07f, 0.07f, 0.08f));
        c.Line(new Vector2(tank.X + 2 * u, tank.Y + 0.5f * u), new Vector2(tank.Right - 2 * u, tank.Y + 0.5f * u), Rgb(1, 1, 1, 0.4f), 0.3f * u);
        c.Line(new Vector2(tank.X + 3 * u, tank.Y + 3.9f * u), new Vector2(tank.Right - 3 * u, tank.Y + 3.9f * u), Rgb(0.95f, 0.99f, 1, 0.9f), 0.45f * u);
        for (float x = tank.X + 4 * u; x < tank.Right - 4 * u; x += 3.2f * u)   // the lamp's LEDs under the lid
            c.Glow(x, tank.Y + 3.9f * u, 1.2f * u, 0.7f * u, Rgb(1, 1, 1, 0.95f));

        // the air pump standing on the lid at the right end: white, with vents and a green light,
        // its tube going over the rim into the water
        var pump = Pump;
        float pw = pump.W, ph = pump.H, px = pump.X, py = pump.Y;
        c.SoftShadow(px + pw / 2, tank.Y + 0.4f * u, pw * 0.6f, 1.2f * u, 0.5f);
        c.FillRoundRectShaded(px, py, pw, ph, 2.6f * u, Rgb(0.98f, 0.98f, 0.99f), Rgb(0.66f, 0.68f, 0.72f));
        c.FillRoundRectShaded(px + 0.8f * u, py + 0.5f * u, pw - 1.6f * u, 2.2f * u, 1.6f * u, Rgb(1, 1, 1, 0.9f), Rgb(1, 1, 1, 0));   // its glossy top
        c.StrokeRoundRect(px, py, pw, ph, 2.6f * u, Rgb(0.45f, 0.48f, 0.52f, 0.6f), 0.25f * u);
        for (int i = 0; i < 6; i++)   // vents
        {
            float vx = px + 2.2f * u + i * 1.15f * u;
            c.Line(new Vector2(vx, py + 2.6f * u), new Vector2(vx, py + ph - 1.8f * u), Rgb(0.35f, 0.38f, 0.43f, 0.8f), 0.45f * u);
        }
        var dial = new Vector2(px + pw - 5 * u, py + ph / 2 + 0.3f * u);
        c.FillCircle(dial.X, dial.Y, 2.2f * u, Rgb(0.8f, 0.82f, 0.86f));
        c.FillCircle(dial.X - 0.3f * u, dial.Y - 0.3f * u, 1.7f * u, Rgb(0.93f, 0.94f, 0.96f));
        c.Line(dial, dial + new Vector2(1.1f * u, -1.1f * u), Rgb(0.3f, 0.32f, 0.36f), 0.4f * u);
        c.FillCircle(px + pw - 1.8f * u, py + 1.8f * u, 0.6f * u, Rgb(0.25f, 0.92f, 0.45f));   // power light
        c.Glow(px + pw - 1.8f * u, py + 1.8f * u, 1.6f * u, 1.6f * u, Rgb(0.4f, 1, 0.5f, 0.55f));
        // the outlet on its side and the tube from it over the rim, down into the water
        var outlet = new Vector2(px + pw + 0.6f * u, py + ph * 0.6f);
        c.FillRoundRect(px + pw - 0.2f * u, outlet.Y - 0.5f * u, 1.4f * u, 1 * u, 0.4f * u, Rgb(0.75f, 0.77f, 0.8f));
        var tubeTop = new Vector2(StoneX + 3 * u, tank.Y + 0.3f * u);
        var tubeColor = Rgb(0.86f, 0.95f, 0.95f, 0.8f);
        c.Line(outlet, outlet + new Vector2(1.6f * u, 0), tubeColor, 0.75f * u);
        c.Line(outlet + new Vector2(1.6f * u, 0), tubeTop + new Vector2(0, -0.8f * u), tubeColor, 0.75f * u);
        c.Line(tubeTop + new Vector2(0, -0.8f * u), tubeTop + new Vector2(0, 7 * u), Rgb(0.86f, 0.95f, 0.95f, 0.6f), 0.75f * u);

        // reflections on the front glass: a broad soft band and a thin bright streak
        var saved = c.Context.Transform;
        c.Context.Transform = Matrix3x2.CreateRotation(-0.5f, new Vector2(tank.X + tank.W * 0.18f, tank.Y + tank.H * 0.5f)) * saved;
        c.Glow(tank.X + tank.W * 0.18f, tank.Y + tank.H * 0.5f, tank.H * 0.18f, tank.H * 0.9f, Rgb(1, 1, 1, 0.08f));
        c.Context.Transform = saved;
        c.Line(new Vector2(tank.Right - tank.W * 0.06f, Surface + 2 * u), new Vector2(tank.Right - tank.W * 0.075f, Bottom - 2 * u), Rgb(1, 1, 1, 0.13f), 0.6f * u);
    }

    /// <summary>A tile of caustics, the bright web sunlight makes on a floor under rippling water.</summary>
    static Pixels CausticTexture(int n)
    {
        (float kx, float ky, float phase)[] waves = [(3, 1, 0.3f), (-2, 3, 1.7f), (1, -4, 2.9f), (4, 2, 4.1f)];
        var data = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float v = 0;
                foreach (var (kx, ky, phase) in waves) v += MathF.Cos(MathF.Tau * (kx * x + ky * y) / n + phase);
                float k = Math.Clamp(1 - MathF.Abs(v) * 0.55f, 0, 1);
                byte a = (byte)(MathF.Pow(k, 5) * 230);
                int i = (y * n + x) * 4;
                data[i] = data[i + 1] = data[i + 2] = data[i + 3] = a;   // white, premultiplied
            }
        return new Pixels(n, n, data);
    }

    // ================= what moves =================

    public void Draw(Canvas c)
    {
        if (failed || back is null || front is null) return;
        var a = Area;
        var saved = c.Context.Transform;
        c.Image(back, a.X, a.Y, a.W, a.H);
        float h = Bottom - Surface;

        // light rays from the lamp, swaying slowly
        for (int i = 0; i < 6; i++)
        {
            float x = Left + Width * (0.08f + 0.17f * i) + MathF.Sin(clock * 0.13f + i * 1.3f) * 3 * u;
            float alpha = 0.13f + 0.06f * MathF.Sin(clock * 0.5f + i * 1.7f);
            var top = new Vector2(x, Surface + h * 0.45f);
            c.Context.Transform = Matrix3x2.CreateRotation(0.22f, new Vector2(x, Surface)) * saved;
            c.Glow(top.X, top.Y, (2.5f + i % 3) * u, h * 0.6f, Rgb(0.95f, 1, 0.98f, alpha));
        }
        c.Context.Transform = saved;

        // caustics rippling over the gravel: two layers drifting apart
        if (caustics is not null && floor is not null)
        {
            caustics.Opacity = (scenery is null ? 0.4f : 0.2f) * c.Opacity;
            caustics.Transform = Matrix3x2.CreateScale(0.9f * u / 1.8f, 0.32f * u / 1.8f) * Matrix3x2.CreateTranslation(clock * 6 * u, clock * 2 * u);
            c.Context.FillGeometry(floor, caustics);
            caustics.Transform = Matrix3x2.CreateScale(1.2f * u / 1.8f, 0.4f * u / 1.8f) * Matrix3x2.CreateTranslation(-clock * 4 * u, clock * 3 * u);
            c.Context.FillGeometry(floor, caustics);
        }

        foreach (var p in plants) if (!p.Front) DrawPlant(c, p);
        foreach (var f in fish.OrderByDescending(f => f.Pos.Z)) DrawFish(c, f, saved);
        c.Context.Transform = saved;
        foreach (var b in bubbles) DrawBubble(c, b);
        foreach (var p in pops)
        {
            // a bubble bursting at the surface: a little ring spreading and fading
            float t = p.Age / PopTime, r = (0.6f + 2.2f * t) * u * Scale(p.Z);
            var at = Project(p.X, Surface, p.Z);
            c.StrokeEllipse(at.X, at.Y, r, r * 0.35f, Rgb(1, 1, 1, 0.7f * (1 - t)), 0.25f * u);
        }
        foreach (var p in plants) if (p.Front) DrawPlant(c, p);

        // the surface, gently moving
        Span<Vector2> wave = stackalloc Vector2[65];
        for (int i = 0; i < wave.Length; i++)
        {
            float t = i / (wave.Length - 1f), x = Left + Width * t;
            float churn = MathF.Exp(-MathF.Pow((x - StoneX) / (5 * u), 2)) * 0.9f * u * MathF.Sin(clock * 9 + x / u * 0.5f);   // over the bubbles
            wave[i] = new Vector2(x, Surface + 0.45f * u * MathF.Sin(t * 40 + clock * 1.6f) + 0.25f * u * MathF.Sin(t * 97 - clock * 2.3f) + churn);
        }
        c.Polyline(wave, Rgb(1, 1, 1, 0.6f), 0.45f * u);
        c.Image(front, a.X, a.Y, a.W, a.H);
    }

    /// <summary>A grass leaf (a long ribbon) or a stem with pairs of small leaves, swaying more the higher up.</summary>
    void DrawPlant(Canvas c, Plant p)
    {
        float s = Scale(p.Z), baseY = FloorY(p.Z);
        const int n = 9;
        Vector2 At(float t)
        {
            float sway = MathF.Sin(clock * 0.9f + p.Phase + t * 2.2f) * MathF.Pow(t, 1.5f) * 4 * u + MathF.Sin(clock * 0.37f + p.Phase) * t * 1.5f * u;
            return Project(p.X + sway + p.Lean * t, baseY - p.Height * t, p.Z);
        }
        var prev = At(0);
        for (int i = 1; i <= n; i++)
        {
            float t = i / (float)n;
            var pt = At(t);
            var col = Fog(Mix(Canvas.Darker(p.Color, 0.3f), Canvas.Lighter(p.Color, 0.25f), t), p.Z);
            if (p.Grass)
                c.Line(prev, pt, col, (1.9f - 1.3f * t) * u * s);
            else
            {
                c.Line(prev, pt, Fog(Rgb(0.35f, 0.5f, 0.24f), p.Z), 0.4f * u * s);
                var leaf = p.Red && t > 0.5f ? Fog(Rgb(0.9f, 0.3f, 0.24f), p.Z) : col;
                float lw = (1.8f - 0.6f * t) * u * s;
                c.FillEllipse(pt.X - lw * 0.7f, pt.Y + 0.3f * u * s, lw, 0.5f * u * s, leaf);
                c.FillEllipse(pt.X + lw * 0.7f, pt.Y + 0.3f * u * s, lw, 0.5f * u * s, leaf);
            }
            prev = pt;
        }
    }

    void DrawBubble(Canvas c, Bubble b)
    {
        var p = Project(b.X + MathF.Sin(b.Phase + clock * b.Wobble) * 0.6f * u, b.Y, b.Z);
        float r = b.R * Scale(b.Z) * (1 + 0.5f * Math.Clamp((b.From - b.Y) / (Bottom - Surface), 0, 1));
        c.FillCircle(p.X, p.Y, r, Rgb(0.92f, 0.99f, 1, 0.35f));
        c.FillCircle(p.X - r * 0.3f, p.Y - r * 0.35f, r * 0.38f, Rgb(1, 1, 1, 0.85f));
    }

    // ================= the fish =================

    enum Species { Neon, Guppy, Platy, Angel, Shrimp }

    sealed class Fish
    {
        public Species Kind;
        public int School;
        public float Length, Phase, Startled, GoalTime;
        public Vector3 Pos, Vel, Goal;
        public Color4 Color;
    }

    sealed class Plant
    {
        public bool Grass, Front, Red;
        public float X, Z, Height, Lean, Phase;
        public Color4 Color;
    }

    sealed class Bubble
    {
        public float X, Y, Z, R, Speed, Phase, Wobble, Age, From;
    }

    /// <summary>A bubble bursting at the surface (see <see cref="Draw"/>).</summary>
    sealed class Pop
    {
        public float X, Z, Age;
    }

    const float PopTime = 0.35f;
    readonly List<Pop> pops = [];

    void Swim(Fish f, float dt)
    {
        float top = Surface + 3 * u, z01 = f.Pos.Z / Depth;
        float bottom = FloorY(z01) - (f.Kind == Species.Angel ? 14 : 4) * u;
        if (f.Kind == Species.Shrimp) { Crawl(f, dt); return; }

        f.Startled = MathF.Max(0, f.Startled - dt);
        f.GoalTime -= dt;
        var steer = Vector3.Zero;
        float cruise = f.Kind switch { Species.Angel => 1.0f, Species.Neon => 2.6f, _ => 2.0f } * f.Length;
        if (f.Kind == Species.Angel)
        {
            if (f.GoalTime <= 0 || Vector3.Distance(f.Pos, f.Goal) < f.Length)
            {
                f.Goal = new Vector3(Between(Left + 15 * u, Right - 15 * u), Between(top + 10 * u, bottom), Between(0.15f, 0.85f) * Depth);
                f.GoalTime = Between(5, 12);
            }
            steer += Vector3.Normalize(f.Goal - f.Pos + new Vector3(0.001f)) * cruise - f.Vel;
        }
        else
        {
            // a school: keep apart, swim along, stay together, follow the school's wandering goal
            Vector3 apart = Vector3.Zero, along = Vector3.Zero, middle = Vector3.Zero;
            int n = 0;
            foreach (var o in fish)
            {
                if (o == f || o.School != f.School) continue;
                var d = f.Pos - o.Pos;
                float dist = d.Length();
                if (dist > f.Length * 5) continue;
                if (dist < f.Length * 1.3f && dist > 0.01f) apart += d / (dist * dist) * f.Length * f.Length;
                along += o.Vel;
                middle += o.Pos;
                n++;
            }
            float together = f.Kind == Species.Neon ? 1 : 0.4f;   // the neons school tightly; the others only keep loosely together
            if (n > 0)
            {
                steer += (along / n - f.Vel) * 0.6f * together;
                steer += (middle / n - f.Pos) * 0.5f * together;
            }
            steer += apart * 3;
            var leader = fish.First(o => o.School == f.School);
            if (leader == f && (f.GoalTime <= 0 || Vector3.Distance(f.Pos, f.Goal) < f.Length * 3))
            {
                f.Goal = new Vector3(Between(Left + 10 * u, Right - 10 * u), Between(top + 4 * u, bottom - 2 * u), Between(0.1f, 0.9f) * Depth);
                f.GoalTime = Between(4, 9);
            }
            steer += Vector3.Normalize(leader.Goal - f.Pos + new Vector3(0.001f)) * cruise * 0.4f;
        }
        // the glass, the surface and the gravel push back
        float margin = f.Length * 1.5f;
        if (f.Pos.X < Left + margin) steer.X += (Left + margin - f.Pos.X) * 2;
        if (f.Pos.X > Right - margin) steer.X -= (f.Pos.X - Right + margin) * 2;
        if (f.Pos.Y < top) steer.Y += (top - f.Pos.Y) * 3;
        if (f.Pos.Y > bottom) steer.Y -= (f.Pos.Y - bottom) * 3;
        if (f.Pos.Z < 0.06f * Depth) steer.Z += (0.06f * Depth - f.Pos.Z) * 2;
        if (f.Pos.Z > 0.95f * Depth) steer.Z -= (f.Pos.Z - 0.95f * Depth) * 2;

        f.Vel += steer * dt * (f.Kind == Species.Angel ? 0.6f : 2.2f);
        float max = cruise * (f.Startled > 0 ? 3.5f : 1.6f), min = cruise * 0.35f;
        float speed = f.Vel.Length();
        if (speed > max) f.Vel *= max / speed;
        else if (speed < min && speed > 0.001f) f.Vel *= min / speed;
        f.Vel.Y *= 1 - dt * 1.5f;   // fish swim mostly level
        f.Pos += f.Vel * dt;
        f.Pos.Y = Math.Clamp(f.Pos.Y, Surface + 1 * u, SoilFront);
        f.Phase += dt * (5 + f.Vel.Length() / f.Length * 3);
    }

    /// <summary>A shrimp picks its way over the gravel, stops to graze, and now and then hops a little.</summary>
    void Crawl(Fish f, float dt)
    {
        f.GoalTime -= dt;
        if (f.GoalTime <= 0)
        {
            f.Goal = new Vector3(Math.Clamp(f.Pos.X + Between(-20, 20) * u, Left + 6 * u, Right - 6 * u), 0, Math.Clamp(f.Pos.Z + Between(-0.2f, 0.2f) * Depth, 0.1f * Depth, 0.9f * Depth));
            f.GoalTime = Between(2, 6);
        }
        var to = f.Goal - f.Pos;
        to.Y = 0;
        float dist = to.Length();
        var want = dist > 1 * u && f.GoalTime < 4 ? to / dist * 4 * u : Vector3.Zero;
        f.Vel += (want - new Vector3(f.Vel.X, 0, f.Vel.Z)) * dt * 3;
        f.Vel.Y = f.Startled > 0 ? f.Vel.Y : 0;
        f.Startled = MathF.Max(0, f.Startled - dt);
        f.Pos += new Vector3(f.Vel.X, 0, f.Vel.Z) * dt;
        float hop = f.Startled > 0 ? MathF.Sin(f.Startled / 1.2f * MathF.PI) * 6 * u : 0;
        f.Pos.Y = FloorY(f.Pos.Z / Depth) - 0.8f * u - hop;
        f.Phase += dt * (2 + new Vector2(f.Vel.X, f.Vel.Z).Length() / u);
    }

    void MoveBubbles(float dt)
    {
        // the air stone: a lively column of round bubbles; the CO2 diffuser: a fine mist drifting in the current
        airClock += dt;
        while (airClock > 0.04f)
        {
            airClock -= 0.04f;
            float y = StoneY - 1 * u;
            bubbles.Add(new Bubble { X = StoneX + Between(-1.4f, 1.4f) * u, Y = y, From = y, Z = StoneZ + Between(-0.03f, 0.03f), R = Between(0.45f, 1.25f) * u, Speed = Between(26, 38) * u, Phase = Between(0, 6.3f), Wobble = Between(6, 11) });
        }
        mistClock += dt;
        while (mistClock > 0.07f)
        {
            mistClock -= 0.07f;
            float y = FloorY(0.85f) - 6 * u;
            bubbles.Add(new Bubble { X = Right - 14 * u + Between(-0.8f, 0.8f) * u, Y = y, From = y, Z = 0.85f, R = Between(0.12f, 0.24f) * u, Speed = Between(5, 9) * u, Phase = Between(0, 6.3f), Wobble = Between(1, 3) });
        }
        for (int i = bubbles.Count - 1; i >= 0; i--)
        {
            var b = bubbles[i];
            b.Age += dt;
            b.Y -= b.Speed * dt;
            if (b.R < 0.3f * u) b.X -= MathF.Sin(clock * 0.5f + b.Phase) * 2 * u * dt + 1.5f * u * dt;   // the mist drifts with the current
            if (b.Y < Surface + 0.5f * u || b.Age > 12)
            {
                if (b.R >= 0.3f * u && b.Y < Surface + 0.5f * u) pops.Add(new Pop { X = b.X, Z = b.Z });
                bubbles.RemoveAt(i);
            }
        }
        for (int i = pops.Count - 1; i >= 0; i--)
            if ((pops[i].Age += dt) > PopTime) pops.RemoveAt(i);
    }

    // ---- how they look: shapes kept once (a fish is 1 long, head to the right), drawn moved, turned and tinted ----

    void MakeShapes(Canvas c)
    {
        static Vector2[] Smooth(params (float x, float y)[] k)
        {
            var points = new List<Vector2>();
            int n = k.Length;
            for (int i = 0; i < n; i++)
            {
                var p0 = new Vector2(k[(i - 1 + n) % n].x, k[(i - 1 + n) % n].y);
                var p1 = new Vector2(k[i].x, k[i].y);
                var p2 = new Vector2(k[(i + 1) % n].x, k[(i + 1) % n].y);
                var p3 = new Vector2(k[(i + 2) % n].x, k[(i + 2) % n].y);
                for (int s = 0; s < 4; s++)
                {
                    float t = s / 4f, t2 = t * t, t3 = t2 * t;
                    points.Add(0.5f * (2 * p1 + (p2 - p0) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (3 * p1 - p0 - 3 * p2 + p3) * t3));
                }
            }
            return [.. points];
        }
        static Vector2[] Poly(params (float x, float y)[] k) => [.. k.Select(p => new Vector2(p.x, p.y))];
        void Add(string name, Vector2[] points) => shapes[name] = c.Shape(points);

        Add("neon", Smooth((0.5f, 0), (0.38f, -0.085f), (0.15f, -0.125f), (-0.12f, -0.11f), (-0.34f, -0.06f), (-0.43f, -0.03f), (-0.43f, 0.03f), (-0.34f, 0.055f), (-0.12f, 0.1f), (0.15f, 0.115f), (0.38f, 0.075f)));
        Add("neon-red", Poly((0.08f, 0.015f), (-0.16f, -0.005f), (-0.4f, 0.0f), (-0.42f, 0.03f), (-0.34f, 0.05f), (-0.12f, 0.095f), (0.08f, 0.105f)));
        Add("neon-line", Poly((0.37f, -0.03f), (0.1f, -0.045f), (-0.2f, -0.04f), (-0.39f, -0.022f), (-0.39f, -0.002f), (-0.2f, -0.01f), (0.1f, -0.012f), (0.37f, -0.004f)));
        Add("neon-tail", Poly((-0.41f, 0), (-0.6f, -0.11f), (-0.55f, 0), (-0.6f, 0.11f)));
        Add("neon-fin", Poly((0.02f, -0.11f), (-0.09f, -0.2f), (-0.15f, -0.1f)));

        Add("guppy", Smooth((0.5f, 0), (0.4f, -0.08f), (0.2f, -0.11f), (0.0f, -0.1f), (-0.12f, -0.06f), (-0.18f, -0.03f), (-0.18f, 0.03f), (-0.12f, 0.06f), (0.0f, 0.1f), (0.2f, 0.11f), (0.4f, 0.07f)));
        Add("guppy-tail", Smooth((-0.16f, 0), (-0.3f, -0.18f), (-0.55f, -0.32f), (-0.63f, -0.1f), (-0.63f, 0.1f), (-0.55f, 0.32f), (-0.3f, 0.18f)));
        Add("guppy-fin", Poly((0.02f, -0.1f), (-0.14f, -0.26f), (-0.2f, -0.07f)));

        Add("platy", Smooth((0.5f, 0), (0.38f, -0.13f), (0.12f, -0.2f), (-0.15f, -0.17f), (-0.32f, -0.08f), (-0.38f, -0.04f), (-0.38f, 0.04f), (-0.32f, 0.08f), (-0.15f, 0.15f), (0.12f, 0.18f), (0.38f, 0.12f)));
        Add("platy-tail", Poly((-0.36f, 0), (-0.58f, -0.18f), (-0.53f, 0), (-0.58f, 0.18f)));
        Add("platy-fin", Poly((0.05f, -0.18f), (-0.1f, -0.3f), (-0.22f, -0.16f)));

        Add("angel", Smooth((0.42f, 0), (0.3f, -0.2f), (0.08f, -0.3f), (-0.15f, -0.24f), (-0.3f, -0.08f), (-0.32f, 0), (-0.3f, 0.08f), (-0.15f, 0.24f), (0.08f, 0.3f), (0.3f, 0.2f)));
        Add("angel-top", Smooth((0.14f, -0.26f), (-0.02f, -0.6f), (-0.42f, -1.02f), (-0.27f, -0.55f), (-0.22f, -0.2f)));
        Add("angel-bottom", Smooth((0.14f, 0.26f), (-0.02f, 0.6f), (-0.42f, 1.02f), (-0.27f, 0.55f), (-0.22f, 0.2f)));
        Add("angel-tail", Poly((-0.3f, 0), (-0.58f, -0.26f), (-0.5f, 0), (-0.58f, 0.26f)));
        Add("angel-bar1", Poly((0.36f, -0.12f), (0.27f, -0.24f), (0.22f, -0.22f), (0.22f, 0.22f), (0.27f, 0.24f), (0.36f, 0.12f)));
        Add("angel-bar2", Poly((0.1f, -0.29f), (0.0f, -0.5f), (-0.06f, -0.4f), (-0.06f, 0.42f), (0.0f, 0.52f), (0.1f, 0.29f)));
        Add("angel-bar3", Poly((-0.16f, -0.24f), (-0.22f, -0.2f), (-0.22f, 0.2f), (-0.16f, 0.24f)));

        roundness = Shading(0.16f);
        roundnessTall = Shading(0.32f);
        ID2D1LinearGradientBrush Shading(float half)
        {
            using var stops = c.Context.CreateGradientStopCollection(
            [
                new GradientStop(0, new Color4(0, 0, 0, 0.38f)),
                new GradientStop(0.45f, new Color4(0, 0, 0, 0)),
                new GradientStop(0.75f, new Color4(1, 1, 1, 0.2f)),
                new GradientStop(1, new Color4(1, 1, 1, 0)),
            ]);
            return c.Context.CreateLinearGradientBrush(new LinearGradientBrushProperties(new Vector2(0, -half), new Vector2(0, half)), stops);
        }

        Add("shrimp", Smooth((0.45f, -0.02f), (0.3f, -0.14f), (0.0f, -0.17f), (-0.26f, -0.1f), (-0.42f, 0.03f), (-0.38f, 0.09f), (-0.2f, 0.05f), (0.05f, 0.07f), (0.3f, 0.06f)));
        Add("shrimp-tail", Poly((-0.4f, 0.03f), (-0.6f, -0.06f), (-0.57f, 0.12f)));
    }

    void DrawFish(Canvas c, Fish f, Matrix3x2 saved)
    {
        float z = f.Pos.Z / Depth, s = Scale(z);
        var p = Project(f.Pos.X, f.Pos.Y, z);
        // which way it swims: across (seen side on), or into or out of the tank (seen narrowing to its edge)
        float vx = f.Vel.X, vz = f.Vel.Z * 0.7f;
        float yaw = MathF.Atan2(vz, vx), side = MathF.Cos(yaw);
        float facing = side >= 0 ? 1 : -1, width = MathF.Max(MathF.Abs(side), 0.16f);
        float pitch = Math.Clamp(MathF.Atan2(f.Vel.Y, MathF.Sqrt(vx * vx + vz * vz) + 0.001f), -0.6f, 0.6f);
        float len = f.Length * s;
        var body = Matrix3x2.CreateScale(width * len * facing, len) * Matrix3x2.CreateRotation(pitch * facing, Vector2.Zero) * Matrix3x2.CreateTranslation(p) * saved;
        float tail = MathF.Sin(f.Phase) * (f.Kind == Species.Angel ? 0.2f : 0.35f);
        Color4 F(Color4 col) => Fog(col, z);

        switch (f.Kind)
        {
            case Species.Neon:
                c.Context.Transform = Matrix3x2.CreateRotation(tail, new Vector2(-0.42f, 0)) * body;
                c.Fill(shapes["neon-tail"], F(Rgb(0.88f, 0.9f, 0.92f, 0.45f)));
                c.Context.Transform = body;
                c.Fill(shapes["neon-fin"], F(Rgb(0.88f, 0.9f, 0.92f, 0.4f)));
                c.Fill(shapes["neon"], F(Rgb(0.7f, 0.76f, 0.72f, 0.95f)));
                c.Fill(shapes["neon-red"], F(Rgb(0.98f, 0.12f, 0.14f, 1)));
                Round(c, shapes["neon"], roundness);
                c.Fill(shapes["neon-line"], F(Rgb(0.1f, 0.88f, 1, 1)));
                Eye(c, 0.35f, -0.015f, 0.05f, F(Rgb(0.88f, 0.9f, 0.92f)));
                break;
            case Species.Guppy:
                c.Context.Transform = Matrix3x2.CreateRotation(tail * 0.7f, new Vector2(-0.16f, 0)) * body;
                c.Fill(shapes["guppy-tail"], F(new Color4(f.Color.R, f.Color.G, f.Color.B, 0.88f)));
                c.Context.Transform = body;
                c.Fill(shapes["guppy-fin"], F(new Color4(f.Color.R, f.Color.G, f.Color.B, 0.75f)));
                c.Fill(shapes["guppy"], F(Rgb(0.76f, 0.79f, 0.8f, 0.97f)));
                Round(c, shapes["guppy"], roundness);
                Eye(c, 0.36f, -0.02f, 0.06f, F(Rgb(0.92f, 0.85f, 0.6f)));
                break;
            case Species.Platy:
                c.Context.Transform = Matrix3x2.CreateRotation(tail, new Vector2(-0.36f, 0)) * body;
                c.Fill(shapes["platy-tail"], F(Rgb(0.98f, 0.4f, 0.1f, 0.85f)));
                c.Context.Transform = body;
                c.Fill(shapes["platy-fin"], F(Rgb(0.98f, 0.45f, 0.12f, 0.8f)));
                c.Fill(shapes["platy"], F(Rgb(0.99f, 0.56f, 0.1f, 1)));
                Round(c, shapes["platy"], roundness);
                Eye(c, 0.35f, -0.03f, 0.06f, F(Rgb(0.95f, 0.8f, 0.4f)));
                break;
            case Species.Angel:
                c.Context.Transform = Matrix3x2.CreateRotation(tail, new Vector2(-0.3f, 0)) * body;
                c.Fill(shapes["angel-tail"], F(Rgb(0.9f, 0.92f, 0.88f, 0.45f)));
                c.Context.Transform = body;
                c.Fill(shapes["angel-top"], F(Rgb(0.9f, 0.92f, 0.88f, 0.5f)));
                c.Fill(shapes["angel-bottom"], F(Rgb(0.9f, 0.92f, 0.88f, 0.5f)));
                c.Line(new Vector2(0.12f, 0.22f), new Vector2(-0.04f, 0.78f), F(Rgb(0.92f, 0.92f, 0.88f, 0.65f)), 0.012f);
                c.Line(new Vector2(0.1f, 0.22f), new Vector2(-0.1f, 0.82f), F(Rgb(0.92f, 0.92f, 0.88f, 0.65f)), 0.012f);
                c.Fill(shapes["angel"], F(Rgb(0.88f, 0.9f, 0.85f, 0.98f)));
                foreach (var bar in new[] { "angel-bar1", "angel-bar2", "angel-bar3" }) c.Fill(shapes[bar], F(Rgb(0.06f, 0.06f, 0.06f, 0.78f)));
                Round(c, shapes["angel"], roundnessTall);
                Eye(c, 0.3f, -0.06f, 0.045f, F(Rgb(0.95f, 0.35f, 0.2f)));
                break;
            case Species.Shrimp:
            {
                var red = F(Rgb(0.92f, 0.12f, 0.1f, 0.95f));
                c.Context.Transform = body;
                float step = MathF.Sin(f.Phase * 3) * 0.04f;
                for (int i = 0; i < 5; i++)
                {
                    float lx = 0.25f - i * 0.11f;
                    c.Line(new Vector2(lx, 0.06f), new Vector2(lx - 0.05f + (i % 2 == 0 ? step : -step), 0.24f), red, 0.025f);
                }
                c.Line(new Vector2(0.42f, -0.08f), new Vector2(0.9f, -0.35f), red, 0.012f);
                c.Line(new Vector2(0.42f, -0.06f), new Vector2(0.95f, -0.18f), red, 0.012f);
                c.Fill(shapes["shrimp-tail"], red);
                c.Fill(shapes["shrimp"], red);
                Round(c, shapes["shrimp"], roundness);
                c.FillCircle(0.36f, -0.08f, 0.035f, Rgb(0.05f, 0.05f, 0.05f));
                break;
            }
        }
        // a highlight along the back, where the lamp catches it
        if (f.Kind != Species.Shrimp)
            c.Line(new Vector2(0.3f, -0.07f), new Vector2(-0.12f, -0.085f), Rgb(1, 1, 1, 0.3f * (1 - z * 0.6f)), 0.025f);
    }

    static void Round(Canvas c, ID2D1Geometry shape, ID2D1LinearGradientBrush? shading)
    {
        if (shading is null) return;
        shading.Opacity = c.Opacity;
        c.Context.FillGeometry(shape, shading);
    }

    static void Eye(Canvas c, float x, float y, float r, Color4 iris)
    {
        c.FillCircle(x, y, r, iris);
        c.FillCircle(x + r * 0.15f, y, r * 0.55f, Rgb(0.03f, 0.03f, 0.04f));
        c.FillCircle(x - r * 0.15f, y - r * 0.3f, r * 0.25f, Rgb(1, 1, 1, 0.85f));
    }

    void Release()
    {
        back?.Dispose(); back = null;
        front?.Dispose(); front = null;
        caustics?.Dispose(); caustics = null;
        causticPicture?.Dispose(); causticPicture = null;
        scenery?.Dispose(); scenery = null;
        floor?.Dispose(); floor = null;
        roundness?.Dispose(); roundness = null;
        roundnessTall?.Dispose(); roundnessTall = null;
        foreach (var g in shapes.Values) g.Dispose();
        shapes.Clear();
    }

    public void Dispose() => Release();

    /// <summary>The tank's water is a mid tone throughout: light text reads on it.</summary>
    public float? LightAt(Box box) => 0.42f;
}
