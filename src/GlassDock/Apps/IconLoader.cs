using System.Runtime.InteropServices;
using GlassDock.Graphics;

namespace GlassDock.Apps;

/// <summary>
/// Large app icons with alpha, straight from the Windows shell: works for .exe,
/// .lnk and "shell:AppsFolder\..." parsing names (Store apps included).
/// </summary>
public static class IconLoader
{
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out nint bitmap);
    }

    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public nint bmBits; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
    [StructLayout(LayoutKind.Sequential)] struct DIBSECTION { public BITMAP dsBm; public BITMAPINFOHEADER dsBmih; public int f0, f1, f2; public nint dshSection; public int dsOffset; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, nint bindContext, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);

    [DllImport("gdi32.dll")] static extern int GetObject(nint handle, int size, ref DIBSECTION section);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint handle);

    const int SIIGBF_ICONONLY = 0x4;

    /// <summary>
    /// Returns the icon as premultiplied BGRA pixels, or null when there is none. <paramref name="note"/> is
    /// null when the shell gave it, else what happened (for the log).
    /// </summary>
    public static Pixels? Load(string parsingName, int size, out string? note)
    {
        // A Store app's program saved before an update names a version folder that is gone (see PackagePaths).
        string current = PackagePaths.Current(parsingName);
        var pixels = FromShell(current, size, out note);
        if (pixels is not null && current != parsingName) note = "from the installed version: " + current;
        return pixels;
    }

    static Pixels? FromShell(string parsingName, int size, out string? why)
    {
        why = null;
        Guid iid = typeof(IShellItemImageFactory).GUID;
        int hr = SHCreateItemFromParsingName(parsingName, 0, ref iid, out var factory);
        if (hr != 0 || factory is null)
        {
            why = $"the shell has no item for it (0x{hr:X8})";
            return null;
        }
        try
        {
            hr = factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_ICONONLY, out nint hbitmap);
            if (hr != 0)
            {
                why = $"the shell has no image for it (0x{hr:X8})";
                return null;
            }
            try
            {
                var ds = new DIBSECTION();
                GetObject(hbitmap, Marshal.SizeOf<DIBSECTION>(), ref ds);
                if (ds.dsBm.bmBits == 0 || ds.dsBm.bmBitsPixel != 32)
                {
                    why = $"the shell's image is not 32-bit pixels ({ds.dsBm.bmBitsPixel} bits, bits {(ds.dsBm.bmBits != 0 ? "there" : "none")})";
                    return null;
                }
                int w = ds.dsBm.bmWidth, h = ds.dsBm.bmHeight, stride = ds.dsBm.bmWidthBytes;
                bool bottomUp = ds.dsBmih.biHeight > 0;
                var pixels = new Pixels(w, h, new byte[w * h * 4]);
                for (int y = 0; y < h; y++)
                {
                    int srcRow = bottomUp ? h - 1 - y : y;
                    Marshal.Copy(ds.dsBm.bmBits + srcRow * stride, pixels.Data, y * pixels.Stride, pixels.Stride);
                }
                return pixels;   // the shell hands out premultiplied BGRA already
            }
            finally
            {
                DeleteObject(hbitmap);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }
}
