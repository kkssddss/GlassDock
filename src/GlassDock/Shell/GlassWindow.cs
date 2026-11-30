using System.Runtime.InteropServices;
using GlassDock.Graphics;
using GlassDock.Native;

namespace GlassDock.Shell;

/// <summary>
/// A borderless, always-on-top, per-pixel transparent window for one shell part
/// (or, for a part that lives on the desktop, one kept right above the desktop, under
/// every other window). It never appears in screen captures (so the glass never
/// refracts itself) and, unless the part is a popup, never takes focus.
/// </summary>
public sealed unsafe class GlassWindow : IDisposable
{
    static readonly Dictionary<nint, GlassWindow> windows = new();
    static bool registered;
    const string ClassName = "GlassDock.Window";

    public nint Hwnd { get; }
    public ShellPart Part { get; }
    public CompositionSurface Surface { get; private set; } = null!;
    /// <summary>Window rectangle in monitor pixels.</summary>
    public Box Rect { get; private set; }
    public bool Shown { get; private set; }
    public bool TrackingMouse { get; set; }
    /// <summary>Where the rim light comes from (radians), kept between frames; NaN until first drawn.</summary>
    public float LightAngle { get; set; } = float.NaN;

    public static Func<GlassWindow, uint, nint, nint, nint?>? Handler { get; set; }

    /// <summary>
    /// While another program's menu is open, GlassDock's windows keep their place in the
    /// z-order: moving or raising one would put it in front of the menu.
    /// </summary>
    public static bool HoldZOrder { get; set; }

    public GlassWindow(Gpu gpu, ShellPart part, (int X, int Y) monitorOrigin)
    {
        Part = part;
        Register();
        uint ex = Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOREDIRECTIONBITMAP;
        if (!part.OnDesktop) ex |= Win32.WS_EX_TOPMOST;
        if (!part.Activatable) ex |= Win32.WS_EX_NOACTIVATE;
        Hwnd = Win32.CreateWindowExW(ex, ClassName, "GlassDock", Win32.WS_POPUP, 0, 0, 1, 1, 0, 0, Win32.GetModuleHandleW(null), 0);
        if (Hwnd == 0) throw new InvalidOperationException("CreateWindowEx failed: " + Marshal.GetLastPInvokeError());
        windows[Hwnd] = this;
        Win32.SetWindowDisplayAffinity(Hwnd, Win32.WDA_EXCLUDEFROMCAPTURE);
        Surface = new CompositionSurface(gpu, Hwnd, 1, 1);
        origin = monitorOrigin;
    }

    readonly (int X, int Y) origin;

    static void Register()
    {
        if (registered) return;
        registered = true;
        fixed (char* name = ClassName)
        {
            var wc = new Win32.WNDCLASSEXW
            {
                Size = sizeof(Win32.WNDCLASSEXW),
                WndProc = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&WndProc,
                Instance = Win32.GetModuleHandleW(null),
                Cursor = Win32.LoadCursorW(0, Win32.IDC_ARROW),
                ClassName = name,
            };
            Win32.RegisterClassExW(&wc);
        }
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (windows.TryGetValue(hwnd, out var w) && Handler?.Invoke(w, msg, wParam, lParam) is nint result)
                return result;
        }
        catch (Exception e) { Core.Log.Write("wndproc: " + e); }
        return Win32.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    /// <summary>
    /// Moves / resizes the window to the part's bounds and updates the click-through region.
    /// Returns true when the window moved, which also changes its place in the z-order.
    /// </summary>
    public bool Place(Box rect)
    {
        int x = (int)MathF.Floor(rect.X), y = (int)MathF.Floor(rect.Y);
        int w = (int)MathF.Ceiling(rect.Right) - x, h = (int)MathF.Ceiling(rect.Bottom) - y;
        var snapped = new Box(x, y, w, h);
        bool moved = snapped != Rect;
        if (moved)
        {
            Rect = snapped;
            Surface.Resize(w, h);
            if (Part.OnDesktop)
            {
                nint after = DesktopLayer.InsertAfter(Hwnd);
                Win32.SetWindowPos(Hwnd, after, origin.X + x, origin.Y + y, w, h, Win32.SWP_NOACTIVATE | (after == 0 ? Win32.SWP_NOZORDER : 0));
            }
            else Win32.SetWindowPos(Hwnd, Win32.HWND_TOPMOST, origin.X + x, origin.Y + y, w, h, Win32.SWP_NOACTIVATE | (HoldZOrder ? Win32.SWP_NOZORDER : 0));
            lastAreas = [];
        }
        UpdateRegion();
        return moved;
    }

