using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using GlassDock.Graphics;
using GlassDock.Native;

namespace GlassDock.Diagnostics;

/// <summary>
/// Shows one Dock-shaped piece of glass at the bottom of the primary monitor for a
/// few seconds, refracting the live desktop behind it. The window ignores the mouse
/// (clicks go through) and closes itself. The light follows the mouse pointer.
/// Writes a log, the last rendered frame and the raw captured backdrop to outDir;
/// if the backdrop shows the glass itself, capture exclusion is not working.
///
/// Usage: GlassDock.exe --live-test outDir [seconds]
/// </summary>
public static unsafe class LiveTest
{
    static bool destroyed;

    [UnmanagedCallersOnly]
    static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == Win32.WM_DESTROY)
            destroyed = true;
        return Win32.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    public static int Run(string outDir, int seconds)
    {
        Directory.CreateDirectory(outDir);
        var log = new StringBuilder();
        nint hwnd = 0;
        try
        {
            Win32.SetProcessDpiAwarenessContext(Win32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            float s = Win32.GetDpiForSystem() / 96f;
            nint monitor = Win32.MonitorFromPoint(default, Win32.MONITOR_DEFAULTTOPRIMARY);
            Win32.MONITORINFO mi = default;
            mi.Size = sizeof(Win32.MONITORINFO);
            Win32.GetMonitorInfoW(monitor, &mi);

            int w = (int)(1000 * s), h = (int)(170 * s);
            int x = mi.Work.Left + (mi.Work.Width - w) / 2;
            int y = mi.Work.Bottom - h - (int)(8 * s);
            log.AppendLine($"scale {s}, monitor {mi.Monitor.Width}x{mi.Monitor.Height}, window {w}x{h} at {x},{y}");

            fixed (char* className = "GlassDock.LiveTest")
            {
                var wc = new Win32.WNDCLASSEXW
                {
                    Size = sizeof(Win32.WNDCLASSEXW),
                    WndProc = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&WndProc,
                    Instance = Win32.GetModuleHandleW(null),
                    ClassName = className,
                };
                Win32.RegisterClassExW(&wc);
            }
            hwnd = Win32.CreateWindowExW(
                Win32.WS_EX_TOPMOST | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED
                | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_NOREDIRECTIONBITMAP,
                "GlassDock.LiveTest", "GlassDock live test", Win32.WS_POPUP, x, y, w, h, 0, 0, Win32.GetModuleHandleW(null), 0);
            if (hwnd == 0)
                throw new InvalidOperationException("CreateWindowEx failed: " + Marshal.GetLastPInvokeError());
            Win32.SetLayeredWindowAttributes(hwnd, 0, 255, Win32.LWA_ALPHA);
            bool excluded = Win32.SetWindowDisplayAffinity(hwnd, Win32.WDA_EXCLUDEFROMCAPTURE);
            Win32.GetWindowDisplayAffinity(hwnd, out uint affinity);
            log.AppendLine($"exclude from capture: {excluded} (affinity 0x{affinity:X})");

            using var gpu = new Gpu();
            using var surface = new CompositionSurface(gpu, hwnd, w, h);
            using var capture = new DesktopCapture(gpu, monitor);
            using var blur = new BlurChain(gpu);
            using var renderer = new GlassRenderer(gpu);

            // The backdrop covers the window plus a margin, so the rim can bend in
            // pixels from just outside the glass.
            int margin = (int)(40 * s);
            int bw = w + 2 * margin, bh = h + 2 * margin;
            using var backdrop = gpu.CreateRenderTexture(bw, bh);
            var origin = new Vector2(margin, margin);

            var dockRect = new Vector4(50 * s, 52 * s, 900 * s, 96 * s);
            GlassShape[] shapes = [GlassShape.Create(dockRect.X, dockRect.Y, dockRect.Z, dockRect.W, 34 * s, GlassStyle.Clear(s))];
            var dockCenter = new Vector2(x + dockRect.X + dockRect.Z / 2, y + dockRect.Y + dockRect.W / 2);

            Win32.ShowWindow(hwnd, Win32.SW_SHOWNOACTIVATE);

            var clock = Stopwatch.StartNew();
            long frames = 0, renderTicks = 0;
            Win32.MSG msg;
            while (!destroyed && clock.Elapsed.TotalSeconds < seconds)
            {
                while (Win32.PeekMessageW(&msg, 0, 0, 0, Win32.PM_REMOVE))
                {
                    Win32.TranslateMessage(&msg);
                    Win32.DispatchMessageW(&msg);
                }

                bool fresh = capture.TryCopy(backdrop, x - margin, y - margin, 4);
                if (capture.FramesCaptured == 0)
                    continue;

                long t0 = Stopwatch.GetTimestamp();
                if (fresh)
                    blur.Run(backdrop.View, bw, bh);

                Win32.GetCursorPos(out var cursor);
                var toCursor = new Vector2(cursor.X, cursor.Y) - dockCenter;
                var light = toCursor.LengthSquared() > 1 ? Vector2.Normalize(toCursor) : new Vector2(-0.55f, -0.83f);

                var (_, rtv) = surface.BeginFrame();
                renderer.Draw(rtv, w, h, backdrop.View, bw, bh, blur, origin, shapes, light);
                surface.Present(true);
                renderTicks += Stopwatch.GetTimestamp() - t0;
                frames++;
            }

            double secs = clock.Elapsed.TotalSeconds;
            log.AppendLine($"frames {frames} in {secs:F1} s ({frames / secs:F0} fps), desktop images {capture.FramesCaptured}, " +
                           $"avg CPU-side render {renderTicks * 1000.0 / Stopwatch.Frequency / Math.Max(1, frames):F2} ms");

            // Save what the last frame looked like, composited over its backdrop.
            using var still = gpu.CreateRenderTexture(w, h);
            gpu.Context.CopySubresourceRegion(still.Texture, 0, 0, 0, 0, backdrop.Texture, 0,
                new Vortice.Mathematics.Box(margin, margin, 0, margin + w, margin + h, 1));
            renderer.Draw(still.Target, w, h, backdrop.View, bw, bh, blur, origin, shapes, new Vector2(-0.55f, -0.83f));
            ImageFile.SavePng(Path.Combine(outDir, "live-frame.png"), TextureIO.Download(gpu, still));
            ImageFile.SavePng(Path.Combine(outDir, "live-backdrop.png"), TextureIO.Download(gpu, backdrop));
            return 0;
        }
        catch (Exception e)
        {
            log.AppendLine(e.ToString());
            return 1;
        }
        finally
        {
            if (hwnd != 0)
                Win32.DestroyWindow(hwnd);
            File.WriteAllText(Path.Combine(outDir, "live-test.log"), log.ToString());
        }
    }
}
