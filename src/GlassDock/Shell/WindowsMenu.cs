using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Native;

namespace GlassDock.Shell;

/// <summary>
/// Windows' own right-click menu for a file or folder, all of it: what other programs put there too (archivers, editors,
/// "Send to"...). It runs in a process of its own (the program started with <see cref="Argument"/>): those programs' code
/// is loaded into whoever shows the menu, and a fault in it must not take the shell along. Started by Explorer, it has
/// no administrator rights to pass on either. Ends when what was picked is done.
/// </summary>
public static unsafe class WindowsMenu
{
    public const string Argument = "--shell-menu";

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint bindContext, ref Guid handler, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? result);
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint at, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref Invocation what);
        [PreserveSig] int GetCommandString(nint id, uint kind, nint reserved, nint text, uint length);
    }

    /// <summary>IContextMenu3, with the two before it: its submenus are filled, and its pictures drawn, when asked for.</summary>
    [ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint at, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref Invocation what);
        [PreserveSig] int GetCommandString(nint id, uint kind, nint reserved, nint text, uint length);
        [PreserveSig] int HandleMenuMsg(uint msg, nint w, nint l);
        [PreserveSig] int HandleMenuMsg2(uint msg, nint w, nint l, out nint result);
    }

    /// <summary>CMINVOKECOMMANDINFOEX.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Invocation
    {
        public int Size;
        public uint Mask;
        public nint Hwnd, Verb, Parameters, Directory;
        public int Show;
        public uint HotKey;
        public nint Icon, Title, VerbW, ParametersW, DirectoryW, TitleW;
        public Win32.POINT At;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, nint bindContext, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);
    [DllImport("ole32.dll")] static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll")] static extern int OleFlushClipboard();
    [DllImport("uxtheme.dll", EntryPoint = "#135")] static extern int SetPreferredAppMode(int mode);

    static IContextMenu3? handler;
    static nint window;

    /// <summary>The menu object of a file or folder, or of the empty space in a folder.</summary>
    static object? Of(string path, bool space)
    {
        var iid = typeof(IShellItem).GUID;
        if (SHCreateItemFromParsingName(path, 0, ref iid, out var item) < 0 || item is null) return null;
        var kind = new Guid(space ? "3981e226-f559-11d3-8e3a-00c04f6837d5" : "3981e225-f559-11d3-8e3a-00c04f6837d5");   // BHID_SFViewObject, BHID_SFUIObject
        var menu = typeof(IContextMenu).GUID;
        return item.BindToHandler(0, ref kind, ref menu, out var result) < 0 ? null : result;
    }

    /// <summary>Windows' name for what a row does ("delete", "copy"), or "" (most of other programs' rows have none).</summary>
    static string VerbOf(IContextMenu menu, int row)
    {
        var text = stackalloc char[256];
        text[0] = '\0';
        try { return menu.GetCommandString(row, 4 /* GCS_VERBW */, 0, (nint)text, 256) < 0 ? "" : new string(text); }
        catch (Exception) { return ""; }
    }

    /// <summary>The program's <c>--shell-menu x y space path</c>.</summary>
    public static int Run(string[] args)
    {
        if (args.Length != 5 || !int.TryParse(args[1], out int x) || !int.TryParse(args[2], out int y)) return 2;
        bool space = args[3] == "1";
        string path = args[4];
        try
        {
            OleInitialize(0);
            try { SetPreferredAppMode(1); } catch (EntryPointNotFoundException) { }   // dark where Windows' menus are dark
            MakeWindow(x, y);
            if (Of(path, space) is not IContextMenu menu) { Log.Write("windows menu: none for " + path); return 1; }
            handler = menu as IContextMenu3;
            nint popup = Win32.CreatePopupMenu();
            const int First = 1;
            if (menu.QueryContextMenu(popup, 0, First, 0x7FFF, 0 /* as on a right-click */) < 0) return 1;
            Win32.SetForegroundWindow(window);   // or it wouldn't close on a click elsewhere
            int picked = Win32.TrackPopupMenu(popup, 0x100 | 0x2 /* returns what was picked; either button picks */, x, y, 0, window, 0);
            if (picked >= First) Pick(menu, picked - First, path, new Win32.POINT { X = x, Y = y });
            Win32.DestroyMenu(popup);
            return 0;
        }
        catch (Exception e) { Log.Write("windows menu: " + e.Message); return 1; }
    }

    static void Pick(IContextMenu menu, int row, string path, Win32.POINT at)
    {
        // What Explorer does itself, it does: Ctrl+Z there, and the clipboard and the properties outlive this process.
        string verb = VerbOf(menu, row);
        if (verb is FileActions.Delete or FileActions.Cut or FileActions.Copy or FileActions.Paste or FileActions.Shortcut or FileActions.Properties)
        {
            FileActions.Do(path, verb);
            return;
        }
        var what = new Invocation
        {
            Size = sizeof(Invocation),
            Mask = 0x4000 | 0x20000000 | 0x100,   // with a point, and done when it returns where it can be
            Hwnd = window,
            Verb = row,
            VerbW = row,
            Show = 1,
            At = at,
        };
        int hr = menu.InvokeCommand(ref what);
        if (hr < 0) Log.Write($"windows menu: {verb} 0x{hr:X8}");
        OleFlushClipboard();
        // Some go on in the background here (packing a folder, a window of theirs): until nothing of it shows any more.
        long quiet = Environment.TickCount64;
        while (Environment.TickCount64 - quiet < 5000)
        {
            Win32.MSG msg;
            while (Win32.PeekMessageW(&msg, 0, 0, 0, Win32.PM_REMOVE)) { Win32.TranslateMessage(&msg); Win32.DispatchMessageW(&msg); }
            if (AnyWindow()) quiet = Environment.TickCount64;
            Win32.MsgWaitForMultipleObjects(0, null, false, 100, Win32.QS_ALLINPUT);
        }
    }

    /// <summary>Something of this process besides the menu's own (unseen) window is on the screen.</summary>
    static bool AnyWindow()
    {
        bool any = false;
        Win32.EnumWindows((h, _) =>
        {
            Win32.GetWindowThreadProcessId(h, out uint pid);
            any = pid == (uint)Environment.ProcessId && h != window && Win32.IsWindowVisible(h);
            return !any;
        }, 0);
        return any;
    }

    static void MakeWindow(int x, int y)
    {
        fixed (char* name = "GlassDockWindowsMenu")
        {
            var cls = new Win32.WNDCLASSEXW
            {
                Size = sizeof(Win32.WNDCLASSEXW),
                WndProc = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint>)&OnMessage,
                Instance = Win32.GetModuleHandleW(null),
                ClassName = name,
            };
            Win32.RegisterClassExW(&cls);
        }
        window = Win32.CreateWindowExW(Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST, "GlassDockWindowsMenu", "", Win32.WS_POPUP, x, y, 0, 0, 0, 0, Win32.GetModuleHandleW(null), 0);
        Win32.ShowWindow(window, Win32.SW_SHOW);   // nothing to see (no size), but it can be in front
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static nint OnMessage(nint hwnd, uint msg, nint w, nint l)
    {
        // Its submenus are filled as they open; rows with pictures of their own are measured and drawn; keys find rows.
        if (msg is 0x0117 or 0x002B or 0x002C or 0x0120 && handler is not null)
        {
            try { if (handler.HandleMenuMsg2(msg, w, l, out nint result) >= 0) return msg is 0x0120 ? result : msg is 0x0117 ? 0 : 1; }
            catch (Exception) { }
        }
        return Win32.DefWindowProcW(hwnd, msg, w, l);
    }

    /// <summary>For a check: the rows the menu would have, with Windows' names for them (nothing is shown).</summary>
    public static List<string> Rows(string path, bool space)
    {
        OleInitialize(0);
        var rows = new List<string>();
        if (Of(path, space) is not IContextMenu menu) return rows;
        handler = menu as IContextMenu3;
        nint popup = Win32.CreatePopupMenu();
        menu.QueryContextMenu(popup, 0, 1, 0x7FFF, 0);
        for (int i = 0, n = GetMenuItemCount(popup); i < n; i++)
        {
            var text = new char[256];
            int length = GetMenuStringW(popup, (uint)i, text, text.Length, 0x400);
            int id = GetMenuItemID(popup, i);
            nint sub = GetSubMenu(popup, i);
            if (sub != 0) handler?.HandleMenuMsg(0x0117, sub, i);
            rows.Add($"{new string(text, 0, length)}{(id > 0 ? $" [{VerbOf(menu, id - 1)}]" : "")}{(sub != 0 ? $" > {GetMenuItemCount(sub)}" : "")}");
        }
        Win32.DestroyMenu(popup);
        return rows;
    }

    [DllImport("user32.dll")] static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll")] static extern int GetMenuItemID(nint menu, int at);
    [DllImport("user32.dll")] static extern nint GetSubMenu(nint menu, int at);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetMenuStringW(nint menu, uint at, char[] text, int length, uint flags);
}
