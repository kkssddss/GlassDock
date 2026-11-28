using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Xml.Linq;
using GlassDock.Core;

namespace GlassDock.Apps;

/// <summary>
/// An app's taskbar jump list, read from the same files the taskbar reads, and only when the app's menu
/// opens: nothing runs in the background and nothing is kept.
///
/// Windows files a jump list under the app's AppUserModelID: the one its windows or its shortcut carry,
/// its package's when it's a Store app, or else the one Windows makes up from its program file's path
/// (the known folder it's in as a GUID, then the rest). What the app set up itself (its tasks, such as
/// "New window", and categories of its own) is in CustomDestinations\&lt;hash of the ID&gt;.customDestinations-ms,
/// a list of saved shortcuts that Windows' own ShellLink object loads; what it opened lately is given by
/// IApplicationDocumentLists. An app that set up no list of its own gets the recent one, as on the taskbar.
/// </summary>
public static class JumpLists
{
    /// <summary>
    /// One line of a jump list: a file or folder the app opened (opened with the app), or a shortcut it
    /// put there (<see cref="IsLink"/>: a program with arguments to run, as a task is).
    /// </summary>
    public sealed record Item(string Name, string Path, string? Args = null, string? WorkingDir = null, bool IsLink = false);

    public enum Kind { Tasks, Recent, Frequent, Own }

    /// <summary>A part of a jump list under one heading: the app's tasks, its recent or frequent items, or a category of its own (with its title).</summary>
    public sealed record Group(Kind Kind, string? Title, List<Item> Items);

    /// <summary>A jump list, with the AppUserModelID it was filed under (which its tasks are run as, for a Store app).</summary>
    public sealed record JumpList(string AppId, List<Group> Groups);

    /// <summary>The jump list of the app run from <paramref name="exe"/> (with its shortcut and windows, when known); null when it has none.</summary>
    public static JumpList? Read(string exe, string? shortcut, IEnumerable<nint> windows, int count = 8)
    {
        foreach (var id in IdsOf(exe, shortcut, windows))
        {
            var groups = Own(id, count);
            if (groups is null)
            {
                var recent = Known(id, ADLT_RECENT, count);
                groups = recent.Count > 0 ? [new Group(Kind.Recent, null, recent)] : [];
            }
            if (groups.Count > 0) return new JumpList(id, groups);
        }
        return null;
    }

