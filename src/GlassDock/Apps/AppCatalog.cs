using System.Runtime.InteropServices;
using GlassDock.Core;

namespace GlassDock.Apps;

public sealed record CatalogApp(string Name, string ParsingName)
{
    /// <summary>What to open: works for desktop apps and Store apps alike.</summary>
    public string LaunchPath => @"shell:AppsFolder\" + ParsingName;
}

/// <summary>
/// Every app Windows considers launchable (the "All apps" list of the Start menu),
/// read from the shell's AppsFolder.
/// </summary>
public static class AppCatalog
{
    static readonly string[] Noise = ["uninstall", "readme", "help", "manual", "documentation", "website", "release notes", "license", "faq", .. Shell.Strings.CatalogNoiseWords];

    public static List<CatalogApp> Read()
    {
        var list = new List<CatalogApp>();
        try
        {
            var iidItem = typeof(IShellItem).GUID;
            if (SHCreateItemFromParsingName("shell:AppsFolder", 0, ref iidItem, out IShellItem folder) != 0) return list;
            var bhid = new Guid("94f60519-2850-4924-aa5a-d15e84868039");   // BHID_EnumItems
            var iidEnum = typeof(IEnumShellItems).GUID;
            folder.BindToHandler(0, ref bhid, ref iidEnum, out object enumObj);
            var items = (IEnumShellItems)enumObj;
            while (items.Next(1, out IShellItem item, out uint fetched) == 0 && fetched == 1)
            {
                try
                {
                    item.GetDisplayName(SIGDN_NORMALDISPLAY, out nint namePtr);
                    item.GetDisplayName(SIGDN_PARENTRELATIVEPARSING, out nint idPtr);
                    string name = Marshal.PtrToStringUni(namePtr) ?? "";
                    string id = Marshal.PtrToStringUni(idPtr) ?? "";
                    Marshal.FreeCoTaskMem(namePtr);
                    Marshal.FreeCoTaskMem(idPtr);
                    if (name.Length > 0 && id.Length > 0 && !Noise.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase)))
                        list.Add(new CatalogApp(name, id));
                }
                catch (Exception) { }
                finally { Marshal.ReleaseComObject(item); }
            }
            Marshal.ReleaseComObject(items);
            Marshal.ReleaseComObject(folder);
        }
        catch (Exception e) { Log.Write("app catalog: " + e.Message); }
        return list.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// The program file behind a Start menu entry, or null for Store apps and entries
    /// that don't point at a file. Desktop entries are either a path, a path inside a
    /// known folder ("{GUID}\app.exe"), or a shortcut the shell can resolve.
    /// </summary>
    public static string? TargetFile(CatalogApp app)
    {
        string id = app.ParsingName;
        if (AppLauncher.FileOf(id) is string direct) return direct;
        if (id.Length > 38 && id[0] == '{' && id[37] == '}' && Guid.TryParse(id[..38], out var folderId)
            && SHGetKnownFolderPath(ref folderId, 0, 0, out nint folderPtr) == 0)
        {
            string folder = Marshal.PtrToStringUni(folderPtr) ?? "";
            Marshal.FreeCoTaskMem(folderPtr);
            if (AppLauncher.FileOf(Path.Combine(folder, id[38..].TrimStart('\\'))) is string inFolder) return inFolder;
        }
        try
        {
            var iid = typeof(IShellItem2).GUID;
            if (SHCreateItemFromParsingName2(app.LaunchPath, 0, ref iid, out IShellItem2 item) != 0) return null;
            try
            {
                var key = LinkTargetParsingPath;
                return item.GetString(ref key, out string target) == 0 ? AppLauncher.FileOf(target) : null;
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        catch (Exception) { return null; }
    }

    const uint SIGDN_NORMALDISPLAY = 0, SIGDN_PARENTRELATIVEPARSING = 0x80018001;

    [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid FormatId; public uint PropertyId; }
    static readonly PropertyKey LinkTargetParsingPath = new() { FormatId = new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), PropertyId = 2 };

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, nint bindContext, ref Guid iid, out IShellItem item);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHCreateItemFromParsingName")]
    static extern int SHCreateItemFromParsingName2(string path, nint bindContext, ref Guid iid, out IShellItem2 item);

    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath(ref Guid id, uint flags, nint token, out nint path);

    [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem2
    {
        // IShellItem
        void BindToHandler(nint bindContext, ref Guid handler, ref Guid iid, out nint result);
        void GetParent(out nint parent);
        void GetDisplayName(uint sigdn, out nint name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(nint other, uint hint, out int order);
        // IShellItem2
        void GetPropertyStore(int flags, ref Guid iid, out nint store);
        void GetPropertyStoreWithCreateObject(int flags, nint createObject, ref Guid iid, out nint store);
        void GetPropertyStoreForKeys(nint keys, uint count, int flags, ref Guid iid, out nint store);
        void GetPropertyDescriptionList(ref PropertyKey type, ref Guid iid, out nint list);
        void Update(nint bindContext);
        void GetProperty(ref PropertyKey key, nint value);
        void GetCLSID(ref PropertyKey key, out Guid clsid);
        void GetFileTime(ref PropertyKey key, out long time);
        void GetInt32(ref PropertyKey key, out int value);
        [PreserveSig] int GetString(ref PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] out string value);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(nint bindContext, ref Guid handler, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint sigdn, out nint name);
    }

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, out IShellItem item, out uint fetched);
    }
}
