using System.Numerics;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using GlassDock.Native;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// The desktop's folders as cards tucked into an edge of the screen (the left one unless moved), each a folder, like
/// sticky notes docked at the edge: only each card's label strip shows, a little tilted, each card overlapping the
/// one before. The pointer coming near lifts the cards nearest it a little further out; the pointer on one brings its
/// folder out at once, from behind the cards and beside them, never over them, so every other card can still be
/// pointed at (five to a row, more rows below, the wheel scrolls what doesn't fit). A folder in it comes out beyond it
/// the same way, and so on, a few at most (the first go back to their strips when there are more, or no room).
/// Everything stays out while the pointer is anywhere near (a wide margin round what's out, and the gaps between) and
/// goes back a moment after it has left; a click on a card keeps it out until something else is clicked.
///
/// Set so, all the cards stay tucked into a thin bar with a dash of each one's colour, and fan out one after another
/// when the pointer reaches it. Under the cards: + makes a folder of the user's own (files dropped on it go in; the
/// sorting never moves them), and a handle that drags the cards along the edge or onto another one, and opens their
/// menu on a click. A file made or put on the desktop shows where it went: its card comes out a little for a few
/// seconds with a red dot on it (until it is opened), and the file is first in it, with a dot of its own. Nothing is
/// drawn while nothing moves.
/// </summary>
public sealed class EdgeFolders : ShellPart
{
    /// <summary>The cards' colours: soft, and clearly different from each other.</summary>
    public static readonly Color4[] Colors =
    [
        new(0.64f, 0.79f, 0.98f, 1),   // blue
        new(0.62f, 0.88f, 0.74f, 1),   // green
        new(0.80f, 0.74f, 0.97f, 1),   // purple
        new(0.98f, 0.85f, 0.47f, 1),   // yellow
        new(0.98f, 0.70f, 0.77f, 1),   // pink
        new(1.00f, 0.76f, 0.56f, 1),   // orange
        new(0.57f, 0.87f, 0.88f, 1),   // teal
        new(0.82f, 0.91f, 0.56f, 1),   // lime
    ];
    static readonly Color4 Ink = new(0.09f, 0.09f, 0.11f, 0.92f);          // titles and names on a card
    static readonly Color4 InkSoft = new(0.09f, 0.09f, 0.11f, 0.55f);

    static Color4 Alpha(Color4 c, float a) => new(c.R, c.G, c.B, a);

    enum Kind { Folder, Plus, Handle }

    /// <summary>A card at the edge (a folder), or one of the two round buttons under them.</summary>
    sealed class Tab(Kind kind, string name)
    {
        public readonly Kind Kind = kind;
        public string Name = name;
        public List<DesktopItem> Items = [];
        public CustomFolder? Custom;
        public int Color;
        public float Tilt;                                     // radians, its own (a card isn't put in quite straight)
        public float Stair;                                    // each card a little further out than the one before
        public Spring Out = new(0, 0.46f, 0.88f, 0.002f);     // 0 tucked into the edge, 1 out
        public Spring Lift = new(0, 0.30f, 0.95f, 0.002f);    // the pointer near: a little further out
        public Spring Start = new(0, 0.46f, 0.95f, 0.05f);    // where along the edge its card starts
        public bool Placed;
        public float Len;                                      // along the edge, the part not under the next card
        public bool Fresh;                                     // something new went in since it was last out
        public long NudgeUntil;                                // out a little until then (Environment.TickCount64), to show where that went
        public float Wait;                                     // fanning out (or in) one after another: time before it goes
        public string Label = "";
        public string Measured = "";
    }

    /// <summary>A folder out: a group's (from behind the cards at the edge), or a folder inside the one before it (from behind that).</summary>
    sealed class Sheet(string title, string? folder, List<DesktopItem> items, Color4 color, Sheet? parent, Tab? owner)
    {
        public string Title = title;
        public readonly string? Folder = folder;               // null: a group
        public List<DesktopItem> Items = items;
        public readonly Color4 Color = color;
        public readonly Sheet? Parent = parent;                // null: a group's, out of the cards at the edge
        public readonly Tab? Owner = owner;                    // that card
        public int Open = -1;                                  // the item whose folder is out next
        // Out at once but unhurried (the user's eyes hurt at 0.26): as long for folding back, so both move together.
        public Spring Slide = new(0, 0.6f, 0.9f, 0.001f);     // 0 in, 1 out
        public Spring Fold = new(0, 0.6f, 0.9f, 0.001f);      // 1: back to its strip (one too many out, or no room)
        public Spring Scroll = new(0, 0.25f, 1f, 0.002f);     // rows scrolled
        public float From0, From1;                             // along the edge: the card or the cell it came out of
        public string Label = "";
        // laid out by LayoutSheets
        public int Cols = 1, Rows = 1, Shown = 1;
        public float BodyW, BodyH, Depth, Len, A0, RestLead;
        // this frame (Place)
        public float Base, Lead, Now0, Now1;
        // everything on it but its highlights, drawn once (see Pictures): moving it costs one image a frame
        public ID2D1Bitmap1? Picture, Before;                  // Before: without the icons that came in since, under it while it fades in
        public (int All, int Icons) Drawn;                     // what Picture was drawn from
        public float Mix = 1;
        public long DrawnAt;
        public void Drop() { Picture?.Dispose(); Before?.Dispose(); Picture = Before = null; Drawn = default; }
    }

    readonly List<Tab> tabs = [];                              // the folders, then the + and the handle
    readonly List<Sheet> sheets = [];                          // what's out: a group, then folders inside, each beyond the one before
    readonly List<Sheet> leaving = [];                         // going back in
    int version = -1;
    string seenEdge = "";
    bool seenShowTabs = true;
    float squeeze = 1;                                         // cards shortened to fit the edge
    float deckA0, deckA1;                                      // along the edge: the cards and buttons, at rest
    // the pointer
    bool pointerIn;
    int hoverTab = -1;
    (int Sheet, int Item) hoverCell = (-1, -1);
    int hoverStrip = -1;
    readonly List<(long Ms, Vector2 At)> trail = [];          // where the pointer was over the last 0.12 s: the way it is going
    bool switchWaiting;                                        // on its way into what's out it crossed another card or folder
    float still;                                               // seconds since the pointer last moved
    bool pinned;                                               // opened with a click: out until something else is clicked
    float away;
    bool fanned;                                               // the cards out of their bar (set to stay tucked away)
    float fanAway, dragPoll;
    bool dragOver;                                             // files being dragged over the bar (from Explorer)
    bool holdForPicture;                                       // a screenshot: stays as it is
    float pictureAlong = -1;                                   // a screenshot of the pointer near: where along it is
    // pressing and dragging
    enum Press { None, Tab, Cell, Strip }
    Press press;
    int pressTab = -1, pressStrip = -1;
    (int Sheet, int Item) pressCell = (-1, -1);
    Vector2 pressAt;
    bool dragging;
    float grab;
    string? pendingEdge;                                       // dragged to another edge: in here first, then out there
    float pendingAlong = -1;
    // naming a folder of the user's own
    CustomFolder? renaming;
    string input = "";
    bool inputFresh;
    // what is in the folders out, read again when it changes; and what was just made, to be named once it shows
    readonly FolderWatch watch = new();
    (string Path, long Until)? nameNext;
    // pasted onto the desktop from a card of the user's own: what arrives under one of these names goes into that card
    (CustomFolder Into, List<string> Names, long Until)? pasted;
    float blink;
    bool caretOn = true;
    // laid out (see Layout): what Bounds, HitAreas and the pointer use between frames
    List<Box> areas = [];
    readonly List<Box> hold = [];
    Box bounds = new(0, 0, 1, 1);
    bool layoutDirty = true;
    List<Box> region = [];                                     // what the window takes clicks in, and shows (see Layout)
    // the cards at the edge, drawn once while none of them moves
    ID2D1Bitmap1? deck;
    Vector2 deckAt;
    int deckDrawn, deckWanted;
    bool iconsWaiting;                                         // some came in just after a picture was drawn: drawn in a moment
    bool iconsFading;                                          // and then fading in
    // going a level deeper folded the first card back, and everything moved under the pointer
    bool shifted;
    Vector2 shiftAt;
    (int Sheet, int Item) slidUnder = (-1, -1);                // the folder that stopped under it: not opened until the pointer goes to it

    public EdgeFolders(ShellContext ctx) : base(ctx) { }

    DesktopSettings Set => Ctx.Config.Desktop;
    public override bool OnDesktop => true;
    public override bool Visible => Set.Enabled && Set.Place != "dock";
    /// <summary>Takes the keyboard only while a folder of the user's own is being named.</summary>
    public override bool Activatable => renaming is not null;
    public override bool SoftSurfaces => false;

    // ---------- sizes ----------

    float PeekT => 34 * S;         // how much of a card shows at the edge
    float StripW => MathF.Round(27 * S);   // the label strip at a card's outer side (the dashed line after it shows at the edge)
    float LiftT => 10 * S;         // how much further out the card pointed at comes
    float Overlap => 24 * S;       // how far a card reaches under the next
    float CardR => 13 * S;
    float ButtonD => 26 * S;
    float PillW => 9 * S;
    float CellW => 86 * S;
    float CellH => 80 * S;
    float TitleH => 30 * S;
    float Pad => 12 * S;
    float Margin => 14 * S;
    float HoldPad => 64 * S;       // how far round what's out the pointer may wander without it going
    float ShadowRoom => 10 * S;
    float LabelSize => 11 * S;
    float LabelSpacing => 1.6f * S;
    float CharStep => 14.5f * S;
    const int MaxCols = 5;
    int MaxOpen => Math.Clamp(Set.Levels, 2, 6);
    /// <summary>Beyond the cards, however far they step out, lift and lean: where a group's folder comes out.</summary>
    float DeckDepth => MathF.Round(PeekT + 10 * S + LiftT + 4 * S);

    // ---------- the edge ----------

    string Edge => Set.Edge is "right" or "top" or "bottom" ? Set.Edge : "left";
    bool Vertical => Edge is "left" or "right";
    float TopInset => Ctx.StatusInDock ? 0 : TopBar.Height(S);
    /// <summary>How far the edge is in from the screen's own: the top bar, the Dock's band at the bottom.</summary>
    float Inset => MathF.Round(Edge switch { "top" => TopInset, "bottom" => Ctx.DockReserved > 2 ? Ctx.DockReserved : 0, _ => 0 });
    float EdgeLen => Vertical ? Ctx.Height : Ctx.Width;
    float AlongMin => Vertical ? TopInset + Margin : Margin;
    float AlongMax => Vertical ? Ctx.Height - Ctx.DockReserved - Margin : Ctx.Width - Margin;
    float DepthRoom => (Vertical ? MathF.Min(Ctx.Width, WindowDepth) : Ctx.Height - TopInset - Ctx.DockReserved) - Margin;
    /// <summary>From a side edge: room for as many of the widest cards as may be out, and a dozen folded ones.</summary>
    float WindowDepth => MathF.Ceiling(DeckDepth + MaxOpen * (MaxCols * CellW + 2 * Pad + StripW) + 12 * StripW + 2 * Margin);
    /// <summary>Which way a card leans: its start along the edge (its top on a side edge) a little further out.</summary>
    float TiltSign => Edge switch { "right" => -1, "top" => -1, _ => 1 };

    /// <summary>A box given how far out from the edge (u) and where along it (a) it is.</summary>
    Box FromEdge(float u0, float u1, float a0, float a1) => Edge switch
    {
        "right" => new(Ctx.Width - u1, a0, u1 - u0, a1 - a0),
        "top" => new(a0, Inset + u0, a1 - a0, u1 - u0),
        "bottom" => new(a0, Ctx.Height - Inset - u1, a1 - a0, u1 - u0),
        _ => new(u0, a0, u1 - u0, a1 - a0),
    };

