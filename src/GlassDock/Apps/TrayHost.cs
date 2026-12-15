using System.Runtime.InteropServices;
using GlassDock.Native;

namespace GlassDock.Apps;

/// <summary>
/// Knows the notification-area ("tray") icons the way the taskbar does, so GlassDock's tray can
/// press them like the taskbar: a click is the program's own click (it opens its window itself)
/// and a right-click opens the program's own menu.
///
/// Windows has no API to press another program's tray icon. Programs add and change their icons
/// by sending WM_COPYDATA to the first window of class "Shell_TrayWnd", which is normally
/// Explorer's taskbar. So GlassDock keeps a hidden window of that class in front of Explorer's,
/// on a thread of its own. It notes each icon (its window, id, callback message and version) and
/// hands every message on to Explorer unchanged, so the real taskbar, its tray and app bars keep
/// working exactly as before. On start it broadcasts "TaskbarCreated", the message Explorer sends
/// after a restart, so every program adds its icons again and GlassDock learns them. When
/// GlassDock quits, the window goes with it and programs talk to Explorer directly again.
/// </summary>
public static unsafe class TrayHost
{
    /// <summary>One tray icon: whom to tell about a click, and how.</summary>
    public sealed record Icon(nint Hwnd, uint Id, uint Callback, uint Version, uint Pid, bool Hidden, Guid? Guid, bool Qt)
    {
        /// <summary>
        /// Clicks go the current way (version 4: the event and id in lParam, the point in wParam).
        /// Qt's tray (WeChat and many others) always asks for it, so its icons count as such even
        /// when the request went past GlassDock.
        /// </summary>
        public bool Modern => Version >= 4 || Qt;
    }

    /// <summary>The icon pressed last, where it was on screen, when, and whether it was a right-click.</summary>
    sealed record Pressed(Icon Icon, Win32.RECT Anchor, long At, bool Right);
    static volatile Pressed? pressed;

    /// <summary>The tray's chevron in the Dock, on screen: where the other icons "are" while the taskbar is hidden.</summary>
    static volatile int[]? home;
    public static void SetHome(int left, int top, int right, int bottom)
    {
        var h = home;
        if (h is null || h[0] != left || h[1] != top || h[2] != right || h[3] != bottom) home = [left, top, right, bottom];
    }

    const string TrayClass = "Shell_TrayWnd";
    const uint WM_CLOSE = 0x0010, WM_COPYDATA = 0x004A, WM_COMMAND = 0x0111, WM_SYSCOMMAND = 0x0112, WM_TIMER = 0x0113, WM_USER = 0x0400, WM_QUIT = 0x0012;
    const uint WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203, WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205, WM_CONTEXTMENU = 0x007B;
    const uint NIN_SELECT = 0x0400;
    const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    const uint NIF_MESSAGE = 0x1, NIF_STATE = 0x8, NIF_GUID = 0x20, NIS_HIDDEN = 0x1;
    const uint TrayDataSignature = 0x34753423;

    static readonly object gate = new();
    // By the icon's GUID when it has one (then that is what names it), else by "window:id".
    static readonly Dictionary<string, Icon> icons = new();
    static Thread? thread;
    static uint threadId;
    static nint window, explorerTray;
    static uint taskbarCreated;
    static long lastAnnounce;

    /// <summary>Starts listening (once). Only for the running shell, never for tests or the guard.</summary>
    public static void Start()
    {
        if (thread is not null) return;
        thread = new Thread(Run) { IsBackground = true, Name = "GlassDock tray host" };
        thread.Start();
    }

    public static void Stop()
    {
        if (thread is null || threadId == 0) return;
        PostThreadMessageW(threadId, WM_QUIT, 0, 0);
        thread.Join(1000);
        thread = null;
    }

    // ---------- pressing an icon ----------

    /// <summary>
    /// The programs whose tray icon is up now, as the taskbar's tray has them: added and not taken away again,
    /// nor hidden by the program itself (NIS_HIDDEN). One closed or minimized to the tray has its icon up; one
    /// that takes its icon away while its window shows has none. Null while GlassDock isn't the go-between
    /// (tests, or its window couldn't be made): then nothing is known about which icons are up.
    /// </summary>
    public static HashSet<uint>? LivePids()
    {
        if (thread is null || window == 0) return null;
        lock (gate) return [.. icons.Values.Where(i => !i.Hidden && Win32.IsWindow(i.Hwnd)).Select(i => i.Pid)];
    }

    /// <summary>The program's tray icon, when it has a visible one GlassDock knows.</summary>
    public static Icon? Find(HashSet<uint> pids)
    {
        lock (gate)
            return icons.Values.Where(i => pids.Contains(i.Pid) && i.Callback != 0 && !i.Hidden && Win32.IsWindow(i.Hwnd))
                .OrderBy(i => i.Modern ? 0 : 1).FirstOrDefault();
    }

