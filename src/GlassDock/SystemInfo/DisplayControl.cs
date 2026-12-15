using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using GlassDock.Core;

namespace GlassDock.SystemInfo;

/// <summary>
/// The three places a display's picture can be adjusted:
///   1. The monitor itself, over DDC/CI: brightness, contrast, red/green/blue gain
///      (the same settings as the monitor's own buttons and on-screen menu).
///   2. Windows: HDR, SDR content brightness, Night light (see <see cref="WindowsDisplay"/>).
///   3. The GPU: a per-channel color table (brightness / contrast / gamma, what the
///      NVIDIA Control Panel's "desktop color settings" change) plus NVIDIA's
///      digital vibrance and hue through NVAPI, or AMD's saturation and hue through ADL.
/// DDC/CI is slow (tens of ms per call), so it runs on its own worker thread.
/// </summary>
public sealed class DisplayControl : IDisposable
{
    public const byte VcpBrightness = 0x10, VcpContrast = 0x12, VcpRed = 0x16, VcpGreen = 0x18, VcpBlue = 0x1A;
    /// <summary>The monitor's color temperature preset (MCCS: 1 sRGB, 3 4000K, 4 5000K, 5 6500K, …, 11-13 user).</summary>
    public const byte VcpColorPreset = 0x14;
    /// <summary>6500K, the D65 white point every Mac display is calibrated to.</summary>
    public const int Preset6500K = 5;
    static readonly byte[] VcpCodes = [VcpBrightness, VcpContrast, VcpRed, VcpGreen, VcpBlue];

    readonly nint monitor;
    readonly string deviceName;
    readonly Thread worker;
    // percent of the monitor's range, or a raw value (color preset)
    readonly BlockingCollection<(byte code, int value, bool raw)> vcpQueue = new(new ConcurrentQueue<(byte, int, bool)>());
    readonly Dictionary<byte, uint> vcpMax = new();
    readonly Dictionary<byte, int> vcpValue = new();
    nint physical;
    volatile int colorPreset = -1;

    /// <summary>The monitor's color temperature preset (raw MCCS value), or null when it doesn't say.</summary>
    public int? ColorPreset => colorPreset >= 0 ? colorPreset : null;

    /// <summary>The monitor's own name, e.g. "Contoso 27Q".</summary>
    public string? MonitorName { get; private set; }

    /// <summary>Monitor brightness 0..100 when DDC/CI works, otherwise null.</summary>
    public int? Brightness => Monitor(VcpBrightness);
    public bool HasNvidia { get; private set; }
    /// <summary>An AMD GPU drives this display: saturation and hue through ADL.</summary>
    public bool HasAmd { get; private set; }
    /// <summary>The GPU's own vibrance and hue can be set (NVIDIA or AMD).</summary>
    public bool HasVibrance => HasNvidia || HasAmd;
    /// <summary>Whose vibrance and hue: "NVIDIA", "AMD" or null.</summary>
    public string? GpuMaker => HasNvidia ? "NVIDIA" : HasAmd ? "AMD" : null;
    public bool GammaLimited { get; private set; }
    public event Action? Changed;

    public DisplayControl(nint monitor, string deviceName)
    {
        this.monitor = monitor;
        this.deviceName = deviceName;
        worker = new Thread(Worker) { IsBackground = true, Name = "ddc" };
        worker.Start();
        HasNvidia = Nv.Init();
        if (!HasNvidia) HasAmd = Amd.Init(deviceName);
        if (HasAmd) Log.Write("display: AMD saturation and hue through ADL");
    }

    // ---------- 1. the monitor itself (DDC/CI) ----------

    /// <summary>A monitor setting in percent, or null when the monitor doesn't offer it.</summary>
    public int? Monitor(byte code)
    {
        lock (vcpValue) return vcpValue.TryGetValue(code, out int v) ? v : null;
    }

    public void SetMonitor(byte code, int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        lock (vcpValue)
        {
            if (!vcpValue.ContainsKey(code)) return;
            vcpValue[code] = percent;
        }
        vcpQueue.Add((code, percent, false));
    }

