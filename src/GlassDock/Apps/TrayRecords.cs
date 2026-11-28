using System.Runtime.InteropServices;
using GlassDock.Native;

namespace GlassDock.Apps;

/// <summary>
/// Explorer's own records of the notification-area icons, read (only read) from its memory.
///
/// A program tells the taskbar once, when it adds its icon, which window to notify about clicks
/// and with which message. Most programs tell it again when asked ("TaskbarCreated", see
/// <see cref="TrayHost"/>), but some never do (Riot Client, Riot Vanguard), and there is no API
/// to ask Explorer. Explorer keeps one record per icon: two pointers to the record's code tables
/// 24 and 16 bytes before the window handle, then the icon id at +8, its GUID at +12, the
/// version it asked for at +68 and its callback message at +72 (Windows 11, seen on build 26300).
///
/// Nothing is taken on trust: the records are used only when, for icons GlassDock already
/// knows for sure (they told GlassDock themselves), the same layout gives back exactly their
/// window, id and message. Otherwise (another Windows version laid them out differently)
/// nothing is returned and nothing is guessed.
/// </summary>
public static unsafe class TrayRecords
{
    public readonly record struct Record(nint Hwnd, uint Id, Guid? Guid, uint Version, uint Callback);

    const int First = -24, Second = -16, IdAt = 8, GuidAt = 12, VersionAt = 68, CallbackAt = 72, End = 80;

    /// <summary>The records of icons whose window still exists, or null when the layout couldn't be confirmed.</summary>
    public static List<Record>? Read(IReadOnlyCollection<TrayHost.Icon> known)
    {
        Win32.GetWindowThreadProcessId(GetShellWindow(), out uint explorer);
        if (explorer == 0) return null;
        nint process = OpenProcess(0x0410 /* query information, read memory */, false, explorer);
        if (process == 0) return null;
        var found = new List<(long A, long B, Record R)>();
        try
        {
            byte[] buffer = [];
            long address = 0;
            while (VirtualQueryEx(process, (nint)address, out var region, sizeof(MEMORY_BASIC_INFORMATION)) != 0)
            {
                long size = (long)region.RegionSize;
                // Committed private read-write memory (Explorer's heap), not guard pages.
                if (region.State == 0x1000 && region.Type == 0x20000 && (region.Protect & 0x04) != 0 && (region.Protect & 0x100) == 0 && size < (256L << 20))
                {
                    if (buffer.Length < size) buffer = new byte[size];
                    if (ReadProcessMemory(process, region.BaseAddress, buffer, (nint)size, out nint read))
                        Collect(buffer, (int)Math.Min(size, read), found);
                }
                address = (long)region.BaseAddress + size;
                if (address <= 0) break;
            }
        }
        finally { CloseHandle(process); }

        // The layout holds when it gives back icons GlassDock knows for sure, two at least.
        var sure = known.Where(k => k.Callback != 0).Select(k => ((long)k.Hwnd, k.Id, k.Callback)).ToHashSet();
        var tables = found.Where(f => sure.Contains(((long)f.R.Hwnd, f.R.Id, f.R.Callback)))
            .GroupBy(f => (f.A, f.B))
            .Select(g => (g.Key, Icons: g.Select(f => f.R.Hwnd).Distinct().Count()))
            .OrderByDescending(g => g.Icons).FirstOrDefault();
        if (tables.Icons < 2) return null;
        return found.Where(f => (f.A, f.B) == tables.Key && Win32.IsWindow(f.R.Hwnd))
            .Select(f => f.R).DistinctBy(r => (r.Hwnd, r.Id)).ToList();
    }

    /// <summary>Everything in the block shaped like a record: two code pointers, a 32-bit window handle, a message from WM_USER up.</summary>
    static void Collect(byte[] buffer, int length, List<(long, long, Record)> found)
    {
        fixed (byte* b = buffer)
        {
            for (int i = -First; i + End <= length; i += 8)
            {
                long a = *(long*)(b + i + First);
                if ((ulong)a >> 40 != 0x7F) continue;
                long c = *(long*)(b + i + Second);
                if ((ulong)c >> 40 != 0x7F) continue;
                long hwnd = *(long*)(b + i);
                if (hwnd <= 0 || hwnd > 0xFFFFFFFF) continue;
                uint callback = *(uint*)(b + i + CallbackAt), version = *(uint*)(b + i + VersionAt);
                if (callback < 0x400 || callback > 0xFFFF || version > 4) continue;
                var guid = *(Guid*)(b + i + GuidAt);
                found.Add((a, c, new Record((nint)hwnd, *(uint*)(b + i + IdAt), guid == Guid.Empty ? null : guid, version, callback)));
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORY_BASIC_INFORMATION
    {
        public nint BaseAddress, AllocationBase;
        public uint AllocationProtect, PartitionId;
        public nuint RegionSize;
        public uint State, Protect, Type, Padding;
    }

    [DllImport("user32.dll")] static extern nint GetShellWindow();
    [DllImport("kernel32.dll")] static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern nint VirtualQueryEx(nint process, nint address, out MEMORY_BASIC_INFORMATION info, nint size);
    [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(nint process, nint address, byte[] buffer, nint size, out nint read);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
}