    /// <summary>
    /// Clicks (or right-clicks) the program's tray icon as the taskbar does, at the pointer:
    /// the button going down and up, then for current programs "selected" or "context menu".
    /// <paramref name="anchor"/>: where the icon is on screen (programs ask, to place their
    /// menu). False when GlassDock doesn't know an icon of it, or Windows won't pass the
    /// message on (a program running as administrator that doesn't accept it).
    /// </summary>
    public static bool Press(HashSet<uint> pids, bool right, Win32.RECT? anchor = null)
    {
        if (Find(pids) is not { } icon) { LearnFromExplorer(); return false; }
        Win32.GetCursorPos(out var pt);
        pressed = new Pressed(icon, anchor ?? new Win32.RECT { Left = pt.X - 8, Top = pt.Y - 8, Right = pt.X + 8, Bottom = pt.Y + 8 }, Environment.TickCount64, right);
        AllowSetForegroundWindow(icon.Pid);   // its window or menu may come to the front, as after a real click
        var before = VisibleWindows();
        if (!right)
        {
            if (!Notify(icon, WM_LBUTTONDOWN, pt)) return false;
            Notify(icon, WM_LBUTTONUP, pt);
            if (icon.Modern) Notify(icon, NIN_SELECT, pt);
            return true;
        }
        // Programs open their menu on the button going down, on its release, or on "context
        // menu". Once a menu is up it has the mouse, so the taskbar sends nothing more; sent into
        // an open menu, the rest makes many programs close it again. So the next step goes only
        // while no menu has opened, a moment after the one before. Each is handed over the way the
        // taskbar does it, without waiting on the program: some can't open a menu while the sender
        // waits (TranslucentTB's is made of WinRT parts, Steam asks its helper program to draw it).
        // The menu then goes in front of GlassDock's tray, which stays open under it: one that
        // isn't always-on-top itself (Qt's, WeChat's) is made so.
        if (!Notify(icon, WM_RBUTTONDOWN, pt)) return false;
        _ = Task.Run(() => FollowRightClick(icon, pt, before));
        return true;
    }

    static void FollowRightClick(Icon icon, Win32.POINT pt, HashSet<nint> before)
    {
        uint[] rest = icon.Modern ? [WM_RBUTTONUP, WM_CONTEXTMENU] : [WM_RBUTTONUP];
        string[] names = icon.Modern ? ["button down", "button up", "context menu"] : ["button down", "button up"];
        uint thread = Win32.GetWindowThreadProcessId(icon.Hwnd, out _);
        int sent = 0;
        while (true)
        {
            if (MenuUp(icon, thread, before, 50) is { } menu) { Opened(icon, names[sent], menu); return; }
            if (sent == rest.Length) break;
            Notify(icon, rest[sent++], pt);
        }
        if (MenuUp(icon, thread, before, 2500) is { } late) { Opened(icon, names[sent], late); return; }
        Core.Log.Write($"tray menu: {ProcessName(icon.Pid)} v{icon.Version}{(icon.Qt ? " qt" : "")} showed nothing");
    }

    /// <summary>
    /// Looks for the program's menu for up to <paramref name="ms"/>: its thread in a Windows menu,
    /// a new window of it on screen, or a new popup of a helper (Steam draws its tray menu in
    /// steamwebhelper, another program).
    /// </summary>
    static (bool InMenu, List<nint> Windows)? MenuUp(Icon icon, uint thread, HashSet<nint> before, int ms)
    {
        uint self = (uint)Environment.ProcessId;
        for (int waited = 0; ; waited += 5)
        {
            var info = new GUITHREADINFO { cbSize = (uint)sizeof(GUITHREADINFO) };
            bool inMenu = thread != 0 && GetGUIThreadInfo(thread, ref info) && (info.flags & (0x4 /* in a menu */ | 0x10 /* a popup menu */)) != 0;
            var appeared = VisibleWindows().Except(before).Where(h =>
            {
                Win32.GetWindowThreadProcessId(h, out uint owner);
                return owner != self && (owner == icon.Pid || PopupLike(h));
            }).ToList();
            if (inMenu || appeared.Count > 0) return (inMenu, appeared);
            if (waited >= ms) return null;
            Thread.Sleep(5);
        }
    }

    /// <summary>A right button held down on a tray icon: the icon, where, what was on screen before, and the program's thread.</summary>
    sealed record RightPress(Icon Icon, HashSet<nint> Before, uint Thread);
    static RightPress? rightPress;

