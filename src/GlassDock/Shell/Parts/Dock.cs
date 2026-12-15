using System.Numerics;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using GlassDock.Native;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// The Dock, in sections split by thin lines like the macOS Dock: Start, All apps and
/// Task view, the taskbar's apps (pinned in taskbar order, then running ones) and the
/// user's own extra icons; then the desktop's folders (the desktop files by type: rest
/// the pointer on one and its tree grows up, see FolderPopup); then the tray (a chevron
/// that the notification-area programs and whatever was dropped on the Dock come
/// shooting out of: TrayPopup) and, when it's set to live here, the time with CPU / GPU
/// and the Control Center switch; last, the one-click launchers (each opens several apps
/// at once) and a + to make one.
/// Icons can be dragged: along the Dock to reorder, onto the tray to put them in it,
/// up and out to remove them; the Dock itself is dragged up and down by its edges.
/// The icon under the pointer grows like the macOS Dock (amount and reach come from
/// the settings), neighbours make room, names show above, launches bounce, and an
/// animal can walk along it (on the grass, the line, or the slab).
/// </summary>
public sealed partial class Dock : ShellPart
{
    enum Kind { DockControl, Start, AllApps, TaskView, App, Extra, Folder, Tray, Status, Launch, NewLaunch }
    enum StatusPart { None, Stats, Time, ControlCenter }

    /// <summary>Which section a slot is in: apps, desktop folders, tray and time.</summary>
    static int Section(Kind k) => k switch { Kind.Folder => 1, Kind.Tray or Kind.Status or Kind.DockControl => 2, Kind.Launch or Kind.NewLaunch => 3, _ => 0 };

    /// <summary>Something in the tray: a tray program (App set) or an item the user dropped on the Dock.</summary>
    public sealed record TrayEntry(string Name, string Path, TrayApp? App);

    sealed class Slot(Kind kind, string key)
    {
        public Kind Kind = kind;
        public string Key = key;
        public DockApp? App;
        public DockExtra? Extra;
        public string? Group;         // a desktop folder: its group's name
        public LaunchGroup? Launch;   // a one-click launcher
        public string Label = "";
        public bool Running, Active;
        public bool Tray;             // running with only a tray icon: a dot all the same
        public bool Alert;            // its program is asking for attention (a new message), until one of its windows is looked at
        public Spring Scale = new(1, 0.2f, 0.82f, 0.0005f);
        public Spring Bounce = new(0, 0.42f, 0.32f);
        // Hiding (see DockHiding.cs): how far it has fallen, whether it has been seen in place yet, and how long it pokes up over the edge.
        public readonly Faller Fall = new();
        public bool Placed;
        public float PeekFor;
    }

    readonly List<Slot> slots = [];
    static readonly Color4 AlertColor = new(1, 0.55f, 0.12f, 1), AlertGlow = new(1, 0.5f, 0.1f, 0.8f);
    readonly Rink rink = new();
    /// <summary>The ice and its animals (drawn in their own window, <see cref="IceScene"/>).</summary>
    public Rink Rink => rink;
    int hover = -1;
    // The icon the magnification centers on: from the Dock's resting layout, so it stays
    // put while the pointer moves within one icon (nothing is redrawn) and never flickers.
    int focus = -1;
    // dragging an icon
    Slot? dragSlot;
    bool dragging, refreshPending, dropToTray;
    Vector2 pressPos, dragPos;
    // dragging the Dock itself up and down
    bool moveArmed, movingDock;
    float moveStartMargin, moveStartOffset;

    DockSettings Set => Ctx.Config.Dock;
    float Icon => Math.Clamp(Set.IconSize, 24, 160) * S * fit;
    /// <summary>
    /// How far the icons are shrunk so the Dock fits across the screen (1: not at all): on a narrow screen, a
    /// laptop's, with many apps open, they get smaller rather than run off its edges.
    /// </summary>
    float fit = 1;

    /// <summary>Works out <see cref="fit"/>: the resting Dock no wider than the screen, less a margin either side.</summary>
    bool FitToScreen()
    {
        float was = fit, room = Ctx.Width - 16 * S;
        fit = 1;
        for (int k = 0; k < 4 && BaseWidth > room; k++) fit = MathF.Max(0.4f, fit * room / BaseWidth);
        return MathF.Abs(fit - was) > 0.0001f;
    }
    float Gap => Math.Max(0, Set.Gap) * S;
    /// <summary>
    /// The room after slot i: the gap set for the icons, except between the small controls at the right end
    /// (the tray's chevron, the figures and the time, the Dock's switch). Those are one row of their own,
    /// evenly spaced by what's drawn (outside the soft style, <see cref="GroupGap"/> from ink to ink); with
    /// the icons' gap there (40 px, seen 12-06) the chevron stood far off from the figures beside it.
    /// </summary>
    float GapAfter(int i)
    {
        if (i + 1 >= slots.Count || InBar(slots[i].Kind) || InBar(slots[i + 1].Kind)) return Gap;
        if (Soft) return MathF.Min(Gap, StatusGap);
        return MathF.Max(0, GroupGap - InkPad(slots[i].Kind) - InkPad(slots[i + 1].Kind));
    }
    /// <summary>Outside the soft style, how far apart the right end's controls are, ink to ink: a little more than a figure is tall.</summary>
    float GroupGap => StatsFont * 1.15f;
    /// <summary>Room inside a slot either side of what's drawn (the Dock switch's tile spans 70% of its slot; the rest are as wide as their ink).</summary>
    float InkPad(Kind k) => k == Kind.DockControl ? Icon * 0.15f : 0;
    /// <summary>All the room between the slots.</summary>
    float Gaps
    {
        get
        {
            float g = 0;
            for (int i = 0; i + 1 < slots.Count; i++) g += GapAfter(i);
            return g;
        }
    }
    // Round the icons; the soft style's slab is roomier, its buttons sitting in it with space round them.
    float PadX => Icon * (Soft ? 20 : 15) / 56;
    float PadY => Icon * (Soft ? 14 : 11) / 56;
    /// <summary>The soft style with the apps (and the folders, the launchers) in one long bar each, not on a button each.</summary>
    bool Bars => Soft && Set.SoftBar;
    /// <summary>What goes in a bar: everything but the tray's chevron, the time's row and the Dock's controls.</summary>
    static bool InBar(Kind k) => k is not (Kind.Tray or Kind.Status or Kind.DockControl);
    /// <summary>How wide a slot is for its height: in the soft style a long button (square in a bar); else square.</summary>
    float StretchOf(Kind k) => !Soft || Bars && InBar(k) ? 1 : 1.4f;
    /// <summary>How far apart the apps are, for their height.</summary>
    float Stretch => StretchOf(Kind.App);
    /// <summary>A bar's ends: the room between its first and last icons and its edges.</summary>
    float BarPad => Icon * 0.16f + Gap * 0.5f;
    // The line style's line (the ice style's snow) sits ShelfGap below the icons; the animals walk on it.
    float ShelfRoom => Line ? Math.Clamp(Set.ShelfGap, 0, 120) * S : 0;
    float BottomPad => Line ? PadY * 0.6f : PadY;
    float DockHeight => MathF.Max(Icon + PadY + ShelfRoom + BottomPad, HasBody(Set.Style) ? Math.Clamp(Set.Height, 0, 600) * S : 0);
    /// <summary>The Dock's middle across the screen: the screen's middle, moved as far as the user dragged it (kept on the screen).</summary>
    float CenterX
    {
        get
        {
            float half = BaseWidth / 2, x = Ctx.Width / 2f + Set.OffsetX * S;
            return Math.Clamp(x, MathF.Min(half, Ctx.Width / 2f), MathF.Max(Ctx.Width - half, Ctx.Width / 2f));
        }
    }
    /// <summary>How much wider the Dock is than its icons need (the width the user set); the icons stay in its middle.</summary>
    float Spare(float content) => HasWidth(Set.Style) ? MathF.Max(0, MathF.Min(Set.Width * S, Ctx.Width) - content) : 0;
    /// <summary>In a Dock taller than its icons need, how far up they sit (no further than the room there is).</summary>
    float Rise => HasBody(Set.Style) ? Math.Clamp(Set.IconRise * S, 0, DockHeight - (Icon + PadY + ShelfRoom + BottomPad)) : 0;
    /// <summary>Where the line under the icons is drawn.</summary>
    float LineY(Box dock) => dock.Bottom - BottomPad - Rise;
    float IconsBottom(Box dock) => dock.Bottom - BottomPad - ShelfRoom - Rise;
    float Magnify => Math.Clamp(Set.Magnify, 1, 3f);
    float Grow => Icon * (Magnify - 1);
    float LabelRoom => 46 * S;
    // The line between two sections stands in the middle of one gap (with a little room either side however
    // close the icons are). It used to add a second gap and 16 px of its own, which read as room belonging
    // to the icon after it (12-06: "why does the tray button need so much room": 48 px of line before a
    // 10 px chevron). Bars keep their old spacing: each section is a bar of its own, set further apart.
    float LineW => Bars ? 16 * S : 4 * S;
    float LineSide => Bars ? Gap : MathF.Max(Gap / 2, Icon * 0.3f);
    /// <summary>What a line adds to the gap already there.</summary>
    float LineStep => 2 * LineSide + LineW - Gap;
    int firstRight;                  // index of the first slot after the apps (folders, tray, time)
    int[] linesBefore = [];          // for each slot, how many lines come before it
    int Lines => linesBefore.Length == 0 ? 0 : linesBefore[^1];
    // the desktop folders
    public FolderPopup? Folders { get; set; }
    int groupsVersion = -1;
    float folderHover;
    Slot? closedByClick;   // a folder closed with a click stays closed until the pointer leaves it
    // the one-click launchers: an Open dialog that's up, and what to do with its answer
    Task<string[]>? picking;
    Action<string[]>? picked;
    int dropToLaunch = -1;   // the launcher a dragged icon is over
    // the time, when it lives in the Dock
    StatusPart statusHover;
    // the tray's chevron turns over while the tray is open
    Spring trayTurn = new(0, 0.32f, 0.78f, 0.002f);
    List<TrayApp> trayApps = [];
    /// <summary>What the tray holds: the programs with a tray icon up (as on the taskbar, also those open or kept in the Dock; not hidden ones), then the dropped items.</summary>
    public List<TrayEntry> TrayEntries { get; private set; } = [];
    Task<List<TrayApp>>? trayTask;
    float trayClock;
    readonly Dictionary<string, Vortice.Direct2D1.ID2D1Bitmap1?> snapshots = new(StringComparer.OrdinalIgnoreCase);

    public Dock(ShellContext ctx) : base(ctx) => Refresh();

    /// <summary>Above this (pixels at 100%) the Dock floats over windows instead of keeping a strip at the bottom free.</summary>
    const float FloatAbove = 160;
    /// <summary>Height to reserve at the bottom of the screen (none once the Dock was dragged well up, nor while it hides).</summary>
    public float ReservedHeight => Set.AutoHide || Set.BottomMargin > FloatAbove ? 0 : DockHeight + Math.Max(0, Set.BottomMargin) * S + 6 * S;
    /// <summary>How high the Dock can go: up to the status block's strip.</summary>
    public float MaxMargin => MathF.Max(0, (Ctx.Height - DockHeight - TopBar.Height(S)) / S);

    /// <summary>For a check: each app icon and its dot ("window", "tray" or nothing).</summary>
    public string DescribeDots() => string.Join("; ", slots.Where(s => s.Kind is Kind.App or Kind.Extra)
        .Select(s => $"{s.Label} {(s.Running ? "window" : s.Tray ? "tray" : "-")}"));

