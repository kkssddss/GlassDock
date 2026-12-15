using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GlassDock.Apps;

/// <summary>A program with an icon in the notification area ("tray"); <see cref="Icon"/> is Windows' PNG snapshot of it.</summary>
public sealed record TrayApp(string Path, string Name, byte[]? Icon, HashSet<uint> Pids);

/// <summary>
/// The programs in the notification area right now, as the taskbar's tray shows them: those whose
/// icon is up (<see cref="TrayHost.LivePids"/>). A program closed or minimized to the tray is there,
/// one that took its icon away is not, whether or not it is open or kept in the Dock. Windows 11
/// keeps every tray icon it has seen under HKCU\Control Panel\NotifyIconSettings (the program, its
/// first tooltip and a PNG snapshot of the icon): that gives each its name and picture. Their icons
/// are pressed through <see cref="TrayHost"/>, as the taskbar presses them, so a click, a double-click
/// and a right-click (the program's own menu) do what they do on the taskbar.
/// </summary>
public static class TrayApps
{
    const string Key = @"Control Panel\NotifyIconSettings";
    // Windows' own icons (volume, network, security) are in Control Center or have nothing to open.
    static readonly string[] Skip = ["explorer.exe", "MoNotificationUx.exe", "NVDisplay.Container.exe", "SecurityHealthSystray.exe"];

