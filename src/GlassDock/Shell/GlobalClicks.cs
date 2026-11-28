using System.Numerics;
using System.Runtime.InteropServices;
using GlassDock.Native;

namespace GlassDock.Shell;

/// <summary>
/// Mouse clicks anywhere on screen (a low-level mouse hook), for pop-ups that stay open
/// until something else is clicked (the folder trees, the tray under a program's menu): they
/// aren't activated, so no focus change tells them. The hook runs only while one of them is
/// open and listening, and it only notes where buttons went down.
/// </summary>
/// <remarks>
/// Windows moves the pointer only once a low-level hook has seen the move, so the hook lives on
/// a thread of its own that does nothing else. On the UI thread it would be seen only between
/// frames, and the pointer would lag behind the hand and then glide after it.
/// </remarks>
public static unsafe class GlobalClicks
{
    const int WH_MOUSE_LL = 14;
    const nint WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207;
    const uint WM_QUIT = 0x0012;
    static readonly Lock gate = new();
    static readonly Dictionary<object, List<Vector2>> listeners = new();

    /// <summary>The thread holding the hook: its id once its message queue exists, and whether it was told to stop.</summary>
    sealed class Hooker { public uint Thread; public bool Stopped; }
    static Hooker? current;

    /// <summary>Starts or stops noting clicks for <paramref name="who"/>; the hook is there only while someone listens.</summary>
    public static void Listen(object who, bool on)
    {
        lock (gate)
        {
            if (on) { if (!listeners.ContainsKey(who)) listeners[who] = []; }
            else if (!listeners.Remove(who)) return;
            if (listeners.Count > 0 && current is null) Start();
            else if (listeners.Count == 0 && current is { } h)
            {
                current = null;
                h.Stopped = true;
                if (h.Thread != 0) PostThreadMessageW(h.Thread, WM_QUIT, 0, 0);
            }
        }
    }

    /// <summary>The clicks (screen pixels) since the last call.</summary>
    public static List<Vector2> Take(object who)
    {
        lock (gate)
        {
            if (!listeners.TryGetValue(who, out var list) || list.Count == 0) return [];
            var taken = new List<Vector2>(list);
            list.Clear();
            return taken;
        }
    }

    static void Start()
    {
        var h = new Hooker();
        current = h;
        new Thread(() => Run(h)) { IsBackground = true, Name = "GlassDock clicks", Priority = ThreadPriority.Highest }.Start();
    }

    static void Run(Hooker h)
    {
        Win32.MSG msg;
        Win32.PeekMessageW(&msg, 0, 0, 0, 0 /* PM_NOREMOVE: makes the thread's message queue */);
        lock (gate)
        {
            if (h.Stopped) return;
            h.Thread = Win32.GetCurrentThreadId();
        }
        nint hook = SetWindowsHookExW(WH_MOUSE_LL, (nint)(delegate* unmanaged<int, nint, nint, nint>)&MouseProc, Win32.GetModuleHandleW(null), 0);
        if (hook == 0) { Core.Log.Write("clicks: hook failed " + Marshal.GetLastPInvokeError()); return; }
        // Hook calls arrive while the thread waits for messages; WM_QUIT ends it.
        while (GetMessageW(&msg, 0, 0, 0) > 0) { }
        UnhookWindowsHookEx(hook);
    }

    // Called on the hook's own thread for every mouse event: back to Windows at once.
    [UnmanagedCallersOnly]
    static nint MouseProc(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && wParam is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN)
        {
            var pt = *(Win32.POINT*)lParam;   // MSLLHOOKSTRUCT.pt
            lock (gate) foreach (var list in listeners.Values) list.Add(new Vector2(pt.X, pt.Y));
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    [DllImport("user32.dll", SetLastError = true)] static extern nint SetWindowsHookExW(int id, nint proc, nint module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32.dll")] static extern int GetMessageW(Win32.MSG* msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessageW(uint thread, uint msg, nint wParam, nint lParam);
}