    /// <summary>
    /// The right button went down on a tray icon: the program hears it at once, as from the
    /// taskbar (some open their menu right then). False when GlassDock doesn't know the icon or
    /// Windows won't pass it on; then nothing more is sent for this click.
    /// </summary>
    public static bool RightDown(HashSet<uint> pids, Win32.RECT anchor)
    {
        rightPress = null;
        if (Find(pids) is not { } icon) { LearnFromExplorer(); return false; }
        Win32.GetCursorPos(out var pt);
        pressed = new Pressed(icon, anchor, Environment.TickCount64, true);
        AllowSetForegroundWindow(icon.Pid);
        var before = VisibleWindows();
        if (!Notify(icon, WM_RBUTTONDOWN, pt)) return false;
        rightPress = new RightPress(icon, before, Win32.GetWindowThreadProcessId(icon.Hwnd, out _));
        return true;
    }

    /// <summary>
    /// ...and was let go: unless its menu already opened on the press, the release and (for
    /// current programs) "context menu" follow at once, as the taskbar sends them. No waiting
    /// anywhere: the menu opens as fast as the program can open it.
    /// </summary>
    public static void RightUp()
    {
        if (rightPress is not { } p) return;
        rightPress = null;
        Win32.GetCursorPos(out var pt);
        AllowSetForegroundWindow(p.Icon.Pid);   // the release was more input: renew the program's leave to come to the front
        if (MenuUp(p.Icon, p.Thread, p.Before, 0) is { } early) { Opened(p.Icon, "button down", early); return; }
        Notify(p.Icon, WM_RBUTTONUP, pt);
        if (p.Icon.Modern) Notify(p.Icon, WM_CONTEXTMENU, pt);
        _ = Task.Run(() =>
        {
            if (MenuUp(p.Icon, p.Thread, p.Before, 2500) is { } menu) Opened(p.Icon, p.Icon.Modern ? "button up / context menu" : "button up", menu);
            else Core.Log.Write($"tray menu: {ProcessName(p.Icon.Pid)} v{p.Icon.Version}{(p.Icon.Qt ? " qt" : "")} showed nothing");
        });
    }

    static void Opened(Icon icon, string after, (bool InMenu, List<nint> Windows) menu)
    {
        int raised = menu.Windows.Count(BringToFront);
        Core.Log.Write($"tray menu: {ProcessName(icon.Pid)} v{icon.Version}{(icon.Qt ? " qt" : "")} opened after {after} ({(menu.InMenu ? "Windows menu" : menu.Windows.Count + " new window(s)")}, {raised} brought to the front)");
    }

    /// <summary>
    /// A program's popup (its menu) goes in front of GlassDock's always-on-top windows. Only
    /// small captionless popups, never a program's main window.
    /// </summary>
    static bool BringToFront(nint h)
    {
        if ((Win32.GetWindowLongPtrW(h, -20) & Win32.WS_EX_TOPMOST) != 0 || !PopupLike(h)) return false;
        return Win32.SetWindowPos(h, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }

    /// <summary>A small window without a caption: a menu or a flyout, not a program's main window.</summary>
    static bool PopupLike(nint h)
    {
        if ((Win32.GetWindowLongPtrW(h, -16) & 0x00C00000) == 0x00C00000) return false;
        return Win32.GetWindowRect(h, out var r) && r.Right - r.Left is > 8 and <= 900 && r.Bottom - r.Top is > 8 and <= 1400;
    }

    /// <summary>A standard Windows menu of another program is open.</summary>
    public static bool OtherMenuOpen()
    {
        nint h = 0;
        while ((h = Win32.FindWindowExW(0, h, "#32768", null)) != 0)
        {
            if (!Win32.IsWindowVisible(h)) continue;
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pid != (uint)Environment.ProcessId) return true;
        }
        return false;
    }

    static HashSet<nint> VisibleWindows()
    {
        var set = new HashSet<nint>();
        Win32.EnumWindows((h, _) =>
        {
            if (Win32.IsWindowVisible(h)) set.Add(h);
            return true;
        }, 0);
        return set;
    }

    /// <summary>
    /// A menu, or a menu-like popup, of the program whose icon was just right-clicked has the
    /// keyboard: GlassDock's windows must not jump in front of it meanwhile.
    /// </summary>
    public static bool MenuShowing()
    {
        if (pressed is not { Right: true } p || Environment.TickCount64 - p.At > 20_000) return false;
        nint fg = Win32.GetForegroundWindow();
        Win32.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;
        long ex = Win32.GetWindowLongPtrW(fg, -20 /* GWL_EXSTYLE */);
        // A popup (not a main window) of the program, or of a helper that draws its menu.
        return (pid == p.Icon.Pid || PopupLike(fg)) && (ex & (Win32.WS_EX_TOPMOST | Win32.WS_EX_TOOLWINDOW)) != 0;
    }