    public static List<TrayApp> Read()
    {
        var running = new Dictionary<string, HashSet<uint>>(StringComparer.OrdinalIgnoreCase);
        var pathOf = new Dictionary<uint, string>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (ImagePath((uint)p.Id) is not string path) continue;
                if (!running.TryGetValue(path, out var set)) running[path] = set = [];
                set.Add((uint)p.Id);
                pathOf[(uint)p.Id] = path;
            }
        }
        // The programs with an icon up now. Without the go-between (tests), every running program Windows has
        // seen an icon of, as before: it can't tell which of them took theirs away.
        var live = TrayHost.LivePids()?.Select(pathOf.GetValueOrDefault).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Skipped(string path) => Skip.Any(s => path.EndsWith("\\" + s, StringComparison.OrdinalIgnoreCase));

        var apps = new Dictionary<string, TrayApp>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(Key);
            if (root is not null)
                foreach (var id in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(id);
                    if (k?.GetValue("ExecutablePath") is not string raw) continue;
                    string path = Resolve(raw);
                    if (Skipped(path) || !running.TryGetValue(path, out var pids) || live?.Contains(path) == false) continue;
                    var icon = k.GetValue("IconSnapshot") as byte[];
                    if (apps.TryGetValue(path, out var seen) && (seen.Icon?.Length ?? 0) >= (icon?.Length ?? 0)) continue;
                    apps[path] = new TrayApp(path, NameOf(path, k.GetValue("InitialTooltip") as string), icon is { Length: > 0 } ? icon : null, pids);
                }
        }
        catch (Exception e) { Core.Log.Write("tray: " + e.Message); }
        // An icon up that Windows hasn't written down yet (a program new to this PC): its file's own icon and name.
        foreach (var path in live ?? [])
            if (!apps.ContainsKey(path) && !Skipped(path) && running.TryGetValue(path, out var pids))
                apps[path] = new TrayApp(path, NameOf(path, null), null, pids);
        return [.. apps.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// A click on its tray icon, given as the taskbar gives it: the program hears the click and does what it
    /// does with one (opens its window, hides it again, shows a menu). Only when GlassDock doesn't know its
    /// icon: its window brought forward, a click guessed for Qt's tray, its hidden window (Store apps), or
    /// started again, which shows tray programs' windows.
    /// </summary>
    public static void Open(TrayApp app, Native.Win32.RECT? anchor = null)
    {
        if (TrayHost.Press(app.Pids, right: false, anchor)) return;
        nint shown = WindowOps.MainWindow(app.Pids);
        if (shown != 0) { WindowOps.Focus(shown); return; }
        if (WindowOps.ClickTrayIcon(app.Pids)) return;
        // Store apps can't be started from their exe; their hidden window can be shown (they cope).
        if (app.Path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
        {
            nint hidden = WindowOps.MainWindow(app.Pids, visible: false);
            if (hidden != 0) { ShowWindow(hidden, 5 /* SW_SHOW */); WindowOps.Focus(hidden); }
            return;
        }
        AppLauncher.Open(app.Path, workingDir: System.IO.Path.GetDirectoryName(app.Path));
    }

    /// <summary>
    /// Quits the program the way an installer closes one (Restart Manager): told the session is ending for it,
    /// it saves and exits; one that doesn't within Windows' wait is ended. Closing its window wouldn't do:
    /// tray programs hide in the tray when their window closes. In the background (it can take seconds).
    /// </summary>
    public static void Quit(TrayApp app) => Task.Run(() =>
    {
        var list = new List<RM_UNIQUE_PROCESS>();
        foreach (uint pid in app.Pids)
        {
            nint h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == 0) continue;
            try { if (GetProcessTimes(h, out long created, out _, out _, out _)) list.Add(new RM_UNIQUE_PROCESS { Pid = pid, Started = created }); }
            finally { CloseHandle(h); }
        }
        if (list.Count == 0) { Core.Log.Write($"quit {app.Name}: no process left"); return; }
        var key = new System.Text.StringBuilder(33);
        int e = RmStartSession(out uint session, 0, key);
        if (e != 0) { Core.Log.Write($"quit {app.Name}: no session ({e})"); return; }
        try
        {
            var procs = list.ToArray();
            e = RmRegisterResources(session, 0, null, (uint)procs.Length, procs, 0, null);
            if (e == 0) e = RmShutdown(session, 1 /* RmForceShutdown */, 0);
            Core.Log.Write($"quit {app.Name}: {(e == 0 ? "done" : "failed " + e)} ({procs.Length} processes)");
        }
        finally { RmEndSession(session); }
    });

    [StructLayout(LayoutKind.Sequential, Pack = 4)]   // 12 bytes: FILETIME is two 4-byte halves
    struct RM_UNIQUE_PROCESS
    {
        public uint Pid;
        public long Started;   // FILETIME
    }

    /// <summary>Right-click on its tray icon: the program's own menu. False when its icon isn't known.</summary>
    public static bool ShowMenu(TrayApp app, Native.Win32.RECT? anchor = null) => TrayHost.Press(app.Pids, right: true, anchor);

    /// <summary>A double-click on its tray icon, as the taskbar passes one on (what opens older programs' windows).</summary>
    public static bool DoubleClick(TrayApp app) => TrayHost.DoubleClick(app.Pids);

    static string NameOf(string path, string? tooltip)
    {
        if (tooltip is { Length: > 0 and <= 32 }) return tooltip.Split('\n')[0].Trim();
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (info.FileDescription is { Length: > 0 and <= 40 } d) return d.Trim();
            if (info.ProductName is { Length: > 0 and <= 40 } p) return p.Trim();
        }
        catch (Exception) { }
        return System.IO.Path.GetFileNameWithoutExtension(path);
    }

    /// <summary>"{known folder id}\rest" → a full path (how Windows writes Program Files and System32 there).</summary>
    static string Resolve(string raw)
    {
        if (!raw.StartsWith('{')) return raw;
        int end = raw.IndexOf('}');
        if (end < 0 || !Guid.TryParse(raw[..(end + 1)], out var folder)) return raw;
        if (SHGetKnownFolderPath(ref folder, 0, 0, out nint p) != 0) return raw;
        try { return Marshal.PtrToStringUni(p) + raw[(end + 1)..]; }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    static string? ImagePath(uint pid)
    {
        nint h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == 0) return null;
        try
        {
            var buffer = new char[1024];
            int size = buffer.Length;
            return QueryFullProcessImageNameW(h, 0, buffer, ref size) ? new string(buffer, 0, size) : null;
        }
        finally { CloseHandle(h); }
    }

    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, nint token, out nint path);
    [DllImport("kernel32.dll")] static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(nint h, int flags, [Out] char[] name, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint h, int cmd);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(nint h, out long created, out long exited, out long kernel, out long user);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint session, int flags, System.Text.StringBuilder key);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint session, uint files, string[]? fileNames, uint apps, RM_UNIQUE_PROCESS[] processes, uint services, string[]? serviceNames);
    [DllImport("rstrtmgr.dll")] static extern int RmShutdown(uint session, uint flags, nint progress);
    [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint session);
}
