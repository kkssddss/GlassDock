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

    /// <summary>Returns the icon as premultiplied BGRA pixels, or null when the shell has none.</summary>
    public static Pixels? Load(string parsingName, int size)
    {
        Guid iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(parsingName, 0, ref iid, out var factory) != 0 || factory is null)
            return null;
        try
        {
            if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_ICONONLY, out nint hbitmap) != 0)
                return null;
            try
            {
                var ds = new DIBSECTION();
                GetObject(hbitmap, Marshal.SizeOf<DIBSECTION>(), ref ds);
                if (ds.dsBm.bmBits == 0 || ds.dsBm.bmBitsPixel != 32)
                    return null;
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
