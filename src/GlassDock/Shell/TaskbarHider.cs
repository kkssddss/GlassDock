using System.Diagnostics;
using GlassDock.Core;
using GlassDock.Native;

namespace GlassDock.Shell;

/// <summary>
/// Hides the Windows taskbar while GlassDock runs (so no taskbar tool is needed for a
/// clean desktop) and always gives it back:
/// on normal exit directly, and after a crash or "End task" through a tiny guard
/// process (the same exe in --guard mode) that waits for us to exit.
///
/// How: switch the taskbar to auto-hide (so it stops reserving space), hide its
/// windows (so it does not pop up at the screen edge), and, on Windows builds that
/// ignore the auto-hide request, hand the taskbar's strip back to the work area.
/// </summary>
public static unsafe class TaskbarHider
{
    public const string MutexName = @"Local\GlassDock.Shell";
    static bool active, reclaimed, guardStarted;
    /// <summary>The taskbar is hidden by GlassDock right now.</summary>
    public static bool Active => active;
    static string StateFile => Path.Combine(ConfigStore.Dir, "taskbar-original-autohide.txt");

    static List<nint> TrayWindows()
    {
        var list = new List<nint>();
        nint main = Apps.TrayHost.ExplorerTray();
        if (main != 0) list.Add(main);
        nint h = 0;
        while ((h = Win32.FindWindowExW(0, h, "Shell_SecondaryTrayWnd", null)) != 0) list.Add(h);
        return list;
    }

    static bool GetAutoHide()
    {
        var d = new Win32.APPBARDATA { Size = sizeof(Win32.APPBARDATA) };
        return ((uint)Win32.SHAppBarMessage(Win32.ABM_GETSTATE, &d) & Win32.ABS_AUTOHIDE) != 0;
    }

    static void SetAutoHide(bool on)
    {
        var d = new Win32.APPBARDATA { Size = sizeof(Win32.APPBARDATA), Hwnd = Apps.TrayHost.ExplorerTray(), LParam = on ? (nint)Win32.ABS_AUTOHIDE : 0 };
        Win32.SHAppBarMessage(Win32.ABM_SETSTATE, &d);
    }

    public static void Hide()
    {
        try
        {
            if (!active)
            {
                Directory.CreateDirectory(ConfigStore.Dir);
                if (!File.Exists(StateFile)) File.WriteAllText(StateFile, GetAutoHide() ? "1" : "0");
                if (!GetAutoHide()) SetAutoHide(true);
                active = true;
                StartGuard();
            }
            Enforce();
        }
        catch (Exception e) { Log.Write("taskbar hide: " + e.Message); }
    }

    /// <summary>Explorer sometimes shows the taskbar again (Win key, Explorer restart); call this every few hundred ms.</summary>
    public static void Enforce()
    {
        if (!active) return;
        foreach (var h in TrayWindows())
            if (Win32.IsWindowVisible(h)) Win32.ShowWindow(h, Win32.SW_HIDE);
        ReclaimWorkArea();
    }

    /// <summary>
    /// Some Windows 11 builds ignore the auto-hide request, leaving an empty strip
    /// where the taskbar was. Give that strip back to the work area, touching only
    /// the taskbar's edge. No SPIF_SENDCHANGE: Explorer would immediately take it back.
    /// </summary>
    static void ReclaimWorkArea()
    {
        if (!TrayEdge(out var tb, out var mi)) return;
        Win32.RECT m = mi.Monitor, wa = mi.Work;
        bool vertical = tb.Height > tb.Width;
        if (vertical)
        {
            if (tb.Left <= m.Left) { if (wa.Left == m.Left || wa.Left != tb.Right) return; wa.Left = m.Left; }
            else { if (wa.Right == m.Right || wa.Right != tb.Left) return; wa.Right = m.Right; }
        }
        else
        {
            if (tb.Top <= m.Top) { if (wa.Top == m.Top || wa.Top != tb.Bottom) return; wa.Top = m.Top; }
            else { if (wa.Bottom == m.Bottom || wa.Bottom != tb.Top) return; wa.Bottom = m.Bottom; }
        }
        Win32.SystemParametersInfo(Win32.SPI_SETWORKAREA, 0, &wa, 0);
        reclaimed = true;
    }

