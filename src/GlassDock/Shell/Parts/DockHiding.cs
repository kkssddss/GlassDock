using System.Numerics;
using GlassDock.Core;

namespace GlassDock.Shell.Parts;

/// <summary>
/// Hiding the Dock (Settings: Hide the Dock automatically). It keeps no room at the bottom of the screen;
/// a moment after the pointer has left it, it falls off the screen in slow motion, like a handful of rubber
/// balls let go: its icons hop up a little, each a beat after the other, drop off the bottom edge, bounce back
/// up over it off a floor just under the screen, lower each time, spinning as they go and drifting apart,
/// each still its own picture in its own colors; the slab a beat ahead of them as if the floor gave way, the
/// animals with a fright after it. The pointer resting on the bottom edge under it brings it back up: on
/// springs that overshoot a little, spreading from where the pointer is, each icon turning upright on the way.
/// A program asking for attention while it's away pokes just its own icon up over the edge, bouncing, for a
/// moment. Nothing moves by a curve or a fixed time: the farther it falls the longer it takes, like a dropped thing.
/// </summary>
public sealed partial class Dock
{
    /// <summary>
    /// One thing that falls off the screen and comes back: the slab (and line, bars, dividers), an icon (with its
    /// dots and shadow), the ice with its animals. Falling, it's thrown up a little and gravity has it; an icon
    /// (<see cref="Restitution"/> over 0) bounces off a floor just out of sight like a rubber ball and spins as it
    /// flies. Coming back, a spring pulls it to <see cref="To"/> (home, or peeking over the edge), upright.
    /// </summary>
    sealed class Faller
    {
        public float Y, Velocity;   // px below home, px/s (+ = down)
        public float X, VelocityX;  // px right of home, px/s: drifting apart as it bounces
        public float Angle, Spin;   // radians clockwise, radians/s
        public float Restitution;   // how much of its speed a bounce gives back (0: it doesn't bounce)
        public float Radius;        // half its size, px: what a bounce turns sideways speed into spin with
        public float Wait;          // seconds until this one starts its move; until then it carries on as it was
        public float To;            // where the spring takes it while it isn't falling
        public bool Down;           // falling (else on its spring)
        bool launched, settled;
        float hop, throwX, throwSpin;

        public bool Gone(float full) => Down && Wait <= 0 && settled && Y >= full;
        public bool Home => !Down && To == 0 && Y == 0 && Velocity == 0 && X == 0 && VelocityX == 0 && Angle == 0 && Spin == 0;

        /// <summary>Lets it go after <paramref name="wait"/> s: thrown up at <paramref name="hop"/> px/s (only from its place), sideways at <paramref name="sideways"/> px/s, turning at <paramref name="spin"/> rad/s.</summary>
        public void Fall(float wait, float hop, float sideways = 0, float spin = 0)
        {
            if (Down) return;
            Down = true;
            Wait = wait;
            launched = settled = false;
            this.hop = hop;
            throwX = sideways;
            throwSpin = spin;
        }

        public void Rise(float wait, float to = 0)
        {
            To = to;
            if (!Down) return;
            Down = settled = false;
            Wait = wait;
            Angle = MathF.IEEERemainder(Angle, MathF.Tau);   // the same look, and the shortest way back upright
        }

        /// <summary>Off the screen already, with no fall to watch (an icon that came while the Dock was away).</summary>
        public void Away(float full)
        {
            Down = launched = settled = true;
            Wait = 0;
            Y = full;
            Velocity = X = VelocityX = Angle = Spin = 0;
            To = 0;
        }

