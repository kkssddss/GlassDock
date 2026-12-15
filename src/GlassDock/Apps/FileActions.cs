using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using GlassDock.Core;
using GlassDock.Native;
using GlassDock.Shell;

namespace GlassDock.Apps;

/// <summary>
/// What File Explorer's own right-click menu does to a file or folder: delete, cut, copy, paste, properties and the rest.
///
/// Explorer itself is asked to do it (through the object its desktop gives scripts), so everything is as it is there: the
/// Recycle Bin, Ctrl+Z, its questions and progress windows. It also keeps two things out of GlassDock: administrator
/// rights on what is started from here, and other programs' additions to the menu, which run inside whoever asks.
/// </summary>
public static class FileActions
{
    // Windows' names for them, the same in every language.
    public const string Delete = "delete", Cut = "cut", Copy = "copy", Paste = "paste", Shortcut = "link", Properties = "properties";

    [DllImport("ole32.dll")] static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll")] static extern int OleFlushClipboard();
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("kernel32.dll")] static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormatW(string name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint DragQueryFileW(nint drop, uint index, char[]? file, uint size);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool SHObjectProperties(nint owner, uint kind, string name, string? page);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(nint owner, string text, string title, uint kind);

    // ---------- Explorer ----------

    static object? Invoke(object on, string name, BindingFlags how, params object?[] with) =>
        on.GetType().InvokeMember(name, how, null, on, with, CultureInfo.InvariantCulture);
    static object? Call(object on, string name, params object?[] with) => Invoke(on, name, BindingFlags.InvokeMethod, with);
    static object? Get(object on, string name) => Invoke(on, name, BindingFlags.GetProperty);

    /// <summary>The scripting object of the desktop Explorer runs (what is asked of it happens in Explorer), or null.</summary>
    static object? Explorer()
    {
        try
        {
            if (Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!) is not { } windows) return null;   // ShellWindows
            var back = new ParameterModifier(5);
            back[3] = true;
            object?[] with = [0, 0, 8 /* the desktop */, 0, 1 /* its object, please */];
            var desktop = windows.GetType().InvokeMember("FindWindowSW", BindingFlags.InvokeMethod, null, windows, with, [back], CultureInfo.InvariantCulture, null);
            return desktop is not null && Get(desktop, "Document") is { } view ? Get(view, "Application") : null;
        }
        catch (Exception e) { Log.Write("explorer's desktop: " + (e.InnerException ?? e).Message); return null; }
    }

    /// <summary>The same object made here: for when Explorer isn't running (and for the tests, which keep out of the user's).</summary>
    static object? Own() => Type.GetTypeFromProgID("Shell.Application") is { } type ? Activator.CreateInstance(type) : null;

    static object? ItemOf(object app, string path)
    {
        string plain = path.TrimEnd('\\');
        if (Path.GetDirectoryName(plain) is { Length: > 0 } folder)
            return Call(app, "NameSpace", folder) is { } parent ? Call(parent, "ParseName", Path.GetFileName(plain)) : null;
        return Call(app, "NameSpace", plain + "\\") is { } drive ? Get(drive, "Self") : null;
    }

    /// <summary>Does it here and now (on a thread of its own: it takes a moment, or as long as Windows' question is up).</summary>
    /// <param name="here">Without Explorer (see <see cref="Own"/>).</param>
    /// <returns>Null when it was done, else what went wrong.</returns>
    public static string? Do(string path, string verb, bool here = false)
    {
        try
        {
            OleInitialize(0);
            var explorer = here ? null : Explorer();
            if ((explorer ?? Own()) is not { } app) return "Shell.Application";
            if (ItemOf(app, path) is not { } item) return Strings.FileGone(Path.GetFileName(path.TrimEnd('\\')));
            // Here, its window would outlive this thread, which holds what it shows: "not available", it said.
            if (explorer is null && verb == Properties) SHObjectProperties(0, 2 /* a path */, path, null);
            else Call(item, "InvokeVerb", verb);
            if (explorer is null && verb is Cut or Copy) OleFlushClipboard();   // it outlives this thread
            return null;
        }
        catch (Exception e)
        {
            string why = (e.InnerException ?? e).Message;
            Log.Write($"{verb} {path}: {why}");
            return why;
        }
    }

    /// <summary>For a check: what Explorer calls this file, or why it couldn't be asked.</summary>
    public static string Reached(string path)
    {
        try { return Explorer() is not { } app ? "(not reached)" : ItemOf(app, path) is { } item ? (string?)Get(item, "Name") ?? "(no name)" : "(not there)"; }
        catch (Exception e) { return (e.InnerException ?? e).Message; }
    }

    /// <summary>Has Explorer do it, in the background; then <paramref name="done"/> (on another thread), with what went wrong or null.</summary>
    public static void Run(string path, string verb, Action<string?>? done = null)
    {
        AllowSetForegroundWindow(uint.MaxValue);   // Explorer's question or window comes to the front, as after a click there
        Sta.Run(() => Do(path, verb)).ContinueWith(t => done?.Invoke(t.IsCompletedSuccessfully ? t.Result : t.Exception?.InnerException?.Message));
    }

    /// <summary>Starts something as Explorer would, so without the administrator rights GlassDock may have.</summary>
    static void Start(string file, string args, string verb)
    {
        AllowSetForegroundWindow(uint.MaxValue);
        Sta.Run(() =>
        {
            try { if (Explorer() is { } app) { Call(app, "ShellExecute", file, args, "", verb, 1); return true; } }
            catch (Exception e) { Log.Write($"start {file}: {(e.InnerException ?? e).Message}"); }
            try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, Verb = verb })?.Dispose(); }
            catch (Exception e) { Log.Write($"start {file}: {e.Message}"); }
            return false;
        });
    }

    /// <summary>Windows' "How do you want to open this file?".</summary>
    public static void OpenWith(string path) => Start(path, "", "openas");

    /// <summary>
    /// Windows' whole right-click menu at this point of the screen, with what other programs put in it. In a process of
    /// its own (see <see cref="WindowsMenu"/>): those programs' parts run there, and it ends with the menu.
    /// </summary>
    /// <param name="space">The menu of the empty space in this folder, rather than the folder's own.</param>
    public static void MoreOptions(string path, bool space)
    {
        if (Environment.ProcessPath is not { } exe) return;
        Win32.GetCursorPos(out var at);
        Start(exe, $"{WindowsMenu.Argument} {at.X} {at.Y} {(space ? 1 : 0)} \"{path}{(path.EndsWith('\\') ? "\\" : "")}\"", "open");
    }

    // ---------- the clipboard ----------

    /// <summary>There are files to paste.</summary>
    public static bool CanPaste => IsClipboardFormatAvailable(15 /* CF_HDROP */) || IsClipboardFormatAvailable(RegisterClipboardFormatW("FileGroupDescriptorW"));

    /// <summary>Puts where a file is on the clipboard, in quotes as Explorer's "Copy as path" does.</summary>
    public static void CopyPath(string path)
    {
        string text = $"\"{path}\"\0";
        if (!Win32.OpenClipboard(0)) return;
        try
        {
            EmptyClipboard();
            nint memory = GlobalAlloc(0x2 /* movable */, (nuint)(text.Length * 2));
            if (memory == 0 || Win32.GlobalLock(memory) is not (var at and not 0)) return;
            Marshal.Copy(text.ToCharArray(), 0, at, text.Length);
            Win32.GlobalUnlock(memory);
            SetClipboardData(13 /* CF_UNICODETEXT */, memory);   // the clipboard's own from here
        }
        finally { Win32.CloseClipboard(); }
    }

    /// <summary>The files on the clipboard, and whether they were cut (so pasting moves them).</summary>
    public static (List<string> Paths, bool Cut) OnClipboard()
    {
        var paths = new List<string>();
        if (!Win32.OpenClipboard(0)) return (paths, false);
        try
        {
            if (Win32.GetClipboardData(15) is var drop and not 0)
                for (uint i = 0, n = DragQueryFileW(drop, 0xFFFFFFFF, null, 0); i < n; i++)
                {
                    var name = new char[DragQueryFileW(drop, i, null, 0) + 1];
                    if (DragQueryFileW(drop, i, name, (uint)name.Length) is > 0 and var length) paths.Add(new string(name, 0, (int)length));
                }
            bool cut = false;
            if (Win32.GetClipboardData(RegisterClipboardFormatW("Preferred DropEffect")) is var effect and not 0 && Win32.GlobalLock(effect) is var at and not 0)
            {
                cut = (Marshal.ReadInt32(at) & 2) != 0;
                Win32.GlobalUnlock(effect);
            }
            return (paths, cut);
        }
        finally { Win32.CloseClipboard(); }
    }

    // ---------- names ----------

    /// <summary>A name as Windows takes it: none of the characters it doesn't allow, no spaces round it, no dots after it.</summary>
    public static string Clean(string name) => string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.', ' ');

    /// <summary>
    /// Another name for a file or folder, in the background, with Windows' own questions (the name is taken, the file is
    /// open, administrator rights needed); then <paramref name="done"/> (on another thread), with its new path or null.
    /// </summary>
    public static void Rename(string path, string name, bool isFolder, Action<string?> done)
    {
        string plain = path.TrimEnd('\\'), next = Path.Combine(Path.GetDirectoryName(plain) ?? "", name);
        Sta.Run(() =>
        {
            // As in Explorer: another extension is asked about first.
            if (!isFolder && !Path.GetExtension(plain).Equals(Path.GetExtension(next), StringComparison.OrdinalIgnoreCase)
                && MessageBoxW(0, Strings.ExtensionChanges, Strings.RenameFolder, 0x4 | 0x30 | 0x10000 | 0x40000 /* yes or no, a warning, in front */) != 6) return null;
            return Renamed(plain, name) ? next : null;
        }).ContinueWith(t =>
        {
            if (t.Exception is { } e) Log.Write($"rename {path}: {e.InnerException?.Message}");
            done(t.IsCompletedSuccessfully ? t.Result : null);
        });
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(nint sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(nint dialog);
        void SetProperties(nint properties);
        void SetOwnerWindow(nint hwnd);
        void ApplyPropertiesToItem(nint item);
        void ApplyPropertiesToItems(nint items);
        void RenameItem(nint item, [MarshalAs(UnmanagedType.LPWStr)] string name, nint sink);
        void RenameItems(nint items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void MoveItem(nint item, nint folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, nint sink);
        void MoveItems(nint items, nint folder);
        void CopyItem(nint item, nint folder, [MarshalAs(UnmanagedType.LPWStr)] string? name, nint sink);
        void CopyItems(nint items, nint folder);
        void DeleteItem(nint item, nint sink);
        void DeleteItems(nint items);
        void NewItem(nint folder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, nint sink);
        [PreserveSig] int PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, nint bindContext, ref Guid riid, out nint item);

    static bool Renamed(string path, string name)
    {
        var iid = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");   // IShellItem
        SHCreateItemFromParsingName(path, 0, ref iid, out nint item);
        var work = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
        try
        {
            work.SetOperationFlags(0x40 /* can be undone */);
            work.RenameItem(item, name, 0);
            int hr = work.PerformOperations();
            work.GetAnyOperationsAborted(out bool stopped);
            if (hr < 0) Log.Write($"rename {path}: 0x{hr:X8}");
            string next = Path.Combine(Path.GetDirectoryName(path) ?? "", name);
            // Said no to one of Windows' questions: it keeps the name it had. (The same name in other letters, A for a, is both.)
            return hr >= 0 && !stopped && (File.Exists(next) || Directory.Exists(next));
        }
        finally
        {
            Marshal.Release(item);
            Marshal.ReleaseComObject(work);
        }
    }

    /// <summary>A new folder or empty text file in this one, named as Windows does ("New folder (2)" when there is one); null when it can't be made.</summary>
    public static string? New(string folder, bool isFolder)
    {
        string name = isFolder ? Strings.NewFolderHere : Strings.NewTextName, ext = isFolder ? "" : ".txt";
        try
        {
            string path = Path.Combine(folder, name + ext);
            for (int n = 2; File.Exists(path) || Directory.Exists(path); n++) path = Path.Combine(folder, $"{name} ({n}){ext}");
            if (isFolder) Directory.CreateDirectory(path);
            else File.Create(path).Dispose();
            return path;
        }
        catch (Exception e) { Log.Write($"new in {folder}: {e.Message}"); return null; }
    }
}