    /// <summary>A double-click on its tray icon (what opens older programs' windows).</summary>
    public static bool DoubleClick(HashSet<uint> pids)
    {
        if (Find(pids) is not { } icon) return false;
        Win32.GetCursorPos(out var pt);
        AllowSetForegroundWindow(icon.Pid);
        Notify(icon, WM_LBUTTONDBLCLK, pt);
        Notify(icon, WM_LBUTTONUP, pt);
        return true;
    }

    /// <summary>The program's callback message: version 4 puts the event and icon id in lParam and the point in wParam.</summary>
    /// <summary>
    /// One tray event, handed over as the taskbar does (SendNotifyMessage: ahead of the program's
    /// queued messages, without waiting for it). False when Windows won't pass it on (a program
    /// running as administrator that doesn't accept it).
    /// </summary>
    static bool Notify(Icon icon, uint mouse, Win32.POINT pt)
    {
        var (w, l) = Params(icon, mouse, pt);
        return SendNotifyMessageW(icon.Hwnd, icon.Callback, w, l);
    }

    static (nint WParam, nint LParam) Params(Icon icon, uint mouse, Win32.POINT pt) => icon.Modern
        ? ((nint)(((uint)pt.X & 0xFFFF) | (((uint)pt.Y & 0xFFFF) << 16)), (nint)((mouse & 0xFFFF) | ((icon.Id & 0xFFFF) << 16)))
        : ((nint)icon.Id, (nint)mouse);

    /// <summary>Every icon known now (for the --tray-test check).</summary>
    public static List<Icon> All()
    {
        lock (gate) return [.. icons.Values];
    }

    /// <summary>The stand-in is the window programs find, and which window it passes messages on to.</summary>
    public static string State() => $"stand-in {window:X} first {Win32.FindWindowW(TrayClass, null):X} explorer {ExplorerTray():X}";

    // ---------- Explorer's own taskbar ----------

    /// <summary>
    /// Explorer's taskbar window (not GlassDock's stand-in, which FindWindow("Shell_TrayWnd")
    /// returns while GlassDock runs): the one that belongs to the process of the desktop.
    /// </summary>
    public static nint ExplorerTray()
    {
        nint cached = explorerTray;
        if (cached != 0 && Win32.IsWindow(cached)) return cached;
        Win32.GetWindowThreadProcessId(GetShellWindow(), out uint shellPid);
        uint self = (uint)Environment.ProcessId;
        nint h = 0, fallback = 0;
        while ((h = Win32.FindWindowExW(0, h, TrayClass, null)) != 0)
        {
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (shellPid != 0 && pid == shellPid) return explorerTray = h;
            if (fallback == 0 && pid != self && !IsGlassDock(pid)) fallback = h;
        }
        return explorerTray = fallback;
    }