        /// <summary>
        /// Advances it; true while it moves. <paramref name="full"/>: how far down it's out of sight, where the floor
        /// is; <paramref name="still"/>: a bounce that wouldn't bring it back that high into sight isn't made.
        /// </summary>
        public bool Step(float dt, float gravity, float full, float still = 0)
        {
            bool falling = Down;
            if (Wait > 0) { Wait -= dt; falling = !Down; }
            else if (Down && !launched)
            {
                launched = true;
                if (Y < 1 && Velocity > -1) Velocity = -hop;   // a little hop first when it leaves from its place
                VelocityX = throwX;
                Spin = throwSpin;
            }
            if (falling)
            {
                if (settled) return false;
                // In steps of 4 ms or less, each an exact arc, meeting the floor at the moment it gets there: the same
                // bounces at any frame rate (whole frames of 50 ms let it sink past the floor and lose half the height).
                float left = dt;
                while (left > 0)
                {
                    float step = MathF.Min(left, 0.004f);
                    float next = Y + Velocity * step + gravity * step * step / 2;
                    if (next < full)
                    {
                        Y = next;
                        Velocity += gravity * step;
                        X += VelocityX * step;
                        Angle += Spin * step;
                        left -= step;
                        continue;
                    }
                    float hit = Math.Clamp((-Velocity + MathF.Sqrt(MathF.Max(0, Velocity * Velocity + 2 * gravity * (full - Y)))) / gravity, 0, step);
                    Velocity += gravity * hit;
                    X += VelocityX * hit;
                    Angle += Spin * hit;
                    Y = full;
                    left -= hit;
                    float back = Velocity * Restitution;
                    if (Restitution <= 0 || back * back <= 2 * gravity * still)
                    {
                        settled = true;   // on the floor out of sight: nothing more to see
                        Velocity = VelocityX = Spin = 0;
                        break;
                    }
                    // A rubber ball's bounce: up again with some of its speed, and the floor grips it, so it leaves
                    // turning the way it travels (a solid ball's grip: 5/7 of its sideways speed and 2/7 of its turn,
                    // then rolling) and a little slower sideways.
                    Velocity = -back;
                    if (Radius > 0)
                    {
                        float sideways = (5 * VelocityX + 2 * Spin * Radius) / 7 * 0.9f;
                        VelocityX = sideways;
                        Spin = sideways / Radius;
                    }
                }
                return true;
            }
            if (Y == To && Velocity == 0 && X == 0 && VelocityX == 0 && Angle == 0 && Spin == 0) return false;
            // The spring home: overshoots a little and settles (like Spring, response 0.36 s, damping 0.66).
            const float Response = 0.36f, Damping = 0.66f;
            float w = 2 * MathF.PI / Response, k = w * w, c = 4 * MathF.PI * Damping / Response;
            int n = Math.Max(1, (int)MathF.Ceiling(dt / 0.004f));
            float h = dt / n;
            for (int i = 0; i < n; i++)
            {
                Velocity += (-k * (Y - To) - c * Velocity) * h;
                Y += Velocity * h;
                VelocityX += (-k * X - c * VelocityX) * h;
                X += VelocityX * h;
                Spin += (-k * Angle - c * Spin) * h;
                Angle += Spin * h;
            }
            if (MathF.Abs(Y - To) < 0.3f && MathF.Abs(Velocity) < 6 && MathF.Abs(X) < 0.3f && MathF.Abs(VelocityX) < 6
                && MathF.Abs(Angle) < 0.003f && MathF.Abs(Spin) < 0.05f)
            {
                Y = To;
                Velocity = X = VelocityX = Angle = Spin = 0;
                return false;
            }
            return true;
        }
    }

    /// <summary>How long the pointer is away from the Dock before it falls (a slip off its edge doesn't drop it).</summary>
    const float HideAfter = 0.4f;
    /// <summary>How long the pointer rests on the bottom edge before the Dock comes back (passing by doesn't bring it).</summary>
    const float RevealAfter = 0.1f;
    /// <summary>How long an icon asking for attention pokes up over the edge.</summary>
    const float PeekTime = 2.4f;

    readonly Faller body = new(), scene = new();
    bool up = true;              // where the Dock is headed: on the screen, or off its bottom
    float awayFor, edgeFor;      // how long the pointer has been away from it / on the bottom edge under it
    float holdFor = 2.5f;        // shown at least this long whatever the pointer does (just started, a setting changed)

    /// <summary>A full-screen program is in front: the bottom edge is its, and doesn't bring the Dock back.</summary>
    public bool Fullscreen { get; set; }

    /// <summary>Something is away from its place (falling, gone, coming back, peeking; or coming back as hiding was turned off).</summary>
    bool Lowered => !body.Home || !scene.Home || slots.Any(s => !s.Fall.Home);

