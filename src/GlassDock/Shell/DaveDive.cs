using System.Numerics;
using GlassDock.Graphics;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace GlassDock.Shell;

/// <summary>
/// The aquarium style's sea with the user's own DAVE THE DIVER art (the Dave folder: personal, private
/// use only, never in the public source; a build without it passes -p:IncludeDave=false): an endless swim, seen from the side the way
/// the game shows it. The game's own screenshots (Steam's store page) were joined into one long strip
/// that runs on forever (Dave/pano.jpg: a reef of cliffs, a coral reef, the merfolk village with its
/// palace, a canyon, a wall of ice, and round again, each turning into the next through a haze of open
/// water), and Dave (cut out of them in two poses: swimming, heading down) goes along it, the camera
/// following him. He takes turns at what a diver does (see <see cref="Act"/>): swimming on, stopping to
/// look about, diving down and coming back up, and harpooning a fish that swims by (a yellow tang cut
/// out of the same screenshots); between them the strip slows and speeds up smoothly, never jumping.
/// Specks drift in the water at three depths, the nearer ones faster, for depth. The same light
/// throughout. No frame: just the sea, its corners rounded like the Dock's, as tall as the user sets it
/// (dock.tankHeight); the strip is scaled to fill that height. A loop, cheap to draw: the strip is one
/// bitmap brush filled once a frame, 30 frames a second.
/// </summary>
public sealed class DaveDive : ITankScene
{
    const float FrameTime = 1 / 30f;
    /// <summary>How fast the camera follows Dave along the strip when he swims (strip pixels a second).</summary>
    const float Pace = 46;
    /// <summary>Where Dave swims across the sea (0..1) and how much bigger than the strip's own scale he's drawn.</summary>
    const float DaveAcross = 0.34f, DaveSize = 2.1f;

    public static bool Available => BuiltInPictures.Names("Dave/pano.").Any() && BuiltInPictures.Names("Dave/dive/swim.").Any();

    /// <summary>What Dave is doing.</summary>
    enum Act { Swim, Look, Dive, Harpoon }

    /// <summary>The order he does things in, each one followed by a stretch of swimming.</summary>
    static readonly Act[] Round = [Act.Harpoon, Act.Look, Act.Dive];

    Box tank;
    float u = 1, clock, sinceFrame;
    float along, speed = Pace;          // how far the camera has gone along the strip, and how fast it goes now
    Act act = Act.Swim;
    float actTime, actLength = 6;
    int next;
    string key = "";
    bool failed;
    ID2D1Bitmap1? strip, swim, down, fish;
    ID2D1BitmapBrush1? stripBrush;
    ID2D1Geometry? shape;
    readonly List<Bubble> bubbles = [];
    readonly Speck[] specks;
    readonly Random rng = new(9);
    float bubbleClock;

    sealed class Bubble { public Vector2 At; public float Age, Size, Wobble; }

    /// <summary>A speck drifting in the water: where it is (0..1 across and down), how near (0 far, 1 near), how it wavers.</summary>
    readonly record struct Speck(float X, float Y, float Near, float Phase);

    public DaveDive()
    {
        var r = new Random(4);
        specks = Enumerable.Range(0, 46).Select(i => new Speck((float)r.NextDouble(), (float)r.NextDouble(), i % 3 / 2f, (float)r.NextDouble() * MathF.Tau)).ToArray();
    }

