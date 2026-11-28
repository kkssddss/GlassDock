using System.Runtime.InteropServices;
using GlassDock.Core;

namespace GlassDock.Apps;

/// <summary>
/// Windows' own Open dialog, on a thread of its own so the shell keeps drawing while it's
/// up. Shortcuts come back as the .lnk itself (not where it points).
/// </summary>
public static class FilePicker
{
    /// <param name="filters">(name, patterns) pairs, e.g. ("Apps", "*.exe;*.lnk").</param>
    /// <returns>The chosen files; empty when the dialog was cancelled.</returns>
    public static Task<string[]> Pick(string title, (string name, string patterns)[] filters, bool many)
    {
        var done = new TaskCompletionSource<string[]>();
        var thread = new Thread(() =>
        {
            try { done.SetResult(Show(title, filters, many)); }
            catch (Exception e) { Log.Write("file picker: " + e.Message); done.SetResult([]); }
        }) { IsBackground = true, Name = "file picker" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    static string[] Show(string title, (string name, string patterns)[] filters, bool many)
    {
        const int chars = 32768;
        nint buffer = Marshal.AllocHGlobal(chars * 2);
        try
        {
            Marshal.Copy(new byte[chars * 2], 0, buffer, chars * 2);
            var ofn = new OPENFILENAME
            {
                lStructSize = Marshal.SizeOf<OPENFILENAME>(),
                lpstrFilter = string.Concat(filters.Select(f => f.name + "\0" + f.patterns + "\0")) + "\0",
                nFilterIndex = 1,
                lpstrFile = buffer,
                nMaxFile = chars,
                lpstrTitle = title,
                Flags = OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_NODEREFERENCELINKS | (many ? OFN_ALLOWMULTISELECT : 0),
            };
            if (!GetOpenFileNameW(ref ofn)) return [];
            // One file: its full path. Several: the folder, then each name, all ending in \0, then another \0.
            var parts = new List<string>();
            int offset = 0;
            while (true)
            {
                string part = Marshal.PtrToStringUni(buffer + offset * 2) ?? "";
                if (part.Length == 0) break;
                parts.Add(part);
                offset += part.Length + 1;
            }
            if (parts.Count <= 1) return [.. parts];
            return [.. parts.Skip(1).Select(name => Path.Combine(parts[0], name))];
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    const int OFN_NOCHANGEDIR = 0x8, OFN_ALLOWMULTISELECT = 0x200, OFN_PATHMUSTEXIST = 0x800, OFN_FILEMUSTEXIST = 0x1000,
        OFN_EXPLORER = 0x80000, OFN_NODEREFERENCELINKS = 0x100000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct OPENFILENAME
    {
        public int lStructSize;
        public nint hwndOwner, hInstance;
        public string lpstrFilter;
        public nint lpstrCustomFilter;
        public int nMaxCustFilter, nFilterIndex;
        public nint lpstrFile;
        public int nMaxFile;
        public nint lpstrFileTitle;
        public int nMaxFileTitle;
        public string? lpstrInitialDir, lpstrTitle;
        public int Flags;
        public short nFileOffset, nFileExtension;
        public string? lpstrDefExt;
        public nint lCustData, lpfnHook, lpTemplateName, pvReserved;
        public int dwReserved, FlagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode)] static extern bool GetOpenFileNameW(ref OPENFILENAME ofn);
}