    static string ProcessName(uint pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); return p.ProcessName; }
        catch (Exception) { return pid.ToString(); }
    }

    static bool IsGlassDock(uint pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); return p.ProcessName.Equals("GlassDock", StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }

    // ---------- the hidden window ----------

    static void Run()
    {
        try
        {
            threadId = Win32.GetCurrentThreadId();
            taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            fixed (char* name = TrayClass)
            {
                var wc = new Win32.WNDCLASSEXW
                {
                    Size = sizeof(Win32.WNDCLASSEXW),
                    WndProc = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&WndProc,
                    Instance = Win32.GetModuleHandleW(null),
                    ClassName = name,
                };
                Win32.RegisterClassExW(&wc);
            }
            // Hidden (no WS_VISIBLE), never activated, not on the taskbar.
            window = Win32.CreateWindowExW(Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST | Win32.WS_EX_NOACTIVATE, TrayClass, "", Win32.WS_POPUP, 0, 0, 0, 0, 0, 0, Win32.GetModuleHandleW(null), 0);
            if (window == 0) { Core.Log.Write("tray host: no window " + Marshal.GetLastPInvokeError()); return; }
            // Run as administrator, the window hears nothing from ordinary programs unless it says so: Windows
            // drops their WM_COPYDATA (measured 12-06: access denied), and with it every tray icon and app bar
            // call they make, which Explorer then never gets either; only programs run as administrator got
            // through. What's read from the data is checked against its length (Note, IconRect).
            foreach (uint m in (uint[])[WM_COPYDATA, WM_COMMAND])
                if (!ChangeWindowMessageFilterEx(window, m, 1 /* MSGFLT_ALLOW */, 0))
                    Core.Log.Write($"tray host: messages 0x{m:X} from ordinary programs not allowed ({Marshal.GetLastPInvokeError()})");
            Remembered();
            KeepInFront();
            startedAt = Environment.TickCount64;
            Announce();
            SetTimer(window, 1, 2000, 0);
            Win32.MSG msg;
            while (GetMessageW(&msg, 0, 0, 0) > 0)
            {
                Win32.TranslateMessage(&msg);
                Win32.DispatchMessageW(&msg);
            }
        }
        catch (Exception e) { Core.Log.Write("tray host: " + e.Message); }
        finally
        {
            if (window != 0) Win32.DestroyWindow(window);
            window = 0;
        }
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (msg == WM_TIMER) { KeepInFront(); Prune(); return 0; }
            if (msg == WM_COPYDATA)
            {
                var data = (COPYDATASTRUCT*)lParam;
                if (data->dwData == 3 && IconRect(data) is nint answer) return answer;   // Shell_NotifyIconGetRect
                if (data->dwData != 1) return Forward(msg, wParam, lParam);
                // Shell_NotifyIcon. After "TaskbarCreated" programs add icons Explorer already
                // has; it says no, and many programs then skip the rest (asking for version 4, so
                // GlassDock would misread their clicks). Adding an icon that is there is changing it.
                Note(data);
                nint result = Forward(msg, wParam, lParam);
                if (result == 0 && data->cbData >= 8 && *(uint*)((byte*)data->lpData + 4) == NIM_ADD) result = ForwardAs(data, wParam, NIM_MODIFY);
                return result;
            }
            // What programs send the taskbar itself (app bars come as WM_COPYDATA too): Explorer's to answer.
            // Registered messages (0xC000 and up) are left alone: they come as broadcasts, which Explorer gets anyway.
            if (msg is WM_CLOSE or WM_COMMAND or WM_SYSCOMMAND || (msg >= WM_USER && msg < 0xC000))
                return Forward(msg, wParam, lParam);
        }
        catch (Exception e) { Core.Log.Write("tray host: " + e.Message); }
        return Win32.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    /// <summary>Passes a message on to Explorer's taskbar: sent ones wait for its answer, posted ones are posted on.</summary>
    static nint Forward(uint msg, nint wParam, nint lParam)
    {
        nint tray = ExplorerTray();
        if (tray == 0) return 0;
        if (!InSendMessage())
        {
            Win32.PostMessageW(tray, msg, wParam, lParam);
            return 0;
        }
        long start = Environment.TickCount64;
        SendMessageTimeoutW(tray, msg, wParam, lParam, 0x0002 /* SMTO_ABORTIFHUNG */, 5000, out nint result);
        Slow(start, $"0x{msg:X}");
        return result;
    }

    /// <summary>
    /// The program that called waits all the while Explorer takes to answer; a wait past half a second is
    /// logged (what a frozen program's menu would be waiting on).
    /// </summary>
    static void Slow(long start, string what)
    {
        long ms = Environment.TickCount64 - start;
        if (ms >= 500) Core.Log.Write($"tray host: Explorer took {ms} ms to answer {what}");
    }

    /// <summary>The same Shell_NotifyIcon call as another one (add → change), sent on to Explorer.</summary>
    static nint ForwardAs(COPYDATASTRUCT* data, nint wParam, uint call)
    {
        nint tray = ExplorerTray();
        if (tray == 0 || data->lpData == 0) return 0;
        var copy = new byte[data->cbData];
        Marshal.Copy(data->lpData, copy, 0, copy.Length);
        BitConverter.TryWriteBytes(copy.AsSpan(4), call);
        fixed (byte* p = copy)
        {
            var cds = new COPYDATASTRUCT { dwData = data->dwData, cbData = data->cbData, lpData = (nint)p };
            long start = Environment.TickCount64;
            SendMessageTimeoutW(tray, WM_COPYDATA, wParam, (nint)(&cds), 0x0002 /* SMTO_ABORTIFHUNG */, 5000, out nint result);
            Slow(start, "an icon added again");
            return result;
        }
    }

    /// <summary>
    /// Stays the first "Shell_TrayWnd" (what programs find) and the same size and place as
    /// Explorer's taskbar (for programs that measure it). When Explorer's got in front, icons
    /// changed meanwhile went past GlassDock, so it asks for all of them again (at most once a minute).
    /// </summary>
    static bool listed;
    static volatile bool changed;
    static string MemoryFile => Path.Combine(Core.Log.Dir, "tray-icons.txt");

    /// <summary>
    /// The icons learned before this start that are still there (same window, same program).
    /// Some programs (Riot Client, Vanguard) never answer "TaskbarCreated": they tell the tray
    /// about their icon once, when they start, so what GlassDock learned then must last.
    /// </summary>
    static void Remembered()
    {
        try
        {
            if (!File.Exists(MemoryFile)) return;
            int kept = 0;
            foreach (var line in File.ReadAllLines(MemoryFile))
            {
                var f = line.Split('|');
                if (f.Length < 8 || !long.TryParse(f[0], out long h) || !uint.TryParse(f[1], out uint id) || !uint.TryParse(f[2], out uint callback)
                    || !uint.TryParse(f[3], out uint version) || !uint.TryParse(f[4], out uint pid)) continue;
                nint hwnd = (nint)h;
                if (callback == 0 || !Win32.IsWindow(hwnd)) continue;
                Win32.GetWindowThreadProcessId(hwnd, out uint owner);
                if (owner != pid) continue;
                Guid? guid = Guid.TryParse(f[6], out var g) ? g : null;
                lock (gate) icons.TryAdd(f[7], new Icon(hwnd, id, callback, version, pid, false, guid, f[5] == "1"));
                kept++;
            }
            if (kept > 0) Core.Log.Write($"tray icons remembered: {kept}");
        }
        catch (Exception e) { Core.Log.Write("tray icons: " + e.Message); }
    }

    static void Remember()
    {
        changed = false;
        try
        {
            List<string> lines;
            lock (gate) lines = icons.Select(kv => $"{(long)kv.Value.Hwnd}|{kv.Value.Id}|{kv.Value.Callback}|{kv.Value.Version}|{kv.Value.Pid}|{(kv.Value.Qt ? 1 : 0)}|{kv.Value.Guid}|{kv.Key}").ToList();
            Directory.CreateDirectory(Core.Log.Dir);
            File.WriteAllLines(MemoryFile, lines);
        }
        catch (Exception e) { Core.Log.Write("tray icons: " + e.Message); }
    }

    static void KeepInFront()
    {
        if (window == 0) return;
        if (changed) Remember();
        // Asked again a little later (programs busy at the first call), twice.
        long since = Environment.TickCount64 - startedAt;
        if (announced == 1 && since > 4000 || announced == 2 && since > 16000) Announce();
        if (announced >= 3 && since > 20000 && lastRead < startedAt) LearnFromExplorer();
        if (!listed && lastAnnounce != 0 && Environment.TickCount64 - lastAnnounce > 6000)
        {
            // For the log: which icons answered "TaskbarCreated", and how they want their clicks.
            listed = true;
            lock (gate)
                Core.Log.Write("tray icons: " + string.Join(", ", icons.Values.Select(i => $"{ProcessName(i.Pid)} v{i.Version}{(i.Qt ? " qt" : "")} 0x{i.Callback:X}")));
        }
        if (Win32.FindWindowW(TrayClass, null) != window)
        {
            Win32.SetWindowPos(window, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            askOwed = true;
        }
        // Asked again, every program takes its tray icon away and adds it anew, and a menu of its that is
        // open then can stop answering (seen 12-06: Steam's tray menu froze; the ask had gone out 2 s
        // after it opened). So the ask waits until no menu or flyout is up and no icon was pressed lately.
        if (askOwed && lastAnnounce != 0 && Environment.TickCount64 - lastAnnounce > 60_000 && !MenuBusy())
        {
            askOwed = false;
            Core.Log.Write("tray host: Explorer's taskbar had got in front: asking programs for their icons again");
            Announce();
        }
        nint tray = ExplorerTray();
        if (tray != 0 && Win32.GetWindowRect(tray, out var r) && Win32.GetWindowRect(window, out var mine)
            && (r.Left, r.Top, r.Right, r.Bottom) != (mine.Left, mine.Top, mine.Right, mine.Bottom))
            Win32.SetWindowPos(window, 0, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
    }

    static bool askOwed;

    /// <summary>
    /// A tray icon was pressed in the last 30 seconds, a Windows menu is open, or a menu-like popup of
    /// another program has the keyboard: not the moment to make programs redo their tray icons.
    /// </summary>
    static bool MenuBusy()
    {
        if (pressed is { } p && Environment.TickCount64 - p.At < 30_000) return true;
        if (OtherMenuOpen()) return true;
        nint fg = Win32.GetForegroundWindow();
        Win32.GetWindowThreadProcessId(fg, out uint pid);
        return fg != 0 && pid != (uint)Environment.ProcessId && PopupLike(fg)
            && (Win32.GetWindowLongPtrW(fg, -20 /* GWL_EXSTYLE */) & (Win32.WS_EX_TOPMOST | Win32.WS_EX_TOOLWINDOW)) != 0;
    }

    /// <summary>"The taskbar was (re)created": every program adds its tray icons again.</summary>
    static int announced;
    static long startedAt;

    /// <summary>
    /// "TaskbarCreated" to every window at once, and once more straight to each program's tray
    /// window (seen to reach programs the broadcast didn't, WeChat among them). Riot Client and
    /// Vanguard answer neither: they are learned when they start, and remembered after that.
    /// </summary>
    static void Announce()
    {
        lastAnnounce = Environment.TickCount64;
        announced++;
        if (taskbarCreated == 0) return;
        SendNotifyMessageW((nint)0xFFFF /* HWND_BROADCAST */, taskbarCreated, 0, 0);
        uint self = (uint)Environment.ProcessId;
        Win32.EnumWindows((h, _) =>
        {
            string cls = Win32.ClassName(h);
            if (cls.StartsWith("Shell_", StringComparison.Ordinal)) return true;   // the taskbars themselves
            if (!cls.Contains("Tray", StringComparison.OrdinalIgnoreCase) && !cls.Contains("NotifyIcon", StringComparison.OrdinalIgnoreCase)) return true;
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pid != self) Win32.PostMessageW(h, taskbarCreated, 0, 0);
            return true;
        }, 0);
    }

    static int reading;
    static long lastRead = long.MinValue / 2;
    static bool readFailedLogged;

    /// <summary>
    /// Learns from Explorer's own records (see <see cref="TrayRecords"/>) the icons of programs
    /// that never told GlassDock about them, and takes Explorer's word on how each one wants its
    /// clicks (it is what Explorer itself goes by). In the background, at most every 20 seconds.
    /// </summary>
    public static void LearnFromExplorer()
    {
        if (thread is null || Environment.TickCount64 - lastRead < 20_000 || Interlocked.Exchange(ref reading, 1) == 1) return;
        new Thread(() =>
        {
            try
            {
                List<Icon> known;
                lock (gate) known = [.. icons.Values];
                var records = TrayRecords.Read(known);
                if (records is null)
                {
                    if (!readFailedLogged) Core.Log.Write("tray: Explorer's icon records not recognized (nothing read from them)");
                    readFailedLogged = true;
                    return;
                }
                var notes = new List<string>();
                lock (gate)
                {
                    foreach (var r in records)
                    {
                        Win32.GetWindowThreadProcessId(r.Hwnd, out uint pid);
                        if (pid == 0 || pid == (uint)Environment.ProcessId) continue;
                        var have = icons.FirstOrDefault(kv => kv.Value.Hwnd == r.Hwnd && kv.Value.Id == r.Id || r.Guid is not null && kv.Value.Guid == r.Guid);
                        if (have.Value is { } icon)
                        {
                            if (icon.Version == r.Version && icon.Callback == r.Callback) continue;
                            icons[have.Key] = icon with { Version = r.Version, Callback = r.Callback };
                            notes.Add($"{ProcessName(pid)} v{icon.Version}→v{r.Version}");
                        }
                        else
                        {
                            string key = r.Guid is { } g ? "g" + g : $"{r.Hwnd:X}:{r.Id}";
                            icons[key] = new Icon(r.Hwnd, r.Id, r.Callback, r.Version, pid, false, r.Guid, Win32.ClassName(r.Hwnd).Contains("TrayIconMessageWindow", StringComparison.Ordinal));
                            notes.Add($"{ProcessName(pid)} v{r.Version} 0x{r.Callback:X} (new)");
                        }
                    }
                }
                if (notes.Count > 0)
                {
                    changed = true;
                    Core.Log.Write("tray icons from Explorer: " + string.Join(", ", notes));
                }
            }
            catch (Exception e) { Core.Log.Write("tray: Explorer's icon records: " + e.Message); }
            finally
            {
                lastRead = Environment.TickCount64;
                reading = 0;
            }
        }) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "GlassDock tray records" }.Start();
    }

    static void Prune()
    {
        lock (gate)
            foreach (var key in icons.Where(kv => !Win32.IsWindow(kv.Value.Hwnd)).Select(kv => kv.Key).ToList())
                icons.Remove(key);
    }

    /// <summary>
    /// Shell_NotifyIconGetRect: where a program's icon is, which programs ask to place their
    /// menus and flyouts. The icon just clicked is where it was clicked in GlassDock's tray;
    /// with the taskbar hidden, the others are at the tray's chevron in the Dock (Explorer
    /// would name a spot on the hidden taskbar). Otherwise Explorer answers. The data:
    /// signature, which corner (1 top-left, 2 bottom-right), size, padding, window, id, GUID.
    /// The answer is the corner's x and y in one number.
    /// </summary>
    static nint? IconRect(COPYDATASTRUCT* data)
    {
        if (data->lpData == 0 || data->cbData < 24) return null;
        byte* d = (byte*)data->lpData;
        if (*(uint*)d != TrayDataSignature) return null;
        uint corner = *(uint*)(d + 4);
        if (corner is not (1 or 2)) return null;
        nint hwnd = (nint)(*(uint*)(d + 16));
        uint id = *(uint*)(d + 20);
        Guid guid = data->cbData >= 40 ? *(Guid*)(d + 24) : Guid.Empty;
        Win32.RECT r;
        if (pressed is { } p && Environment.TickCount64 - p.At < 15_000
            && (p.Icon.Hwnd == hwnd && p.Icon.Id == id || guid != Guid.Empty && p.Icon.Guid == guid))
            r = p.Anchor;
        else if (Shell.TaskbarHider.Active && home is { } h)
            r = new Win32.RECT { Left = h[0], Top = h[1], Right = h[2], Bottom = h[3] };
        else return null;
        int x = corner == 1 ? r.Left : r.Right, y = corner == 1 ? r.Top : r.Bottom;
        return (nint)(int)(((uint)y << 16) | ((uint)x & 0xFFFF));
    }

    /// <summary>
    /// Notes a Shell_NotifyIcon call. The data is a signature, the call (add, modify, delete,
    /// set version) and Windows' 32-bit NOTIFYICONDATAW: window at 4, id at 8, flags at 12,
    /// callback message at 16, state at 280, its mask at 284, version at 800, GUID at 936.
    /// Older programs send a shorter one, so every field past the first few is checked for.
    /// </summary>
    static void Note(COPYDATASTRUCT* data)
    {
        int size = (int)data->cbData - 8;
        if (data->lpData == 0 || size < 20) return;
        byte* d = (byte*)data->lpData;
        if (*(uint*)d != TrayDataSignature) return;
        uint call = *(uint*)(d + 4);
        byte* nid = d + 8;
        nint hwnd = (nint)(*(uint*)(nid + 4));
        uint id = *(uint*)(nid + 8), flags = *(uint*)(nid + 12), callback = *(uint*)(nid + 16);
        Guid? guid = (flags & NIF_GUID) != 0 && size >= 952 ? *(Guid*)(nid + 936) : null;
        string key = guid is { } g ? "g" + g : $"{hwnd:X}:{id}";

        lock (gate)
        {
            icons.TryGetValue(key, out var old);
            switch (call)
            {
                case NIM_DELETE:
                    changed |= icons.Remove(key);
                    return;
                case NIM_SETVERSION:
                {
                    // It may name the icon differently from when it was added (with or without its GUID).
                    if (old is null && icons.FirstOrDefault(kv => kv.Value.Hwnd == hwnd && kv.Value.Id == id || guid is not null && kv.Value.Guid == guid) is { Value: not null } same)
                        (key, old) = (same.Key, same.Value);
                    if (old is not null && size >= 804) { icons[key] = old with { Version = *(uint*)(nid + 800) }; changed = true; }
                    return;
                }
                case NIM_ADD or NIM_MODIFY:
                {
                    Win32.GetWindowThreadProcessId(hwnd, out uint pid);
                    var icon = old is null || call == NIM_ADD
                        ? new Icon(hwnd, id, 0, old?.Version ?? 0, pid, false, guid, Win32.ClassName(hwnd).Contains("TrayIconMessageWindow", StringComparison.Ordinal))
                        : old with { Hwnd = hwnd, Id = id, Pid = pid };
                    if ((flags & NIF_MESSAGE) != 0) icon = icon with { Callback = callback };
                    else if (old is not null && call == NIM_ADD) icon = icon with { Callback = old.Callback };
                    if ((flags & NIF_STATE) != 0 && size >= 288 && (*(uint*)(nid + 284) & NIS_HIDDEN) != 0)
                        icon = icon with { Hidden = (*(uint*)(nid + 280) & NIS_HIDDEN) != 0 };
                    icons[key] = icon;
                    if (icon != old) changed = true;
                    if (old is null && listed) Core.Log.Write($"tray icon learned: {ProcessName(pid)} 0x{icon.Callback:X}");
                    return;
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct GUITHREADINFO
    {
        public uint cbSize, flags;
        public nint hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public Win32.RECT rcCaret;
    }

    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);

    [StructLayout(LayoutKind.Sequential)]
    struct COPYDATASTRUCT
    {
        public nint dwData;
        public uint cbData;
        public nint lpData;
    }

    [DllImport("user32.dll", SetLastError = true)] static extern bool ChangeWindowMessageFilterEx(nint hwnd, uint msg, uint action, nint filterStatus);
    [DllImport("user32.dll")] static extern nint GetShellWindow();
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] static extern bool SendNotifyMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll")] static extern bool InSendMessage();
    [DllImport("user32.dll")] static extern nuint SetTimer(nint hwnd, nuint id, uint ms, nint proc);
    [DllImport("user32.dll")] static extern int GetMessageW(Win32.MSG* msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessageW(uint thread, uint msg, nint wParam, nint lParam);
}
