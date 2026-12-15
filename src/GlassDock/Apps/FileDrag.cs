using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using GlassDock.Core;
using GlassDock.Native;

namespace GlassDock.Apps;

/// <summary>
/// Drags a file or folder out of GlassDock as Explorer would: onto the desktop, into a folder, onto an app's
/// window (copied, moved or linked as the place it's let go wants, with Explorer's own picture of it under the
/// pointer). Returns once it's been let go; GlassDock's own drawing waits meanwhile.
///
/// What is on the desktop already isn't dropped on it again: Windows took that for a move of a file onto itself and
/// stopped with "the source and destination file names are the same" (12-11). The drag just ends there, and Start says so.
/// </summary>
public static class FileDrag
{
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint bindContext, ref Guid handler, ref Guid riid, out nint result);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, nint bindContext, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
    [DllImport("shell32.dll")] static extern int SHDoDragDrop(nint hwnd, nint data, [MarshalAs(UnmanagedType.Interface)] IDropSource source, uint effects, out uint effect);
    [DllImport("ole32.dll")] static extern int OleInitialize(nint reserved);

    static Guid DataObjectHandler = new("b8c0bd9f-ed24-455c-83e6-d5390c4fe8c4");   // BHID_DataObject
    static Guid DataObject = new("0000010e-0000-0000-C000-000000000046");          // IID_IDataObject
    const uint Copy = 1, Move = 2, Link = 4;
    static bool ole;

    [ComImport, Guid("00000121-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDropSource
    {
        [PreserveSig] int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)] bool escape, uint keys);
        [PreserveSig] int GiveFeedback(uint effect);
    }

    /// <summary>Asked by Windows all through a drag: go on, drop or stop, and which pointer to show.</summary>
    sealed class Source(nint data, bool onDesktop) : IDropSource
    {
        const int GoOn = 0, Drop = 0x40100, Cancel = 0x40101, UsualPointers = 0x40102;
        /// <summary>It was let go over the desktop it is on already.</summary>
        public bool Home { get; private set; }
        readonly IDataObject? shown = Marshal.GetObjectForIUnknown(data) as IDataObject;

        public int QueryContinueDrag(bool escape, uint keys)
        {
            if (escape) return Cancel;
            if ((keys & 1) != 0) return GoOn;   // the left button is still down
            Home = onDesktop && Win32.GetCursorPos(out var at) && OverDesktop(at);
            return Home ? Cancel : Drop;
        }

        /// <summary>Over a place that shows the file's picture (Explorer, the desktop) Windows draws what a drop does there with it.</summary>
        public int GiveFeedback(uint effect)
        {
            try
            {
                if (Value("IsShowingLayered") == 0 || Value("DragWindow") is not (var window and not 0)) return UsualPointers;
                Win32.SetCursor(Win32.LoadCursorW(0, 32512));   // the plain arrow
                SendMessageW((nint)window, 0x402, (effect & 7) switch { 0 => 1, Move => 2, Copy => 3, _ => 4 }, 0);   // WM_USER + 2: the sign beside the picture
                SendMessageW((nint)window, 0x403, 0, 0);                                                              // WM_USER + 3: draw it again
                return 0;
            }
            catch (Exception) { return UsualPointers; }
        }

        /// <summary>One of the numbers Windows keeps in the dragged data while it shows the picture (0 when it isn't there).</summary>
        uint Value(string name)
        {
            if (shown is null) return 0;
            var format = new FORMATETC { cfFormat = unchecked((short)RegisterClipboardFormatW(name)), dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
            if (shown.QueryGetData(ref format) != 0) return 0;
            shown.GetData(ref format, out var medium);
            try
            {
                nint at = GlobalLock(medium.unionmember);
                uint value = at == 0 ? 0 : (uint)Marshal.ReadInt32(at);
                GlobalUnlock(medium.unionmember);
                return value;
            }
            finally { ReleaseStgMedium(ref medium); }
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormatW(string name);
    [DllImport("user32.dll")] static extern nint SendMessageW(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd, uint which);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint memory);
    [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    /// <summary>Nothing but the desktop (its icons or the wallpaper) is at this point of the screen.</summary>
    public static bool OverDesktop(Win32.POINT at) =>
        Win32.WindowFromPoint(at) is var window and not 0 && Win32.ClassName(GetAncestor(window, 2)) is "Progman" or "WorkerW";

    /// <summary>It is right on the desktop (the user's or the shared one), not in a folder there.</summary>
    public static bool OnDesktop(string path) =>
        Path.GetDirectoryName(path) is { } folder && DesktopFiles.Roots.Any(r => r.TrimEnd('\\').Equals(folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

    /// <param name="hwnd">The window it's dragged from.</param>
    /// <returns>True when it was let go on the desktop it is on already: nothing was moved, only dragged out of where GlassDock shows it.</returns>
    public static bool Start(nint hwnd, string path)
    {
        IShellItem? item = null;
        nint data = 0;
        try
        {
            if (!ole) ole = OleInitialize(0) >= 0;   // once, on this (the UI) thread
            if (!ole) return false;
            var iid = typeof(IShellItem).GUID;
            SHCreateItemFromParsingName(path, 0, ref iid, out item);
            if (item.BindToHandler(0, ref DataObjectHandler, ref DataObject, out data) < 0 || data == 0) return false;
            var source = new Source(data, OnDesktop(path));
            SHDoDragDrop(hwnd, data, source, Copy | Move | Link, out _);
            return source.Home;
        }
        catch (Exception e) { Log.Write("drag out: " + e.Message); return false; }
        finally
        {
            if (data != 0) Marshal.Release(data);
            if (item is not null) Marshal.ReleaseComObject(item);
        }
    }
}
