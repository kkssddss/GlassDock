using System.Runtime.InteropServices;
using GlassDock.Core;
using Microsoft.Win32;

namespace GlassDock.SystemInfo;

/// <summary>
/// Display settings that Windows itself owns: HDR on/off and the SDR content
/// brightness used while HDR is on (the slider in Settings → Display → HDR), through
/// the documented DisplayConfig API. Night light is in <see cref="NightLight"/>.
/// </summary>
public sealed class WindowsDisplay
{
    readonly string deviceName;
    (Luid adapter, uint target)? path;

    public WindowsDisplay(string deviceName) => this.deviceName = deviceName;

    // ---------- HDR ----------

    /// <summary>(supported, enabled) for this monitor.</summary>
    public (bool supported, bool enabled) Hdr()
    {
        if (Target() is not { } t) return (false, false);
        var info = new AdvancedColorInfo { Header = Header(9, Marshal.SizeOf<AdvancedColorInfo>(), t) };
        if (DisplayConfigGetDeviceInfo(ref info) != 0) return (false, false);
        return ((info.Value & 1) != 0, (info.Value & 2) != 0);
    }

    public bool SetHdr(bool on)
    {
        if (Target() is not { } t) return false;
        var state = new AdvancedColorState { Header = Header(10, Marshal.SizeOf<AdvancedColorState>(), t), Value = on ? 1u : 0u };
        int r = DisplayConfigSetDeviceInfo(ref state);
        if (r != 0) Log.Write("set HDR: " + r);
        return r == 0;
    }

    /// <summary>SDR content brightness while HDR is on, in nits (80..480 like the Settings slider).</summary>
    public int? SdrNits()
    {
        if (Target() is not { } t) return null;
        var level = new SdrWhiteLevel { Header = Header(11, Marshal.SizeOf<SdrWhiteLevel>(), t) };
        if (DisplayConfigGetDeviceInfo(ref level) != 0) return null;
        return (int)Math.Round(level.Level / 1000.0 * 80);
    }

    public bool SetSdrNits(double nits)
    {
        if (Target() is not { } t) return false;
        var level = new SetSdrWhite
        {
            Header = Header(unchecked((int)0xFFFFFFEE), Marshal.SizeOf<SetSdrWhite>(), t),   // the type Settings itself uses
            Level = (uint)Math.Round(Math.Clamp(nits, 80, 480) * 1000 / 80),
            Final = 1,
        };
        int r = DisplayConfigSetDeviceInfo(ref level);
        if (r != 0) Log.Write("set SDR brightness: " + r);
        return r == 0;
    }

    // Called from the UI thread and the brightness worker.
    (Luid, uint)? Target()
    {
        lock (this) return path ??= FindTarget();
    }

    (Luid, uint)? FindTarget()
    {
        if (GetDisplayConfigBufferSizes(2 /* QDC_ONLY_ACTIVE_PATHS */, out uint np, out uint nm) != 0) return null;
        var paths = new PathInfo[np];
        var modes = new ModeInfo[nm];
        if (QueryDisplayConfig(2, ref np, paths, ref nm, modes, 0) != 0) return null;
        for (int i = 0; i < np; i++)
        {
            var name = new SourceName { Header = new DeviceInfoHeader { Type = 1, Size = Marshal.SizeOf<SourceName>(), Adapter = paths[i].SourceAdapter, Id = paths[i].SourceId } };
            if (DisplayConfigGetDeviceInfo(ref name) == 0 && string.Equals(name.Gdi, deviceName, StringComparison.OrdinalIgnoreCase))
                return (paths[i].TargetAdapter, paths[i].TargetId);
        }
        return null;
    }

    static DeviceInfoHeader Header(int type, int size, (Luid adapter, uint target) t) =>
        new() { Type = type, Size = size, Adapter = t.adapter, Id = t.target };

    // ---------- interop ----------

    [StructLayout(LayoutKind.Sequential)] struct Luid { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    struct PathInfo
    {
        public Luid SourceAdapter; public uint SourceId, SourceModeIdx, SourceStatus;
        public Luid TargetAdapter; public uint TargetId, TargetModeIdx, Technology, Rotation, Scaling, RefreshNum, RefreshDen, ScanLine, Available, TargetStatus;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)] struct ModeInfo { public uint Type, Id; public Luid Adapter; }

    [StructLayout(LayoutKind.Sequential)] struct DeviceInfoHeader { public int Type, Size; public Luid Adapter; public uint Id; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SourceName
    {
        public DeviceInfoHeader Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Gdi;
    }

    [StructLayout(LayoutKind.Sequential)] struct AdvancedColorInfo { public DeviceInfoHeader Header; public uint Value, Encoding, Bits; }
    [StructLayout(LayoutKind.Sequential)] struct AdvancedColorState { public DeviceInfoHeader Header; public uint Value; }
    [StructLayout(LayoutKind.Sequential)] struct SdrWhiteLevel { public DeviceInfoHeader Header; public uint Level; }
    [StructLayout(LayoutKind.Sequential)] struct SetSdrWhite { public DeviceInfoHeader Header; public uint Level; public byte Final; }

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] PathInfo[] pathArray, ref uint modes, [Out] ModeInfo[] modeArray, nint topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SourceName packet);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref AdvancedColorInfo packet);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SdrWhiteLevel packet);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(ref AdvancedColorState packet);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(ref SetSdrWhite packet);
}