    /// <summary>Puts the window on top of the other always-on-top windows (a desktop part: right above the desktop).</summary>
    public void Raise()
    {
        if (!Part.OnDesktop)
        {
            if (!HoldZOrder) Win32.SetWindowPos(Hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            return;
        }
        nint after = DesktopLayer.InsertAfter(Hwnd);
        if (after != 0) Win32.SetWindowPos(Hwnd, after, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }

    List<Box> lastAreas = [];
    long lastRegionTicks;

    /// <summary>
    /// Updates which parts of the window take clicks. Changing a window region is
    /// expensive, so areas are snapped to an 8-pixel grid and updated at most 20
    /// times a second (the last change always lands on a later frame).
    /// </summary>
    void UpdateRegion()
    {
        static float Down(float v) => MathF.Floor(v / 8) * 8;
        static float Up(float v) => MathF.Ceiling(v / 8) * 8;
        var areas = Part.HitAreas.Select(a => new Box(Down(a.X), Down(a.Y), Up(a.Right) - Down(a.X), Up(a.Bottom) - Down(a.Y))).ToList();
        if (areas.SequenceEqual(lastAreas)) return;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (lastAreas.Count > 0 && !Part.QuickRegion && (now - lastRegionTicks) * 1000 / System.Diagnostics.Stopwatch.Frequency < 50) return;
        lastRegionTicks = now;
        lastAreas = areas;
        nint region = Win32.CreateRectRgn(0, 0, 0, 0);
        foreach (var a in areas)
        {
            nint r = Win32.CreateRectRgn((int)(a.X - Rect.X), (int)(a.Y - Rect.Y), (int)(a.Right - Rect.X), (int)(a.Bottom - Rect.Y));
            Win32.CombineRgn(region, region, r, Win32.RGN_OR);
            Win32.DeleteObject(r);
        }
        Win32.SetWindowRgn(Hwnd, region, false);   // the window owns the region from here on
    }
    /// <summary>Shows the window; returns true when it wasn't on screen before.</summary>
    public bool Show(bool activate)
    {
        bool appeared = !Shown;
        if (appeared)
        {
            Win32.ShowWindow(Hwnd, activate ? Win32.SW_SHOW : Win32.SW_SHOWNOACTIVATE);
            Shown = true;
            if (Part.OnDesktop) Raise();   // showing put it on top of the other windows: back down to the desktop
        }
        if (activate) Win32.SetForegroundWindow(Hwnd);
        return appeared;
    }

    public void Hide()
    {
        if (!Shown) return;
        Win32.ShowWindow(Hwnd, Win32.SW_HIDE);
        Shown = false;
        // A hidden window gives its picture's memory back (a full-screen page holds tens of MB of
        // it on the graphics card); the next Place sizes it again.
        Surface.Resize(1, 1);
        Rect = default;
    }

    public static bool IsOurs(nint hwnd) => windows.ContainsKey(hwnd);

    /// <summary>The window a part is drawn in (0 when it has none).</summary>
    public static nint HwndOf(ShellPart part) => windows.Values.FirstOrDefault(w => w.Part == part)?.Hwnd ?? 0;

    public void Dispose()
    {
        Surface.Dispose();
        windows.Remove(Hwnd);
        Win32.DestroyWindow(Hwnd);
    }
}
