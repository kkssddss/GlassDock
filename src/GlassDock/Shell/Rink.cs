using System.Numerics;
using GlassDock.Graphics;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace GlassDock.Shell;

/// <summary>
/// The Dock's ice: a thin sheet of ice under the icons (where the line would be) and/or a band of
/// it round the Dock, with a dusting of snow and a small heap at each end, and the animals that
/// live on it: the penguin king with his gold crown, the little blue penguin, the little white
/// yeti (a ball of fur with two black eyes) and the big yeti. One of them, or all. The ice is the
/// Dock's own clear glass (the same clarity and reflections), tinted blue: see-through, its edges
/// catching the light, the animals mirrored faintly in its top. Still: no effects, only the animals move.
///
/// They waddle about and now and then slip: a fright first (a jolt, eyes popping, the face
/// pulled out of shape), then a moment frozen stiff as a slanted right trapezoid, then curled
/// into a ball that rolls fast over the ice and bounces off the snow until it stops. A ball that
/// slides into someone knocks them into slipping too. Then they get up a little dizzy.
///
/// The penguins and the little yeti are pictures (<see cref="SpriteSet"/>) when they
/// were built in, and drawn by code otherwise: the hit picture is the fright, warped into the slant
/// and rolled as it is (the user wants the animal's own shape kept), touching
/// the ice all the way round.
///
/// Light on the machine: what's painted over the ice is painted once (when the Dock's size
/// changes); the ice and the animals have their own small window over the Dock
/// (<see cref="Parts.IceScene"/>, with the ice), redrawn only as often as the animals need: every frame
/// the screen shows while one slips or rolls, every other one (72 a second at 144 Hz) while they walk or dance,
/// 30 times a second while they all rest. One unit is u pixels (1.8 at 100%).
/// </summary>
public sealed class Rink : IDisposable
{
    /// <summary>Everyone, in the order they stand on the ice from left to right.</summary>
    static readonly string[] Everyone = ["king", "penguin", "yeti", "bigyeti"];

    IcePicture? ring, slab, home;
    readonly List<Critter> critters = [];
    string cast = "";
    float sinceFrame, frameTime = float.MaxValue;
    float u = 1, animalUnit = 1;
    bool animals;

    /// <summary>Draw the ice; off, the animals still walk (on the Dock's slab or its line).</summary>
    public bool Ice { get; set; } = true;

