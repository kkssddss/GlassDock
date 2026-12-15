using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using GlassDock.Core;
using GlassDock.Native;

namespace GlassDock.Shell;

/// <summary>
/// The box a file's or folder's new name is typed in, over its old one, as in Explorer. Windows' own edit control, so it
/// has what one expects of it: the caret and the selection, Chinese input at the caret, Ctrl+A C X V Z. Enter or a click
/// elsewhere keeps the name, Esc doesn't. One at a time.
/// </summary>
public static unsafe class RenameBox
{
    const string ClassName = "GlassDockRename";
    const uint Accent = 0xE08A2E;   // its frame (blue, as 0x00BBGGRR)
    static nint window, edit, font, frame, before;
    static Action<string?>? done;
    static Box area;

    public static bool IsOpen => window != 0;
    /// <summary>At this point of the screen.</summary>
    public static bool Contains(System.Numerics.Vector2 p) => IsOpen && area.Contains(p);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint SendMessageW(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTextW(nint hwnd, string text);
    [DllImport("user32.dll")] static extern nint SetWindowLongPtrW(nint hwnd, int index, nint value);
    [DllImport("user32.dll")] static extern nint CallWindowProcW(nint proc, nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32.dll")] static extern nint SetFocus(nint hwnd);
    [DllImport("user32.dll")] static extern bool MessageBeep(uint kind);
    [DllImport("gdi32.dll")] static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    static extern nint CreateFontW(int height, int width, int slant, int turn, int weight, uint italic, uint underline, uint strike, uint charset, uint output, uint clip, uint quality, uint pitch, string face);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint hwnd, int which, ref int value, int size);

    /// <param name="at">Where on the screen, in pixels.</param>
    /// <param name="name">The name now.</param>
    /// <param name="select">How much of it, from its start, is selected: the name without its extension.</param>
    /// <param name="scale">How big things are drawn on this screen.</param>
    /// <param name="finished">The name typed, or null when it was left with Esc.</param>
    public static void Open(Box at, string name, int select, float scale, Action<string?> finished)
    {
        Close(keep: true);
        Register();
        int x = (int)at.X, y = (int)at.Y, w = (int)at.W, h = (int)at.H, rim = Math.Max(1, (int)MathF.Round(1.4f * scale));
        done = finished;
        area = at;
        window = Win32.CreateWindowExW(Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST, ClassName, "", Win32.WS_POPUP, x, y, w, h, 0, 0, Win32.GetModuleHandleW(null), 0);
        if (window == 0) { done = null; return; }
        int round = 3;   // a little, where Windows rounds corners
        DwmSetWindowAttribute(window, 33, ref round, 4);
        font = CreateFontW(-(int)MathF.Round(12 * scale), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, Strings.Chinese ? "Microsoft YaHei UI" : "Segoe UI");
        int line = (int)MathF.Round(17 * scale), room = h - 2 * rim;
        // The control has no say in where its one line goes but its top: a white margin above it, itself under that.
        edit = Win32.CreateWindowExW(0, "EDIT", "", 0x50000000 /* a child, showing */ | 0x80 /* scrolls along */, rim, rim + Math.Max(0, (room - line) / 2), w - 2 * rim, Math.Min(line, room), window, 0, Win32.GetModuleHandleW(null), 0);
        SendMessageW(edit, 0x0030 /* WM_SETFONT */, font, 0);
        int margin = (int)(5 * scale);
        SendMessageW(edit, 0x00D3 /* EM_SETMARGINS */, 3, margin | margin << 16);
        SendMessageW(edit, 0x00C5 /* EM_LIMITTEXT */, 240, 0);
        SetWindowTextW(edit, name);
        before = SetWindowLongPtrW(edit, -4, (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint>)&OnEdit);
        Win32.ShowWindow(window, Win32.SW_SHOW);
        if (!Win32.SetForegroundWindow(window) || Win32.GetForegroundWindow() != window)   // the keyboard, for typing
        {
            // Windows lets only the program last clicked take it: ask as part of the one that has it.
            uint front = Win32.GetWindowThreadProcessId(Win32.GetForegroundWindow(), out _), me = Win32.GetCurrentThreadId();
            Win32.AttachThreadInput(me, front, true);
            Win32.SetForegroundWindow(window);
            Win32.AttachThreadInput(me, front, false);
            if (Win32.GetForegroundWindow() != window) Log.Write("rename: the keyboard stays with another window");
        }
        SetFocus(edit);
        SendMessageW(edit, 0x00B1 /* EM_SETSEL */, 0, select);
    }

    public static void Close(bool keep)
    {
        if (window == 0) return;
        var (gone, finished) = (window, done);
        var text = new System.Text.StringBuilder(300);
        Win32.GetWindowTextW(edit, text, text.Capacity);
        window = 0;   // first: going, it loses the keyboard, which closes it too
        done = null;
        Win32.DestroyWindow(gone);
        Win32.DeleteObject(font);
        font = edit = 0;
        try { finished?.Invoke(keep ? text.ToString() : null); }
        catch (Exception e) { Log.Write("rename: " + e.Message); }
    }

    static void Register()
    {
        if (frame != 0) return;
        frame = CreateSolidBrush(Accent);
        fixed (char* name = ClassName)
        {
            var cls = new Win32.WNDCLASSEXW
            {
                Size = sizeof(Win32.WNDCLASSEXW),
                WndProc = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint>)&OnWindow,
                Instance = Win32.GetModuleHandleW(null),
                Cursor = Win32.LoadCursorW(0, 32513),
                ClassName = name,
            };
            Win32.RegisterClassExW(&cls);
        }
    }

    [DllImport("user32.dll")] static extern int FillRect(nint dc, Win32.RECT* area, nint brush);
    [DllImport("gdi32.dll")] static extern nint GetStockObject(int which);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static nint OnWindow(nint hwnd, uint msg, nint w, nint l)
    {
        switch (msg)
        {
            case 0x0014:   // WM_ERASEBKGND: the frame, and white inside it
                Win32.GetClientRect(hwnd, out var all);
                FillRect(w, &all, frame);
                Win32.GetWindowRect(hwnd, out var outer);
                Win32.GetWindowRect(edit, out var inner);
                int rim = Math.Max(1, inner.Left - outer.Left);
                var white = new Win32.RECT { Left = rim, Top = rim, Right = all.Right - rim, Bottom = all.Bottom - rim };
                FillRect(w, &white, GetStockObject(0));
                return 1;
            case 0x0007: SetFocus(edit); return 0;   // WM_SETFOCUS
            case 0x0111 when ((long)w >> 16 & 0xFFFF) == 0x0200 && hwnd == window: Close(keep: true); return 0;   // the keyboard went elsewhere
        }
        return Win32.DefWindowProcW(hwnd, msg, w, l);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static nint OnEdit(nint hwnd, uint msg, nint w, nint l)
    {
        if (msg == Win32.WM_KEYDOWN && w is (0x0D or 0x1B)) { Close(keep: w == 0x0D); return 0; }
        if (msg == Win32.WM_CHAR)
        {
            if (w is 0x0D or 0x1B or 0x09 or 0x7F) return 0;                             // would only beep, or leave a box
            if (w == 0x01) { SendMessageW(hwnd, 0x00B1, 0, -1); return 0; }              // Ctrl+A
            if (w > 31 && "\\/:*?\"<>|".Contains((char)w)) { MessageBeep(0); return 0; }  // not in a name
        }
        return CallWindowProcW(before, hwnd, msg, w, l);
    }
}