    /// <summary>A point given how far out from the edge and where along it.</summary>
    Vector2 PointAt(float u, float a) => Edge switch
    {
        "right" => new(Ctx.Width - u, a),
        "top" => new(a, Inset + u),
        "bottom" => new(a, Ctx.Height - Inset - u),
        _ => new(u, a),
    };

    float AlongOf(Vector2 p) => Vertical ? p.Y : p.X;
    float AlongOf(Box b, bool end) => Vertical ? (end ? b.Bottom : b.Y) : (end ? b.Right : b.X);
    float OutOf(Vector2 p) => Edge switch { "right" => Ctx.Width - p.X, "top" => p.Y - Inset, "bottom" => Ctx.Height - Inset - p.Y, _ => p.X };

    static float Lerp(float a, float b, float t) => a + (b - a) * t;
    static float Ease(float t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }

    static Box Union(Box a, Box b)
    {
        if (b.W <= 0 || b.H <= 0) return a;
        if (a.W <= 0 || a.H <= 0) return b;
        float x = MathF.Min(a.X, b.X), y = MathF.Min(a.Y, b.Y);
        return new Box(x, y, MathF.Max(a.Right, b.Right) - x, MathF.Max(a.Bottom, b.Bottom) - y);
    }

    // ---------- the cards at the edge ----------

    IEnumerable<Tab> Folders => tabs.Where(t => t.Kind == Kind.Folder);
    Tab? TabOf(string? name) => tabs.FirstOrDefault(t => t.Kind == Kind.Folder && t.Name == name);

    /// <summary>A lean of its own for each card (1.4° to 3.2°), the same every time for the same name.</summary>
    static float TiltOf(string name)
    {
        uint h = 2166136261;
        foreach (char ch in name) h = (h ^ ch) * 16777619;
        return (1.4f + 1.8f * (h % 1000) / 1000f) * MathF.PI / 180;
    }

    /// <summary>The groups changed (or the folders of the user's own): the cards follow, keeping their springs.</summary>
    void Follow()
    {
        var groups = Ctx.DesktopGroups.Groups;
        int sorted = Ctx.DesktopGroups.Sorted;
        var next = new List<Tab>();
        for (int i = 0; i < groups.Count; i++)
        {
            var (name, items) = groups[i];
            var t = TabOf(name) ?? new Tab(Kind.Folder, name) { Wait = i * 0.045f, Tilt = TiltOf(name) };
            t.Items = items;
            t.Stair = MathF.Min(i, 4) * 2.5f;   // the cards step out down the edge, as dealt from a hand
            t.Custom = i >= sorted && i - sorted < Set.Custom.Count ? Set.Custom[i - sorted] : null;
            int home = Set.Groups.FindIndex(g => g.Name == name);
            t.Color = t.Custom?.Color ?? (home >= 0 ? home : i);
            next.Add(t);
        }
        next.Add(tabs.FirstOrDefault(t => t.Kind == Kind.Plus) ?? new Tab(Kind.Plus, "+") { Wait = groups.Count * 0.045f });
        next.Add(tabs.FirstOrDefault(t => t.Kind == Kind.Handle) ?? new Tab(Kind.Handle, "") { Wait = (groups.Count + 1) * 0.045f });
        tabs.Clear();
        tabs.AddRange(next);
        foreach (var t in tabs) Measure(t);
        if (sheets.Count > 0)
        {
            var top = sheets[0];
            if (TabOf(top.Title) is not { } owner) CloseAll();
            else
            {
                string? openPath = top.Open >= 0 && top.Open < top.Items.Count ? top.Items[top.Open].Path : null;
                top.Items = owner.Items;
                top.Open = openPath is null ? -1 : top.Items.FindIndex(i => i.Path == openPath);
                if (top.Open < 0) CloseFrom(1);
            }
        }
        // Something new on the desktop: the card it went into shows it.
        var arrived = Ctx.DesktopGroups.TakeArrived();
        if (pasted is { } p && arrived.Count > 0)
        {
            var mine = arrived.Where(a => p.Names.Any(n => Path.GetFileName(a).StartsWith(n, StringComparison.OrdinalIgnoreCase))).ToList();
            if (Environment.TickCount64 > p.Until || !Set.Custom.Contains(p.Into)) pasted = null;
            else if (mine.Count > 0) { arrived.ExceptWith(mine); PutIn(p.Into, mine); }
        }
        if (arrived.Count > 0)
            foreach (var t in Folders)
                if (t.Custom is null && !(sheets.Count > 0 && sheets[0].Owner == t) && t.Items.Any(i => arrived.Contains(i.Path)))
                {
                    t.Fresh = true;
                    t.NudgeUntil = Environment.TickCount64 + 5000;
                }
        hoverTab = -1;
        layoutDirty = true;
    }

    static bool Cjk(string s) => s.Length > 0 && s.All(ch => ch >= 0x2E80 || char.IsDigit(ch) || ch == ' ');

    /// <summary>
    /// What a strip says: a Chinese name as it is (five characters at most), anything else in capitals, eight letters
    /// at most (a label on a card's edge, not a file name).
    /// </summary>
    static string LabelOf(string name)
    {
        name = name.Trim();
        if (Cjk(name)) return name.Length > 5 ? name[..5] : name;
        string up = name.ToUpperInvariant();
        return up.Length > 8 ? up[..8].TrimEnd() : up;
    }

    /// <summary>How long a label is along its strip: down a side edge a Chinese name stacks a character a line.</summary>
    float LabelLen(string label)
    {
        if (label.Length == 0) return 0;
        if (Vertical && Cjk(label)) return label.Length * CharStep;
        float sum = 0;
        foreach (char ch in label) sum += Ctx.Canvas.Measure(ch.ToString(), LabelSize, FontWeight.SemiBold);
        return sum + LabelSpacing * (label.Length - 1);
    }

    void Measure(Tab t)
    {
        string key = $"{Edge}|{t.Name}|{S}";
        if (key == t.Measured) return;
        t.Measured = key;
        t.Label = t.Kind == Kind.Folder ? LabelOf(t.Name) : "";
        t.Len = t.Kind != Kind.Folder ? ButtonD : Math.Clamp(LabelLen(t.Label) + 34 * S, 66 * S, 170 * S);
    }

    /// <summary>Where the cards go along the edge, round the middle the user put them at (shortened when there are too many).</summary>
    void PlaceTabs()
    {
        var folders = Folders.ToList();
        float buttons = 12 * S + ButtonD + 8 * S + ButtonD;
        float cards = folders.Sum(t => t.Len) + (folders.Count > 0 ? Overlap : 0);
        float room = MathF.Max(1, AlongMax - AlongMin - buttons);
        squeeze = cards > room ? room / cards : 1;
        float len = cards * squeeze + buttons;
        float a = Math.Clamp(Set.Along * EdgeLen - len / 2, AlongMin, MathF.Max(AlongMin, AlongMax - len));
        deckA0 = a;
        foreach (var t in tabs)
        {
            if (t.Kind == Kind.Plus) a += (folders.Count > 0 ? Overlap * squeeze : 0) + 12 * S;
            if (!t.Placed) { t.Start.Snap(a); t.Placed = true; }
            else t.Start.Target = a;
            a += t.Kind == Kind.Folder ? t.Len * squeeze : t.Kind == Kind.Plus ? ButtonD + 8 * S : ButtonD;
        }
        deckA1 = a;
    }

    float CardLen(Tab t) => (t.Len + Overlap) * squeeze;
    /// <summary>How far out a card's outer side is (the rest of it is past the edge).</summary>
    float TabLead(Tab t) => (PeekT + t.Stair * S + LiftT * Math.Clamp(t.Lift.Value, 0, 1.3f)) * Math.Clamp(t.Out.Value, 0, 1.15f);
    float ButtonU => ButtonD / 2 + 5 * S;
    /// <summary>The part of a card that can be pointed at (what the next card leaves of it is sorted out by TabAt).</summary>
    Box TabShown(Tab t) => t.Kind == Kind.Folder
        ? FromEdge(0, TabLead(t), t.Start.Value, t.Start.Value + CardLen(t))
        : FromEdge(ButtonU - ButtonD / 2, ButtonU + ButtonD / 2, t.Start.Value, t.Start.Value + ButtonD);

    /// <summary>The thin bar the cards are tucked into (set to stay tucked away): one dash of colour a card.</summary>
    Box Pill
    {
        get
        {
            int n = Math.Max(1, Folders.Count());
            float len = n * 13 * S + 14 * S, mid = (deckA0 + deckA1) / 2;
            return FromEdge(3 * S, 3 * S + PillW, mid - len / 2, mid + len / 2);
        }
    }

    float PillShows => Set.ShowTabs ? 0 : 1 - Math.Clamp(tabs.Count == 0 ? 0 : tabs.Max(t => t.Out.Value) * 2f, 0, 1);

    /// <summary>Fans the cards out of their bar one after another, from the first (or tucks them back, the last first).</summary>
    void Fan(bool on)
    {
        fanned = on;
        for (int i = 0; i < tabs.Count; i++) tabs[i].Wait = on ? i * 0.045f : (tabs.Count - 1 - i) * 0.025f;
    }

    // ---------- what's out ----------

    Color4 SheetColor(int color, int level) =>
        level % 2 == 1 ? Canvas.Lighter(Colors[color % Colors.Length], 0.35f) : Colors[color % Colors.Length];

    void OpenTab(Tab t, bool pin)
    {
        pinned = pin;
        away = 0;
        t.Fresh = false;
        t.NudgeUntil = 0;
        if (sheets.Count > 0 && sheets[0].Owner == t) return;
        CloseFrom(0);
        // Still on its way back in: out again from where it is (a new one from the edge made it jump).
        if (leaving.FirstOrDefault(s => s.Owner == t) is { } back)
        {
            back.Items = t.Items;
            ComeBack(back);
            return;
        }
        var s = new Sheet(t.Name, null, t.Items, SheetColor(t.Color, 0), null, t)
        {
            From0 = t.Start.Value,
            From1 = t.Start.Value + CardLen(t),
            Label = t.Label,
        };
        s.Slide.Target = 1;
        sheets.Add(s);
        layoutDirty = true;
        Dirty = true;
    }

    void OpenChild(int level, int index)
    {
        var parent = sheets[level];
        var item = parent.Items[index];
        if (!item.IsFolder) return;
        CloseFrom(level + 1);
        parent.Open = index;
        if (leaving.FirstOrDefault(s => s.Parent == parent && s.Folder == item.Path) is { } back) { ComeBack(back); return; }
        var cell = CellRest(parent, index);
        var s = new Sheet(item.Name, item.Path, DesktopFiles.List(item.Path, 300, Set.Groups), SheetColor(sheets[0].Owner?.Color ?? 0, level + 1), parent, null)
        {
            From0 = AlongOf(cell, false),
            From1 = AlongOf(cell, true),
            Label = LabelOf(item.Name),
        };
        s.Slide.Target = 1;
        sheets.Add(s);
        layoutDirty = true;
        Dirty = true;
    }

    /// <summary>A folder that is out changed on the disk: its card follows, keeping the place it is scrolled to.</summary>
    void FollowFolders(float dt)
    {
        if (watch.Tick(dt, sheets.Where(s => s.Folder is not null).Select(s => s.Folder!), Set.Groups) is not { } fresh) return;
        for (int k = 0; k < sheets.Count; k++)
        {
            var s = sheets[k];
            if (s.Folder is null || !fresh.TryGetValue(s.Folder, out var items) || items.SequenceEqual(s.Items)) continue;
            string? open = s.Open >= 0 && s.Open < s.Items.Count ? s.Items[s.Open].Path : null;
            s.Items = items;
            int still = open is null ? -1 : items.FindIndex(i => i.Path == open);
            if (open is not null && still < 0) CloseFrom(k + 1);   // the folder out next isn't there any more
            s.Open = still;
            layoutDirty = true;
            Dirty = true;
        }
        if (pointerIn) Look(Ctx.Cursor);
    }

