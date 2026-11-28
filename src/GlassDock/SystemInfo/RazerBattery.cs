using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using GlassDock.Core;
using Microsoft.Win32.SafeHandles;

namespace GlassDock.SystemInfo;

/// <summary>
/// Battery of Razer wireless mice and keyboards. They use Razer's own 2.4 GHz receivers,
/// so Windows never learns their battery (only Razer Synapse does); this asks the
/// receiver directly with Razer's HID protocol, as documented by the OpenRazer project
/// and used by tools like razer-battery-report: a 90-byte feature report
///   status, transaction id, remaining packets (2, big-endian), protocol, data size,
///   command class, command id, 80 argument bytes, CRC (XOR of bytes 2..87), reserved
/// with report id 0 in front. "Battery level" is class 0x07 id 0x80 (level 0-255 in
/// argument 1), "charging" is 0x07 0x84. Both only read; nothing on the device changes.
/// A device that's asleep doesn't answer; its last level is kept for a while.
/// </summary>
public static partial class RazerBattery
{
    const ushort Vendor = 0x1532;

    // Product id → name, transaction ids to try (the first that answers is remembered), wait before reading the answer.
    static readonly Dictionary<ushort, (string name, byte[] tids, int waitMs)> Known = new()
    {
        [0x00C1] = ("Razer Viper V3 Pro", [0x1F], 60),                             // through its receiver
        [0x00C0] = ("Razer Viper V3 Pro", [0x1F], 31),                             // on the cable
        [0x0290] = ("Razer DeathStalker V2 Pro", [0x9F, 0x1F, 0x3F, 0xFF], 60),
        [0x0292] = ("Razer DeathStalker V2 Pro", [0x9F, 0x1F, 0x3F, 0xFF], 31),
    };
    static readonly byte[] Fallback = [0x1F, 0x3F, 0xFF, 0x9F];

    sealed record Reading(int Percent, bool Charging, DateTime At);
    static readonly Dictionary<string, Reading> last = new();
    static readonly Dictionary<ushort, (string path, byte tid)> working = new();
    static readonly object gate = new();

    /// <summary>Every Razer device that answers (or answered in the last 15 minutes), one entry per name.</summary>
    public static List<DeviceBattery> Read()
    {
        lock (gate)
        {
            var result = new Dictionary<string, DeviceBattery>();
            foreach (var group in Candidates().GroupBy(c => c.pid))
            {
                ushort pid = group.Key;
                var (name, tids, wait) = Known.TryGetValue(pid, out var k) ? k : ("", Fallback, 60);
                Reading? now = null;
                foreach (var (path, tid) in Order(pid, group.Select(g => g.path), tids))
                {
                    if (Query(path, tid, 0x80, wait) is not int raw) continue;
                    bool charging = Query(path, tid, 0x84, wait) is int c && c != 0;
                    working[pid] = (path, tid);
                    if (name.Length == 0) name = ProductName(path) ?? $"Razer {pid:X4}";
                    now = new Reading((int)Math.Round(raw * 100.0 / 255), charging, DateTime.Now);
                    break;
                }
                if (name.Length == 0) continue;
                if (now is not null) last[name] = now;
                if (last.TryGetValue(name, out var r) && DateTime.Now - r.At < TimeSpan.FromMinutes(15))
                    result.TryAdd(name, new DeviceBattery("razer:" + name, name, r.Percent, false, r.Charging, Quiet: true));
            }
            return [.. result.Values];
        }
    }

    /// <summary>Diagnostics: every candidate collection and what each transaction id answers (only reads).</summary>
    public static string Probe()
    {
        var sb = new System.Text.StringBuilder();
        lock (gate)
        {
            foreach (var (pid, path) in Candidates())
            {
                var tids = Known.TryGetValue(pid, out var k) ? k.tids : Fallback;
                int wait = Known.TryGetValue(pid, out var k2) ? k2.waitMs : 60;
                sb.AppendLine($"pid {pid:X4} {ProductName(path)} {path}");
                foreach (var tid in tids)
                    sb.AppendLine($"  tid {tid:X2}: level {Query(path, tid, 0x80, wait)?.ToString() ?? "-"}, charging {Query(path, tid, 0x84, wait)?.ToString() ?? "-"}");
            }
        }
        return sb.Length == 0 ? "no Razer collection with 91-byte feature reports" : sb.ToString();
    }