    /// <summary>Something of the Dock falls, bounces or comes back this frame (the shell keeps its other chores out of the way meanwhile).</summary>
    public bool HidingMoves { get; private set; }

    /// <summary>
    /// The apps' icons made small once, at the size they're drawn, for as long as they're off their places: a falling
    /// icon is then a small copy turned each frame. Scaling the full 256-pixel icons down with the high-quality filter,
    /// twenty of them every frame, took most of a frame next to a game (live, first falls after a start: about 100
    /// frames a second and 4.5 ms of work a frame; with copies, 120-130 and 3.5 ms).
    /// </summary>
    readonly Dictionary<Vortice.Direct2D1.ID2D1Bitmap1, (int Px, Vortice.Direct2D1.ID2D1Bitmap1 Copy)> fallPictures = new();

    /// <summary>Makes the small copies the falling icons need (between frames: from Tick, as soon as anything is away from its place).</summary>
    void PrepareFallPictures()
    {
        int px = Math.Max(8, (int)MathF.Ceiling(Icon));
        var used = new HashSet<Vortice.Direct2D1.ID2D1Bitmap1>();
        foreach (var s in slots)
        {
            if (s.Kind is not (Kind.App or Kind.Extra) || Ctx.Icons.Get(IconKey(s) ?? "") is not { } picture) continue;
            used.Add(picture);
            if (fallPictures.TryGetValue(picture, out var have) && have.Px == px) continue;
            have.Copy?.Dispose();
            fallPictures[picture] = (px, Ctx.Canvas.SmallCopy(picture, px, px));
        }
        if (fallPictures.Count > used.Count + 8)   // apps long gone: their copies go
            foreach (var gone in fallPictures.Keys.Where(k => !used.Contains(k)).ToList())
            {
                fallPictures[gone].Copy.Dispose();
                fallPictures.Remove(gone);
            }
    }

    /// <summary>The small copy of a falling icon's picture, or the picture itself if there's none.</summary>
    Vortice.Direct2D1.ID2D1Bitmap1 FallPicture(Vortice.Direct2D1.ID2D1Bitmap1 picture) =>
        fallPictures.TryGetValue(picture, out var have) ? have.Copy : picture;

    /// <summary>Everything is off the screen: the Dock's window isn't shown at all.</summary>
    bool AllGone
    {
        get
        {
            if (!Set.AutoHide || up || !body.Gone(BodyFull)) return false;
            float full = IconFull;
            return slots.All(s => s.Fall.Gone(full));
        }
    }

    /// <summary>The ice and animals are off the screen (their window isn't shown).</summary>
    public bool SceneGone => Set.AutoHide && scene.Gone(SceneFull);

    /// <summary>How far the ice and its animals are below their place.</summary>
    public float SceneDrop => scene.Y;

    /// <summary>The ice's window is redrawn with the scene somewhere else every frame: its region must keep up.</summary>
    public bool SceneMoving => !scene.Home;

    public override bool QuickRegion => Lowered;

    /// <summary>Gravity, pixels a second per second: slow motion (an icon falls off from 74 px up in about 0.55 s, and bounces for 2 s more).</summary>
    float Gravity => 1300 * S;
    /// <summary>How far the slab must fall to be gone (its top past the bottom edge, its edge light too).</summary>
    float BodyFull => Ctx.Height - RestDock.Y + (Iced ? IceGap : 0) + 16 * S;
    /// <summary>How far an icon must fall to be gone, turned any way, with its glow and the bounce it may have: where its floor is.</summary>
    float IconFull => Ctx.Height - (IconsBottom(RestDock) - Icon) + Icon * 0.45f + 16 * S;
    /// <summary>
    /// The lowest bounce off that floor worth making: one that brings the icon's top 0.3 of its size over the bottom edge
    /// (from <see cref="IconFull"/>, its top is 0.45 of its size and 16 px under the edge). A lower one would show only a
    /// corner flicking up, or nothing while the window stays up for it; the icon stops on the floor instead.
    /// </summary>
    float IconStill => Icon * 0.75f + 16 * S;
    /// <summary>How far the ice and animals must fall: the top of the tallest animal's fright past the edge.</summary>
    float SceneFull => Ctx.Height - rink.SceneBounds.Y + 8 * S;