    /// <summary>
    /// Runs one of a jump list's shortcuts as the taskbar would: a Store app's own program through Windows
    /// (so it runs as that app, with the arguments), anything else directly.
    /// </summary>
    public static void Run(JumpList list, Item item)
    {
        if (list.AppId.Contains('!') && item.Path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) && Activate(list.AppId, item.Args)) return;
        AppLauncher.Open(item.Path, item.Args, item.WorkingDir);
    }

    /// <summary>The IDs an app's list may be filed under, most particular first.</summary>
    public static IEnumerable<string> IdsOf(string exe, string? shortcut, IEnumerable<nint> windows) =>
        AppIds(exe, shortcut, windows).Distinct(StringComparer.OrdinalIgnoreCase);

    static IEnumerable<string> AppIds(string exe, string? shortcut, IEnumerable<nint> windows)
    {
        const string appsFolder = @"shell:AppsFolder\";
        if (exe.StartsWith(appsFolder, StringComparison.OrdinalIgnoreCase)) yield return exe[appsFolder.Length..];
        foreach (var w in windows)
        {
            if (WindowAppId(w) is { } id) yield return id;
            if (ProcessAppId(w) is { } package) yield return package;
        }
        if (shortcut is not null && FileAppId(shortcut) is { } own) yield return own;
        if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            if (exe.Equals(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), StringComparison.OrdinalIgnoreCase))
                yield return "Microsoft.Windows.Explorer";
            if (PackageAppId(exe) is { } packaged) yield return packaged;
            if (FileAppId(exe) is { } exeId) yield return exeId;
            if (Implicit(exe) is { } made) yield return made;
            yield return exe;
        }
    }

    // ---------------- what the app set up itself ----------------

    const uint Footer = 0xBABFFBAB;
    static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");

    /// <summary>The list the app set up itself, in the taskbar's order (its tasks last); null when it set up none.</summary>
    static List<Group>? Own(string appId, int count)
    {
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Windows\Recent\CustomDestinations", Hash(appId) + ".customDestinations-ms");
        byte[] b;
        try
        {
            if (!File.Exists(file)) return null;
            b = File.ReadAllBytes(file);
        }
        catch (Exception) { return null; }
        if (b.Length < 12 || U32(b, 0) != 2) return null;

        var groups = new List<Group>();
        IStream? stream = null;
        nint position = Marshal.AllocHGlobal(8);
        try
        {
            stream = SHCreateMemStream(b, (uint)b.Length);
            uint categories = U32(b, 4);
            int at = 12;
            for (uint c = 0; c < categories && at + 4 <= b.Length; c++)
            {
                uint type = U32(b, at);
                at += 4;
                if (type == 1)
                {
                    // one of Windows' own: 1 is frequent, 2 recent
                    if (at + 4 > b.Length) break;
                    bool frequent = U32(b, at) == 1;
                    at += 4;
                    var known = Known(appId, frequent ? ADLT_FREQUENT : ADLT_RECENT, count);
                    if (known.Count > 0) groups.Add(new Group(frequent ? Kind.Frequent : Kind.Recent, null, known));
                }
                else if (type is 0 or 2)
                {
                    string? title = null;
                    if (type == 0)
                    {
                        if (at + 2 > b.Length) break;
                        int chars = b[at] | b[at + 1] << 8;
                        at += 2;
                        if (at + chars * 2 > b.Length) break;
                        title = Indirect(Encoding.Unicode.GetString(b, at, chars * 2));
                        at += chars * 2;
                    }
                    if (at + 4 > b.Length) break;
                    uint entries = U32(b, at);
                    at += 4;
                    var items = new List<Item>();
                    bool whole = true;
                    for (uint e = 0; e < entries; e++)
                    {
                        // each a saved object: its class, then what it wrote; only shortcuts are read (their length is only known once loaded)
                        if (at + 16 > b.Length || new Guid(b.AsSpan(at, 16)) != ClsidShellLink) { whole = false; break; }
                        stream.Seek(at + 16, 0 /* STREAM_SEEK_SET */, 0);
                        var item = LoadLink(stream);
                        stream.Seek(0, 1 /* STREAM_SEEK_CUR */, position);
                        long next = Marshal.ReadInt64(position);
                        if (item is null || next <= at + 16) { whole = false; break; }
                        at = (int)next;
                        if (item.Name.Length > 0 && (type == 2 || items.Count < count)) items.Add(item);
                    }
                    if (items.Count > 0) groups.Add(new Group(type == 2 ? Kind.Tasks : Kind.Own, title, items));
                    if (!whole) break;
                }
                else break;
                if (at + 4 <= b.Length && U32(b, at) == Footer) at += 4;
            }
        }
        catch (Exception e) { Log.Write($"jump list {appId}: {e.Message}"); }
        finally
        {
            Marshal.FreeHGlobal(position);
            if (stream is not null) Marshal.ReleaseComObject(stream);
        }
        // the tasks go last, as on the taskbar
        return [.. groups.Where(g => g.Kind != Kind.Tasks), .. groups.Where(g => g.Kind == Kind.Tasks)];
    }

    static readonly PropertyKey TitleKey = new(new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), 2);
    static readonly PropertyKey SeparatorKey = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 6);

    /// <summary>A shortcut loaded from where the stream is; a separator comes back with an empty name.</summary>
    static Item? LoadLink(IStream stream)
    {
        object? link = null;
        try
        {
            link = Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidShellLink, true)!);
            if (link is not IPersistStream persist || persist.Load(stream) != 0 || link is not IShellLinkW shell) return null;
            string? title = null;
            if (link is IPropertyStore store)
            {
                if (Flag(store, SeparatorKey)) return new Item("", "", IsLink: true);
                title = Text(store, TitleKey);
            }
            var sb = new StringBuilder(2048);
            string path = shell.GetPath(sb, sb.Capacity, 0, 0) == 0 ? sb.ToString() : "";
            sb.Clear();
            string args = shell.GetArguments(sb, sb.Capacity) == 0 ? sb.ToString() : "";
            sb.Clear();
            string dir = shell.GetWorkingDirectory(sb, sb.Capacity) == 0 ? sb.ToString() : "";
            if (string.IsNullOrWhiteSpace(title))
            {
                sb.Clear();
                title = shell.GetDescription(sb, sb.Capacity) == 0 ? sb.ToString() : null;
            }
            title = Indirect(title);
            if (string.IsNullOrWhiteSpace(title)) title = Path.GetFileNameWithoutExtension(path);
            return new Item(title ?? "", path, args.Length > 0 ? args : null, dir.Length > 0 ? dir : null, IsLink: true);
        }
        catch (Exception) { return null; }
        finally { if (link is not null) Marshal.ReleaseComObject(link); }
    }

    /// <summary>The file name Windows gives an app's lists: the CRC-64 of its AppUserModelID in capitals.</summary>
    static string Hash(string appId)
    {
        const ulong poly = 0x92C64265D32139A4;
        ulong crc = ulong.MaxValue;
        foreach (byte x in Encoding.Unicode.GetBytes(appId.ToUpperInvariant()))
        {
            crc ^= x;
            for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? crc >> 1 ^ poly : crc >> 1;
        }
        return crc.ToString("x");
    }

    static uint U32(byte[] b, int at) => BitConverter.ToUInt32(b, at);

    /// <summary>A "@file,-id" resource string as the text it stands for.</summary>
    static string? Indirect(string? text)
    {
        if (text is null || !text.StartsWith('@')) return text;
        var sb = new StringBuilder(512);
        return SHLoadIndirectString(text, sb, (uint)sb.Capacity, 0) == 0 ? sb.ToString() : text;
    }

    // ---------------- what it opened lately ----------------

    const int ADLT_RECENT = 0, ADLT_FREQUENT = 1;

    static List<Item> Known(string appId, int type, int count)
    {
        var list = new List<Item>();
        object? lists = null;
        try
        {
            lists = Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidApplicationDocumentLists, true)!);
            if (lists is not IApplicationDocumentLists docs) return list;
            docs.SetAppID(appId);
            var iid = typeof(IObjectArray).GUID;
            if (docs.GetList(type, (uint)count, ref iid, out var found) != 0 || found is not IObjectArray array) return list;
            try
            {
                array.GetCount(out uint n);
                var itemIid = typeof(IShellItem).GUID;
                for (uint i = 0; i < n && list.Count < count; i++)
                {
                    if (array.GetAt(i, ref itemIid, out var o) != 0 || o is not IShellItem item) continue;
                    try
                    {
                        string? path = Name(item, SIGDN_FILESYSPATH) ?? Name(item, SIGDN_DESKTOPABSOLUTEPARSING);
                        string? name = Name(item, SIGDN_NORMALDISPLAY);
                        if (path is not null && name is not null && !list.Any(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
                            list.Add(new Item(name, path));
                    }
                    finally { Marshal.ReleaseComObject(item); }
                }
            }
            finally { Marshal.ReleaseComObject(array); }
        }
        catch (Exception e) { Log.Write($"jump list {appId}: {e.Message}"); }
        finally { if (lists is not null) Marshal.ReleaseComObject(lists); }
        return list;
    }

    static string? Name(IShellItem item, uint sigdn)
    {
        if (item.GetDisplayName(sigdn, out nint p) != 0 || p == 0) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    // ---------------- an app's AppUserModelID ----------------

    static readonly PropertyKey AppUserModelId = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);

    static string? WindowAppId(nint window)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(window, ref iid, out var o) != 0 || o is not IPropertyStore store) return null;
        try { return Text(store, AppUserModelId); }
        finally { Marshal.ReleaseComObject(store); }
    }

    /// <summary>A Store app's ID, from the process that owns the window.</summary>
    static string? ProcessAppId(nint window)
    {
        GetWindowThreadProcessId(window, out uint pid);
        nint h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == 0) return null;
        try
        {
            uint size = 512;
            var sb = new StringBuilder((int)size);
            return GetApplicationUserModelId(h, ref size, sb) == 0 && sb.Length > 0 ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>
    /// A Store app's ID from where its program is (…\WindowsApps\Name_Version_Arch_Resource_Publisher\…):
    /// its package family, then the ID its package's manifest gives the application run from that program.
    /// </summary>
    static string? PackageAppId(string exe)
    {
        const string apps = @"\WindowsApps\";
        int at = exe.IndexOf(apps, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        int start = at + apps.Length, end = exe.IndexOf('\\', start);
        if (end < 0) return null;
        var parts = exe[start..end].Split('_');
        if (parts.Length < 5) return null;
        string family = parts[0] + "_" + parts[^1];
        try
        {
            string program = exe[(end + 1)..];
            var applications = XDocument.Load(Path.Combine(exe[..end], "AppxManifest.xml")).Descendants().Where(x => x.Name.LocalName == "Application").ToList();
            var app = applications.FirstOrDefault(x => string.Equals((string?)x.Attribute("Executable"), program, StringComparison.OrdinalIgnoreCase))
                ?? (applications.Count == 1 ? applications[0] : null);
            return (string?)app?.Attribute("Id") is { Length: > 0 } id ? family + "!" + id : null;
        }
        catch (Exception) { return null; }
    }

    static string? FileAppId(string path)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreFromParsingName(path, 0, 0 /* GPS_DEFAULT */, ref iid, out var o) != 0 || o is not IPropertyStore store) return null;
        try { return Text(store, AppUserModelId); }
        finally { Marshal.ReleaseComObject(store); }
    }

    static string? Text(IPropertyStore store, PropertyKey key)
    {
        var k = key;
        if (store.GetValue(ref k, out var v) != 0) return null;
        try { return v.Type == 31 /* VT_LPWSTR */ && v.Pointer != 0 ? Marshal.PtrToStringUni(v.Pointer) : null; }
        finally { PropVariantClear(ref v); }
    }

    static bool Flag(IPropertyStore store, PropertyKey key)
    {
        var k = key;
        if (store.GetValue(ref k, out var v) != 0) return false;
        try { return v.Type == 11 /* VT_BOOL */ && (short)v.Pointer != 0; }
        finally { PropVariantClear(ref v); }
    }

    /// <summary>The AppUserModelID Windows gives a program that names none: the known folder it's in, as a GUID, then the rest of its path.</summary>
    static string? Implicit(string exe)
    {
        (string guid, Guid id)[] folders =
        [
            ("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", new("7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E")),   // Program Files (x86)
            ("{6D809377-6AF0-444B-8957-A3773F02200E}", new("6D809377-6AF0-444B-8957-A3773F02200E")),   // Program Files
            ("{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}", new("D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27")),   // SysWOW64
            ("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", new("1AC14E77-02E7-4E5D-B744-2EB1AE5198B7")),   // System32
            ("{F38BF404-1D43-42F2-9305-67DE0B28FC23}", new("F38BF404-1D43-42F2-9305-67DE0B28FC23")),   // Windows
            ("{5CD7AEE2-2219-4A67-B85D-6C9CE15660CB}", new("5CD7AEE2-2219-4A67-B85D-6C9CE15660CB")),   // AppData\Local\Programs
            ("{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}", new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091")),   // AppData\Local
            ("{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}", new("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D")),   // AppData\Roaming
        ];
        foreach (var (name, id) in folders)
        {
            var guid = id;
            if (SHGetKnownFolderPath(ref guid, 0, 0, out nint p) != 0 || p == 0) continue;
            string folder;
            try { folder = Marshal.PtrToStringUni(p)!.TrimEnd('\\'); }
            finally { Marshal.FreeCoTaskMem(p); }
            if (exe.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)) return name + exe[folder.Length..];
        }
        return null;
    }

    // ---------------- running a Store app ----------------

    static bool Activate(string appId, string? args)
    {
        object? manager = null;
        try
        {
            manager = Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidApplicationActivationManager, true)!);
            return manager is IApplicationActivationManager m && m.ActivateApplication(appId, args, 0, out _) == 0;
        }
        catch (Exception e)
        {
            Log.Write($"activate {appId}: {e.Message}");
            return false;
        }
        finally { if (manager is not null) Marshal.ReleaseComObject(manager); }
    }

    // ---------------- interop ----------------

    static readonly Guid ClsidApplicationDocumentLists = new("86BEC222-30F2-47E0-9F25-60D11CD75C28");
    static readonly Guid ClsidApplicationActivationManager = new("45BA127D-10A8-46EA-8AB7-56EA9078943C");
    const uint SIGDN_NORMALDISPLAY = 0, SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000, SIGDN_FILESYSPATH = 0x80058000;
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    readonly struct PropertyKey(Guid format, uint id)
    {
        readonly Guid Format = format;
        readonly uint Id = id;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropVariant
    {
        public ushort Type;
        ushort reserved1, reserved2, reserved3;
        public nint Pointer;
        nint more;
    }

    [ComImport, Guid("3c594f9f-9f30-47a1-979a-c9e83d3d0a06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationDocumentLists
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        [PreserveSig] int GetList(int listType, uint itemsDesired, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object list);
    }

    [ComImport, Guid("92CA9DCD-5622-4bba-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IObjectArray
    {
        void GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object item);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(nint bindContext, ref Guid handler, ref Guid iid, out nint result);
        void GetParent(out nint parent);
        [PreserveSig] int GetDisplayName(uint sigdn, out nint name);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("00000109-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPersistStream
    {
        void GetClassID(out Guid classId);
        [PreserveSig] int IsDirty();
        [PreserveSig] int Load(IStream stream);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, nint findData, uint flags);
        [PreserveSig] int GetIDList(out nint idList);
        [PreserveSig] int SetIDList(nint idList);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int size);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int size);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
    }

    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationActivationManager
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId, [MarshalAs(UnmanagedType.LPWStr)] string? arguments, int options, out uint processId);
    }

    [DllImport("shlwapi.dll")]
    static extern IStream SHCreateMemStream(byte[] data, uint size);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int SHLoadIndirectString(string source, StringBuilder text, uint size, nint reserved);

    [DllImport("shell32.dll")]
    static extern int SHGetPropertyStoreForWindow(nint hwnd, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object store);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetPropertyStoreFromParsingName(string path, nint bindContext, int flags, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object store);

    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath(ref Guid id, uint flags, nint token, out nint path);

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PropVariant value);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [DllImport("kernel32.dll")]
    static extern nint OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetApplicationUserModelId(nint process, ref uint size, StringBuilder appId);
}
