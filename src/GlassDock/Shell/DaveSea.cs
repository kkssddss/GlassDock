using System.Numerics;
using GlassDock.Graphics;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace GlassDock.Shell;

/// <summary>
/// The aquarium style's tank when the user's own DAVE THE DIVER art was built in (the Dave folder: personal
/// use only, never in the public source or in builds for anyone else): a home fish tank behind the
/// icons (black frames round its rim and base, a black lid with its lamp, glass ends catching the
/// light) with the sea inside it. The sea is the game's official underwater illustration (from
/// MINTROCKET's press kit) cut to the tank: sunlight from above, stone pillars fading into the blue,
/// coral at both ends. The game's own pixel fish (its encyclopedia pictures) swim in it in depth: nearer
/// ones bigger, farther ones smaller and fading into the blue; now and then one swims off into the
/// distance and comes back; the little ones go about in schools. Pixel-sharp, 30 frames a second; the
/// tank is painted once, only the fish and the water's surface move. When the game's own film of a dive
/// was built in too (Dave/explore), it is the sea behind the fish instead of the illustration: the camera
/// following Dave down from the sunlit reef into the dark, looping with a slow dissolve.
/// </summary>
public sealed class DaveSea : ITankScene
{
    const float FrameTime = 1 / 30f;
    /// <summary>How big a fish is at the very back, against its size at the front.</summary>
    const float Far = 0.28f;
    /// <summary>Where the band of the illustration that shows is centred, from its top (0) to its bottom (1).</summary>
    const float BandMiddle = 0.6f;
    /// <summary>The film: its frames a second, how many of its last frames dissolve into its first ones (so the loop has no seam), and where Dave is in it (the band that shows is centred on him).</summary>
    const float FilmFps = 7, Dissolve = 12, FilmMiddle = 0.51f;

    /// <summary>The art is built in: the game's own film of a dive, or the sea and at least one fish.</summary>
    public static bool Available => BuiltInPictures.Names("Dave/explore/").Any() || (BuiltInPictures.Names("Dave/fish/").Any() && BuiltInPictures.Names("Dave/sea.").Any());

    Box tank;
    float u = 1, clock, sinceFrame;
    string key = "";
    bool failed;
    ID2D1Bitmap1? sea, back, front;
    readonly List<(string Name, ID2D1Bitmap1 Bitmap)> sprites = [];
    readonly List<Swimmer> fish = [];
    /// <summary>The game's own film of a dive (MINTROCKET's press kit): the camera following Dave down from the sunlit reef into the dark, when built in.</summary>
    readonly List<ID2D1Bitmap1> film = [];
    readonly Random rng = new(7);

    sealed class Swimmer
    {
        public int Sprite;
        public Vector3 Pos, Vel, Goal;
        public float Cruise, Phase, GoalTime, Startled;
        public bool Left, Upright;
        public Swimmer? Leader;      // a fish in a school keeps near its leader
        public Vector3 Offset;       // where in the school it keeps
    }

    /// <summary>Where the pictures go: the tank with room for its shadow below.</summary>
    public Box Area => new(tank.X - 4 * u, tank.Y - 2 * u, tank.W + 8 * u, tank.H + 10 * u);
    public IEnumerable<Box> Covered => [Area];
    /// <summary>A sprite's pixel, in screen pixels, at the front.</summary>
    float PixelSize => 0.62f * u;

    // ---- the tank: the lid and the rim's frame on top, the base's frame below, the water between ----
    float WaterLeft => tank.X + 1.6f * u;
    float WaterRight => tank.Right - 1.6f * u;
    /// <summary>The water's surface, under the lid and the top frame.</summary>
    float Surface => tank.Y + 7.5f * u;
    /// <summary>The inside of the glass bottom, above the base's frame.</summary>
    float WaterBottom => tank.Bottom - 4 * u;