    /// <summary>Somewhere between 0 and 1 for each icon, always the same for it: its own head start, hop, bounce and spin.</summary>
    static float Hash(string key, int salt)
    {
        uint h = 2166136261u ^ (uint)salt * 16777619u;
        foreach (char ch in key) h = (h ^ ch) * 16777619u;
        h ^= h >> 15;
        h *= 2246822519u;
        h ^= h >> 13;
        return (h & 0xFFFF) / 65535f;
    }

    /// <summary>
    /// An icon's faller made ready to bounce: its own springiness (some bounce higher than others; all of them come back
    /// whole over the edge once), its size for the spin. Text (the status readings) bounces upright: turned, it can't be read.
    /// </summary>
    Faller Ball(Slot s)
    {
        s.Fall.Restitution = 0.76f + 0.07f * Hash(s.Key, 5);
        s.Fall.Radius = Upright(s) ? 0 : Icon / 2;
        return s.Fall;
    }

    /// <summary>Doesn't turn as it falls and bounces: the status readings and the clock.</summary>
    static bool Upright(Slot s) => s.Kind == Kind.Status;

    /// <summary>
    /// Shows the Dock for a while if it's hidden (a setting just changed, so the change can be seen); the
    /// pointer then sends it away as usual.
    /// </summary>
    public void Peek(float seconds = 2)
    {
        if (!Set.AutoHide || Fullscreen) return;
        holdFor = MathF.Max(holdFor, seconds);
        Dirty = true;
    }

    /// <summary>Hidden: an icon asking for attention pokes up over the bottom edge for a moment, bouncing.</summary>
    void PeekIcon(Slot s)
    {
        if (!Set.AutoHide || up || Fullscreen) return;
        s.PeekFor = PeekTime;
        Dirty = true;
    }

    /// <summary>Moves everything that hides; true while anything moves.</summary>
    bool TickHiding(float dt)
    {
        if (!Set.AutoHide)
        {
            // Off (or just turned off): everything comes back to its place.
            if (!up) { up = true; Bring(Ctx.Width / 2f); }
            holdFor = 0;
        }
        else
        {
            holdFor = MathF.Max(0, holdFor - dt);
            bool want = Wanted(dt);
            if (want != up)
            {
                up = want;
                if (up) Bring(edgeFor > 0 ? Ctx.Cursor.X : RestDock.CenterX);
                else FallOff();
            }
        }
        float g = Gravity, full = IconFull, still = IconStill;
        bool moving = body.Step(dt, g, BodyFull);
        foreach (var s in slots)
        {
            if (!s.Placed)
            {
                s.Placed = true;
                if (!up) s.Fall.Away(full);   // came while the Dock was away: it isn't seen arriving
            }
            if (s.PeekFor > 0)
            {
                // Poking up: the top of the icon over the edge, then back down when its time is up.
                s.PeekFor -= dt;
                if (up) s.PeekFor = 0;
                else if (s.PeekFor <= 0 || !s.Alert) { s.PeekFor = 0; Ball(s).Fall(0, 0); }
                else s.Fall.Rise(0, Ctx.Height - Icon * 0.62f - (IconsBottom(RestDock) - Icon));
                moving = true;
            }
            moving |= s.Fall.Step(dt, g, full, still);
        }
        moving |= scene.Step(dt, g, SceneFull);
        if (moving) Dirty = true;
        return moving;
    }

    /// <summary>Whether the Dock should be on the screen now.</summary>
    bool Wanted(float dt)
    {
        if (Fullscreen) { edgeFor = 0; awayFor = 0; return false; }   // a game in front: the edge is its own
        var rest = RestDock;
        var p = Ctx.Cursor;
        if (!up)
        {
            float reach = 80 * S;
            bool edge = p.Y >= Ctx.Height - 2 && p.X >= rest.X - reach && p.X <= rest.Right + reach;
            edgeFor = edge ? edgeFor + dt : 0;
            return edgeFor >= RevealAfter || holdFor > 0;
        }
        edgeFor = 0;
        bool near = p.X >= rest.X - 24 * S && p.X <= rest.Right + 24 * S && p.Y >= rest.Y - Grow - 24 * S;
        if (near || Busy || holdFor > 0) { awayFor = 0; return true; }
        awayFor += dt;
        return awayFor < HideAfter;
    }

