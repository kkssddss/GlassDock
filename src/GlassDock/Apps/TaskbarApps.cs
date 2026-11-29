using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;

namespace GlassDock.Apps;

/// <summary>An app as the Dock shows it: pinned to the taskbar, running, or both.</summary>
public sealed class DockApp(string path, string name, bool pinned)
{
    /// <summary>Executable path (pinned shortcuts are resolved to their target).</summary>
    public string Path { get; } = path;
    public string Name { get; set; } = name;
    public bool Pinned { get; } = pinned;
    /// <summary>The pinned .lnk, if any (used to launch exactly what the taskbar launches).</summary>
    public string? Shortcut { get; init; }
    public bool Running => Windows.Count > 0;
    public bool Active { get; set; }
    public List<nint> Windows { get; } = new();
    public DateTime Started { get; set; } = DateTime.MaxValue;
}

/// <summary>
/// Reads what the Windows taskbar shows: pinned items in taskbar order, then
/// running apps that are not pinned, in the order they were started.
/// </summary>
public static class TaskbarApps
{
    static string PinnedFolder => Environment.ExpandEnvironmentVariables(
        @"%APPDATA%\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

    public static List<DockApp> Read()
    {
        var apps = ReadPinned();
        var byPath = apps.ToDictionary(a => a.Path, StringComparer.OrdinalIgnoreCase);
        nint foreground = GetForegroundWindow();

        var windows = TaskbarWindows();
        foreach (var (hwnd, exe, pid) in windows)
        {
            if (!byPath.TryGetValue(exe, out var app))
            {
                app = new DockApp(exe, DisplayName(exe), pinned: false);
                byPath[exe] = app;
                apps.Add(app);
            }
            app.Windows.Add(hwnd);
            if (hwnd == foreground && !GlassDock.Native.Win32.IsIconic(hwnd))   // a window just minimized can still be called the one in front
                app.Active = true;
            var started = StartTime(pid);
            if (started < app.Started) app.Started = started;
        }

        // Processes with no window left are forgotten (their ids get reused).
        var seen = windows.Select(w => w.pid).ToHashSet();
        lock (processes)
            foreach (var gone in processes.Keys.Where(p => !seen.Contains(p)).ToList()) processes.Remove(gone);

        // Pinned first (taskbar order), then running-only apps by start time, like the taskbar.
        return apps.Where(a => a.Pinned)
            .Concat(apps.Where(a => !a.Pinned).OrderBy(a => a.Started))
            .ToList();
    }

    // The pinned apps as last read, and what they were read from: resolving every shortcut each
    // second was most of what reading the apps cost, and pins change rarely.
    static (DateTime folder, int blob, List<(string target, string name, string lnk)> pins)? pinned;
    static readonly Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<uint, (string? exe, DateTime started)> processes = [];

    static List<DockApp> ReadPinned()
    {
        if (!Directory.Exists(PinnedFolder))
            return [];
        var folderTime = Directory.GetLastWriteTimeUtc(PinnedFolder);
        byte[] favorites = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband")
            ?.GetValue("Favorites") as byte[] ?? [];
        int blobHash = favorites.Length == 0 ? 0 : HashCode.Combine(favorites.Length, BitConverter.ToInt32(System.Security.Cryptography.SHA1.HashData(favorites)));
        if (pinned is not { } cached || cached.folder != folderTime || cached.blob != blobHash)
        {
            pinned = cached = (folderTime, blobHash, [.. ReadPinnedNow(favorites).Select(a => (a.Path, a.Name, a.Shortcut!))]);
        }
        return [.. cached.pins.Select(p => new DockApp(p.target, p.name, pinned: true) { Shortcut = p.lnk })];
    }

    static List<DockApp> ReadPinnedNow(byte[] blob)
    {
        var result = new List<DockApp>();

        // Explorer keeps the pin order in a binary blob that contains each shortcut's
        // file name; ordering by where each name appears reproduces the taskbar order.
        var entries = new List<(int order, DockApp app)>();
        foreach (var lnk in Directory.GetFiles(PinnedFolder, "*.lnk"))
        {
            string target = ResolveShortcut(lnk) ?? lnk;
            if (target.Length == 0)
                continue;
            int order = IndexOf(blob, Encoding.Unicode.GetBytes(System.IO.Path.GetFileName(lnk)));
            entries.Add((order < 0 ? int.MaxValue : order,
                new DockApp(target, System.IO.Path.GetFileNameWithoutExtension(lnk), pinned: true) { Shortcut = lnk }));
        }
        result.AddRange(entries.OrderBy(e => e.order).Select(e => e.app));
        return result;
    }

    static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= haystack.Length; i++)
        {
            int j = 0;
            while (j < needle.Length && char.ToLowerInvariant((char)haystack[i + j]) == char.ToLowerInvariant((char)needle[j])) j++;
            if (j == needle.Length) return i;
        }
        return -1;
    }

    static string DisplayName(string exe)
    {
        lock (names)
        {
            if (names.TryGetValue(exe, out var known)) return known;
            return names[exe] = ReadDisplayName(exe);
        }
    }

    static string ReadDisplayName(string exe)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exe);
            if (!string.IsNullOrWhiteSpace(info.FileDescription))
                return info.FileDescription.Trim();
        }
        catch (Exception) { }
        return System.IO.Path.GetFileNameWithoutExtension(exe);
    }

    // ---- windows that get a taskbar button ----

    static readonly HashSet<string> ShellClasses = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    static List<(nint hwnd, string exe, uint pid)> TaskbarWindows()
    {
        var list = new List<(nint, string, uint)>();
        uint self = (uint)Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != 0)
                return true;
            long ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
            if ((ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_APPWINDOW) == 0)
                return true;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0)
                return true;
            if (GetWindowTextLengthW(hwnd) == 0)
                return true;
            var cls = new StringBuilder(64);
            GetClassNameW(hwnd, cls, cls.Capacity);
            if (ShellClasses.Contains(cls.ToString()))
                return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == self)
                return true;
            string? exe = Known(pid).exe;
            if (exe is not null)
                list.Add((hwnd, exe, pid));
            return true;
        }, 0);
        return list;
    }

    /// <summary>A process's program and start time, looked up once per process (both are fixed for its life).</summary>
    static (string? exe, DateTime started) Known(uint pid)
    {
        lock (processes)
        {
            if (processes.TryGetValue(pid, out var known)) return known;
            if (processes.Count > 512) processes.Clear();   // ids get reused after a while: start over now and then
            DateTime started = DateTime.MaxValue;
            try { started = Process.GetProcessById((int)pid).StartTime; } catch (Exception) { /* exited or protected */ }
            return processes[pid] = (ProcessPath(pid), started);
        }
    }

    static DateTime StartTime(uint pid) => Known(pid).started;

    static string? ProcessPath(uint pid)
    {
        nint h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == 0) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    // ---- .lnk resolution ----

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, nint findData, uint flags);
    }

    static string? ResolveShortcut(string lnk)
    {
        object? link = null;
        try
        {
            link = new ShellLink();
            ((IPersistFile)link).Load(lnk, 0);
            var sb = new StringBuilder(1024);
            ((IShellLinkW)link).GetPath(sb, sb.Capacity, 0, 0);
            return sb.Length > 0 ? sb.ToString() : null;
        }
        catch (Exception) { return null; }
        finally { if (link is not null) Marshal.ReleaseComObject(link); }
    }

    // ---- interop ----

    const int GW_OWNER = 4, GWL_EXSTYLE = -20, DWMWA_CLOAKED = 14;
    const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    delegate bool EnumWindowsProc(nint hwnd, nint lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc proc, nint lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd, int cmd);
    [DllImport("user32.dll")] static extern long GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32.dll")] static extern int GetWindowTextLengthW(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd, int attr, out int value, int size);
    [DllImport("kernel32.dll")] static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(nint process, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
}
