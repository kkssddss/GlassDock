using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Diagnostics;
using GlassDock.Graphics;
using GlassDock.Native;
using GlassDock.Shell.Parts;
using GlassDock.SystemInfo;

namespace GlassDock.Shell;

/// <summary>
/// Runs the shell on the primary monitor: creates one window per part, reads the
/// desktop behind them, renders glass and content, routes input, refreshes data,
/// and gives everything back (taskbar, screen space, hidden windows) on exit.
/// </summary>
public sealed unsafe class ShellHost : IDisposable
{
    readonly ConfigStore store;
    readonly nint monitor;
    readonly Win32.RECT monitorRect;
    readonly string deviceName;
    readonly int width, height;

    readonly Gpu gpu;
    readonly DesktopCapture capture;
    readonly BlurChain blur;
    readonly GlassRenderer renderer;
    readonly Canvas canvas;
    readonly IconCache icons;
    readonly RenderTexture desktop;
    readonly ShellContext ctx;

    readonly TopBar bar;
    readonly Dock dock;
    readonly ClockPanel clockPanel;
    readonly ControlCenter controlCenter;
    readonly SystemPanel systemPanel;
    readonly DockQuick dockQuick;
    readonly TrayPopup trayPopup;
    readonly IceScene animals;
    /// <summary>The message the shell hook's events come in as (see <see cref="Dock.Alert"/>).</summary>
    uint shellHook;
    readonly EdgeFolders edgeFolders;
    readonly FolderPopup folderPopup;
    readonly Launchpad launchpad;
    readonly TaskOverview overview;
    readonly WindowPreview preview;
    readonly Island island;
    readonly SettingsWindow settings;
    readonly ContextMenu menu;
    readonly ScreenshotWatch screenshots = new();
    // While a screenshot is being taken: our windows show up in captures and the glass is frozen.
    double screenshotUntil, screenshotStartedAt, captureResumeAt, nextScreenshotCheck;
    readonly float dpiScale;
    bool taskbarHidden;
    readonly MediaSession media = new();
    readonly List<GlassWindow> windows = [];
    readonly GlassWindow barWindow, dockWindow, menuWindow, desktopWindow;
    readonly AppBar barSpace, dockSpace;
    readonly ConcurrentQueue<string> notices = new();
    readonly List<GlassShape> shapes = [];

    bool running = true, hiddenForFullscreen, explorerSaysFullscreen, needRestack;
    nint explorerFullscreenWindow;   // the window in front when Explorer said a full-screen app was
    GlassWindow? captured;
    string? autoClosed;
    double autoClosedAt;
    readonly Stopwatch clock = Stopwatch.StartNew();