    void ComeBack(Sheet s)
    {
        leaving.Remove(s);
        s.Slide.Target = 1;
        s.Open = -1;
        sheets.Add(s);
        layoutDirty = true;
        Dirty = true;
    }

    /// <summary>Everything from <paramref name="level"/> out goes back in.</summary>
    void CloseFrom(int level)
    {
        if (level < 0 || level >= sheets.Count) return;
        for (int k = sheets.Count - 1; k >= level; k--)
        {
            var s = sheets[k];
            s.Slide.Target = 0;
            s.Fold.Target = s.Fold.Value;
            leaving.Add(s);
        }
        sheets.RemoveRange(level, sheets.Count - level);
        if (level > 0) sheets[level - 1].Open = -1;
        hoverCell = (-1, -1);
        hoverStrip = -1;
        layoutDirty = true;
        Dirty = true;
    }

    void CloseAll()
    {
        CloseFrom(0);
        pinned = false;
    }

    static int Nesting(Sheet s) { int n = 0; for (var p = s.Parent; p is not null; p = p.Parent) n++; return n; }

    /// <summary>
    /// Sizes what's out: five to a row (fewer when it holds fewer), as many rows as fit (the rest scroll); a group's
    /// card keeps the place along the edge its card had, a folder's is centred on the cell it came out of; the first
    /// go back to their strips while more are out than the settings allow, or the screen is too narrow.
    /// </summary>
    void LayoutSheets()
    {
        float alongRoom = MathF.Max(CellH, AlongMax - AlongMin);
        foreach (var s in sheets) Size(s, alongRoom);
        foreach (var s in leaving) Size(s, alongRoom);
        int n = sheets.Count;
        var folded = new bool[n];
        for (int k = 0; k < n - MaxOpen; k++) folded[k] = true;
        float Total() { float sum = DeckDepth; for (int k = 0; k < n; k++) sum += folded[k] ? StripW : sheets[k].Depth; return sum; }
        for (int k = 0; k < n - 1 && Total() > DepthRoom; k++) folded[k] = true;
        for (int k = 0; k < n; k++)
        {
            float fold = folded[k] ? 1 : 0;
            // Everything beyond it moves along under the pointer (see WantsSwitch).
            if (fold != sheets[k].Fold.Target && sheets[k].Slide.Value > 0.5f) { shifted = true; shiftAt = Ctx.Cursor; }
            sheets[k].Fold.Target = fold;
        }
        float at = DeckDepth;
        for (int k = 0; k < n; k++) { at += folded[k] ? StripW : sheets[k].Depth; sheets[k].RestLead = at; }
    }

    void Size(Sheet s, float alongRoom)
    {
        int count = Math.Max(1, s.Items.Count);
        s.Cols = Math.Min(count, MaxCols);
        s.Rows = (count + s.Cols - 1) / s.Cols;
        float bodyW = MathF.Round(Math.Max(2, s.Cols) * CellW + 2 * Pad);
        float least = s.Parent is null && s.Owner is { } owner ? CardLen(owner) : LabelLen(s.Label) + 40 * S;
        if (Vertical)
        {
            s.Shown = Math.Clamp((int)((alongRoom - 2 * Pad - TitleH) / CellH), 1, s.Rows);
            s.BodyW = bodyW;
            s.BodyH = MathF.Round(MathF.Max(TitleH + s.Shown * CellH + 2 * Pad, least));
            s.Depth = StripW + s.BodyW;
            s.Len = MathF.Floor(MathF.Min(s.BodyH, alongRoom));
        }
        else
        {
            int fit = (int)((DepthRoom - DeckDepth - 2 * Pad - TitleH - StripW) / CellH);
            s.Shown = Math.Clamp(Math.Min(fit, 4), 1, s.Rows);
            s.BodyW = MathF.Floor(MathF.Min(MathF.Max(bodyW, least), alongRoom));
            s.BodyH = MathF.Round(TitleH + s.Shown * CellH + 2 * Pad);
            s.Depth = StripW + s.BodyH;
            s.Len = s.BodyW;
        }
        // A group's card keeps its place (where its card at the edge started); a folder's centres on its cell.
        float want = s.Parent is null ? s.From0 : (s.From0 + s.From1) / 2 - s.Len / 2;
        s.A0 = MathF.Round(Math.Clamp(want, AlongMin, MathF.Max(AlongMin, AlongMax - s.Len)));
        s.Scroll.Target = Math.Clamp(s.Scroll.Target, 0, Math.Max(0, s.Rows - s.Shown));
    }

    /// <summary>
    /// Where a card is this frame: out from behind what it came out of (a group's from behind the cards at the edge,
    /// a folder's from behind the one before), growing along the edge from its card or cell to its own size.
    /// </summary>
    void Place(Sheet s)
    {
        // Invariant: what's out never lies over the cards at the edge (its near side is beyond the furthest a card
        // reaches), so every other card can be pointed at while one is out. A group's card used to be pulled out over
        // its neighbours and hid them (user's screenshot 12-11, top edge: the cards after the open one were covered).
        float e = Math.Clamp(s.Slide.Value, 0, 1), f = Math.Clamp(s.Fold.Value, 0, 1);
        float g = Ease(e);
        s.Base = s.Parent?.Lead ?? DeckDepth;
        s.Lead = s.Base + Lerp(s.Depth, StripW, f) * e;
        s.Now0 = Lerp(s.From0, s.A0, g);
        s.Now1 = Lerp(s.From1, s.A0 + s.Len, g);
    }

    /// <summary>What shows of a card this frame (a group's from the edge, one inside from the card before it).</summary>
    Box SheetBox(Sheet s) => FromEdge(MathF.Max(s.Base, s.Lead - s.Depth), MathF.Max(s.Base + 1, s.Lead), s.Now0, s.Now1);
    /// <summary>The same, once everything has stopped.</summary>
    Box SheetRest(Sheet s) => FromEdge(s.RestLead - Lerp(s.Depth, StripW, s.Fold.Target), s.RestLead, s.A0, s.A0 + s.Len);
    Box StripBox(Sheet s) => FromEdge(s.Lead - StripW, s.Lead, s.Now0, s.Now1);
    /// <summary>The part of the card holding its title and cells, this frame (moving with the card, so part may be past the edge).</summary>
    Box BodyBox(Sheet s) => FromEdge(s.Lead - s.Depth, s.Lead - StripW, s.Now0, s.Now1);
    /// <summary>Where the cells show: the body under its title.</summary>
    Box ContentClip(Sheet s)
    {
        var b = BodyBox(s);
        return new Box(b.X, b.Y + TitleH + Pad * 0.6f, b.W, MathF.Max(0, b.H - TitleH - Pad * 0.6f));
    }

    /// <summary>Cell <paramref name="index"/> of a card, this frame (scrolled rows included; they're clipped).</summary>
    Box CellBox(Sheet s, int index)
    {
        var body = BodyBox(s);
        return Cell(s, index, body.X, body.Y, s.Scroll.Value);
    }

    /// <summary>The same once everything has stopped: what the pointer is on while a card still moves under it.</summary>
    Box CellRest(Sheet s, int index)
    {
        var body = FromEdge(s.RestLead - s.Depth, s.RestLead - StripW, s.A0, s.A0 + s.Len);
        return Cell(s, index, body.X, body.Y, s.Scroll.Target);
    }

    Box Cell(Sheet s, int index, float x, float y, float scroll)
    {
        int row = index / s.Cols, col = index % s.Cols;
        float spare = MathF.Max(0, s.BodyW - 2 * Pad - s.Cols * CellW) / 2;
        return new Box(x + Pad + spare + col * CellW, y + Pad + TitleH + (row - scroll) * CellH, CellW, CellH);
    }

    bool Live(Sheet s) => s.Slide.Value > 0.6f && s.Fold.Value < 0.4f && s.Fold.Target < 0.5f;

    // ---------- layout: what the window, its region and the pointer use ----------

    void Layout()
    {
        layoutDirty = false;
        foreach (var t in tabs) Measure(t);
        PlaceTabs();
        LayoutSheets();
        foreach (var s in sheets) Place(s);
        foreach (var s in leaving.OrderBy(Nesting)) Place(s);
        var list = new List<Box>();
        hold.Clear();
        // The cards as one strip, as far out as they lean and lift and from where they are to where they're going
        // (the region follows only 20 times a second: it must not cut a card still coming out or moving); tucked
        // away, a thin strip at the edge, so the pointer reaching it is seen.
        bool cardsOut = tabs.Any(t => t.Out.Value > 0.02f || t.Out.Target > 0);
        float lo = deckA0, hi = deckA1;
        foreach (var t in tabs)
        {
            float len = t.Kind == Kind.Folder ? CardLen(t) : ButtonD;
            lo = MathF.Min(lo, MathF.Min(t.Start.Value, t.Start.Target));
            hi = MathF.Max(hi, MathF.Max(t.Start.Value, t.Start.Target) + len);
        }
        if (cardsOut) list.Add(FromEdge(-CardR, PeekT + 10 * S + LiftT + 8 * S + ShadowRoom, lo - ShadowRoom, hi + ShadowRoom));
        else list.Add(FromEdge(0, MathF.Max(8 * S, 3 * S + PillW + 4 * S), lo, hi));
        if (PillShows > 0.01f) list.Add(Pill.Inflate(2 * S));
        var deck = FromEdge(0, PeekT + LiftT, deckA0, deckA1);
        hold.Add(deck.Inflate(Set.ShowTabs || fanned ? HoldPad : 12 * S));
        // What's out, where it is and where it's going, and the gaps between it and what it came out of.
        Sheet? prev = null;
        foreach (var s in sheets)
        {
            var now = SheetBox(s);
            list.Add(Union(now, SheetRest(s)).Inflate(ShadowRoom));
            hold.Add(now.Inflate(HoldPad));
            if (prev is not null)
                hold.Add(FromEdge(prev.Base, s.Lead, MathF.Min(prev.Now0, s.Now0), MathF.Max(prev.Now1, s.Now1)).Inflate(HoldPad / 2));
            prev = s;
        }
        // Going back in: all the way from where it is to the cards, so the region needn't follow it there.
        foreach (var s in leaving)
            if (s.Lead - s.Base > 1) list.Add(Union(SheetBox(s), FromEdge(DeckDepth, MathF.Max(DeckDepth + 1, s.Lead), MathF.Min(s.Now0, s.From0), MathF.Max(s.Now1, s.From1))).Inflate(ShadowRoom));
        if (renaming is not null) { var f = NameField; list.Add(f.Inflate(ShadowRoom)); hold.Add(f.Inflate(HoldPad)); }
        if (dragging) hold.Add(new Box(0, 0, Ctx.Width, Ctx.Height));
        areas = list;
        // Invariant: the window has one place and size however many folders are out. It used to grow with each: on the
        // right edge that moves its corner by a card's width, and Windows shows the old picture there until the new one
        // is drawn, so everything jumped for a frame (user 12-11; the log had frames 34 to 42 ms apart there).
        // A pixel short on the far side, so nothing takes it for a full-screen window.
        bounds = Edge switch
        {
            "right" => new Box(Ctx.Width - MathF.Min(Ctx.Width - 1, WindowDepth), 0, MathF.Min(Ctx.Width - 1, WindowDepth), Ctx.Height),
            "top" => new Box(0, 0, Ctx.Width, Ctx.Height - 1),
            "bottom" => new Box(0, 1, Ctx.Width, Ctx.Height - 1),
            _ => new Box(0, 0, MathF.Min(Ctx.Width - 1, WindowDepth), Ctx.Height),
        };
        // Where it takes clicks (and shows): grows at once for what comes out, and is cut back once, when all has stopped
        // (changing it costs the system a good deal, and cut frame by frame it ran ahead of a card still going in).
        bool settling = leaving.Count > 0 || sheets.Any(s => !s.Slide.AtRest || !s.Fold.AtRest);
        if (!settling) region = [.. areas];
        else
            foreach (var a in areas)
                if (!region.Any(r => r.X <= a.X + 1 && r.Y <= a.Y + 1 && r.Right >= a.Right - 1 && r.Bottom >= a.Bottom - 1)) region = [.. region, a];
    }

