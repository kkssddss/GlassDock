using System.Diagnostics;
using GlassDock.Core;
using GlassDock.Native;

namespace GlassDock.Apps;

/// <summary>Opening things and switching between apps, the way a Dock click should behave.</summary>
public static class AppLauncher
{
    /// <summary>Opens anything a double-click would: exe, lnk, folder, URL, ms-settings:, shell:AppsFolder\... .</summary>
    public static bool Open(string path, string? args = null, string? workingDir = null, bool admin = false)
    {
        try
        {
            string target = PackagePaths.Current(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));   // a Store app saved before its last update
            if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || target.StartsWith("::"))
            {
                args = target;
                target = "explorer.exe";
            }
            var psi = new ProcessStartInfo { FileName = target, Arguments = args ?? "", UseShellExecute = true };
            if (!string.IsNullOrEmpty(workingDir)) psi.WorkingDirectory = workingDir;
            else if (File.Exists(target)) psi.WorkingDirectory = Path.GetDirectoryName(target) ?? "";
            if (admin) psi.Verb = "runas";
            Process.Start(psi)?.Dispose();
            return true;
        }
        catch (Exception e)
        {
            Log.Write($"open {path}: {e.Message}");
            return false;
        }
    }

    /// <summary>Dock click on a taskbar app: launch it, bring it forward, or minimize it if it is already in front.</summary>
    public static void Activate(DockApp app)
    {
        var windows = app.Windows.Where(Win32.IsWindow).ToList();
        if (windows.Count == 0)
        {
            // No window on the taskbar, not running or closed to the tray: what the taskbar does, it starts what's
            // pinned (12-09, "the same logic as Windows'": this used to click its tray icon instead). A program that
            // runs once brings its window back for a second start. "Show window" on the right-click menu still
            // brings it up from its tray icon.
            Open(app.Shortcut ?? app.Path);
            return;
        }
        nint fg = Win32.GetForegroundWindow();
        // In front: minimize it. (Not when that window is minimized already: Windows can go on calling a window
        // it just minimized the one in front, and the click would only minimize it again.)
        if (windows.Contains(fg) && !Win32.IsIconic(fg))
        {
            foreach (var w in windows) WindowOps.Minimize(w);
            return;
        }
        // Restore every window of the app, then focus the most recently used (first in z-order).
        foreach (var w in windows.Skip(1)) if (Win32.IsIconic(w)) Win32.ShowWindow(w, Win32.SW_SHOWNOACTIVATE);
        WindowOps.Focus(windows[0]);
    }

    public static void CloseWindows(DockApp app)
    {
        foreach (var w in app.Windows) WindowOps.Close(w);
    }

    /// <summary>Opens File Explorer with the file selected.</summary>
    public static void ShowInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) { Log.Write($"show in explorer {path}: {e.Message}"); }
    }

    /// <summary>A real file behind a path (environment variables expanded), or null.</summary>
    public static string? FileOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string p = PackagePaths.Current(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));   // a Store app saved before its last update
        return Path.IsPathRooted(p) && File.Exists(p) ? p : null;
    }

    /// <summary>Opens the Start menu, as the Start button on the taskbar does.</summary>
    public static void OpenStart()
    {
        nint tray = TrayHost.ExplorerTray();
        if (tray == 0 || !Win32.PostMessageW(tray, Win32.WM_SYSCOMMAND, Win32.SC_TASKLIST, 0))
            Win32.TapKey(0x5B);   // Windows key
    }

    public static void OpenTaskView() => Open("shell:::{3080F90E-D7AD-11D9-BD98-0000947B0257}");
}
