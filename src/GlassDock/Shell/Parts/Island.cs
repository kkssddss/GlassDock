using System.Numerics;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using GlassDock.SystemInfo;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// The Dynamic Island, made of clear glass: with nothing going on it is a small glass
/// ball that hops now and then; for what's going on it morphs into a capsule, like on
/// an iPhone: what's playing (cover and an equalizer; hover for a card with controls),
/// a timer, volume, mute, a new audio device, or a short message. Text on it turns
/// dark when the glass is light. It can be dragged anywhere; right-click to send it back or turn it off.
/// </summary>
public sealed class Island : ShellPart
{
    enum Mode { Idle, Media, Volume, Notice, Timer }
    enum Button { None, Previous, PlayPause, Next, Open }

    readonly MediaSession media;
    Spring width, height, reveal, contentIn;
    Mode mode, drawnMode;
    bool hovered, expanded;
    double hoverSince;
    float volume;
    bool muted;
    DateTime volumeUntil, noticeUntil;
    string notice = "";
    ID2D1Bitmap1? art;
    Pixels? artSource;
    float time;
    int mediaVersion = -1;
    Button hoverButton;

    // dragging
    bool pressed, dragged;
    Vector2 pressAt, pressOffset;
    // the idle ball's hop: height above its rest, speed, time to the next one, and its squash
    float hopY, hopV, hopTimer = 4;
    Spring squash = new(0, 0.24f, 0.32f, 0.001f);
    readonly Random random = new();

    public Island(ShellContext ctx, MediaSession media) : base(ctx)
    {
        this.media = media;
        width = new Spring(0, 0.45f, 0.74f, 0.1f);
        height = new Spring(0, 0.45f, 0.74f, 0.1f);
        reveal = new Spring(0, 0.3f, 0.9f, 0.002f);
        contentIn = new Spring(1, 0.28f, 1f, 0.002f);
    }

    /// <summary>True while the capsule is on screen.</summary>
    public bool Showing => reveal.Value > 0.02f || reveal.Target > 0;

    AppearanceSettings A => Ctx.Config.Appearance;
    float CompactH => 38 * S;
    float BallD => 22 * S;
    float HopHeight => MathF.Min(16 * S, Home.Y);
    float Gravity => 1100 * S;

    /// <summary>Top center of the capsule; by default centered just under the top bar.</summary>
    Vector2 Home => new(
        Math.Clamp(Ctx.Width / 2f + A.IslandX * S, 220 * S, Ctx.Width - 220 * S),
        Math.Clamp(TopBar.Height(S) + 6 * S + A.IslandY * S, 0, Ctx.Height - 260 * S));

    public override Box Bounds => new(Home.X - 250 * S, Home.Y - 24 * S, 500 * S, 262 * S);
    // Turned off from its right-click menu or in Settings, General.
    public override bool Visible => A.Island && Showing;

    /// <summary>The glass this frame: lifted by the hop, squashed on landing (bottom kept on the ground).</summary>
    Box Pill
    {
        get
        {
            float w = width.Value, h = height.Value, sq = squash.Value;
            float sw = w * (1 + sq), sh = h * (1 - sq);
            return new Box(Home.X - sw / 2, Home.Y + h - sh - hopY, sw, sh);
        }
    }
    Box TargetPill => new(Home.X - width.Target / 2, Home.Y, width.Target, height.Target);

    // The window region also clips drawing and only follows at 20 Hz, so it covers
    // where the capsule is going as well as where it is: growing never gets cut off.
    public override IEnumerable<Box> HitAreas
    {
        get
        {
            Box a = Pill, b = TargetPill;
            float x = MathF.Min(a.X, b.X), y = MathF.Min(a.Y, b.Y);
            if (HopComing) y = MathF.Min(y, Home.Y - HopHeight - 4 * S);   // room for the hop, set before it starts
            return [new Box(x, y, MathF.Max(a.Right, b.Right) - x, MathF.Max(a.Bottom, b.Bottom) - y).Inflate(3 * S)];
        }
    }

    /// <summary>For offscreen screenshots: show the large media card (or a message when nothing plays).</summary>
    public void Preview()
    {
        if (media.Current is null) ShowNotice(Strings.IslandPreview);
        else { expanded = true; hovered = true; }
    }