    public override Box Bounds => bounds;
    public override IEnumerable<Box> HitAreas => region;
    public override bool QuickRegion => true;
    bool Holding(Vector2 p) => hold.Any(b => b.Contains(p));

    // ---------- time ----------

    public override bool Tick(float dt)
    {
        if (!Visible)
        {
            if (sheets.Count > 0) CloseAll();
            foreach (var s in leaving) s.Drop();
            leaving.Clear();
            deck?.Dispose();
            deck = null;
            renaming = null;
            return false;
        }
        if (Ctx.DesktopGroups.Version != version) { version = Ctx.DesktopGroups.Version; Follow(); Dirty = true; }
        if (Edge != seenEdge || Set.ShowTabs != seenShowTabs || Dirty)
        {
            if (seenEdge.Length > 0 && Edge != seenEdge)
            {
                // Moved to another edge from the settings: out from there, one after another.
                CloseAll();
                foreach (var t in tabs) { t.Placed = false; t.Out.Snap(0); t.Measured = ""; }
                Fan(true);
            }
            if (Set.ShowTabs != seenShowTabs && !Set.ShowTabs) fanned = false;
            seenEdge = Edge;
            seenShowTabs = Set.ShowTabs;
            layoutDirty = true;
        }
        bool moving = false;
        // A frame that came late (a folder read from the disk) goes on from where it was, rather than jumping ahead.
        float step = MathF.Min(dt, 1 / 60f);
        var cursor = Ctx.Cursor;
        bool busy = dragging || press != Press.None || Naming || Ctx.MenuOpen() || holdForPicture;
        if (!holdForPicture) FollowFolders(dt);
        if (nameNext is not null && NameNext()) moving = true;

        // Files dragged over the tucked-away bar bring the cards out (no pointer messages come during a drag).
        if (!Set.ShowTabs && !Ctx.Offscreen && (dragPoll -= dt) <= 0)
        {
            dragPoll = 0.05f;
            bool down = Win32.GetAsyncKeyState(0x01) < 0;
            Win32.GetCursorPos(out var pt);
            dragOver = down && !pointerIn && GlassWindow.HwndOf(this) is var me and not 0 && Win32.WindowFromPoint(pt) == me;
        }

        // Out while the pointer is anywhere near; a moment after it has left, back in (not while pinned with a click).
        bool near = Holding(cursor);
        if (sheets.Count > 0 && !pinned && !busy)
        {
            if (near) away = 0;
            else if ((away += dt) > 0.45f) CloseAll();
        }
        if (!Set.ShowTabs && !holdForPicture)
        {
            if (pointerIn || dragOver || sheets.Count > 0 || busy || tabs.Any(t => t.NudgeUntil > Environment.TickCount64)) { fanAway = 0; if (!fanned) Fan(true); }
            else if (fanned)
            {
                if (near) fanAway = 0;
                else if ((fanAway += dt) > 0.5f) Fan(false);
            }
        }

        // The pointer stopped on a card (or folder) it crossed on its way into what's out: that one comes out now.
        if (switchWaiting)
        {
            still += dt;
            if (busy) switchWaiting = false;
            else if (still >= 0.1f) { switchWaiting = false; Look(cursor); Switch(); }
            else moving = true;
        }

        // A click anywhere else puts a pinned card away, and finishes naming one.
        GlobalClicks.Listen(this, (pinned && sheets.Count > 0 || renaming is not null || RenameBox.IsOpen) && !Ctx.Offscreen);
        foreach (var click in GlobalClicks.Take(this))
        {
            var p = click - new Vector2(Ctx.Origin.X, Ctx.Origin.Y);
            if (areas.Any(a => a.Contains(p)) || RenameBox.Contains(click)) continue;
            if (renaming is not null) FinishName(keep: true);
            RenameBox.Close(keep: true);
            if (pinned) CloseAll();
        }

        // The cards: out (at once, or fanning one after another); those nearest the pointer a little further, the one
        // pointed at (and the one whose folder is out) furthest.
        bool show = pendingEdge is null && (Set.ShowTabs || fanned);
        float along = holdForPicture ? pictureAlong : AlongOf(cursor), outward = holdForPicture ? 0 : OutOf(cursor);
        bool sensing = !dragging && pendingEdge is null && (holdForPicture ? pictureAlong >= 0 : (pointerIn || near) && outward < DeckDepth + 50 * S);
        for (int i = 0; i < tabs.Count; i++)
        {
            var t = tabs[i];
            if (t.Wait > 0) { t.Wait -= dt; moving = true; }
            else t.Out.Target = show ? 1 : 0;
            float lift = 0;
            if (sensing && t.Kind == Kind.Folder)
            {
                float mid = t.Start.Value + t.Len * squeeze / 2, d = MathF.Abs(along - mid) / (130 * S);
                lift = d < 1 ? 0.45f * (1 - d) * (1 - d) : 0;
            }
            if (i == hoverTab && sensing) lift = 1;
            if (sheets.Count > 0 && sheets[0].Owner == t) lift = 1;   // the one whose folder is out
            if (t.NudgeUntil > Environment.TickCount64) lift = 1;     // the one something new went into
            t.Lift.Target = lift;
            moving |= t.Out.Step(step) | t.Lift.Step(step) | t.Start.Step(step);
        }
        // Dragged to another edge: once the cards are in, they come out there.
        if (pendingEdge is not null && tabs.All(t => t.Out.Value < 0.05f))
        {
            Set.Edge = pendingEdge;
            if (pendingAlong >= 0) Set.Along = pendingAlong;
            pendingEdge = null;
            pendingAlong = -1;
            seenEdge = Edge;
            foreach (var t in tabs) { t.Placed = false; t.Measured = ""; }
            Fan(true);
            if (!dragging) Ctx.Store.Save();   // let go before they got there: kept now (still held: kept on letting go)
            moving = true;
        }
        foreach (var s in sheets) moving |= s.Slide.Step(step) | s.Fold.Step(step) | s.Scroll.Step(step);
        foreach (var s in leaving)
        {
            moving |= s.Slide.Step(step) | s.Fold.Step(step) | s.Scroll.Step(step);
            if (s.Slide.Value < 0.004f) s.Drop();
        }
        int gone = leaving.RemoveAll(s => s.Slide.Target == 0 && s.Slide.Value < 0.004f);
        moving |= gone > 0;
        // Folded back and stopped: the folder that came to lie under the pointer opens only if the pointer went there.
        if (shifted && sheets.All(s => s.Fold.AtRest && s.Slide.AtRest))
        {
            shifted = false;
            if (pointerIn)
            {
                Look(cursor);
                if (Vector2.Distance(cursor, shiftAt) < 24 * S) slidUnder = hoverCell;
                else if (WantsSwitch()) { switchWaiting = true; still = 0; }
            }
        }

        // The caret blinks: a new picture twice a second, nothing in between.
        if (renaming is not null && (blink += dt) >= 0.53f) { blink = 0; caretOn = !caretOn; Dirty = true; }

        if (moving || layoutDirty || Dirty) Layout();
        if (moving || Dirty || iconsWaiting || iconsFading) moving |= iconsFading = Pictures(dt);
        return moving;
    }

    /// <summary>For the frame log: a card is moving (out, in, along the edge, lifting, or pulled out).</summary>
    public bool Animating => tabs.Any(t => !t.Out.AtRest || !t.Lift.AtRest || !t.Start.AtRest)
        || sheets.Any(s => !s.Slide.AtRest || !s.Fold.AtRest) || leaving.Count > 0;

    // ---------- drawing ----------

    public override void CollectGlass(List<GlassShape> shapes) { }   // the cards are paper, not glass

    public override void Draw(Canvas c)
    {
        c.DarkInk = false;
        if (PillShows > 0.01f) DrawPill(c);
        if (deck is not null && deckDrawn == DeckKey()) c.Blit(deck, new Vortice.RawRectF(0, 0, deck.Size.Width, deck.Size.Height), deckAt.X, deckAt.Y);
        else DrawDeck(c);
        // What's out: going in under coming out, and each card over the ones that came out of it.
        foreach (var s in leaving.OrderByDescending(Nesting)) DrawSheet(c, s, -1);
        foreach (var s in sheets.OrderByDescending(Nesting)) DrawSheet(c, s, sheets.IndexOf(s));
        if (renaming is not null) DrawName(c);
        c.Opacity = 1;
        c.Moving = false;
    }

    void DrawDeck(Canvas c)
    {
        foreach (var t in tabs)
            if (t.Kind == Kind.Folder) DrawTab(c, t);
        foreach (var t in tabs)
            if (t.Kind != Kind.Folder) DrawButton(c, t);
    }

    /// <summary>Everything the cards at the edge are drawn from (0: one of them moves).</summary>
    int DeckKey()
    {
        if (holdForPicture) return 0;
        var h = new HashCode();
        h.Add(Edge); h.Add(S); h.Add(squeeze); h.Add(Inset);
        foreach (var t in tabs)
        {
            if (!t.Out.AtRest || !t.Lift.AtRest || !t.Start.AtRest) return 0;
            h.Add(t.Label); h.Add(t.Color); h.Add(t.Fresh); h.Add(TabLead(t)); h.Add(t.Start.Value); h.Add(t.Len); h.Add(t.Tilt); h.Add(t.Out.Value);
            h.Add(t.Kind != Kind.Folder && hoverTab >= 0 && hoverTab < tabs.Count && tabs[hoverTab] == t);
        }
        return h.ToHashCode() is var key and not 0 ? key : 1;
    }

    /// <summary>
    /// What's out drawn once into a picture each, and the cards at the edge into one while they rest: a frame then moves
    /// pictures about instead of drawing every name and icon again (which took 3 ms of a processor core a frame). Drawn
    /// again when what's on them changes; icons that come in just after are gathered for a moment and fade in. Between
    /// frames only (Canvas.DrawInto). Returns true while one fades in.
    /// </summary>
    bool Pictures(float dt)
    {
        if (holdForPicture) return false;
        bool fading = false;
        iconsWaiting = false;
        long now = Environment.TickCount64;
        foreach (var s in sheets.Concat(leaving))
        {
            if (s.Before is not null)
            {
                s.Mix += dt / 0.18f;
                if (s.Mix >= 1) { s.Mix = 1; s.Before.Dispose(); s.Before = null; }
                fading = true;
            }
            var key = KeyOf(s);
            if (s.Picture is not null && key == s.Drawn) continue;
            bool onlyIcons = s.Picture is not null && key.All == s.Drawn.All;
            if (onlyIcons && (s.Before is not null || now - s.DrawnAt < 120)) { iconsWaiting = true; continue; }
            int w = (int)(Vertical ? s.Depth : s.Len), h = (int)(Vertical ? s.Len : s.Depth);
            if (onlyIcons && s.Slide.Value > 0.2f) { s.Before = s.Picture; s.Picture = null; s.Mix = 0; fading = true; }
            else { s.Before?.Dispose(); s.Before = null; s.Mix = 1; }
            if (s.Picture is null || s.Picture.PixelSize.Width != w || s.Picture.PixelSize.Height != h)
            {
                s.Picture?.Dispose();
                s.Picture = Ctx.Canvas.CreateTargetBitmap(w, h);
            }
            // Drawn as it will be at rest, on whole pixels.
            var (lead, now0, now1) = (s.Lead, s.Now0, s.Now1);
            (s.Lead, s.Now0, s.Now1) = (s.RestLead, s.A0, s.A0 + s.Len);
            var card = CardBox(s);
            Ctx.Canvas.DrawInto(s.Picture, Matrix3x2.CreateTranslation(-card.X, -card.Y), () => { PaintStrip(Ctx.Canvas, s); PaintBody(Ctx.Canvas, s); });
            (s.Lead, s.Now0, s.Now1) = (lead, now0, now1);
            s.Drawn = key;
            s.DrawnAt = now;
            Dirty = true;
        }
        int wanted = DeckKey();
        if (wanted != 0 && wanted != deckDrawn && wanted == deckWanted && (sheets.Count > 0 || leaving.Count > 0))
        {
            var at = FromEdge(0, DeckDepth + ShadowRoom, deckA0 - 2 * Margin, deckA1 + 2 * Margin);
            deckAt = new Vector2(MathF.Floor(at.X), MathF.Floor(at.Y));
            deck?.Dispose();
            deck = Ctx.Canvas.CreateTargetBitmap((int)MathF.Ceiling(at.W) + 1, (int)MathF.Ceiling(at.H) + 1);
            Ctx.Canvas.DrawInto(deck, Matrix3x2.CreateTranslation(-deckAt), () => DrawDeck(Ctx.Canvas));
            deckDrawn = wanted;
        }
        deckWanted = wanted;
        return fading;
    }