    /// <summary>The sea: as wide as the Dock, from the top the user set down to the Dock's bottom (the tank's box has room round it for a framed tank).</summary>
    Box Water => new(tank.X + 10 * u, tank.Y, tank.W - 20 * u, tank.H - 4 * u);
    public Box Area => Water;
    public IEnumerable<Box> Covered => [Water];
    float Corner => MathF.Min(30 * u / 1.8f, Water.H * 0.4f);
    /// <summary>Screen pixels per strip pixel: the strip fills the sea's height.</summary>
    float Scale => strip is null ? 1 : Water.H / strip.PixelSize.Height;
    /// <summary>How big Dave (and his fish) are drawn: screen pixels per picture pixel.</summary>
    float Size => Scale * DaveSize;
    /// <summary>How far through what he's doing he is (0..1).</summary>
    float T => Math.Clamp(actTime / actLength, 0, 1);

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
        Behave(dt);
        MoveBubbles(dt);
        sinceFrame += dt;
        if (sinceFrame < FrameTime) return false;
        sinceFrame = 0;
        return true;
    }

    /// <summary>
    /// Moves on what Dave is doing, and the camera with him: it eases to how fast this wants (stopped to
    /// look about or to harpoon, slower while diving), so nothing starts or stops with a jolt.
    /// </summary>
    void Behave(float dt)
    {
        actTime += dt;
        if (actTime >= actLength)
        {
            actTime = 0;
            if (act == Act.Swim) { act = Round[next]; next = (next + 1) % Round.Length; }
            else act = Act.Swim;
            actLength = act switch { Act.Swim => 8 + (float)rng.NextDouble() * 6, Act.Look => 5, Act.Dive => 6.5f, _ => 6 };
        }
        float want = act switch
        {
            Act.Look => 0,
            Act.Harpoon => T < 0.85f ? 0 : Pace,
            Act.Dive => Pace * 0.55f,
            _ => Pace,
        };
        speed += (want - speed) * MathF.Min(1, dt * 1.2f);
        along += speed * dt;
    }

    public void Poke(Vector2 at) { }

    void Build(Canvas c)
    {
        shape?.Dispose(); shape = null;
        try
        {
            if (strip is null)
            {
                ID2D1Bitmap1? Load(string prefix) => BuiltInPictures.Names(prefix).FirstOrDefault() is { } name && BuiltInPictures.Get(name) is { } p ? c.CreateBitmap(p) : null;
                strip = Load("Dave/pano.");
                swim = Load("Dave/dive/swim.");
                down = Load("Dave/dive/down.");
                fish = Load("Dave/dive/fish.");
                if (strip is not null)
                    stripBrush = c.Context.CreateBitmapBrush(strip, new BitmapBrushProperties1(ExtendMode.Wrap, ExtendMode.Clamp, InterpolationMode.HighQualityCubic));
            }
            if (strip is null || swim is null || stripBrush is null) { failed = true; return; }
            var w = Water;
            shape = c.RoundedShape(w.X, w.Y, w.W, w.H, Corner);
        }
        catch (Exception e)
        {
            Core.Log.Write("dave dive: " + e.Message);
            failed = true;
        }
    }

    // ================= Dave =================

    /// <summary>Where Dave is now: near the left of the sea, a little above its middle, bobbing; lower while he dives.</summary>
    Vector2 DaveAt
    {
        get
        {
            var w = Water;
            float sink = act == Act.Dive ? 0.3f * w.H * MathF.Sin(MathF.PI * T) : 0;
            float recoil = act == Act.Harpoon && T is > 0.42f and < 0.5f ? -3 * u * (1 - (T - 0.42f) / 0.08f) : 0;
            return new Vector2(w.X + w.W * DaveAcross + 6 * u * MathF.Sin(MathF.Tau * clock / 7.3f) + recoil,
                w.Y + w.H * 0.4f + 0.05f * w.H * MathF.Sin(MathF.Tau * clock / 2.9f) + sink);
        }
    }

    /// <summary>Where his harpoon comes out: the front of him.</summary>
    Vector2 Muzzle => DaveAt + new Vector2(swim!.PixelSize.Width * Size * 0.45f, swim.PixelSize.Height * Size * 0.15f);

    /// <summary>Where the fish he harpoons is now: swimming in from the right to just ahead of him, then reeled in after the hit.</summary>
    Vector2 FishAt
    {
        get
        {
            var w = Water;
            var stop = Muzzle + new Vector2(0.2f * w.W, -0.06f * w.H);
            var start = new Vector2(w.Right + 20 * u, stop.Y - 0.1f * w.H);
            float t = T;
            if (t < 0.42f)
            {
                float k = t / 0.42f;
                return Vector2.Lerp(start, stop, 1 - (1 - k) * (1 - k)) + new Vector2(0, 2 * u * MathF.Sin(clock * 5));
            }
            if (t < 0.55f) return stop;
            return Vector2.Lerp(stop, Muzzle, Math.Clamp((t - 0.55f) / 0.25f, 0, 1));
        }
    }

    /// <summary>Bubbles rise from Dave's regulator in little bursts, wobbling, falling behind as he swims on, fading on their way up.</summary>
    void MoveBubbles(float dt)
    {
        bubbleClock += dt;
        if (bubbleClock > (act == Act.Look ? 0.35f : 0.55f))
        {
            bubbleClock = 0;
            for (int i = 0; i < 3; i++)
                bubbles.Add(new Bubble { At = DaveAt + new Vector2((10 + i * 3) * u, -6 * u), Size = 0.5f + i * 0.25f, Wobble = i * 2.1f });
        }
        float k = Scale;
        for (int i = bubbles.Count - 1; i >= 0; i--)
        {
            var b = bubbles[i];
            b.Age += dt;
            b.At += new Vector2(-speed * k + MathF.Sin(b.Age * 6 + b.Wobble) * 6 * u, -18 * u) * dt;
            if (b.Age > 2.4f) bubbles.RemoveAt(i);
        }
    }

    public void Draw(Canvas c)
    {
        if (failed || shape is null || strip is null || swim is null || stripBrush is null) return;
        var dc = c.Context;
        var saved = dc.Transform;
        var w = Water;
        float k = Scale;
        c.PushClip(shape);
        try
        {
            // the strip, sliding by as the camera follows Dave
            stripBrush.Opacity = c.Opacity;
            stripBrush.Transform = Matrix3x2.CreateTranslation(-along, 0) * Matrix3x2.CreateScale(k) * Matrix3x2.CreateTranslation(w.X, w.Y);
            dc.FillRectangle(new RawRectF(w.X, w.Y, w.Right, w.Bottom), stripBrush);

            // specks far off drift slowly, near ones go by faster (and are bigger and clearer)
            foreach (var sp in specks)
            {
                float rate = 0.25f + 0.9f * sp.Near;
                float x = w.X + ((sp.X * w.W - along * k * rate) % w.W + w.W) % w.W;
                float y = w.Y + sp.Y * w.H + 3 * u * MathF.Sin(clock * 0.7f + sp.Phase);
                c.FillCircle(x, y, (0.25f + 0.45f * sp.Near) * u, new Color4(0.9f, 0.98f, 1, 0.18f + 0.3f * sp.Near));
            }

            foreach (var b in bubbles)
            {
                float fade = 1 - b.Age / 2.4f, r = b.Size * (1 + b.Age * 0.3f) * 1.6f * u;
                c.FillCircle(b.At.X, b.At.Y, r, new Color4(0.85f, 0.97f, 1, 0.45f * fade));
                c.FillCircle(b.At.X - r * 0.3f, b.At.Y - r * 0.3f, r * 0.35f, new Color4(1, 1, 1, 0.8f * fade));
            }

            if (act == Act.Harpoon) DrawHarpoon(c, saved);
            DrawDave(c, saved);
        }
        finally
        {
            dc.Transform = saved;
            c.PopClip();
        }
    }

    /// <summary>Dave in the pose for what he's doing: swimming, turned round to look behind, heading down then nosing back up.</summary>
    void DrawDave(Canvas c, Matrix3x2 saved)
    {
        var at = DaveAt;
        float kick = 0.06f * MathF.Sin(MathF.Tau * clock / (speed > Pace * 0.5f ? 1.1f : 2.4f));
        bool back = act == Act.Look && T is > 0.3f and < 0.68f;
        if (act == Act.Dive && down is not null)
        {
            // heading down for the first half, then nosing up again; the two poses cross over in the middle
            float t = T, mix = Math.Clamp((t - 0.45f) / 0.1f, 0, 1);
            if (mix < 1) Sprite(c, saved, down, at, -0.35f + kick, false, 1 - mix);
            if (mix > 0) Sprite(c, saved, swim!, at, -0.45f + kick, false, mix);
            return;
        }
        Sprite(c, saved, swim!, at, kick + (act == Act.Harpoon ? -0.05f : 0), back, 1);
    }

    /// <summary>
    /// The harpoon: the fish swims in, the line shoots out from Dave to it (a thin dark line with a bright
    /// tip), and draws it back to him; the fish is gone into his bag with a puff of bubbles.
    /// </summary>
    void DrawHarpoon(Canvas c, Matrix3x2 saved)
    {
        float t = T;
        if (fish is not null && t < 0.8f) Sprite(c, saved, fish, FishAt, 0.1f * MathF.Sin(clock * 9), t < 0.42f, 1, 1.15f);
        if (t is >= 0.44f and < 0.82f)
        {
            var from = Muzzle;
            var to = t < 0.5f ? Vector2.Lerp(from, FishAt, (t - 0.44f) / 0.06f) : FishAt;
            c.Line(from, to, new Color4(0.12f, 0.14f, 0.18f, 0.9f), 0.9f * u);
            var dir = to - from;
            if (dir.LengthSquared() > 1)
            {
                dir = Vector2.Normalize(dir);
                var side = new Vector2(-dir.Y, dir.X);
                c.FillPolygon([to + dir * 3 * u, to - dir * 1.5f * u + side * 1.4f * u, to - dir * 1.5f * u - side * 1.4f * u], new Color4(0.85f, 0.88f, 0.92f, 1));
            }
        }
        if (t is >= 0.78f and < 0.9f)   // caught: a puff where the fish went into his bag
        {
            float k = (t - 0.78f) / 0.12f;
            for (int i = 0; i < 5; i++)
            {
                float a = i * 1.26f, r = (2 + 7 * k) * u;
                c.FillCircle(Muzzle.X + MathF.Cos(a) * r, Muzzle.Y + MathF.Sin(a) * r - 4 * k * u, (1.2f - 0.6f * k) * u, new Color4(1, 1, 1, 0.8f * (1 - k)));
            }
        }
    }

    void Sprite(Canvas c, Matrix3x2 saved, ID2D1Bitmap1 bitmap, Vector2 at, float turn, bool mirrored, float opacity, float scale = 1)
    {
        var px = bitmap.PixelSize;
        c.Context.Transform = Matrix3x2.CreateTranslation(-px.Width / 2f, -px.Height / 2f) * Matrix3x2.CreateScale(mirrored ? -1 : 1, 1) * Matrix3x2.CreateRotation(turn)
            * Matrix3x2.CreateScale(Size * scale) * Matrix3x2.CreateTranslation(at) * saved;
        c.Context.DrawBitmap(bitmap, new RawRectF(0, 0, px.Width, px.Height), opacity * c.Opacity, InterpolationMode.HighQualityCubic, null, null);
        c.Context.Transform = saved;
    }

    /// <summary>How bright the strip is on the whole (worked out once): what the Dock's ink goes by, so it doesn't change as the sea slides by.</summary>
    public float? AverageLight => averageLight ??= Average();
    float? averageLight;

    static float? Average()
    {
        if (BuiltInPictures.Names("Dave/pano.").FirstOrDefault() is not { } name || BuiltInPictures.Get(name) is not { } pixels) return null;
        double sum = 0;
        int n = 0;
        for (int y = 0; y < pixels.Height; y += 4)
            for (int x = 0; x < pixels.Width; x += 4, n++)
            {
                int at = y * pixels.Stride + x * 4;
                sum += (0.0722f * pixels.Data[at] + 0.7152f * pixels.Data[at + 1] + 0.2126f * pixels.Data[at + 2]) / 255f;
            }
        return n > 0 ? (float)(sum / n) : null;
    }

    /// <summary>How bright the sea is at a box now: the strip's picture sampled where the camera shows it.</summary>
    public float? LightAt(Box box)
    {
        if (failed || BuiltInPictures.Names("Dave/pano.").FirstOrDefault() is not { } name || BuiltInPictures.Get(name) is not { } pixels) return null;
        var w = Water;
        float k = Scale, sum = 0;
        const int across = 6, down = 3;
        for (int i = 0; i < across; i++)
            for (int j = 0; j < down; j++)
            {
                float sx = box.X + box.W * (i + 0.5f) / across, sy = box.Y + box.H * (j + 0.5f) / down;
                int x = (((int)((sx - w.X) / k + along)) % pixels.Width + pixels.Width) % pixels.Width;
                int y = Math.Clamp((int)((sy - w.Y) / k), 0, pixels.Height - 1), at = y * pixels.Stride + x * 4;
                sum += (0.0722f * pixels.Data[at] + 0.7152f * pixels.Data[at + 1] + 0.2126f * pixels.Data[at + 2]) / 255f;
            }
        return sum / (across * down);
    }

    public void Dispose()
    {
        stripBrush?.Dispose(); stripBrush = null;
        foreach (var b in new[] { strip, swim, down, fish }) b?.Dispose();
        strip = swim = down = fish = null;
        shape?.Dispose(); shape = null;
    }
}
