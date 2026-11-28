using GlassDock.Core;
using GlassDock.Native;

namespace GlassDock.Shell;

/// <summary>
/// The Windows desktop itself: where its icons live (SHELLDLL_DefView, inside Progman
/// or a WorkerW), keeping a window of ours just above it (under every other window,
/// like the icons), and hiding the icons while GlassDock runs. Hidden icons always come
/// back: on exit directly, and after a crash through TaskbarHider's guard process.
/// </summary>
public static class DesktopLayer
{
    const int GW_HWNDNEXT = 2, GW_HWNDPREV = 3;
    static bool hidden;
    static string StateFile => Path.Combine(ConfigStore.Dir, "desktop-icons-hidden.txt");

    /// <summary>The top-level window that holds the desktop's icons (Progman, or a WorkerW).</summary>
    public static nint Host()
    {
        nint progman = Win32.FindWindowW("Progman", null);
        if (progman != 0)
        {
            if (Win32.FindWindowExW(progman, 0, "SHELLDLL_DefView", null) != 0) return progman;
            // Newer Windows 11: the icons sit in a WorkerW inside Progman.
            nint inner = 0;
            while ((inner = Win32.FindWindowExW(progman, inner, "WorkerW", null)) != 0)
                if (Win32.FindWindowExW(inner, 0, "SHELLDLL_DefView", null) != 0) return progman;
        }
        nint worker = 0;
        while ((worker = Win32.FindWindowExW(0, worker, "WorkerW", null)) != 0)
            if (Win32.FindWindowExW(worker, 0, "SHELLDLL_DefView", null) != 0) return worker;
        return progman;
    }

    /// <summary>
    /// The window the wallpaper is drawn in (Wallpaper Engine's included), for a live picture
    /// of the bare desktop: Progman on newer Windows 11 (the wallpaper is inside it), else the
    /// WorkerW behind the one with the icons.
    /// </summary>
    public static nint WallpaperWindow()
    {
        nint progman = Win32.FindWindowW("Progman", null);
        if (progman != 0 && Win32.FindWindowExW(progman, 0, "WorkerW", null) != 0) return progman;
        nint worker = 0;
        while ((worker = Win32.FindWindowExW(0, worker, "WorkerW", null)) != 0)
            if (Win32.FindWindowExW(worker, 0, "SHELLDLL_DefView", null) != 0)
                return Win32.FindWindowExW(0, worker, "WorkerW", null) is var behind and not 0 ? behind : progman;
        return progman;
    }

    static nint DefView()
    {
        nint progman = Win32.FindWindowW("Progman", null);
        nint view = progman == 0 ? 0 : Win32.FindWindowExW(progman, 0, "SHELLDLL_DefView", null);
        if (view != 0) return view;
        foreach (nint parent in new[] { progman, 0 })
        {
            nint worker = 0;
            while ((worker = Win32.FindWindowExW(parent, worker, "WorkerW", null)) != 0)
                if ((view = Win32.FindWindowExW(worker, 0, "SHELLDLL_DefView", null)) != 0) return view;
        }
        return 0;
    }

    static nint IconList() => DefView() is var view and not 0 ? Win32.FindWindowExW(view, 0, "SysListView32", null) : 0;

    /// <summary>
    /// What to pass as "insert after" so <paramref name="self"/> sits right above the desktop:
    /// the window just above the desktop (ours goes under it), or 0 when it's already there.
    /// </summary>
    public static nint InsertAfter(nint self)
    {
        nint host = Host();
        if (host == 0) return 0;
        nint above = Win32.GetWindow(host, GW_HWNDPREV);
        return above == self ? 0 : above;   // 0: already right above the desktop (or nothing above it)
    }

    /// <summary>True while <paramref name="self"/> is still right above the desktop (nothing slipped in between).</summary>
    public static bool InPlace(nint self) => Win32.GetWindow(self, GW_HWNDNEXT) == Host();

    /// <summary>Hides Windows' own desktop icons (GlassDock's desktop folders show the files instead).</summary>
    public static void HideIcons()
    {
        try
        {
            nint list = IconList();
            if (list == 0) return;
            if (!hidden)
            {
                // Remember whether they were showing: icons Windows itself hides ("Show desktop icons" off) stay hidden.
                if (!Win32.IsWindowVisible(list)) return;
                Directory.CreateDirectory(ConfigStore.Dir);
                File.WriteAllText(StateFile, "1");
                hidden = true;
                TaskbarHider.StartGuard();   // brings them back if GlassDock crashes
            }
            if (Win32.IsWindowVisible(list)) Win32.ShowWindow(list, Win32.SW_HIDE);
        }
        catch (Exception e) { Log.Write("desktop icons hide: " + e.Message); }
    }

    /// <summary>Explorer can show them again (a refresh, Explorer restarting): call every few hundred ms.</summary>
    public static void Enforce()
    {
        if (hidden) HideIcons();
    }

    /// <summary>We hid the icons and haven't shown them again (read by the guard process).</summary>
    public static bool NeedsRestore => File.Exists(StateFile);

    /// <summary>Shows the icons again if we hid them (also from the guard process after a crash).</summary>
    public static void RestoreIcons()
    {
        try
        {
            if (!hidden && !File.Exists(StateFile)) return;
            nint list = IconList();
            if (list != 0) Win32.ShowWindow(list, Win32.SW_SHOWNA);
            File.Delete(StateFile);
        }
        catch (Exception e) { Log.Write("desktop icons restore: " + e.Message); }
        hidden = false;
    }
}