    /// <summary>Rebuilds the slot list from the current apps, keeping each icon's animation state.</summary>
    public void Refresh()
    {
        if (dragging) { refreshPending = true; return; }   // the icons are being rearranged by hand
        var old = slots.ToDictionary(s => s.Key);
        // The slots are reused and their states set again below: what they were, to see a dot change (12-13: compared
        // with themselves, a dot appearing or going waited for something else to redraw the Dock).
        var was = slots.Select(s => (s.Running, s.Tray, s.Active)).ToList();
        var next = new List<Slot>();
        if (Set.SystemIcons)
        {
            next.Add(Take(old, Kind.Start, "start", Strings.Start));
            next.Add(Take(old, Kind.AllApps, "allapps", Strings.AllApps));
            next.Add(Take(old, Kind.TaskView, "taskview", Strings.TaskView));
        }
        var hidden = new HashSet<string>(Set.Hidden, StringComparer.OrdinalIgnoreCase);
        // A running app the user chose to keep in the Dock shows on its kept icon, not twice.
        var keptRunning = new Dictionary<DockExtra, DockApp>();
        foreach (var extra in Ctx.Config.DockExtras)
            if (KeptApp(extra) is { } running) keptRunning[extra] = running;

        foreach (var app in Ctx.Apps)
        {
            if (app.Pinned && !app.Running && hidden.Contains(app.Path)) continue;
            if (keptRunning.ContainsValue(app)) continue;
            var s = Take(old, Kind.App, "app:" + app.Path.ToLowerInvariant() + (app.Pinned ? "" : ":run"), app.Name);
            s.App = app;
            s.Running = app.Running;
            s.Tray = app.InTray;
            s.Active = app.Active;
            next.Add(s);
        }
        foreach (var extra in Ctx.Config.DockExtras)
        {
            var s = Take(old, Kind.Extra, "extra:" + extra.Name, extra.Name);
            s.Extra = extra;
            s.App = keptRunning.GetValueOrDefault(extra);
            var names = ProcessNames(extra);
            s.Running = s.App is not null || names.Length > 0 && Ctx.Apps.Any(a => a.Running && names.Any(n => n.Equals(Path.GetFileNameWithoutExtension(a.Path), StringComparison.OrdinalIgnoreCase)));
            string? kept = AppLauncher.FileOf(extra.Path);
            s.Tray = !s.Running && TaskbarApps.TrayPrograms.Any(p => kept is not null && p.Equals(kept, StringComparison.OrdinalIgnoreCase)
                || names.Any(n => n.Equals(Path.GetFileNameWithoutExtension(p), StringComparison.OrdinalIgnoreCase)));
            s.Active = s.App?.Active == true;
            next.Add(s);
        }
        // The user's own order (from dragging) for everything after the system icons; new ones go last.
        int system = next.TakeWhile(s => s.Kind is Kind.DockControl or Kind.Start or Kind.AllApps or Kind.TaskView).Count();
        if (Set.Order.Count > 0)
        {
            var rest = next.Skip(system).Select((s, i) => (s, i))
                .OrderBy(x => Set.Order.IndexOf(x.s.Key) is int k and >= 0 ? k : Set.Order.Count + x.i).Select(x => x.s);
            next = [.. next.Take(system), .. rest];
        }
        firstRight = next.Count;
        // The tray holds what the taskbar's tray holds, the programs with their icon up now, then the dropped items.
        // A program open in the Dock or kept there is in it too, as a program pinned to the taskbar keeps its tray
        // icon: one closed to the tray must be found there (12-09: a program kept in the Dock was left out of the
        // tray, so with its window closed it had no tray icon at all). Only the icons the user hid stay out.
        var trayHidden = new HashSet<string>(Set.TrayHidden, StringComparer.OrdinalIgnoreCase);
        var entries = trayApps
            .Where(t => !trayHidden.Contains(t.Path))
            .Select(t => new TrayEntry(t.Name, t.Path, t))
            .Concat(Set.RightItems.Select(path => new TrayEntry(ItemName(path), path, null)))
            .ToList();
        if (Set.TrayOrder.Count > 0)
        {
            int Rank(TrayEntry e) { int k = Set.TrayOrder.FindIndex(p => p.Equals(e.Path, StringComparison.OrdinalIgnoreCase)); return k < 0 ? int.MaxValue : k; }
            entries = [.. entries.Select((e, i) => (e, i)).OrderBy(x => Rank(x.e)).ThenBy(x => x.i).Select(x => x.e)];
        }
        // The desktop folders, when they live in the Dock.
        if (Ctx.Config.Desktop.Enabled && Ctx.Config.Desktop.Place == "dock")
            foreach (var g in Ctx.DesktopGroups.Groups)
            {
                var s = Take(old, Kind.Folder, "folder:" + g.Name, g.Name);
                s.Group = g.Name;
                next.Add(s);
            }
        if (Set.TrayLine) next.Add(Take(old, Kind.Tray, "tray", Strings.TrayTitle));
        if (Ctx.StatusInDock) next.Add(Take(old, Kind.Status, "status", ""));
        // The one-click launchers, then a + to make one.
        if (Set.LaunchSection)
        {
            for (int i = 0; i < Set.Launchers.Count; i++)
            {
                var group = Set.Launchers[i];
                var s = Take(old, Kind.Launch, $"launch:{i}:{group.Name}", group.Name);
                s.Launch = group;
                s.Running = group.Apps.Any(a => IsRunning(a));
                next.Add(s);
            }
            next.Add(Take(old, Kind.NewLaunch, "launch:+", Strings.NewLauncher));
        }
        next.Add(Take(old, Kind.DockControl, "dockcontrol", Strings.DockControl));   // the Dock's own controls, last
        bool changed = next.Count != slots.Count || next.Select((s, i) => s != slots[i] || (s.Running, s.Tray, s.Active) != was[i]).Any(b => b)
            || !entries.Select(e => e.Path).SequenceEqual(TrayEntries.Select(e => e.Path));
        TrayEntries = entries;
        slots.Clear();
        slots.AddRange(next);
        CountLines();
        if (changed) Dirty = true;
    }

    /// <summary>The room before slot i besides the slots and their gaps: the lines between sections, and the bars' ends.</summary>
    float Extra(int i)
    {
        float x = linesBefore[i] * LineStep;
        if (Bars)
            for (int j = 0; j <= i; j++)
            {
                if (BarStart(j)) x += BarPad;
                if (j < i && BarEnd(j)) x += BarPad;
            }
        return x;
    }
    float ExtraAll => slots.Count == 0 ? 0 : Extra(slots.Count - 1) + (Bars && BarEnd(slots.Count - 1) ? BarPad : 0);
    bool BarStart(int i) => InBar(slots[i].Kind) && (i == 0 || !InBar(slots[i - 1].Kind) || Section(slots[i - 1].Kind) != Section(slots[i].Kind));
    bool BarEnd(int i) => InBar(slots[i].Kind) && (i == slots.Count - 1 || !InBar(slots[i + 1].Kind) || Section(slots[i + 1].Kind) != Section(slots[i].Kind));

    /// <summary>A line goes wherever the section changes.</summary>
    void CountLines()
    {
        linesBefore = new int[slots.Count];
        int n = 0;
        for (int i = 0; i < slots.Count; i++)
        {
            if (i > 0 && Section(slots[i].Kind) != Section(slots[i - 1].Kind)) n++;
            linesBefore[i] = n;
        }
    }

