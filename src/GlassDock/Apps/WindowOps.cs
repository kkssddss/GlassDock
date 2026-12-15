using System.Diagnostics;
using GlassDock.Native;

namespace GlassDock.Apps;

/// <summary>Finding, showing, hiding, focusing and clicking other apps' windows.</summary>
public static unsafe class WindowOps
{
    public static readonly bool SelfElevated = Environment.IsPrivilegedProcess;

    /// <summary>Process ids whose executable name (without .exe) is one of the names.</summary>
    public static HashSet<uint> Pids(string[] names)
    {
        var set = new HashSet<uint>();
        if (names.Length == 0) return set;
        foreach (var p in Process.GetProcesses())
        {
            if (names.Any(n => n.Equals(p.ProcessName, StringComparison.OrdinalIgnoreCase)))
                set.Add((uint)p.Id);
            p.Dispose();
        }
        return set;
    }

    public static bool IsRunning(string[] names) => Pids(names).Count > 0;

    /// <summary>True when the process runs elevated (or we cannot even look at it).</summary>
    public static bool IsElevated(uint pid)
    {
        nint h = Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == 0) return true;
        try
        {
            if (!Win32.OpenProcessToken(h, 0x8 /* TOKEN_QUERY */, out nint token)) return true;
            int elevated = 0;
            Win32.GetTokenInformation(token, 20 /* TokenElevation */, &elevated, 4, out _);
            Win32.CloseHandle(token);
            return elevated != 0;
        }
        finally { Win32.CloseHandle(h); }
    }

    /// <summary>
    /// A top-level window with a taskbar button, by the taskbar's own rule: visible and not cloaked (another
    /// desktop's, a Store app's put away), and either marked for the taskbar (WS_EX_APPWINDOW, owned or not) or
    /// neither owned by another window nor a tool window. Its title doesn't count: the taskbar gives an untitled
    /// one a button too (the Dock used to leave those out, and an owned window marked for the taskbar).
    /// Hidden ones (<paramref name="requireVisible"/> false: a tray program's closed window) need a title, so
    /// helper windows are left out.
    /// </summary>
    public static bool IsAppWindow(nint h, bool requireVisible)
    {
        if (requireVisible && !Win32.IsWindowVisible(h)) return false;
        long ex = Win32.GetWindowLongPtrW(h, Win32.GWL_EXSTYLE);
        if ((ex & Win32.WS_EX_APPWINDOW) == 0 && (Win32.GetWindow(h, Win32.GW_OWNER) != 0 || (ex & Win32.WS_EX_TOOLWINDOW) != 0)) return false;
        if (!requireVisible && Win32.GetWindowTextLengthW(h) == 0) return false;
        if (requireVisible && Win32.DwmGetWindowAttribute(h, Win32.DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return false;
        return true;
    }

    public static List<nint> AppWindows(HashSet<uint> pids, string? title = null, bool visible = true)
    {
        var result = new List<nint>();
        if (pids.Count == 0) return result;
        Win32.EnumWindows((h, _) =>
        {
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (!pids.Contains(pid) || !IsAppWindow(h, visible)) return true;
            if (title is not null && !Win32.WindowText(h).Contains(title, StringComparison.OrdinalIgnoreCase)) return true;
            if (!visible)
            {
                Win32.GetWindowRect(h, out var r);
                if (r.Width < 120 || r.Height < 80) return true;   // skip tiny helper windows
                // A hidden helper (WeChat's tray message window is bigger than its main window)
                // can't be minimized; a real app window can.
                if ((Win32.GetWindowLongPtrW(h, -16 /* GWL_STYLE */) & 0x20000 /* WS_MINIMIZEBOX */) == 0) return true;
            }
            result.Add(h);
            return true;
        }, 0);
        return result;
    }

    /// <summary>The largest window of the processes.</summary>
    public static nint MainWindow(HashSet<uint> pids, string? title = null, bool visible = true)
    {
        nint best = 0;
        long bestArea = 0;
        foreach (var h in AppWindows(pids, title, visible))
        {
            Win32.GetWindowRect(h, out var r);
            long area = (long)r.Width * r.Height;
            if (area > bestArea) { bestArea = area; best = h; }
        }
        return best;
    }

    // ---- hide / show (hidden windows also leave the taskbar) ----

    static readonly object hiddenLock = new();
    static readonly Dictionary<nint, string> hidden = new();

    public static int Hide(string[] names, HashSet<uint> pids)
    {
        int n = 0;
        foreach (var h in AppWindows(pids))
        {
            Win32.ShowWindow(h, Win32.SW_HIDE);
            lock (hiddenLock) hidden[h] = names.Length > 0 ? names[0].ToLowerInvariant() : "";
            n++;
        }
        return n;
    }

    public static bool HasHidden(string[] names)
    {
        lock (hiddenLock)
            return hidden.Any(kv => Win32.IsWindow(kv.Key) && names.Any(x => x.Equals(kv.Value, StringComparison.OrdinalIgnoreCase)));
    }

    public static int Show(string[] names, HashSet<uint> pids)
    {
        var toShow = new List<nint>();
        lock (hiddenLock)
        {
            foreach (var (h, n) in hidden.ToArray())
            {
                if (!Win32.IsWindow(h)) { hidden.Remove(h); continue; }
                Win32.GetWindowThreadProcessId(h, out uint pid);
                if (names.Any(x => x.Equals(n, StringComparison.OrdinalIgnoreCase)) || pids.Contains(pid))
                {
                    toShow.Add(h);
                    hidden.Remove(h);
                }
            }
        }
        if (toShow.Count == 0)
        {
            var visibleNow = AppWindows(pids);
            if (visibleNow.Count > 0) { Focus(visibleNow[0]); return visibleNow.Count; }
            return ClickTrayIcon(pids) ? 1 : 0;   // its window closed to the tray: as a click on its tray icon
        }
        foreach (var h in toShow) Win32.ShowWindow(h, Win32.SW_SHOW);
        if (toShow.Count > 0) Focus(toShow[0]);
        return toShow.Count;
    }

    public static void ShowAllHidden()
    {
        lock (hiddenLock)
        {
            foreach (var h in hidden.Keys) if (Win32.IsWindow(h)) Win32.ShowWindow(h, Win32.SW_SHOW);
            hidden.Clear();
        }
    }

    // ---- a running program brought back ----

    /// <summary>The program behind this file (an .exe, or a shortcut's target) is running.</summary>
    public static bool IsRunningFile(string? path) => ProcessName(path) is string name && IsRunning([name]);

    static string? ProcessName(string? path)
    {
        string? file = AppLauncher.FileOf(path);
        if (file is null || !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        return Path.GetFileNameWithoutExtension(file);
    }

    /// <summary>
    /// Brings a running program forward like clicking its taskbar or tray icon does: its
    /// window, or, when it sits in the tray with its window closed, a click on its tray
    /// icon (see ClickTrayIcon). False when that can't be done (then it's up to the caller).
    /// </summary>
    public static bool ShowRunning(string? path)
    {
        if (ProcessName(path) is not string name) return false;
        var pids = Pids([name]);
        if (pids.Count == 0) return false;
        nint h = MainWindow(pids);
        if (h != 0) { Focus(h); return true; }
        return ClickTrayIcon(pids);
    }

    /// <summary>
    /// Clicks a program's tray icon the way Windows does: the program gets the message a click
    /// on its icon sends, so it opens its window itself. (Showing a window it hid behind its
    /// back leaves it frozen: Qt apps like WeChat ignore input in it.) With the icon known to
    /// <see cref="TrayHost"/> it is exactly the taskbar's click; else, a guess that fits Qt's
    /// tray (WeChat and many others): message WM_APP + 101, icon id 0, "selected", at the
    /// pointer. False when neither applies.
    /// </summary>
    public static bool ClickTrayIcon(HashSet<uint> pids)
    {
        if (TrayHost.Press(pids, right: false)) return true;
        nint tray = 0;
        uint owner = 0;
        Win32.EnumWindows((h, _) =>
        {
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pids.Contains(pid) && Win32.ClassName(h).Contains("TrayIconMessageWindow", StringComparison.Ordinal)) { tray = h; owner = pid; return false; }
            return true;
        }, 0);
        if (tray == 0) return false;
        Win32.GetCursorPos(out var pt);
        AllowSetForegroundWindow(owner);   // it may bring its window to the front, as after a real click
        const uint WM_APP = 0x8000, NIN_SELECT = 0x400;
        Win32.PostMessageW(tray, WM_APP + 101, (nint)((pt.X & 0xFFFF) | ((pt.Y & 0xFFFF) << 16)), (nint)NIN_SELECT);
        return true;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);

    // ---- focus ----

    public static void Focus(nint h)
    {
        if (h == 0) return;
        Restore(h);
        if (Win32.SetForegroundWindow(h)) return;
        // Windows only lets the app with the last input take the foreground; tapping Alt is the usual way around it.
        Win32.TapKey(0x12);
        if (Win32.SetForegroundWindow(h)) return;
        uint fgThread = Win32.GetWindowThreadProcessId(Win32.GetForegroundWindow(), out _);
        uint me = Win32.GetCurrentThreadId();
        Win32.AttachThreadInput(me, fgThread, true);
        Win32.BringWindowToTop(h);
        Win32.SetForegroundWindow(h);
        Win32.AttachThreadInput(me, fgThread, false);
        if (Win32.GetForegroundWindow() != h) SwitchToThisWindow(h, true);   // the system's own switch, the last way left
    }

    /// <summary>Un-minimizes a window (shows a hidden one), an administrator's too; doesn't bring it to the front.</summary>
    public static void Restore(nint h)
    {
        if (Win32.IsIconic(h))
        {
            Win32.ShowWindow(h, Win32.SW_RESTORE);
            // A program running as administrator, and GlassDock not: Windows refuses ShowWindow on its windows (UIPI,
            // access denied) but still lets the system switch to them as Alt+Tab does. A minimized
            // game never came back and Settings opened instead (12-13; measured from a lower integrity level:
            // ShowWindow, ShowWindowAsync, OpenIcon and SetWindowPos refused, SwitchToThisWindow restored it).
            if (Win32.IsIconic(h)) SwitchToThisWindow(h, true);
        }
        else if (!Win32.IsWindowVisible(h)) Win32.ShowWindow(h, Win32.SW_SHOW);
    }

    /// <summary>
    /// Minimizes a window, an administrator's too: ShowWindow is refused across integrity levels (UIPI), the window's own
    /// "minimize" command (WM_SYSCOMMAND) still gets through (12-13, measured from a lower integrity level).
    /// </summary>
    public static void Minimize(nint h)
    {
        Win32.ShowWindow(h, Win32.SW_MINIMIZE);
        if (!Win32.IsIconic(h)) Win32.PostMessageW(h, Win32.WM_SYSCOMMAND, SC_MINIMIZE, 0);
    }

    /// <summary>Asks a window to close; for an administrator's window, whose WM_CLOSE Windows drops, its "close" command.</summary>
    public static void Close(nint h)
    {
        if (!Win32.PostMessageW(h, Win32.WM_CLOSE, 0, 0)) Win32.PostMessageW(h, Win32.WM_SYSCOMMAND, SC_CLOSE, 0);
    }

    const nint SC_MINIMIZE = 0xF020, SC_CLOSE = 0xF060;
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void SwitchToThisWindow(nint hwnd, bool altTab);

    // ---- clicking (for action chains) ----

    /// <summary>Clicks at (x, y) in the window's client area; values up to 1 are fractions of the size.</summary>
    public static bool Click(nint h, float x, float y, string? method)
    {
        Win32.GetClientRect(h, out var rc);
        int px = (int)(x <= 1 ? x * rc.Width : x), py = (int)(y <= 1 ? y * rc.Height : y);
        if (string.Equals(method, "post", StringComparison.OrdinalIgnoreCase))
        {
            nint lp = (py << 16) | (px & 0xFFFF);
            Win32.PostMessageW(h, Win32.WM_MOUSEMOVE, 0, lp);
            Win32.PostMessageW(h, Win32.WM_LBUTTONDOWN, 1, lp);
            Thread.Sleep(40);
            Win32.PostMessageW(h, Win32.WM_LBUTTONUP, 0, lp);
            return true;
        }
        Focus(h);
        Thread.Sleep(150);
        var pt = new Win32.POINT { X = px, Y = py };
        Win32.ClientToScreen(h, ref pt);
        Win32.GetCursorPos(out var old);
        Win32.SetCursorPos(pt.X, pt.Y);
        Thread.Sleep(30);
        Win32.INPUT* inputs = stackalloc Win32.INPUT[2];
        inputs[0] = default; inputs[0].Type = Win32.INPUT_MOUSE; inputs[0].U.Mouse.Flags = Win32.MOUSEEVENTF_LEFTDOWN;
        inputs[1] = default; inputs[1].Type = Win32.INPUT_MOUSE; inputs[1].U.Mouse.Flags = Win32.MOUSEEVENTF_LEFTUP;
        uint sent = Win32.SendInput(1, inputs, sizeof(Win32.INPUT));
        Thread.Sleep(40);
        sent += Win32.SendInput(1, inputs + 1, sizeof(Win32.INPUT));
        Thread.Sleep(60);
        Win32.SetCursorPos(old.X, old.Y);
        return sent == 2;
    }

    /// <summary>The color on screen at (x, y) of the window's client area, as 0xRRGGBB.</summary>
    public static uint PixelAt(nint h, float x, float y)
    {
        Win32.GetClientRect(h, out var rc);
        var pt = new Win32.POINT { X = (int)(x <= 1 ? x * rc.Width : x), Y = (int)(y <= 1 ? y * rc.Height : y) };
        Win32.ClientToScreen(h, ref pt);
        nint dc = Win32.GetDC(0);
        uint c = Win32.GetPixel(dc, pt.X, pt.Y);   // COLORREF = 0x00BBGGRR
        Win32.ReleaseDC(0, dc);
        return ((c & 0xFF) << 16) | (c & 0xFF00) | ((c >> 16) & 0xFF);
    }

    /// <summary>Presses a combination like "Ctrl+Shift+A" or "Enter".</summary>
    public static bool SendKeys(string combo)
    {
        var vks = new List<ushort>();
        foreach (var part in combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            ushort vk = ParseKey(part);
            if (vk == 0) return false;
            vks.Add(vk);
        }
        var inputs = new Win32.INPUT[vks.Count * 2];
        for (int i = 0; i < vks.Count; i++)
        {
            inputs[i].Type = Win32.INPUT_KEYBOARD; inputs[i].U.Keyboard.Vk = vks[i];
            int j = inputs.Length - 1 - i;
            inputs[j].Type = Win32.INPUT_KEYBOARD; inputs[j].U.Keyboard.Vk = vks[i]; inputs[j].U.Keyboard.Flags = Win32.KEYEVENTF_KEYUP;
        }
        fixed (Win32.INPUT* p = inputs) return Win32.SendInput((uint)inputs.Length, p, sizeof(Win32.INPUT)) == inputs.Length;
    }

    static ushort ParseKey(string k)
    {
        var s = k.Trim().ToLowerInvariant();
        if (s.Length == 1 && char.IsLetterOrDigit(s[0])) return char.ToUpperInvariant(s[0]);
        if (s.Length >= 2 && s[0] == 'f' && int.TryParse(s[1..], out int f) && f is >= 1 and <= 24) return (ushort)(0x6F + f);
        return s switch
        {
            "ctrl" or "control" => 0x11, "alt" => 0x12, "shift" => 0x10, "win" => 0x5B,
            "enter" or "return" => 0x0D, "esc" or "escape" => 0x1B, "tab" => 0x09, "space" => 0x20, "backspace" => 0x08,
            "delete" or "del" => 0x2E, "home" => 0x24, "end" => 0x23, "pageup" => 0x21, "pagedown" => 0x22,
            "up" => 0x26, "down" => 0x28, "left" => 0x25, "right" => 0x27,
            _ => 0,
        };
    }

    /// <summary>True when <paramref name="window"/> covers the whole monitor (game, video), ignoring the desktop, the taskbar, Alt+Tab and our own windows.</summary>
    public static bool CoversMonitor(nint window, Win32.RECT monitor, Func<nint, bool> isOurs)
    {
        if (window == 0 || isOurs(window)) return false;
        string cls = Win32.ClassName(window);
        if (IsShell(cls) || IsSwitcher(cls)) return false;
        Win32.GetWindowRect(window, out var r);
        return r.Left <= monitor.Left && r.Top <= monitor.Top && r.Right >= monitor.Right && r.Bottom >= monitor.Bottom;
    }

    /// <summary>The desktop and the taskbar.</summary>
    public static bool IsShell(string cls) => cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

    /// <summary>
    /// Alt+Tab and Task view (Win+Tab): a see-through window over the whole screen while it's up. It isn't
    /// a full-screen app: what counts is the window it switches to.
    /// </summary>
    public static bool IsSwitcher(string cls) =>
        cls is "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame" or "TaskSwitcherWnd" or "TaskSwitcherOverlayWnd" or "ForegroundStaging";
}
