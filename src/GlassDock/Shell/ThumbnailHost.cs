using System.Runtime.InteropServices;
using GlassDock.Native;

namespace GlassDock.Shell;

/// <summary>
/// Live pictures of other windows (DWM thumbnails), drawn by Windows itself on a
/// window of their own that sits just above the GlassDock page showing them. The
/// page's own glass would otherwise cover them. The host lets every click through to
/// the page underneath (same thread, HTTRANSPARENT), and it only covers the page's
/// rectangle, so it never swallows clicks meant for other apps.
/// </summary>
public sealed unsafe class ThumbnailHost
{
    readonly (int X, int Y) origin;
    nint hwnd;
    bool shown;
    Box rect;

    readonly bool capturable;

    /// <param name="capturable">Shows in screen captures (the wallpaper under Task view: the glass around it should refract it).</param>
    public ThumbnailHost((int X, int Y) monitorOrigin, bool capturable = false)
    {
        origin = monitorOrigin;
        this.capturable = capturable;
    }

    public nint Hwnd => hwnd;

    /// <summary>Covers <paramref name="area"/> (monitor pixels) and shows the host.</summary>
    public void Show(Box area)
    {
        Ensure();
        if (hwnd == 0) return;
        if (area != rect || !shown)
        {
            rect = area;
            Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST, origin.X + (int)area.X, origin.Y + (int)area.Y, (int)area.W, (int)area.H, Win32.SWP_NOACTIVATE);
        }
        if (!shown) { Win32.ShowWindow(hwnd, Win32.SW_SHOWNOACTIVATE); shown = true; }
    }

    public void Hide()
    {
        if (hwnd != 0 && shown) Win32.ShowWindow(hwnd, Win32.SW_HIDE);
        shown = false;
    }

    /// <summary>A thumbnail of <paramref name="source"/>, or 0 when Windows won't give one.</summary>
    public nint Register(nint source)
    {
        Ensure();
        return hwnd != 0 && DwmRegisterThumbnail(hwnd, source, out nint thumb) == 0 ? thumb : 0;
    }

    public static void Unregister(nint thumb)
    {
        if (thumb != 0) DwmUnregisterThumbnail(thumb);
    }

    /// <summary>Puts the thumbnail at <paramref name="dest"/> (monitor pixels), showing <paramref name="source"/> of the window (all of it when null).</summary>
    public void Place(nint thumb, Box dest, float opacity, Win32.RECT? source = null)
    {
        if (thumb == 0) return;
        var props = new Properties
        {
            Flags = 0x1u | 0x4u | 0x8u | (source is null ? 0u : 0x2u),   // destination, opacity, visible, source rectangle
            SourceLeft = source?.Left ?? 0, SourceTop = source?.Top ?? 0, SourceRight = source?.Right ?? 0, SourceBottom = source?.Bottom ?? 0,
            Left = (int)MathF.Round(dest.X - rect.X), Top = (int)MathF.Round(dest.Y - rect.Y),
            Right = (int)MathF.Round(dest.Right - rect.X), Bottom = (int)MathF.Round(dest.Bottom - rect.Y),
            Opacity = (byte)(255 * Math.Clamp(opacity, 0, 1)),
            Visible = opacity > 0.01f ? 1 : 0,
        };
        DwmUpdateThumbnailProperties(thumb, ref props);
    }

    /// <summary>The source window's size as the thumbnail sees it.</summary>
    public static (int W, int H)? SourceSize(nint thumb) =>
        thumb != 0 && DwmQueryThumbnailSourceSize(thumb, out var size) == 0 && size.X > 0 && size.Y > 0 ? (size.X, size.Y) : null;

    void Ensure()
    {
        if (hwnd != 0) return;
        const string cls = "GlassDock.Thumbnails";
        fixed (char* name = cls)
        {
            var wc = new Win32.WNDCLASSEXW
            {
                Size = sizeof(Win32.WNDCLASSEXW),
                WndProc = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&HostProc,
                Instance = Win32.GetModuleHandleW(null),
                ClassName = name,
            };
            Win32.RegisterClassExW(&wc);   // fails harmlessly for the second host
        }
        hwnd = Win32.CreateWindowExW(Win32.WS_EX_TOPMOST | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_NOREDIRECTIONBITMAP,
            cls, "GlassDock", Win32.WS_POPUP, 0, 0, 1, 1, 0, 0, Win32.GetModuleHandleW(null), 0);
        if (hwnd != 0 && !capturable) Win32.SetWindowDisplayAffinity(hwnd, Win32.WDA_EXCLUDEFROMCAPTURE);
    }

    [UnmanagedCallersOnly]
    static nint HostProc(nint hwnd, uint msg, nint wParam, nint lParam) => msg switch
    {
        0x0084 => -1,                       // WM_NCHITTEST → HTTRANSPARENT: the page underneath gets the mouse
        Win32.WM_MOUSEACTIVATE => Win32.MA_NOACTIVATE,
        _ => Win32.DefWindowProcW(hwnd, msg, wParam, lParam),
    };

    [StructLayout(LayoutKind.Sequential)]
    struct Properties
    {
        public uint Flags;
        public int Left, Top, Right, Bottom;
        public int SourceLeft, SourceTop, SourceRight, SourceBottom;
        public byte Opacity;
        public int Visible;
        public int SourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(nint thumbnail);
    [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref Properties properties);
    [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out Win32.POINT size);
}