    public void ShowVolume(float level, bool isMuted)
    {
        volume = level;
        muted = isMuted;
        volumeUntil = DateTime.Now.AddSeconds(1.6);
        Dirty = true;
    }

    public void ShowNotice(string text)
    {
        notice = text;
        noticeUntil = DateTime.Now.AddSeconds(5);
        Dirty = true;
    }

    // ---------- state ----------

    void UpdateMode()
    {
        var now = DateTime.Now;
        var np = media.Current;
        bool hasMedia = np is not null && np.Title.Length > 0 && (np.Playing || expanded);
        mode = now < noticeUntil ? Mode.Notice : now < volumeUntil ? Mode.Volume : Ctx.TimerEnd is not null ? Mode.Timer
            : hasMedia ? Mode.Media : Mode.Idle;
        if (mode != Mode.Media) expanded = false;

        float w, h = CompactH;
        switch (mode)
        {
            case Mode.Idle: w = h = BallD; break;
            case Mode.Notice: w = Math.Min(480 * S, Ctx.Canvas.Measure(notice, 13.5f * S) + 64 * S); break;
            case Mode.Volume: w = 200 * S; break;
            case Mode.Timer: w = 170 * S; break;
            default:
                w = expanded ? 420 * S : 170 * S;
                h = expanded ? 186 * S : CompactH;
                break;
        }
        if (hovered && !expanded && !pressed)   // a little "breath" under the pointer
        {
            if (mode == Mode.Idle) { w += 4 * S; h += 4 * S; }
            else { w += 12 * S; h += 4 * S; }
        }
        width.Target = w;
        height.Target = h;
        reveal.Target = mode != Mode.Idle || A.IslandAlways ? 1 : 0;
        if (width.Value == 0) { width.Snap(BallD); height.Snap(BallD); }
        if (mode != drawnMode)
        {
            // New content fades in while the capsule reshapes instead of popping in at the old size.
            drawnMode = mode;
            contentIn.Snap(0);
            contentIn.Target = 1;
        }
    }

    public override bool Tick(float dt)
    {
        if (!A.Island) return false;
        time += dt;
        if (media.Version != mediaVersion)
        {
            mediaVersion = media.Version;
            if (media.Current?.Art != artSource)
            {
                artSource = media.Current?.Art;
                art?.Dispose();
                art = artSource is null ? null : Ctx.Canvas.CreateBitmap(artSource);
            }
            Dirty = true;
        }
        if (hovered && !pressed && mode == Mode.Media && !expanded && Ctx.Now.TimeOfDay.TotalSeconds - hoverSince > 0.3)
            expanded = true;
        UpdateMode();
        bool moving = width.Step(dt) | height.Step(dt) | reveal.Step(dt) | contentIn.Step(dt);
        moving |= Hop(dt);
        bool live = mode is Mode.Volume or Mode.Notice or Mode.Timer || (mode == Mode.Media && media.Current?.Playing == true);
        return moving || live;   // the equalizer and countdown keep moving
    }

    /// <summary>A hop is about to start or under way (the window region makes room above the ball).</summary>
    bool HopComing => hopY > 0 || hopV != 0 || (BallResting && hopTimer < 0.25f);
    bool BallResting => mode == Mode.Idle && reveal.Target > 0 && !hovered && !pressed && width.AtRest && height.AtRest;

    /// <summary>
    /// Every several seconds the resting ball hops: up and down under gravity, a smaller
    /// second bounce, stretched on take-off and squashed on landing. Nothing moves in between.
    /// </summary>
    bool Hop(float dt)
    {
        if (hopY == 0 && hopV == 0)
        {
            if (!BallResting) { hopTimer = MathF.Max(hopTimer, 2); return squash.Step(dt); }
            hopTimer -= dt;
            if (hopTimer > 0) return squash.Step(dt);
            hopTimer = 7 + 9 * random.NextSingle();
            hopV = MathF.Sqrt(2 * Gravity * HopHeight);
            squash.Kick(-2.2f);   // stretched as it leaves the ground
        }
        hopV -= Gravity * dt;
        hopY += hopV * dt;
        if (hopY <= 0)
        {
            float impact = -hopV;
            hopY = 0;
            hopV = impact * 0.38f;
            squash.Kick(impact / Gravity * 7);   // flattened by the landing, then wobbles back
            if (hopV < 45 * S) hopV = 0;
        }
        squash.Step(dt);
        return true;
    }

