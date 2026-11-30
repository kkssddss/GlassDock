using GlassDock.Core;

namespace GlassDock.Apps;

/// <summary>A file or folder on the desktop (or inside a folder opened from it).</summary>
public sealed record DesktopItem(string Path, string Name, bool IsFolder);

/// <summary>
/// The desktop's files (the user's desktop and the shared Public desktop), sorted into
/// the groups from the settings, and the contents of folders opened from them. Watches
/// the desktop so the groups follow files being added, renamed or deleted.
/// </summary>
public sealed class DesktopFiles : IDisposable
{
    readonly List<FileSystemWatcher> watchers = [];
    volatile bool changed = true;

    public DesktopFiles()
    {
        foreach (var root in Roots)
        {
            try
            {
                var w = new FileSystemWatcher(root) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName, IncludeSubdirectories = false };
                w.Created += (_, _) => changed = true;
                w.Deleted += (_, _) => changed = true;
                w.Renamed += (_, _) => changed = true;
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

    /// <summary>A folder's contents: folders first, then files, each by name; hidden and system files left out.</summary>
    public static List<DesktopItem> List(string folder, int max = 300)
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
                items.Add(new DesktopItem(e.FullName, name, isFolder));
                if (items.Count >= max) break;
            }
        }
        catch (Exception e) { Log.Write($"list {folder}: {e.Message}"); }
        return items.OrderByDescending(i => i.IsFolder).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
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
/// The desktop's files sorted into the groups from the settings, kept up to date in the
/// background (read again when the desktop changes). Shared by the Dock's folder section
/// and the folders on the desktop.
/// </summary>
public sealed class DesktopGroups : IDisposable
{
    readonly DesktopFiles files = new();
    Task<List<DesktopItem>>? reading;
    List<DesktopItem> all = [];
    List<DesktopGroup>? defs;
    bool fixedItems;   // set by LoadItems: the desktop itself isn't read any more

    /// <summary>The non-empty groups, in the settings' order.</summary>
    public List<(string Name, List<DesktopItem> Items)> Groups { get; private set; } = [];
    /// <summary>Bumped whenever <see cref="Groups"/> changes.</summary>
    public int Version { get; private set; }

    /// <summary>Call every frame: starts a read when the desktop changed and takes in a finished one.</summary>
    public void Tick(List<DesktopGroup> groups)
    {
        if (files.TakeChanged() && reading is null && !fixedItems) reading = Task.Run(DesktopFiles.ReadDesktop);
        if (reading is { IsCompleted: true })
        {
            if (reading.Status == TaskStatus.RanToCompletion) { all = reading.Result; Sort(groups); }
            reading = null;
        }
        else if (!ReferenceEquals(groups, defs)) Sort(groups);   // the settings were reloaded
    }

    /// <summary>Reads the desktop right now (screenshots).</summary>
    public void LoadNow(List<DesktopGroup> groups)
    {
        all = DesktopFiles.ReadDesktop();
        files.TakeChanged();
        Sort(groups);
    }

    /// <summary>For pictures to show other people: these files instead of the desktop's (which isn't read any more).</summary>
    public void LoadItems(List<DesktopItem> items, List<DesktopGroup> groups)
    {
        fixedItems = true;
        all = items;
        files.TakeChanged();
        Sort(groups);
    }

    void Sort(List<DesktopGroup> groups)
    {
        defs = groups;
        var next = groups.Select(d => (d.Name, Items: new List<DesktopItem>())).ToList();
        foreach (var item in all)
            if (DesktopFiles.GroupOf(item, groups) is int g and >= 0) next[g].Items.Add(item);
        next.RemoveAll(x => x.Items.Count == 0);
        bool same = next.Count == Groups.Count && next.Zip(Groups).All(z => z.First.Name == z.Second.Name
            && z.First.Items.Select(i => i.Path).SequenceEqual(z.Second.Items.Select(i => i.Path)));
        if (same) return;
        Groups = next;
        Version++;
    }

    public void Dispose() => files.Dispose();
}