    /// <summary>Everything a card's picture is drawn from: its size and what it lists, and which of the icons are here.</summary>
    (int All, int Icons) KeyOf(Sheet s)
    {
        var all = new HashCode();
        all.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s.Items)); all.Add(s.Items.Count);
        all.Add(s.Title); all.Add(Edge); all.Add(S); all.Add(s.Cols); all.Add(s.Shown); all.Add(s.Len); all.Add(s.Depth); all.Add(s.Scroll.Value);
        all.Add(s.Owner is { } owner ? owner.Len * squeeze : 0);
        var icons = new HashCode();
        var (first, last) = Showing(s);
        for (int i = first; i < last; i++)
        {
            var it = s.Items[i];
            icons.Add(Ctx.Icons.Get(it.Path, 96) is not null ? 2 : Ctx.Icons.Loading(it.Path) ? 1 : 0);
            all.Add(IsNew(s, it));
        }
        return (all.ToHashCode(), icons.ToHashCode());
    }

    bool IsNew(Sheet s, DesktopItem it) => s.Parent is null && s.Owner?.Custom is null && Ctx.DesktopGroups.IsNew(it);

    /// <summary>The items in the rows showing (and the row scrolling in or out).</summary>
    (int First, int Last) Showing(Sheet s) =>
        (Math.Max(0, (int)MathF.Floor(s.Scroll.Value)) * s.Cols, Math.Min(s.Items.Count, ((int)MathF.Ceiling(s.Scroll.Value) + s.Shown + 1) * s.Cols));

    /// <summary>A soft shadow under a card: a few faint rounded layers, falling away from the edge.</summary>
    void Shadow(Canvas c, Box b, float r, float strength)
    {
        var off = Edge switch { "right" => new Vector2(-1.5f * S, 2.5f * S), "top" => new Vector2(0, 3 * S), "bottom" => new Vector2(0, -1 * S), _ => new Vector2(1.5f * S, 2.5f * S) };
        for (int k = 3; k >= 1; k--)
        {
            float g = k * 2.2f * S;
            c.FillRoundRect(b.X - g + off.X, b.Y - g + off.Y, b.W + 2 * g, b.H + 2 * g, r + g, new Color4(0, 0, 0, strength * (0.075f - 0.018f * k)));
        }
    }

    /// <summary>The colour of a card's label and dashed line: its own colour, much darker.</summary>
    static Color4 LabelInk(Color4 card) => Alpha(Canvas.Darker(card, 0.64f), 0.9f);

    /// <summary>A card at the edge: its strip, a little tilted, the rest of it past the edge under the next one.</summary>
    void DrawTab(Canvas c, Tab t)
    {
        float lead = TabLead(t);
        if (lead < 2 * S) return;
        var color = Colors[t.Color % Colors.Length];
        float a0 = t.Start.Value, a1 = a0 + CardLen(t);
        var card = FromEdge(lead - PeekT - 40 * S, lead, a0, a1);
        float angle = TiltSign * t.Tilt * (1 + 0.8f * (1 - Math.Clamp(t.Out.Value, 0, 1)));   // swings in as it comes out
        var saved = c.Context.Transform;
        c.Context.Transform = Matrix3x2.CreateRotation(angle, PointAt(0, (a0 + a1) / 2)) * saved;
        c.Opacity = Math.Clamp(t.Out.Value * 3, 0, 1);
        c.Moving = !t.Out.AtRest || !t.Lift.AtRest || !t.Start.AtRest;
        Shadow(c, card, CardR, 1);
        c.FillRoundRect(card.X, card.Y, card.W, card.H, CardR, color);
        var ink = LabelInk(color);
        StripLabel(c, FromEdge(lead - StripW, lead, a0, a1), t.Label, ink, a0 + t.Len * squeeze / 2);
        Dashes(c, lead - StripW, a0 + CardR, a1 - CardR, ink);
        if (t.Fresh) Dot(c, PointAt(lead - StripW / 2, a0 + 10 * S), 3.2f * S);
        c.Context.Transform = saved;
        c.Opacity = 1;
        c.Moving = false;
    }

    /// <summary>The mark of something new: a red dot in a white ring.</summary>
    void Dot(Canvas c, Vector2 at, float r)
    {
        c.FillCircle(at.X, at.Y, r + 1.3f * S, new Color4(1, 1, 1, 0.95f));
        c.FillCircle(at.X, at.Y, r, new Color4(0.95f, 0.29f, 0.27f, 1));
    }

    /// <summary>The + and the handle: small round buttons under the cards.</summary>
    void DrawButton(Canvas c, Tab t)
    {
        float o = Math.Clamp(t.Out.Value, 0, 1.1f);
        if (o < 0.02f) return;
        var center = PointAt(ButtonU, t.Start.Value + ButtonD / 2);
        float r = ButtonD / 2 * (0.6f + 0.4f * o);
        bool hot = hoverTab >= 0 && hoverTab < tabs.Count && tabs[hoverTab] == t;
        c.Opacity = Math.Clamp(o * 1.5f, 0, 1);
        c.SoftShadow(center.X, center.Y + 1.5f * S, r + 3 * S, r + 3 * S, 0.18f);
        c.FillCircle(center.X, center.Y, r, new Color4(0.97f, 0.97f, 0.98f, hot ? 0.95f : 0.78f));
        var ink = new Color4(0.25f, 0.25f, 0.3f, 0.9f);
        if (t.Kind == Kind.Plus)
        {
            float k = r * 0.42f, w = 1.7f * S;
            c.Line(new Vector2(center.X - k, center.Y), new Vector2(center.X + k, center.Y), ink, w);
            c.Line(new Vector2(center.X, center.Y - k), new Vector2(center.X, center.Y + k), ink, w);
        }
        else
        {
            // Six dots, two by three: something to hold (and its menu on a click).
            for (int i = 0; i < 3; i++)
                for (int k = 0; k < 2; k++)
                {
                    float al = (i - 1) * 4.5f * S, ac = (k - 0.5f) * 4.5f * S;
                    var at = Vertical ? new Vector2(center.X + ac, center.Y + al) : new Vector2(center.X + al, center.Y + ac);
                    c.FillCircle(at.X, at.Y, 1.3f * S, Alpha(ink, 0.7f));
                }
        }
        c.Opacity = 1;
    }

    void DrawPill(Canvas c)
    {
        var p = Pill;
        var folders = Folders.ToList();
        c.Opacity = PillShows;
        c.FillRoundRect(p.X, p.Y, p.W, p.H, MathF.Min(p.W, p.H) / 2, new Color4(0.13f, 0.13f, 0.17f, 0.42f));
        float a = AlongOf(p, false) + 7 * S;
        for (int i = 0; i < folders.Count; i++)
        {
            float m = a + 6.5f * S + i * 13 * S;
            var dash = FromEdge(3 * S + PillW / 2 - 1.5f * S, 3 * S + PillW / 2 + 1.5f * S, m - 4.5f * S, m + 4.5f * S);
            c.FillRoundRect(dash.X, dash.Y, dash.W, dash.H, 1.5f * S, Colors[folders[i].Color % Colors.Length]);
        }
        c.Opacity = 1;
    }

    /// <summary>
    /// A strip's label, spaced out as on a card's edge, round <paramref name="mid"/> along it: on a side edge a Chinese
    /// name upright a character a line, anything else turned to read toward the screen; on the top or bottom, across.
    /// </summary>
    void StripLabel(Canvas c, Box strip, string label, Color4 ink, float mid)
    {
        if (label.Length == 0) return;
        float len = LabelLen(label);
        if (Vertical && Cjk(label))
        {
            float y = mid - len / 2;
            foreach (char ch in label)
            {
                c.Text(ch.ToString(), strip.X, y, strip.W, CharStep, LabelSize * 1.05f, ink, FontWeight.SemiBold, TextAlignment.Center, shadow: false);
                y += CharStep;
            }
            return;
        }
        var saved = c.Context.Transform;
        var center = Vertical ? new Vector2(strip.CenterX, mid) : new Vector2(mid, strip.CenterY);
        if (Vertical) c.Context.Transform = Matrix3x2.CreateRotation(Edge == "left" ? MathF.PI / 2 : -MathF.PI / 2, center) * saved;
        float x = center.X - len / 2, h = LabelSize * 2;
        foreach (char ch in label)
        {
            string one = ch.ToString();
            float w = Ctx.Canvas.Measure(one, LabelSize, FontWeight.SemiBold);
            c.Text(one, x, center.Y - h / 2, w + 4 * S, h, LabelSize, ink, FontWeight.SemiBold, shadow: false);
            x += w + LabelSpacing;
        }
        c.Context.Transform = saved;
    }

    /// <summary>A dashed line across a card, <paramref name="u"/> out from the edge, between its label strip and the rest.</summary>
    void Dashes(Canvas c, float u, float a0, float a1, Color4 ink)
    {
        var color = Alpha(ink, 0.32f);
        float dash = 5 * S, gap = 4 * S;
        for (float a = a0; a + dash <= a1; a += dash + gap)
        {
            var d = FromEdge(u - 0.65f * S, u + 0.65f * S, a - 0.4f * S, a + dash + 0.4f * S);
            c.FillRect(d.X, d.Y, d.W, d.H, color);
        }
    }

    /// <summary>The whole card this frame, what is still behind others included.</summary>
    Box CardBox(Sheet s) => FromEdge(s.Lead - s.Depth, s.Lead, s.Now0, s.Now1);

    /// <summary>A card's strip: the label where it was on its card at the edge (a folder's, at the top), and the dashed line.</summary>
    void PaintStrip(Canvas c, Sheet s)
    {
        var ink = LabelInk(s.Color);
        float labelMid = s.Owner is { } owner
            ? s.Now0 + MathF.Min(owner.Len * squeeze / 2, (s.Now1 - s.Now0) / 2)
            : s.Now0 + MathF.Min(LabelLen(s.Label) / 2 + 18 * S, (s.Now1 - s.Now0) / 2);
        StripLabel(c, StripBox(s), s.Label, ink, labelMid);
        Dashes(c, s.Lead - StripW, s.Now0 + CardR, s.Now1 - CardR, ink);
    }

    /// <summary>The rest of it: its title and cells.</summary>
    void PaintBody(Canvas c, Sheet s)
    {
        var body = BodyBox(s);
        c.Text(s.Title, body.X + Pad + 2 * S, body.Y + Pad * 0.6f, body.W - 2 * Pad - 40 * S, TitleH, 14 * S, Ink, FontWeight.SemiBold, shadow: false);
        float tw = Ctx.Canvas.Measure(s.Title, 14 * S, FontWeight.SemiBold);
        if (tw < body.W - 2 * Pad - 44 * S)
            c.Text(s.Items.Count.ToString(), body.X + Pad + 2 * S + tw + 7 * S, body.Y + Pad * 0.6f, 40 * S, TitleH, 11.5f * S, InkSoft, shadow: false);
        var cells = ContentClip(s);
        if (cells.W <= 1 || cells.H <= 1) return;
        c.Context.PushAxisAlignedClip(new Vortice.RawRectF(cells.X, cells.Y, cells.Right, cells.Bottom), AntialiasMode.Aliased);
        PaintCells(c, s);
        c.Context.PopAxisAlignedClip();
    }

    void DrawSheet(Canvas c, Sheet s, int level)
    {
        float e = Math.Clamp(s.Slide.Value, 0, 1);
        if (s.Lead - s.Base < 1) return;
        // It comes out from behind what it came out of (the cards at the edge, or the card before it): nothing of it
        // shows nearer the edge than that.
        var room = FromEdge(s.Base, s.Base + s.Depth + 4 * ShadowRoom, s.Now0 - 4 * ShadowRoom, s.Now1 + 4 * ShadowRoom);
        c.Context.PushAxisAlignedClip(new Vortice.RawRectF(room.X, room.Y, room.Right, room.Bottom), AntialiasMode.Aliased);
        float cardOpacity = Math.Clamp(e * 2.5f, 0, 1);
        c.Opacity = cardOpacity;
        var card = CardBox(s);
        Shadow(c, card, CardR, 1.3f);
        c.FillRoundRect(card.X, card.Y, card.W, card.H, CardR, s.Color);
        var strip = StripBox(s);
        if (level >= 0 && hoverStrip == level) c.FillRoundRect(strip.X, strip.Y, strip.W, strip.H, CardR, new Color4(1, 1, 1, 0.25f));
        // Its title and cells, coming out with it (what is still past the edge isn't seen).
        float shown = Math.Clamp((e - 0.15f) / 0.5f, 0, 1) * (1 - Math.Clamp(s.Fold.Value * 1.4f, 0, 1));
        var body = BodyBox(s);
        if (shown > 0.01f && level >= 0)
        {
            var cells = ContentClip(s);
            c.Opacity = cardOpacity * shown;
            c.Context.PushAxisAlignedClip(new Vortice.RawRectF(cells.X, cells.Y, cells.Right, cells.Bottom), AntialiasMode.Aliased);
            Highlight(c, s, s.Open, 0.6f);
            if (hoverCell.Sheet == level && hoverCell.Item != s.Open && Live(s)) Highlight(c, s, hoverCell.Item, 0.4f);
            c.Context.PopAxisAlignedClip();
        }
        c.Opacity = 1;
        if (s.Picture is { } picture)
        {
            c.Context.PushAxisAlignedClip(new Vortice.RawRectF(card.X, card.Y, card.Right, card.Bottom), AntialiasMode.Aliased);
            float w = picture.Size.Width, h = picture.Size.Height, sw = StripW;
            var (stripPart, bodyPart) = Edge switch
            {
                "right" => (new Vortice.RawRectF(0, 0, sw, h), new Vortice.RawRectF(sw, 0, w, h)),
                "top" => (new Vortice.RawRectF(0, h - sw, w, h), new Vortice.RawRectF(0, 0, w, h - sw)),
                "bottom" => (new Vortice.RawRectF(0, 0, w, sw), new Vortice.RawRectF(0, sw, w, h)),
                _ => (new Vortice.RawRectF(w - sw, 0, w, h), new Vortice.RawRectF(0, 0, w - sw, h)),
            };
            if (s.Before is { } before) { c.Blit(before, stripPart, card.X, card.Y, cardOpacity); c.Blit(before, bodyPart, card.X, card.Y, cardOpacity * shown); }
            else c.Blit(picture, stripPart, card.X, card.Y, cardOpacity);
            c.Blit(picture, bodyPart, card.X, card.Y, cardOpacity * shown * Math.Clamp(s.Mix, 0, 1));
            c.Context.PopAxisAlignedClip();
        }
        else
        {
            c.Opacity = cardOpacity;
            PaintStrip(c, s);
            c.Opacity = cardOpacity * shown;
            if (shown > 0.01f && body.W > 2 && body.H > 2) PaintBody(c, s);
        }
        c.Context.PopAxisAlignedClip();
        c.Opacity = 1;
        c.Moving = false;
    }

    /// <summary>The light patch behind the item pointed at, or the one whose folder is out.</summary>
    void Highlight(Canvas c, Sheet s, int index, float strength)
    {
        if (index < 0 || index >= s.Items.Count) return;
        var cell = CellBox(s, index);
        c.FillRoundRect(cell.X + 3 * S, cell.Y + 2 * S, cell.W - 6 * S, cell.H - 4 * S, 11 * S, new Color4(1, 1, 1, strength));
    }

    void PaintCells(Canvas c, Sheet s)
    {
        if (s.Items.Count == 0)
        {
            var clip = ContentClip(s);
            string text = s.Parent is null && Ctx.DesktopGroups.Custom(s.Title) is not null ? Strings.DropFilesHere : Strings.DesktopEmpty;
            c.Text(text, clip.X, clip.Y, clip.W, MathF.Min(clip.H, CellH), 12 * S, InkSoft, align: TextAlignment.Center, shadow: false);
            return;
        }
        var (first, last) = Showing(s);
        for (int i = first; i < last; i++)
        {
            var cell = CellBox(s, i);
            var it = s.Items[i];
            float size = 40 * S;
            // Nothing in an icon's place while it loads (a white box there for a moment was one more flicker).
            if (Ctx.Icons.Get(it.Path, 96) is { } bitmap) c.Image(bitmap, cell.CenterX - size / 2, cell.Y + 8 * S, size, size);
            else if (!Ctx.Icons.Loading(it.Path)) c.FillRoundRect(cell.CenterX - size / 2, cell.Y + 8 * S, size, size, 9 * S, new Color4(1, 1, 1, 0.35f));
            if (IsNew(s, it)) Dot(c, new Vector2(cell.CenterX + size / 2, cell.Y + 11 * S), 4 * S);
            c.Text(it.Name, cell.X + 4 * S, cell.Y + 53 * S, cell.W - 8 * S, 22 * S, 11.5f * S, Alpha(Ink, 0.86f), align: TextAlignment.Center, shadow: false);
        }
        // More rows than fit: a thin bar says where in them this is.
        if (s.Rows > s.Shown)
        {
            var clip = ContentClip(s);
            float trackLen = clip.H - Pad, thumb = trackLen * s.Shown / s.Rows;
            float at = clip.Y + (trackLen - thumb) * s.Scroll.Value / Math.Max(1, s.Rows - s.Shown);
            c.FillRoundRect(clip.Right - 6 * S, at, 3 * S, thumb, 1.5f * S, new Color4(0.08f, 0.08f, 0.1f, 0.28f));
        }
    }

    // ---------- naming a folder of the user's own ----------

    /// <summary>The name being typed, on a little white card beside its card.</summary>
    Box NameField
    {
        get
        {
            var t = renaming is null ? null : TabOf(renaming.Name);
            float mid = t is null ? (deckA0 + deckA1) / 2 : t.Start.Value + t.Len * squeeze / 2, w = 220 * S, h = 34 * S, u = PeekT + LiftT + 12 * S;
            return Vertical ? FromEdge(u, u + w, mid - h / 2, mid + h / 2) : FromEdge(u, u + h, mid - w / 2, mid + w / 2);
        }
    }

    void StartName(CustomFolder folder)
    {
        CloseAll();
        renaming = folder;
        input = folder.Name;
        inputFresh = true;
        caretOn = true;
        blink = 0;
        layoutDirty = true;
        Dirty = true;
        if (!Ctx.Offscreen && GlassWindow.HwndOf(this) is var me and not 0) Win32.SetForegroundWindow(me);   // the keyboard, for typing
    }

    void FinishName(bool keep)
    {
        if (renaming is not { } folder) return;
        renaming = null;
        string name = input.Trim();
        if (keep && name.Length > 0 && name != folder.Name)
        {
            folder.Name = UniqueName(name, folder);
            SaveCustom();
        }
        layoutDirty = true;
        Dirty = true;
    }

    // ---------- naming a file or folder ----------

    /// <summary>A name is being typed (or about to be): what is out stays out, and nothing else opens.</summary>
    bool Naming => renaming is not null || RenameBox.IsOpen || nameNext is not null;

    void NameItem(DesktopItem it)
    {
        for (int k = sheets.Count - 1; k >= 0; k--)
            if (sheets[k].Items.FindIndex(i => i.Path == it.Path) is var at and >= 0 && Live(sheets[k]))
            {
                var cell = CellRest(sheets[k], at);
                FileMenu.Rename(Ctx, it, new Box(cell.X, cell.Y + 53 * S, cell.W, 22 * S), watch.Now);
                return;
            }
    }

    /// <summary>What was just made is given its name where it shows, as in Explorer, once it does: on the card that is out, or on the one it was sorted into.</summary>
    bool NameNext()
    {
        var (path, until) = nameNext!.Value;
        if (Environment.TickCount64 > until) { nameNext = null; return false; }
        foreach (var s in sheets)
        {
            int at = s.Items.FindIndex(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (at < 0) continue;
            int row = at / s.Cols;
            s.Scroll.Target = Math.Clamp(s.Scroll.Target, Math.Max(0, row - s.Shown + 1), row);
            if (!s.Slide.AtRest || !s.Fold.AtRest || !s.Scroll.AtRest || !Live(s)) return true;
            nameNext = null;
            NameItem(s.Items[at]);
            return false;
        }
        if (Folders.FirstOrDefault(t => t.Items.Any(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) is { } home
            && !(sheets.Count > 0 && sheets[0].Owner == home)) OpenTab(home, pin: true);
        return true;
    }

    /// <summary>A new file or folder was made on a card: into that card when it is one of the user's own, and named next.</summary>
    void Made(string path, CustomFolder? own)
    {
        if (own is not null) PutIn(own, [path]);
        nameNext = (path, Environment.TickCount64 + 5000);
        watch.Now();
        Dirty = true;
    }

    /// <summary>
    /// Pastes onto a card of the desktop's: as onto the desktop, and into the card when it is one of the user's own. What
    /// was cut on the desktop itself only changes cards (Windows would say it is there already).
    /// </summary>
    void PasteOnDesktop(CustomFolder? own)
    {
        var (paths, cut) = FileActions.OnClipboard();
        string desktop = DesktopFiles.Roots.First();
        if (cut && paths.Count > 0 && paths.All(FileDrag.OnDesktop))
        {
            if (own is not null) PutIn(own, paths);
            else BackToSorting(paths);
            return;
        }
        if (own is not null) pasted = (own, paths.Select(p => Path.GetFileNameWithoutExtension(p.TrimEnd('\\'))).Where(n => n.Length > 0).ToList(), Environment.TickCount64 + 600_000);
        FileActions.Run(desktop, FileActions.Paste, wrong => { if (wrong is not null) Ctx.Notify(wrong); });
    }

    /// <summary>Called when the keyboard went to another window: the name typed so far is kept.</summary>
    public void KeyboardLost() => FinishName(keep: true);

    public override void OnChar(char ch)
    {
        if (renaming is null) return;
        switch (ch)
        {
            case '\r': FinishName(keep: true); return;
            case '\b': input = inputFresh ? "" : input.Length > 0 ? input[..^1] : ""; break;
            case (char)0x16: input = (inputFresh ? "" : input) + (Win32.ClipboardText() ?? "").Trim(); break;   // Ctrl+V
            default:
                if (char.IsControl(ch)) return;
                input = (inputFresh ? "" : input) + ch;
                break;
        }
        if (input.Length > 24) input = input[..24];
        inputFresh = false;
        caretOn = true;
        blink = 0;
        Dirty = true;
    }

    public override void OnKey(int vk)
    {
        if (renaming is not null && vk == 0x1B) FinishName(keep: false);   // Esc: the old name stays
    }

    void DrawName(Canvas c)
    {
        var f = NameField;
        var color = Colors[(TabOf(renaming!.Name)?.Color ?? renaming.Color) % Colors.Length];
        Shadow(c, f, f.H / 2, 1);
        c.FillRoundRect(f.X, f.Y, f.W, f.H, f.H / 2, new Color4(0.99f, 0.99f, 1, 1));
        c.StrokeRoundRect(f.X + 0.5f, f.Y + 0.5f, f.W - 1, f.H - 1, f.H / 2, color, 1.6f * S);
        float pad = 14 * S;
        string shown = input.Length == 0 ? " " : input;
        float w = Ctx.Canvas.Measure(shown, 13 * S);
        if (inputFresh && input.Length > 0) c.FillRoundRect(f.X + pad - 2 * S, f.CenterY - 10 * S, MathF.Min(w + 4 * S, f.W - 2 * pad), 20 * S, 4 * S, new Color4(0.2f, 0.5f, 1f, 0.25f));
        c.Text(input, f.X + pad, f.Y, f.W - 2 * pad, f.H, 13 * S, Ink, shadow: false);
        if (caretOn && !inputFresh) c.FillRoundRect(f.X + pad + MathF.Min(input.Length == 0 ? 0 : w, f.W - 2 * pad) + 1 * S, f.CenterY - 9 * S, 1.6f * S, 18 * S, 0.8f * S, Ink);
    }

    // ---------- folders of the user's own ----------

    string UniqueName(string wanted, CustomFolder? self)
    {
        var taken = new HashSet<string>(Ctx.DesktopGroups.Groups.Select(g => g.Name).Concat(Set.Groups.Select(g => g.Name)));
        if (self is not null) taken.Remove(self.Name);
        if (!taken.Contains(wanted)) return wanted;
        for (int n = 2; ; n++) if (!taken.Contains($"{wanted} {n}")) return $"{wanted} {n}";
    }

    void SaveCustom()
    {
        Ctx.Store.Save();
        Ctx.DesktopGroups.Refresh();
        Ctx.DesktopGroups.Tick(Set);   // sorted at once, so the cards follow on this frame
    }

    /// <summary>A new folder of the user's own, after the others, in a colour no card has yet (with these files in it), named next.</summary>
    void NewFolder(IEnumerable<string>? paths = null)
    {
        var used = Folders.Select(t => t.Color % Colors.Length).ToHashSet();
        int color = Enumerable.Range(0, Colors.Length).FirstOrDefault(i => !used.Contains(i), Set.Custom.Count % Colors.Length);
        var folder = new CustomFolder { Name = UniqueName(Strings.NewFolderName, null), Color = color };
        if (paths is not null)
        {
            foreach (var other in Set.Custom) other.Paths.RemoveAll(p => paths.Contains(p, StringComparer.OrdinalIgnoreCase));   // in one folder at a time
            folder.Paths.AddRange(paths.Distinct(StringComparer.OrdinalIgnoreCase));
        }
        Set.Custom.Add(folder);
        SaveCustom();
        StartName(folder);
    }

    /// <summary>Into a folder of the user's own, out of any other one it was in.</summary>
    void PutIn(CustomFolder folder, IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            foreach (var other in Set.Custom)
                if (other != folder) other.Paths.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (!folder.Paths.Contains(path, StringComparer.OrdinalIgnoreCase)) folder.Paths.Add(path);
        }
        SaveCustom();
    }

    /// <summary>
    /// Out of the user's own folders: the sorting by type has them again, and the card each one is in now comes out a
    /// little for a moment to show where it went.
    /// </summary>
    void BackToSorting(IReadOnlyCollection<string> paths)
    {
        int taken = Set.Custom.Sum(f => f.Paths.RemoveAll(p => paths.Contains(p, StringComparer.OrdinalIgnoreCase)));
        if (taken > 0) SaveCustom();
        if (Ctx.DesktopGroups.Version != version) { version = Ctx.DesktopGroups.Version; Follow(); }
        foreach (var t in Folders)
            if (t.Custom is null && t.Items.Any(i => paths.Contains(i.Path, StringComparer.OrdinalIgnoreCase))) t.NudgeUntil = Environment.TickCount64 + 3000;
        Dirty = true;
    }

    void DeleteFolder(CustomFolder folder)
    {
        if (sheets.Count > 0 && sheets[0].Title == folder.Name) CloseAll();
        Set.Custom.Remove(folder);
        SaveCustom();
    }

    /// <summary>
    /// Files dropped (from Explorer, or dragged out of a card here): into a folder of the user's own, or a new one on the
    /// +; on a sorted card, or beside the cards, out of the user's own folders again.
    /// </summary>
    public void DropFiles(List<string> paths, Vector2 at)
    {
        if (paths.Count == 0) return;
        if (SheetAt(at) is int k and >= 0)
        {
            if (k == 0 && Ctx.DesktopGroups.Custom(sheets[0].Title) is { } open) PutIn(open, paths);
            else if (k == 0) BackToSorting(paths);
            return;
        }
        var t = TabAt(at) is int i and >= 0 ? tabs[i] : null;
        if (t is { Kind: Kind.Plus }) NewFolder(paths);
        else if (t?.Custom is { } own) PutIn(own, paths);
        else BackToSorting(paths);
    }

    // ---------- the pointer ----------

    /// <summary>The card or button under the pointer (a later card lies over the one before).</summary>
    int TabAt(Vector2 p)
    {
        for (int i = tabs.Count - 1; i >= 0; i--)
            if (tabs[i].Out.Value > 0.3f && TabShown(tabs[i]).Inflate(1 * S).Contains(p)) return i;
        return -1;
    }

    (int Sheet, int Item) CellAt(Vector2 p)
    {
        for (int k = sheets.Count - 1; k >= 0; k--)
        {
            var s = sheets[k];
            if (!Live(s) || !ContentClip(s).Contains(p)) continue;
            for (int i = 0; i < s.Items.Count; i++)
                if (CellRest(s, i).Contains(p)) return (k, i);
        }
        return (-1, -1);
    }

    int StripAt(Vector2 p)
    {
        for (int k = sheets.Count - 1; k >= 0; k--)
            if (sheets[k].Slide.Value > 0.6f && StripBox(sheets[k]).Contains(p)) return k;
        return -1;
    }

    int SheetAt(Vector2 p)
    {
        for (int k = 0; k < sheets.Count; k++) if (SheetBox(sheets[k]).Contains(p)) return k;
        return -1;
    }

    DesktopItem? CellItem((int Sheet, int Item) cell) =>
        cell.Sheet >= 0 && cell.Sheet < sheets.Count && cell.Item >= 0 && cell.Item < sheets[cell.Sheet].Items.Count ? sheets[cell.Sheet].Items[cell.Item] : null;

    public override void OnPointerMove(Vector2 p)
    {
        pointerIn = true;
        if (press != Press.None) { Drag(p); return; }
        var from = Trail(p);
        still = 0;
        Look(p);
        // On another card, or a folder in what's out: it comes out at once (the user wants no wait), unless
        // the pointer is heading into what's out already and only crossing it on the way.
        if (!WantsSwitch()) switchWaiting = false;
        else if (Aiming(from, p)) switchWaiting = true;
        else { switchWaiting = false; Switch(); }
    }

    /// <summary>What the pointer is on.</summary>
    void Look(Vector2 p)
    {
        int sheet = SheetAt(p);
        var cell = sheet >= 0 ? CellAt(p) : (-1, -1);
        int strip = sheet >= 0 ? StripAt(p) : -1;
        int tab = sheet >= 0 ? -1 : TabAt(p);
        bool changed = false;
        if (tab != hoverTab) { hoverTab = tab; changed = true; }
        if (cell != hoverCell) { hoverCell = cell; changed = true; }
        if (strip != hoverStrip) { hoverStrip = strip; changed = true; }
        if (cell != slidUnder) slidUnder = (-1, -1);
        if (changed) { layoutDirty = true; Dirty = true; }
    }

    /// <summary>Where the pointer was about 0.1 s ago (where it came in, if it has just come): the way it is going.</summary>
    Vector2 Trail(Vector2 p)
    {
        long now = Environment.TickCount64;
        trail.RemoveAll(e => now - e.Ms > 120);
        var from = trail.Count > 0 ? trail[0].At : p;
        trail.Add((now, p));
        if (trail.Count > 24) trail.RemoveAt(0);
        return from;
    }

    /// <summary>The card or the folder under the pointer isn't the one out.</summary>
    bool WantsSwitch()
    {
        if (dragging || Naming || holdForPicture || Ctx.MenuOpen()) return false;
        if (hoverTab >= 0 && hoverTab < tabs.Count && tabs[hoverTab].Kind == Kind.Folder)
            return !(sheets.Count > 0 && sheets[0].Owner == tabs[hoverTab]);
        // Not what only slid under the pointer as the first card folded back: each would open the next, by itself.
        if (shifted || hoverCell == slidUnder) return false;
        return CellItem(hoverCell) is { IsFolder: true } && sheets[hoverCell.Sheet].Open != hoverCell.Item;
    }

    void Switch()
    {
        if (!WantsSwitch()) return;
        if (hoverTab >= 0) OpenTab(tabs[hoverTab], pin: false);
        else OpenChild(hoverCell.Sheet, hoverCell.Item);
    }

    /// <summary>
    /// The pointer is heading into what's out beyond it (the line it is moving along meets that card's near side):
    /// a card or folder it crosses on the way doesn't take over (as with a menu's submenu).
    /// </summary>
    bool Aiming(Vector2 from, Vector2 to)
    {
        var target = hoverTab >= 0 ? sheets.FirstOrDefault() : hoverCell.Sheet + 1 < sheets.Count ? sheets[hoverCell.Sheet + 1] : null;
        if (target is null || target.Slide.Value < 0.3f) return false;
        float du = OutOf(to) - OutOf(from), gap = target.Base - OutOf(to);
        if (du < 2 * S || gap < 0) return false;
        float a = AlongOf(to) + (AlongOf(to) - AlongOf(from)) / du * gap;
        return a >= target.Now0 - 8 * S && a <= target.Now1 + 8 * S;
    }

    public override void OnPointerLeave()
    {
        pointerIn = false;
        switchWaiting = false;
        trail.Clear();
        if (press != Press.None) return;
        hoverTab = -1;
        hoverCell = (-1, -1);
        hoverStrip = -1;
        Dirty = true;
    }

    public override bool OnPointerDown(Vector2 p)
    {
        if (renaming is not null && NameField.Contains(p)) return false;
        if (renaming is not null) FinishName(keep: true);
        if (RenameBox.IsOpen) { RenameBox.Close(keep: true); return false; }   // as in Explorer: the click only ends the typing
        pressAt = p;
        dragging = false;
        if (SheetAt(p) >= 0)
        {
            if (StripAt(p) is int k and >= 0)
            {
                press = Press.Strip;
                pressStrip = k;
                return true;
            }
            var cell = CellAt(p);
            if (CellItem(cell) is null) return false;
            press = Press.Cell;
            pressCell = cell;
            return true;
        }
        if (TabAt(p) is int i and >= 0)
        {
            press = Press.Tab;
            pressTab = i;
            grab = AlongOf(p) - (deckA0 + deckA1) / 2;
            return true;   // keep the mouse: dragging moves the cards
        }
        return false;
    }

    /// <summary>Held: a card or the handle drags all the cards; a file or folder drags out, as from Explorer.</summary>
    void Drag(Vector2 p)
    {
        if (!dragging && Vector2.Distance(p, pressAt) < 6 * S) return;
        if (press == Press.Cell)
        {
            if (CellItem(pressCell) is { } item)
            {
                press = Press.None;
                pressCell = (-1, -1);
                // Let go on the desktop, where it is already: out of the user's own folder, back among the sorted ones.
                if (FileDrag.Start(GlassWindow.HwndOf(this), item.Path)) BackToSorting([item.Path]);
                Dirty = true;
            }
            return;
        }
        if (press != Press.Tab) return;
        if (!dragging) { dragging = true; CloseAll(); hoverTab = -1; }
        // The nearest edge takes them, once the pointer is clearly nearer it than the one they're on.
        float Dist(string edge) => edge switch { "right" => Ctx.Width - p.X, "top" => p.Y - TopInset, "bottom" => Ctx.Height - Ctx.DockReserved - p.Y, _ => p.X };
        string[] edges = ["left", "right", "top", "bottom"];
        string near = edges.MinBy(Dist)!;
        string current = pendingEdge ?? Edge;
        if (near != current && Dist(current) > Dist(near) + 40 * S && Dist(current) > 110 * S)
        {
            pendingEdge = near == Edge ? null : near;
            grab = 0;
            if (pendingEdge is null) Fan(true);
        }
        if (pendingEdge is null)
        {
            float len = deckA1 - deckA0, mid = Math.Clamp(AlongOf(p) - grab, AlongMin + len / 2, MathF.Max(AlongMin + len / 2, AlongMax - len / 2));
            Set.Along = Math.Clamp(mid / EdgeLen, 0, 1);
        }
        else pendingAlong = Math.Clamp((pendingEdge is "left" or "right" ? p.Y : p.X) / (pendingEdge is "left" or "right" ? Ctx.Height : Ctx.Width), 0, 1);
        layoutDirty = true;
        Dirty = true;
    }

    public override void OnPointerUp(Vector2 p)
    {
        var was = press;
        press = Press.None;
        if (dragging)
        {
            dragging = false;
            Ctx.Store.Save();
            layoutDirty = true;
            Dirty = true;
            return;
        }
        switch (was)
        {
            case Press.Tab when pressTab >= 0 && pressTab < tabs.Count:
            {
                var t = tabs[pressTab];
                if (t.Kind == Kind.Plus) NewFolder();
                else if (t.Kind == Kind.Handle) Ctx.ShowMenu(DeckMenu());
                else if (sheets.Count > 0 && sheets[0].Owner == t)
                {
                    // Out already (the pointer rested on it): the click keeps it out; a second one puts it away.
                    if (pinned) CloseAll();
                    else pinned = true;
                }
                else OpenTab(t, pin: true);
                break;
            }
            case Press.Strip when pressStrip >= 0 && pressStrip < sheets.Count:
                if (pressStrip == 0) CloseAll();
                else CloseFrom(pressStrip);   // back to the card it came out of
                break;
            case Press.Cell when CellItem(pressCell) is { } it:
            {
                var s = sheets[pressCell.Sheet];
                if (it.IsFolder && s.Open != pressCell.Item) OpenChild(pressCell.Sheet, pressCell.Item);
                else OpenItem(it);
                break;
            }
        }
        pressTab = pressStrip = -1;
        pressCell = (-1, -1);
        layoutDirty = true;
        Dirty = true;
    }

    /// <summary>The mouse went elsewhere while held: the cards stay where they were dragged to.</summary>
    public override void OnCaptureLost()
    {
        if (dragging) Ctx.Store.Save();
        dragging = false;
        press = Press.None;
        pressCell = (-1, -1);
        layoutDirty = true;
    }

    public override void OnWheel(Vector2 p, int delta)
    {
        int k = SheetAt(p);
        if (k < 0) return;
        var s = sheets[k];
        if (s.Rows <= s.Shown) return;
        RenameBox.Close(keep: true);   // it stays where it is, its name would scroll away under it
        s.Scroll.Target = Math.Clamp(MathF.Round(s.Scroll.Target) - MathF.Sign(delta) * Math.Max(1, Math.Abs(delta) / 120), 0, s.Rows - s.Shown);
        Dirty = true;
    }

    // ---------- menus ----------

    List<(string?, Action?)> DeckMenu()
    {
        string[] edges = ["left", "right", "top", "bottom"];
        var items = new List<(string?, Action?)>
        {
            (ContextMenu.Choice(Set.ShowTabs, Strings.TabsShow), () => ShowTabs(true)),
            (ContextMenu.Choice(!Set.ShowTabs, Strings.TabsTuck), () => ShowTabs(false)),
            (null, null),
        };
        for (int i = 0; i < edges.Length; i++)
        {
            string edge = edges[i];
            items.Add((ContextMenu.Choice(Edge == edge, Strings.EdgeNames[i]), () => MoveTo(edge)));
        }
        items.AddRange([
            (null, null),
            (Strings.NewOwnFolder, () => NewFolder()),
            (Strings.OpenInExplorer, () => AppLauncher.Open(DesktopFiles.Roots.First())),
            (Strings.FoldersToDock, () => { Set.Place = "dock"; CloseAll(); Ctx.Store.Save(); Ctx.ApplySettings(true); }),
            (null, null),
            (Strings.DesktopSettings, Ctx.OpenDesktopSettings),
        ]);
        return items;
    }

    void ShowTabs(bool on)
    {
        Set.ShowTabs = on;
        seenShowTabs = on;
        if (on) Fan(true);
        else fanned = false;
        Ctx.Store.Save();
        layoutDirty = true;
        Dirty = true;
    }

    /// <summary>To another edge: the cards go in, then come out there one after another.</summary>
    void MoveTo(string edge)
    {
        if (edge == Edge) return;
        CloseAll();
        pendingEdge = edge;
        Ctx.Store.Save();
        Dirty = true;
    }

    void OpenItem(DesktopItem it)
    {
        Ctx.DesktopGroups.Seen(it.Path);
        AppLauncher.Open(it.Path);
        Dirty = true;
    }

    List<(string?, Action?)> ItemMenu(DesktopItem it, int level)
    {
        var items = FileMenu.Of(Ctx, it, () => OpenItem(it), () => NameItem(it), watch.Now);
        var own = level == 0 && sheets.Count > 0 ? Ctx.DesktopGroups.Custom(sheets[0].Title) : null;
        if (own is not null)
        {
            items.Add((null, null));
            items.Add((Strings.TakeOutOfFolder, () => BackToSorting([it.Path])));
        }
        else
        {
            var into = Set.Custom.Where(f => !f.Paths.Contains(it.Path, StringComparer.OrdinalIgnoreCase)).Take(8).ToList();
            if (into.Count > 0) items.Add((null, null));
            foreach (var f in into) items.Add((Strings.PutInFolder(f.Name), () => PutIn(f, [it.Path])));
        }
        items.AddRange(FileMenu.End(Ctx, it));
        return items;
    }

    /// <summary>What can be done to a card of the user's own (not to what is in it).</summary>
    List<(string?, Action?)> OwnMenu(CustomFolder own) =>
    [
        (Strings.RenameOwnFolder, () => StartName(own)),
        (Strings.RecolorFolder, () => { own.Color = (own.Color + 1) % Colors.Length; SaveCustom(); }),
        (Strings.DeleteOwnFolder, () => DeleteFolder(own)),
    ];

    public override void OnRightClick(Vector2 p)
    {
        var cell = CellAt(p);
        if (CellItem(cell) is { } it) { Ctx.ShowAppMenu(ItemMenu(it, cell.Sheet)); return; }
        Tab? t = null;
        int sheet = SheetAt(p);
        // The empty space on a card: what can be made or put there.
        if (sheet >= 0 && StripAt(p) < 0)
        {
            var s = sheets[sheet];
            var on = s.Parent is null ? Ctx.DesktopGroups.Custom(s.Title) : null;
            string folder = s.Folder ?? DesktopFiles.Roots.First();
            var space = FileMenu.Space(Ctx, folder, path => Made(path, on), s.Folder is null ? () => PasteOnDesktop(on)
                : () => FileActions.Run(folder, FileActions.Paste, wrong => Ctx.OnUi.Enqueue(() => { if (wrong is not null) Ctx.Notify(wrong); watch.Now(); })));
            if (s.Folder is not null) Ctx.ShowAppMenu(space);
            else Ctx.ShowMenu([.. space, (null, null), .. on is null ? DeckMenu() : OwnMenu(on)]);
            return;
        }
        if (sheet == 0 && StripAt(p) == 0) t = sheets[0].Owner;
        else if (sheet < 0 && TabAt(p) is int i and >= 0) t = tabs[i];
        if (t?.Custom is { } own)
        {
            Ctx.ShowMenu([.. OwnMenu(own), (null, null), .. DeckMenu()]);
            return;
        }
        Ctx.ShowMenu(DeckMenu());
    }

    // ---------- pictures (offscreen screenshots) ----------

    /// <summary>
    /// For screenshots, everything at rest: "rest" (the cards), "pill" (tucked away), "fan" (out of the bar), "hover"
    /// (the pointer on the last card, its neighbours lifted a little), "open" (the first group with a folder in it out),
    /// "deep" (and folders inside it, three at most), "new" (the group with the newest file out, and the mark its card
    /// gets), "name" (a new folder of the user's own being named), "menu" (as "open", for the menu of the item pointed at).
    /// </summary>
    public void Preview(string state)
    {
        holdForPicture = true;
        Ctx.DesktopGroups.Tick(Set);
        version = Ctx.DesktopGroups.Version;
        Follow();
        seenEdge = Edge;
        seenShowTabs = Set.ShowTabs;
        if (state is "pill" or "fan") { Set.ShowTabs = false; seenShowTabs = false; }
        if (state == "fan") Fan(true);
        Settle();
        if (state is "open" or "deep" or "new" or "menu")
        {
            int g = Folders.ToList().FindIndex(t => t.Items.Any(i => state == "new" ? Ctx.DesktopGroups.IsNew(i) : i.IsFolder));
            var first = Folders.ElementAtOrDefault(Math.Max(0, g));
            if (first is not null)
            {
                OpenTab(first, pin: true);
                Settle();
                first.Fresh = state == "new";
                if (state == "deep")
                    for (int k = 0; k < 3 && k < sheets.Count; k++)
                    {
                        int f = sheets[k].Items.FindIndex(i => i.IsFolder);
                        if (f < 0) break;
                        OpenChild(k, f);
                        Settle();
                    }
                var last = sheets[^1];
                if (last.Items.Count > 1) hoverCell = (sheets.Count - 1, 1);
            }
        }
        if (state == "name")
        {
            var folder = new CustomFolder { Name = UniqueName(Strings.NewFolderName, null), Color = 4 };
            Set.Custom.Add(folder);
            Ctx.DesktopGroups.Refresh();
            Ctx.DesktopGroups.Tick(Set);
            version = Ctx.DesktopGroups.Version;
            Follow();
            Settle();
            StartName(folder);
            input = Strings.NewFolderName;
        }
        if (state == "hover" && Folders.LastOrDefault() is { } hovered)
        {
            hoverTab = tabs.IndexOf(hovered);
            pictureAlong = hovered.Start.Value + hovered.Len * squeeze / 2;
        }
        layoutDirty = true;
    }

    /// <summary>For a picture of its menu: the middle of the item pointed at.</summary>
    public Vector2? PreviewCell => CellItem(hoverCell) is null ? null : CellRest(sheets[hoverCell.Sheet], hoverCell.Item) is var b ? new Vector2(b.CenterX, b.CenterY) : null;

    /// <summary>Every spring at its target (and the cards placed), for a still picture.</summary>
    void Settle()
    {
        for (int round = 0; round < 3; round++)
        {
            Layout();
            foreach (var t in tabs)
            {
                t.Wait = 0;
                t.Out.Snap(Set.ShowTabs || fanned ? 1 : 0);
                t.Start.Snap(t.Start.Target);
                t.Lift.Snap(sheets.Count > 0 && sheets[0].Owner == t ? 1 : 0);
            }
            foreach (var s in sheets) { s.Slide.Snap(1); s.Fold.Snap(s.Fold.Target); }
            leaving.Clear();
        }
        Layout();
    }
}