    // ---------- drawing ----------

    public override void CollectGlass(List<GlassShape> shapes)
    {
        var p = Pill;
        if (p.W < 1) return;
        // Clear glass: as clear as the Dock while it's a ball, frosted like a panel once it
        // carries text. No drop shadow: the window region hugs the glass, so a shadow
        // would be cut off into a grey box.
        float k = Content;
        var clear = GlassStyle.Clear(S);
        var panel = GlassStyle.Panel(S);
        var style = clear with
        {
            Frost = clear.Frost + (panel.Frost - clear.Frost) * k,
            Tint = Vector4.Lerp(clear.Tint, panel.Tint, k),
            Legibility = k,
            ShadowOpacity = 0,
            ShadowSize = 0,
            Opacity = Math.Clamp(reveal.Value, 0, 1),
        };
        shapes.Add(GlassShape.Create(p.X, p.Y, p.W, p.H, MathF.Min(MathF.Min(p.H, p.W) / 2, 40 * S), style));
    }

    /// <summary>0 while the glass is the ball, 1 once it has grown into a capsule that carries content.</summary>
    float Content => Math.Clamp((height.Value - BallD) / (CompactH - BallD), 0, 1);

    public override void Draw(Canvas c)
    {
        var p = Pill;
        if (p.W < 1 || mode == Mode.Idle && Content < 0.05f) return;
        c.Opacity = Math.Clamp(reveal.Value * 1.3f - 0.3f, 0, 1) * Math.Clamp(contentIn.Value, 0, 1);
        c.DarkInk = Ink.IsLight(GlassBrightness(p, GlassStyle.Panel(S).Tint.W, Content));
        // Text glides with the capsule instead of hopping between pixels.
        c.Moving = !width.AtRest || !height.AtRest || !contentIn.AtRest;
        bool tall = p.H > CompactH + 24 * S;
        var line = new Box(p.X, p.Y, p.W, Math.Min(p.H, CompactH + (hovered && !tall ? 4 * S : 0)));

        switch (mode)
        {
            case Mode.Notice:
                c.Text(notice, p.X + 18 * S, line.Y, p.W - 36 * S, line.H, 13.5f * S, Ink.Primary, align: TextAlignment.Center, shadow: false);
                break;
            case Mode.Volume:
            {
                Glyphs.Speaker(c, p.X + 26 * S, line.CenterY, 15 * S, muted, Ink.Primary, S);
                var track = new Box(p.Right - 96 * S, line.CenterY - 3 * S, 76 * S, 6 * S);
                c.FillRoundRect(track.X, track.Y, track.W, track.H, 3 * S, new Color4(1, 1, 1, 0.25f));
                c.FillRoundRect(track.X, track.Y, Math.Max(track.H, track.W * (muted ? 0 : volume)), track.H, 3 * S, Ink.Primary);
                break;
            }
            case Mode.Timer when Ctx.TimerEnd is DateTime end:
            {
                var left = end - DateTime.Now;
                if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                float frac = Ctx.TimerLength.TotalSeconds > 0 ? (float)(left.TotalSeconds / Ctx.TimerLength.TotalSeconds) : 0;
                var center = new Vector2(p.X + 26 * S, line.CenterY);
                c.Arc(center, 9 * S, -90, 269.9f, new Color4(1, 0.62f, 0.04f, 0.3f), 2.8f * S);
                if (frac > 0.003f) c.Arc(center, 9 * S, -90, -90 + 360 * frac, Ink.Orange, 2.8f * S);
                c.Text(left.TotalHours >= 1 ? left.ToString(@"h\:mm\:ss") : left.ToString(@"m\:ss"), p.Right - 84 * S, line.Y, 66 * S, line.H, 14 * S, Ink.Orange, FontWeight.SemiBold, TextAlignment.Trailing, shadow: false);
                break;
            }
            case Mode.Media when !tall:
            {
                float size = 26 * S;
                if (art is not null) c.Image(art, p.X + 9 * S, line.CenterY - size / 2, size, size);
                else c.FillRoundRect(p.X + 9 * S, line.CenterY - size / 2, size, size, 7 * S, Ink.Fill);
                Equalizer(c, p.Right - 34 * S, line.CenterY, 20 * S, 14 * S, media.Current?.Playing == true);
                break;
            }
            case Mode.Media:
                DrawExpandedMedia(c, p);
                break;
        }
        c.Moving = false;
        c.DarkInk = false;
        c.Opacity = 1;
    }