    static Color4 Hex(int rgb) => new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);

    /// <summary>
    /// Advances the ice and the animals. <paramref name="ringBox"/>: the band of ice round the Dock,
    /// or null; <paramref name="slabLine"/>: a rink under the icons (x0, x1, y), or null. The ice is
    /// painted once, when the Dock's size changes: returns true when the Dock must draw it anew.
    /// Whether the animals want a new frame is <see cref="AnimalsMoved"/>.
    /// </summary>
    public bool Tick(float dt, Canvas canvas, float s, Box? ringBox, float ringRadius, (float x0, float x1, float y)? slabLine, string kind, string action, float size = 1)
    {
        u = s * 1.8f;
        animalUnit = u * Math.Clamp(size, 0.3f, 2);   // the animals: as big as the user wants them
        ring = Keep(ring, ringBox is { } rb ? $"ring {rb.X:0},{rb.Y:0},{rb.W:0},{rb.H:0},{ringRadius:0},{u:0.00}" : null,
            () => IcePicture.ForRing(ringBox!.Value, ringRadius, u));
        slab = Keep(slab, slabLine is { } l ? $"slab {l.x0:0},{l.x1:0},{l.y:0},{u:0.00}" : null,
            () => IcePicture.ForSlab(slabLine!.Value.x0, slabLine.Value.x1, slabLine.Value.y, u, u / 1.8f));
        IceChanged = Ice && ((ring?.Render(canvas) ?? false) | (slab?.Render(canvas) ?? false));

        // The animals live on the slab when there is one (below the icons), else on the ring's top edge.
        home = slab ?? ring;
        animals = home is not null && kind != "none";
        float frame = float.MaxValue;
        if (animals && home is not null)
        {
            Cast(kind);
            foreach (var a in critters)
            {
                a.SetAction(action);
                a.SetTrack(home.WalkFrom, home.WalkTo, home.Ground, animalUnit);
                a.Tick(dt);
                frame = MathF.Min(frame, a.FrameTime);
            }
            Bump();
            foreach (var a in critters) a.Prepare(canvas);
        }

        // Only as often as they need: every frame while one slips or rolls, every other while they walk, 30 a second at rest.
        frameTime = frame;
        sinceFrame += dt;
        AnimalsMoved = animals && sinceFrame >= frameTime;
        if (AnimalsMoved) sinceFrame = 0;
        return IceChanged;
    }

    /// <summary>What's painted over the ice was just painted anew (see <see cref="Tick"/>).</summary>
    public bool IceChanged { get; private set; }

    /// <summary>There's ice, or someone on the Dock's line: the scene's window shows.</summary>
    public bool HasScene => (Ice && (slab ?? ring) is not null) || HasAnimals;

    /// <summary>The scene's window: the ice (with its glass's shadow) and the strip the animals live on.</summary>
    public Box SceneBounds
    {
        get
        {
            var ice = Ice ? (slab ?? ring)?.Area : null;
            if (!HasAnimals) return ice ?? new Box(0, 0, 1, 1);
            var a = AnimalsBounds;
            if (ice is not { } i) return a;
            float x = MathF.Min(a.X, i.X), y = MathF.Min(a.Y, i.Y);
            return new Box(x, y, MathF.Max(a.Right, i.Right) - x, MathF.Max(a.Bottom, i.Bottom) - y);
        }
    }

    /// <summary>Where the scene draws, for its window's region: the ice and each animal where it is now.</summary>
    public IEnumerable<Box> SceneAreas => IceCovered.Concat(AnimalAreas);

    /// <summary>The ice's glass, for the scene's window.</summary>
    public void CollectGlass(List<GlassShape> shapes)
    {
        if (!Ice) return;
        foreach (var p in new[] { slab, ring })
            if (p is not null)
                foreach (var g in p.Glass) shapes.Add(GlassShape.Create(g.X, g.Y, g.W, g.H, p.GlassRadius, IceGlass(u)));
    }

    /// <summary>The scene: what's painted over the ice's glass, then the animals.</summary>
    public void DrawScene(Canvas c)
    {
        DrawIce(c);
        DrawAnimals(c);
        // the pictures' snow is in front of the animals: their feet sink into it, and a ball rolling over it goes behind its lip
        if (Ice && slab is { Snowy: true, Picture: { } ground } s) c.Image(ground, s.Area.X, s.Area.Y, s.Area.W, s.Area.H);
    }

    /// <summary>The animals want a new frame (see <see cref="Tick"/>).</summary>
    public bool AnimalsMoved { get; private set; }

    /// <summary>Someone is slipping, rolling or getting up.</summary>
    public bool Tumbling => animals && critters.Any(a => a.Tumbling);

    /// <summary>Seconds until the scene wants its next frame, for the animals or the light (the host waits no longer than that between rounds).</summary>
    public float NextFrameIn => frameTime == float.MaxValue ? float.MaxValue : MathF.Max(0, frameTime - sinceFrame);

    /// <summary>Someone lives on the ice (or on the Dock's line).</summary>
    public bool HasAnimals => animals && critters.Count > 0;

    /// <summary>The animals' own window: the strip they live on, with room above for the tallest to jump in fright.</summary>
    public Box AnimalsBounds
    {
        get
        {
            if (home is null || critters.Count == 0) return new Box(0, 0, 1, 1);
            float half = critters.Max(c => c.HalfWidth), tall = critters.Max(c => c.Height);
            float left = home.WalkFrom - (half + 12) * animalUnit, right = home.WalkTo + (half + 12) * animalUnit;
            return new Box(left, home.Ground - (tall * 1.35f + 16) * animalUnit, right - left, (tall * 1.35f + 24) * animalUnit);
        }
    }

    static IcePicture? Keep(IcePicture? current, string? key, Func<IcePicture> make)
    {
        if (key is null) { current?.Dispose(); return null; }
        if (current?.Key == key) return current;
        current?.Dispose();
        var next = make();
        next.Key = key;
        return next;
    }

    /// <summary>Who lives on the ice: one kind, or everyone ("all", and anything no longer drawn, like the sheep).</summary>
    void Cast(string kind)
    {
        string want = Array.IndexOf(Everyone, kind) >= 0 ? kind : "all";
        if (want == cast) return;
        cast = want;
        foreach (var a in critters) a.Dispose();
        critters.Clear();
        string[] kinds = want == "all" ? Everyone : [want];
        for (int i = 0; i < kinds.Length; i++)
            critters.Add(new Critter(kinds[i], i, (i + 0.5f) / kinds.Length, i % 2 == 0 ? 1 : -1));
    }

    /// <summary>The ground goes from under them (the Dock falling off the screen): whoever is on their feet gets a fright, and slips as usual.</summary>
    public void Fright()
    {
        foreach (var a in critters) a.Fright();
    }

    /// <summary>A ball sliding into someone on their feet knocks them into slipping too, and loses some speed.</summary>
    void Bump()
    {
        foreach (var a in critters)
        {
            if (!a.Sliding) continue;
            foreach (var b in critters)
            {
                if (b == a || !b.Standing) continue;
                float gap = b.X - a.X;
                if (MathF.Abs(gap) < (a.BallRadius + b.HalfWidth * 0.6f) * animalUnit && MathF.Sign(gap) == MathF.Sign(a.Speed))
                {
                    b.Knock(a.Speed);
                    a.Speed *= 0.6f;
                }
            }
        }
    }

    /// <summary>
    /// Where the ice draws, for the Dock window's region. The region both clips drawing and takes
    /// clicks, so it hugs what is drawn: the band of ice (not the air inside the ring) and the rink.
    /// </summary>
    public IEnumerable<Box> IceCovered
    {
        get
        {
            if (Ice && ring is { } r)
            {
                var a = r.Area;
                float band = MathF.Min(r.Band, MathF.Min(a.W, a.H) / 2);
                yield return new Box(a.X, a.Y, a.W, band);
                yield return new Box(a.X, a.Bottom - band, a.W, band);
                yield return new Box(a.X, a.Y, band, a.H);
                yield return new Box(a.Right - band, a.Y, band, a.H);
            }
            if (Ice && slab is { } s) yield return s.Area;
        }
    }

    /// <summary>Where each animal is drawn now, for the animals' window region.</summary>
    public IEnumerable<Box> AnimalAreas => HasAnimals ? critters.Select(c => c.Area) : [];

    /// <summary>What's painted over the ice's glass.</summary>
    void DrawIce(Canvas c)
    {
        if (!Ice) return;
        foreach (var p in new[] { slab, ring })
            if (p is { Snowy: false, Picture: { } bitmap }) c.Image(bitmap, p.Area.X, p.Area.Y, p.Area.W, p.Area.H);
    }

    /// <summary>The animals (in the scene's window over the icons, so they're never hidden), mirrored faintly in the ice's frosted top.</summary>
    void DrawAnimals(Canvas c)
    {
        if (!HasAnimals) return;
        if (Ice && slab is { Picture: not null } s && s.Face.W > 0)
        {
            var saved = c.Context.Transform;
            float opacity = c.Opacity;
            var face = s.Face;
            c.Context.PushAxisAlignedClip(new RawRectF(face.X, face.Y, face.Right, face.Bottom), AntialiasMode.PerPrimitive);
            c.Context.Transform = Matrix3x2.CreateScale(1, -0.5f, new Vector2(0, s.Ground)) * saved;
            c.Opacity = opacity * 0.22f;
            try { foreach (var a in critters) a.Draw(c, reflection: true); }
            finally
            {
                c.Opacity = opacity;
                c.Context.Transform = saved;
                c.Context.PopAxisAlignedClip();
            }
        }
        // The balls on top: they slide past (and into) the others.
        foreach (var a in critters) if (!a.Sliding) a.Draw(c, reflection: false);
        foreach (var a in critters) if (a.Sliding) a.Draw(c, reflection: false);
    }

    public void Dispose()
    {
        ring?.Dispose();
        slab?.Dispose();
        foreach (var a in critters) a.Dispose();
    }

    // ================= the ice =================

    static readonly Color4 Snow = new(0.96f, 0.98f, 1f, 1), SnowShade = new(0.8f, 0.86f, 0.93f, 1);

    /// <summary>
    /// The ice is glass (see <see cref="CollectGlass"/>): the Dock's own (its clarity and reflections
    /// follow the same settings), clearer and tinted blue.
    /// </summary>
    static GlassStyle IceGlass(float u) => GlassStyle.Clear(u / 1.8f) with
    {
        Frost = 0.12f * (1 - GlassStyle.Clarity) + 0.04f,
        Tint = new Vector4(0.45f, 0.72f, 0.95f, 0.2f),
        ShadowOpacity = 0.14f,
        ShadowSize = 6 * u,
    };

    sealed class IcePicture : IDisposable
    {
        public string Key = "";
        public Box Area;                     // where the picture (and the glass's shadow) goes, in Dock coordinates
        public float Band;                   // a ring's ice: how far in from the edges of Area it reaches
        public float WalkFrom, WalkTo, Ground;
        public Box Face;                     // the frosted top in front of the animals, where they're mirrored
        /// <summary>The ice's glass: the slab, or the band's four sides.</summary>
        public Box[] Glass = [];
        public float GlassRadius;
        Box ringBox;
        float radius, x0, x1, y, u;
        float pixel;     // the pictures' ground: screen pixels per picture pixel (the animals' own scale)
        bool snowy;      // the slab is the pictures' snowy ground, not glass

        /// <summary>The slab is the pictures' snowy ground (drawn in front of the animals, see <see cref="DrawScene"/>).</summary>
        public bool Snowy => snowy;
        bool isRing;
        bool failed;

        /// <summary>What's painted over the glass, once it is painted.</summary>
        public ID2D1Bitmap1? Picture { get; private set; }

        /// <summary>Half the width of the heaps of snow at the ends.</summary>
        static float Heap(float u) => 4.5f * u;

        // The slab is a thin sheet of ice: its top runs from SlabBack u behind the line the animals stand
        // on to SlabFront u in front of it, and its cut edge from there down to SlabBottom u.
        const float SlabBack = 2.2f, SlabFront = 2.2f, SlabBottom = 5.4f;

        public static IcePicture ForRing(Box b, float r, float u)
        {
            float left = b.X + r + Heap(u) + 1 * u, right = b.Right - r - Heap(u) - 1 * u, t = 2.5f * u;
            return new IcePicture
            {
                isRing = true, ringBox = b, radius = r, u = u,
                Area = b.Inflate(12 * u),
                // The band reaches 2.5 u either side of the track, its shadow some 8 u more, the heaps
                // rise about 7 u over its top, and its rounded corners dip in by about 0.3 r.
                Band = 12 * u + 2.5f * u + 0.3f * r,
                Glass = [new Box(b.X, b.Y - t, b.W, 2 * t), new Box(b.X, b.Bottom - t, b.W, 2 * t), new Box(b.X - t, b.Y + t, 2 * t, b.H - 2 * t), new Box(b.Right - t, b.Y + t, 2 * t, b.H - 2 * t)],
                GlassRadius = t,
                WalkFrom = left + Heap(u) + 3 * u,
                WalkTo = right - Heap(u) - 3 * u,
                Ground = b.Y - 1.6f * u,
                x0 = left, x1 = right, y = b.Y - 1.8f * u,
            };
        }

        // The pictures' snowy ground (snow-capped rock), when
        // built in: its left end (the right one is it mirrored) and a stretch that repeats seamlessly.
        static Pixels? GroundLeft => BuiltInPictures.Get("Sprites/ground/left.png");
        static Pixels? GroundMiddle => BuiltInPictures.Get("Sprites/ground/middle.png");
        /// <summary>
        /// How far below the top of the ground's pictures the animals stand (picture pixels): a few pixels
        /// under the snow's surface (about row 5), so their feet sink into it as in the game.
        /// </summary>
        const float SnowLine = 9;

        public static IcePicture ForSlab(float x0, float x1, float y, float u, float pixel)
        {
            if (GroundMiddle is { } middle && GroundLeft is not null)
            {
                // the pictures' snow on a thin sheet of liquid glass: the animals walk on the snow,
                // and under it the glass, clear like the Dock's, shows a sliver below the snow
                float top = y - SnowLine * pixel, h = middle.Height * pixel;
                var glass = new Box(x0, y - 1.5f * u, x1 - x0, top + h - (y - 1.5f * u) + 4 * u);
                return new IcePicture
                {
                    snowy = true, u = u, x0 = x0, x1 = x1, y = y, pixel = pixel,
                    Area = new Box(x0 - 8 * u, top - 2 * u, x1 - x0 + 16 * u, glass.Bottom - top + 12 * u),
                    Glass = [glass],
                    GlassRadius = MathF.Min(4 * u, glass.H / 2),
                    Face = new Box(x0, y, 0, 0),
                    WalkFrom = x0 + 10 * u,
                    WalkTo = x1 - 10 * u,
                    Ground = y,
                };
            }
            return new IcePicture
            {
                u = u, x0 = x0, x1 = x1, y = y,
                Area = new Box(x0 - 9 * u, y - 10 * u, x1 - x0 + 18 * u, 22 * u),
                Glass = [new Box(x0, y - SlabBack * u, x1 - x0, (SlabBack + SlabBottom) * u)],
                GlassRadius = 3.4f * u,
                Face = new Box(x0 + 1 * u, y + 0.2f * u, x1 - x0 - 2 * u, (SlabFront - 0.2f) * u),
                WalkFrom = x0 + 2 * Heap(u) + 4 * u,
                WalkTo = x1 - 2 * Heap(u) - 4 * u,
                Ground = y,
            };
        }

        /// <summary>Paints what goes over the glass, once (true when it just did).</summary>
        public bool Render(Canvas c)
        {
            if (Picture is not null || failed) return false;
            ID2D1Bitmap1? bitmap = null;
            try
            {
                bitmap = c.CreateTargetBitmap((int)MathF.Ceiling(Area.W), (int)MathF.Ceiling(Area.H));
                c.DrawInto(bitmap, Matrix3x2.CreateTranslation(-Area.X, -Area.Y), () => { if (isRing) PaintRing(c); else PaintSlab(c); });
                Picture = bitmap;
                return true;
            }
            catch (Exception e)
            {
                Core.Log.Write("ice: " + e.Message);
                bitmap?.Dispose();
                failed = true;
                return false;
            }
        }

        static float Between(Random rng, float a, float b) => a + (float)rng.NextDouble() * (b - a);

        /// <summary>
        /// Over the slab's glass: only a fine light line where its top meets its front edge, a dusting of
        /// snow along the back of the top and a small heap at each end (the glass is the ice).
        /// </summary>
        void PaintSlab(Canvas c)
        {
            if (snowy) { PaintGround(c); return; }
            var rng = new Random(5);
            float w = x1 - x0, top = y - SlabBack * u, edge = y + SlabFront * u;
            c.Line(new Vector2(x0 + 3 * u, edge), new Vector2(x1 - 3 * u, edge), new Color4(1, 1, 1, 0.35f), 0.22f * u);
            SnowOnTop(c, rng, w, top);
        }

        /// <summary>The pictures' snowy ground, as big as the animals: its left end, the stretch repeating along, and the left end mirrored at the right.</summary>
        void PaintGround(Canvas c)
        {
            using var left = c.CreateBitmap(GroundLeft!);
            using var middle = c.CreateBitmap(GroundMiddle!);
            float top = y - SnowLine * pixel, lw = left.PixelSize.Width * pixel, h = middle.PixelSize.Height * pixel;
            var dc = c.Context;
            var saved = dc.Transform;
            using (var brush = dc.CreateBitmapBrush(middle, new BitmapBrushProperties1(ExtendMode.Wrap, ExtendMode.Clamp, InterpolationMode.HighQualityCubic)))
            {
                // the stretch runs under the ends too: their inner edges fade into it, so there's no seam
                brush.Transform = Matrix3x2.CreateScale(pixel) * Matrix3x2.CreateTranslation(x0 + lw, top);
                dc.FillRectangle(new RawRectF(x0 + lw * 0.5f, top, x1 - lw * 0.5f, top + h), brush);
            }
            dc.DrawBitmap(left, new RawRectF(x0, top, x0 + lw, top + h), 1, InterpolationMode.HighQualityCubic, null, null);
            dc.Transform = Matrix3x2.CreateScale(-1, 1, new Vector2(x1 - lw / 2, 0)) * saved;
            dc.DrawBitmap(left, new RawRectF(x1 - lw, top, x1, top + h), 1, InterpolationMode.HighQualityCubic, null, null);
            dc.Transform = saved;
        }

        /// <summary>A dusting of snow along the back of the slab's top, and a small heap at each end.</summary>
        void SnowOnTop(Canvas c, Random rng, float w, float top)
        {
            for (float sx = x0 + 1 * u; sx < x1 - 1 * u; sx += Between(rng, 1.0f, 1.8f) * u)
            {
                if (rng.NextDouble() < 0.35) { sx += Between(rng, 3, 10) * u; continue; }
                float sy = top + Between(rng, -0.1f, 0.4f) * u;
                c.FillEllipse(sx, sy, Between(rng, 0.8f, 1.8f) * u, Between(rng, 0.35f, 0.7f) * u, new Color4(0.98f, 0.99f, 1, Between(rng, 0.7f, 0.95f)));
            }
            SnowHeap(c, x0 + Heap(u) + 1 * u, y, Heap(u), u, rng);
            SnowHeap(c, x1 - Heap(u) - 1 * u, y, Heap(u), u, rng);
        }

        /// <summary>Over the band's glass: a dusting of snow along its top side and a heap at each end of it.</summary>
        void PaintRing(Canvas c)
        {
            var b = ringBox;
            var rng = new Random(5);
            for (float sx = b.X + radius; sx < b.Right - radius; sx += Between(rng, 1.2f, 2.2f) * u)
            {
                if (rng.NextDouble() < 0.35) { sx += Between(rng, 3, 10) * u; continue; }
                c.FillEllipse(sx, b.Y - 2.5f * u + Between(rng, -0.1f, 0.4f) * u, Between(rng, 0.8f, 1.8f) * u, Between(rng, 0.35f, 0.7f) * u, new Color4(0.98f, 0.99f, 1, Between(rng, 0.7f, 0.95f)));
            }
            SnowHeap(c, x0, y, Heap(u), u, rng);
            SnowHeap(c, x1, y, Heap(u), u, rng);
        }

        public void Dispose()
        {
            Picture?.Dispose(); Picture = null;
        }
    }

    /// <summary>A heap of snow, its bottom middle at (cx, baseY): matte lumps lit from the top left, blue in their shade, grainy.</summary>
    static void SnowHeap(Canvas c, float cx, float baseY, float half, float u, Random rng)
    {
        c.SoftShadow(cx + 0.6f * u, baseY + 0.6f * u, half * 1.15f, 1.5f * u, 0.22f);
        c.FillRoundRect(cx - half, baseY - 1.6f * u, 2 * half, 2.2f * u, 1.1f * u, SnowShade);
        c.FillBall(cx - half * 0.38f, baseY - 1.9f * u, half * 0.7f, 2.4f * u, Snow, 0.4f);
        c.FillBall(cx + half * 0.36f, baseY - 1.7f * u, half * 0.66f, 2.2f * u, Snow, 0.4f);
        c.FillBall(cx - half * 0.05f, baseY - 3.2f * u, half * 0.55f, 2.7f * u, Snow, 0.45f);
        for (int i = 0; i < 18; i++)
        {
            float gx = cx + (float)(rng.NextDouble() * 2 - 1) * half * 0.8f, gy = baseY - (float)rng.NextDouble() * 4.2f * u;
            c.FillCircle(gx, gy, (0.12f + 0.2f * (float)rng.NextDouble()) * u, rng.NextDouble() < 0.6 ? new Color4(1, 1, 1, 0.9f) : new Color4(0.72f, 0.8f, 0.9f, 0.6f));
        }
    }

    // ================= the animals =================

    /// <summary>How a body is held: feet or legs apart (-1..1), flippers, arms or legs up (0..1), fright (0 calm, 1 eyes popping), eyes shut.</summary>
    readonly record struct Pose(float Stride, float Flap, float Fright, bool Blink);

    /// <summary>A kind's size and gait: half its width and its height (units), its ball's radius, walking speed (units a second) and step time.</summary>
    sealed record Look(float Half, float Height, float Ball, float Speed, float StepTime);

    static Look LookOf(string kind) => kind switch
    {
        "king" => new(9, 22, 8.4f, 9, 0.27f),
        "penguin" => new(6.5f, 13.5f, 6.4f, 13, 0.19f),
        "bigyeti" => new(13, 30, 12, 8, 0.3f),
        _ => new(8, 14.5f, 7, 10, 0.3f),   // the little yeti
    };

    /// <summary>
    /// One animal on the ice. It walks to the snow, rests, turns round, and now and then slips
    /// (see <see cref="Rink"/>); "roll" has it curl up and slide about, "dance" dances on the spot.
    /// "pose-…" holds one moment still, for pictures taken offscreen.
    /// </summary>
    sealed class Critter : IDisposable
    {
        public readonly string Kind;
        readonly Look look;
        readonly Random rng;
        readonly int order;
        readonly float place;
        string action = "";
        enum State { Walk, Rest, Startle, Stiff, Curl, Slide, Uncurl, Dizzy, Dance }
        State state;
        float stateTime, stateLength, life;
        float x, facing, roll, stepClock, beatClock;
        float rolled, rollLength;   // how far round it has rolled this slide, and how far it rolls before it may stop
        int step, beat;
        float from, to, ground, u = 1;
        bool placed;
        ID2D1Bitmap1? stiff;      // the frozen fright, drawn once (see Prepare)
        float stiffU;
        readonly float[]? rollLift;   // the frightened body's lowest point below its middle, turn by turn (see RollShape)
        readonly Vector2 rollCenter;  // the middle it turns round, in picture pixels
        readonly float rollRadius;    // how far it goes along for each turn of one radian (units): its average lift
        readonly SpriteSet? sprites;   // the pictures, when built in
        float animClock;

        /// <summary>Units per picture pixel: at 100% size, one screen pixel per picture pixel at 100% scale (the size setting scales the unit).</summary>
        const float PicturePixel = 1 / 1.8f;

        const float StartleTime = 0.5f, StiffTime = 0.8f, Morph = 0.2f;

        /// <summary>Sliding speed along the ice, in units a second (+ = right).</summary>
        public float Speed;
        public float Height => look.Height;

        /// <summary>How long one frame of it may stay on screen: short while it slides or startles, longer at rest.</summary>
        public float FrameTime => state switch
        {
            // Every frame the screen shows while it slips and rolls: an animal rolling 200-300 pixels a second, drawn
            // 30 times a second, jumped 7-10 pixels at a time (the user: too few frames in the roll).
            State.Startle or State.Stiff or State.Curl or State.Slide or State.Uncurl => 0,
            // Walking at 20 a second looked choppy (the user asked for three times as many); every frame (144 a second here) cost
            // GlassDock about twice the CPU, so the user picked 72: every other frame of a 144 Hz screen,
            // every frame of a 60 Hz one (see EveryOtherFrame). Pictures keep their own pace (a walk's
            // picture changes every 0.12-0.17 s); where it is and how it leans move each time it's drawn.
            State.Walk or State.Dizzy or State.Dance => EveryOtherFrame,
            _ => 1 / 30f,   // resting: breathing pictures (every 0.18 s) and blinks, shown within a thirtieth of a second
        };

        /// <summary>
        /// A walk's frame time: the host waits for the screen's frames while an animal walks (see its loop), so this many
        /// seconds since the last picture means every second frame at 120-165 Hz (72 a second at 144), every third at
        /// 240 Hz, every frame at 60 Hz; it sits between one and two frames of a 144 Hz screen (6.9 and 13.9 ms) so the
        /// screen's small wobbles never tip it.
        /// </summary>
        public const float EveryOtherFrame = 0.0115f;

        /// <summary>Slipping, rolling or getting up: the moments the frame log times (see the host's TimeAnimalFrames).</summary>
        public bool Tumbling => state is State.Startle or State.Stiff or State.Curl or State.Slide or State.Uncurl;
        public float X => x;
        public float BallRadius => look.Ball;
        public float HalfWidth => look.Half;
        public bool Sliding => state == State.Slide;
        /// <summary>On its feet: a sliding ball knocks it over.</summary>
        public bool Standing => state is State.Walk or State.Rest or State.Dizzy or State.Dance;

        public Critter(string kind, int order, float place, float facing)
        {
            Kind = kind;
            sprites = kind is "king" or "penguin" or "yeti" or "bigyeti" ? SpriteSet.For(kind) : null;
            look = sprites is null ? LookOf(kind) : SpriteLook(sprites, LookOf(kind));
            if (sprites is not null) (rollLift, rollCenter, rollRadius) = RollShape(sprites["hit1"][0]);
            rng = new Random(3 + order * 17);
            this.order = order;
            this.place = place;
            this.facing = facing;
            life = 0.5f + order * 1.3f;   // they don't all blink together
        }

        public void SetAction(string a)
        {
            if (a == action) return;
            action = a;
            if (a.StartsWith("pose-", StringComparison.Ordinal)) { Hold(a[5..]); return; }
            Enter(a == "dance" ? State.Dance : State.Walk, 0);
        }

        /// <summary>One moment held still: "startle", "stiff", "ball", "dizzy", "walk", or "mix" (each animal a different one).</summary>
        void Hold(string what)
        {
            State[] mix = [State.Walk, State.Startle, State.Stiff, State.Slide, State.Dizzy];
            var s = what switch
            {
                "startle" => State.Startle, "stiff" => State.Stiff, "ball" => State.Slide, "dizzy" => State.Dizzy, "walk" => State.Walk,
                _ => mix[order % mix.Length],
            };
            Enter(s, 0);
            stateTime = s switch { State.Startle => 0.22f, State.Stiff => 0.4f, State.Dizzy => 0.5f, _ => 0.1f };
            roll = 0.6f;
        }

        /// <summary>The size of an animal drawn from its pictures: as wide as it stands or walks, as tall as it stands, its ball as big as its hit picture.</summary>
        static Look SpriteLook(SpriteSet s, Look drawn)
        {
            var stand = s["stand"][0];
            var hit = s["hit1"][0];
            float width = MathF.Max(stand.Width, s["move"].Max(f => f.Width));
            return drawn with
            {
                Half = width * PicturePixel / 2,
                Height = stand.Height * PicturePixel,
                Ball = MathF.Max(hit.Width, hit.Height) * PicturePixel / 2 * 0.9f,
            };
        }

        /// <summary>The frame of <paramref name="animation"/> showing now (<paramref name="seconds"/> each), or null for an animal drawn by code.</summary>
        SpriteSet.Frame? Picture(string animation, float seconds)
        {
            if (sprites is null) return null;
            var frames = sprites[animation];
            return frames[(int)(animClock / seconds) % frames.Count];
        }

        /// <summary>
        /// Where it may be drawn this frame in any pose, with room for the window region trailing it by a frame or two; a
        /// rolling ball gets as much again as it covers in 80 ms each way (the region follows at most 20 times a second).
        /// </summary>
        public Box Area
        {
            get
            {
                float reach = state == State.Slide ? MathF.Abs(Speed) * u * 0.08f : 0;
                return new(x - (look.Half + 10) * u - reach, ground - (look.Height * 1.35f + 14) * u, (2 * look.Half + 20) * u + 2 * reach, (look.Height * 1.35f + 20) * u);
            }
        }

        public void SetTrack(float x0, float x1, float y, float unit)
        {
            if (unit != u) { stiff?.Dispose(); stiff = null; }
            u = unit;
            from = MathF.Min(x0, x1);
            to = MathF.Max(x0, x1);
            ground = y;
            x = placed ? Math.Clamp(x, from, to) : from + (to - from) * place;
            placed = true;
        }

        void Enter(State s, float length)
        {
            state = s;
            stateTime = 0;
            stateLength = length;
            if (s == State.Dance) { beat = 0; beatClock = 0; }
        }

        float Rand(float a, float b) => a + (float)rng.NextDouble() * (b - a);
        bool Chance(float perSecond, float dt) => rng.NextDouble() < perSecond * dt;

        /// <summary>Its feet shoot out: the fright, the stiff moment, the slide.</summary>
        void Slip(float speed)
        {
            Speed = speed;
            Enter(State.Startle, 0);
        }

        /// <summary>The ground dropped away under it: a fright on the spot, then the stiff moment and the slide (not while it holds a pose).</summary>
        public void Fright()
        {
            if (Standing && !action.StartsWith("pose-", StringComparison.Ordinal)) Slip(0);
        }

        /// <summary>Hit by a ball sliding at <paramref name="speed"/>: off it goes the same way.</summary>
        public void Knock(float speed) => Slip(MathF.Sign(speed) * MathF.Max(22, MathF.Abs(speed) * 0.5f));

        /// <summary>Moves along the ice at <see cref="Speed"/>, slowing by <paramref name="friction"/> (units/s²); a ball bounces off the snow, anything else just stops there.</summary>
        void Glide(float dt, float friction, bool bounce)
        {
            x += Speed * u * dt;
            float slow = friction * dt;
            Speed = MathF.Abs(Speed) <= slow ? 0 : Speed - MathF.Sign(Speed) * slow;
            if (x > to || x < from)
            {
                x = Math.Clamp(x, from, to);
                Speed = bounce ? -Speed * 0.75f : 0;
            }
        }

        public void Tick(float dt)
        {
            if (action.StartsWith("pose-", StringComparison.Ordinal)) return;
            stateTime += dt;
            life += dt;
            animClock += dt;
            switch (state)
            {
                case State.Walk:
                    x += facing * look.Speed * u * dt;
                    stepClock += dt;
                    if (stepClock >= look.StepTime) { stepClock -= look.StepTime; step++; }
                    if (x >= to || x <= from)
                    {
                        x = Math.Clamp(x, from, to);
                        facing = -facing;
                        Enter(State.Rest, Rand(1, 2.2f));
                    }
                    else if (Chance(0.05f, dt)) Enter(State.Rest, Rand(1.2f, 2.6f));
                    else if (action is "mix" or "walk" && Chance(action == "mix" ? 0.08f : 0.06f, dt)) Slip(facing * (look.Speed + Rand(10, 18)));
                    else if (action is "mix" or "roll" && Chance(action == "roll" ? 0.35f : 0.02f, dt)) { Speed = facing * Rand(100, 140); Enter(State.Curl, 0); }
                    else if (action == "mix" && Chance(0.02f, dt)) Enter(State.Dance, Rand(4, 7));
                    break;
                case State.Rest:
                    if (stateTime >= stateLength) Enter(action == "dance" ? State.Dance : State.Walk, 0);
                    break;
                case State.Startle:
                    Glide(dt, 30, bounce: false);
                    if (stateTime >= StartleTime) Enter(State.Stiff, 0);
                    break;
                case State.Stiff:
                    Glide(dt, 8, bounce: false);   // frozen stiff, and still sliding a little: it's ice
                    if (stateTime >= StiffTime)
                    {
                        float way = Speed != 0 ? MathF.Sign(Speed) : x >= to ? -1 : x <= from ? 1 : facing;
                        Speed = way * Rand(110, 160);   // twice what it was: the user found the roll slow
                        Enter(State.Curl, 0);
                    }
                    break;
                case State.Curl:
                    if (stateTime >= Morph) { rolled = 0; rollLength = MathF.Tau * Rand(2.5f, 4.5f); Enter(State.Slide, 0); }
                    break;
                case State.Slide:
                {
                    // An even roll from start to end: it slides at one speed (bouncing off the snow at the
                    // ends without slowing), turning as it goes, and stops the moment it has gone round at
                    // least once and comes upright again.
                    float before = x, pace = MathF.Abs(Speed), was = roll;
                    Glide(dt, 0, bounce: true);
                    if (Speed != 0) { Speed = MathF.Sign(Speed) * pace; facing = MathF.Sign(Speed); }
                    float turned = (x - before) / ((rollLift is null ? look.Ball : rollRadius) * u);   // it rolls, it doesn't skid: as far round as it went along
                    roll += turned;
                    rolled += MathF.Abs(turned);
                    if (rolled >= rollLength && MathF.Floor(was / MathF.Tau) != MathF.Floor(roll / MathF.Tau))
                    {
                        roll = turned > 0 ? MathF.Floor(roll / MathF.Tau) * MathF.Tau : MathF.Ceiling(roll / MathF.Tau) * MathF.Tau;
                        Speed = 0;
                        Enter(State.Uncurl, 0);
                    }
                    break;
                }
                case State.Uncurl:
                    if (stateTime >= Morph) Enter(State.Dizzy, Rand(1.2f, 1.8f));
                    break;
                case State.Dizzy:
                    if (stateTime >= stateLength) Enter(action == "dance" ? State.Dance : State.Walk, 0);
                    break;
                case State.Dance:
                    beatClock += dt;
                    while (beatClock >= Dance[beat].ticks * 0.07f)
                    {
                        beatClock -= Dance[beat].ticks * 0.07f;
                        beat = (beat + 1) % Dance.Length;
                    }
                    if (action != "dance" && stateTime >= stateLength && beat == 0) Enter(State.Walk, 0);
                    break;
            }
        }

        /// <summary>Draws the frozen fright into its own picture (between frames), for the stiff moment's slant.</summary>
        public void Prepare(Canvas c)
        {
            if (sprites is not null || state is not (State.Startle or State.Stiff) || stiff is not null) return;
            var (w, h, origin) = StiffBox;
            var bitmap = c.CreateTargetBitmap(w, h);
            try
            {
                c.DrawInto(bitmap, Matrix3x2.CreateTranslation(origin), () => Figure(c, Matrix3x2.CreateScale(u) * c.Context.Transform, new Pose(0, 1, 1, false)));
                stiff = bitmap;
                stiffU = u;
            }
            catch (Exception e)
            {
                Core.Log.Write("ice animal: " + e.Message);
                bitmap.Dispose();
            }
        }

        /// <summary>The frozen picture's size in pixels and where its feet are in it: the figure with room round it.</summary>
        (int w, int h, Vector2 origin) StiffBox
        {
            get
            {
                float half = (look.Half + 5) * u, top = (look.Height + 5) * u;
                return ((int)MathF.Ceiling(2 * half), (int)MathF.Ceiling(top + 3 * u), new Vector2(half, top));
            }
        }

        bool Blinking => (life + order * 0.9f) % 3.7f < 0.13f;

        // The dance's pictures: facing, lean (degrees, + = leaning back), lift, squash, flippers up, feet apart.
        static readonly (int facing, float lean, float lift, float squash, float flap, float stride)[] DancePictures =
        [
            (1, 8, 0, 1, 0.3f, 1), (1, -8, 0, 1, 0.3f, -1), (1, 0, 0, 0.84f, 0, 0),
            (1, 0, 4, 1.08f, 1, 0), (-1, 0, 6, 1, 1, 0), (-1, 0, 0, 0.86f, 0, 0),
            (-1, -6, 0, 1, 0.8f, 1), (-1, 6, 0, 0.96f, 0.8f, -1), (-1, 0, 0, 0.84f, 0, 0),
            (-1, 0, 4, 1.08f, 1, 0), (1, 0, 6, 1, 1, 0), (1, 0, 0, 0.86f, 0, 0),
            (1, 12, 0, 1, 1, 1), (1, 12, 0, 1, 0.2f, -1),
        ];
        // The loop: (picture, 70 ms ticks), about 3.8 s.
        static readonly (int picture, int ticks)[] Dance =
        [
            (0, 3), (1, 3), (0, 3), (1, 3), (2, 2), (3, 2), (4, 2), (5, 2), (6, 3), (7, 3), (6, 3), (7, 3),
            (8, 2), (9, 2), (10, 2), (11, 2), (12, 3), (13, 3), (12, 3), (13, 3), (11, 2),
        ];

        public void Draw(Canvas c, bool reflection)
        {
            var saved = c.Context.Transform;
            try
            {
                var feet = new Vector2(x, ground);
                float t = stateTime;
                switch (state)
                {
                    case State.Walk when sprites is not null:
                        Body(c, saved, feet, facing, default, picture: Picture("move", Kind == "penguin" ? 0.12f : 0.17f));
                        break;
                    case State.Walk:
                    {
                        bool odd = step % 2 == 1;
                        float phase = Math.Clamp(stepClock / look.StepTime, 0, 1);
                        float lean = 0, lift = 0, squash = 1, stride = odd ? -1 : 1;
                        switch (Kind)
                        {
                            case "king" or "penguin":   // a waddle: rocking from foot to foot
                                lean = MathF.Sin((step + phase) * MathF.PI) * 5;
                                lift = MathF.Abs(MathF.Sin((step + phase) * MathF.PI)) * 0.5f;
                                break;
                            case "yeti" or "bigyeti":   // hops
                                float hop = MathF.Sin(phase * MathF.PI);
                                lift = hop * 1.8f;
                                squash = hop > 0.25f ? 1.04f : 0.92f;
                                stride = 0;
                                break;
                            default:
                                lift = odd ? 0.35f : 0;
                                break;
                        }
                        Body(c, saved, feet, facing, new Pose(stride, 0, 0, Blinking), lean, lift, squash);
                        break;
                    }
                    case State.Rest:
                    {
                        float flap = Kind is "king" or "penguin" ? MathF.Max(0, MathF.Sin(t * 7)) * 0.3f : 0;
                        Body(c, saved, feet, facing, new Pose(0, flap, 0, Blinking), picture: Picture("stand", 0.18f));
                        break;
                    }
                    case State.Startle:
                    {
                        // A jolt up, eyes popping, flippers flung up; the body stretches and wobbles as the feet shoot out.
                        float k = Math.Clamp(t / 0.1f, 0, 1);
                        float wobble = MathF.Sin(t * 42) * MathF.Exp(-5 * t);
                        float lift = 2.2f * MathF.Sin(MathF.PI * Math.Clamp(t / 0.3f, 0, 1));
                        Body(c, saved, feet, facing, new Pose(1.6f * k, k, k, false), 14 * k, lift, 1 + 0.16f * k + 0.12f * wobble, Picture("hit1", 1));
                        if (!reflection) Exclaim(c, saved, feet, k, lift);
                        break;
                    }
                    case State.Stiff:
                        DrawStiff(c, saved, feet, t, reflection);
                        break;
                    case State.Curl or State.Uncurl when sprites is not null:
                        BallAt(c, saved, feet, 1);   // the pictures roll as they are: no curling up to show
                        break;
                    case State.Curl or State.Uncurl:
                    {
                        float k = Math.Clamp(t / Morph, 0, 1);
                        if (state == State.Uncurl) k = 1 - k;
                        if (k < 0.5f) Body(c, saved, feet, facing, new Pose(0, 1, state == State.Curl ? 1 : 0, true), 0, 0, 1 - 0.5f * k, Picture("hit1", 1));
                        else BallAt(c, saved, feet, 0.75f + 0.5f * (k - 0.5f));
                        break;
                    }
                    case State.Slide:
                        BallAt(c, saved, feet, 1);
                        break;
                    case State.Dizzy:
                        Body(c, saved, feet, facing, new Pose(0, 0, 0, MathF.Sin(t * 9) > 0.6f), MathF.Sin(t * 6) * 6, picture: Picture("stand", 0.18f));
                        if (!reflection) Stars(c, saved, feet, t);
                        break;
                    case State.Dance:
                    {
                        var pic = DancePictures[Dance[beat].picture];
                        Body(c, saved, feet, facing * pic.facing, new Pose(pic.stride, pic.flap, 0, false), pic.lean, pic.lift, pic.squash, Picture("stand", 0.18f));
                        break;
                    }
                }
            }
            finally { c.Context.Transform = saved; }
        }

        /// <summary>The animal on its feet at <paramref name="feet"/>: leaning back by <paramref name="lean"/> degrees round its feet, lifted, squashed.</summary>
        void Body(Canvas c, Matrix3x2 saved, Vector2 feet, float face, Pose pose, float lean = 0, float lift = 0, float squash = 1, SpriteSet.Frame? picture = null)
        {
            float squeeze = 1 / MathF.Sqrt(squash);
            var local = Matrix3x2.CreateScale(squeeze, squash);
            if (lean != 0) local *= Matrix3x2.CreateRotation(-lean * MathF.PI / 180, new Vector2(0, -0.5f));
            local *= Matrix3x2.CreateTranslation(0, -lift);
            local *= Matrix3x2.CreateScale(u);
            Figure(c, local * Matrix3x2.CreateScale(face, 1) * Matrix3x2.CreateTranslation(feet) * saved, pose, picture);
        }

        /// <summary>
        /// The figure itself, feet at the origin, facing right, in units (<paramref name="t"/> includes
        /// the unit): the <paramref name="picture"/> when there is one, else drawn by code.
        /// </summary>
        void Figure(Canvas c, Matrix3x2 t, Pose p, SpriteSet.Frame? picture = null)
        {
            if (picture is not null)
            {
                // The pictures face left: mirrored to face right, in picture pixels, its feet at the origin.
                c.Context.Transform = Matrix3x2.CreateScale(-PicturePixel, PicturePixel) * t;
                c.SoftShadow(0, 0.5f, picture.Width * 0.42f, 2.6f, 0.35f);
                c.Context.DrawBitmap(SpriteSet.Bitmap(c, picture), new RawRectF(-picture.Feet.X, -picture.Feet.Y, picture.Width - picture.Feet.X, picture.Height - picture.Feet.Y),
                    c.Opacity, InterpolationMode.HighQualityCubic, null, null);
                return;
            }
            c.Context.Transform = t;
            switch (Kind)
            {
                case "king":
                    c.Context.Transform = Matrix3x2.CreateScale(1.3f) * t;
                    Pepe(c, p, crowned: true);
                    break;
                case "penguin": Pepe(c, p, crowned: false); break;
                case "bigyeti":
                    c.Context.Transform = Matrix3x2.CreateScale(2.1f) * t;
                    Yeti(c, p);
                    break;
                default: Yeti(c, p); break;
            }
        }

        /// <summary>
        /// Frozen stiff with fright: the frightened figure pressed into a right trapezoid that slants
        /// like italic type (the back and the bottom stay square, the top shrinks back toward the back),
        /// trembling, with jagged lines of shock round its head.
        /// </summary>
        void DrawStiff(Canvas c, Matrix3x2 saved, Vector2 feet, float t, bool reflection)
        {
            float k = t < 0.1f ? t / 0.1f * 1.15f : 1 + 0.15f * MathF.Exp(-14 * (t - 0.1f)) * MathF.Cos((t - 0.1f) * 30);   // snaps in, a little past
            float tremble = MathF.Sin(t * 95) * 0.35f * u;
            var place = Matrix3x2.CreateScale(facing, 1) * Matrix3x2.CreateTranslation(feet.X + tremble, feet.Y) * saved;
            c.Context.Transform = Matrix3x2.CreateScale(u) * place;
            c.SoftShadow(0, 0.2f, look.Half, 1.6f, 0.4f);
            float w, h, shrinkBy;
            Vector2 origin;
            ID2D1Bitmap1 bitmap;
            bool mirrored;
            if (sprites?["hit1"][0] is { } hit)
            {
                // The hit picture (it faces left), at one picture pixel per screen pixel at 100%.
                float px = u * PicturePixel;
                (w, h, origin, bitmap, mirrored, shrinkBy) = (hit.Width * px, hit.Height * px, hit.Feet * px, SpriteSet.Bitmap(c, hit), true, 0.45f);
            }
            else if (stiff is not null && stiffU == u)
            {
                var box = StiffBox;
                (w, h, origin, bitmap, mirrored, shrinkBy) = (box.w, box.h, box.origin, stiff, false, 0.58f);
            }
            else
            {
                Body(c, saved, feet, facing, new Pose(0, 1, 1, false), 0, 0, 1.1f);
                return;
            }
            float left = mirrored ? -(w - origin.X) : -origin.X, right = mirrored ? origin.X : w - origin.X, top = -origin.Y, bottom = h - origin.Y;
            float shrink = shrinkBy * (right - left) * k, drop = 1.6f * u * k;
            Vector2 tl = new(left, top + drop), tr = new(right - shrink, top + drop), br = new(right, bottom), bl = new(left, bottom);
            var m = mirrored ? Homography(w, h, tr, tl, bl, br) : Homography(w, h, tl, tr, br, bl);
            c.Context.Transform = place;
            c.Context.DrawBitmap(bitmap, new RawRectF(0, 0, w, h), c.Opacity, InterpolationMode.Linear, null, m);
            if (reflection) return;
            // Shock lines over where the head went.
            c.Context.Transform = Matrix3x2.CreateScale(u) * place;
            var head = new Vector2(-look.Half * 0.35f, -look.Height * 0.85f);
            for (int i = 0; i < 3; i++)
            {
                float a = (-150 + i * 45 + MathF.Sin(t * 30 + i) * 4) * MathF.PI / 180;
                var d = new Vector2(MathF.Cos(a), MathF.Sin(a));
                var side = new Vector2(-d.Y, d.X);
                var p0 = head + d * (look.Height * 0.32f + 1.5f);
                c.Polyline([p0, p0 + d * 0.9f + side * 0.55f, p0 + d * 1.8f - side * 0.55f, p0 + d * 2.7f], ShockBlue, 0.42f);
            }
        }

        /// <summary>
        /// The 4×4 transform Direct2D draws a w × h picture with so that its corners land on
        /// q0 (top left), q1 (top right), q2 (bottom right) and q3 (bottom left): the unit square's
        /// projective map onto the four points (Heckbert), scaled to the picture's size.
        /// </summary>
        static Matrix4x4 Homography(float w, float h, Vector2 q0, Vector2 q1, Vector2 q2, Vector2 q3)
        {
            float dx1 = q1.X - q2.X, dx2 = q3.X - q2.X, dx3 = q0.X - q1.X + q2.X - q3.X;
            float dy1 = q1.Y - q2.Y, dy2 = q3.Y - q2.Y, dy3 = q0.Y - q1.Y + q2.Y - q3.Y;
            float den = dx1 * dy2 - dx2 * dy1;
            float g = (dx3 * dy2 - dx2 * dy3) / den, k = (dx1 * dy3 - dx3 * dy1) / den;
            float a = q1.X - q0.X + g * q1.X, b = q3.X - q0.X + k * q3.X;
            float d = q1.Y - q0.Y + g * q1.Y, e = q3.Y - q0.Y + k * q3.Y;
            return new Matrix4x4(
                a / w, d / w, 0, g / w,
                b / h, e / h, 0, k / h,
                0, 0, 1, 0,
                q0.X, q0.Y, 0, 1);
        }

        void BallAt(Canvas c, Matrix3x2 saved, Vector2 feet, float scale)
        {
            if (sprites?["hit1"][0] is { } hit)
            {
                // Rolling: the frightened picture itself, just as it is, turning round the middle of its
                // body as it slides (it faces left: mirrored), lifted so the body's lowest pixel just
                // touches the ice at every turn. Lifting it by its whole rectangle (corners that are
                // see-through) made it hop four times a turn; counting the little yeti's sweat drops,
                // which float apart from it, lifted it off the ice whenever one came round underneath and
                // swung it round a point beside its middle. Nothing round it, not even a shadow.
                float lift = LiftAt(roll * facing);
                c.Context.Transform = Matrix3x2.CreateTranslation(-rollCenter) * Matrix3x2.CreateScale(-PicturePixel, PicturePixel)
                    * Matrix3x2.CreateScale(facing, 1) * Matrix3x2.CreateRotation(roll) * Matrix3x2.CreateScale(scale * u)
                    * Matrix3x2.CreateTranslation(feet.X, feet.Y - lift * scale * u) * saved;
                c.Context.DrawBitmap(SpriteSet.Bitmap(c, hit), new RawRectF(0, 0, hit.Width, hit.Height), c.Opacity, InterpolationMode.HighQualityCubic, null, null);
                return;
            }
            float r = look.Ball;
            // Nothing round it, not even a shadow: just the ball, turning as it slides.
            c.Context.Transform = Matrix3x2.CreateScale(facing, 1) * Matrix3x2.CreateRotation(roll) * Matrix3x2.CreateScale(scale * u)
                * Matrix3x2.CreateTranslation(feet.X, feet.Y - r * scale * u) * saved;
            switch (Kind)
            {
                case "king": PepeBall(c, r, crowned: true); break;
                case "penguin": PepeBall(c, r, crowned: false); break;
                default: YetiBall(c, r); break;
            }
        }

        const int LiftSteps = 256;

        /// <summary>
        /// The frightened picture's body as it rolls: the biggest piece of it that hangs together (bits floating apart
        /// from it, like the little yeti's sweat drops, only turn with it), the middle of that piece (picture pixels),
        /// how far below that middle its lowest opaque pixel lies, in units, for each of <see cref="LiftSteps"/> turns
        /// from upright, facing right (mirrored, as drawn), and the average of those, as its rolling radius. Facing left
        /// it is the same picture turned the other way: <see cref="LiftAt"/> takes the turn times the facing.
        /// </summary>
        static (float[] lift, Vector2 center, float radius) RollShape(SpriteSet.Frame hit)
        {
            var p = hit.Pixels;
            int w = p.Width, h = p.Height;
            bool Solid(int x, int y) => p.Data[(y * w + x) * 4 + 3] > 40;
            // The biggest piece that hangs together (pixels touching side or corner).
            var piece = new int[w * h];
            int pieces = 0, biggest = 0, biggestSize = 0;
            var queue = new Queue<int>();
            for (int start = 0; start < w * h; start++)
            {
                if (piece[start] != 0 || !Solid(start % w, start / w)) continue;
                int id = ++pieces, size = 0;
                piece[start] = id;
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    int at = queue.Dequeue(), ax = at % w, ay = at / w;
                    size++;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = ax + dx, ny = ay + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h || piece[ny * w + nx] != 0 || !Solid(nx, ny)) continue;
                            piece[ny * w + nx] = id;
                            queue.Enqueue(ny * w + nx);
                        }
                }
                if (size > biggestSize) { biggestSize = size; biggest = id; }
            }
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int i = 0; i < w * h; i++)
                if (piece[i] == biggest && biggest != 0)
                {
                    x0 = Math.Min(x0, i % w); x1 = Math.Max(x1, i % w);
                    y0 = Math.Min(y0, i / w); y1 = Math.Max(y1, i / w);
                }
            var center = x1 < 0 ? new Vector2(w / 2f, h / 2f) : new Vector2((x0 + x1 + 1) / 2f, (y0 + y1 + 1) / 2f);
            var points = new List<Vector2>();
            for (int i = 0; i < w * h; i++)
                if (piece[i] == biggest && biggest != 0)
                    points.Add(new Vector2(-(i % w + 0.5f - center.X), i / w + 0.5f - center.Y) * PicturePixel);
            var lift = new float[LiftSteps];
            float sum = 0;
            for (int i = 0; i < LiftSteps; i++)
            {
                float a = i * MathF.Tau / LiftSteps, sin = MathF.Sin(a), cos = MathF.Cos(a), low = 0;
                foreach (var q in points) low = MathF.Max(low, q.X * sin + q.Y * cos);   // y after turning by a
                lift[i] = low + 0.5f * PicturePixel;
                sum += lift[i];
            }
            return (lift, center, MathF.Max(1, sum / LiftSteps));
        }

        /// <summary>The frightened picture's lift (units) turned by <paramref name="angle"/>, between the table's steps.</summary>
        float LiftAt(float angle)
        {
            if (rollLift is null) return look.Ball;
            float k = angle / MathF.Tau * LiftSteps;
            k -= MathF.Floor(k / LiftSteps) * LiftSteps;
            int i = Math.Min((int)k, LiftSteps - 1);
            float f = k - i;
            return rollLift[i] * (1 - f) + rollLift[(i + 1) % LiftSteps] * f;
        }

        /// <summary>"!" over its head, popping in; drawn upright whichever way it faces.</summary>
        void Exclaim(Canvas c, Matrix3x2 saved, Vector2 feet, float k, float lift)
        {
            float size = 0.55f + 0.45f * k;
            c.Context.Transform = Matrix3x2.CreateScale(u) * Matrix3x2.CreateTranslation(feet) * saved;
            var at = new Vector2(-facing * look.Half * 0.3f, -look.Height - 2.6f - lift);
            c.FillRoundRect(at.X - 1.0f * size, at.Y - 6.0f * size, 2.0f * size, 4.4f * size, 1.0f * size, new Color4(1, 1, 1, 0.95f));
            c.FillCircle(at.X, at.Y - 0.5f * size, 1.15f * size, new Color4(1, 1, 1, 0.95f));
            c.FillRoundRect(at.X - 0.6f * size, at.Y - 5.6f * size, 1.2f * size, 3.6f * size, 0.6f * size, Alarm);
            c.FillCircle(at.X, at.Y - 0.5f * size, 0.75f * size, Alarm);
        }

        /// <summary>Three little stars circling over its head.</summary>
        void Stars(Canvas c, Matrix3x2 saved, Vector2 feet, float t)
        {
            c.Context.Transform = Matrix3x2.CreateScale(u) * Matrix3x2.CreateTranslation(feet) * saved;
            var over = new Vector2(0, -look.Height - 1.8f);
            for (int i = 0; i < 3; i++)
            {
                float a = t * 5 + i * MathF.Tau / 3;
                var p = over + new Vector2(MathF.Cos(a) * look.Half * 0.55f, MathF.Sin(a) * 1.1f);
                Star(c, p, MathF.Sin(a) < 0 ? 0.85f : 1.15f);
            }
        }

        static void Star(Canvas c, Vector2 at, float r)
        {
            Span<Vector2> points = stackalloc Vector2[10];
            for (int k = 0; k < 10; k++)
            {
                float a = -MathF.PI / 2 + k * MathF.PI / 5, rr = k % 2 == 0 ? r : r * 0.45f;
                points[k] = at + new Vector2(MathF.Cos(a), MathF.Sin(a)) * rr;
            }
            c.FillPolygon(points, StarYellow, StarEdge, 0.18f);
        }

        public void Dispose()
        {
            stiff?.Dispose();
            stiff = null;
        }

        // ----- shared bits of faces -----

        static readonly Color4 Ink = Hex(0x14161c), White = new(1, 1, 1, 1), Blush = new(1f, 0.55f, 0.62f, 0.55f), MouthDark = Hex(0x6b1f2a);
        static readonly Color4 SweatBlue = Hex(0x8fd0ff), Alarm = Hex(0xff5a36), ShockBlue = Hex(0x2f78c4);
        static readonly Color4 StarYellow = Hex(0xffd84a), StarEdge = Hex(0xc98a12), NoteInk = Hex(0x3a3f4f);

        /// <summary>An eye: a shiny black dot, a line when shut, or popping in fright (big whites, a tiny pupil).</summary>
        static void Eye(Canvas c, float x, float y, float r, float fright, bool shut)
        {
            if (fright >= 0.5f)
            {
                c.FillEllipse(x, y - 0.25f * r, r * 1.95f, r * 2.35f, Ink);
                c.FillEllipse(x, y - 0.25f * r, r * 1.62f, r * 2.02f, White);
                c.FillCircle(x + 0.3f * r, y - 0.2f * r, r * 0.42f, Ink);
                return;
            }
            if (shut) { c.Line(new Vector2(x - r, y), new Vector2(x + r, y), Ink, 0.32f); return; }
            c.FillEllipse(x, y, r, r * 1.2f, Ink);
            c.FillCircle(x + 0.3f * r, y - 0.4f * r, r * 0.36f, new Color4(1, 1, 1, 0.85f));
        }

        /// <summary>A drop of cold sweat.</summary>
        static void Sweat(Canvas c, float x, float y)
        {
            c.FillPolygon([new Vector2(x, y - 1.7f), new Vector2(x + 0.72f, y - 0.2f), new Vector2(x - 0.72f, y - 0.2f)], SweatBlue);
            c.FillCircle(x, y, 0.76f, SweatBlue);
            c.FillCircle(x - 0.25f, y - 0.15f, 0.22f, new Color4(1, 1, 1, 0.85f));
        }

        // ----- the penguins: a little blue one, and the king (bigger, a gold crown, a grumpy look) -----

        static readonly Color4 PepeBlue = Hex(0x2f6ad9), PepeBlueDark = Hex(0x2251ad), PepeLine = Hex(0x14275c), PepeBelly = Hex(0xf6f8fc), PepeBellyShade = Hex(0xc3cfe6);
        static readonly Color4 PepeBeak = Hex(0xf8b81e), PepeBeakDark = Hex(0xc27a08), PepeFeet = Hex(0xf3aa1f);
        static readonly Color4 Gold = Hex(0xf5c542), GoldLight = Hex(0xffe48a), GoldDark = Hex(0xb07d12), Ruby = Hex(0xd8344a);

        /// <summary>A round blue penguin with a dark outline, a big white belly low in front, a big yellow beak, little yellow feet.</summary>
        static void Pepe(Canvas c, Pose p, bool crowned)
        {
            c.SoftShadow(0, 0.2f, 6.4f, 1.4f, 0.4f);
            for (int i = 0; i < 2; i++)
            {
                float fx = (i == 0 ? -1.8f : 1.9f) + (i == 0 ? p.Stride : -p.Stride) * 1.1f + 0.4f;
                c.FillEllipse(fx, -0.55f, 1.95f, 0.9f, PepeLine);
                c.FillEllipse(fx, -0.62f, 1.6f, 0.6f, i == 0 ? Canvas.Darker(PepeFeet, 0.15f) : PepeFeet);
            }
            Flipper(c, new Vector2(-1.4f, -8.2f), p.Flap, far: true);
            c.FillEllipse(0, -6.9f, 6.35f, 6.75f, PepeLine);
            c.FillBall(0, -6.9f, 5.9f, 6.3f, PepeBlue, 0.4f);
            c.FillEllipse(1.2f, -4.4f, 4.5f, 4.0f, PepeBellyShade);
            c.FillBall(1.15f, -4.5f, 4.15f, 3.7f, PepeBelly, 0.15f);
            bool fright = p.Fright >= 0.5f;
            if (fright || !crowned)
            {
                Eye(c, 2.4f, -9.9f, 0.55f, p.Fright, p.Blink);
                Eye(c, 4.4f, -9.6f, 0.5f, p.Fright, p.Blink);
            }
            else
            {
                // The king looks grumpy: white eyes under frowning brows.
                foreach (var (ex, ey, r) in new[] { (2.3f, -9.9f, 0.95f), (4.5f, -9.6f, 0.85f) })
                {
                    c.FillEllipse(ex, ey, r + 0.25f, r * 1.2f + 0.25f, PepeLine);
                    c.FillEllipse(ex, ey, r, r * 1.2f, White);
                    if (p.Blink) c.Line(new Vector2(ex - r, ey), new Vector2(ex + r, ey), Ink, 0.3f);
                    else c.FillCircle(ex + 0.3f * r, ey + 0.15f * r, r * 0.5f, Ink);
                }
                c.Line(new Vector2(1.0f, -11.7f), new Vector2(3.0f, -11.1f), PepeLine, 0.5f);
                c.Line(new Vector2(3.8f, -11.0f), new Vector2(5.5f, -11.5f), PepeLine, 0.5f);
            }
            Bill(c, new Vector2(4.7f, -7.8f), p.Fright, 1);
            Flipper(c, new Vector2(-0.8f, -7.6f), p.Flap, far: false);
            if (crowned) Crown(c, p.Fright);
            if (fright) Sweat(c, -3.4f, -12.2f);
        }

        static void Bill(Canvas c, Vector2 at, float fright, float size)
        {
            if (fright >= 0.5f)
            {
                // Wide open: the top half up, the bottom half down, dark inside.
                c.FillEllipse(at.X + 1.2f * size, at.Y + 0.2f, 1.3f * size, 1.3f * size, MouthDark);
                c.FillPolygon([at + new Vector2(-0.1f, -0.9f) * size, at + new Vector2(3.2f, -2.1f) * size, at + new Vector2(0.6f, -0.1f) * size], PepeBeak, PepeBeakDark, 0.22f);
                c.FillPolygon([at + new Vector2(-0.1f, 0.6f) * size, at + new Vector2(2.6f, 2.0f) * size, at + new Vector2(0.6f, 0.3f) * size], PepeBeakDark, PepeLine, 0.18f);
                return;
            }
            // A big rounded beak, a line between its halves.
            c.FillPolygon([at + new Vector2(-0.2f, -1.0f) * size, at + new Vector2(2.4f, -0.85f) * size, at + new Vector2(3.4f, 0) * size,
                at + new Vector2(2.4f, 0.85f) * size, at + new Vector2(-0.2f, 0.95f) * size], PepeBeak, PepeBeakDark, 0.25f);
            c.FillPolygon([at + new Vector2(0, 0.1f) * size, at + new Vector2(3.0f, 0.1f) * size, at + new Vector2(2.3f, 0.75f) * size, at + new Vector2(0, 0.8f) * size],
                Canvas.Darker(PepeBeak, 0.12f));
            c.Line(at + new Vector2(0.2f, 0.08f) * size, at + new Vector2(3.1f, 0.08f) * size, PepeBeakDark, 0.25f);
        }

        /// <summary>A stubby flipper from its shoulder: down along the side at rest, flung up and back when flapping or frightened.</summary>
        static void Flipper(Canvas c, Vector2 root, float flap, bool far)
        {
            float deg = 105 + 105 * flap + (far ? 14 : 0);   // 0 = forward, 90 = down, 180 = back, 270 = up
            float a = deg * MathF.PI / 180;
            var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
            var side = new Vector2(-dir.Y, dir.X);
            const float len = 4.6f, w = 1.35f;
            var tip = root + dir * len;
            c.FillPolygon([root - side * w, root + dir * (len * 0.55f) - side * w * 1.05f, tip, root + dir * (len * 0.55f) + side * w * 0.95f, root + side * w],
                far ? Canvas.Darker(PepeBlueDark, 0.2f) : PepeBlueDark, PepeLine, 0.3f);
        }

        /// <summary>A little gold crown with round tips, on top of his head; it jumps off in a fright.</summary>
        static void Crown(Canvas c, float fright)
        {
            var saved = c.Context.Transform;
            bool jump = fright >= 0.5f;
            const float y = -12.6f;
            c.Context.Transform = Matrix3x2.CreateRotation(jump ? -0.4f : 0.08f, new Vector2(0.2f, y)) * Matrix3x2.CreateTranslation(0, jump ? -2.4f : 0) * saved;
            c.FillPolygon([new Vector2(-2.3f, y + 0.5f), new Vector2(-2.6f, y - 2.6f), new Vector2(-1.1f, y - 1.1f), new Vector2(0.2f, y - 3.1f),
                new Vector2(1.5f, y - 1.1f), new Vector2(3.0f, y - 2.6f), new Vector2(2.7f, y + 0.5f)], Gold, GoldDark, 0.3f);
            c.FillRoundRectShaded(-2.4f, y - 0.5f, 5.2f, 1.2f, 0.45f, GoldLight, GoldDark);
            c.FillCircle(0.2f, y + 0.1f, 0.42f, Ruby);
            foreach (var (tx, ty) in new[] { (-2.6f, y - 2.6f), (0.2f, y - 3.1f), (3.0f, y - 2.6f) })
            {
                c.FillCircle(tx, ty, 0.55f, GoldDark);
                c.FillCircle(tx, ty, 0.4f, GoldLight);
            }
            c.Context.Transform = saved;
        }

        static void PepeBall(Canvas c, float r, bool crowned)
        {
            // Curled up tight: blue all round, a bit of white belly, beak and feet tucked in, eyes squeezed shut.
            c.FillCircle(0, 0, r + 0.4f, PepeLine);
            c.FillBall(0, 0, r, r, PepeBlue, 0.4f);
            c.FillBall(r * 0.28f, r * 0.2f, r * 0.58f, r * 0.55f, PepeBelly, 0.15f);
            c.FillPolygon([new Vector2(r * 0.74f, -r * 0.3f), new Vector2(r * 1.18f, -r * 0.14f), new Vector2(r * 0.74f, r * 0.02f)], PepeBeak, PepeBeakDark, 0.2f);
            c.Polyline([new Vector2(r * 0.14f, -r * 0.56f), new Vector2(r * 0.3f, -r * 0.47f), new Vector2(r * 0.14f, -r * 0.38f)], Ink, 0.32f);
            c.Polyline([new Vector2(r * 0.6f, -r * 0.58f), new Vector2(r * 0.46f, -r * 0.49f), new Vector2(r * 0.6f, -r * 0.4f)], Ink, 0.32f);
            c.FillEllipse(-r * 0.18f, r * 0.86f, r * 0.26f, r * 0.13f, PepeFeet);
            c.FillEllipse(r * 0.24f, r * 0.88f, r * 0.26f, r * 0.13f, PepeFeet);
            if (!crowned) return;
            c.FillPolygon([new Vector2(-r * 0.32f, -r * 0.9f), new Vector2(-r * 0.4f, -r * 1.3f), new Vector2(-r * 0.12f, -r * 1.06f), new Vector2(r * 0.04f, -r * 1.38f),
                new Vector2(r * 0.2f, -r * 1.06f), new Vector2(r * 0.46f, -r * 1.3f), new Vector2(r * 0.4f, -r * 0.9f)], Gold, GoldDark, 0.22f);
        }

        // ----- the little white yeti: a fluffy ball of white fur with two black eyes -----

        static readonly Color4 Fluff = Hex(0xfbfbf8), FluffShade = Hex(0xdde1e7), FluffLine = Hex(0x8d95a2), YetiFeet = Hex(0xaeb6c2);

        /// <summary>Tufts of fur round an ellipse (outline first, then the fur, then the middle over their inner halves).</summary>
        static void Tufts(Canvas c, Vector2 center, float rx, float ry, float bristle, int tufts)
        {
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < tufts; i++)
                {
                    float a = i * MathF.Tau / tufts;
                    var d = new Vector2(MathF.Cos(a), MathF.Sin(a));
                    float wob = 1 + 0.06f * MathF.Sin(i * 2.7f), up = d.Y < 0 ? bristle : 1;
                    var at = center + new Vector2(d.X * rx * wob * bristle, d.Y * ry * wob * up);
                    float r = (1.5f + 0.35f * MathF.Sin(i * 1.9f)) * (rx / 6.2f);
                    if (pass == 0) c.FillCircle(at.X, at.Y, r + 0.35f, FluffLine);
                    else c.FillBall(at.X, at.Y, r, r, d.Y > 0.35f ? FluffShade : Fluff, 0.3f);
                }
            c.FillBall(center.X, center.Y, rx, ry, Fluff, 0.22f);
        }

        static void Yeti(Canvas c, Pose p)
        {
            c.SoftShadow(0, 0.2f, 6.8f, 1.4f, 0.4f);
            for (int i = 0; i < 2; i++)
            {
                float fx = (i == 0 ? -2.2f : 2.2f) + (i == 0 ? p.Stride : -p.Stride) * 0.8f;
                c.FillEllipse(fx, -0.6f, 1.7f, 0.85f, FluffLine);
                c.FillEllipse(fx, -0.66f, 1.4f, 0.6f, YetiFeet);
            }
            var center = new Vector2(0, -6.6f);
            float bristle = 1 + 0.16f * p.Fright;   // its fur stands on end in a fright
            Tufts(c, center, 6.0f, 5.6f, bristle, 22);
            // a tuft sticking up on top, standing tall in a fright
            float tall = 1 + 0.6f * p.Fright;
            c.FillPolygon([new Vector2(-1.6f, -11.6f), new Vector2(-1.2f, -11.6f - 2.0f * tall), new Vector2(-0.2f, -12.0f), new Vector2(0.7f, -11.6f - 2.4f * tall),
                new Vector2(1.2f, -11.8f), new Vector2(2.2f, -11.4f - 1.6f * tall), new Vector2(2.0f, -11.0f)], Fluff, FluffLine, 0.3f);
            c.FillEllipse(center.X + 0.4f, center.Y + 3.4f, 4.6f, 1.4f, new Color4(0.72f, 0.77f, 0.86f, 0.3f));   // shade low on the fur
            if (p.Fright >= 0.5f)
            {
                Eye(c, 1.5f, -7.4f, 0.6f, p.Fright, false);
                Eye(c, 3.9f, -7.1f, 0.55f, p.Fright, false);
                c.FillEllipse(2.9f, -4.9f, 0.6f, 0.75f, MouthDark);
                Sweat(c, -3.6f, -11.0f);
                return;
            }
            if (p.Blink)
            {
                c.Line(new Vector2(0.9f, -7.2f), new Vector2(2.2f, -7.2f), Ink, 0.35f);
                c.Line(new Vector2(3.3f, -7.0f), new Vector2(4.5f, -7.0f), Ink, 0.35f);
                return;
            }
            c.FillEllipse(1.5f, -7.2f, 0.6f, 0.9f, Ink);
            c.FillEllipse(3.9f, -7.0f, 0.55f, 0.85f, Ink);
            c.FillCircle(1.7f, -7.6f, 0.2f, new Color4(1, 1, 1, 0.85f));
            c.FillCircle(4.08f, -7.4f, 0.18f, new Color4(1, 1, 1, 0.85f));
        }

        static void YetiBall(Canvas c, float r)
        {
            Tufts(c, Vector2.Zero, r * 0.82f, r * 0.82f, 1, 18);
            c.Polyline([new Vector2(r * 0.08f, -r * 0.2f), new Vector2(r * 0.24f, -r * 0.1f), new Vector2(r * 0.08f, 0)], Ink, 0.35f);
            c.Polyline([new Vector2(r * 0.6f, -r * 0.2f), new Vector2(r * 0.44f, -r * 0.1f), new Vector2(r * 0.6f, 0)], Ink, 0.35f);
        }
    }
}
