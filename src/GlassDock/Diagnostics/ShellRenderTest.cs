using System.Numerics;
using System.Text;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using GlassDock.Native;
using GlassDock.Shell;
using GlassDock.Shell.Parts;
using GlassDock.SystemInfo;

namespace GlassDock.Diagnostics;

/// <summary>
/// Renders the shell for the primary monitor offscreen, with live data (taskbar
/// apps and icons, CPU / GPU, audio devices, weather) over the desktop wallpaper,
/// with one panel open, and saves a PNG. No window is shown, nothing is changed,
/// and the screen is not read.
///
/// Usage: GlassDock.exe --render-shell out.png [time|cc|sys|apps|…] [backdrop image instead of the wallpaper]
/// </summary>
public static unsafe class ShellRenderTest
{
    /// <summary>Apps every Windows 11 PC has, for pictures that show nobody's own (":demo"); the first two drawn as running.</summary>
    static List<DockApp> DemoApps()
    {
        const string store = @"shell:AppsFolder\";
        var apps = new List<DockApp>
        {
            new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "File Explorer", true),
            new(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "Microsoft Edge", true),
            new(store + "Microsoft.WindowsStore_8wekyb3d8bbwe!App", "Microsoft Store", true),
            new(store + "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel", "Settings", true),
            new(store + "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "Calculator", true),
            new(store + "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", "Notepad", true),
            new(store + "Microsoft.Paint_8wekyb3d8bbwe!App", "Paint", true),
            new(store + "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", "Terminal", true),
            new(store + "Microsoft.Windows.Photos_8wekyb3d8bbwe!App", "Photos", true),
        };
        // the desktop's own window stands in for theirs: only the running dot is drawn from it
        apps[0].Windows.Add(GetDesktopWindow());
        apps[1].Windows.Add(GetDesktopWindow());
        return apps;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern nint GetDesktopWindow();

    /// <summary>Files and folders every Windows 11 PC has, for the desktop's folders in demo mode (those that are there).</summary>
    static List<DesktopItem> DemoDesktop()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), sys = Path.Combine(win, "System32");
        var items = new List<DesktopItem>();
        void File(string path, string name) { if (System.IO.File.Exists(path)) items.Add(new DesktopItem(path, name, false)); }
        void Folder(string path) { if (Directory.Exists(path)) items.Add(new DesktopItem(path, Path.GetFileName(path), true)); }
        File(Path.Combine(sys, "notepad.exe"), "Notepad");
        File(Path.Combine(sys, "calc.exe"), "Calculator");
        File(Path.Combine(win, "explorer.exe"), "File Explorer");
        File(Path.Combine(sys, "cmd.exe"), "Command Prompt");
        File(Path.Combine(sys, "taskmgr.exe"), "Task Manager");
        Folder(Path.Combine(win, "Web"));
        Folder(Path.Combine(win, "Media"));
        Folder(Path.Combine(win, "Cursors"));
        File(Path.Combine(sys, "license.rtf"), "License.rtf");
        foreach (var n in new[] { 28, 29, 30, 31 }) File(Path.Combine(win, "Web", "Wallpaper", "ThemeC", $"img{n}.jpg"), $"img{n}.jpg");
        File(Path.Combine(win, "Media", "Alarm01.wav"), "Alarm01.wav");
        File(Path.Combine(win, "Media", "Windows Notify.wav"), "Windows Notify.wav");
        return items;
    }

    /// <summary>Apps every Windows 11 PC has, by their English names, for the Launchpad in demo mode.</summary>
    static List<CatalogApp> DemoCatalog() =>
    [
        new("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
        new("Camera", "Microsoft.WindowsCamera_8wekyb3d8bbwe!App"),
        new("Game Bar", "Microsoft.XboxGamingOverlay_8wekyb3d8bbwe!App"),
        new("Get Help", "Microsoft.GetHelp_8wekyb3d8bbwe!App"),
        new("Microsoft Edge", "MSEdge"),
        new("Microsoft Store", "Microsoft.WindowsStore_8wekyb3d8bbwe!App"),
        new("Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"),
        new("Outlook", "Microsoft.OutlookForWindows_8wekyb3d8bbwe!Microsoft.OutlookforWindows"),
        new("Paint", "Microsoft.Paint_8wekyb3d8bbwe!App"),
        new("Photos", "Microsoft.Windows.Photos_8wekyb3d8bbwe!App"),
        new("Settings", "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel"),
        new("Snipping Tool", "Microsoft.ScreenSketch_8wekyb3d8bbwe!App"),
        new("Sticky Notes", "Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe!App"),
        new("Terminal", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App"),
    ];

    public static int Run(string outputPath, string? panel, string? backdropPath = null)
    {
        // pictures for other people are in English (the language is read before anything is drawn)
        if (panel?.EndsWith(":demo") == true) Strings.Language = "en";
        var log = new StringBuilder();
        try
        {
            Win32.SetProcessDpiAwarenessContext(Win32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            float s = Win32.GetDpiForSystem() / 96f;
            nint monitor = Win32.MonitorFromPoint(default, Win32.MONITOR_DEFAULTTOPRIMARY);
            var info = new Win32.MONITORINFOEX { Size = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFOEX>() };
            Win32.GetMonitorInfoW(monitor, ref info);
            int w = info.Monitor.Width, h = info.Monitor.Height;
            // ":laptop" anywhere: as on a small laptop screen, 1366 by 768 at 125%
            if (panel?.Contains(":laptop") == true) { panel = panel.Replace(":laptop", ""); w = 1366; h = 768; s = 1.25f; }
            s = MathF.Min(s, MathF.Min(h / 780f, w / 800f));   // as the shell does (see ShellHost.ScaleFor)
            log.AppendLine($"monitor {w}x{h}, scale {s}, language {Strings.Locale}");

            string wallpaper = Environment.ExpandEnvironmentVariables(@"%APPDATA%\Microsoft\Windows\Themes\TranscodedWallpaper");
            var backdropPixels = ImageFile.LoadCover(backdropPath ?? wallpaper, w, h);

            using var gpu = new Gpu();
            using var backdrop = gpu.CreateRenderTexture(w, h);
            TextureIO.Upload(gpu, backdrop, backdropPixels);
            using var blur = new BlurChain(gpu);
            blur.Run(backdrop.View, w, h);
            var deep = blur.ReadDeep();
            using var target = gpu.CreateRenderTexture(w, h);
            gpu.Context.CopyResource(target.Texture, backdrop.Texture);
            using var canvas = new Canvas(gpu) { Locale = Strings.Locale };
            using var icons = new IconCache(canvas);

            var store = new ConfigStore();
            store.Load();
            var ctx = new ShellContext
            {
                S = s, Width = w, Height = h, Canvas = canvas, Store = store, Icons = icons,
                Weather = new Weather(store), Offscreen = true,
            };
            ctx.Origin = (info.Monitor.Left, info.Monitor.Top);
            ctx.Backdrop.Update(deep, w, h);
            // Dock looks, in memory only: "dock-ice" (a band round the Dock), "dock-ice-slab" (a slab
            // under the icons), "dock-shelf", optionally ":animals:action", e.g. "dock-ice-slab:all:pose-mix"
            // (each animal held in a different moment of slipping), then optionally a run of real frames 20 a
            // second apart, everything moving (":frames40").
            int liveFrames = 0, ticksPerFrame = 1;   // ":frames40:x4": four ticks (0.2 s) between pictures
            float tickTime = 0.05f;   // ":hz60" anywhere after the look: a tick is 1/60 s (frames for a smooth moving picture)
            int cropBottom = 0;       // ":crop440": only the bottom 440 rows of each picture are saved (smaller, faster)
            // ":demo" at the end: pictures to show other people, with nobody's own things in them: the Dock's
            // settings at their defaults, none of the user's own icons, and apps every Windows 11 PC has.
            // ":fresh" at the very end: the settings of a first start, the defaults, in memory only.
            if (panel?.EndsWith(":fresh") == true) { panel = panel[..^":fresh".Length]; store.UseFresh(); }
            bool demo = panel?.EndsWith(":demo") == true;
            if (demo)
            {
                panel = panel![..^":demo".Length];
                store.Config.Dock = new DockSettings();
                store.Config.DockExtras = [];
                store.Config.Desktop = new DesktopSettings();   // the folders' own names, in English
            }
            // ":soft" (before ":demo"): any picture in the soft style, panels and all; ":clear" also see-through,
            // ":digital" with the time in numbers; ":buttons" the soft style's apps on a button each, not in a bar;
            // ":text-clear" / ":text-pink" the Dock's text see-through / in a color of the user's own (these last).
            foreach (var (tag, set) in new (string, Action)[]
            {
                (":text-clear", () => store.Config.Dock.TextColor = "clear"),
                (":text-pink", () => { store.Config.Dock.TextColor = "custom"; store.Config.Dock.TextHue = 335; store.Config.Dock.TextShade = 0.42f; }),
                (":buttons", () => store.Config.Dock.SoftBar = false),
                (":digital", () => store.Config.Appearance.ClockFace = "digital"),
                (":free", () => store.Config.Appearance.StatusPlace = "free"),
                (":clear", () => store.Config.Dock.SoftClear = 0.55f),
                (":soft", () => store.Config.Dock.Style = "soft"),
            })
                if (panel?.EndsWith(tag) == true) { panel = panel[..^tag.Length]; set(); }
            store.Config.Dock.AutoHide = false;   // pictures show the Dock in its place (dock-fall- / dock-rise- move it themselves)
            if (panel?.StartsWith("dock-") == true)
            {
                var look = panel.Split(':');
                store.Config.Dock.Style = look[0] switch
                {
                    "dock-ice" or "dock-ice-slab" => "ice",
                    "dock-soft" => "soft",
                    "dock-line" or "dock-shelf" => "line",
                    "dock-glass" => "glass",
                    _ => store.Config.Dock.Style,   // e.g. "dock-quick": the style as it is
                };
                store.Config.Dock.BottomMargin = Math.Max(store.Config.Dock.BottomMargin, 60);   // room under the Dock for the ice's front
                if (look.Length > 1) store.Config.Dock.Critter = look[1];
                if (look.Length > 2) store.Config.Dock.CritterAction = look[2];
                if (look.Length > 3 && look[3].StartsWith("frames") && int.TryParse(look[3][6..], out int m)) liveFrames = m;
                if (look.Length > 4 && look[4].StartsWith('x') && int.TryParse(look[4][1..], out int x)) ticksPerFrame = Math.Max(1, x);
                foreach (var token in look.Skip(1))
                {
                    if (token.StartsWith("hz") && int.TryParse(token[2..], out int hz) && hz > 0) tickTime = 1f / hz;
                    if (token.StartsWith("crop") && int.TryParse(token[4..], out int rows) && rows > 0) cropBottom = Math.Min(rows, h);
                }
            }
            // "cc-more:frames8": Control Center opening More (or "cc-pickopen" its speakers' list), a picture every 50 ms.
            if (panel?.StartsWith("cc") == true && panel.Split(':') is [var ccName, var ccFrames] && ccFrames.StartsWith("frames") && int.TryParse(ccFrames[6..], out int ccn))
            {
                panel = ccName;
                liveFrames = ccn;
                tickTime = 1f / 60;
                ticksPerFrame = 3;
            }
            ctx.Display = new DisplayControl(monitor, info.Device);
            ctx.WinDisplay = new WindowsDisplay(info.Device);
            ctx.Brightness = new ScreenBrightness(ctx.Display, ctx.WinDisplay);
            ctx.PcBattery = Batteries.Pc();
            ctx.DeviceBatteries = [.. Batteries.Bluetooth(), .. RazerBattery.Read()];
            ctx.Apps = demo ? DemoApps() : TaskbarApps.Read();
            if (demo)
            {
                ctx.ReadCatalog = DemoCatalog;
                ctx.PcBattery = null;
                ctx.DeviceBatteries = [new("demo-mouse", "Mouse", 80, false), new("demo-keyboard", "Keyboard", 100, false)];
                ctx.AudioWatch.UsePlainNames("Speakers", "Microphone");
            }
            ctx.ActiveTitle = ctx.Apps.FirstOrDefault(a => a.Active)?.Name ?? Strings.Desktop;
            ctx.Cursor = new Vector2(w * 0.3f, -200);

            // "edge-<side>-<state>": the desktop's folders as tabs on that edge (left, right, top, bottom), in a
            // state EdgeFolders.Preview knows (rest, pill, fan, open, deep, new, name, hover, menu), e.g. "edge-left-deep".
            string edgeState = "rest";
            if (panel?.StartsWith("edge") == true)
            {
                store.Config.Desktop.Enabled = true;
                store.Config.Desktop.Place = "edge";
                foreach (var token in panel.Split('-').Skip(1))
                    if (token is "left" or "right" or "top" or "bottom") store.Config.Desktop.Edge = token;
                    else edgeState = token;
            }
            if (demo) ctx.DesktopGroups.LoadItems(DemoDesktop(), store.Config.Desktop);   // not the user's own files
            else ctx.DesktopGroups.LoadNow(store.Config.Desktop);
            if (panel == "dock-launch")
            {
                // A one-click launcher of the first two taskbar apps, in memory only.
                var two = TaskbarApps.Read().Take(2).Select(a => a.Shortcut ?? a.Path).ToList();
                store.Config.Dock.Launchers = [new LaunchGroup { Name = "Test", Apps = two }];
            }
            SoftUI.Use(store.Config.Dock);
            var bar = new TopBar(ctx) { Strip = new Box(0, 0, w, TopBar.Height(s)) };
            var dock = new Dock(ctx);
            ctx.DockReserved = dock.ReservedHeight;   // as the shell does: what keeps clear of the Dock
            var parts = new List<ShellPart> { dock, new IceScene(ctx, dock) };   // the ice and its animals have a window of their own, over the Dock
            if (bar.Visible) parts.Insert(0, bar);   // not with the status in the Dock, as on the screen
            if (panel is "dock-folders" or "dock-folders-last")
            {
                // A desktop folder opened from the Dock, with its first folder open too ("-last": the last group).
                var popup = new FolderPopup(ctx);
                dock.Folders = popup;
                dock.Refresh();
                dock.PreviewFolders(last: panel == "dock-folders-last");
                parts.Add(popup);
            }
            using var media = new MediaSession();
            Island? island = null;
            if (panel == "island")
            {
                media.Start();
                island = new Island(ctx, media);
                parts.Insert(1, island);
            }
            ShellPart? open = panel switch
            {
                "time" => new ClockPanel(ctx),
                "cc" or "cc-monitor" or "cc-windows" or "cc-nvidia" or "cc-pick" or "cc-tip" or "cc-more" or "cc-pickopen" => new ControlCenter(ctx),
                "sys" => new SystemPanel(ctx),
                "apps" or "apps-pick" => new Launchpad(ctx),
                "tasks" => new TaskOverview(ctx),
                "settings" or "settings-dock" or "settings-bar" or "settings-docklook" or "settings-desktop" or "settings-general" => new SettingsWindow(ctx),
                "tray" => new TrayPopup(ctx, dock),
                _ when panel?.StartsWith("edge") == true => new EdgeFolders(ctx),
                "dock-quick" => new DockQuick(ctx, dock),
                _ => null,
            };
            ctx.OpenPanel = panel?.StartsWith("settings") == true || panel == "dock-usage" ? null : panel?.StartsWith("cc") == true ? "cc" : panel == "apps-pick" ? "apps" : panel;
            if (open is PanelPart p) p.Open();
            if (open is TrayPopup tp) tp.Open();
            if (open is ControlCenter ccp && panel is "cc-monitor" or "cc-windows" or "cc-nvidia") ccp.ShowTab(panel == "cc-monitor" ? 0 : panel == "cc-windows" ? 1 : 2);
            if (open is ControlCenter ccs && panel is "cc-pick" or "cc-tip") ccs.Preview(panel[3..]);
            if (open is Launchpad lpp && panel == "apps-pick")   // picking, with the first two taskbar apps ticked
                lpp.StartPicking(ctx.Apps.Take(2).Select(a => a.Path), _ => { });
            if (open is Launchpad lp) lp.Open();
            if (open is TaskOverview to) to.Open();
            if (panel == "preview")
            {
                // The first app with windows, previewed over the middle of the Dock.
                var previewApp = ctx.Apps.FirstOrDefault(a => a.Windows.Count > 0);
                var wp = new WindowPreview(ctx);
                ctx.Preview = wp;
                if (previewApp is not null) wp.ShowFor(previewApp, new Box(w / 2f - 28 * s, h - 90 * s, 56 * s, 56 * s));
                ctx.Cursor = new Vector2(w / 2f, h - 62 * s);   // resting on the icon keeps the previews up
                parts.Add(wp);
            }
            if (panel == "menu")
            {
                // A Dock app's menu, opened upward from an icon in the middle of the Dock.
                var cm = new ContextMenu(ctx);
                Action none = () => { };
                cm.Open([(Strings.NewWindow, none), (Strings.ShowInExplorer, none), (null, null),
                    (Strings.RemoveFromDock, none), (Strings.DockSettings, none), (null, null), (Strings.CloseWindows, none)],
                    new Vector2(w / 2f, dock.MenuTop), 0, openUp: true);
                for (int k = 0; k < 3; k++) cm.OnKey(0x28);   // highlight a row (↓ three times)
                parts.Add(cm);
            }
            if (open is SettingsWindow sw) { sw.Open(); if (panel == "settings-dock") sw.ShowSection(SettingsWindow.Page.Dock); if (panel == "settings-bar") sw.ShowSection(SettingsWindow.Page.Time); if (panel == "settings-docklook") sw.ShowSection(SettingsWindow.Page.Dock); if (panel == "settings-desktop") sw.ShowSection(SettingsWindow.Page.Desktop); if (panel == "settings-general") sw.ShowSection(SettingsWindow.Page.General); }
            if (open is EdgeFolders ef)
            {
                ef.Preview(edgeState);
                if (edgeState == "menu" && ef.PreviewCell is { } cell)
                {
                    var cm = new ContextMenu(ctx);
                    ctx.ShowAppMenu = items => cm.Open(items, cell, 0);
                    ef.OnRightClick(cell);
                    for (int k = 0; k < 8; k++) cm.OnKey(0x28);
                    parts.Add(cm);
                }
            }
            if (open is not null) parts.Insert(open is Launchpad or TaskOverview or EdgeFolders ? 0 : parts.Count, open);

            // Let data, icons and animations settle (weather and icons load in the background).
            var until = DateTime.Now.AddSeconds(panel == "time" ? 8 : 5);
            ctx.Stats.Sample();
            using var scratch = gpu.CreateRenderTexture(w, h);
            while (DateTime.Now < until)
            {
                ctx.Weather.Tick();
                icons.Pump();
                foreach (var part in parts) part.Tick(0.05f);   // between frames, like the shell (the ice and its animals draw their pictures here)
                canvas.Begin(scratch.Texture);   // drawing once asks for the icons
                foreach (var part in parts) part.Draw(canvas);
                canvas.End();
                Thread.Sleep(100);
            }
            ctx.Stats.Sample();   // usage over the whole wait, not a 50 ms sliver
            if (island is not null)
            {
                store.Config.Appearance.Island = true;
                island.Preview();
                for (int i = 0; i < 60; i++) island.Tick(0.05f);
                log.AppendLine("media: " + (media.Current is { } np ? $"{np.Title} / {np.Artist} playing {np.Playing} art {np.Art is not null}" : "none"));
            }
            icons.Pump();
            if (panel == "dock-alert" && ctx.Apps.FirstOrDefault(a => a.Windows.Count > 0 && !a.Active) is { } asking)
                dock.Alert(asking.Windows[0]);   // as if it had flashed for attention
            if (panel == "dock-usage")   // the card of programs using too much, as if two did
                ctx.Stats.Programs.Pretend([new("chrome.exe", "Google Chrome", 42, null), new("game.exe", "A game", 33, 71)]);
            foreach (var part in parts) for (int i = 0; i < 40; i++) part.Tick(0.05f);
            if (open is ControlCenter cca && panel is "cc-more" or "cc-pickopen") cca.Preview(panel == "cc-more" ? "more" : "pick");   // then the frames show it opening
            // "dock-fall-150": the hiding Dock 150 ms into its fall; "dock-rise-120": 120 ms after the pointer touched the
            // bottom edge under its middle. ":<animal>:<action>:frames<n>" after it: n more frames 50 ms apart.
            string head = panel?.Split(':')[0] ?? "";
            if (head.StartsWith("dock-fall-") && int.TryParse(head[10..], out int fallMs)) log.AppendLine($"dock fall: all still at {dock.PreviewFall(fallMs / 1000f):0.000} s (-1: still moving)");
            if (head.StartsWith("dock-peek-") && int.TryParse(head[10..], out int peekMs)) dock.PreviewPeek(peekMs / 1000f);
            if (head.StartsWith("dock-rise-") && int.TryParse(head[10..], out int riseMs))
            {
                ctx.Cursor = new Vector2(w / 2f, h - 1);
                dock.PreviewRise(riseMs / 1000f, w / 2f);
            }

            foreach (var a in ctx.Apps)
                log.AppendLine($"app: {a.Name} | pinned {a.Pinned} running {a.Running} active {a.Active}");
            log.AppendLine($"cpu {ctx.Stats.CpuPercent:0.0}%, gpu {ctx.Stats.GpuPercent:0.0}%, gpu temp {ctx.Stats.GpuTemperature}, vram {ctx.Stats.VramUsedGb:0.0}/{ctx.Stats.VramTotalGb:0.0}");
            log.AppendLine("weather: " + string.Join("; ", ctx.Weather.Reports.Select(r => r is null ? "failed" : $"{r.City} {r.Temperature} code {r.Code} aqi {r.UsAqi}")) + $" (here: {ctx.Weather.HereCity})");
            log.AppendLine($"display: ddc brightness {ctx.Display.Brightness} contrast {ctx.Display.Monitor(0x12)} rgb {ctx.Display.Monitor(0x16)}/{ctx.Display.Monitor(0x18)}/{ctx.Display.Monitor(0x1A)}, nvidia {ctx.Display.HasNvidia}, hdr {ctx.WinDisplay.Hdr()}, sdr {ctx.WinDisplay.SdrNits()}, preset {ctx.Display.ColorPreset}, night {NightLight.IsOn()} at {NightLight.Kelvin()}K, look {System.Text.Json.JsonSerializer.Serialize(store.Config.Look)}");
            log.AppendLine($"audio out: {string.Join(", ", ctx.Audio.Devices(Audio.Flow.Render).Select(d => d.Name))}");
            log.AppendLine($"audio in: {string.Join(", ", ctx.Audio.Devices(Audio.Flow.Capture).Select(d => d.Name))}");

            using var renderer = new GlassRenderer(gpu);
            var light = new Vector2(-0.55f, -0.83f);
            if (open is Launchpad lpad) log.AppendLine("launchpad: " + lpad.DebugState);
            int frames = liveFrames;
            for (int frame = 0; frame <= frames; frame++)
            {
                if (liveFrames > 0 && frame > 0) for (int t = 0; t < ticksPerFrame; t++) foreach (var part in parts) part.Tick(tickTime);
                if (frame > 0) gpu.Context.CopyResource(target.Texture, backdrop.Texture);
                foreach (var part in parts)
                {
                    var shapes = new List<GlassShape>();
                    part.CollectGlass(shapes);
                    bool soft = ctx.Soft && part.SoftSurfaces;
                    if (!soft || SoftUI.Clear > 0.01f) renderer.Draw(target.Target, w, h, backdrop.View, w, h, blur, Vector2.Zero, soft ? SoftUI.Frosted(shapes) : shapes.ToArray(), light);
                    canvas.Begin(target.Texture);
                    canvas.Context.Transform = Matrix3x2.Identity;
                    if (soft) SoftUI.Surfaces(canvas, shapes, ctx.S);
                    Widgets.Soft = soft;
                    part.Draw(canvas);
                    Widgets.Soft = false;
                    canvas.End();
                }
                var picture = TextureIO.Download(gpu, target);
                if (cropBottom > 0) picture = new Pixels(picture.Width, cropBottom, picture.Data[((h - cropBottom) * picture.Stride)..]);
                ImageFile.SavePng(frames > 0 ? Path.ChangeExtension(outputPath, null) + $"-{frame:000}.png" : outputPath, picture);
            }
            ctx.Display.Dispose();
            log.AppendLine("ok");
            return 0;
        }
        catch (Exception e)
        {
            log.AppendLine(e.ToString());
            return 1;
        }
        finally
        {
            File.WriteAllText(outputPath + ".log", log.ToString());
        }
    }
}