    void DrawExpandedMedia(Canvas c, Box p)
    {
        var np = media.Current;
        if (np is null) return;
        float pad = 18 * S, size = 84 * S;
        var cover = new Box(p.X + pad, p.Y + pad, size, size);
        if (art is not null) c.Image(art, cover.X, cover.Y, cover.W, cover.H);
        else c.FillRoundRect(cover.X, cover.Y, cover.W, cover.H, 14 * S, Ink.Fill);
        float tx = cover.Right + 16 * S, tw = p.Right - pad - tx - 34 * S;
        c.Text(np.Title, tx, cover.Y + 12 * S, tw, 26 * S, 16 * S, Ink.Primary, FontWeight.SemiBold, shadow: false);
        c.Text(np.Artist, tx, cover.Y + 42 * S, tw, 22 * S, 13 * S, Ink.Secondary, shadow: false);
        Equalizer(c, p.Right - pad - 16 * S, cover.Y + 24 * S, 20 * S, 16 * S, np.Playing);

        var bar = new Box(p.X + pad, cover.Bottom + 16 * S, p.W - 2 * pad, 5 * S);
        float frac = np.Duration.TotalSeconds > 0 ? (float)(np.Position.TotalSeconds / np.Duration.TotalSeconds) : 0;
        c.FillRoundRect(bar.X, bar.Y, bar.W, bar.H, bar.H / 2, new Color4(1, 1, 1, 0.22f));
        c.FillRoundRect(bar.X, bar.Y, Math.Max(bar.H, bar.W * Math.Clamp(frac, 0, 1)), bar.H, bar.H / 2, Ink.Primary);
        if (np.Duration.TotalSeconds > 0)
        {
            c.Text(Format(np.Position), bar.X, bar.Bottom + 3 * S, 70 * S, 16 * S, 11 * S, Ink.Secondary, shadow: false);
            c.Text("-" + Format(np.Duration - np.Position), bar.Right - 70 * S, bar.Bottom + 3 * S, 70 * S, 16 * S, 11 * S, Ink.Secondary, align: TextAlignment.Trailing, shadow: false);
        }

        foreach (var b in new[] { Button.Previous, Button.PlayPause, Button.Next })
        {
            var box = ButtonBox(b);
            if (hoverButton == b) c.FillCircle(box.CenterX, box.CenterY, box.W / 2, Ink.Hover);
            float cx = box.CenterX, cy = box.CenterY, k = 8 * S;
            switch (b)
            {
                case Button.PlayPause when np.Playing:
                    c.FillRoundRect(cx - k * 0.8f, cy - k, k * 0.55f, 2 * k, 1.5f * S, Ink.Primary);
                    c.FillRoundRect(cx + k * 0.25f, cy - k, k * 0.55f, 2 * k, 1.5f * S, Ink.Primary);
                    break;
                case Button.PlayPause:
                    Triangle(c, cx - k * 0.6f, cy, k * 1.6f, k, Ink.Primary);
                    break;
                case Button.Previous:
                    Triangle(c, cx + k * 0.1f, cy, -k * 1.1f, k * 0.8f, Ink.Primary);
                    Triangle(c, cx + k * 1.1f, cy, -k * 1.1f, k * 0.8f, Ink.Primary);
                    break;
                case Button.Next:
                    Triangle(c, cx - k * 1.1f, cy, k * 1.1f, k * 0.8f, Ink.Primary);
                    Triangle(c, cx - k * 0.1f, cy, k * 1.1f, k * 0.8f, Ink.Primary);
                    break;
            }
        }
    }

