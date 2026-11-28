using System.Diagnostics;
using System.Runtime.InteropServices;
using GlassDock.Native;

namespace GlassDock.Shell;

/// <summary>
/// GlassDock's windows are left out of screen capture so the glass never refracts
/// itself (desktop duplication would see them otherwise) — which also kept them out of
/// screenshots. This watches the keyboard for the usual screenshot keys (Print Screen
/// in any combination, Win+Shift+S, WeChat's Alt+A, QQ's Ctrl+Alt+A) and calls
/// <see cref="Pressed"/> right away, before the screenshot tool grabs the screen; the
/// host then lets its windows into captures and freezes the glass until the tool is done.
/// Only the key codes are looked at, nothing is recorded.
/// </summary>
public sealed unsafe class ScreenshotWatch : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const uint WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
    const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_SNAPSHOT = 0x2C, VK_LWIN = 0x5B, VK_RWIN = 0x5C;

    // Screenshot tools whose full-screen overlay means "still picking an area".
    static readonly string[] Tools = ["SnippingTool", "ScreenClippingHost", "ScreenSketch", "WeChat", "Weixin", "WeChatAppEx", "QQ", "Snipaste", "ShareX", "PixPin", "Feishu", "Lark"];

    static ScreenshotWatch? current;
    nint hook;

    /// <summary>Raised inside the keyboard hook, so it must be quick.</summary>
    public event Action? Pressed;

    public ScreenshotWatch()
    {
        current = this;
        Enabled = true;
    }

    /// <summary>Off while a full-screen game is in front (GlassDock is hidden then anyway): no hook at all.</summary>
    public bool Enabled
    {
        get => hook != 0;
        set
        {
            if (value && hook == 0)
            {
                hook = SetWindowsHookExW(WH_KEYBOARD_LL, (nint)(delegate* unmanaged<int, nint, nint, nint>)&KeyboardProc, Win32.GetModuleHandleW(null), 0);
                if (hook == 0) Core.Log.Write("screenshot keys: hook failed " + Marshal.GetLastPInvokeError());
            }
            else if (!value && hook != 0)
            {
                UnhookWindowsHookEx(hook);
                hook = 0;
            }
        }
    }

    static bool Down(int vk) => GetAsyncKeyState(vk) < 0;

    [UnmanagedCallersOnly]
    static nint KeyboardProc(int code, nint wParam, nint lParam)
    {
        try
        {
            if (code >= 0 && (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN))
            {
                uint vk = *(uint*)lParam;   // KBDLLHOOKSTRUCT.vkCode
                bool win = Down(VK_LWIN) || Down(VK_RWIN), shift = Down(VK_SHIFT), ctrl = Down(VK_CONTROL), alt = Down(VK_MENU);
                bool screenshot = vk == VK_SNAPSHOT
                    || (vk == 'S' && win && shift)       // Snipping Tool
                    || (vk == 'A' && alt && !win);       // WeChat (Alt+A), QQ (Ctrl+Alt+A)
                if (screenshot) current?.Pressed?.Invoke();
            }
        }
        catch (Exception e) { Core.Log.Write("screenshot keys: " + e.Message); }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    /// <summary>True while a screenshot tool covers the whole screen in front (picking an area).</summary>
    public static bool ToolInFront(Win32.RECT monitor)
    {
        nint fg = Win32.GetForegroundWindow();
        if (fg == 0 || !Win32.GetWindowRect(fg, out var r)) return false;
        if (r.Left > monitor.Left || r.Top > monitor.Top || r.Right < monitor.Right || r.Bottom < monitor.Bottom) return false;
        Win32.GetWindowThreadProcessId(fg, out uint pid);
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return Tools.Any(t => p.ProcessName.Equals(t, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception) { return false; }
    }

    public void Dispose()
    {
        Enabled = false;
        if (current == this) current = null;
    }

    [DllImport("user32.dll", SetLastError = true)] static extern nint SetWindowsHookExW(int id, nint proc, nint module, uint threadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
}