    /// <summary>The Dock is in use without the pointer on it: something of its own is open, an icon held, the Dock dragged.</summary>
    bool Busy => dragging || movingDock || pressed || picking is not null || Ctx.MenuOpen()
        || Ctx.OpenPanel is "tray" or "dock" || (Ctx.StatusInDock && Ctx.OpenPanel is not null)
        || Ctx.Preview?.IsOpen == true || Folders?.Group is not null;

    /// <summary>
    /// Off the screen: the slab drops first, as if the floor gave way; each icon a beat after it with a hop, thrown
    /// a little sideways (the outer ones outward, so they spread) and turning the way it goes; the animals with a fright.
    /// </summary>
    void FallOff()
    {
        awayFor = 0;
        float hopBody = 3 * S;
        body.Fall(0, Throw(hopBody));
        var rest = RestDock;
        float half = MathF.Max(1, rest.W / 2);
        for (int i = 0; i < slots.Count; i++)
        {
            var s = slots[i];
            s.PeekFor = 0;
            float from = (BaseCenter(i) - rest.CenterX) / half;
            float way = MathF.Abs(from) > 0.15f ? MathF.Sign(from) : Hash(s.Key, 6) < 0.5f ? -1 : 1;
            Ball(s).Fall(0.015f + 0.07f * Hash(s.Key, 1), Throw((4 + 5 * Hash(s.Key, 2)) * S),
                way * (20 + 45 * Hash(s.Key, 7)) * S, Upright(s) ? 0 : way * (1.2f + 1.8f * Hash(s.Key, 8)));
        }
        if (rink.HasAnimals && !scene.Down) rink.Fright();
        scene.Fall(0.05f, 0);   // the ground goes from under the animals: no hop, they drop with it, a fright on their faces
        Log.Write("dock: hiding");
    }

    /// <summary>
    /// Back up: the icons first, in a wave spreading from <paramref name="fromX"/> (where the pointer came in), the slab a
    /// beat behind them, as the fall run backwards: they ride up on it rather than come up from under it.
    /// </summary>
    void Bring(float fromX)
    {
        body.Rise(0.025f);
        for (int i = 0; i < slots.Count; i++)
        {
            var s = slots[i];
            s.PeekFor = 0;
            s.Fall.Rise(MathF.Min(0.035f, MathF.Abs(BaseCenter(i) - fromX) / (9000 * S)));
        }
        scene.Rise(0.035f);
        Dirty = true;
        Log.Write("dock: showing");
    }

    /// <summary>The upward speed that throws something <paramref name="height"/> pixels up under <see cref="Gravity"/>.</summary>
    float Throw(float height) => MathF.Sqrt(2 * Gravity * MathF.Max(0, height));

    /// <summary>Where icon <paramref name="i"/> is drawn now: its place, moved by its alert bounce and by its fall (not turned).</summary>
    Box FallenIcon(int i) => IconBox(i).Offset(slots[i].Fall.X, slots[i].Fall.Y + slots[i].Bounce.Value * Icon);

    /// <summary>An icon this far down is off the screen even turned 45°.</summary>
    bool BelowScreen(Box icon) => icon.Y - icon.H * 0.25f >= Ctx.Height;