    // ---- where the fish swim: x along, y down, z from the front glass (0) to the far blue (1) ----
    float Left => WaterLeft + 3 * u;
    float Right => WaterRight - 3 * u;
    float Top => Surface + 3 * u;
    float Bottom => WaterBottom - 3 * u;
    Vector2 Vanish => new((tank.X + tank.Right) / 2, Surface + (WaterBottom - Surface) * 0.4f);
    static float Scale(float z) => 1 - (1 - Far) * z;
    Vector2 Project(Vector3 p) => Vanish + (new Vector2(p.X, p.Y) - Vanish) * Scale(p.Z);
    float Between(float a, float b) => a + (float)rng.NextDouble() * (b - a);
    static Color4 Rgb(float r, float g, float b, float a = 1) => new(r, g, b, a);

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
        sinceFrame += dt;
        if (sinceFrame < FrameTime) return false;
        sinceFrame = 0;
        return true;
    }

    public void Poke(Vector2 at)
    {
        foreach (var f in fish)
        {
            var away = Project(f.Pos) - at;
            if (away.Length() > 30 * u) continue;
            if (away.LengthSquared() < 1) away = new Vector2(1, 0);
            away = Vector2.Normalize(away);
            f.Goal = f.Pos + new Vector3(away.X * 40 * u, away.Y * 10 * u, Between(0.1f, 0.4f));
            f.Startled = 1.5f;
        }
    }

    // ================= setting it up =================

    void Build(Canvas c)
    {
        back?.Dispose(); back = null;
        front?.Dispose(); front = null;
        try
        {
            if (sprites.Count == 0 && film.Count == 0)
            {
                foreach (var name in BuiltInPictures.Names("Dave/explore/"))
                    if (BuiltInPictures.Get(name) is { } frame) film.Add(c.CreateBitmap(frame));
                foreach (var name in BuiltInPictures.Names("Dave/fish/"))
                    if (BuiltInPictures.Get(name) is { } pixels) sprites.Add((Path.GetFileNameWithoutExtension(name), c.CreateBitmap(pixels)));
                string? seaName = BuiltInPictures.Names("Dave/sea.").FirstOrDefault();
                sea = seaName is not null && BuiltInPictures.Get(seaName) is { } picture ? c.CreateBitmap(picture) : null;
            }
            if (film.Count < 2 && (sea is null || sprites.Count == 0)) { failed = true; return; }
            back = Paint(c, PaintBack);
            front = Paint(c, PaintFront);
        }
        catch (Exception e)
        {
            Core.Log.Write("dave sea: " + e.Message);
            failed = true;
            return;
        }
        if (sprites.Count > 0) Stock();
    }

    ID2D1Bitmap1 Paint(Canvas c, Action<Canvas> paint)
    {
        var a = Area;
        var bitmap = c.CreateTargetBitmap((int)MathF.Ceiling(a.W), (int)MathF.Ceiling(a.H));
        c.DrawInto(bitmap, Matrix3x2.CreateTranslation(-a.X, -a.Y), () => paint(c));
        return bitmap;
    }

    /// <summary>
    /// Behind the fish: the tank's shadow, and the sea filling its water (the whole width of the
    /// illustration, as tall a band of it as the water asks for), bright just under the surface.
    /// </summary>
    void PaintBack(Canvas c)
    {
        c.SoftShadow((tank.X + tank.Right) / 2, tank.Bottom + 2 * u, tank.W * 0.52f, 4 * u, 0.4f);
        if (film.Count >= 2 || sea is null) return;   // the film fills the water itself
        var size = sea.PixelSize;
        float w = WaterRight - WaterLeft, h = WaterBottom - Surface, k = w / size.Width;   // screen pixels per picture pixel
        float bandTop = Math.Clamp(BandMiddle * size.Height - h / k / 2, 0, MathF.Max(0, size.Height - h / k));
        using var brush = c.Context.CreateBitmapBrush(sea, new BitmapBrushProperties1(ExtendMode.Clamp, ExtendMode.Clamp, InterpolationMode.HighQualityCubic));
        brush.Transform = Matrix3x2.CreateScale(k) * Matrix3x2.CreateTranslation(WaterLeft, Surface - bandTop * k);
        c.Context.FillRectangle(new RawRectF(WaterLeft, Surface, WaterRight, WaterBottom), brush);
        c.FillRoundRectShaded(WaterLeft, Surface, w, 3.5f * u, 0, Rgb(1, 1, 1, 0.3f), Rgb(1, 1, 1, 0));
    }

    /// <summary>
    /// In front of the fish: the glass's ends catching the light with the silicone seams inside them,
    /// the black frames round the rim and the base, the black lid with its lamp's LEDs and their glow on
    /// the water, and reflections on the front glass.
    /// </summary>
    void PaintFront(Canvas c) => TankLook.Front(c, tank, u);

    /// <summary>
    /// The fish: one of each kind about the sea (now and then two), and the little shoaling kinds (scads,
    /// fusiliers, cardinalfish, anthias) in small schools behind a leader. Sea horses keep upright and drift slowly.
    /// </summary>
    void Stock()
    {
        fish.Clear();
        string[] schooling = ["Scad", "Fusilier", "CardinalFish", "Anthias"];
        for (int i = 0; i < sprites.Count; i++)
        {
            string name = sprites[i].Name;
            bool upright = name.StartsWith("Seahorse", StringComparison.OrdinalIgnoreCase);
            if (schooling.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase)))
            {
                var leader = Add(i, false);
                for (int j = rng.Next(2, 4); j > 0; j--)
                {
                    var f = Add(i, false);
                    f.Leader = leader;
                    f.Offset = new Vector3(Between(-14, 14) * u, Between(-5, 5) * u, Between(-0.06f, 0.06f));
                    f.Pos = leader.Pos + f.Offset;
                }
            }
            else
            {
                Add(i, upright);
                if (!upright && rng.NextDouble() < 0.15) Add(i, false);
            }
        }
    }

    Swimmer Add(int sprite, bool upright)
    {
        var f = new Swimmer
        {
            Sprite = sprite, Upright = upright, Phase = Between(0, 6.3f),
            Pos = new Vector3(Between(Left, Right), Between(Top, Bottom), Between(0.05f, 0.95f)),
            Cruise = (upright ? 3 : Between(9, 16)) * u,
        };
        f.Goal = f.Pos;
        fish.Add(f);
        return f;
    }

    // ================= swimming =================

    /// <summary>
    /// A fish heads for a goal of its own, eases toward it and picks another when it gets there or
    /// tires of it; one goal in four lies far off in the blue, so now and then it swims away into the
    /// distance and back. In a school, the goal is its place beside the leader.
    /// </summary>
    void Swim(Swimmer f, float dt)
    {
        f.Startled = MathF.Max(0, f.Startled - dt);
        f.GoalTime -= dt;
        if (f.Leader is { } leader)
            f.Goal = leader.Pos + f.Offset;
        else if (f.GoalTime <= 0 || Vector3.Distance(Flat(f.Pos), Flat(f.Goal)) < 4 * u)
        {
            float z = rng.NextDouble() < 0.25 ? Between(0.8f, 1) : Between(0, 0.7f);
            // most of the Dock is covered by its icons: the fish keep mostly to the open water above them
            float y = rng.NextDouble() < 0.75 ? Between(Top, Top + (Bottom - Top) * 0.45f) : Between(Top, Bottom);
            f.Goal = f.Upright
                ? f.Pos + new Vector3(Between(-15, 15) * u, Between(-8, 8) * u, Between(-0.1f, 0.1f))
                : new Vector3(Between(Left, Right), y, z);
            f.Goal = new Vector3(Math.Clamp(f.Goal.X, Left, Right), Math.Clamp(f.Goal.Y, Top, Bottom), Math.Clamp(f.Goal.Z, 0, 1));
            f.GoalTime = Between(6, 14);
        }
        var to = f.Goal - f.Pos;
        // depth counts as far as it looks: a fish crosses the sea front to back in about as long as along it
        var toPx = new Vector3(to.X, to.Y, to.Z * (Right - Left) * 0.5f);
        float dist = toPx.Length(), speed = f.Cruise * (f.Startled > 0 ? 3 : 1) * (f.Leader is null ? 1 : 1.15f);
        var want = dist > 0.5f * u ? toPx / dist * MathF.Min(speed, dist * 1.5f) : Vector3.Zero;
        f.Vel += (want - f.Vel) * MathF.Min(1, dt * 1.6f);
        f.Pos += new Vector3(f.Vel.X, f.Vel.Y, f.Vel.Z / ((Right - Left) * 0.5f)) * dt;
        f.Pos = new Vector3(Math.Clamp(f.Pos.X, Left, Right), Math.Clamp(f.Pos.Y, Top, Bottom), Math.Clamp(f.Pos.Z, 0, 1));
        f.Phase += dt * (2 + f.Vel.Length() / u * 0.15f);
        // which way it faces: only turn when it's clearly swimming the other way (not while it heads into the distance)
        if (MathF.Abs(f.Vel.X) > 2 * u) f.Left = f.Vel.X < 0;
    }

    static Vector3 Flat(Vector3 p) => new(p.X, p.Y, p.Z * 400);

    // ================= drawing =================

    public void Draw(Canvas c)
    {
        if (failed || back is null || front is null) return;
        var a = Area;
        c.Image(back, a.X, a.Y, a.W, a.H);
        if (film.Count >= 2) DrawFilm(c);
        DrawFish(c);

        TankLook.Surface(c, tank, u, clock);
        c.Image(front, a.X, a.Y, a.W, a.H);
    }

    /// <summary>
    /// The film in the water: a band of it as tall as the water asks for, centred on Dave (the camera
    /// follows him), each moment a blend of the two frames it falls between so the motion flows. Its
    /// last frames dissolve slowly into its first ones, so it loops without a jump.
    /// </summary>
    void DrawFilm(Canvas c)
    {
        int n = film.Count;
        float dissolve = MathF.Min(Dissolve, n / 3f), loop = n - dissolve;
        float at = clock * FilmFps % loop;
        var size = film[0].PixelSize;
        float w = WaterRight - WaterLeft, h = WaterBottom - Surface;
        float bandH = MathF.Min(size.Height, size.Width * h / w), bandTop = Math.Clamp(FilmMiddle * size.Height - bandH / 2, 0, size.Height - bandH);
        var source = new RawRectF(0, bandTop, size.Width, bandTop + bandH);
        var dest = new RawRectF(WaterLeft, Surface, WaterRight, WaterBottom);
        Frame(at, 1);
        if (at < dissolve) Frame(at + loop, 1 - at / dissolve);   // the end of the film, fading into its start

        void Frame(float position, float opacity)
        {
            int i = Math.Min((int)position, n - 1);
            float t = position - i;
            c.Context.DrawBitmap(film[i], dest, opacity * c.Opacity, InterpolationMode.HighQualityCubic, source, null);
            if (t > 0.01f && i + 1 < n) c.Context.DrawBitmap(film[i + 1], dest, opacity * t * c.Opacity, InterpolationMode.HighQualityCubic, source, null);
        }
    }

    /// <summary>Where a fish is drawn now: its picture's size at its depth, on whole pixels.</summary>
    Box FishRect(Swimmer f)
    {
        var size = sprites[f.Sprite].Bitmap.PixelSize;
        float scale = PixelSize * Scale(f.Pos.Z);
        float w = size.Width * scale, h = size.Height * scale;
        var p = Project(f.Pos) + new Vector2(0, MathF.Sin(f.Phase) * 0.5f * u * Scale(f.Pos.Z));
        return new Box(MathF.Round(p.X - w / 2), MathF.Round(p.Y - h / 2), w, h);
    }

    /// <summary>The fish, farthest first.</summary>
    void DrawFish(Canvas c)
    {
        var dc = c.Context;
        var saved = dc.Transform;
        dc.PushAxisAlignedClip(new RawRectF(WaterLeft, Surface, WaterRight, WaterBottom), AntialiasMode.Aliased);
        try
        {
            foreach (var f in fish.OrderByDescending(f => f.Pos.Z))
            {
                var bitmap = sprites[f.Sprite].Bitmap;
                var r = FishRect(f);   // whole pixels, so the pixel art doesn't shimmer as it moves
                float fade = 1 - 0.7f * MathF.Pow(f.Pos.Z, 1.3f);   // farther fish sink into the blue
                if (f.Left) dc.Transform = Matrix3x2.CreateScale(-1, 1, new Vector2(r.X + r.W / 2, 0)) * saved;
                dc.DrawBitmap(bitmap, new RawRectF(r.X, r.Y, r.Right, r.Bottom), fade * c.Opacity, InterpolationMode.NearestNeighbor, null, null);
                dc.Transform = saved;
            }
        }
        finally
        {
            dc.Transform = saved;
            dc.PopAxisAlignedClip();
        }
    }

    public void Dispose()
    {
        back?.Dispose(); back = null;
        front?.Dispose(); front = null;
        sea?.Dispose(); sea = null;
        foreach (var (_, bitmap) in sprites) bitmap.Dispose();
        sprites.Clear();
        foreach (var frame in film) frame.Dispose();
        film.Clear();
    }
}
