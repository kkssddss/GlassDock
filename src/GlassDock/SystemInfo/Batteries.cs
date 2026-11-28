using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace GlassDock.SystemInfo;

/// <summary>
/// A connected wireless device; <see cref="Percent"/> is null when it doesn't report its battery.
/// <see cref="Quiet"/>: comes and goes as it sleeps (a Razer mouse), so no "connected" message.
/// </summary>
public sealed record DeviceBattery(string Address, string Name, int? Percent, bool Audio, bool Charging = false, bool Quiet = false);

/// <summary>
/// Battery levels: this PC's own battery (laptops) and connected Bluetooth devices.
/// Bluetooth levels come from the same device property Windows Settings shows
/// ("Battery" under Bluetooth &amp; devices). Classic devices only have it when they report
/// it over the hands-free profile, LE devices through the battery service; others,
/// such as many A2DP-only speakers, simply don't tell Windows.
/// </summary>
public static partial class Batteries
{
    /// <summary>(percent, charging) for this PC's battery, or null on a desktop.</summary>
    public static (int percent, bool charging)? Pc()
    {
        if (!GetSystemPowerStatus(out var s)) return null;
        if ((s.BatteryFlag & 128) != 0 || s.BatteryLifePercent > 100) return null;   // no system battery
        return (s.BatteryLifePercent, s.ACLineStatus == 1 && (s.BatteryFlag & 8) != 0);
    }

    /// <summary>Connected Bluetooth devices (classic and LE), with their battery when known.</summary>
    public static List<DeviceBattery> Bluetooth()
    {
        var byAddress = new Dictionary<string, (string? name, int? battery, bool connected, bool audio)>();
        foreach (string enumerator in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE", "BTHHFENUM" })
        {
            foreach (string id in DeviceIds(enumerator))
            {
                string? address = AddressOf(id);
                if (address is null || CM_Locate_DevNodeW(out uint node, id, 0) != 0) continue;
                byAddress.TryGetValue(address, out var entry);
                bool deviceNode = id.Contains(@"\DEV_", StringComparison.OrdinalIgnoreCase);
                if (deviceNode)
                {
                    entry.name ??= StringProperty(node, FriendlyName) ?? StringProperty(node, DeviceDesc);
                    entry.connected = CM_Get_DevNode_Status(out uint status, out _, node, 0) == 0 && (status & DN_DEVICE_DISCONNECTED) == 0;
                    if (UIntProperty(node, ClassOfDevice) is uint cod) entry.audio |= ((cod >> 8) & 0x1F) == 0x04;   // major class: audio / video
                }
                if (ByteProperty(node, BatteryLevel) is byte level && level <= 100) entry.battery = level;
                byAddress[address] = entry;
            }
        }
        return byAddress.Where(kv => kv.Value.connected && kv.Value.name is not null)
            .Select(kv => new DeviceBattery(kv.Key, kv.Value.name!, kv.Value.battery, kv.Value.audio))
            .OrderBy(d => d.Percent is null).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    // Device node:   BTHENUM\DEV_F44EFD3527CA\...  or  BTHLE\DEV_F44EFD3527CA\...
    // Service nodes: BTHENUM\{uuid}_VID&...\7&...&0&F44EFD3527CA_C00000000
    [GeneratedRegex(@"DEV_([0-9A-F]{12})|&([0-9A-F]{12})_C0", RegexOptions.IgnoreCase)]
    private static partial Regex AddressPattern();

    static string? AddressOf(string id)
    {
        var m = AddressPattern().Match(id);
        if (!m.Success) return null;
        return (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).ToUpperInvariant();
    }

    static IEnumerable<string> DeviceIds(string enumerator)
    {
        const uint flags = CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT;
        if (CM_Get_Device_ID_List_SizeW(out uint size, enumerator, flags) != 0 || size == 0) return [];
        var buffer = new char[size];
        if (CM_Get_Device_ID_ListW(enumerator, buffer, size, flags) != 0) return [];
        return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    // ---------- properties ----------

    static readonly DevPropKey FriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    static readonly DevPropKey DeviceDesc = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);
    static readonly DevPropKey ClassOfDevice = new(new Guid("2bd67d8b-8beb-48d5-87e0-6cda3428040a"), 10);
    static readonly DevPropKey BatteryLevel = new(new Guid("104ea319-6ee2-4701-bd47-8ddbf425bbe5"), 2);

    static byte[]? Property(uint node, DevPropKey key)
    {
        uint size = 0;
        var k = key;
        CM_Get_DevNode_PropertyW(node, ref k, out _, null, ref size, 0);
        if (size == 0) return null;
        var data = new byte[size];
        return CM_Get_DevNode_PropertyW(node, ref k, out _, data, ref size, 0) == 0 ? data : null;
    }

    static string? StringProperty(uint node, DevPropKey key) =>
        Property(node, key) is { Length: > 2 } d ? System.Text.Encoding.Unicode.GetString(d).TrimEnd('\0') : null;

    static byte? ByteProperty(uint node, DevPropKey key) => Property(node, key) is { Length: >= 1 } d ? d[0] : null;

    static uint? UIntProperty(uint node, DevPropKey key) => Property(node, key) is { Length: >= 4 } d ? BitConverter.ToUInt32(d) : null;

    // ---------- interop ----------

    const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x1, CM_GETIDLIST_FILTER_PRESENT = 0x100;
    const uint DN_DEVICE_DISCONNECTED = 0x02000000;

    [StructLayout(LayoutKind.Sequential)]
    readonly struct DevPropKey(Guid fmtid, uint pid)
    {
        readonly Guid Fmtid = fmtid;
        readonly uint Pid = pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PowerStatus { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }

    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List_SizeW(out uint size, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint size, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_PropertyW(uint node, ref DevPropKey key, out uint type, [Out] byte[]? buffer, ref uint size, uint flags);
}
