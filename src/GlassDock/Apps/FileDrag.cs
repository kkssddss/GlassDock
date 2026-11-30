using System.Runtime.InteropServices;
using GlassDock.Core;

namespace GlassDock.Apps;

/// <summary>
/// Drags a file or folder out of GlassDock as Explorer would: onto the desktop, into a folder, onto an app's
/// window (copied, moved or linked as the place it's let go wants, with Explorer's own picture of it under the
/// pointer). Returns once it's been let go; GlassDock's own drawing waits meanwhile.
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
    [DllImport("shell32.dll")] static extern int SHDoDragDrop(nint hwnd, nint data, nint source, uint effects, out uint effect);
    [DllImport("ole32.dll")] static extern int OleInitialize(nint reserved);

    static Guid DataObjectHandler = new("b8c0bd9f-ed24-455c-83e6-d5390c4fe8c4");   // BHID_DataObject
    static Guid DataObject = new("0000010e-0000-0000-C000-000000000046");          // IID_IDataObject
    const uint Copy = 1, Move = 2, Link = 4;
    static bool ole;

    /// <param name="hwnd">The window it's dragged from.</param>
    public static void Start(nint hwnd, string path)
    {
        IShellItem? item = null;
        nint data = 0;
        try
        {
            if (!ole) ole = OleInitialize(0) >= 0;   // once, on this (the UI) thread
            if (!ole) return;
            var iid = typeof(IShellItem).GUID;
            SHCreateItemFromParsingName(path, 0, ref iid, out item);
            if (item.BindToHandler(0, ref DataObjectHandler, ref DataObject, out data) < 0 || data == 0) return;
            SHDoDragDrop(hwnd, data, 0, Copy | Move | Link, out _);
        }
        catch (Exception e) { Log.Write("drag out: " + e.Message); }
        finally
        {
            if (data != 0) Marshal.Release(data);
            if (item is not null) Marshal.ReleaseComObject(item);
        }
    }
}