    /// <summary>
    /// While anything is away from its place, the window region is what's on the screen of each thing drawn: the slab,
    /// and each icon with its dot and shadow, turned any way, with room for a frame or two of movement, so nothing is cut
    /// off on the way and the rest of the bottom of the screen still takes its clicks (an icon poking up over the edge
    /// covers only itself). Null when nothing is away (the usual region).
    /// </summary>
    List<Box>? MovingAreas()
    {
        if (!Lowered) return null;
        var areas = new List<Box>();
        var home = DockBox;
        var slab = home.Offset(0, body.Y);
        float lead = 10 * S + MathF.Abs(body.Velocity) * 0.04f;
        if (slab.Y < Ctx.Height) areas.Add(new Box(slab.X - 4 * S, slab.Y - lead, slab.W + 8 * S, slab.H + 2 * lead));
        for (int i = 0; i < slots.Count; i++)
        {
            var s = slots[i];
            var icon = FallenIcon(i);
            if (BelowScreen(icon)) continue;
            float room = 10 * S + Icon * 0.3f + MathF.Abs(s.Fall.Velocity) * 0.04f;
            float side = 8 * S + Icon * 0.22f + MathF.Abs(s.Fall.VelocityX) * 0.04f;
            float bottom = MathF.Max(icon.Bottom, IconsBottom(home.Offset(0, s.Fall.Y)) + PadY);   // its dot and shadow under it
            areas.Add(new Box(icon.X - side, icon.Y - room, icon.W + 2 * side, bottom - icon.Y + 2 * room));
        }
        if (areas.Count == 0) areas.Add(new Box(home.X, Ctx.Height - 1, 1, 1));
        return areas;
    }

    /// <summary>The right-click menu's item turning hiding on or off.</summary>
    (string?, Action?) HideItem() => (Set.AutoHide ? Strings.AutoHideOff : Strings.AutoHideOn, () =>
    {
        Set.AutoHide = !Set.AutoHide;
        awayFor = 0;
        Ctx.Store.Save();
        Ctx.ApplySettings(true);
    });

    /// <summary>
    /// For a picture of the Dock falling (diagnostics): everything as it is <paramref name="seconds"/> after it started to
    /// fall. Returns when everything had stopped (seconds), or -1 if something still moves.
    /// </summary>
    public float PreviewFall(float seconds)
    {
        Set.AutoHide = true;
        holdFor = 0;
        up = false;
        FallOff();
        const float Step = 1 / 120f;
        float g = Gravity, full = IconFull, still = IconStill, stopped = -1;
        for (float t = 0; t < seconds; t += Step)
        {
            bool moving = body.Step(Step, g, BodyFull) | scene.Step(Step, g, SceneFull);
            foreach (var s in slots) { s.Placed = true; moving |= s.Fall.Step(Step, g, full, still); }
            if (!moving && stopped < 0) stopped = t;
        }
        PrepareFallPictures();
        Dirty = true;
        return stopped;
    }

    /// <summary>For a picture of the hidden Dock with a running app asking for attention (diagnostics): <paramref name="seconds"/> after it asked.</summary>
    public void PreviewPeek(float seconds)
    {
        Set.AutoHide = true;
        holdFor = 0;
        up = false;
        body.Away(BodyFull);
        foreach (var s in slots) { s.Placed = true; s.Fall.Away(IconFull); }
        scene.Away(SceneFull);
        if (slots.FirstOrDefault(s => s.App is { Running: true }) is { } asking)
        {
            asking.Alert = true;
            asking.Bounce.Kick(-8);
            PeekIcon(asking);
        }
        const float Step = 1 / 120f;
        for (float t = 0; t < seconds; t += Step)
        {
            TickHiding(Step);
            foreach (var s in slots) s.Bounce.Step(Step);
        }
        Dirty = true;
    }

    /// <summary>For a picture of the Dock coming back (diagnostics): <paramref name="seconds"/> after the pointer touched the edge at <paramref name="fromX"/>.</summary>
    public void PreviewRise(float seconds, float fromX)
    {
        Set.AutoHide = true;
        float g = Gravity, full = IconFull, still = IconStill;
        up = false;
        body.Away(BodyFull);
        foreach (var s in slots) { s.Placed = true; s.Fall.Away(full); }
        scene.Away(SceneFull);
        up = true;
        Bring(fromX);
        const float Step = 1 / 120f;
        for (float t = 0; t < seconds; t += Step)
        {
            body.Step(Step, g, BodyFull);
            foreach (var s in slots) s.Fall.Step(Step, g, full, still);
            scene.Step(Step, g, SceneFull);
        }
        Dirty = true;
    }
}