    static void GiveBackWorkArea()
    {
        if (!reclaimed) return;
        reclaimed = false;
        if (!TrayEdge(out var tb, out var mi)) return;
        Win32.RECT m = mi.Monitor, wa = mi.Work;
        bool vertical = tb.Height > tb.Width;
        if (vertical) { if (tb.Left <= m.Left) wa.Left = Math.Max(wa.Left, tb.Right); else wa.Right = Math.Min(wa.Right, tb.Left); }
        else { if (tb.Top <= m.Top) wa.Top = Math.Max(wa.Top, tb.Bottom); else wa.Bottom = Math.Min(wa.Bottom, tb.Top); }
        Win32.SystemParametersInfo(Win32.SPI_SETWORKAREA, 0, &wa, Win32.SPIF_SENDCHANGE);
    }

    static bool TrayEdge(out Win32.RECT tb, out Win32.MONITORINFO mi)
    {
        tb = default;
        mi = new Win32.MONITORINFO { Size = sizeof(Win32.MONITORINFO) };
        nint tray = Apps.TrayHost.ExplorerTray();
        if (tray == 0) return false;
        Win32.GetWindowRect(tray, out tb);
        nint monitor = Win32.MonitorFromWindow(tray, Win32.MONITOR_DEFAULTTOPRIMARY);
        fixed (Win32.MONITORINFO* p = &mi) return Win32.GetMonitorInfoW(monitor, p);
    }

    public static void Restore()
    {
        try
        {
            foreach (var h in TrayWindows()) Win32.ShowWindow(h, Win32.SW_SHOWNA);
            GiveBackWorkArea();
            if (File.Exists(StateFile))
            {
                SetAutoHide(File.ReadAllText(StateFile).Trim() == "1");
                File.Delete(StateFile);
            }
        }
        catch (Exception e) { Log.Write("taskbar restore: " + e.Message); }
        active = false;
    }

    // ---- crash guard ----

    /// <summary>When running as "dotnet GlassDock.dll" (development), the dll has to be passed along too.</summary>
    static string SelfArgs => Path.GetFileNameWithoutExtension(Environment.ProcessPath)?.Equals("dotnet", StringComparison.OrdinalIgnoreCase) == true
        ? $"\"{typeof(TaskbarHider).Assembly.Location}\" " : "";

    /// <summary>Starts the guard process once (the taskbar and the desktop icons both rely on it).</summary>
    public static void StartGuard()
    {
        if (guardStarted) return;
        guardStarted = true;
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, SelfArgs + $"--guard-spawn {Environment.ProcessId}")
            { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        }
        catch (Exception e) { Log.Write("guard start: " + e.Message); }
    }

    /// <summary>
    /// The guard process: spawned twice removed (so "End process tree" does not
    /// take it down too), it waits for the shell to exit and restores the taskbar
    /// if the shell could not. Uses no CPU while waiting.
    /// </summary>
    public static int RunGuard(string mode, string pidText)
    {
        if (!uint.TryParse(pidText, out uint pid)) return 1;
        if (mode == "--guard-spawn")
        {
            try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, SelfArgs + $"--guard {pid}") { UseShellExecute = false, CreateNoWindow = true })?.Dispose(); }
            catch (Exception e) { Log.Write("guard spawn: " + e.Message); }
            return 0;
        }
        nint h = Win32.OpenProcess(Win32.SYNCHRONIZE, false, pid);
        if (h == 0) return 1;
        Win32.WaitForSingleObject(h, 0xFFFFFFFF);
        Win32.CloseHandle(h);
        Thread.Sleep(300);
        if (!File.Exists(StateFile) && !DesktopLayer.NeedsRestore) return 0;   // a normal exit already restored both
        try
        {
            using var m = new Mutex(false, MutexName);
            bool free;
            try { free = m.WaitOne(0); } catch (AbandonedMutexException) { free = true; }
            if (!free) return 0;   // a new GlassDock is already running and owns the taskbar
            try
            {
                if (File.Exists(StateFile))
                {
                    reclaimed = true;
                    Restore();
                    Log.Write("guard: GlassDock ended unexpectedly; taskbar restored");
                }
                if (DesktopLayer.NeedsRestore)
                {
                    DesktopLayer.RestoreIcons();
                    Log.Write("guard: GlassDock ended unexpectedly; desktop icons restored");
                }
            }
            finally { m.ReleaseMutex(); }
        }
        catch (Exception e) { Log.Write("guard: " + e.Message); }
        return 0;
    }
}
