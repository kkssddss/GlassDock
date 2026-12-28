using System.Diagnostics;
using GlassDock.Core;
using GlassDock.Native;
using GlassDock.Shell;

namespace GlassDock;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Helper modes first: none of them shows any UI.
        if (args.Length == 2 && args[0].StartsWith("--guard", StringComparison.Ordinal))
            return TaskbarHider.RunGuard(args[0], args[1]);
        if (args.Length > 0 && args[0] == WindowsMenu.Argument)
            return WindowsMenu.Run(args);
        if (args.Length == 3 && args[0] == "--render-test")
            return Diagnostics.RenderTest.Run(args[1], args[2]);
        if (args.Length >= 2 && args[0] == "--render-shell")
            return Diagnostics.ShellRenderTest.Run(args[1], args.Length > 2 ? args[2] : null, args.Length > 3 ? args[3] : null);
        if (args.Length == 2 && args[0] == "--perf-test")
            return Diagnostics.PerfTest.Run(args[1]);
        if (args.Length == 2 && args[0] == "--jumplist-test")
        {
            // every taskbar app's jump list, as its Dock menu would show it
            var lines = new List<string>();
            foreach (var app in Apps.TaskbarApps.Read())
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var jump = Apps.JumpLists.Read(app.Path, app.Shortcut, app.Windows);
                lines.Add($"{app.Name} ({app.Path}) {watch.Elapsed.TotalMilliseconds:0} ms: {jump?.AppId ?? "none"}   ids: {string.Join(" ; ", Apps.JumpLists.IdsOf(app.Path, app.Shortcut, app.Windows))}");
                foreach (var g in jump?.Groups ?? [])
                {
                    lines.Add($"  [{g.Kind}] {g.Title}");
                    lines.AddRange(g.Items.Select(i => $"    {i.Name} | {i.Path} | {i.Args} | link={i.IsLink}"));
                }
            }
            foreach (var exe in new[] { @"C:\Windows\explorer.exe" })
            {
                var jump = Apps.JumpLists.Read(exe, null, []);
                lines.Add($"[{exe}]: {jump?.AppId ?? "none"}");
                foreach (var g in jump?.Groups ?? []) lines.AddRange(g.Items.Select(i => $"    [{g.Kind}] {i.Name} | {i.Path}"));
            }
            File.WriteAllLines(args[1], lines);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--language-test")
        {
            // Only the question of the first start; what was answered goes in the file.
            File.WriteAllText(args[1], Shell.LanguagePrompt.Ask() ?? "not asked");
            return 0;
        }
        if (args.Length == 2 && args[0] == "--menu-test")
            return Diagnostics.MenuTest.Run(args[1]);
        if (args.Length == 2 && args[0] == "--battery-test")
        {
            var lines = new List<string> { SystemInfo.RazerBattery.Probe(), "read:" };
            lines.AddRange(SystemInfo.RazerBattery.Read().Select(d => $"  {d.Name}: {d.Percent}% charging {d.Charging}"));
            lines.AddRange(SystemInfo.Batteries.Bluetooth().Select(d => $"  bluetooth {d.Name}: {d.Percent?.ToString() ?? "no level"}"));
            File.WriteAllLines(args[1], lines);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--usage-test")
        {
            // 15 samples a second apart: what the CPU / GPU panel lists, what counts as too much, and what a sample costs.
            using var stats = new SystemInfo.SystemStats();
            var lines = new List<string> { $"cpu: {stats.CpuName} | gpu: {stats.GpuName}" };
            for (int i = 0; i < 15; i++)
            {
                Thread.Sleep(1000);
                var watch = Stopwatch.StartNew();
                stats.Sample();
                var p = stats.Programs;
                lines.Add($"{i + 1,2}: sample {watch.Elapsed.TotalMilliseconds:0.0} ms | cpu {stats.CpuPercent:0}% gpu {stats.GpuPercent:0}% {stats.GpuWatts:0} W"
                    + $" | top cpu: {string.Join(", ", p.TopCpu.Take(3).Select(x => $"{x.Name} {x.Cpu:0.0}"))}"
                    + $" | top gpu: {string.Join(", ", p.TopGpu.Take(3).Select(x => $"{x.Name} {x.Gpu:0.0}"))}"
                    + $" | high: {string.Join(", ", p.High.Select(x => $"{x.Name} cpu {x.Cpu:0} gpu {x.Gpu:0}"))}");
            }
            File.WriteAllLines(args[1], lines);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--nightlight-test")
            return Diagnostics.NightLightTest.Run(args[1]);
        if (args.Length == 2 && args[0] == "--display-test")
        {
            nint mon = Win32.MonitorFromPoint(default, Win32.MONITOR_DEFAULTTOPRIMARY);
            var mi = new Win32.MONITORINFOEX { Size = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFOEX>() };
            Win32.GetMonitorInfoW(mon, ref mi);
            File.WriteAllText(args[1], SystemInfo.DisplayControl.Probe(mon, mi.Device));
            return 0;
        }
        if (args.Length == 2 && args[0] == "--tray-test")
        {
            // Learns the tray icons for a few seconds, lists them, and lets go again.
            Apps.TrayHost.Start();
            Thread.Sleep(4000);
            var lines = new List<string> { Apps.TrayHost.State() };
            foreach (var icon in Apps.TrayHost.All())
            {
                string exe = "?";
                try { using var p = System.Diagnostics.Process.GetProcessById((int)icon.Pid); exe = p.ProcessName; } catch (Exception) { }
                lines.Add($"{exe} pid {icon.Pid} window {icon.Hwnd:X} id {icon.Id} callback 0x{icon.Callback:X} version {icon.Version} hidden {icon.Hidden}");
            }
            Apps.TrayHost.Stop();
            lines.Add("after stop: first " + Win32.FindWindowW("Shell_TrayWnd", null).ToString("X"));
            File.WriteAllLines(args[1], lines);
            return 0;
        }
        // With administrator rights (Windows asked): make the task that runs GlassDock with them, and start it.
        if (args.Length == 1 && args[0] == "--admin-setup")
            return AdminMode.Setup(Environment.ProcessPath!);
        if (args.Length >= 2 && args[0] == "--live-test")
            return Diagnostics.LiveTest.Run(args[1], args.Length > 2 && int.TryParse(args[2], out int s) ? s : 30);

        // Anything else that looks like a switch is a mistake (e.g. an older build given a newer test flag):
        // never fall through to starting the shell, which would take over the screen.
        if (args.Any(a => a.StartsWith("--", StringComparison.Ordinal) && a is not ("--wait" or "--admin" or "--replace" or "--no-elevate") && !a.StartsWith(AgainArg, StringComparison.Ordinal)))   // --no-elevate: from older builds
        {
            Log.Write("unknown arguments, not starting: " + string.Join(' ', args));
            return 2;
        }

        Win32.SetProcessDpiAwarenessContext(Win32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

        // Run as administrator: started without those rights, this copy has the task start it with them
        // (no question asked), unless GlassDock is running already.
        bool viaTask = args.Contains("--admin");
        if (!AdminMode.Elevated && !viaTask && RunsAsAdmin())
        {
            if (AdminMode.TaskCommand() is string task && task.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            {
                using var running = new Mutex(false, TaskbarHider.MutexName);
                bool free;
                try { free = running.WaitOne(0); }
                catch (AbandonedMutexException) { free = true; }
                if (free) { running.ReleaseMutex(); AdminMode.RunTask(); }
                return 0;
            }
            Log.Write("admin mode: the task runs another copy; this one runs without administrator rights");
        }

        using var mutex = new Mutex(false, TaskbarHider.MutexName);
        bool owned;
        try { owned = mutex.WaitOne(args.Contains("--wait") ? 10000 : 0); }
        catch (AbandonedMutexException) { owned = true; }
        // Started by the task, or told to replace the running copy (an update through a fixed path): it takes over even from this same copy.
        if (!owned) owned = TakeOver(mutex, force: viaTask || args.Contains("--replace"));
        if (!owned) return 0;   // this same copy is already running
        Log.Write($"started: {Environment.ProcessPath}{(AdminMode.Elevated ? " (administrator)" : "")}");

        // Whatever happens, give the taskbar and any hidden windows back.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Write("crash: " + e.ExceptionObject);
            try { TaskbarHider.Restore(); Apps.WindowOps.ShowAllHidden(); } catch (Exception) { }
        };

        // The first start: which language, asked before the settings are made (the desktop's groups are named in it).
        string? picked = ConfigStore.Exists ? null : Shell.LanguagePrompt.Ask();
        if (picked is not null) Shell.Strings.Language = picked;

        var store = new ConfigStore();
        try
        {
            store.Load();
            if (picked is not null) { store.Config.Language = picked; store.Save(); }
        }
        catch (Exception e) { Log.Write("config: " + e.Message); }
        Shell.Strings.Language = store.Config.Language;
        if (store.FirstRun) Welcome();

        // Keep "start with Windows" pointing at this copy when GlassDock was moved or updated.
        try { if (!store.Config.RunAsAdmin && Autostart.Enabled && !Autostart.PointsTo(Environment.ProcessPath!)) Autostart.Enabled = true; }
        catch (Exception e) { Log.Write("autostart: " + e.Message); }

        bool up = false;
        try
        {
            if (store.Config.TrayHost) Apps.TrayHost.Start();
            using var host = new ShellHost(store);
            up = true;
            return host.Run();
        }
        catch (Exception e)
        {
            Log.Write("fatal: " + e);
            TaskbarHider.Restore();
            if (!up) StartAgain(args);
            return 1;
        }
        finally
        {
            Apps.TrayHost.Stop();
            try { mutex.ReleaseMutex(); } catch (Exception) { }
        }
    }

    const string AgainArg = "--again=";

    /// <summary>
    /// The shell couldn't start: at sign-in something it needs may not be ready yet (a screen, the graphics card).
    /// Another try in a new process a few seconds later, five at most, so signing in doesn't end without a Dock.
    /// </summary>
    static void StartAgain(string[] args)
    {
        string? last = args.FirstOrDefault(a => a.StartsWith(AgainArg, StringComparison.Ordinal));
        int tries = last is not null && int.TryParse(last.AsSpan(AgainArg.Length), out int n) ? n : 0;
        if (tries >= 5) { Log.Write("start: not after five more tries either; giving up"); return; }
        Thread.Sleep(3000);
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--wait {AgainArg}{tries + 1}") { UseShellExecute = false })?.Dispose();
            Log.Write($"start: trying again ({tries + 1} of 5)");
        }
        catch (Exception e) { Log.Write("start again: " + e.Message); }
    }

    /// <summary>
    /// The first start for this user: once the Dock is up, a plain note on where everything is
    /// and how to quit (GlassDock gets passed on to people with no one around to explain it).
    /// </summary>
    static void Welcome() => new Thread(() =>
    {
        Thread.Sleep(3000);
        MessageBoxW(0, Shell.Strings.WelcomeText, Shell.Strings.WelcomeTitle, 0x40 /* MB_ICONINFORMATION */ | 0x10000 /* MB_SETFOREGROUND */ | 0x40000 /* MB_TOPMOST */);
    }) { IsBackground = true, Name = "GlassDock welcome" }.Start();

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int MessageBoxW(nint hwnd, string text, string caption, uint type);

    /// <summary>
    /// Another GlassDock is running. When it is a different copy (an older build still
    /// running after a new one was published), it is asked to quit the way the Quit menu
    /// item does (WM_QUIT to its UI thread: it gives the taskbar back and saves), and this
    /// one takes over once it has. Starting the same copy again changes nothing.
    /// </summary>
    /// <summary>Whether the settings say to run as administrator (read before anything else starts).</summary>
    static bool RunsAsAdmin()
    {
        // Loading makes the settings file when there is none: the start after this check was then never the first one,
        // and the welcome note never came up.
        if (!ConfigStore.Exists) return false;
        try
        {
            var peek = new ConfigStore();
            peek.Load();
            return peek.Config.RunAsAdmin;
        }
        catch (Exception) { return false; }
    }

    static bool TakeOver(Mutex mutex, bool force = false)
    {
        string me = Environment.ProcessPath ?? "";
        var other = new HashSet<uint>();
        foreach (var p in Process.GetProcessesByName("GlassDock"))
        {
            using (p)
            {
                if (p.Id == Environment.ProcessId) continue;
                string? path = null;
                try { path = p.MainModule?.FileName; } catch (Exception) { }
                if (force || path is not null && !path.Equals(me, StringComparison.OrdinalIgnoreCase)) other.Add((uint)p.Id);
            }
        }
        if (other.Count == 0) return false;

        // The shell's UI thread owns its windows ("GlassDock.Window").
        var threads = new HashSet<uint>();
        for (nint w = FindWindowExW(0, 0, "GlassDock.Window", null); w != 0; w = FindWindowExW(0, w, "GlassDock.Window", null))
        {
            uint thread = Win32.GetWindowThreadProcessId(w, out uint pid);
            if (other.Contains(pid)) threads.Add(thread);
        }
        if (threads.Count == 0) return false;
        Log.Write($"another copy is running ({string.Join(", ", other)}): asking it to quit");
        foreach (uint t in threads) PostThreadMessageW(t, 0x0012 /* WM_QUIT */, 0, 0);
        try { return mutex.WaitOne(15000); }
        catch (AbandonedMutexException) { return true; }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern nint FindWindowExW(nint parent, nint after, string? className, string? title);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool PostThreadMessageW(uint thread, uint msg, nint wParam, nint lParam);
}