    /// <summary>The path and transaction id that answered last time first, then interface 0's collections, then the rest.</summary>
    static IEnumerable<(string path, byte tid)> Order(ushort pid, IEnumerable<string> paths, byte[] tids)
    {
        if (working.TryGetValue(pid, out var w)) yield return w;
        foreach (var path in paths.OrderBy(p => p.Contains("&mi_00", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(p => p))
            foreach (var tid in tids)
                if (!(path == w.path && tid == w.tid)) yield return (path, tid);
    }

    /// <summary>Razer HID collections that take 91-byte feature reports (the control channel).</summary>
    static IEnumerable<(ushort pid, string path)> Candidates()
    {
        foreach (var path in HidPaths())
        {
            var m = IdPattern().Match(path);
            if (!m.Success || Convert.ToUInt16(m.Groups[1].Value, 16) != Vendor) continue;
            ushort pid = Convert.ToUInt16(m.Groups[2].Value, 16);
            using var h = Open(path);
            if (h is null || FeatureLength(h) != 91) continue;
            yield return (pid, path);
        }
    }

    [GeneratedRegex(@"vid_([0-9a-f]{4})&pid_([0-9a-f]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex IdPattern();

    /// <summary>
    /// One question: class 0x07 (power) with the given command id. Returns argument 1 of
    /// the answer, or null (no answer: asleep, wrong transaction id, not supported).
    /// </summary>
    static int? Query(string path, byte tid, byte command, int waitMs)
    {
        using var h = Open(path);
        if (h is null) return null;
        var request = new byte[91];
        request[2] = tid;          // [0] is the report id, so the report starts at [1]
        request[6] = 0x02;         // data size
        request[7] = 0x07;         // command class: power
        request[8] = command;
        byte crc = 0;
        for (int i = 3; i <= 88; i++) crc ^= request[i];   // report bytes 2..87
        request[89] = crc;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (!HidD_SetFeature(h, request, request.Length)) return null;
            Thread.Sleep(waitMs);
            var answer = new byte[91];
            if (!HidD_GetFeature(h, answer, answer.Length)) return null;
            byte status = answer[1];
            if (status == 0x02 && answer[7] == 0x07 && answer[8] == command) return answer[10];
            if (status is 0x03 or 0x05) return null;   // failure, not supported
            Thread.Sleep(10);                          // busy, no answer yet: ask again
        }
        return null;
    }

    static SafeFileHandle? Open(string path)
    {
        // No access rights needed for feature reports, and the mouse and keyboard
        // collections can't be opened for reading anyway (Windows holds them).
        var h = CreateFileW(path, 0, 3 /* share read | write */, 0, 3 /* open existing */, 0, 0);
        if (!h.IsInvalid) return h;
        h.Dispose();
        return null;
    }

    static int FeatureLength(SafeFileHandle h)
    {
        if (!HidD_GetPreparsedData(h, out nint data)) return 0;
        try { return HidP_GetCaps(data, out var caps) == 0x00110000 /* HIDP_STATUS_SUCCESS */ ? caps.FeatureReportByteLength : 0; }
        finally { HidD_FreePreparsedData(data); }
    }

    static string? ProductName(string path)
    {
        using var h = Open(path);
        if (h is null) return null;
        var buffer = new char[128];
        return HidD_GetProductString(h, buffer, buffer.Length * 2) ? new string(buffer).TrimEnd('\0') : null;
    }

    /// <summary>Device paths of every present HID collection.</summary>
    static List<string> HidPaths()
    {
        var paths = new List<string>();
        HidD_GetHidGuid(out var guid);
        nint set = SetupDiGetClassDevsW(ref guid, 0, 0, 0x02 | 0x10 /* present | device interface */);
        if (set == -1) return paths;
        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA { Size = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, 0, ref guid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetailW(set, ref data, 0, 0, out uint size, 0);
                if (size == 0) continue;
                nint detail = Marshal.AllocHGlobal((int)size);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);   // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W
                    if (SetupDiGetDeviceInterfaceDetailW(set, ref data, detail, size, out _, 0))
                        paths.Add(Marshal.PtrToStringUni(detail + 4) ?? "");
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return paths;
    }

    // ---------- interop ----------

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA { public int Size; public Guid InterfaceClassGuid; public int Flags; public nint Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
            NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices, NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buffer, int length);
    [DllImport("hid.dll")] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buffer, int length);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out nint data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(nint data);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(nint data, out HIDP_CAPS caps);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(SafeFileHandle h, [Out] char[] buffer, int length);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern nint SetupDiGetClassDevsW(ref Guid guid, nint enumerator, nint parent, int flags);
    [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(nint set, nint info, ref Guid guid, uint index, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetailW(nint set, ref SP_DEVICE_INTERFACE_DATA data, nint detail, uint size, out uint required, nint info);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(nint set);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
}