    public void SetBrightness(int value) => SetMonitor(VcpBrightness, value);

    /// <summary>Switches the monitor's color temperature preset; the gains are read again afterwards.</summary>
    public void SetColorPreset(int value)
    {
        if (colorPreset < 0) return;
        colorPreset = value;
        vcpQueue.Add((VcpColorPreset, value, true));
    }

    void ReadMonitor()
    {
        foreach (byte code in VcpCodes)
        {
            // Each monitor has its own range (one's brightness goes 0..80).
            if (GetVCPFeatureAndVCPFeatureReply(physical, code, 0, out uint current, out uint max) && max > 0)
            {
                vcpMax[code] = max;
                lock (vcpValue) vcpValue[code] = (int)Math.Round(current * 100.0 / max);
            }
        }
        if (GetVCPFeatureAndVCPFeatureReply(physical, VcpColorPreset, 0, out uint preset, out _)) colorPreset = (int)(preset & 0xFF);
    }

    void Worker()
    {
        try
        {
            if (GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out uint n) && n > 0)
            {
                var arr = new PHYSICAL_MONITOR[n];
                if (GetPhysicalMonitorsFromHMONITOR(monitor, n, arr))
                {
                    physical = arr[0].Handle;
                    MonitorName = arr[0].Description.Replace("(DisplayPort)", "").Replace("(HDMI)", "").Trim();
                    ReadMonitor();
                    Changed?.Invoke();
                }
            }
        }
        catch (Exception e) { Log.Write("ddc: " + e.Message); }

