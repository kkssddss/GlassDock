using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GlassDock.Apps;

/// <summary>A program with an icon in the notification area ("tray"); <see cref="Icon"/> is Windows' PNG snapshot of it.</summary>
public sealed record TrayApp(string Path, string Name, byte[]? Icon, HashSet<uint> Pids);

/// <summary>
/// The programs in the notification area right now. Windows 11 keeps every tray icon it
/// has seen under HKCU\Control Panel\NotifyIconSettings (the program, its first tooltip
/// and a PNG snapshot of the icon); the ones whose program is running are in the tray now.
/// Their icons are pressed through <see cref="TrayHost"/>, as the taskbar presses them, so a
/// click and a right-click (the program's own menu) do what they do on the taskbar.
/// </summary>
public static class TrayApps
{
    const string Key = @"Control Panel\NotifyIconSettings";
    // Windows' own icons (volume, network, security) are in Control Center or have nothing to open.
    static readonly string[] Skip = ["explorer.exe", "MoNotificationUx.exe", "NVDisplay.Container.exe", "SecurityHealthSystray.exe"];

    public static List<TrayApp> Read()
    {
        var running = new Dictionary<string, HashSet<uint>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (ImagePath((uint)p.Id) is not string path) continue;
                if (!running.TryGetValue(path, out var set)) running[path] = set = [];
                set.Add((uint)p.Id);
            }
        }

        var apps = new Dictionary<string, TrayApp>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(Key);
            if (root is null) return [];
            foreach (var id in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(id);
                if (k?.GetValue("ExecutablePath") is not string raw) continue;
                string path = Resolve(raw);
                if (Skip.Any(s => path.EndsWith("\\" + s, StringComparison.OrdinalIgnoreCase))) continue;
                if (!running.TryGetValue(path, out var pids)) continue;
                var icon = k.GetValue("IconSnapshot") as byte[];
                if (apps.TryGetValue(path, out var seen) && (seen.Icon?.Length ?? 0) >= (icon?.Length ?? 0)) continue;
                apps[path] = new TrayApp(path, NameOf(path, k.GetValue("InitialTooltip") as string), icon is { Length: > 0 } ? icon : null, pids);
            }
        }
        catch (Exception e) { Core.Log.Write("tray: " + e.Message); }
        return [.. apps.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// Brings its window forward; with none showing, clicks its tray icon (the program opens
    /// its window itself), or as a last resort starts it again, which shows tray programs' windows.
    /// </summary>
    public static void Open(TrayApp app, Native.Win32.RECT? anchor = null)
    {
        nint shown = WindowOps.MainWindow(app.Pids);
        if (shown != 0) { WindowOps.Focus(shown); return; }
        // Like clicking its tray icon. Older programs open on a double-click only: when nothing
        // of theirs appeared after the click, a double-click follows.
        var before = VisibleWindows(app.Pids);
        if (TrayHost.Press(app.Pids, right: false, anchor))
        {
            _ = Task.Delay(1200).ContinueWith(_ =>
            {
                if (!VisibleWindows(app.Pids).Except(before).Any()) TrayHost.DoubleClick(app.Pids);
            });
            return;
        }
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

    /// <summary>Right-click on its tray icon: the program's own menu. False when its icon isn't known.</summary>
    public static bool ShowMenu(TrayApp app, Native.Win32.RECT? anchor = null) => TrayHost.Press(app.Pids, right: true, anchor);

    /// <summary>The program's windows on screen now (a menu or a flyout counts too).</summary>
    static HashSet<nint> VisibleWindows(HashSet<uint> pids)
    {
        var set = new HashSet<nint>();
        Native.Win32.EnumWindows((h, _) =>
        {
            Native.Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pids.Contains(pid) && Native.Win32.IsWindowVisible(h)) set.Add(h);
            return true;
        }, 0);
        return set;
    }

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
}
