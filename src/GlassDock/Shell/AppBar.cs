using GlassDock.Native;

namespace GlassDock.Shell;

/// <summary>
/// Reserves a strip at the top or bottom of the screen, so maximized windows
/// stop at the top bar and the Dock instead of sliding under them.
/// </summary>
public sealed unsafe class AppBar : IDisposable
{
    public const uint CallbackMessage = Win32.WM_APP + 1;
    readonly nint hwnd;
    readonly uint edge;
    bool registered;
    Win32.RECT? granted;

    public AppBar(nint hwnd, bool top)
    {
        this.hwnd = hwnd;
        edge = top ? Win32.ABE_TOP : Win32.ABE_BOTTOM;
        var d = Data();
        d.CallbackMessage = CallbackMessage;
        registered = Win32.SHAppBarMessage(Win32.ABM_NEW, &d) != 0;
        Core.Log.Write($"app bar ({(top ? "top" : "bottom")}): registered {registered}");
    }

    Win32.APPBARDATA Data() => new() { Size = sizeof(Win32.APPBARDATA), Hwnd = hwnd, Edge = edge };

    /// <summary>Reserves <paramref name="thickness"/> pixels along the edge; returns the strip Windows granted (screen pixels).</summary>
    public Win32.RECT Reserve(Win32.RECT monitor, int thickness)
    {
        var d = Data();
        d.Rect = monitor;
        if (edge == Win32.ABE_TOP) d.Rect.Bottom = monitor.Top + thickness;
        else d.Rect.Top = monitor.Bottom - thickness;
        if (!registered) return d.Rect;
        Win32.SHAppBarMessage(Win32.ABM_QUERYPOS, &d);
        if (edge == Win32.ABE_TOP) d.Rect.Bottom = d.Rect.Top + thickness;
        else d.Rect.Top = d.Rect.Bottom - thickness;
        // Unchanged: no new position. Setting one tells the other app bars (ours too), which ask
        // again, and the two of ours would answer each other back and forth.
        if (granted is { } g && (g.Left, g.Top, g.Right, g.Bottom) == (d.Rect.Left, d.Rect.Top, d.Rect.Right, d.Rect.Bottom)) return d.Rect;
        Win32.SHAppBarMessage(Win32.ABM_SETPOS, &d);
        granted = d.Rect;
        Core.Log.Write($"app bar ({(edge == Win32.ABE_TOP ? "top" : "bottom")}): {thickness} px asked, granted {d.Rect.Left},{d.Rect.Top}-{d.Rect.Right},{d.Rect.Bottom}");
        return d.Rect;
    }

    public void Dispose()
    {
        if (!registered) return;
        var d = Data();
        Win32.SHAppBarMessage(Win32.ABM_REMOVE, &d);
        registered = false;
    }
}