        var latest = new Dictionary<byte, (int value, bool raw)>();
        foreach (var first in vcpQueue.GetConsumingEnumerable())
        {
            latest.Clear();
            latest[first.code] = (first.value, first.raw);
            while (vcpQueue.TryTake(out var newer)) latest[newer.code] = (newer.value, newer.raw);   // only the last drag position matters
            if (physical == 0) continue;
            bool presetChanged = false;
            foreach (var (code, (value, isRaw)) in latest)
            {
                uint raw = isRaw ? (uint)value : (uint)Math.Round(value / 100.0 * vcpMax.GetValueOrDefault(code, 100u));
                bool ok = SetVCPFeature(physical, code, raw) || (code == VcpBrightness && SetMonitorBrightness(physical, raw));
                if (!ok) Log.Write($"monitor setting 0x{code:X2} = {raw} failed: {Marshal.GetLastWin32Error()}");
                presetChanged |= code == VcpColorPreset;
            }
            if (presetChanged)
            {
                // A preset brings its own gains (and the monitor may refuse it, e.g. under HDR).
                Thread.Sleep(150);
                ReadMonitor();
                Changed?.Invoke();
            }
        }
    }

    // ---------- gamma ramp (per channel brightness / contrast / gamma) ----------

    readonly AutoResetEvent colorSignal = new(false);
    DisplayColor? pendingColor;
    Thread? colorThread;
    // What was there before GlassDock first changed anything (a calibration profile's
    // ramp, the user's own vibrance). Until then nothing is touched, and going back to
    // the defaults restores these instead of a plain identity ramp.
    ushort[]? originalRamp;
    int? originalVibrance;
    (int saturation, int hue)? originalAmd;
    bool colorTouched;

    /// <summary>
    /// Queues the color settings; a worker applies only the latest one, so dragging a
    /// color slider never waits on the driver.
    /// </summary>
    public void ApplyColor(DisplayColor c)
    {
        Interlocked.Exchange(ref pendingColor, new DisplayColor
        {
            Brightness = (float[])c.Brightness.Clone(),
            Contrast = (float[])c.Contrast.Clone(),
            Gamma = (float[])c.Gamma.Clone(),
            Vibrance = c.Vibrance,
            Hue = c.Hue,
        });
        if (colorThread is null)
        {
            colorThread = new Thread(() =>
            {
                while (colorSignal.WaitOne())
                    if (Interlocked.Exchange(ref pendingColor, null) is { } next) ApplyColorNow(next);
            }) { IsBackground = true, Name = "display color" };
            colorThread.Start();
        }
        colorSignal.Set();
    }

    bool ApplyColorNow(DisplayColor c)
    {
        if (c.IsDefault)
        {
            if (!colorTouched) return true;   // never changed anything: leave the screen exactly as it is
            colorTouched = false;
            bool restored = originalRamp is null || WriteRamp(originalRamp);
            if (HasNvidia)
            {
                if (originalVibrance is int dvc) Nv.SetVibranceLevel(dvc);
                Nv.SetHue(0);
            }
            if (HasAmd && originalAmd is { } amd) { Amd.SetRaw(Amd.Saturation, amd.saturation); Amd.SetRaw(Amd.HueColor, amd.hue); }
            return restored;
        }

        if (!colorTouched)
        {
            colorTouched = true;
            originalRamp ??= ReadRamp();
            originalVibrance ??= HasNvidia ? Nv.VibranceLevel() : null;
            if (HasAmd && originalAmd is null && Amd.Raw(Amd.Saturation) is int sat && Amd.Raw(Amd.HueColor) is int hue) originalAmd = (sat, hue);
        }

        var ramp = new ushort[3 * 256];
        for (int ch = 0; ch < 3; ch++)
        {
            // The "All" values and the channel's own values stack, like in the NVIDIA panel.
            float brightness = (c.Brightness[0] - 50) / 100f + (c.Brightness[ch + 1] - 50) / 100f;
            float contrast = (c.Contrast[0] / 50f) * (c.Contrast[ch + 1] / 50f);
            float gamma = c.Gamma[0] * c.Gamma[ch + 1];
            for (int i = 0; i < 256; i++)
            {
                float x = MathF.Pow(i / 255f, 1f / MathF.Max(0.05f, gamma));
                x = (x - 0.5f) * contrast + 0.5f + brightness;
                ramp[ch * 256 + i] = (ushort)(Math.Clamp(x, 0, 1) * 65535);
            }
        }
        bool ok = WriteRamp(ramp);
        GammaLimited = !ok;
        if (!ok) Log.Write("gamma ramp rejected by Windows");

        if (HasNvidia)
        {
            Nv.SetVibrance(c.Vibrance);
            Nv.SetHue((int)c.Hue);
        }
        if (HasAmd)
        {
            Amd.SetVibrance(c.Vibrance);
            Amd.SetHue((int)c.Hue);
        }
        return ok;
    }

    ushort[]? ReadRamp()
    {
        nint dc = CreateDCW(deviceName, null, null, 0);
        if (dc == 0) return null;
        try
        {
            var ramp = new ushort[3 * 256];
            return GetDeviceGammaRamp(dc, ramp) ? ramp : null;
        }
        finally { DeleteDC(dc); }
    }

    bool WriteRamp(ushort[] ramp)
    {
        nint dc = CreateDCW(deviceName, null, null, 0);
        if (dc == 0) return false;
        try { return SetDeviceGammaRamp(dc, ramp); }
        finally { DeleteDC(dc); }
    }

    /// <summary>
    /// Diagnostics: reads the brightness and writes the same value back (nothing visible
    /// changes), with both the VCP and the high-level API, and checks the gamma ramp path.
    /// </summary>
    public static string Probe(nint monitor, string deviceName)
    {
        var sb = new System.Text.StringBuilder();
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out uint n) || n == 0) return "no physical monitor";
        var arr = new PHYSICAL_MONITOR[n];
        if (!GetPhysicalMonitorsFromHMONITOR(monitor, n, arr)) return "GetPhysicalMonitors failed " + Marshal.GetLastWin32Error();
        var h = arr[0].Handle;
        sb.AppendLine($"monitor: {arr[0].Description}");
        bool read = GetVCPFeatureAndVCPFeatureReply(h, 0x10, 0, out uint cur, out uint max);
        sb.AppendLine($"vcp read: {read} {cur}/{max} err {Marshal.GetLastWin32Error()}");
        bool write = SetVCPFeature(h, 0x10, cur);
        sb.AppendLine($"vcp write same value: {write} err {Marshal.GetLastWin32Error()}");
        bool hlRead = GetMonitorBrightness(h, out uint hmin, out uint hcur, out uint hmax);
        sb.AppendLine($"high-level read: {hlRead} {hmin}/{hcur}/{hmax} err {Marshal.GetLastWin32Error()}");
        bool hlWrite = hlRead && SetMonitorBrightness(h, hcur);
        sb.AppendLine($"high-level write same value: {hlWrite} err {Marshal.GetLastWin32Error()}");
        DestroyPhysicalMonitors(n, arr);

        var ramp = new ushort[3 * 256];
        for (int ch = 0; ch < 3; ch++) for (int i = 0; i < 256; i++) ramp[ch * 256 + i] = (ushort)(i * 257);
        nint dc = CreateDCW(deviceName, null, null, 0);
        sb.AppendLine($"gamma identity ramp: {(dc != 0 && SetDeviceGammaRamp(dc, ramp))} err {Marshal.GetLastWin32Error()}");
        if (dc != 0) DeleteDC(dc);
        sb.AppendLine($"nvidia: {Nv.Init()}, amd: {Amd.Init(deviceName)} {Amd.Describe()}");
        return sb.ToString();
    }

    public void Dispose()
    {
        vcpQueue.CompleteAdding();
        if (physical != 0)
        {
            var arr = new[] { new PHYSICAL_MONITOR { Handle = physical } };
            DestroyPhysicalMonitors(1, arr);
        }
    }

    // ---------- NVAPI ----------

    /// <summary>
    /// Digital vibrance and hue through nvapi64.dll (ships with the NVIDIA driver).
    /// Functions are looked up by their public ids through nvapi_QueryInterface.
    /// </summary>
    static class Nv
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate nint QueryInterface(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitializeFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumDisplayFn(int index, out nint handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetDvcFn(nint handle, uint output, ref DvcInfo info);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int SetDvcFn(nint handle, uint output, int level);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetHueFn(nint handle, uint output, ref HueInfo info);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int SetHueFn(nint handle, uint output, int angle);

        [StructLayout(LayoutKind.Sequential)] struct DvcInfo { public uint Version; public int Current, Min, Max; }
        [StructLayout(LayoutKind.Sequential)] struct HueInfo { public uint Version; public int Current, Default; }

        static nint display;
        static GetDvcFn? getDvc;
        static SetDvcFn? setDvc;
        static SetHueFn? setHue;

        public static bool Init()
        {
            try
            {
                if (!NativeLibrary.TryLoad("nvapi64.dll", out nint lib)) return false;
                if (!NativeLibrary.TryGetExport(lib, "nvapi_QueryInterface", out nint qi)) return false;
                var query = Marshal.GetDelegateForFunctionPointer<QueryInterface>(qi);
                T? Fn<T>(uint id) where T : Delegate { nint p = query(id); return p == 0 ? null : Marshal.GetDelegateForFunctionPointer<T>(p); }

                var init = Fn<InitializeFn>(0x0150E828);
                var enumDisplay = Fn<EnumDisplayFn>(0x9ABDD40D);
                getDvc = Fn<GetDvcFn>(0x4085DE45);
                setDvc = Fn<SetDvcFn>(0x172409B4);
                setHue = Fn<SetHueFn>(0xF5A0F22C);
                if (init is null || enumDisplay is null || init() != 0) return false;
                return enumDisplay(0, out display) == 0 && display != 0;
            }
            catch (Exception e) { Log.Write("nvapi: " + e.Message); return false; }
        }

        /// <summary>percent: 50 = driver default, 100 = maximum vibrance.</summary>
        public static void SetVibrance(float percent)
        {
            if (getDvc is null || setDvc is null) return;
            var info = new DvcInfo { Version = (uint)Marshal.SizeOf<DvcInfo>() | (1u << 16) };
            if (getDvc(display, 0, ref info) != 0) return;
            float t = Math.Clamp((percent - 50) / 50f, 0, 1);
            setDvc(display, 0, info.Min + (int)MathF.Round(t * (info.Max - info.Min)));
        }

        /// <summary>The driver's current vibrance level (its own units), or null.</summary>
        public static int? VibranceLevel()
        {
            if (getDvc is null) return null;
            var info = new DvcInfo { Version = (uint)Marshal.SizeOf<DvcInfo>() | (1u << 16) };
            return getDvc(display, 0, ref info) == 0 ? info.Current : null;
        }

        public static void SetVibranceLevel(int level) => setDvc?.Invoke(display, 0, level);

        public static void SetHue(int degrees) => setHue?.Invoke(display, 0, ((degrees % 360) + 360) % 360);
    }

    /// <summary>
    /// Saturation and hue of an AMD GPU through atiadlxx.dll (ADL, ships with the AMD driver): the "Display Color" of
    /// AMD Software. Found by the display's GDI name (\\.\DISPLAY1), each setting kept inside the driver's own range.
    /// Not run on an AMD GPU here (this PC has NVIDIA): without the library, or with any call failing, it stays off.
    /// </summary>
    static unsafe class Amd
    {
        public const int Saturation = 1 << 2, HueColor = 1 << 3;   // ADL_DISPLAY_COLOR_SATURATION, ADL_DISPLAY_COLOR_HUE
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate nint MallocFn(int size);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CreateFn(MallocFn malloc, int connectedOnly, out nint context);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CountFn(nint context, out int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int AdaptersFn(nint context, nint info, int size);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DisplaysFn(nint context, int adapter, out int count, out nint info, int forceDetect);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ColorGetFn(nint context, int adapter, int display, int type, out int current, out int deflt, out int min, out int max, out int step);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ColorSetFn(nint context, int adapter, int display, int type, int value);

        // AdapterInfo (1572 bytes) and ADLDisplayInfo (552 bytes) of adl_structures.h, read by offset.
        const int AdapterSize = 1572, AdapterIndexAt = 4, AdapterDisplayNameAt = 4 + 4 + 256 + 16 + 256, AdapterPresentAt = AdapterDisplayNameAt + 256;
        const int DisplaySize = 552, DisplayInfoValueAt = 548;

        static readonly MallocFn malloc = size => Marshal.AllocHGlobal(size);   // kept alive: ADL calls it later too
        static nint context;
        static ColorGetFn? get;
        static ColorSetFn? set;
        static int adapter = -1, display = -1;
        static bool tried, found;
        static string described = "not tried";

        public static bool Init(string deviceName)
        {
            if (tried) return found;
            tried = true;
            try
            {
                if (!NativeLibrary.TryLoad("atiadlxx.dll", out nint lib)) { described = "no atiadlxx.dll"; return false; }
                T? Fn<T>(string name) where T : Delegate => NativeLibrary.TryGetExport(lib, name, out nint p) ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;
                var create = Fn<CreateFn>("ADL2_Main_Control_Create");
                var count = Fn<CountFn>("ADL2_Adapter_NumberOfAdapters_Get");
                var adapters = Fn<AdaptersFn>("ADL2_Adapter_AdapterInfo_Get");
                var displays = Fn<DisplaysFn>("ADL2_Display_DisplayInfo_Get");
                get = Fn<ColorGetFn>("ADL2_Display_Color_Get");
                set = Fn<ColorSetFn>("ADL2_Display_Color_Set");
                if (create is null || count is null || adapters is null || displays is null || get is null || set is null) { described = "ADL2 functions missing"; return false; }
                if (create(malloc, 1, out context) != 0 || context == 0) { described = "ADL2_Main_Control_Create failed"; return false; }
                if (count(context, out int n) != 0 || n <= 0 || n > 256) { described = $"{n} adapters"; return false; }
                nint info = Marshal.AllocHGlobal(AdapterSize * n);
                try
                {
                    new Span<byte>((void*)info, AdapterSize * n).Clear();
                    for (int i = 0; i < n; i++) Marshal.WriteInt32(info + i * AdapterSize, AdapterSize);
                    if (adapters(context, info, AdapterSize * n) != 0) { described = "AdapterInfo_Get failed"; return false; }
                    for (int i = 0; i < n && display < 0; i++)
                    {
                        nint a = info + i * AdapterSize;
                        string name = Marshal.PtrToStringAnsi(a + AdapterDisplayNameAt) ?? "";
                        if (!name.Equals(deviceName, StringComparison.OrdinalIgnoreCase) || Marshal.ReadInt32(a + AdapterPresentAt) == 0) continue;
                        int index = Marshal.ReadInt32(a + AdapterIndexAt);
                        if (displays(context, index, out int dn, out nint list, 0) != 0 || list == 0) continue;
                        for (int j = 0; j < dn && display < 0; j++)
                        {
                            nint d = list + j * DisplaySize;
                            const int Connected = 1, Mapped = 2;
                            int value = Marshal.ReadInt32(d + DisplayInfoValueAt);
                            // ADLDisplayID: logical index, physical index, logical adapter, physical adapter.
                            if ((value & (Connected | Mapped)) == (Connected | Mapped) && Marshal.ReadInt32(d + 8) == index)
                            {
                                adapter = index;
                                display = Marshal.ReadInt32(d);
                            }
                        }
                        Marshal.FreeHGlobal(list);
                    }
                }
                finally { Marshal.FreeHGlobal(info); }
                if (display < 0) { described = $"no AMD display named {deviceName}"; return false; }
                found = Range(Saturation) is not null;
                described = found ? $"adapter {adapter} display {display}, saturation {Range(Saturation)}, hue {Range(HueColor)}" : "saturation unreadable";
                return found;
            }
            catch (Exception e) { described = e.Message; Log.Write("adl: " + e.Message); return false; }
        }

        public static string Describe() => described;

        static (int current, int deflt, int min, int max)? Range(int type)
        {
            if (get is null || display < 0) return null;
            return get(context, adapter, display, type, out int cur, out int def, out int min, out int max, out _) == 0 && max > min ? (cur, def, min, max) : null;
        }

        public static int? Raw(int type) => Range(type)?.current;
        public static void SetRaw(int type, int value) { if (set is not null && display >= 0) set(context, adapter, display, type, value); }

        /// <summary>percent as NVIDIA's: 50 = the driver's default, 100 = its most, under 50 down toward its least.</summary>
        public static void SetVibrance(float percent)
        {
            if (Range(Saturation) is not { } r) return;
            float t = Math.Clamp(percent / 50f - 1, -1, 1);
            int value = t >= 0 ? r.deflt + (int)MathF.Round(t * (r.max - r.deflt)) : r.deflt + (int)MathF.Round(t * (r.deflt - r.min));
            SetRaw(Saturation, value);
        }

        /// <summary>degrees 0..359: across the driver's range when it is a full turn, else as -180..180 kept inside it.</summary>
        public static void SetHue(int degrees)
        {
            if (Range(HueColor) is not { } r) return;
            degrees = ((degrees % 360) + 360) % 360;
            int value = r.max - r.min >= 300 ? r.min + (int)MathF.Round(degrees / 359f * (r.max - r.min))
                : Math.Clamp(r.deflt + (degrees > 180 ? degrees - 360 : degrees), r.min, r.max);
            SetRaw(HueColor, value);
        }
    }

    // ---------- interop ----------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PHYSICAL_MONITOR
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint monitor, out uint count);
    [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(nint monitor, uint count, [Out] PHYSICAL_MONITOR[] monitors);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR[] monitors);
    [DllImport("dxva2.dll", SetLastError = true)] static extern bool GetVCPFeatureAndVCPFeatureReply(nint monitor, byte code, nint type, out uint current, out uint max);
    [DllImport("dxva2.dll", SetLastError = true)] static extern bool SetVCPFeature(nint monitor, byte code, uint value);
    [DllImport("dxva2.dll", SetLastError = true)] static extern bool GetMonitorBrightness(nint monitor, out uint min, out uint current, out uint max);
    [DllImport("dxva2.dll", SetLastError = true)] static extern bool SetMonitorBrightness(nint monitor, uint value);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern nint CreateDCW(string driver, string? device, string? output, nint init);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)] static extern bool SetDeviceGammaRamp(nint dc, ushort[] ramp);
    [DllImport("gdi32.dll")] static extern bool GetDeviceGammaRamp(nint dc, [Out] ushort[] ramp);
}