    static string ItemName(string path)
    {
        if (Directory.Exists(path)) return Path.GetFileName(path.TrimEnd('\\'));
        // A Store app ("shell:AppsFolder\Publisher.Name_hash!App"): its name part.
        if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            string id = path[(path.LastIndexOf('\\') + 1)..];
            id = id.Split('!')[0].Split('_')[0];
            return id[(id.LastIndexOf('.') + 1)..];
        }
        return Path.GetFileNameWithoutExtension(path);
    }

    /// <summary>Things dropped on the Dock go in the tray (and stay there); the tray opens to show them.</summary>
    public void AddRightItems(IEnumerable<string> paths)
    {
        foreach (var p in paths)
            if (!Set.RightItems.Contains(p, StringComparer.OrdinalIgnoreCase)) Set.RightItems.Add(p);
        if (!Set.TrayLine) Set.TrayLine = true;
        Ctx.Store.Save();
        Refresh();
        Ctx.SetPanel("tray");
    }

    /// <summary>The Dock controls icon, for its panel to open above.</summary>
    public Box ControlBox => slots.FindIndex(s => s.Kind == Kind.DockControl) is int c and >= 0 ? IconBox(c) : TrayBox;

    /// <summary>The tray icon, for the pop-up to open above.</summary>
    public Box TrayBox => slots.FindIndex(s => s.Kind == Kind.Tray) is int t and >= 0 ? IconBox(t) : new Box(Ctx.Width / 2f, DockBox.Y, 0, 0);
    public float DockTop => DockBox.Y;
    /// <summary>Where a right-click menu from the Dock sits: above it, clear of a magnified icon.</summary>
    public float MenuTop => DockBox.Y - Grow - 10 * S;

    /// <summary>A tray entry's picture: the program's own icon, or the picture it shows in the tray (Store apps).</summary>
    public Vortice.Direct2D1.ID2D1Bitmap1? EntryIcon(TrayEntry e) => Ctx.Icons.Get(e.Path) ?? (e.App is { } app ? TraySnapshot(app) : null);

    public void OpenEntry(TrayEntry e, Win32.RECT? anchor = null)
    {
        if (e.App is { } app) TrayApps.Open(app, anchor);
        else AppLauncher.Open(e.Path);
    }

    /// <summary>The second click of a double-click on a tray program: passed on as the taskbar does (a dropped item opened on the first).</summary>
    public void DoubleClickEntry(TrayEntry e)
    {
        if (e.App is { } app) TrayApps.DoubleClick(app);
    }

    /// <summary>Right-click on something in the tray.</summary>
    public List<(string?, Action?)> EntryMenu(TrayEntry e)
    {
        List<(string?, Action?)> items = [(Strings.Open, () => OpenEntry(e)), (Strings.ShowInExplorer, () => AppLauncher.ShowInExplorer(e.Path)), (null, null)];
        if (e.App is { } app)
        {
            items.Add((Strings.TrayHideOne, () => { Set.TrayHidden.Add(e.Path); Ctx.Store.Save(); Refresh(); }));
            // the program's own menu (with its own Quit) comes first when its icon is known; this is for when it isn't
            items.Add((Strings.QuitApp, () => TrayApps.Quit(app)));
        }
        else
        {
            items.Add((Strings.MoveToDock, () => MoveToDock(e.Path)));
            items.Add((Strings.RemoveFromTray, () => { Set.RightItems.RemoveAll(x => x.Equals(e.Path, StringComparison.OrdinalIgnoreCase)); Ctx.Store.Save(); Refresh(); }));
        }
        items.Add((null, null));
        items.Add((Strings.DockSettings, Ctx.OpenDockSettings));
        return items;
    }

    /// <summary>A point over the Dock (or just round it), where a tray icon dragged out of the tray can be let go.</summary>
    public bool Over(Vector2 p) => DockBox.Inflate(24 * S).Contains(p);

    /// <summary>
    /// A tray icon dragged onto the Dock and let go there, as onto the Windows taskbar: it's kept in the Dock
    /// where it was let go. A program keeps its tray icon (a dropped item leaves the tray). A program kept so is
    /// brought up, not started again, when it's already running, even in the tray only (see <see cref="RunExtra"/>).
    /// </summary>
    public void KeepFromTray(TrayEntry entry, Vector2 at)
    {
        if (entry.App is null) Set.RightItems.RemoveAll(x => x.Equals(entry.Path, StringComparison.OrdinalIgnoreCase));
        var extra = new DockExtra
        {
            Name = Ctx.Config.UniqueExtraName(entry.Name),
            Path = entry.Path,
            Process = entry.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(entry.Path) : null,
        };
        Ctx.Config.DockExtras.Add(extra);
        // in the user's order, before the first icon to the right of where it was let go
        var icons = slots.Take(firstRight).Select((s, i) => (s, i)).Where(x => x.s.Kind is Kind.App or Kind.Extra).ToList();
        var order = icons.Select(x => x.s.Key).ToList();
        int before = icons.FindIndex(x => IconBox(x.i).CenterX > at.X);
        order.Insert(before < 0 ? order.Count : before, "extra:" + extra.Name);
        Set.Order = order;
        Ctx.Store.Save();
        Refresh();
    }

    /// <summary>A dropped item taken out of the tray into the Dock, as one of the user's own icons.</summary>
    void MoveToDock(string path)
    {
        Set.RightItems.RemoveAll(x => x.Equals(path, StringComparison.OrdinalIgnoreCase));
        Ctx.Config.DockExtras.Add(new DockExtra { Name = Ctx.Config.UniqueExtraName(ItemName(path)), Path = path });
        Ctx.Store.Save();
        Refresh();
    }

    static string[] ProcessNames(DockExtra extra) =>
        extra.Process?.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    /// <summary>
    /// For a plain kept app (not an action chain): the running taskbar app it stands for,
    /// matched by file or by process name.
    /// </summary>
    DockApp? KeptApp(DockExtra extra)
    {
        string? file = AppLauncher.FileOf(extra.Path);
        var names = ProcessNames(extra);
        return Ctx.Apps.FirstOrDefault(a => !a.Pinned && a.Running &&
            (file is not null && a.Path.Equals(file, StringComparison.OrdinalIgnoreCase)
             || names.Any(n => n.Equals(Path.GetFileNameWithoutExtension(a.Path), StringComparison.OrdinalIgnoreCase))));
    }

    static Slot Take(Dictionary<string, Slot> old, Kind kind, string key, string label)
    {
        if (!old.TryGetValue(key, out var s)) s = new Slot(kind, key);
        s.Label = label;
        return s;
    }

    string? IconKey(Slot s) => s.Kind switch
    {
        Kind.App => s.App!.Path,
        Kind.Extra => s.Extra!.Icon ?? s.Extra.Path,
        _ => null,
    };

    // ---------- layout ----------

    /// <summary>A slot's width at rest: an icon (the tray's chevron is narrower), or the time's own width.</summary>
    float BaseW(int i) => slots[i].Kind switch { Kind.Status => StatusW, Kind.Tray => TrayW, var k => Icon * StretchOf(k) };
    /// <summary>The tray's chevron: as wide as it is drawn (its hover circle reaches into the room round it); in the soft style a button as tall as the time's.</summary>
    float TrayW => Soft ? PillH : Icon * 0.4f;

    float BaseWidth
    {
        get
        {
            float w = 2 * PadX + Gaps + ExtraAll;
            for (int i = 0; i < slots.Count; i++) w += BaseW(i);
            return w + Spare(w);
        }
    }
    float DockBottom => Ctx.Height - Math.Max(0, Set.BottomMargin) * S;

    /// <summary>Center of slot i without any magnification (keeps the falloff stable).</summary>
    float BaseCenter(int i)
    {
        float x = CenterX - BaseWidth / 2 + PadX + Spare(ContentBaseWidth) / 2 + Extra(i);
        for (int j = 0; j < i; j++) x += BaseW(j) + GapAfter(j);
        return x + BaseW(i) / 2;
    }

    float SlotWidth(int i) => slots[i].Kind switch
    {
        Kind.Status => StatusW,
        Kind.Tray => TrayW * slots[i].Scale.Value,
        var k => Icon * StretchOf(k) * slots[i].Scale.Value,
    };

    float CurrentWidth
    {
        get
        {
            float w = 2 * PadX + Gaps + ExtraAll;
            for (int i = 0; i < slots.Count; i++) w += SlotWidth(i);
            return w + Spare(w);
        }
    }

    Box DockBox
    {
        get
        {
            float w = CurrentWidth;
            return new Box(CenterX - w / 2, DockBottom - DockHeight, w, DockHeight);
        }
    }

    /// <summary>Where icon i is drawn this frame (bottom-aligned, growing upwards).</summary>
    Box IconBox(int i)
    {
        var dock = DockBox;
        float x = dock.X + PadX + (dock.W - ContentWidth) / 2;
        for (int j = 0; j < i; j++) x += SlotWidth(j) + GapAfter(j);
        x += Extra(i);
        float w = SlotWidth(i), h = slots[i].Kind == Kind.Status ? Icon : Icon * slots[i].Scale.Value;
        return new Box(x, IconsBottom(dock) - h, w, h);
    }

    /// <summary>Where slot i sits with nothing magnified (pop-ups hang from here, so they don't slide about).</summary>
    Box RestBox(int i)
    {
        float w = BaseW(i), h = Icon;
        return new Box(BaseCenter(i) - w / 2, IconsBottom(RestDock) - h, w, h);
    }

    public override Box Bounds
    {
        get
        {
            float h = DockHeight + Grow + LabelRoom + Math.Max(0, Set.BottomMargin) * S;
            if (dragging) h += 160 * S;   // room to drag an icon up and out
            // The band of ice round the Dock and its heaps of snow (the animals have a window of their own).
            if (Iced) h = MathF.Max(h, DockHeight + IceGap + 30 * S + Math.Max(0, Set.BottomMargin) * S);
            // Room for the time's card all along (it shows while the pointer rests on the time): were the window
            // to grow as it comes and shrink as it goes, the Dock would shake under the pointer.
            if (Ctx.StatusInDock) h = MathF.Max(h, DockHeight + Math.Max(0, Set.BottomMargin) * S + 18 * S + TimeCardMaxH);
            if (TimeCard is { } card) h = MathF.Max(h, Ctx.Height - card.Y + 8 * S);
            if (AlertCard is { } alert) h = MathF.Max(h, Ctx.Height - alert.Y + 8 * S);
            h = MathF.Ceiling(h / (32 * S)) * 32 * S;   // fewer window resizes while a size slider moves
            return new Box(0, Ctx.Height - h, Ctx.Width, h);
        }
    }

    /// <summary>Hidden off the bottom of the screen, nothing of it in sight: its window isn't shown (see DockHiding.cs).</summary>
    public override bool Visible => !AllGone;

    public override IEnumerable<Box> HitAreas
    {
        get
        {
            if (MovingAreas() is { } moving)   // falling off the screen or coming back
            {
                foreach (var area in moving) yield return area;
                if (dragging) yield return new Box(dragPos.X - Icon, dragPos.Y - Icon, 2 * Icon, 2 * Icon);
                yield break;
            }
            var dock = DockBox;
            // The window region takes clicks and also clips drawing, so it covers what is drawn
            // (the Dock, the ice and the animals, a magnified or bouncing icon) and nothing
            // more: clicks anywhere else go to the windows behind.
            yield return dock.Inflate(4 * S);
            if (Iced)
                foreach (var area in rink.IceCovered) yield return area;
            for (int i = 0; i < slots.Count; i++)
            {
                var icon = IconBox(i);
                float reach = Soft ? icon.H * 0.25f : 0;   // a soft button's shadows, which the region mustn't cut off
                if (slots[i].Scale.Value > 1.02f) yield return icon.Inflate(reach);
                if (MathF.Abs(slots[i].Bounce.Value) > 0.003f) yield return icon.Offset(0, slots[i].Bounce.Value * Icon).Inflate(reach);
            }
            if (ShowLabel) yield return LabelBox(hover);
            if (TimeCard is { } card) yield return card.Inflate(2 * S);
            if (AlertCard is { } alert) yield return alert.Inflate(2 * S);   // takes the pointer, which sends it away
            if (dragging) yield return new Box(dragPos.X - Icon, dragPos.Y - Icon, 2 * Icon, 2 * Icon);
        }
    }

    /// <summary>The name above the hovered icon, unless its window previews are showing there.</summary>
    bool ShowLabel => !dragging && !Lowered && !Ctx.MenuOpen() && hover >= 0 && hover < slots.Count && slots[hover].Kind != Kind.Status && Set.Labels && Ctx.Preview?.IsOpen != true
        && !(slots[hover].Kind == Kind.Folder && Folders?.Group == slots[hover].Group);

    Box LabelBox(int i)
    {
        var icon = IconBox(i);
        float w = Ctx.Canvas.Measure(slots[i].Label, 12.5f * S) + 24 * S;
        return new Box(icon.CenterX - w / 2, icon.Y - 38 * S, w, 28 * S);
    }

    /// <summary>
    /// The pointer resting on the time in the Dock: a card above it with more: the date in words, the
    /// weather here, and the time in the first other city of the world clock (its panel has the rest).
    /// </summary>
    List<(string Text, bool Main)> TimeCardLines()
    {
        var lines = new List<(string, bool)> { (Strings.LongDate(Ctx.Now), true) };
        if (Ctx.Weather.Reports.FirstOrDefault(r => r is not null) is { } report)
            lines.Add(($"{report.Temperature:0}° {Strings.WeatherText(report.Code)} · {report.City}", false));
        if (Ctx.Config.WorldClocks.FirstOrDefault(c => c.Zone != WorldClockCity.LocalZone) is { } city)
        {
            try
            {
                var there = TimeZoneInfo.ConvertTimeFromUtc(Ctx.Now.ToUniversalTime(), TimeZoneInfo.FindSystemTimeZoneById(city.Zone));
                lines.Add(($"{Strings.CityName(city)} {Strings.TimeOnly(there)}", false));
            }
            catch (Exception) { }
        }
        return lines;
    }

    /// <summary>The time's card at its tallest (three lines).</summary>
    float TimeCardMaxH => (16 + 22 + 2 * 19) * S;

    Box? TimeCard
    {
        get
        {
            if (dragging || movingDock || Lowered || statusHover != StatusPart.Time || Ctx.OpenPanel is not null || Ctx.MenuOpen()) return null;
            int st = slots.FindIndex(s => s.Kind == Kind.Status);
            if (st < 0) return null;
            var time = StatusPartBox(IconBox(st), StatusPart.Time);
            var lines = TimeCardLines();
            float w = 0;
            foreach (var (text, main) in lines) w = MathF.Max(w, Ctx.Canvas.Measure(text, main ? 13.5f * S : 12 * S, main ? FontWeight.SemiBold : FontWeight.Normal));
            w += 32 * S;
            float h = 16 * S + 22 * S + (lines.Count - 1) * 19 * S;
            float x = Math.Clamp(time.CenterX - w / 2, 8 * S, Ctx.Width - w - 8 * S);
            return new Box(x, RestDock.Y - 10 * S - h, w, h);
        }
    }

    UsageAlert? usage;
    UsageAlert Usage => usage ??= new UsageAlert(Ctx);

    /// <summary>
    /// Programs using too much of the processor or the card: a card above the CPU / GPU figures, until the
    /// pointer passes over it (see <see cref="UsageAlert"/>). Not while a panel, a menu or the time's card is up.
    /// </summary>
    Box? AlertCard
    {
        get
        {
            if (!Stats || dragging || movingDock || Lowered || Ctx.OpenPanel is not null || Ctx.MenuOpen() || TimeCard is not null) return null;
            var list = Usage.Current;
            if (list.Count == 0) return null;
            int st = slots.FindIndex(s => s.Kind == Kind.Status);
            if (st < 0) return null;
            var stats = StatusPartBox(IconBox(st), StatusPart.Stats);
            var size = Usage.Size(list);
            float x = Math.Clamp(stats.CenterX - size.X / 2, 8 * S, Ctx.Width - size.X - 8 * S);
            return new Box(x, RestDock.Y - 10 * S - size.Y, size.X, size.Y);
        }
    }

    void DrawTimeCard(Canvas c, Box card)
    {
        c.DarkInk = Ink.IsLight(GlassBrightness(card));
        float y = card.Y + 8 * S;
        foreach (var (text, main) in TimeCardLines())
        {
            float lh = main ? 22 * S : 19 * S;
            c.Text(text, card.X, y, card.W, lh, main ? 13.5f * S : 12 * S, main ? Ink.Primary : Ink.Secondary, main ? FontWeight.SemiBold : FontWeight.Normal, TextAlignment.Center);
            y += lh;
        }
        c.DarkInk = false;
    }

    /// <summary>The lines between the sections (like the macOS Dock's divider).</summary>
    IEnumerable<Box> LineBoxes(Box dock)
    {
        if (Bars) yield break;   // the bars part the sections themselves
        for (int i = 1; i < slots.Count; i++)
            if (linesBefore[i] != linesBefore[i - 1])
                yield return new Box(IconBox(i - 1).Right + LineSide, IconsBottom(dock) - Icon, LineW, Icon);
    }

    /// <summary>The icon the magnification centers on: which icon's cell of the resting Dock the pointer is in.</summary>
    int FocusSlot(Vector2 p)
    {
        var dock = DockBox;
        if (p.Y < dock.Y - Grow - 8 * S || p.X < dock.X - Icon || p.X > dock.Right + Icon) return -1;
        int best = -1;
        float bestD = float.MaxValue;
        for (int i = 0; i < slots.Count; i++)
        {
            float d = MathF.Abs(p.X - BaseCenter(i));
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    /// <summary>The Dock's own glass, not an icon on it (above or below the icons, the ends): grab it to move the Dock.</summary>
    bool OnBackground(Vector2 p)
    {
        var dock = DockBox;
        if (!dock.Contains(p)) return false;
        int i = HitSlot(p);
        if (i < 0) return true;
        var icon = IconBox(i);
        return p.Y < icon.Y - 2 * S || p.Y > icon.Bottom + 2 * S;
    }

    int HitSlot(Vector2 p)
    {
        var dock = DockBox;
        if (p.Y < dock.Y - Grow || p.Y > dock.Bottom || p.X < dock.X || p.X > dock.Right) return -1;
        for (int i = 0; i < slots.Count; i++)
        {
            var b = IconBox(i);
            float before = (i > 0 ? GapAfter(i - 1) : Gap) / 2, after = GapAfter(i) / 2;
            float left = Bars && BarStart(i) ? BarPad + before : before, right = Bars && BarEnd(i) ? BarPad + after : after;
            if (p.X >= b.X - left && p.X < b.Right + right) return i;
        }
        return -1;
    }

    // ---------- the time, in the Dock ----------

    float StatsFont => Math.Clamp(Icon * 0.36f, 14 * S, 22 * S);
    /// <summary>The time: as large as the figures beside it (a touch larger outside the soft style), so neither jumps out.</summary>
    float TimeFont => Soft ? StatsFont : StatsFont * 1.12f;
    bool Stats => Ctx.Config.Appearance.ShowStats;
    string StatsText => $"CPU {Ctx.Stats.CpuPercent:0}%  GPU {Ctx.Stats.GpuPercent:0}%";
    // Widths that don't change with the numbers, so the Dock doesn't twitch. In the soft style each is a long
    // button, with room either side of its text, as wide as the widest text it can show. Outside it each is
    // as wide as its text (two figures each: figures are all equally wide; at 100% the text reaches a few
    // pixels into the room either side instead of moving the Dock), so the row's spacing is what's seen.
    float StatsW => Stats ? Ctx.Canvas.Measure(Soft ? "CPU 100%  GPU 100%" : "CPU 88%  GPU 88%", StatsFont, FontWeight.SemiBold) + (Soft ? 36 : 0) * S : 0;
    float TimeW => Ringed ? RingSize : Ctx.Canvas.Measure(Strings.TimeOnly(new DateTime(2000, 1, 1, 22, 58, 0)), TimeFont, FontWeight.SemiBold) + (Soft ? 36 : 0) * S;
    /// <summary>
    /// Between the figures, the time and the switch. In the soft style each is a button, so they're as far
    /// apart as the Dock's own buttons, the row evenly spaced (and never so close their shadows run together);
    /// outside it the right end's own spacing, ink to ink.
    /// </summary>
    float StatusGap => Soft ? MathF.Max(Gap, 8 * S) : GroupGap;
    /// <summary>Outside the soft style, how far the hover (or open) highlight reaches past a part's ink: nearly to the next one.</summary>
    float HighlightPad => GroupGap / 2 - 1 * S;
    /// <summary>How tall the figures and the time are; in the soft style as tall as every other button (the chevron and the switch too), so they line up.</summary>
    float PillH => Soft ? Icon : MathF.Min(Icon, 34 * S);
    float StatsSpan => Stats ? StatsW + StatusGap : 0;
    /// <summary>The time in a ring (if picked; the soft style's time is always a plain button).</summary>
    bool Ringed => !Soft && Ctx.Config.Appearance.ClockFace == "ring";
    /// <summary>The ring round the time: as tall as the Dock allows round the icons' row.</summary>
    float RingSize => MathF.Min(Icon * 1.3f, Icon + 2 * PadY - 3 * S);
    /// <summary>The numbers in the ring: as large as fit inside it (the widest time, "22:58", sets it).</summary>
    float RingFont
    {
        get
        {
            float room = (RingSize - 2 * MathF.Max(1.2f * S, RingSize * 0.045f)) * 0.86f;
            float at10 = Ctx.Canvas.Measure(Strings.TimeOnly(new DateTime(2000, 1, 1, 22, 58, 0)), 10, FontWeight.SemiBold);
            return MathF.Min(TimeFont, at10 > 0 ? 10 * room / at10 : TimeFont);
        }
    }
    int ringSecond = -1;
    /// <summary>The Control Center switch: a square button in the soft style, else the glyph's own width.</summary>
    float CcW => Soft ? PillH : MathF.Min(18 * S, Icon * 0.43f);
    float StatusW => StatsSpan + TimeW + StatusGap + CcW;

    Box StatusPartBox(Box slot, StatusPart part)
    {
        float h = MathF.Min(slot.H, PillH), y = slot.CenterY - h / 2;
        return part switch
        {
            StatusPart.Stats => new Box(slot.X, y, StatsW, h),
            StatusPart.Time when Ringed => new Box(slot.X + StatsSpan, slot.CenterY - RingSize / 2, RingSize, RingSize),
            StatusPart.Time => new Box(slot.X + StatsSpan, y, TimeW, h),
            StatusPart.ControlCenter => new Box(slot.X + StatsSpan + TimeW + StatusGap, y, CcW, h),
            _ => default,
        };
    }

    StatusPart StatusAt(Vector2 p)
    {
        int i = slots.FindIndex(s => s.Kind == Kind.Status);
        if (i < 0) return StatusPart.None;
        var slot = IconBox(i);
        // each part reaches halfway to the next, so there is no dead strip between them
        foreach (var part in new[] { StatusPart.Stats, StatusPart.Time, StatusPart.ControlCenter })
            if (StatusPartBox(slot, part) is { W: > 0 } b && new Box(b.X - StatusGap / 2, b.Y, b.W + StatusGap, b.H).Contains(p)) return part;
        return StatusPart.None;
    }

    static string? PanelOf(StatusPart part) => part switch { StatusPart.Stats => "sys", StatusPart.Time => "time", StatusPart.ControlCenter => "cc", _ => null };

    /// <summary>
    /// How light it is right behind a box of the Dock, for the colour of text and line glyphs there: the
    /// Dock's glass, else the desktop itself.
    /// </summary>
    float LightBehind(Box box) => Soft ? SoftUI.Brightness   // the soft style's slab is its own colour
        : Slab ? GlassBrightness(box, 0.06f, 0) : Ctx.Backdrop.At(box);

    /// <summary>
    /// The ink of the Dock's text and line icons: one for the whole Dock, from how light it is behind the
    /// Dock as a whole, looked at once a second and changed only when that's clearly lighter or darker
    /// (0.6 / 0.45), so it doesn't flicker over a moving wallpaper or scene.
    /// </summary>
    bool DarkInk
    {
        get
        {
            if (inkClock <= 0)
            {
                inkClock = 1;
                float light = LightBehind(DockBox);
                if (!darkInk && light > 0.6f) darkInk = true;
                else if (darkInk && light < 0.45f) darkInk = false;
            }
            return darkInk;
        }
    }
    bool darkInk;
    float inkClock, attentionClock;

    void DrawStatus(Canvas c, Box slot)
    {
        c.DarkInk = DarkInk;
        foreach (var part in new[] { StatusPart.Stats, StatusPart.Time, StatusPart.ControlCenter })
        {
            var b = StatusPartBox(slot, part);
            if (b.W <= 0) continue;
            if (Soft)
            {
                // each on a button of its own, as wide as it needs: the ring clock a round one, the switch a square
                var button = part == StatusPart.ControlCenter || part == StatusPart.Time && Ringed ? Round(b) : b;
                bool down = pressed && StatusAt(pressPos) == part && pressedSlot == slots.FindIndex(s => s.Kind == Kind.Status);
                float r = part == StatusPart.Time && Ringed ? button.H / 2 : MathF.Min(button.H / 2, button.H * SoftUI.Corner);
                SoftUI.Raised(c, button, r, button.H * 0.09f, button.H * 0.11f, pressed: down);
                continue;
            }
            bool open = Ctx.OpenPanel == PanelOf(part);
            var lit = new Box(b.X - HighlightPad, b.Y, b.W + 2 * HighlightPad, b.H);   // the part's ink is its box: the highlight reaches past it
            if (open || part == statusHover) c.FillRoundRect(lit.X, lit.Y, lit.W, lit.H, lit.H / 2, open ? new Color4(1, 1, 1, 0.24f) : Ink.Hover);
        }
        // Text is laid out in its box with room to spare either side, so a wider reading (100%) is centered, never wrapped.
        float spare = Soft ? 0 : StatusGap / 2;
        if (Stats)
        {
            var b = StatusPartBox(slot, StatusPart.Stats);
            // Orange while a program uses too much, also after its card was sent away.
            var ink = Ctx.Stats.Programs.High.Count == 0 ? Ink.Secondary : c.DarkInk ? new Color4(0.78f, 0.33f, 0f, 1) : Ink.Orange;
            c.Text(StatsText, b.X - spare, b.Y, b.W + 2 * spare, b.H, StatsFont, ink, FontWeight.SemiBold, TextAlignment.Center);
        }
        var t = StatusPartBox(slot, StatusPart.Time);
        if (Ringed) DrawRing(c, t);
        else c.Text(Strings.TimeOnly(Ctx.Now), t.X - spare, t.Y, t.W + 2 * spare, t.H, TimeFont, Ink.Primary, FontWeight.SemiBold, TextAlignment.Center);
        var cc = StatusPartBox(slot, StatusPart.ControlCenter);
        Glyphs.ControlCenter(c, cc.CenterX, cc.CenterY, Soft ? MathF.Min(18 * S, cc.W * 0.6f) : cc.W, S);
        c.DarkInk = false;
    }

    /// <summary>
    /// The time in a ring, like a watch: a thin ring as tall as the Dock allows, the numbers as
    /// large as fit inside it, and a small orange bead going round the ring a step a second.
    /// </summary>
    void DrawRing(Canvas c, Box b)
    {
        float stroke = MathF.Max(1.2f * S, b.W * 0.045f), r = (b.W - stroke) / 2;
        var o = new Vector2(b.CenterX, b.CenterY);
        c.StrokeRoundRect(o.X - r, o.Y - r, 2 * r, 2 * r, r, new Color4(1, 1, 1, 0.8f), stroke);
        float a = Ctx.Now.Second * 6 * MathF.PI / 180;
        var bead = o + new Vector2(MathF.Sin(a), -MathF.Cos(a)) * r;
        c.FillEllipse(bead.X, bead.Y, stroke * 1.25f, stroke * 1.25f, new Color4(1f, 0.55f, 0.08f, 1));
        c.Text(Strings.TimeOnly(Ctx.Now), b.X, b.Y, b.W, b.H, RingFont, Ink.Primary, FontWeight.SemiBold, TextAlignment.Center);
    }

    // ---------- the desktop folders ----------

    float HoverOpen => Math.Clamp(Ctx.Config.Desktop.HoverSeconds, 0.2f, 5);

    /// <param name="byHover">Opened by the pointer resting on it: it closes again once the pointer has left it and its tree.</param>
    void OpenFolder(Slot slot, bool byHover = false)
    {
        if (Folders is null || Ctx.DesktopGroups.Groups.FirstOrDefault(g => g.Name == slot.Group) is not { Items: not null } group) return;
        Ctx.SetPanel(null);
        Ctx.Preview?.Hide();
        Folders.Open(group.Name, group.Items,
            () => slots.IndexOf(slot) is int i and >= 0 ? RestBox(i) : default,
            () => slots.IndexOf(slot) is int j and >= 0 ? IconBox(j).Inflate(Gap / 2) : default, byHover);
        folderHover = 0;
        Dirty = true;
    }

    /// <summary>For screenshots: the first folder that holds folders opened (or the <paramref name="last"/> one), and its first folder.</summary>
    public void PreviewFolders(bool last = false)
    {
        var folders = slots.Where(s => s.Kind == Kind.Folder).ToList();
        var slot = last ? folders.LastOrDefault()
            : folders.FirstOrDefault(s => Ctx.DesktopGroups.Groups.Any(g => g.Name == s.Group && g.Items.Any(i => i.IsFolder))) ?? folders.FirstOrDefault();
        if (slot is null) return;
        OpenFolder(slot);
        Folders?.OpenFirstFolder();
    }

    // ---------- drawing ----------

    /// <summary>The Dock's styles, in the order the settings offer them.</summary>
    public static readonly string[] Styles = ["none", "glass", "line", "ice", "soft"];

    /// <summary>A style with something spanning the Dock (a slab, a line, snow): its width can be set.</summary>
    public static bool HasWidth(string style) => style != "none";
    /// <summary>A style with a slab: its height, and how high the icons sit in it, can be set.</summary>
    public static bool HasBody(string style) => style is "glass" or "soft";

    // Each style's look is fixed: the glass slab is the glass style's, the line the line style's (the snow
    // the ice style's) and the soft slab the soft style's.
    bool Slab => Set.Style == "glass";
    bool Line => Set.Style is "line" or "ice";
    bool Iced => Set.Style == "ice";
    /// <summary>The soft style: Neumorphism, a light grey slab and raised buttons (see <see cref="DrawSoftSlab"/>).</summary>
    bool Soft => Set.Style == "soft";
    bool Critter => Set.Critter != "none";
    /// <summary>How far the ice style's snow reaches past the Dock's ends.</summary>
    float IceGap => 22 * S;
    /// <summary>The Dock with no icon magnified: the ice follows this, so it isn't redrawn while icons grow.</summary>
    Box RestDock => new(CenterX - BaseWidth / 2, DockBottom - DockHeight, BaseWidth, DockHeight);

    /// <summary>What the icons themselves take, magnified (or not: <see cref="ContentBaseWidth"/>), without the width the user added.</summary>
    float ContentWidth
    {
        get
        {
            float w = 2 * PadX + Gaps + ExtraAll;
            for (int i = 0; i < slots.Count; i++) w += SlotWidth(i);
            return w;
        }
    }
    float ContentBaseWidth
    {
        get
        {
            float w = 2 * PadX + Gaps + ExtraAll;
            for (int i = 0; i < slots.Count; i++) w += BaseW(i);
            return w;
        }
    }
    float Radius(Box dock) => Math.Min(30 * S, dock.H * 0.4f);

    public override void CollectGlass(List<GlassShape> shapes)
    {
        var d = DockBox.Offset(0, body.Y);   // falling away with the rest when the Dock hides
        if ((Slab || Soft) && d.Y < Ctx.Height)
        {
            // no shadow: the window region is the Dock and 4 px, and cut it square round the rounded glass
            shapes.Add(GlassShape.Create(d.X, d.Y, d.W, d.H, Radius(d), GlassStyle.Clear(S).Unshadowed));
        }
        if (ShowLabel)
        {
            var l = LabelBox(hover);
            shapes.Add(GlassShape.Create(l.X, l.Y, l.W, l.H, l.H / 2, GlassStyle.Panel(S).Unshadowed));
        }
        if (TimeCard is { } card)
            shapes.Add(GlassShape.Create(card.X, card.Y, card.W, card.H, 14 * S, GlassStyle.Panel(S).Unshadowed));
        if (AlertCard is { } alert) Usage.CollectGlass(shapes, alert);
    }

    public override void Draw(Canvas c)
    {
        var home = DockBox;
        var dock = home.Offset(0, body.Y);   // the slab, its line, bars and dividers: falling away first when the Dock hides
        float floor = LineY(dock);
        bool lowered = Lowered;
        bool wasMoving = c.Moving;
        c.Moving |= lowered;   // no pixel-snapped text while it's on the move
        var plain = c.Context.Transform;
        TextColors.Apply(c, Set, Soft);   // the text in the user's color
        if (Bars) DrawBars(c, dock);
        if (Line && !Iced)
        {
            // A thin shelf the icons stand on, with a soft glow.
            c.Line(new Vector2(dock.X + PadX * 0.6f, floor), new Vector2(dock.Right - PadX * 0.6f, floor), new Color4(1, 1, 1, 0.16f), 4 * S);
            c.Line(new Vector2(dock.X + PadX * 0.6f, floor), new Vector2(dock.Right - PadX * 0.6f, floor), new Color4(1, 1, 1, 0.6f), 1.4f * S);
        }

        for (int i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            c.Context.Transform = plain;
            var icon = FallenIcon(i);
            if (dragging && slot == dragSlot) continue;   // drawn under the pointer instead
            if (lowered && BelowScreen(icon)) continue;   // fallen off the screen
            // Falling, it bounces and spins like a ball (its shadow and dot with it); its own floor is where it would stand now.
            if (slot.Fall.Angle != 0) c.Context.Transform = Matrix3x2.CreateRotation(slot.Fall.Angle, new Vector2(icon.CenterX, icon.CenterY)) * plain;
            var own = home.Offset(0, slot.Fall.Y);
            if (slot.Kind == Kind.Status) { DrawStatus(c, icon); continue; }
            if (slot.Kind == Kind.Tray)
            {
                if (Soft) DrawSoftButton(c, Round(icon), pressed && i == pressedSlot);   // the tray's chevron
                DrawTray(c, icon, i == hover && !Soft);
                continue;
            }
            bool down = pressed && i == pressedSlot && !dragging && !movingDock;
            if (Bars && InBar(slot.Kind))
            {
                // in a bar: a well pressed into the bar under it while it's clicked
                if (down) { float d = Icon * 0.92f; SoftUI.Pressed(c, new Box(icon.CenterX - d / 2, IconsBottom(own) - Icon + (Icon - d) / 2, d, d), d * SoftUI.Corner, d * 0.07f, d * 0.09f); }
            }
            else if (Soft) DrawSoftButton(c, icon, down);   // pressed in while it's clicked
            else c.SoftShadow(icon.CenterX, IconsBottom(own) + PadY * 0.4f, icon.W * 0.42f, Icon * 0.11f, 0.3f);
            if (slot.Alert)   // asking for attention: an orange glow behind it, like a flashing taskbar button
            {
                c.Glow(icon.CenterX, icon.CenterY, icon.W * 0.95f, icon.H * 0.95f, AlertGlow);
                var halo = icon.Inflate(4 * S);
                c.FillRoundRect(halo.X, halo.Y, halo.W, halo.H, halo.W * 0.26f, new Color4(AlertColor.R, AlertColor.G, AlertColor.B, 0.55f));
                c.StrokeRoundRect(halo.X, halo.Y, halo.W, halo.H, halo.W * 0.26f, new Color4(1, 0.75f, 0.4f, 0.95f), 1.6f * S);
            }
            DrawIcon(c, slot, Soft ? Round(icon).Inflate(-icon.H * (Bars && InBar(slot.Kind) ? 0.14f : 0.17f)) : icon);   // in the middle of its button (or its place in the bar) in the soft style
            // Resting on a folder: a thin bar fills up until it opens.
            if (slot.Kind == Kind.Folder && i == hover && folderHover > 0.05f && Folders?.Group != slot.Group)
                FolderTree.Progress(c, icon.X + icon.W * 0.16f, icon.Bottom - icon.W * 0.12f, icon.W * 0.68f, folderHover / HoverOpen, S);

            // Running dots just under the icon (above the line, when there is one).
            float dy = IconsBottom(own) + (ShelfRoom > 8 * S ? MathF.Min(ShelfRoom * 0.4f, PadY * 0.5f) : PadY * 0.5f);
            if (slot.Alert)
                c.FillRoundRect(icon.CenterX - 7 * S, dy - 2 * S, 14 * S, 4 * S, 2 * S, AlertColor);
            else if (Soft)   // a grey dot for a running app, a blue bar for the one in front
            {
                if (slot.Active) c.FillRoundRect(icon.CenterX - 7 * S, dy - 2 * S, 14 * S, 4 * S, 2 * S, SoftUI.Accent);
                else if (slot.Running || slot.Tray) c.FillCircle(icon.CenterX, dy, 2.2f * S, SoftUI.Mark);
            }
            else if (slot.Active)
                c.FillRoundRect(icon.CenterX - 7 * S, dy - 2 * S, 14 * S, 4 * S, 2 * S, Ink.Primary);
            else if (slot.Running || slot.Tray)
                c.FillCircle(icon.CenterX, dy, 2 * S, new Color4(1, 1, 1, 0.9f));
        }
        c.Context.Transform = plain;

        foreach (var line in LineBoxes(dock))
        {
            float h = MathF.Max(Icon * 0.8f, 22 * S);
            if (Soft) { SoftUI.Groove(c, new Vector2(line.CenterX, line.CenterY - h / 2), new Vector2(line.CenterX, line.CenterY + h / 2), S); continue; }
            c.Line(new Vector2(line.CenterX, line.CenterY - h / 2), new Vector2(line.CenterX, line.CenterY + h / 2), new Color4(1, 1, 1, 0.6f), 2 * S);
        }

        if (dragging && dragSlot is { } dragged)
        {
            // The dragged icon follows the pointer; above the Dock it fades: letting go there removes it.
            float size = Icon * 1.12f;
            var box = new Box(dragPos.X - size / 2, dragPos.Y - size / 2, size, size);
            c.SoftShadow(box.CenterX, box.Bottom, size * 0.4f, Icon * 0.12f, 0.35f);
            float opacity = c.Opacity;
            c.Opacity = Removing ? 0.45f : 1;
            DrawIcon(c, dragged, box);
            c.Opacity = opacity;
        }


        if (ShowLabel)
        {
            var l = LabelBox(hover);
            c.DarkInk = Ink.IsLight(GlassBrightness(l));
            c.Text(slots[hover].Label, l.X, l.Y, l.W, l.H, 12.5f * S, Ink.Primary, align: TextAlignment.Center);
            c.DarkInk = false;
        }
        if (TimeCard is { } card) DrawTimeCard(c, card);
        if (AlertCard is { } alert) Usage.Draw(c, alert, Usage.Current, Ink.IsLight(GlassBrightness(alert)));
        TextColors.Reset(c);
        c.Moving = wasMoving;
    }

    /// <summary>The soft style's bars: one long raised button under each run of apps, of folders, of launchers.</summary>
    void DrawBars(Canvas c, Box dock)
    {
        for (int i = 0; i < slots.Count; i++)
        {
            if (!BarStart(i)) continue;
            int j = i;
            while (!BarEnd(j)) j++;
            float x0 = IconBox(i).X - BarPad, x1 = IconBox(j).Right + BarPad;
            SoftUI.Raised(c, new Box(x0, IconsBottom(dock) - Icon, x1 - x0, Icon), Icon * SoftUI.Corner, Icon * 0.09f, Icon * 0.11f);
            i = j;
        }
    }

    /// <summary>
    /// The soft style (Neumorphism): the Dock a light grey slab raised out of the desktop by two soft
    /// shadows, and each icon on a button raised out of the slab the same way, pressed in while it's
    /// clicked. The dividers are grooves.
    /// </summary>

    void DrawSoftButton(Canvas c, Box icon, bool down)
    {
        float r = icon.H * SoftUI.Corner, offset = icon.H * 0.09f, blur = icon.H * 0.11f;
        SoftUI.Raised(c, icon, r, offset, blur, pressed: down);
    }

    /// <summary>The largest square in the middle of a box, for a round button.</summary>
    static Box Round(Box b)
    {
        float d = MathF.Min(b.W, b.H);
        return new Box(b.CenterX - d / 2, b.CenterY - d / 2, d, d);
    }

    // ---------- animation & input ----------

    public override bool Tick(float dt)
    {
        if (FitToScreen()) Dirty = true;
        bool hiding = TickHiding(dt);
        HidingMoves = hiding;
        if (Lowered) PrepareFallPictures();
        inkClock -= dt;
        if (inkClock <= 0) { bool was = darkInk; _ = DarkInk; if (darkInk != was) Dirty = true; }
        // While an icon asks for attention, once a second: is its program in front by now? (So it goes
        // out even when the word that a window came to the front never arrived.) Nothing to do otherwise.
        attentionClock -= dt;
        if (attentionClock <= 0)
        {
            attentionClock = 1;
            if (slots.Any(s => s.Alert)) Seen(Win32.GetForegroundWindow());
        }
        bool moving = false;
        Icons3D.Prepare(Ctx.Canvas);   // the 3D buttons are drawn once, between frames
        // The bead on the time's ring moves a step a second: one new frame a second.
        if (Ringed && Ctx.StatusInDock && Ctx.Now.Second != ringSecond) { ringSecond = Ctx.Now.Second; Dirty = true; }
        // Where the tray's programs place their menus and flyouts when they ask where their icon is.
        var tray = TrayBox;
        TrayHost.SetHome((int)(Ctx.Origin.X + tray.X), (int)(Ctx.Origin.Y + tray.Y), (int)(Ctx.Origin.X + tray.Right), (int)(Ctx.Origin.Y + tray.Bottom));
        float reach = Math.Max(0.5f, Set.MagnifyRange) * Icon * Stretch;
        for (int i = 0; i < slots.Count; i++)
        {
            var s = slots[i];
            float target = 1;
            if (focus >= 0 && focus < slots.Count && !movingDock)
            {
                float d = MathF.Abs(BaseCenter(focus) - BaseCenter(i));
                if (d < reach) target = 1 + (Magnify - 1) * (MathF.Cos(MathF.PI * d / reach) + 1) / 2;   // macOS-like cosine falloff
            }
            if (s.Kind == Kind.Status) target = 1;   // the time doesn't grow
            if (dragging && s == dragSlot && (Removing || dropToTray)) target = 0;   // its place closes up while it's away
            if (dragging && dropToTray && s.Kind == Kind.Tray) target = MathF.Max(target, 1.25f);
            s.Scale.Target = target;
            moving |= s.Scale.Step(dt);
            moving |= s.Bounce.Step(dt);
        }
        UpdatePreview(dt);
        if (picking is { IsCompleted: true })
        {
            var files = picking.Result;
            var then = picked;
            picking = null;
            picked = null;
            if (files.Length > 0) then?.Invoke(files);
        }
        trayTurn.Target = Ctx.OpenPanel == "tray" ? 1 : 0;
        moving |= trayTurn.Step(dt);
        // The desktop's files changed: the folders follow.
        if (Ctx.DesktopGroups.Version != groupsVersion) { groupsVersion = Ctx.DesktopGroups.Version; Refresh(); Dirty = true; }
        // Resting the pointer on a folder until its tree opens.
        if (hover >= 0 && hover < slots.Count && slots[hover].Kind == Kind.Folder && Folders?.Group != slots[hover].Group && slots[hover] != closedByClick && !dragging && !movingDock && !pressed)
        {
            folderHover += dt;
            if (folderHover >= HoverOpen) OpenFolder(slots[hover], byHover: true);
            moving = true;
        }
        // The panels drop from the time when it lives here.
        // (their bottom edge measured from the Dock's top, so they never touch the Dock)
        if (Ctx.StatusInDock && slots.FindIndex(x => x.Kind == Kind.Status) is int st and >= 0) Ctx.StatusBlock = RestBox(st) with { Y = RestDock.Y };
        // Programs come and go in the tray: look every few seconds, off the UI thread.
        if (Set.TrayLine)
        {
            trayClock -= dt;
            if (trayTask is null && trayClock <= 0) { trayClock = 5; trayTask = Task.Run(TrayApps.Read); }
        }
        if (trayTask is { IsCompleted: true })
        {
            if (trayTask.Status == TaskStatus.RanToCompletion && !trayTask.Result.Select(a => a.Path).SequenceEqual(trayApps.Select(a => a.Path)))
            {
                trayApps = trayTask.Result;
                Refresh();
            }
            trayTask = null;
        }
        if (Iced || Critter)
        {
            var rest = RestDock;
            rink.Ice = Iced;
            Box? ring;
            (float, float, float)? slab;
            float radius;
            if (Iced)
            {
                // The snow under the icons, reaching a little past the Dock's ends.
                ring = null;
                slab = (rest.X + PadX * 0.6f - IceGap, rest.Right - PadX * 0.6f + IceGap, LineY(rest));
                radius = Radius(rest) + IceGap;
            }
            else
            {
                // On the line under the icons, or along the top of the Dock's slab.
                slab = Line ? (rest.X + PadX * 0.6f, rest.Right - PadX * 0.6f, LineY(rest)) : null;
                ring = slab is null ? rest : null;
                radius = Radius(rest);
            }
            rink.Tick(dt, Ctx.Canvas, S, ring, radius, slab, Set.Critter, Set.CritterAction, Set.CritterSize / 100f);   // drawn by the ice's own window
        }
        else rink.Tick(dt, Ctx.Canvas, S, null, 0, null, "none", Set.CritterAction);
        return moving || hiding;
    }

    float hoverTime;
    int hoverShown = -1;

    /// <summary>
    /// Resting on a running app for a moment shows its windows above the icon; once the
    /// previews are up, moving to another running app switches them right away.
    /// </summary>
    void UpdatePreview(float dt)
    {
        var preview = Ctx.Preview;
        if (preview is null) return;
        var app = hover >= 0 && hover < slots.Count ? slots[hover].App : null;
        if (app is null || !app.Running || pressed || Ctx.MenuOpen()) { hoverTime = 0; hoverShown = -1; return; }
        if (hover != hoverShown) hoverTime = 0;
        hoverShown = hover;
        hoverTime += dt;
        if (hoverTime > 0.45f || preview.IsOpen) preview.ShowFor(app, IconBox(hover));
    }

    bool pressed;
    int pressedSlot = -1;   // the icon the pointer went down on (the soft style presses its button in)

    public override bool OnPointerDown(Vector2 p)
    {
        pressed = true;
        Ctx.Preview?.Hide();
        pressPos = p;
        pressedSlot = HitSlot(p);
        if (Soft) Dirty = true;
        // The Dock's empty space round the icons, or its controls icon held and dragged, moves the whole Dock
        // (a click on the controls icon, not dragged, still opens them).
        int under = HitSlot(p);
        moveArmed = OnBackground(p) || (under >= 0 && slots[under].Kind == Kind.DockControl);
        moveStartMargin = Set.BottomMargin;
        moveStartOffset = Set.OffsetX;
        // Apps and kept icons can be dragged; keep the mouse in case this becomes a drag.
        int i = moveArmed ? -1 : HitSlot(p);
        dragSlot = i >= 0 && slots[i].Kind is Kind.App or Kind.Extra or Kind.Folder ? slots[i] : null;   // folders: along their section, to reorder
        return dragSlot is not null || moveArmed;
    }

    void EndMove()
    {
        moveArmed = movingDock = false;
        Ctx.Store.Save();
        Ctx.ApplySettings(true);   // the space kept free at the bottom of the screen follows
    }

    /// <summary>Above the Dock: letting go there takes the icon out.</summary>
    bool Removing => dragging && dragSlot?.Kind != Kind.Folder && dragPos.Y < DockBox.Y - Grow - Icon * 1.2f;

    /// <summary>Moves the dragged icon to where the pointer is: its place among the others, or onto the tray past the line.</summary>
    void DragTo(Vector2 p)
    {
        dragPos = p;
        var slot = dragSlot!;
        if (slot.Kind == Kind.Folder) { DragFolder(slot, p); return; }
        // Over the tray icon it goes in the tray; over a launcher, that launcher opens it too.
        int tray = slots.FindIndex(x => x.Kind == Kind.Tray);
        dropToTray = tray >= 0 && !Removing && MathF.Abs(p.X - IconBox(tray).CenterX) < (Icon + Gap) / 2 + Icon * 0.2f;
        int over = HitSlot(p);
        dropToLaunch = !Removing && !dropToTray && over >= 0 && slots[over].Kind is Kind.Launch or Kind.NewLaunch ? over : -1;
        if (!dropToTray && dropToLaunch < 0)
        {
            var centers = new Dictionary<Slot, float>();
            for (int i = 0; i < slots.Count; i++) centers[slots[i]] = IconBox(i).CenterX;
            int system = slots.TakeWhile(s => s.Kind is Kind.DockControl or Kind.Start or Kind.AllApps or Kind.TaskView).Count();
            var left = slots.Take(firstRight).Skip(system).Where(s => s != slot).ToList();
            left.Insert(left.Count(s => centers[s] < p.X), slot);
            List<Slot> next = [.. slots.Take(system), .. left, .. slots.Skip(firstRight)];
            if (!next.SequenceEqual(slots))
            {
                slots.Clear();
                slots.AddRange(next);
                CountLines();
            }
        }
        Dirty = true;
    }

    /// <summary>A desktop folder dragged along its section: its place among the other folders.</summary>
    void DragFolder(Slot slot, Vector2 p)
    {
        dropToTray = false;
        dropToLaunch = -1;
        var centers = new Dictionary<Slot, float>();
        for (int i = 0; i < slots.Count; i++) centers[slots[i]] = IconBox(i).CenterX;
        var folders = slots.Where(s => s.Kind == Kind.Folder && s != slot).ToList();
        folders.Insert(folders.Count(s => centers[s] < p.X), slot);
        int first = slots.FindIndex(s => s.Kind == Kind.Folder);
        var next = slots.Where(s => s.Kind != Kind.Folder).ToList();
        next.InsertRange(first, folders);
        if (!next.SequenceEqual(slots))
        {
            slots.Clear();
            slots.AddRange(next);
            CountLines();
        }
        Dirty = true;
    }

    /// <summary>
    /// The folders' new order, in the settings (the folders not in the Dock, being empty, keep their places; the
    /// user's own stay after the sorted ones, in their order).
    /// </summary>
    void DropFolders()
    {
        var groups = Ctx.Config.Desktop.Groups;
        var order = slots.Where(s => s.Kind == Kind.Folder).Select(s => s.Group).Where(name => groups.Any(g => g.Name == name)).ToList();
        var shown = order.Select(name => groups.FirstOrDefault(g => g.Name == name)).ToList();
        if (shown.Any(g => g is null) || shown.Distinct().Count() != shown.Count) return;
        var queue = new Queue<DesktopGroup>(shown!);
        var next = groups.Select(g => order.Contains(g.Name) ? queue.Dequeue() : g).ToList();
        Ctx.Config.Desktop.Groups = next;
        Ctx.DesktopGroups.Tick(Ctx.Config.Desktop);   // sorted at once, so the Dock doesn't show the old order for a frame
        Ctx.Store.Save();
    }

    /// <summary>Lets go of a dragged icon: takes it out, puts it in the tray, or remembers its new place.</summary>
    void Drop()
    {
        var slot = dragSlot!;
        bool remove = Removing, toTray = dropToTray;
        int toLaunch = dropToLaunch;
        dragging = dropToTray = false;
        dropToLaunch = -1;
        dragSlot = null;
        if (slot.Kind == Kind.Folder)
        {
            DropFolders();
            refreshPending = false;
            Refresh();
            return;
        }
        if (toLaunch >= 0 && toLaunch < slots.Count && (slot.App?.Shortcut ?? slot.App?.Path ?? slot.Extra?.Path) is string app)
        {
            if (slots[toLaunch].Launch is { } group) AddToLauncher(group, [app]);
            else NewLauncher([app]);
            return;
        }
        if (remove) TakeOut(slot);
        else if (toTray && MoveRight(slot) is string path)
        {
            if (!Set.RightItems.Contains(path, StringComparer.OrdinalIgnoreCase)) Set.RightItems.Add(path);
        }
        Set.Order = [.. slots.Take(firstRight).Where(s => s.Kind is Kind.App or Kind.Extra && !(toTray && s == slot)).Select(s => s.Key)];
        Ctx.Store.Save();
        refreshPending = false;
        Refresh();
    }

    /// <summary>An app or kept icon put in the tray becomes a plain item there; returns its path (null: can't move).</summary>
    string? MoveRight(Slot slot)
    {
        if (slot.Kind == Kind.App)
        {
            var app = slot.App!;
            if (app.Pinned && !Set.Hidden.Contains(app.Path, StringComparer.OrdinalIgnoreCase)) Set.Hidden.Add(app.Path);
            return app.Path;
        }
        var extra = slot.Extra!;
        string? path = AppLauncher.FileOf(extra.Path) ?? extra.Path;
        if (path is null) return null;
        Ctx.Config.DockExtras.Remove(extra);
        return path;
    }

    /// <summary>Dragged out of the Dock: kept icons go, pinned taskbar apps are hidden from the Dock.</summary>
    void TakeOut(Slot slot)
    {
        switch (slot.Kind)
        {
            case Kind.Extra when slot.Extra is { } extra: Ctx.Config.DockExtras.Remove(extra); break;
            case Kind.App when slot.App is { Pinned: true } app && !Set.Hidden.Contains(app.Path, StringComparer.OrdinalIgnoreCase): Set.Hidden.Add(app.Path); break;
        }
    }

    public override void OnPointerMove(Vector2 p)
    {
        if (moveArmed && !movingDock && Vector2.Distance(p, pressPos) > 6 * S) { movingDock = true; Ctx.SetPanel(null); Ctx.Preview?.Hide(); hover = -1; }
        if (movingDock)
        {
            Set.BottomMargin = Math.Clamp(moveStartMargin - (p.Y - pressPos.Y) / S, 0, MaxMargin);
            float limit = MathF.Max(0, (Ctx.Width - BaseWidth) / 2 / S);
            Set.OffsetX = Math.Abs(moveStartOffset + (p.X - pressPos.X) / S) < 12 ? 0 : Math.Clamp(moveStartOffset + (p.X - pressPos.X) / S, -limit, limit);   // snaps to the middle
            Dirty = true;
            return;
        }
        if (dragSlot is not null && !dragging && Vector2.Distance(p, pressPos) > 6 * S)
        {
            dragging = true;
            Ctx.Preview?.Hide();
            if (dragSlot.Kind == Kind.Folder) Folders?.Close();
        }
        if (dragging) { DragTo(p); return; }
        if (AlertCard is { } alert && alert.Inflate(2 * S).Contains(p)) { Usage.Dismiss(); Dirty = true; }
        // Only what changes the picture redraws: another icon under the pointer, another part of the time.
        int h = HitSlot(p), f = FocusSlot(p);
        var part = StatusAt(p);
        if (h != hover || f != focus || part != statusHover)
        {
            if (h != hover) { folderHover = 0; closedByClick = null; }
            hover = h;
            focus = f;
            statusHover = part;
            Dirty = true;
        }
    }

    /// <summary>The mouse went elsewhere in the middle of a drag (another window took it): the drag ends where it is.</summary>
    public override void OnCaptureLost()
    {
        if (dragging) Drop();
        else if (movingDock) EndMove();
        dragSlot = null;
        moveArmed = pressed = false;
    }

    public override void OnPointerLeave()
    {
        if (dragging || movingDock) return;   // still holding the icon or the Dock
        pressed = false;
        hover = focus = -1;
        statusHover = StatusPart.None;
        folderHover = 0;
        closedByClick = null;
        Dirty = true;
    }

    public override void OnPointerUp(Vector2 p)
    {
        pressed = false;
        if (Soft) Dirty = true;   // its button comes back up
        hoverTime = 0;
        if (movingDock) { EndMove(); return; }
        moveArmed = false;
        if (dragging) { Drop(); return; }
        dragSlot = null;
        int i = HitSlot(p);
        var slot = i >= 0 ? slots[i] : null;
        switch (slot?.Kind)
        {
            case Kind.Tray:
                // The tray icon opens the tray; a second click closes it.
                Ctx.TogglePanel("tray");
                Dirty = true;
                return;
            case Kind.DockControl:
                // Its panel opens; a second click closes it (closing every panel first, as for the other
                // icons below, would only open it again).
                Ctx.ToggleDockControls();
                Dirty = true;
                return;
            case Kind.Status:
                if (PanelOf(StatusAt(p)) is string panel) Ctx.TogglePanel(panel);
                Dirty = true;
                return;
            case Kind.Launch:
                LaunchAll(slot);
                Dirty = true;
                return;
            case Kind.NewLaunch:
                // Pick the apps on the All apps page (ticks), like choosing them anywhere else.
                Ctx.PickApps([], picks => NewLauncher(picks));
                return;
            case Kind.Folder:
                // A click opens it right away (no waiting); on the open one, closes it (and it
                // doesn't open again from the pointer resting there).
                if (Folders?.Group == slot.Group) { Folders?.Close(); closedByClick = slot; folderHover = 0; }
                else OpenFolder(slot);
                Dirty = true;
                return;
        }
        // All apps and Task view are GlassDock's own full-screen pages; a second click closes them.
        Ctx.SetPanel(slot?.Kind switch
        {
            Kind.AllApps => Ctx.OpenPanel == "apps" ? null : "apps",
            Kind.TaskView => Ctx.OpenPanel == "tasks" ? null : "tasks",
            _ => null,
        });
        if (slot is null) return;
        switch (slot.Kind)
        {
            case Kind.Start: AppLauncher.OpenStart(); break;
            case Kind.App or Kind.Extra when slot.App is { } app && Modified(slot, app):
                break;
            case Kind.App:
            {
                if (!slot.Running && !slot.Tray) Kick(slot);
                // (brought to the front, not minimized: see that it came)
                var windows = slot.App!.Windows.Where(Win32.IsWindow).ToList();
                nint front = Win32.GetForegroundWindow();
                bool toFront = windows.Count > 0 && !(windows.Contains(front) && !Win32.IsIconic(front));
                AppLauncher.Activate(slot.App!);
                if (toFront) Ctx.CheckSwitched(windows[0]);
                break;
            }
            case Kind.Extra:
                if (slot.App is { } kept) AppLauncher.Activate(kept);
                else RunExtra(slot);
                break;
        }
        Dirty = true;
    }

    /// <summary>A picture as an app icon: its middle filling the icon's rounded square, with a faint rim.</summary>
    void PhotoTile(Canvas c, Vortice.Direct2D1.ID2D1Bitmap1 picture, Box icon)
    {
        float inset = icon.W * 0.06f, r = icon.W * 0.24f;
        var tile = new Box(icon.X + inset, icon.Y + inset, icon.W - 2 * inset, icon.H - 2 * inset);
        var size = picture.PixelSize;
        float k = MathF.Max(tile.W / size.Width, tile.H / size.Height);
        using var brush = c.Context.CreateBitmapBrush(picture, new Vortice.Direct2D1.BitmapBrushProperties1(Vortice.Direct2D1.ExtendMode.Clamp, Vortice.Direct2D1.ExtendMode.Clamp, Vortice.Direct2D1.InterpolationMode.HighQualityCubic));
        brush.Transform = Matrix3x2.CreateScale(k) * Matrix3x2.CreateTranslation(tile.X + (tile.W - size.Width * k) / 2, tile.Y + (tile.H - size.Height * k) / 2);
        brush.Opacity = c.Opacity;
        c.Context.FillRoundedRectangle(new Vortice.Direct2D1.RoundedRectangle(new System.Drawing.RectangleF(tile.X, tile.Y, tile.W, tile.H), r, r), brush);
        c.StrokeRoundRect(tile.X, tile.Y, tile.W, tile.H, r, new Color4(1, 1, 1, 0.25f), 0.8f * S);
    }

    void DrawIcon(Canvas c, Slot slot, Box icon)
    {
        switch (slot.Kind)
        {
            case Kind.Start: Glyphs.StartTile(c, icon); break;
            case Kind.DockControl:
                c.DarkInk = DarkInk;
                Glyphs.DockControlTile(c, icon, S * icon.W / (56 * S));
                c.DarkInk = false;
                break;
            case Kind.AllApps:
                if (Set.AllAppsIcon is { } own && Ctx.Icons.Get(own) is { } photo) PhotoTile(c, photo, icon);
                else
                {
                    c.DarkInk = DarkInk;
                    Glyphs.AllAppsTile(c, icon);
                    c.DarkInk = false;
                }
                break;
            case Kind.TaskView:
                c.DarkInk = DarkInk;
                Glyphs.TaskViewTile(c, icon, S * icon.W / (56 * S));
                c.DarkInk = false;
                break;
            case Kind.Tray: DrawTray(c, icon, false); break;
            case Kind.Folder:
            {
                // Frosted, like the folders on the desktop, with what's inside in miniature.
                float inset = icon.W * 0.06f, r = icon.W * 0.24f;
                var tile = new Box(icon.X + inset, icon.Y + inset, icon.W - 2 * inset, icon.H - 2 * inset);
                bool open = Folders?.Group == slot.Group;
                c.FillRoundRect(tile.X, tile.Y, tile.W, tile.H, r, new Color4(1, 1, 1, open ? 0.32f : 0.2f));
                c.StrokeRoundRect(tile.X, tile.Y, tile.W, tile.H, r, new Color4(1, 1, 1, 0.35f), 1 * S);
                var items = Ctx.DesktopGroups.Groups.FirstOrDefault(g => g.Name == slot.Group).Items ?? new List<DesktopItem>();
                FolderTree.Folder(c, Ctx, tile, items);
                break;
            }
            case Kind.Status: DrawStatus(c, icon); break;
            case Kind.Launch: DrawLaunch(c, slot, icon); break;
            case Kind.NewLaunch: DrawNewLaunch(c, slot, icon); break;
            default:
                var bitmap = Ctx.Icons.Get(IconKey(slot) ?? "");
                if (bitmap is not null) c.Image(slot.Fall.Home ? bitmap : FallPicture(bitmap), icon.X, icon.Y, icon.W, icon.H);
                else c.FillRoundRect(icon.X + icon.W * 0.1f, icon.Y + icon.W * 0.1f, icon.W * 0.8f, icon.H * 0.8f, icon.W * 0.2f, Ink.Fill);
                break;
        }
    }

    /// <summary>A small green lightning badge in the icon's corner: this opens several apps at once.</summary>
    static void Bolt(Canvas c, Box icon)
    {
        float r = icon.W * 0.13f;
        c.FillCircle(icon.Right - r * 0.7f, icon.Y + r * 0.7f, r, Ink.Green);
        c.FillPolygon([new Vector2(icon.Right - r * 0.55f, icon.Y + r * 0.05f), new Vector2(icon.Right - r * 1.15f, icon.Y + r * 0.85f),
            new Vector2(icon.Right - r * 0.75f, icon.Y + r * 0.85f), new Vector2(icon.Right - r * 0.9f, icon.Y + r * 1.4f),
            new Vector2(icon.Right - r * 0.25f, icon.Y + r * 0.55f), new Vector2(icon.Right - r * 0.65f, icon.Y + r * 0.55f)], Ink.Primary);
    }

    /// <summary>
    /// A launcher: the user's own icon, or else the icons of the first two apps it opens,
    /// one in front of the other, with the lightning badge.
    /// </summary>
    void DrawLaunch(Canvas c, Slot slot, Box icon)
    {
        var group = slot.Launch!;
        if (dropToLaunch >= 0 && dragging && slots.IndexOf(slot) == dropToLaunch)
            c.FillRoundRect(icon.X, icon.Y, icon.W, icon.H, icon.W * 0.24f, new Color4(1, 1, 1, 0.3f));
        if (group.Icon is { } own && Ctx.Icons.Get(own) is { } picture) { c.Image(picture, icon.X, icon.Y, icon.W, icon.H); return; }
        var apps = group.Apps.Take(2).ToList();
        if (apps.Count == 2)
        {
            float back = icon.W * 0.62f, front = icon.W * 0.7f;
            if (Ctx.Icons.Get(apps[1]) is { } b) c.Image(b, icon.Right - back - icon.W * 0.02f, icon.Y + icon.W * 0.04f, back, back, 0.85f);
            c.SoftShadow(icon.X + front * 0.55f, icon.Bottom - front * 0.1f, front * 0.45f, front * 0.12f, 0.3f);
            if (Ctx.Icons.Get(apps[0]) is { } f) c.Image(f, icon.X + icon.W * 0.02f, icon.Bottom - front - icon.W * 0.02f, front, front);
        }
        else if (apps.Count == 1 && Ctx.Icons.Get(apps[0]) is { } only)
            c.Image(only, icon.X + icon.W * 0.08f, icon.Y + icon.W * 0.08f, icon.W * 0.84f, icon.W * 0.84f);
        else c.FillRoundRect(icon.X + icon.W * 0.1f, icon.Y + icon.W * 0.1f, icon.W * 0.8f, icon.H * 0.8f, icon.W * 0.2f, Ink.Fill);
        Bolt(c, icon);
    }

    /// <summary>The + at the end: makes a new launcher.</summary>
    void DrawNewLaunch(Canvas c, Slot slot, Box icon)
    {
        bool lit = dropToLaunch >= 0 && dragging && slots.IndexOf(slot) == dropToLaunch;
        float inset = icon.W * 0.14f, r = icon.W * 0.22f;
        c.FillRoundRect(icon.X + inset, icon.Y + inset, icon.W - 2 * inset, icon.H - 2 * inset, r, new Color4(1, 1, 1, lit ? 0.3f : 0.1f));
        c.StrokeRoundRect(icon.X + inset, icon.Y + inset, icon.W - 2 * inset, icon.H - 2 * inset, r, new Color4(1, 1, 1, 0.35f), 1 * S);
        float k = icon.W * 0.16f;
        c.Line(new Vector2(icon.CenterX - k, icon.CenterY), new Vector2(icon.CenterX + k, icon.CenterY), Ink.Primary, 2 * S);
        c.Line(new Vector2(icon.CenterX, icon.CenterY - k), new Vector2(icon.CenterX, icon.CenterY + k), Ink.Primary, 2 * S);
    }

    // ---------- one-click launchers ----------

    static bool IsRunning(string app)
    {
        string name = Path.GetFileNameWithoutExtension(AppLauncher.FileOf(app) ?? app);
        return name.Length > 0 && WindowOps.IsRunning([name]);
    }

    /// <summary>Opens every app of the launcher that isn't open yet (those already running are left alone).</summary>
    void LaunchAll(Slot slot)
    {
        Kick(slot);
        foreach (var app in slot.Launch!.Apps)
        {
            if (IsRunning(app)) continue;
            AppLauncher.Open(app, workingDir: Path.GetDirectoryName(AppLauncher.FileOf(app) ?? app));
        }
    }

    static (string, string)[] AppFilters => [(Strings.FilterApps, "*.exe;*.lnk;*.url;*.appref-ms;*.bat;*.cmd"), (Strings.FilterAll, "*.*")];

    /// <summary>Asks for files with Windows' Open dialog; <paramref name="then"/> runs on the UI thread with the answer.</summary>
    void Ask(string title, (string, string)[] filters, bool many, Action<string[]> then)
    {
        if (picking is not null) return;   // one dialog at a time
        picking = FilePicker.Pick(title, filters, many);
        picked = then;
    }

    void NewLauncher(IEnumerable<string> apps) => NewLauncher(apps.Select(a => (ItemName(a), a)).ToList());

    void NewLauncher(List<(string Name, string Path)> apps)
    {
        var list = apps.DistinctBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return;
        string name = string.Join(" + ", list.Take(2).Select(a => a.Name)) + (list.Count > 2 ? " …" : "");
        Set.Launchers.Add(new LaunchGroup { Name = name, Apps = [.. list.Select(a => a.Path)] });
        if (!Set.LaunchSection) Set.LaunchSection = true;
        Ctx.Store.Save();
        Refresh();
    }

    void AddToLauncher(LaunchGroup group, IEnumerable<string> apps)
    {
        foreach (var app in apps)
            if (!group.Apps.Contains(app, StringComparer.OrdinalIgnoreCase)) group.Apps.Add(app);
        Ctx.Store.Save();
        Refresh();
    }

    /// <summary>Files dropped on the Dock: on a launcher they join it, on the + they make one; elsewhere they go in the tray.</summary>
    public void DropFiles(IReadOnlyList<string> paths, Vector2 at)
    {
        int i = HitSlot(at);
        if (i >= 0 && slots[i].App is { } app && app.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            // dropped on a program: it opens them, as when they're dropped on its taskbar button and let go on its window
            Kick(slots[i]);
            AppLauncher.Open(app.Path, string.Join(' ', paths.Select(p => '"' + p + '"')));
            return;
        }
        if (i >= 0 && slots[i].Kind == Kind.Launch) AddToLauncher(slots[i].Launch!, paths);
        else if (i >= 0 && slots[i].Kind == Kind.NewLaunch) NewLauncher(paths);
        else AddRightItems(paths);
    }

    List<(string?, Action?)> LaunchMenu(Slot slot)
    {
        var group = slot.Launch!;
        List<(string?, Action?)> items = [(Strings.LauncherOpenAll, () => LaunchAll(slot)), (null, null),
            (Strings.LauncherChooseApps, () => Ctx.PickApps(group.Apps, picks =>
            {
                group.Apps = [.. picks.Select(p => p.Path)];
                if (group.Apps.Count == 0) Set.Launchers.Remove(group);
                Ctx.Store.Save();
                Refresh();
            })),
            (Strings.LauncherAddFiles, () => Ask(Strings.PickApps, AppFilters, true, files => AddToLauncher(group, files)))];
        foreach (var app in group.Apps.ToList())
            items.Add((Strings.LauncherRemoveApp(ItemName(app)), () => { group.Apps.Remove(app); Ctx.Store.Save(); Refresh(); }));
        items.Add((null, null));
        items.Add((Strings.LauncherIcon, () => Ask(Strings.PickIcon, [(Strings.FilterIcons, "*.png;*.jpg;*.jpeg;*.bmp;*.ico;*.exe;*.lnk"), (Strings.FilterAll, "*.*")], false,
            files => { if (files.Length > 0) { group.Icon = files[0]; Ctx.Store.Save(); Dirty = true; } })));
        if (group.Icon is not null) items.Add((Strings.LauncherIconReset, () => { group.Icon = null; Ctx.Store.Save(); Dirty = true; }));
        items.Add((null, null));
        items.Add((Strings.LauncherDelete, () => { Set.Launchers.Remove(group); Ctx.Store.Save(); Refresh(); }));
        items.Add((Strings.DockSettings, Ctx.OpenDockSettings));
        return items;
    }

    /// <summary>A tray program's own tray picture, when its program file gives no icon (Store apps).</summary>
    Vortice.Direct2D1.ID2D1Bitmap1? TraySnapshot(TrayApp app)
    {
        if (app.Icon is not { } png) return null;
        if (!snapshots.TryGetValue(app.Path, out var bitmap))
        {
            try { bitmap = Ctx.Canvas.CreateBitmap(ImageFile.LoadFromBytes(png)); } catch (Exception) { bitmap = null; }
            snapshots[app.Path] = bitmap;
        }
        return bitmap;
    }

    /// <summary>
    /// The tray: a chevron, a triangle without its bottom side. It turns over while the tray
    /// is open (the programs came out of it and go back in), and grows while something is
    /// dragged onto it.
    /// </summary>
    void DrawTray(Canvas c, Box icon, bool hovered)
    {
        float cx = icon.CenterX, cy = icon.CenterY;
        float k = icon.H * 0.2f * (dropToTray && dragging ? 1.3f : 1);   // the chevron is 2k wide: TrayW outside the soft style
        if (hovered || dropToTray && dragging) c.FillCircle(cx, cy, k * 1.9f, Ink.Hover);
        float turn = MathF.PI * Math.Clamp(trayTurn.Value, -0.2f, 1.2f);
        Vector2 Point(float x, float y) => new(cx + x * MathF.Cos(turn) - y * MathF.Sin(turn), cy + x * MathF.Sin(turn) + y * MathF.Cos(turn));
        Vector2[] chevron = [Point(-k, k * 0.5f), Point(0, -k * 0.5f), Point(k, k * 0.5f)];
        c.DarkInk = DarkInk;
        if (!DarkInk)
        {
            Vector2[] shadow = [chevron[0] + new Vector2(0, 1.2f * S), chevron[1] + new Vector2(0, 1.2f * S), chevron[2] + new Vector2(0, 1.2f * S)];
            c.Polyline(shadow, new Color4(0, 0, 0, 0.28f), 2.6f * S);
        }
        c.Polyline(chevron, Ink.Primary, 2.4f * S);
        c.DarkInk = false;
    }


    /// <summary>The launch bounce, unless it's turned off in the settings.</summary>
    void Kick(Slot slot) { if (Set.Bounce) slot.Bounce.Kick(-6); }

    /// <summary>
    /// A click with a key held, as on the Windows taskbar: Shift opens another window of the app,
    /// Ctrl+Shift opens one as administrator, Ctrl goes round its open windows one by one. False
    /// when no such key is held (an ordinary click).
    /// </summary>
    bool Modified(Slot slot, DockApp app)
    {
        bool shift = Win32.GetKeyState(0x10) < 0, ctrl = Win32.GetKeyState(0x11) < 0;
        if (!shift && !ctrl) return false;
        if (shift)
        {
            Kick(slot);
            AppLauncher.Open(app.Shortcut ?? app.Path, admin: ctrl);
            return true;
        }
        var windows = app.Windows.Where(Win32.IsWindow).ToList();
        if (windows.Count == 0) return false;
        int now = windows.IndexOf(Win32.GetForegroundWindow());
        WindowOps.Focus(windows[(now + 1) % windows.Count]);
        return true;
    }

    /// <summary>Moves the tray icon at <paramref name="from"/> to <paramref name="to"/>, and remembers the order.</summary>
    public void MoveTrayEntry(int from, int to)
    {
        var list = TrayEntries.ToList();
        if (from < 0 || from >= list.Count || to < 0 || to >= list.Count) return;
        var moved = list[from];
        list.RemoveAt(from);
        list.Insert(to, moved);
        TrayEntries = list;
        Set.TrayOrder = [.. list.Select(e => e.Path)];
        Ctx.Store.Save();
    }

    /// <summary>A middle click on an app opens another window of it (or the app, when it isn't running), as on the taskbar.</summary>
    public override void OnMiddleClick(Vector2 p)
    {
        int i = HitSlot(p);
        if (i < 0 || slots[i].App is not { } app) return;
        Kick(slots[i]);
        AppLauncher.Open(app.Shortcut ?? app.Path);
    }

    /// <summary>
    /// A window flashed for attention (what makes a taskbar button turn orange, e.g. a new message): its
    /// program's icons bounce and glow orange until one of its windows comes to the front. A program
    /// that's in front already is being looked at, so its flashing changes nothing.
    /// </summary>
    public void Alert(nint window)
    {
        string? program = ProgramOf(window);
        if (program is not null && string.Equals(program, ProgramOf(Win32.GetForegroundWindow()), StringComparison.OrdinalIgnoreCase)) return;
        foreach (var slot in SlotsOf(window, program))
        {
            if (slot.Alert) continue;
            slot.Bounce.Kick(-8);
            slot.Alert = true;
            PeekIcon(slot);   // hidden: it pokes up over the bottom edge
            Dirty = true;
            Log.Write($"attention: {slot.Label}");
        }
    }

    /// <summary>A window came to the front: its program has been seen to, every icon of it.</summary>
    public void Seen(nint window)
    {
        foreach (var slot in SlotsOf(window, ProgramOf(window)))
        {
            if (!slot.Alert) continue;
            slot.Alert = false;
            Dirty = true;
            Log.Write($"attention seen: {slot.Label}");
        }
    }

    /// <summary>The program file a window belongs to.</summary>
    static string? ProgramOf(nint window)
    {
        if (window == 0) return null;
        Win32.GetWindowThreadProcessId(window, out uint pid);
        return pid == 0 ? null : Win32.ProcessPath(pid);
    }

    /// <summary>
    /// Every icon that stands for the program a window belongs to: an app with that window or that
    /// program file, or one of the user's own icons run as that program (the app may well be in the
    /// Dock twice, e.g. kept from the tray and running).
    /// </summary>
    IEnumerable<Slot> SlotsOf(nint window, string? program)
    {
        if (window == 0) yield break;
        string? name = program is null ? null : Path.GetFileNameWithoutExtension(program);
        foreach (var s in slots)
        {
            if (s.App is { } app && (app.Windows.Contains(window) || program is not null && string.Equals(app.Path, program, StringComparison.OrdinalIgnoreCase)))
                yield return s;
            else if (s.Extra is { } extra && name is not null && ProcessNames(extra).Contains(name, StringComparer.OrdinalIgnoreCase))
                yield return s;
        }
    }

    void RunExtra(Slot slot)
    {
        var extra = slot.Extra!;
        var names = ProcessNames(extra);
        if (names.Length > 0 && WindowOps.IsRunning(names))
        {
            // Already running: bring it forward instead of starting it again.
            WindowOps.Show(names, WindowOps.Pids(names));
            return;
        }
        if (extra.Path is not null)
        {
            Kick(slot);
            AppLauncher.Open(extra.Path, extra.Args);
        }
    }

    // ---------- right-click menus ----------

    public override void OnRightClick(Vector2 p)
    {
        int i = HitSlot(p);
        var slot = i >= 0 ? slots[i] : null;
        switch (slot?.Kind)
        {
            case Kind.App: Ctx.ShowAppMenu(AppMenu(slot, slot.App!)); break;
            case Kind.Extra: Ctx.ShowAppMenu(ExtraMenu(slot)); break;
            case Kind.Tray:
                Ctx.ShowMenu([(Ctx.OpenPanel == "tray" ? Strings.TrayClose : Strings.TrayOpenMenu, () => Ctx.TogglePanel("tray")),
                    (Strings.TrayRestore, Set.TrayHidden.Count > 0 ? () => { Set.TrayHidden.Clear(); Ctx.Store.Save(); Refresh(); } : null),
                    (null, null), .. DockItems()]);
                break;
            case Kind.Folder:
                Ctx.ShowMenu([(Strings.Open, () => OpenFolder(slot)), (Strings.OpenInExplorer, () => AppLauncher.Open(DesktopFiles.Roots.First())),
                    (Strings.FoldersToDesktop, () => { Ctx.Config.Desktop.Place = "edge"; Folders?.Close(); Ctx.Store.Save(); Ctx.ApplySettings(true); }),
                    (null, null), (Strings.DesktopSettings, Ctx.OpenDesktopSettings), .. DockItems()]);
                break;
            case Kind.Launch:
                Ctx.ShowAppMenu(LaunchMenu(slot));
                break;
            case Kind.NewLaunch:
                Ctx.ShowMenu([(Strings.NewLauncher, () => Ctx.PickApps([], picks => NewLauncher(picks))),
                    (Strings.NewLauncherFromFiles, () => Ask(Strings.PickApps, AppFilters, true, NewLauncher)), (null, null), .. DockItems()]);
                break;
            case Kind.Status:
                Ctx.ShowMenu([(Ctx.Config.Appearance.ShowStats ? Strings.StatsHide : Strings.StatsShow,
                        () => { Ctx.Config.Appearance.ShowStats = !Ctx.Config.Appearance.ShowStats; Ctx.Store.Save(); Ctx.ApplySettings(true); }),
                    (Strings.StatusOut, () => { Ctx.Config.Appearance.StatusPlace = "free"; Ctx.SetPanel(null); Ctx.Store.Save(); Ctx.ApplySettings(true); }),
                    (null, null), .. DockItems()]);
                break;
            case Kind.AllApps:
                Ctx.ShowMenu([(Strings.LauncherIcon, () => Ask(Strings.PickIcon, [(Strings.FilterIcons, "*.png;*.jpg;*.jpeg;*.bmp;*.ico;*.exe;*.lnk"), (Strings.FilterAll, "*.*")], false,
                        files => { if (files.Length > 0) { Set.AllAppsIcon = files[0]; Ctx.Store.Save(); Dirty = true; } })),
                    (Strings.LauncherIconReset, Set.AllAppsIcon is not null ? () => { Set.AllAppsIcon = null; Ctx.Store.Save(); Dirty = true; } : null),
                    (null, null), .. DockItems()]);
                break;
            case Kind.Start: Ctx.ShowMenu([.. Power.Menu(), (null, null), .. DockItems()]); break;   // as on Windows: lock, sleep, restart, shut down
            default: Ctx.ShowMenu(DockItems()); break;   // the Dock's glass, Task view: Dock settings, then GlassDock's own menu
        }
    }

    /// <summary>The last items of every Dock menu: back to the bottom once it was dragged up, hiding on or off (GlassDock's own settings and Quit follow).</summary>
    /// <summary>Windows' Task Manager (it asks for administrator rights itself when it needs them).</summary>
    public static void OpenTaskManager() => AppLauncher.Open(Path.Combine(Environment.SystemDirectory, "Taskmgr.exe"));

    List<(string?, Action?)> DockItems()
    {
        List<(string?, Action?)> items = [(Strings.TaskManager, OpenTaskManager)];   // as on the taskbar; the settings are GlassDock's own item, after these
        if (Set.BottomMargin > 40)
            items.Add((Strings.DockToBottom, () => { Set.BottomMargin = 12; Ctx.Store.Save(); Ctx.ApplySettings(true); }));
        items.Add(HideItem());
        return items;
    }

    /// <summary>
    /// Like the macOS Dock: the app's open windows, then open / show in Explorer, keep or
    /// remove and the Dock's settings, and last, closing its windows.
    /// </summary>
    List<(string?, Action?)> AppMenu(Slot slot, DockApp app)
    {
        var windows = app.Windows.Where(Win32.IsWindow).ToList();
        var items = WindowItems(windows);
        // first, as on the taskbar, its jump list: what it set up itself and what it opened lately (read now, from Windows' own lists)
        if (JumpLists.Read(app.Path, app.Shortcut, windows) is { } jump)
        {
            var list = new List<(string?, Action?)>();
            foreach (var group in jump.Groups)
            {
                list.Add((group.Kind switch
                {
                    JumpLists.Kind.Tasks => Strings.Tasks,
                    JumpLists.Kind.Frequent => Strings.Frequent,
                    JumpLists.Kind.Recent => Strings.Recent,
                    _ => Shorten(group.Title ?? "", 42),
                }, null));
                foreach (var r in group.Items) list.Add(("   " + Shorten(r.Name, 42), () => OpenJumpItem(app, jump, r)));
                list.Add((null, null));
            }
            items.InsertRange(0, list);
        }
        string launch = app.Shortcut ?? app.Path;
        // Running but only in the tray: show it, or open a new window on purpose.
        bool inTray = windows.Count == 0 && WindowOps.IsRunningFile(app.Path);
        if (inTray) items.Add((Strings.ShowWindow, () => WindowOps.ShowRunning(app.Path)));   // from its tray icon, as a click there would
        items.Add((windows.Count > 0 || inTray ? Strings.NewWindow : Strings.Open, () =>
        {
            if (windows.Count == 0 && !inTray) Kick(slot);
            AppLauncher.Open(launch);
        }));
        AddFileItems(items, AppLauncher.FileOf(app.Path));
        items.Add((null, null));
        if (!app.Pinned) items.Add((Strings.KeepInDock, () => Keep(app)));
        else if (Set.Hidden.Contains(app.Path, StringComparer.OrdinalIgnoreCase)) items.Add((Strings.KeepInDock, () => SetHidden(app.Path, false)));
        else items.Add((Strings.RemoveFromDock, () => SetHidden(app.Path, true)));
        items.Add((Strings.DockSettings, Ctx.OpenDockSettings));
        if (windows.Count > 0)
        {
            items.Add((null, null));
            items.Add((windows.Count > 1 ? Strings.CloseAllWindows : Strings.CloseWindows, () => AppLauncher.CloseWindows(app)));
        }
        return items;
    }

    List<(string?, Action?)> ExtraMenu(Slot slot)
    {
        var extra = slot.Extra!;
        if (slot.App is { } kept)
        {
            var menu = AppMenu(slot, kept);
            int keep = menu.FindIndex(m => m.Item1 == Strings.KeepInDock);
            if (keep >= 0) menu[keep] = (Strings.RemoveFromDock, () => RemoveExtra(extra));
            return menu;
        }
        var names = ProcessNames(extra);
        var items = slot.Running ? WindowItems(WindowOps.AppWindows(WindowOps.Pids(names))) : [];
        items.Add((slot.Running ? Strings.ShowWindow : Strings.Open, () => RunExtra(slot)));
        if (extra.Path is not null) AddFileItems(items, AppLauncher.FileOf(extra.Path));
        items.Add((null, null));
        items.Add((Strings.RemoveFromDock, () => RemoveExtra(extra)));
        items.Add((Strings.DockSettings, Ctx.OpenDockSettings));
        return items;
    }

    static List<(string?, Action?)> WindowItems(List<nint> windows)
    {
        var items = new List<(string?, Action?)>();
        foreach (var w in windows.Take(12))
        {
            string title = Win32.WindowText(w).Trim();
            if (title.Length == 0) continue;
            if (title.Length > 60) title = title[..57] + "…";
            items.Add((title, () => WindowOps.Focus(w)));
        }
        if (items.Count > 0) items.Add((null, null));
        return items;
    }

    static string Shorten(string text, int most) => text.Length <= most ? text : text[..(most - 1)] + "…";

    /// <summary>
    /// Something from an app's jump list: one of its shortcuts (a task) runs; a file or folder opens in that
    /// app; anything else as Windows would open it.
    /// </summary>
    static void OpenJumpItem(DockApp app, JumpLists.JumpList jump, JumpLists.Item item)
    {
        if (item.IsLink) JumpLists.Run(jump, item);
        else if ((File.Exists(item.Path) || Directory.Exists(item.Path)) && app.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            AppLauncher.Open(app.Path, '"' + item.Path + '"');
        else AppLauncher.Open(item.Path);
    }

    static void AddFileItems(List<(string?, Action?)> items, string? file)
    {
        if (file is null) return;
        items.Add((Strings.ShowInExplorer, () => AppLauncher.ShowInExplorer(file)));
    }

    void SetHidden(string path, bool hide)
    {
        Set.Hidden.RemoveAll(h => h.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (hide) Set.Hidden.Add(path);
        Ctx.Store.Save();
        Refresh();
    }

    /// <summary>Keeps a running app in the Dock after it quits (stored as a plain extra icon).</summary>
    void Keep(DockApp app)
    {
        Ctx.Config.DockExtras.Add(new DockExtra
        {
            Name = Ctx.Config.UniqueExtraName(app.Name),
            Path = app.Path,
            Process = Path.GetFileNameWithoutExtension(app.Path),
        });
        Ctx.Store.Save();
        Refresh();
    }

    void RemoveExtra(DockExtra extra)
    {
        Ctx.Config.DockExtras.Remove(extra);
        Ctx.Store.Save();
        Refresh();
    }
}
