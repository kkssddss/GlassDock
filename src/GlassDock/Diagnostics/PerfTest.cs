using System.Diagnostics;
using System.Numerics;
using System.Text;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using GlassDock.Native;
using GlassDock.Shell;
using GlassDock.Shell.Parts;
using GlassDock.SystemInfo;
using Vortice.Direct3D11;

namespace GlassDock.Diagnostics;

/// <summary>
/// Measures how long each part takes to render (glass pass, text and icons, and the
/// GPU finishing), offscreen, plus the background data refreshes.
///
/// Usage: GlassDock.exe --perf-test out.txt
/// </summary>
public static unsafe class PerfTest
{
    public static int Run(string outputPath)
    {
        var log = new StringBuilder();
        try
        {
            Win32.SetProcessDpiAwarenessContext(Win32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            float s = Win32.GetDpiForSystem() / 96f;
            nint monitor = Win32.MonitorFromPoint(default, Win32.MONITOR_DEFAULTTOPRIMARY);
            var info = new Win32.MONITORINFOEX { Size = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFOEX>() };
            Win32.GetMonitorInfoW(monitor, ref info);
            int w = info.Monitor.Width, h = info.Monitor.Height;

            using var gpu = new Gpu();
            using var desktop = gpu.CreateRenderTexture(w, h);
            using var blur = new BlurChain(gpu);
            using var renderer = new GlassRenderer(gpu);
            using var canvas = new Canvas(gpu) { Locale = Strings.Locale };
            using var icons = new IconCache(canvas);
            var store = new ConfigStore();
            store.Load();
            var ctx = new ShellContext
            {
                S = s, Width = w, Height = h, Canvas = canvas, Store = store, Icons = icons,
                Weather = new Weather(store),
            };
            using var query = gpu.Device.CreateQuery(new QueryDescription(QueryType.Event));

            void WaitGpu()
            {
                gpu.Context.End(query);
                while (!gpu.Context.IsDataAvailable(query)) { }
            }

            double Time(Action a, int n = 50)
            {
                a(); WaitGpu();
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < n; i++) a();
                WaitGpu();
                return sw.Elapsed.TotalMilliseconds / n;
            }

            var sw0 = Stopwatch.StartNew();
            var apps = TaskbarApps.Read();
            log.AppendLine($"TaskbarApps.Read: {sw0.Elapsed.TotalMilliseconds:0.0} ms ({apps.Count} apps)");
            ctx.Apps = apps;
            sw0.Restart(); ctx.Stats.Sample(); log.AppendLine($"Stats.Sample: {sw0.Elapsed.TotalMilliseconds:0.0} ms");
            sw0.Restart(); Privacy.InUse("microphone"); log.AppendLine($"Privacy check: {sw0.Elapsed.TotalMilliseconds:0.0} ms");
            sw0.Restart(); ctx.Audio.Get(Audio.Flow.Render); ctx.Audio.DefaultId(Audio.Flow.Render); log.AppendLine($"Volume poll: {sw0.Elapsed.TotalMilliseconds:0.0} ms");

            log.AppendLine($"blur chain (full screen {w}x{h}): {Time(() => blur.Run(desktop.View, w, h)):0.00} ms");

            var media = new MediaSession();
            var settings = new SettingsWindow(ctx);
            settings.Open();
            settings.ShowSection(SettingsWindow.Page.Dock);
            var cc = new ControlCenter(ctx);
            cc.Open();
            var parts = new (string name, ShellPart part)[]
            {
                ("top bar", new TopBar(ctx) { Strip = new Box(0, 0, w, TopBar.Height(s)) }),
                ("dock", new Dock(ctx)),
                ("island", new Island(ctx, media)),
                ("settings", settings),
                ("control center", cc),
            };
            // settle icons and animations
            for (int i = 0; i < 40; i++)
            {
                icons.Pump();
                foreach (var (_, p) in parts) p.Tick(0.05f);
                Thread.Sleep(50);
            }
            icons.Pump();

            void Measure(string name, ShellPart part)
            {
                var b = part.Bounds;
                int bw = Math.Max(1, (int)b.W), bh = Math.Max(1, (int)b.H);
                using var target = gpu.CreateRenderTexture(bw, bh);
                var shapes = new List<GlassShape>();
                double glass = Time(() =>
                {
                    shapes.Clear();
                    part.CollectGlass(shapes);
                    var local = shapes.Select(sh => { sh.Rect.X -= b.X; sh.Rect.Y -= b.Y; return sh; }).ToArray();
                    renderer.Draw(target.Target, bw, bh, desktop.View, w, h, blur, new Vector2(b.X, b.Y), local, new Vector2(-0.5f, -0.8f));
                });
                double content = Time(() =>
                {
                    canvas.Begin(target.Texture);
                    canvas.Context.Transform = Matrix3x2.CreateTranslation(-b.X, -b.Y);
                    part.Draw(canvas);
                    canvas.End();
                });
                double tick = Time(() => part.Tick(1 / 144f), 200);
                log.AppendLine($"{name,-15} {bw}x{bh}: glass {glass:0.00} ms, text+icons {content:0.00} ms, tick {tick:0.000} ms");
            }
            foreach (var (name, part) in parts) Measure(name, part);
            // The Dock 0.4 s into falling off the screen: every icon in flight, turned.
            var falling = (Dock)parts[1].part;
            falling.PreviewFall(0.4f);
            Measure("dock falling", falling);

            // The Dock's scene in a window of its own: the ice with its animals.
            {
                store.Config.Dock.Style = "ice";
                var sceneDock = new Dock(ctx);
                ShellPart scene = new IceScene(ctx, sceneDock);
                for (int i = 0; i < 40; i++) { sceneDock.Tick(0.05f); scene.Tick(0.05f); }
                Measure("ice scene", scene);
                // The penguin curled up and rolling (drawn every frame the screen shows while it rolls).
                store.Config.Dock.Critter = "penguin";
                store.Config.Dock.CritterAction = "pose-ball";
                for (int i = 0; i < 4; i++) { sceneDock.Tick(0.05f); scene.Tick(0.05f); }
                Measure("penguin rolling", scene);
            }
            media.Dispose();
            return 0;
        }
        catch (Exception e)
        {
            log.AppendLine(e.ToString());
            return 1;
        }
        finally
        {
            File.WriteAllText(outputPath, log.ToString());
        }
    }
}