    public ShellHost(ConfigStore store)
    {
        this.store = store;
        monitor = Win32.MonitorFromPoint(default, Win32.MONITOR_DEFAULTTOPRIMARY);
        var info = new Win32.MONITORINFOEX { Size = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFOEX>() };
        Win32.GetMonitorInfoW(monitor, ref info);
        monitorRect = info.Monitor;
        deviceName = info.Device;
        width = monitorRect.Width;
        height = monitorRect.Height;
        dpiScale = Win32.GetDpiForSystem() / 96f;
        float s = ScaleFor(store.Config);
        GlassStyle.Clarity = store.Config.Appearance.Clarity;
        GlassStyle.Reflection = store.Config.Appearance.Reflection;
        Strings.Use24h = store.Config.Appearance.Clock24h;
        SoftUI.Use(store.Config.Dock);

        if (store.Config.HideTaskbar) { TaskbarHider.Hide(); taskbarHidden = true; }
        ApplyDesktopIcons(store.Config);

        gpu = new Gpu();
        capture = new DesktopCapture(gpu, monitor);
        blur = new BlurChain(gpu);
        renderer = new GlassRenderer(gpu);
        canvas = new Canvas(gpu) { Locale = Strings.Locale };
        icons = new IconCache(canvas);
        desktop = gpu.CreateRenderTexture(width, height);

        ctx = new ShellContext
        {
            S = s,
            Width = width,
            Height = height,
            Canvas = canvas,
            Store = store,
            Icons = icons,
            Weather = new Weather(store),
            Origin = (monitorRect.Left, monitorRect.Top),
        };
        ctx.Display = new DisplayControl(monitor, deviceName);
        ctx.WinDisplay = new WindowsDisplay(deviceName);
        ctx.Brightness = new ScreenBrightness(ctx.Display, ctx.WinDisplay);
        if (!store.Config.Color.IsDefault) ctx.Display.ApplyColor(store.Config.Color);
        // A Mac's defaults besides brightness: True Tone on (and Night Shift if chosen), through Night light.
        // Set again at every start: Windows can lose the temperature after sign-in.
        if (store.Config.Look.TrueTone || store.Config.Look.NightShift) NightLight.Apply(store.Config.Look);
        ctx.SetPanel = SetPanel;
        ctx.TogglePanel = TogglePanel;
        ctx.ShowMenu = items => ShowMenu(items, shellItems: true);
        ctx.ShowAppMenu = items => ShowMenu(items, shellItems: false);
        ctx.MenuOpen = () => menu.IsOpen;
        ctx.PickApps = (ticked, done) => { SetPanel(null); launchpad.StartPicking(ticked, done); SetPanel("apps"); };
        ctx.Notify = notices.Enqueue;
        ctx.ApplySettings = ApplySettings;
        RefreshApps();
        ctx.Stats.Sample();

        bar = new TopBar(ctx);
        dock = new Dock(ctx);
        clockPanel = new ClockPanel(ctx);
        controlCenter = new ControlCenter(ctx);
        systemPanel = new SystemPanel(ctx);
        dockQuick = new DockQuick(ctx, dock);
        trayPopup = new TrayPopup(ctx, dock);
        animals = new IceScene(ctx, dock);
        edgeFolders = new EdgeFolders(ctx);
        folderPopup = new FolderPopup(ctx);
        dock.Folders = folderPopup;
        launchpad = new Launchpad(ctx);
        overview = new TaskOverview(ctx) { UseThumbnails = true };
        preview = new WindowPreview(ctx) { UseThumbnails = true };
        ctx.Preview = preview;
        island = new Island(ctx, media);
        settings = new SettingsWindow(ctx);
        menu = new ContextMenu(ctx);
        // The host closes the menu (giving the keyboard back to the window it came from), then acts.
        menu.Chosen = action => { CloseMenu(giveBackFocus: true); action?.Invoke(); };
        ctx.OpenSettings = settings.Open;
        ctx.CheckSwitched = h => { if (!WindowOps.SelfElevated) switchCheck = (h, clock.Elapsed.TotalSeconds + 1.5); };   // a full-screen game can take a second to come back
        ctx.OpenDockSettings = () => { settings.ShowSection(SettingsWindow.Page.Dock); settings.Open(); };
        ctx.Quit = () => running = false;
        ctx.Restart = () =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--wait") { UseShellExecute = false });
                running = false;
            }
            catch (Exception e) { Log.Write("restart: " + e.Message); }
        };
        ctx.ToggleDockControls = () => TogglePanel("dock");   // a few quick controls; the full page is a click further
        ctx.OpenDesktopSettings = () => { settings.ShowSection(SettingsWindow.Page.Desktop); settings.Open(); };
        ctx.DockReserved = dock.ReservedHeight;
        media.Start();

        GlassWindow.Handler = OnMessage;
        var origin = (monitorRect.Left, monitorRect.Top);
        // Bottom to top: this list is also the z-order (see the restack in Run).
        foreach (ShellPart part in new ShellPart[] { edgeFolders, launchpad, overview, bar, island, dock, animals, preview, clockPanel, controlCenter, systemPanel, trayPopup, dockQuick, folderPopup, settings, menu })
            windows.Add(new GlassWindow(gpu, part, origin));
        barWindow = windows.First(w => w.Part == bar);
        dockWindow = windows.First(w => w.Part == dock);
        AcceptDrops(dockWindow.Hwnd);   // files, folders and programs dropped on the Dock go in its tray
        // Programs asking for attention (a new message: the taskbar button would flash orange) light up their Dock icons.
        shellHook = Win32.RegisterWindowMessageW("SHELLHOOK");
        if (!Win32.RegisterShellHookWindow(dockWindow.Hwnd)) Core.Log.Write("shell hook: not registered");
        menuWindow = windows.First(w => w.Part == menu);
        desktopWindow = windows.First(w => w.Part == edgeFolders);
        AcceptDrops(desktopWindow.Hwnd);   // files dropped on a tab go in that folder of the user's own (on the +, a new one)
        screenshots.Pressed += () =>
        {
            double t = clock.Elapsed.TotalSeconds;
            if (screenshotUntil == 0) { SetCaptureVisible(true); screenshotStartedAt = t; }
            screenshotUntil = Math.Max(screenshotUntil, t + 2);
        };

        barSpace = new AppBar(barWindow.Hwnd, top: true);
        dockSpace = new AppBar(dockWindow.Hwnd, top: false);
        ReserveSpace(force: true);
    }

    (int bar, int dock) reserved;

    /// <summary>
    /// Tells Windows how much room the bar and the Dock take. Each call makes Explorer
    /// re-lay out every maximized window, so it only happens when the size really changes.
    /// </summary>
    void ReserveSpace(bool force = false)
    {
        // A Dock dragged well up floats over windows, and with the time in the Dock nothing is kept
        // free at the top: a 1-pixel strip keeps each app bar registered.
        int barH = ctx.StatusInDock ? 1 : (int)MathF.Ceiling(TopBar.Height(ctx.S)), dockH = Math.Max(1, (int)MathF.Ceiling(dock.ReservedHeight));
        if (!force && reserved == (barH, dockH)) return;
        reserved = (barH, dockH);
        var strip = barSpace.Reserve(monitorRect, barH);
        bar.Strip = new Box(strip.Left - monitorRect.Left, strip.Top - monitorRect.Top, strip.Width, strip.Height);
        dockSpace.Reserve(monitorRect, dockH);
        bar.Dirty = true;
    }

    /// <summary>Applies settings after a change in the Settings window or a hand edit of config.json.</summary>
    void ApplySettings(bool full)
    {
        var c = store.Config;
        GlassStyle.Clarity = Math.Clamp(c.Appearance.Clarity, 0, 1);
        GlassStyle.Reflection = Math.Clamp(c.Appearance.Reflection, 0, 3);
        Strings.Use24h = c.Appearance.Clock24h;
        SoftUI.Use(c.Dock);
        ctx.S = ScaleFor(c);
        dock.Refresh();
        dock.Peek();   // a hiding Dock comes up for a moment, so a change can be seen
        if (full)
        {
            // The slow parts wait until a slider is let go.
            if (c.HideTaskbar && !taskbarHidden) { TaskbarHider.Hide(); taskbarHidden = true; }
            else if (!c.HideTaskbar && taskbarHidden) { TaskbarHider.Restore(); taskbarHidden = false; }
            ReserveSpace();
            ApplyDesktopIcons(c);
        }
        else
        {
            var strip = bar.Strip;   // keep the bar the right height while dragging
            bar.Strip = strip with { H = MathF.Ceiling(TopBar.Height(ctx.S) / 8) * 8 };   // resize in steps while dragging
        }
        foreach (var w in windows) w.Part.Dirty = true;
    }

    /// <summary>A clean desktop: Windows' own icons hidden while the desktop folders show the files (both settings).</summary>
    static void ApplyDesktopIcons(AppConfig c)
    {
        if (c.Desktop.Enabled && c.Desktop.HideIcons) DesktopLayer.HideIcons();
        else DesktopLayer.RestoreIcons();
    }

    /// <summary>
    /// The size of everything: Windows' scaling times the user's own, but never so large that the tallest
    /// panels and the Settings window wouldn't fit on the screen (a small laptop screen at 150%, say).
    /// </summary>
    float ScaleFor(AppConfig c) => MathF.Min(dpiScale * Math.Clamp(c.Appearance.Scale, 0.5f, 3f), MathF.Min(height / 780f, width / 800f));

    // ---------- main loop ----------

    public int Run()
    {
        double last = 0, lastCursorRender = 0, nextBrightness = 0, nextPrivacy = 0, nextConfig = 0, nextApps = 0, nextStats = 0, nextEnforce = 0, nextFullscreen = 0, lastFreshRender = -1;   // -1: the first capture comes at once
        int weatherVersion = -1, minute = -1;
        Win32.GetCursorPos(out var lastCursor);
        // Frames on time beside a game: this thread a step above normal (it sleeps between frames, and takes a couple of
        // milliseconds of one while something moves, so it wakes on time when the cores are busy), and with administrator
        // rights GlassDock's few drawing commands ahead of a normal program's on the graphics card (a game's queued frames
        // otherwise hold them up past the screen's refresh). Both are what screen recorders do to stay smooth over games.
        Win32.SetThreadPriority(Win32.GetCurrentThread(), Win32.THREAD_PRIORITY_ABOVE_NORMAL);
        if (WindowOps.SelfElevated)
        {
            int status = Win32.D3DKMTSetProcessSchedulingPriorityClass(Win32.GetCurrentProcess(), 3);
            Log.Write(status == 0 ? "graphics card: GlassDock's drawing above normal" : $"graphics card: priority not raised (0x{status:X8})");
        }

        while (running)
        {
            CpuBook.Loop(clock.Elapsed.TotalSeconds);   // what the CPU went on, in the log every ten minutes
            CpuBook.Enter("messages");
            Win32.MSG msg;
            while (Win32.PeekMessageW(&msg, 0, 0, 0, Win32.PM_REMOVE))
            {
                if (msg.Message == Win32.WM_QUIT) running = false;
                Win32.TranslateMessage(&msg);
                Win32.DispatchMessageW(&msg);
            }
            if (!running) break;

            double now = clock.Elapsed.TotalSeconds;
            CpuBook.Enter("chores");
            if (trayCheck is { } check && now >= check.At) { trayCheck = null; trayPopup.CheckRightClick(check.Entry); }
            if (switchCheck is { } sw && now >= sw.At) { switchCheck = null; CheckSwitch(sw.Hwnd); }
            float dt = (float)Math.Clamp(now - last, 0, 0.05);
            last = now;
            // While the Dock falls or comes back (2.5 s at most) the chores that can wait do: the copy of the screen behind
            // the glass and the brightness read back from the graphics card (which waits for the card to finish everything
            // queued, a game's frames too), the taskbar and full-screen checks, a new list of apps. Each could cost a frame.
            bool dockMoving = dock.HidingMoves;

            ctx.Now = DateTime.Now;
            if (ctx.Now.Minute != minute) { minute = ctx.Now.Minute; bar.Dirty = clockPanel.Dirty = dock.Dirty = true; }
            ctx.DesktopGroups.Tick(ctx.Config.Desktop);
            while (ctx.OnUi.TryDequeue(out var left)) left();
            while (notices.TryDequeue(out var notice)) island.ShowNotice(notice);
            WatchVolume();
            if (now >= nextPrivacy) { nextPrivacy = now + 2; _ = Task.Run(WatchPrivacy); }
            if (now >= nextConfig)
            {
                nextConfig = now + 1;
                if (store.ChangedOnDisk()) { Reload(); }
            }
            if (ctx.TimerEnd is DateTime end && ctx.Now >= end)
            {
                ctx.TimerEnd = null;
                island.ShowNotice(Strings.TimerDone);
                Win32.PlaySoundW(Environment.ExpandEnvironmentVariables(@"%WINDIR%\Media\Alarm01.wav"), 0, Win32.SND_ASYNC | Win32.SND_FILENAME);
            }

            if (appsTask is null && now >= nextApps) { nextApps = now + 1; appsTask = Sta.Run(TaskbarApps.Read); }
            if (appsTask is { IsCompleted: true } && !dockMoving)
            {
                if (appsTask.Status == TaskStatus.RanToCompletion) ApplyApps(appsTask.Result);
                appsTask = null;
            }
            if (statsTask is null && now >= nextStats)
            {
                nextStats = now + (systemPanel.IsOpen ? 1 : 2);
                statsTask = Task.Run(ctx.Stats.Sample);
            }
            if (statsTask is { IsCompleted: true })
            {
                statsTask = null;
                bar.Dirty = true;
                dock.Dirty |= ctx.StatusInDock && ctx.Config.Appearance.ShowStats;
                systemPanel.Dirty |= systemPanel.IsOpen;
            }
            // Batteries: every 30 s, every 5 s while Control Center shows them, right away when it opens.
            bool ccOpen = controlCenter.IsOpen;
            if (batteryTask is null && (now >= nextBattery || (ccOpen && !ccWasOpen)))
            {
                nextBattery = now + (ccOpen ? 5 : 30);
                batteryTask = Task.Run(() => (Batteries.Pc(), Batteries.Bluetooth().Concat(RazerBattery.Read()).ToList()));
            }
            ccWasOpen = ccOpen;
            if (batteryTask is { IsCompleted: true })
            {
                if (batteryTask.Status == TaskStatus.RanToCompletion) ApplyBatteries(batteryTask.Result.Item1, batteryTask.Result.Item2);
                batteryTask = null;
            }
            if (now >= nextEnforce && !dockMoving)
            {
                nextEnforce = now + 0.5;
                if (taskbarHidden) TaskbarHider.Enforce();
                DesktopLayer.Enforce();
                // The desktop folders stay right above the desktop (Show desktop, Explorer restarting can move it).
                if (desktopWindow.Shown && !DesktopLayer.InPlace(desktopWindow.Hwnd)) desktopWindow.Raise();
            }
            if (now >= nextFullscreen && !dockMoving) { nextFullscreen = now + 0.5; UpdateFullscreen(); }

            ctx.Weather.Tick();
            if (ctx.Weather.Version != weatherVersion)
            {
                weatherVersion = ctx.Weather.Version;
                clockPanel.Dirty = true;
            }
            // Only what waits for an icon that came in is drawn again (a folder opening with thirty new icons used to
            // have every window drawn again for each of them).
            if (icons.Pump()) foreach (var w in windows) if (icons.Waited?.Contains(w.Part) ?? true) w.Part.Dirty = true;

            Win32.GetCursorPos(out var cursor);
            // The light follows the mouse; re-aim it at most 60 times a second (see Relight).
            bool cursorMoved = (cursor.X != lastCursor.X || cursor.Y != lastCursor.Y) && now - lastCursorRender >= 1 / 60.0;
            if (cursorMoved) { lastCursor = cursor; lastCursorRender = now; }
            ctx.Cursor = new Vector2(cursor.X - monitorRect.Left, cursor.Y - monitorRect.Top);

            if (screenshotUntil > 0 && now >= nextScreenshotCheck)
            {
                // Keep showing while the screenshot tool's overlay is up (picking an area), at most a minute.
                nextScreenshotCheck = now + 0.3;
                if (now - screenshotStartedAt < 60 && ScreenshotWatch.ToolInFront(monitorRect)) screenshotUntil = Math.Max(screenshotUntil, now + 1);
                if (now >= screenshotUntil) { SetCaptureVisible(false); screenshotUntil = 0; captureResumeAt = now + 0.15; }
            }
            // Frozen while our windows are visible to capture: the glass must not refract itself.
            bool capturing = screenshotUntil == 0 && now >= captureResumeAt;

            // What's behind the glass is copied and blurred at most 20 times a second: an animated
            // wallpaper would otherwise have it done at the screen's full rate (144 times on some),
            // and through the blur nobody sees the difference.
            CpuBook.Enter("copy behind glass");
            bool fresh = false;
            if (!dockMoving && !hiddenForFullscreen && capturing && now - lastFreshRender >= 1 / 20.0 && capture.TryCopy(desktop, monitorRect.Left, monitorRect.Top, 0))
            {
                fresh = true;
                lastFreshRender = now;
                blur.Run(desktop.View, width, height);
                // A few times a second, how bright the screen is (a tiny copy, for text colors).
                if (now >= nextBrightness) { nextBrightness = now + 0.25; ctx.Backdrop.Update(blur.ReadDeep(), width, height); }
            }
            bool freshRender = fresh;
            CpuBook.Enter("chores");

            bool rendered = false, restack = false, dockDrawn = false, animalsDrawn = false, animalsShown = false, edgeDrawn = false;
            GlassWindow.HoldZOrder = TrayHost.OtherMenuOpen() || TrayHost.MenuShowing();
            double drawingFrom = clock.Elapsed.TotalSeconds;
            foreach (var w in windows)
            {
                var part = w.Part;
                string name = part.GetType().Name;
                CpuBook.Enter("tick", name);
                icons.For = part;
                bool animating = part.Tick(dt);
                // Only a window that shows glass is redrawn for what's behind it or for the light
                // (the Dock without its slab has none, nor has the animals' window).
                shapes.Clear();
                part.CollectGlass(shapes);
                bool glassy = shapes.Count > 0 && (!(ctx.Soft && part.SoftSurfaces) || SoftUI.Clear > 0.01f);   // solid soft surfaces don't show what's behind them
                bool relight = cursorMoved && w.Shown && glassy && Relight(w);
                bool visible = part.Visible && !(hiddenForFullscreen && (part == bar || part == dock || part == edgeFolders || part == animals));
                if (part == animals) animalsShown = visible;
                if (!visible) { w.Hide(); continue; }
                CpuBook.Enter("place", name);
                double placing = clock.Elapsed.TotalSeconds;
                restack |= w.Place(part.Bounds);
                if (part == dock) dockRegion = Math.Max(dockRegion, clock.Elapsed.TotalSeconds - placing);
                bool wasShown = w.Shown;
                restack |= w.Show(activate: !wasShown && part.Activatable);
                if (!wasShown || part.Dirty || animating || (freshRender && glassy) || relight)
                {
                    Render(w);
                    part.Dirty = false;
                    rendered = true;
                    dockDrawn |= part == dock;
                    animalsDrawn |= part == animals;
                    edgeDrawn |= part == edgeFolders;
                }
            }
            icons.For = null;
            CpuBook.Enter("restack");
            // Moving or showing a window puts it on top of the others; put them back in
            // list order (full-screen pages, bar, island, Dock, panels, settings), so the
            // island never ends up under the bar and panels stay above everything.
            if ((restack || needRestack) && GlassWindow.HoldZOrder) needRestack = true;   // once the menu has closed
            else if (restack || needRestack)
            {
                needRestack = false;
                foreach (var w in windows)
                {
                    if (!w.Shown) continue;
                    if (w.Part.UnderCompanion is var under and not 0)   // the wallpaper right under Task view
                        Win32.SetWindowPos(under, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
                    w.Raise();
                    if (w.Part.Companion is var companion and not 0)   // live thumbnails sit right above their page
                        Win32.SetWindowPos(companion, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
                }
            }
            ctx.DockReserved = dock.ReservedHeight;
            double drawing = clock.Elapsed.TotalSeconds - drawingFrom;

            if (rendered)
            {
                double work = clock.Elapsed.TotalSeconds - now;
                CpuBook.Enter("wait");
                Win32.DwmFlush();
                CpuBook.Enter("frame logs");
                TimeDockFrames(dockDrawn && dock.QuickRegion, work, drawing);
                TimeAnimalFrames(animalsDrawn && dock.Rink.Tumbling, work);
                if (animalsDrawn) TimeWalkFrames(!dock.Rink.Tumbling);
                TimeEdgeFrames(edgeDrawn && edgeFolders.Animating, work);
            }
            else
            {
                CpuBook.Enter("wait");
                TimeDockFrames(false, 0, 0);
                TimeAnimalFrames(false, 0);
                TimeEdgeFrames(false, 0);
                // Nothing to draw: wait for input, or until the animals want their next frame, at most
                // 25 ms (the clock, the pointer's light and the rest still come round often enough).
                // Animals nobody sees (the Dock hidden, a full-screen program in front) want no frames: asked
                // for one every frame while hidden, this loop went round without a pause.
                float next = animalsShown ? dock.Rink.NextFrameIn : float.MaxValue;
                if (next < 0.02f)
                {
                    // An animal walking: wait for the screen's next refresh, so its pictures land on every other one
                    // evenly (the timer behind the wait below only wakes every 15.6 ms or so, which put them on every
                    // second, third or fourth refresh by chance).
                    double before = clock.Elapsed.TotalSeconds;
                    try { capture.WaitForVBlank(); } catch (Exception) { }
                    // A screen that is off (or a remote session) may not wait at all: never go round without a pause.
                    if (clock.Elapsed.TotalSeconds - before < 0.0002) Win32.MsgWaitForMultipleObjects(0, null, false, 1, Win32.QS_ALLINPUT);
                }
                else Win32.MsgWaitForMultipleObjects(0, null, false, (uint)Math.Clamp(next * 1000.0, 1, 25), Win32.QS_ALLINPUT);
            }
        }
        return 0;
    }

    readonly List<float> dockGaps = [], dockWork = [];
    double dockRunStart = -1, dockLastFrame, dockDrawingMost, dockRegion;

    /// <summary>
    /// How smoothly the Dock falls and comes back, on the screen's own clock (DwmFlush returns as a frame goes to the
    /// screen): each run of frames it moves in is logged when it stops, with how many frames a second, the usual and the
    /// longest gap between them, how many came late, how long our own work for a frame usually and at most took (and the
    /// drawing in it), and which program was in front. A fall someone calls jerky then has numbers behind it: late frames
    /// with short work are the screen's or another program's (a game in front sets the pace with G-SYNC), long work ours.
    /// </summary>
    void TimeDockFrames(bool moving, double work, double drawing)
    {
        double t = clock.Elapsed.TotalSeconds;
        if (moving)
        {
            if (dockRunStart < 0) { dockRunStart = t; dockGaps.Clear(); dockWork.Clear(); dockDrawingMost = 0; dockRegion = 0; }
            else dockGaps.Add((float)(t - dockLastFrame));
            dockLastFrame = t;
            dockWork.Add((float)work);
            dockDrawingMost = Math.Max(dockDrawingMost, drawing);
            return;
        }
        if (dockRunStart < 0) return;
        double span = dockLastFrame - dockRunStart;
        if (dockGaps.Count >= 10 && span > 0)
        {
            dockGaps.Sort();
            dockWork.Sort();
            float usual = dockGaps[dockGaps.Count / 2], longest = dockGaps[^1];
            int late = dockGaps.Count(g => g > usual * 1.5f), slow = dockWork.Count(w => w > 0.004f);
            Log.Write($"dock moved: {dockGaps.Count + 1} frames in {span:0.00} s, {dockGaps.Count / span:0} a second; gap usually {usual * 1000:0.0} ms, "
                + $"longest {longest * 1000:0.0} ms, {late} late; our work usually {dockWork[dockWork.Count / 2] * 1000:0.0} ms, at most {dockWork[^1] * 1000:0.0} ms "
                + $"(drawing at most {dockDrawingMost * 1000:0.0} ms, window region {dockRegion * 1000:0.0} ms), {slow} over 4 ms; in front: {FrontProgram()}");
        }
        dockRunStart = -1;
        dockRegion = 0;
    }

    readonly List<float> animalGaps = [], animalWork = [];
    double animalRunStart = -1, animalLastFrame;

    /// <summary>
    /// The same for an animal slipping and rolling on the Dock (drawn every frame the screen shows): one line when it
    /// gets up, so "the roll isn't smooth" has numbers behind it too.
    /// </summary>
    void TimeAnimalFrames(bool moving, double work)
    {
        double t = clock.Elapsed.TotalSeconds;
        if (moving)
        {
            if (animalRunStart < 0) { animalRunStart = t; animalGaps.Clear(); animalWork.Clear(); }
            else animalGaps.Add((float)(t - animalLastFrame));
            animalLastFrame = t;
            animalWork.Add((float)work);
            return;
        }
        if (animalRunStart < 0) return;
        double span = animalLastFrame - animalRunStart;
        if (animalGaps.Count >= 10 && span > 0)
        {
            animalGaps.Sort();
            animalWork.Sort();
            float usual = animalGaps[animalGaps.Count / 2], longest = animalGaps[^1];
            int late = animalGaps.Count(g => g > usual * 1.5f);
            Log.Write($"animal rolled: {animalGaps.Count + 1} frames in {span:0.00} s, {animalGaps.Count / span:0} a second; gap usually {usual * 1000:0.0} ms, "
                + $"longest {longest * 1000:0.0} ms, {late} late; our work usually {animalWork[animalWork.Count / 2] * 1000:0.0} ms, at most {animalWork[^1] * 1000:0.0} ms; in front: {FrontProgram()}");
        }
        animalRunStart = -1;
    }

    readonly List<float> edgeGaps = [], edgeWork = [];
    double edgeRunStart = -1, edgeLastFrame, edgeLastLog = -100;

    /// <summary>
    /// The desktop's folder cards moving (fanning out, a card pulled out or going back): one line when they stop, at
    /// most one every 5 s and only for runs of 20 frames or more, so "not smooth" has numbers behind it.
    /// </summary>
    void TimeEdgeFrames(bool moving, double work)
    {
        double t = clock.Elapsed.TotalSeconds;
        if (moving)
        {
            if (edgeRunStart < 0) { edgeRunStart = t; edgeGaps.Clear(); edgeWork.Clear(); }
            else edgeGaps.Add((float)(t - edgeLastFrame));
            edgeLastFrame = t;
            edgeWork.Add((float)work);
            return;
        }
        if (edgeRunStart < 0 || t - edgeLastFrame < 0.05) return;   // a frame or two without a change is the same run
        double span = edgeLastFrame - edgeRunStart;
        if (edgeGaps.Count >= 20 && span > 0 && t - edgeLastLog > 5)
        {
            edgeLastLog = t;
            edgeGaps.Sort();
            edgeWork.Sort();
            float usual = edgeGaps[edgeGaps.Count / 2], longest = edgeGaps[^1];
            int late = edgeGaps.Count(g => g > usual * 1.5f);
            Log.Write($"desktop cards moved: {edgeGaps.Count + 1} frames in {span:0.00} s, {edgeGaps.Count / span:0} a second; gap usually {usual * 1000:0.0} ms, "
                + $"longest {longest * 1000:0.0} ms, {late} late; our work usually {edgeWork[edgeWork.Count / 2] * 1000:0.0} ms, at most {edgeWork[^1] * 1000:0.0} ms");
        }
        edgeRunStart = -1;
    }

    readonly List<float> walkGaps = [];
    double walkLastFrame = -1, nextWalkLog = 20;

    /// <summary>
    /// How often the animals were really drawn while they walked: ten seconds of it 20 s after the start and then every
    /// half hour, one line (frames a second, the usual and the longest gap), so "72 a second" is a reading, not a hope.
    /// </summary>
    void TimeWalkFrames(bool walking)
    {
        double t = clock.Elapsed.TotalSeconds;
        if (!walking || t < nextWalkLog) { walkLastFrame = -1; return; }
        if (walkLastFrame >= 0 && t - walkLastFrame < 0.25) walkGaps.Add((float)(t - walkLastFrame));   // not across a time hidden
        walkLastFrame = t;
        float span = walkGaps.Sum();
        if (span < 10) return;
        walkGaps.Sort();
        Log.Write($"animals walked: {walkGaps.Count} frames in {span:0.0} s, {walkGaps.Count / span:0} a second; gap usually {walkGaps[walkGaps.Count / 2] * 1000:0.0} ms, "
            + $"shortest {walkGaps[0] * 1000:0.0} ms, longest {walkGaps[^1] * 1000:0.0} ms; in front: {FrontProgram()}");
        walkGaps.Clear();
        walkLastFrame = -1;
        nextWalkLog = t + 1800;
    }

    /// <summary>The program whose window is in front (its process name), for the log.</summary>
    static string FrontProgram()
    {
        try
        {
            Win32.GetWindowThreadProcessId(Win32.GetForegroundWindow(), out uint pid);
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch (Exception) { return "?"; }
    }

    /// <summary>
    /// The rim light comes from the pointer. A window is redrawn for it only when the
    /// direction from the window to the pointer turned by a few degrees, and not at all
    /// while the pointer is over the window: moving about on the Dock redraws only what
    /// the Dock itself changes.
    /// </summary>
    bool Relight(GlassWindow w)
    {
        var r = w.Rect;
        if (r.Contains(ctx.Cursor)) return false;
        float angle = LightAngle(r);
        if (MathF.Abs(angle - w.LightAngle) < 0.001f) return false;
        w.LightAngle = angle;
        return true;
    }

    /// <summary>Direction from the window's middle to the pointer, in steps of 4 degrees.</summary>
    float LightAngle(Box r)
    {
        var d = ctx.Cursor - new Vector2(r.CenterX, r.CenterY);
        if (d.LengthSquared() < 1) return MathF.Atan2(-0.83f, -0.55f);
        const float step = 4 * MathF.PI / 180;
        return MathF.Round(MathF.Atan2(d.Y, d.X) / step) * step;
    }

    void Render(GlassWindow w)
    {
        var r = w.Rect;
        string name = w.Part.GetType().Name;
        CpuBook.Enter("glass", name);
        var (texture, view) = w.Surface.BeginFrame();
        shapes.Clear();
        w.Part.CollectGlass(shapes);
        var local = shapes.Select(sh => { sh.Rect.X -= r.X; sh.Rect.Y -= r.Y; return sh; }).ToArray();

        // The light comes from the mouse pointer (aimed by Relight; kept while the pointer is over the window).
        if (float.IsNaN(w.LightAngle)) w.LightAngle = LightAngle(r);
        var light = new Vector2(MathF.Cos(w.LightAngle), MathF.Sin(w.LightAngle));

        // No glass until what's behind it has been captured and blurred once (right after start).
        bool soft = ctx.Soft && w.Part.SoftSurfaces;
        if (local.Length > 0 && blur.Ready && (!soft || SoftUI.Clear > 0.01f))   // see-through soft surfaces lie on frosted glass
            renderer.Draw(view, (int)r.W, (int)r.H, desktop.View, width, height, blur, new Vector2(r.X, r.Y), soft ? SoftUI.Frosted(local) : local, light);
        CpuBook.Enter("draw", name);
        canvas.Begin(texture);
        canvas.Context.Transform = Matrix3x2.CreateTranslation(-r.X, -r.Y);
        if (soft) SoftUI.Surfaces(canvas, shapes, ctx.S);
        Widgets.Soft = soft;
        w.Part.Draw(canvas);
        Widgets.Soft = false;
        CpuBook.Enter("end draw", name);   // Direct2D hands what was drawn to the graphics card
        canvas.End();
        CpuBook.Enter("present", name);
        w.Surface.Present();
    }

    AudioState? lastAudio;
    int audioVersion = -1;

    /// <summary>
    /// Volume keys, the mixer, other apps, plugging in headphones: show it in the
    /// island like an iPhone does (not while Control Center is open, it shows it already).
    /// Reads the background watcher's snapshot, so it costs nothing on this thread.
    /// </summary>
    void WatchVolume()
    {
        var st = ctx.AudioWatch.State;
        if (st is null || ctx.AudioWatch.Version == audioVersion) return;
        audioVersion = ctx.AudioWatch.Version;
        if (lastAudio is { } old)
        {
            if (st.SpeakerId != old.SpeakerId)
            {
                ctx.Audio.Invalidate();
                if (old.SpeakerId is not null && st.SpeakerId is not null)
                    island.ShowNotice(Strings.Connected(st.Speakers.FirstOrDefault(d => d.Id == st.SpeakerId)?.Name ?? ""));
            }
            else if (!controlCenter.IsOpen)
            {
                if (old.SpeakerMuted != st.SpeakerMuted) island.ShowNotice(st.SpeakerMuted ? Strings.Muted : Strings.Unmuted);
                else if (old.SpeakerVolume != st.SpeakerVolume) island.ShowVolume(st.SpeakerVolume, st.SpeakerMuted);
            }
        }
        lastAudio = st;
    }

    /// <summary>Microphone / camera in use by any app (the same data as the Windows privacy indicator).</summary>
    void WatchPrivacy()
    {
        bool mic = Privacy.InUse("microphone"), cam = Privacy.InUse("webcam");
        if (mic != ctx.MicInUse || cam != ctx.CameraInUse)
        {
            ctx.MicInUse = mic;
            ctx.CameraInUse = cam;
            bar.Dirty = true;
        }
    }

    Task<List<DockApp>>? appsTask;
    Task? statsTask;

    void ApplyApps(List<DockApp> apps)
    {
        ctx.Apps = apps;
        string title = apps.FirstOrDefault(a => a.Active)?.Name ?? Strings.Desktop;
        if (title != ctx.ActiveTitle) { ctx.ActiveTitle = title; bar.Dirty = true; }
        dock.Refresh();
    }

    Task<((int, bool)?, List<DeviceBattery>)>? batteryTask;
    double nextBattery;
    bool ccWasOpen, batteriesKnown;
    readonly HashSet<string> lowWarned = [];

    /// <summary>
    /// New batteries from the background read. Like an iPhone, the island says when a
    /// device connects (with its battery) and once when it runs low; headphones and
    /// speakers already get the island's audio-device message, so they only get the low one.
    /// </summary>
    void ApplyBatteries((int, bool)? pc, List<DeviceBattery> devices)
    {
        var before = ctx.DeviceBatteries.Select(d => d.Address).ToHashSet();
        bool changed = pc != ctx.PcBattery || !devices.SequenceEqual(ctx.DeviceBatteries);
        ctx.PcBattery = pc;
        ctx.DeviceBatteries = devices;
        if (batteriesKnown)
            foreach (var d in devices.Where(d => !before.Contains(d.Address) && !d.Audio && !d.Quiet))
                island.ShowNotice(Strings.DeviceConnected(d.Name, d.Percent));
        foreach (var d in devices)
        {
            if (d.Percent is int p && p <= 15) { if (lowWarned.Add(d.Address)) island.ShowNotice(Strings.BatteryLow(d.Name, p)); }
            else if (d.Percent is int q && q > 25) lowWarned.Remove(d.Address);
        }
        batteriesKnown = true;
        if (changed) { bar.Dirty = true; controlCenter.Dirty = true; }
    }

    void RefreshApps()
    {
        ctx.Apps = TaskbarApps.Read();
        string title = ctx.Apps.FirstOrDefault(a => a.Active)?.Name ?? Strings.Desktop;
        if (title != ctx.ActiveTitle) { ctx.ActiveTitle = title; if (bar is not null) bar.Dirty = true; }
    }

    void UpdateFullscreen()
    {
        // Explorer also calls our own full-screen pages (All apps, Task view) a full-screen
        // app; only someone else's window in front counts, or opening them would close them.
        if (screenshotUntil > 0) return;   // a screenshot tool's full-screen overlay is not a game
        nint front = Win32.GetForegroundWindow();
        string cls = front == 0 ? "" : Win32.ClassName(front);
        // While Alt+Tab or Task view is up, nothing changes: the window it switches to decides.
        if (WindowOps.IsSwitcher(cls)) return;
        bool oursInFront = GlassWindow.IsOurs(front);
        // Explorer's word holds for the window that was in front when it said so: its "no longer" can go
        // missing (around Alt+Tab), which used to leave the Dock hidden behind an ordinary window.
        bool explorerSays = explorerSaysFullscreen && front == explorerFullscreenWindow;
        bool full = !oursInFront && (explorerSays || WindowOps.CoversMonitor(front, monitorRect, GlassWindow.IsOurs));
        dock.Fullscreen = full;   // a hiding Dock doesn't come up for the pointer on the bottom edge then
        if (full == hiddenForFullscreen) return;
        hiddenForFullscreen = full;
        Win32.GetWindowThreadProcessId(front, out uint pid);
        Log.Write(full
            ? $"full screen in front ({cls}, {Path.GetFileNameWithoutExtension(Win32.ProcessPath(pid) ?? "?")}{(explorerSays ? ", by Explorer" : "")}): Dock hidden"
            : "full screen gone: Dock back");
        screenshots.Enabled = !full;   // no keyboard hook at all while a game is full-screen
        if (full) { SetPanel(null); folderPopup.Close(); }
        bar.Dirty = dock.Dirty = true;
    }

    // ---------- panels ----------

    void SetPanel(string? name)
    {
        if (name == ctx.OpenPanel) return;
        switch (ctx.OpenPanel)
        {
            case "time": clockPanel.Close(); break;
            case "cc": controlCenter.Close(); break;
            case "sys": systemPanel.Close(); break;
            case "apps": launchpad.Close(); break;
            case "tasks": overview.Close(); break;
            case "tray": trayPopup.Close(); break;
            case "dock": dockQuick.Close(); break;
        }
        ctx.OpenPanel = name;
        switch (name)
        {
            case "time": clockPanel.Open(); break;
            case "cc": controlCenter.Open(); break;
            case "sys": systemPanel.Open(); break;
            case "apps": launchpad.Open(); break;
            case "tasks": overview.Open(); break;
            case "tray": trayPopup.Open(); break;
            case "dock": dockQuick.Open(); break;
        }
        dock.Dirty = true;   // the tray icon shows whether it's open
        needRestack = name is not null;
        if (name is not null) { preview.Hide(); folderPopup.Close(); }
        // A popup that is already on screen (closing) gets focus again when reopened.
        var w = windows.FirstOrDefault(x => PanelName(x.Part) == name);
        if (w is not null && w.Shown) w.Show(activate: true);
        bar.Dirty = true;
    }

    void TogglePanel(string name)
    {
        // Clicking the clock while its panel is open: the panel already closed itself
        // when it lost focus a moment ago, so don't reopen it.
        if (autoClosed == name && clock.Elapsed.TotalSeconds - autoClosedAt < 0.35) { autoClosed = null; return; }
        SetPanel(ctx.OpenPanel == name ? null : name);
    }

    string? PanelName(ShellPart part) => part switch
    {
        ClockPanel => "time",
        ControlCenter => "cc",
        SystemPanel => "sys",
        Launchpad => "apps",
        TaskOverview => "tasks",
        TrayPopup => "tray",
        DockQuick => "dock",
        _ => null,
    };

    (nint Hwnd, double At)? switchCheck;

    /// <summary>See <see cref="ShellContext.CheckSwitched"/>: the window clicked didn't come up because it runs as administrator.</summary>
    void CheckSwitch(nint h)
    {
        if (!Win32.IsWindow(h)) return;
        Win32.GetWindowThreadProcessId(h, out uint pid);
        Win32.GetWindowThreadProcessId(Win32.GetForegroundWindow(), out uint front);
        if (front == pid && !Win32.IsIconic(h)) return;   // it came
        if (!WindowOps.IsElevated(pid)) return;
        Log.Write($"switch: an administrator's window didn't come up ({(Win32.IsIconic(h) ? "still minimized" : "not in front")}); Settings opens on General");
        island.ShowNotice(Strings.AdminSwitchFailed);
        settings.ShowSection(SettingsWindow.Page.General);
        settings.Open();
    }

    // ---------- menus ----------

    // The window that was right-clicked, when it may take focus (All apps): the menu
    // belongs to it, so opening the menu doesn't make that panel close itself.
    nint menuOwner;
    // The click that closed a menu is used up, its release too (so it doesn't reopen it).
    bool swallowUp;

    /// <summary>Opens the glass menu at the pointer; GlassDock's own items go last unless it's an app's menu.</summary>
    void ShowMenu(IReadOnlyList<(string? label, Action? action)> items, bool shellItems)
    {
        var all = new List<(string? label, Action? action)>(items);
        if (shellItems)
        {
            if (all.Count > 0) all.Add((null, null));
            all.Add((Strings.Settings, settings.Open));
            all.Add((null, null));
            all.Add((Strings.Quit, () => running = false));
        }
        // No separators at the ends or twice in a row.
        all = all.Where((item, i) => item.label is not null || (i > 0 && i < all.Count - 1 && all[i - 1].label is not null)).ToList();
        while (all.Count > 0 && all[^1].label is null) all.RemoveAt(all.Count - 1);
        if (all.Count == 0) return;

        Win32.GetCursorPos(out var pt);
        preview.Hide();
        var at = new Vector2(pt.X - monitorRect.Left, pt.Y - monitorRect.Top);
        // From the Dock the menu opens upward, its bottom a little above the Dock, not over it.
        bool fromDock = dockWindow.Rect.Contains(at) && at.Y > dock.MenuTop;
        menu.Open(all, fromDock ? new Vector2(at.X, dock.MenuTop) : at, menuOwner, openUp: fromDock);
        dock.Dirty = true;   // its name label hides while the menu is up
    }

    void CloseMenu(bool giveBackFocus)
    {
        if (!menu.IsOpen) return;
        nint owner = menu.Owner;
        menu.Close();
        if (giveBackFocus && owner != 0) Win32.SetForegroundWindow(owner);
    }

    void Reload()
    {
        try { store.Load(); }
        catch (Exception e) { notices.Enqueue(e.Message); return; }
        ctx.Display?.ApplyColor(store.Config.Color);
        ApplySettings(true);
        ctx.Weather.Refresh();
    }

    // ---------- input ----------

    // ---------- checks from outside ----------

    // A check sent as WM_COPYDATA marked "GDTC" (from a diagnostics script): "tray-right N" opens
    // the tray and right-clicks its entry N as by hand once it has landed; "tray-close" closes it. "explorer PATH" logs
    // whether Explorer can be asked to do something to a file (see FileActions; nothing is done to it). "dots" logs the
    // Dock's icons and which have a running dot (a window, or only a tray icon).
    const long CheckMark = 0x47445443;
    (int Entry, double At)? trayCheck;

    static string? CheckCommand(nint lParam)
    {
        if (System.Runtime.InteropServices.Marshal.ReadInt64(lParam, 0) != CheckMark) return null;
        int size = System.Runtime.InteropServices.Marshal.ReadInt32(lParam, 8);
        nint data = System.Runtime.InteropServices.Marshal.ReadIntPtr(lParam, 16);
        return data == 0 || size <= 0 || size > 512 ? null : System.Runtime.InteropServices.Marshal.PtrToStringUni(data, size / 2);
    }

    void RunCheck(string command)
    {
        Core.Log.Write("check: " + command);
        var words = command.Split(' ');
        if (words[0] == "tray-close") SetPanel(null);
        else if (words[0] == "dots") Core.Log.Write("check: dots " + dock.DescribeDots());
        else if (words[0] == "explorer") _ = Sta.Run(() => { Core.Log.Write("check: explorer names it " + FileActions.Reached(command["explorer ".Length..])); return true; });
        else if (words[0] == "tray-right" && words.Length > 1 && int.TryParse(words[1], out int entry))
        {
            SetPanel("tray");
            trayCheck = (entry, clock.Elapsed.TotalSeconds + 0.9);
        }
    }

    nint? OnMessage(GlassWindow w, uint msg, nint wParam, nint lParam)
    {
        var part = w.Part;
        Vector2 Local() => new(w.Rect.X + Win32.LoWord(lParam), w.Rect.Y + Win32.HiWord(lParam));
        if (msg == 0x004A /* WM_COPYDATA */ && CheckCommand(lParam) is string command) { RunCheck(command); return 1; }
        if (shellHook != 0 && msg == shellHook && w == dockWindow)
        {
            switch ((int)wParam)
            {
                case Win32.HSHELL_FLASH: dock.Alert(lParam); break;
                case Win32.HSHELL_WINDOWACTIVATED or Win32.HSHELL_RUDEAPPACTIVATED: dock.Seen(lParam); break;
            }
            return 0;
        }
        // The ice's window lets every click through to the Dock under it.
        if (msg == 0x0084 /* WM_NCHITTEST */ && part == animals) return -1 /* HTTRANSPARENT */;
        switch (msg)
        {
            case Win32.WM_MOUSEACTIVATE:
                return part.Activatable ? null : Win32.MA_NOACTIVATE;
            case Win32.WM_MOUSEMOVE:
                if (!w.TrackingMouse)
                {
                    var tme = new Win32.TRACKMOUSEEVENT { Size = sizeof(Win32.TRACKMOUSEEVENT), Flags = 0x2 /* TME_LEAVE */, Hwnd = w.Hwnd };
                    Win32.TrackMouseEvent(&tme);
                    w.TrackingMouse = true;
                }
                part.OnPointerMove(Local());
                return 0;
            case Win32.WM_MOUSELEAVE:
                w.TrackingMouse = false;
                part.OnPointerLeave();
                return 0;
            case Win32.WM_LBUTTONDOWN:
                if (menu.IsOpen && part != menu)
                {
                    // Like macOS: a click outside an open menu only closes it.
                    CloseMenu(giveBackFocus: false);
                    swallowUp = true;
                    return 0;
                }
                if (part.OnPointerDown(Local())) { Win32.SetCapture(w.Hwnd); captured = w; }
                return 0;
            case Win32.WM_LBUTTONUP:
                if (captured == w) { captured = null; Win32.ReleaseCapture(); }   // cleared first: this isn't a lost capture
                if (swallowUp) { swallowUp = false; return 0; }
                part.OnPointerUp(Local());
                return 0;
            case 0x0208:   // WM_MBUTTONUP
                part.OnMiddleClick(Local());
                return 0;
            case 0x0204:   // WM_RBUTTONDOWN
                part.OnRightDown(Local());
                return 0;
            case Win32.WM_RBUTTONUP:
                menuOwner = part.Activatable ? w.Hwnd : 0;
                try { part.OnRightClick(Local()); }
                finally { menuOwner = 0; }
                return 0;
            case Win32.WM_MOUSEWHEEL:
                part.OnWheel(new Vector2(Win32.LoWord(lParam) - monitorRect.Left, Win32.HiWord(lParam) - monitorRect.Top), Win32.HiWord(wParam));
                return 0;
            case Win32.WM_KEYDOWN:
                if (part == menu) { if (wParam == 0x1B) CloseMenu(giveBackFocus: true); else menu.OnKey((int)wParam); }
                else if (wParam == 0x1B) { if (part == settings) settings.Close(); else if (part == edgeFolders) part.OnKey(0x1B); else SetPanel(null); }
                else part.OnKey((int)wParam);
                return 0;
            case Win32.WM_CHAR:
                if (wParam != 0x1B) part.OnChar((char)wParam);
                return 0;
            case Win32.WM_ACTIVATE when Win32.LoWord(wParam) == Win32.WA_INACTIVE && part == menu:
                if (menu.IsOpen)
                {
                    // Another window took the keyboard: the menu closes, and when that window
                    // isn't ours, so does the panel the menu came from (as it would have by itself).
                    nint owner = menu.Owner;
                    menu.Close();
                    if (owner != 0 && !windows.Any(x => x.Hwnd == lParam) && windows.FirstOrDefault(x => x.Hwnd == owner)?.Part is { } ownerPart
                        && PanelName(ownerPart) is string ownerPanel && ctx.OpenPanel == ownerPanel)
                        SetPanel(null);
                }
                return null;
            case Win32.WM_ACTIVATE when lParam != 0 && lParam == menuWindow.Hwnd:
                return null;   // our own menu took the keyboard: the panel it belongs to stays open
            case Win32.WM_ACTIVATE when part == edgeFolders:
                if (Win32.LoWord(wParam) == Win32.WA_INACTIVE) edgeFolders.KeyboardLost();   // naming a folder: what's typed is kept
                return null;
            case Win32.WM_ACTIVATE:
                // The tray stays open under a program's own menu (it closes on the next click elsewhere).
                if (Win32.LoWord(wParam) == Win32.WA_INACTIVE && PanelName(part) is string name && ctx.OpenPanel == name && !(part == trayPopup && trayPopup.HandingOff))
                {
                    autoClosed = name;
                    autoClosedAt = clock.Elapsed.TotalSeconds;
                    SetPanel(null);
                }
                return null;
            case AppBar.CallbackMessage:
                if (wParam == 1) ReserveSpace(force: true);                              // ABN_POSCHANGED
                else if (wParam == 2)   // ABN_FULLSCREENAPP: about the window in front now (not Alt+Tab's, nor ours)
                {
                    explorerSaysFullscreen = lParam != 0;
                    nint front = Win32.GetForegroundWindow();
                    string cls = front == 0 ? "" : Win32.ClassName(front);
                    explorerFullscreenWindow = explorerSaysFullscreen && !GlassWindow.IsOurs(front) && !WindowOps.IsShell(cls) && !WindowOps.IsSwitcher(cls) ? front : 0;
                }
                return 0;
            case WM_DROPFILES when part == dock || part == edgeFolders:
            {
                var paths = new List<string>();
                uint count = DragQueryFileW(wParam, 0xFFFFFFFF, null, 0);
                for (uint i = 0; i < count; i++)
                {
                    var buffer = new char[1024];
                    uint n = DragQueryFileW(wParam, i, buffer, (uint)buffer.Length);
                    if (n > 0) paths.Add(new string(buffer, 0, (int)n));
                }
                DragQueryPoint(wParam, out var dropAt);   // in the Dock window
                DragFinish(wParam);
                var at = new Vector2(w.Rect.X + dropAt.X, w.Rect.Y + dropAt.Y);
                if (part == dock) dock.DropFiles(paths, at);
                else edgeFolders.DropFiles(paths, at);
                return 0;
            }
            case WM_CAPTURECHANGED when captured == w && lParam != w.Hwnd:
                captured = null;
                part.OnCaptureLost();
                return 0;
            case Win32.WM_CLOSE:
                return 0;   // ignore Alt+F4 on the shell's own windows
        }
        return null;
    }

    const uint WM_DROPFILES = 0x0233, WM_CAPTURECHANGED = 0x0215;

    /// <summary>
    /// Files dropped from Explorer reach this window. Running as administrator, Windows otherwise stops the drop's
    /// messages from Explorer (an ordinary program) on their way here, and nothing happens on a drop.
    /// </summary>
    static void AcceptDrops(nint hwnd)
    {
        DragAcceptFiles(hwnd, true);
        foreach (uint m in new uint[] { WM_DROPFILES, 0x004A /* WM_COPYDATA */, 0x0049 /* WM_COPYGLOBALDATA */ })
            if (!ChangeWindowMessageFilterEx(hwnd, m, 1 /* MSGFLT_ALLOW */, 0)) Core.Log.Write($"drops: message 0x{m:x} not let through");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] static extern bool ChangeWindowMessageFilterEx(nint hwnd, uint msg, uint action, nint filterStatus);
    [System.Runtime.InteropServices.DllImport("shell32.dll")] static extern void DragAcceptFiles(nint hwnd, bool accept);
    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern uint DragQueryFileW(nint drop, uint index, char[]? file, uint size);
    [System.Runtime.InteropServices.DllImport("shell32.dll")] static extern void DragFinish(nint drop);
    [System.Runtime.InteropServices.DllImport("shell32.dll")] static extern bool DragQueryPoint(nint drop, out Win32.POINT point);

    /// <summary>Lets our windows into screen captures (screenshots) or keeps them out (the glass's own capture).</summary>
    void SetCaptureVisible(bool visible)
    {
        uint affinity = visible ? Win32.WDA_NONE : Win32.WDA_EXCLUDEFROMCAPTURE;
        foreach (var w in windows)
        {
            Win32.SetWindowDisplayAffinity(w.Hwnd, affinity);
            if (w.Part.Companion is var companion and not 0) Win32.SetWindowDisplayAffinity(companion, affinity);
        }
    }

    public void Dispose()
    {
        screenshots.Dispose();
        foreach (var w in windows) w.Hide();
        barSpace.Dispose();
        dockSpace.Dispose();
        if (taskbarHidden) TaskbarHider.Restore();
        DesktopLayer.RestoreIcons();
        WindowOps.ShowAllHidden();
        store.Save();
        foreach (var w in windows) w.Dispose();
        media.Dispose();
        ctx.AudioWatch.Dispose();
        ctx.Display?.Dispose();
        ctx.Stats.Dispose();
        icons.Dispose();
        desktop.Dispose();
        canvas.Dispose();
        renderer.Dispose();
        blur.Dispose();
        capture.Dispose();
        gpu.Dispose();
    }
}