    static string Format(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    static void Triangle(Canvas c, float x, float cy, float w, float h, Color4 color) =>
        c.FillPolygon([new Vector2(x, cy - h), new Vector2(x + w, cy), new Vector2(x, cy + h)], color);

    /// <summary>Four bars bouncing like a music visualizer (still when paused).</summary>
    void Equalizer(Canvas c, float cx, float cy, float w, float h, bool playing)
    {
        float bw = w / 7;
        for (int i = 0; i < 4; i++)
        {
            float level = playing ? 0.35f + 0.65f * MathF.Abs(MathF.Sin(time * (5.3f + i * 1.7f) + i * 1.3f)) : 0.25f;
            float bh = h * level;
            c.FillRoundRect(cx - w / 2 + i * bw * 2, cy - bh / 2, bw, bh, bw / 2, new Color4(0.37f, 0.9f, 0.55f, 1));
        }
    }

    // ---------- input ----------

    Box ButtonBox(Button b)
    {
        var p = Pill;
        float y = p.Bottom - 30 * S, cx = p.CenterX;
        return b switch
        {
            Button.Previous => new Box(cx - 76 * S - 18 * S, y - 18 * S, 36 * S, 36 * S),
            Button.PlayPause => new Box(cx - 18 * S, y - 18 * S, 36 * S, 36 * S),
            Button.Next => new Box(cx + 76 * S - 18 * S, y - 18 * S, 36 * S, 36 * S),
            _ => default,
        };
    }

    Button HitButton(Vector2 p)
    {
        if (!expanded) return Button.None;
        foreach (var b in new[] { Button.Previous, Button.PlayPause, Button.Next })
            if (ButtonBox(b).Contains(p)) return b;
        return new Box(Pill.X, Pill.Y, Pill.W, 110 * S).Contains(p) ? Button.Open : Button.None;
    }

    public override void OnPointerMove(Vector2 p)
    {
        if (pressed)
        {
            if (!dragged && Vector2.Distance(p, pressAt) > 5 * S) { dragged = true; expanded = false; }
            if (dragged)
            {
                var off = pressOffset + (p - pressAt) / S;
                A.IslandX = off.X;
                A.IslandY = MathF.Max(0, off.Y);
                Dirty = true;
            }
            return;
        }
        if (!hovered) { hovered = true; hoverSince = Ctx.Now.TimeOfDay.TotalSeconds; }
        var b = HitButton(p);
        if (b != hoverButton) hoverButton = b;
        Dirty = true;
    }

    public override void OnPointerLeave()
    {
        if (pressed) return;
        hovered = false;
        expanded = false;
        hoverButton = Button.None;
        Dirty = true;
    }

    public override bool OnPointerDown(Vector2 p)
    {
        pressed = true;
        dragged = false;
        pressAt = p;
        pressOffset = new Vector2(A.IslandX, A.IslandY);
        return true;   // keep the mouse while dragging
    }

    public override void OnPointerUp(Vector2 p)
    {
        bool wasDrag = dragged;
        pressed = dragged = false;
        if (wasDrag) { Ctx.Store.Save(); Dirty = true; return; }
        switch (HitButton(p))
        {
            case Button.Previous: media.Previous(); break;
            case Button.PlayPause: media.PlayPause(); break;
            case Button.Next: media.Next(); break;
            case Button.Open:
                if (media.Current?.AppId is { Length: > 0 } id) AppLauncher.Open(@"shell:AppsFolder\" + id);
                break;
            default:
                if (mode == Mode.Media) expanded = !expanded;
                break;
        }
        Dirty = true;
    }

    public override void OnRightClick(Vector2 p) =>
        Ctx.ShowMenu([(Strings.IslandToCenter, () => { A.IslandX = 0; A.IslandY = 0; Ctx.Store.Save(); Dirty = true; }),
            (Strings.IslandOff, TurnOff), (null, null)]);

    /// <summary>Off until turned on again in Settings, General.</summary>
    void TurnOff()
    {
        A.Island = false;
        hovered = expanded = pressed = dragged = false;
        hoverButton = Button.None;
        Ctx.Store.Save();
        Dirty = true;
    }
}
