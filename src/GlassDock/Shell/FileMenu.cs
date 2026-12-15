using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Native;

namespace GlassDock.Shell;

/// <summary>
/// The right-click menu of a file or folder shown in GlassDock (the cards on the screen's edge, the Dock's folders): what
/// Explorer's has, in its order, opened at once; its last row brings up Windows' own with everything other programs add.
/// </summary>
public static class FileMenu
{
    /// <param name="open">Opens it (the place it is shown in may mark it as seen).</param>
    /// <param name="rename">Starts typing its new name, where it is shown.</param>
    /// <param name="changed">Something was done to files: what is shown may have to be read again (on the UI thread).</param>
    public static List<(string?, Action?)> Of(ShellContext ctx, DesktopItem it, Action open, Action rename, Action changed)
    {
        void Do(string verb) => FileActions.Run(it.Path, verb, wrong => ctx.OnUi.Enqueue(() => { if (wrong is not null) ctx.Notify(wrong); changed(); }));
        var items = new List<(string?, Action?)> { (it.IsFolder ? Strings.OpenInExplorer : Strings.Open, open) };
        string ext = it.IsFolder ? "" : Path.GetExtension(it.Path).ToLowerInvariant();
        bool program = ext is ".exe" or ".lnk" or ".bat" or ".cmd" or ".msi";
        if (program && ext != ".msi") items.Add((Strings.SetRunAsAdmin, () => AppLauncher.Open(it.Path, admin: true)));
        if (!it.IsFolder && !program) items.Add((Strings.OpenWith, () => FileActions.OpenWith(it.Path)));
        items.AddRange([
            (Strings.ShowInExplorer, () => AppLauncher.ShowInExplorer(it.Path)),
            (null, null),
            (Strings.CutFile, () => Do(FileActions.Cut)),
            (Strings.CopyFile, () => Do(FileActions.Copy)),
        ]);
        if (it.IsFolder) items.Add((Strings.PasteFile, FileActions.CanPaste ? () => Do(FileActions.Paste) : null));
        items.AddRange([
            (Strings.CopyFilePath, () => FileActions.CopyPath(it.Path)),
            (null, null),
            (Strings.MakeShortcut, () => Do(FileActions.Shortcut)),
            (Strings.DeleteFile, () => Do(FileActions.Delete)),
            (Strings.RenameFolder, rename),
        ]);
        return items;
    }

    /// <summary>The menu's end, after what the place it is shown in adds.</summary>
    public static List<(string?, Action?)> End(ShellContext ctx, DesktopItem it) =>
    [
        (null, null),
        (Strings.FileProperties, () => FileActions.Run(it.Path, FileActions.Properties, wrong => { if (wrong is not null) ctx.Notify(wrong); })),
        (Strings.MoreOptions, () => FileActions.MoreOptions(it.Path, space: false)),
    ];

    /// <summary>A click on the empty space in a folder: what can be made or put there.</summary>
    /// <param name="made">What was made (it is to be given its name next), on the UI thread.</param>
    /// <param name="paste">Puts what is on the clipboard there.</param>
    public static List<(string?, Action?)> Space(ShellContext ctx, string folder, Action<string> made, Action paste)
    {
        void New(bool isFolder)
        {
            if (FileActions.New(folder, isFolder) is { } path) made(path);
            else ctx.Notify(Strings.CannotMake);
        }
        return
        [
            (Strings.NewFolderHere, () => New(true)),
            (Strings.NewTextFile, () => New(false)),
            (Strings.PasteFile, FileActions.CanPaste ? paste : null),
            (null, null),
            (Strings.OpenInExplorer, () => AppLauncher.Open(folder)),
            (Strings.MoreOptions, () => FileActions.MoreOptions(folder, space: true)),
        ];
    }

    /// <summary>Types a file's or folder's new name over its old one.</summary>
    /// <param name="label">Where its name is drawn.</param>
    /// <param name="changed">It has its new name (on the UI thread).</param>
    public static void Rename(ShellContext ctx, DesktopItem it, Box label, Action changed)
    {
        string full = Path.GetFileName(it.Path.TrimEnd('\\')), ext = it.IsFolder ? "" : Path.GetExtension(full);
        // A shortcut's extension is never shown, here or in Explorer; any other is, but only the name before it is selected.
        string hidden = ext.ToLowerInvariant() is ".lnk" or ".url" ? ext : "";
        string shown = full[..^hidden.Length];
        int select = hidden.Length > 0 || ext.Length == full.Length ? shown.Length : full.Length - ext.Length;
        float s = ctx.S, w = Math.Clamp(ctx.Canvas.Measure(shown, 12 * s) + 30 * s, label.W + 12 * s, 300 * s), h = 25 * s;
        float x = Math.Clamp(label.CenterX - w / 2, 4 * s, MathF.Max(4 * s, ctx.Width - w - 4 * s));
        var at = new Box(MathF.Round(ctx.Origin.X + x), MathF.Round(ctx.Origin.Y + label.CenterY - h / 2), MathF.Round(w), MathF.Round(h));
        RenameBox.Open(at, shown, select, s, typed =>
        {
            string name = typed is null ? "" : FileActions.Clean(typed + hidden);
            if (name.Length == 0 || name == hidden || name == full) return;
            FileActions.Rename(it.Path, name, it.IsFolder, next => ctx.OnUi.Enqueue(() =>
            {
                if (next is null) return;
                if (DesktopGroups.Renamed(ctx.Config.Desktop, it.Path, next)) { ctx.Store.Save(); ctx.DesktopGroups.Refresh(); }
                changed();
            }));
        });
    }
}
