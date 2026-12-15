using System.Collections.Concurrent;
using GlassDock.Core;

namespace GlassDock.Apps;

/// <summary>A file or folder on the desktop (or inside a folder opened from it), and when it was made (UTC).</summary>
public sealed record DesktopItem(string Path, string Name, bool IsFolder, DateTime Made = default);

/// <summary>
/// The desktop's files (the user's desktop and the shared Public desktop), sorted into
/// the groups from the settings, and the contents of folders opened from them. Watches
/// the desktop so the groups follow files being added, renamed or deleted.
/// </summary>
public sealed class DesktopFiles : IDisposable
{
    readonly List<FileSystemWatcher> watchers = [];
    volatile bool changed = true;
    /// <summary>Files renamed on the desktop since they were last taken from here.</summary>
    public ConcurrentQueue<(string Old, string New)> Renames { get; } = new();

    public DesktopFiles()
    {
        foreach (var root in Roots)
        {
            try
            {
                var w = new FileSystemWatcher(root) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName, IncludeSubdirectories = false };
                w.Created += (_, _) => changed = true;
                w.Deleted += (_, _) => changed = true;
                w.Renamed += (_, e) => { Renames.Enqueue((e.OldFullPath, e.FullPath)); changed = true; };
                w.EnableRaisingEvents = true;
                watchers.Add(w);
            }
            catch (Exception e) { Log.Write($"desktop watch {root}: {e.Message}"); }
        }
    }

    /// <summary>True once after the desktop changed (and at the start): time to read it again.</summary>
    public bool TakeChanged()
    {
        if (!changed) return false;
        changed = false;
        return true;
    }

    public static IEnumerable<string> Roots =>
        new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) }
            .Where(p => p.Length > 0 && Directory.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Everything on the desktop, by name.</summary>
    public static List<DesktopItem> ReadDesktop() =>
        Roots.SelectMany(root => List(root, int.MaxValue)).OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>
    /// A folder's contents, hidden and system files left out: folders first, then the files sorted by type the
    /// way the desktop's are (in the order of <paramref name="groups"/>, when given), each kind by name.
    /// </summary>
    public static List<DesktopItem> List(string folder, int max = 300, IReadOnlyList<DesktopGroup>? groups = null)
    {
        var items = new List<DesktopItem>();
        try
        {
            var dir = new DirectoryInfo(folder);
            foreach (var e in dir.EnumerateFileSystemInfos())
            {
                if ((e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                bool isFolder = (e.Attributes & FileAttributes.Directory) != 0;
                string name = isFolder || e.Extension.Length == 0 ? e.Name : Path.GetFileNameWithoutExtension(e.Name);
                items.Add(new DesktopItem(e.FullName, name, isFolder, e.CreationTimeUtc));
                if (items.Count >= max) break;
            }
        }
        catch (Exception e) { Log.Write($"list {folder}: {e.Message}"); }
        return items.OrderByDescending(i => i.IsFolder).ThenBy(i => groups is null ? 0 : GroupOf(i, groups) is int g and >= 0 ? g : int.MaxValue)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>One file or folder anywhere, named as in a folder's list; null when it isn't there (any more).</summary>
    public static DesktopItem? Item(string path)
    {
        try
        {
            if (Directory.Exists(path)) return new DesktopItem(path, Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path, true);
            if (!File.Exists(path)) return null;
            string name = Path.GetExtension(path).Length == 0 ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
            return new DesktopItem(path, name, false);
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// The group a desktop item belongs in: the first whose list has its extension ("folder"
    /// for folders), else the first with "*"; -1 when none takes it.
    /// </summary>
    public static int GroupOf(DesktopItem item, IReadOnlyList<DesktopGroup> groups)
    {
        string key = item.IsFolder ? "folder" : Path.GetExtension(item.Path).ToLowerInvariant();
        for (int i = 0; i < groups.Count; i++)
            if (groups[i].Extensions.Any(x => x.Equals(key, StringComparison.OrdinalIgnoreCase))) return i;
        for (int i = 0; i < groups.Count; i++)
            if (groups[i].Extensions.Contains("*")) return i;
        return -1;
    }

    public void Dispose()
    {
        foreach (var w in watchers) w.Dispose();
    }
}

/// <summary>
/// The desktop's files sorted into the groups from the settings, then the user's own folders
/// (whatever is in one of those is left out of the sorted groups), kept up to date in the
/// background (read again when the desktop changes). What is new on the desktop (made, or put
/// there, in the last day) comes first in its group: Windows' own icons are hidden, so a file
/// just made would otherwise only be somewhere among the others, by name. Shared by the Dock's
/// folder section and the cards on the screen's edge.
/// </summary>
public sealed class DesktopGroups : IDisposable
{
    readonly DesktopFiles files = new();
    Task<List<DesktopItem>>? reading;
    List<DesktopItem> all = [];
    List<DesktopGroup>? defs;
    List<CustomFolder>? customs;
    bool fixedItems;   // set by LoadItems: the desktop itself isn't read any more
    bool stale;        // a folder of the user's own changed (Refresh)
    // what is new
    static readonly TimeSpan NewFor = TimeSpan.FromHours(24);
    readonly HashSet<string> known = new(StringComparer.OrdinalIgnoreCase);                  // every path seen on the desktop so far
    readonly Dictionary<string, DateTime> put = new(StringComparer.OrdinalIgnoreCase);       // when one came that wasn't (a file moved here keeps its old date)
    readonly HashSet<string> opened = new(StringComparer.OrdinalIgnoreCase);                 // opened from here: not marked any more
    HashSet<string> arrived = new(StringComparer.OrdinalIgnoreCase);                         // came since TakeArrived

    /// <summary>The non-empty sorted groups in the settings' order, then the user's own folders (empty ones too).</summary>
    public List<(string Name, List<DesktopItem> Items)> Groups { get; private set; } = [];
    /// <summary>How many of <see cref="Groups"/> are sorted ones; the user's own come after them.</summary>
    public int Sorted { get; private set; }
    /// <summary>Bumped whenever <see cref="Groups"/> changes.</summary>
    public int Version { get; private set; }

    /// <summary>The user's own folder shown as <paramref name="name"/>, or null for a sorted group.</summary>
    public CustomFolder? Custom(string? name)
    {
        int i = Groups.FindIndex(g => g.Name == name);
        return i >= Sorted && customs is { } list && i - Sorted < list.Count ? list[i - Sorted] : null;
    }

    /// <summary>
    /// A file or folder got another name from here: the user's own folders, which know what is in them by its path, go on
    /// having it (and what is inside a renamed folder). True when one of them had it.
    /// </summary>
    public static bool Renamed(DesktopSettings set, string old, string next)
    {
        bool any = false;
        foreach (var paths in set.Custom.Select(c => c.Paths))
            for (int i = 0; i < paths.Count; i++)
                if (paths[i].Equals(old, StringComparison.OrdinalIgnoreCase)) { paths[i] = next; any = true; }
                else if (paths[i].StartsWith(old + "\\", StringComparison.OrdinalIgnoreCase)) { paths[i] = next + paths[i][old.Length..]; any = true; }
        return any;
    }

    /// <summary>A folder of the user's own was made, renamed, filled or emptied: sorted again on the next Tick.</summary>
    public void Refresh() => stale = true;

    /// <summary>Call every frame: starts a read when the desktop changed and takes in a finished one.</summary>
    public void Tick(DesktopSettings set)
    {
        if (files.TakeChanged() && reading is null && !fixedItems) reading = Task.Run(DesktopFiles.ReadDesktop);
        if (reading is { IsCompleted: true })
        {
            if (reading.Status == TaskStatus.RanToCompletion) { TakeIn(reading.Result); Sort(set); }
            reading = null;
        }
        else if (stale || !ReferenceEquals(set.Groups, defs) || !ReferenceEquals(set.Custom, customs)) Sort(set);   // the settings were reloaded
    }

    /// <summary>A new reading of the desktop: what wasn't there before is new (not at the start, when nothing has been seen yet).</summary>
    void TakeIn(List<DesktopItem> next)
    {
        // An old file under another name is still an old file; a new one (a download getting its real name) is new again.
        while (files.Renames.TryDequeue(out var r))
            if (all.FirstOrDefault(i => i.Path.Equals(r.Old, StringComparison.OrdinalIgnoreCase)) is { } was && NewAt(was) == DateTime.MinValue) known.Add(r.New);
        bool first = known.Count == 0;
        var came = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in next)
            if (known.Add(item.Path) && !first && !Temporary(item.Path)) { came.Add(item.Path); put[item.Path] = DateTime.UtcNow; }
        if (came.Count > 0) arrived = came;
        all = next;
    }

    /// <summary>A program's own file while it saves or downloads: there for a moment only.</summary>
    static bool Temporary(string path) =>
        Path.GetFileName(path).StartsWith('~') || Path.GetExtension(path).ToLowerInvariant() is ".tmp" or ".crdownload" or ".part" or ".partial" or ".download";

    /// <summary>When something new was made or put on the desktop; MinValue for what has been there longer than a day.</summary>
    DateTime NewAt(DesktopItem item)
    {
        var at = put.TryGetValue(item.Path, out var came) && came > item.Made ? came : item.Made;
        return at != default && DateTime.UtcNow - at < NewFor ? at : DateTime.MinValue;
    }

    /// <summary>New on the desktop, and not opened from GlassDock yet.</summary>
    public bool IsNew(DesktopItem item) => !opened.Contains(item.Path) && NewAt(item) != DateTime.MinValue;

    /// <summary>It was opened: not marked as new any more (it keeps its place).</summary>
    public void Seen(string path) => opened.Add(path);

    /// <summary>What came to the desktop since the last call.</summary>
    public HashSet<string> TakeArrived()
    {
        var came = arrived;
        arrived = new(StringComparer.OrdinalIgnoreCase);
        return came;
    }

    /// <summary>Reads the desktop right now (screenshots).</summary>
    public void LoadNow(DesktopSettings set)
    {
        all = DesktopFiles.ReadDesktop();
        files.TakeChanged();
        Sort(set);
    }

    /// <summary>For pictures to show other people: these files instead of the desktop's (which isn't read any more).</summary>
    public void LoadItems(List<DesktopItem> items, DesktopSettings set)
    {
        fixedItems = true;
        all = items;
        files.TakeChanged();
        Sort(set);
    }

    void Sort(DesktopSettings set)
    {
        stale = false;
        defs = set.Groups;
        customs = set.Custom;
        var kept = new HashSet<string>(customs.SelectMany(c => c.Paths), StringComparer.OrdinalIgnoreCase);
        var next = defs.Select(d => (d.Name, Items: new List<DesktopItem>())).ToList();
        foreach (var item in all)
            if (!kept.Contains(item.Path) && DesktopFiles.GroupOf(item, defs) is int g and >= 0) next[g].Items.Add(item);
        next.RemoveAll(x => x.Items.Count == 0);
        // The newest first, then the rest by name as they are (the sort keeps the order of equals).
        for (int i = 0; i < next.Count; i++) next[i] = (next[i].Name, next[i].Items.OrderByDescending(NewAt).ToList());
        int sorted = next.Count;
        // The user's own, in the order things were put in; what isn't there any more is skipped (kept in the list,
        // in case a drive comes back).
        foreach (var c in customs)
            next.Add((c.Name, c.Paths.Select(p => all.FirstOrDefault(i => i.Path.Equals(p, StringComparison.OrdinalIgnoreCase)) ?? DesktopFiles.Item(p))
                .Where(i => i is not null).Select(i => i!).ToList()));
        bool same = sorted == Sorted && next.Count == Groups.Count && next.Zip(Groups).All(z => z.First.Name == z.Second.Name
            && z.First.Items.Select(i => i.Path).SequenceEqual(z.Second.Items.Select(i => i.Path)));
        if (same) return;
        Groups = next;
        Sorted = sorted;
        Version++;
    }

    public void Dispose() => files.Dispose();
}

/// <summary>
/// Keeps what is shown of open folders up to date: twice a second, in the background, it looks whether something came to
/// one of them, went, or got another name (the folder's own date says so), and reads the folder again if so.
/// Not with a FileSystemWatcher: that keeps the folder open, and Windows then refuses to rename the one it is in.
/// </summary>
public sealed class FolderWatch
{
    Dictionary<string, DateTime> seen = new(StringComparer.OrdinalIgnoreCase);
    Task<(Dictionary<string, DateTime> Seen, Dictionary<string, List<DesktopItem>> Fresh)>? looking;
    float wait = Every;
    bool again;
    const float Every = 0.5f;

    /// <summary>Something was just done to a file: look at once (and read them all again).</summary>
    public void Now() { again = true; wait = 0; }

    /// <summary>Call every frame with the folders that are open: those that changed, with what is in them now; or null.</summary>
    public Dictionary<string, List<DesktopItem>>? Tick(float dt, IEnumerable<string> open, IReadOnlyList<DesktopGroup> groups)
    {
        if (looking is { IsCompleted: true } done)
        {
            looking = null;
            if (done.IsCompletedSuccessfully)
            {
                seen = done.Result.Seen;
                if (done.Result.Fresh.Count > 0) return done.Result.Fresh;
            }
        }
        if (looking is not null || (wait -= dt) > 0) return null;
        wait = Every;
        var folders = open.ToList();
        if (folders.Count == 0) { seen.Clear(); again = false; return null; }
        var (before, all) = (seen, again);
        again = false;
        looking = Task.Run(() =>
        {
            var now = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            var fresh = new Dictionary<string, List<DesktopItem>>(StringComparer.OrdinalIgnoreCase);
            foreach (string folder in folders)
            {
                if (!Directory.Exists(folder)) continue;   // the one it was in changed too, and closes it
                var at = now[folder] = Directory.GetLastWriteTimeUtc(folder);
                // Just opened: read a moment ago, but it may have changed since.
                bool changed = before.TryGetValue(folder, out var was) ? at != was : (DateTime.UtcNow - at).TotalSeconds < 3;
                if (changed || all) fresh[folder] = DesktopFiles.List(folder, 300, groups);
            }
            return (now, fresh);
        });
        return null;
    }
}
