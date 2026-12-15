using System.Runtime.InteropServices;
using System.Text;

namespace GlassDock.SystemInfo;

/// <summary>
/// CPU (total and per core), GPU (usage, temperature, VRAM), memory, network and
/// disk, sampled on demand. Usage values cover the time since the previous sample.
/// GPU temperature and VRAM come from NVML when an NVIDIA driver is installed.
/// </summary>
public sealed class SystemStats : IDisposable
{
    long lastIdle, lastKernel, lastUser;
    readonly nint query, gpuCounter, coreCounter, netInCounter, netOutCounter, vramCounter;
    nint nvmlDevice;

    public float CpuPercent { get; private set; }
    public float GpuPercent { get; private set; }
    public float[] CorePercents { get; private set; } = [];
    public int? GpuTemperature { get; private set; }
    public double? VramUsedGb { get; private set; }
    public double? VramTotalGb { get; private set; }
    public double MemoryUsedGb { get; private set; }
    public double MemoryTotalGb { get; private set; }
    public double NetDownBytesPerSec { get; private set; }
    public double NetUpBytesPerSec { get; private set; }
    public double DiskFreeGb { get; private set; }
    public double DiskTotalGb { get; private set; }
    public TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);
    /// <summary>The graphics card's power draw in watts (NVIDIA only).</summary>
    public double? GpuWatts { get; private set; }
    /// <summary>The processor's and the graphics card's names, as short as they read well (empty when unknown).</summary>
    public string CpuName { get; } = ReadCpuName();
    public string GpuName { get; private set; } = "";
    /// <summary>Which programs use the processor and the card, and which use too much.</summary>
    public ProcessUsage Programs { get; } = new();

    public SystemStats()
    {
        GetSystemTimes(out lastIdle, out lastKernel, out lastUser);
        if (PdhOpenQueryW(null, 0, out query) == 0)
        {
            // Every engine of every process: the 3D engines add up to the card's use, and each process's
            // busiest engine is its own use (about 1 ms a read here for 540 engines; 3D alone was 0.5 ms).
            gpuCounter = AddCounter(@"\GPU Engine(*)\Utilization Percentage");
            coreCounter = AddCounter(@"\Processor(*)\% Processor Time");
            netInCounter = AddCounter(@"\Network Interface(*)\Bytes Received/sec");
            netOutCounter = AddCounter(@"\Network Interface(*)\Bytes Sent/sec");
            vramCounter = AddCounter(@"\GPU Adapter Memory(*)\Dedicated Usage");
            PdhCollectQueryData(query);
        }
        InitNvml();
    }

    nint AddCounter(string path) => PdhAddEnglishCounterW(query, path, 0, out nint c) == 0 ? c : 0;

    public void Sample()
    {
        GetSystemTimes(out long idle, out long kernel, out long user);
        long idleDelta = idle - lastIdle, total = (kernel - lastKernel) + (user - lastUser);   // kernel includes idle
        CpuPercent = total > 0 ? Math.Clamp(100f * (total - idleDelta) / total, 0, 100) : 0;
        (lastIdle, lastKernel, lastUser) = (idle, kernel, user);

        var gpuByPid = new Dictionary<long, double>();
        if (query != 0 && PdhCollectQueryData(query) == 0)
        {
            GpuPercent = Math.Clamp((float)ReadEngines(gpuByPid), 0, 100);
            CorePercents = Items(coreCounter).Where(i => i.name != "_Total")
                .OrderBy(i => int.TryParse(i.name, out int n) ? n : 999).Select(i => (float)Math.Clamp(i.value, 0, 100)).ToArray();
            NetDownBytesPerSec = Sum(netInCounter);
            NetUpBytesPerSec = Sum(netOutCounter);
            if (vramCounter != 0 && VramTotalGb is null)
                VramUsedGb = Items(vramCounter).Select(i => i.value).DefaultIfEmpty(0).Max() / 1e9;
        }

        var mem = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem))
        {
            MemoryTotalGb = mem.TotalPhys / 1073741824.0;
            MemoryUsedGb = (mem.TotalPhys - mem.AvailPhys) / 1073741824.0;
        }

        try
        {
            var c = new DriveInfo("C");
            DiskFreeGb = c.AvailableFreeSpace / 1e9;
            DiskTotalGb = c.TotalSize / 1e9;
        }
        catch (Exception) { }

        SampleNvml();
        try { Programs.Sample(gpuByPid, CpuPercent, GpuPercent); }
        catch (Exception e) { Core.Log.Write("programs' use: " + e.Message); }
    }

    /// <summary>
    /// The GPU Engine counters ("pid_1234_luid_…_eng_0_engtype_3D"): each process's use (its engines of one
    /// kind added up, the busiest kind) into <paramref name="byPid"/>; returns the card's 3D use, as before.
    /// </summary>
    double ReadEngines(Dictionary<long, double> byPid)
    {
        double total3D = 0;
        var byKind = new Dictionary<(long pid, string kind), double>();
        foreach (var (name, value) in Items(gpuCounter))
        {
            int kindAt = name.LastIndexOf("engtype_", StringComparison.Ordinal);
            string kind = kindAt < 0 ? "" : name[(kindAt + 8)..];
            if (kind == "3D") total3D += value;
            if (!name.StartsWith("pid_", StringComparison.Ordinal)) continue;
            int end = name.IndexOf('_', 4);
            if (end < 0 || !long.TryParse(name.AsSpan(4, end - 4), out long pid)) continue;
            byKind[(pid, kind)] = byKind.GetValueOrDefault((pid, kind)) + value;
        }
        foreach (var ((pid, _), value) in byKind)
            if (value > byPid.GetValueOrDefault(pid)) byPid[pid] = value;
        return total3D;
    }

    static string ReadCpuName()
    {
        try
        {
            string name = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0")?.GetValue("ProcessorNameString") as string ?? "";
            return Tidy(name);
        }
        catch (Exception) { return ""; }
    }

    /// <summary>"Intel(R) Core(TM) i7-9750H CPU @ 2.60GHz" → "Intel Core i7-9750H".</summary>
    static string Tidy(string name)
    {
        int at = name.IndexOf(" @ ", StringComparison.Ordinal);
        if (at > 0) name = name[..at];
        foreach (var noise in new[] { "(R)", "(TM)", "(tm)", " CPU", " Processor", " with Radeon Graphics" })
            name = name.Replace(noise, "");
        return string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Without NVML: the first display adapter Windows lists that isn't its basic one.</summary>
    static string AdapterName()
    {
        try
        {
            using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var sub in cls?.GetSubKeyNames() ?? [])
            {
                if (sub.Length != 4 || !sub.All(char.IsAsciiDigit)) continue;
                using var key = cls!.OpenSubKey(sub);
                if (key?.GetValue("DriverDesc") is string d && d.Length > 0 && !d.Contains("Basic", StringComparison.OrdinalIgnoreCase))
                    return Tidy(d);
            }
        }
        catch (Exception) { }
        return "";
    }

    // ---- NVML (GPU temperature and memory) ----

    delegate int NvmlInit();
    delegate int NvmlGetHandle(uint index, out nint device);
    delegate int NvmlGetTemperature(nint device, int sensor, out uint temp);
    delegate int NvmlGetMemory(nint device, out NvmlMemory memory);
    delegate int NvmlGetPower(nint device, out uint milliwatts);
    delegate int NvmlGetName(nint device, byte[] name, uint length);
    [StructLayout(LayoutKind.Sequential)] struct NvmlMemory { public ulong Total, Free, Used; }
    NvmlGetTemperature? nvmlTemp;
    NvmlGetMemory? nvmlMemory;
    NvmlGetPower? nvmlPower;

    void InitNvml()
    {
        try
        {
            if (!NativeLibrary.TryLoad("nvml.dll", out nint lib) &&
                !NativeLibrary.TryLoad(Environment.ExpandEnvironmentVariables(@"%ProgramFiles%\NVIDIA Corporation\NVSMI\nvml.dll"), out lib))
                return;
            T Fn<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib, name));
            if (Fn<NvmlInit>("nvmlInit_v2")() != 0) return;
            if (Fn<NvmlGetHandle>("nvmlDeviceGetHandleByIndex_v2")(0, out nvmlDevice) != 0) return;
            nvmlTemp = Fn<NvmlGetTemperature>("nvmlDeviceGetTemperature");
            nvmlMemory = Fn<NvmlGetMemory>("nvmlDeviceGetMemoryInfo");
            if (NativeLibrary.TryGetExport(lib, "nvmlDeviceGetPowerUsage", out nint power)) nvmlPower = Marshal.GetDelegateForFunctionPointer<NvmlGetPower>(power);
            if (NativeLibrary.TryGetExport(lib, "nvmlDeviceGetName", out nint nameFn))
            {
                var bytes = new byte[96];
                if (Marshal.GetDelegateForFunctionPointer<NvmlGetName>(nameFn)(nvmlDevice, bytes, (uint)bytes.Length) == 0)
                    GpuName = Tidy(Encoding.UTF8.GetString(bytes, 0, Math.Max(0, Array.IndexOf(bytes, (byte)0))));
            }
        }
        catch (Exception) { nvmlDevice = 0; }
        finally { if (GpuName.Length == 0) GpuName = AdapterName(); }
    }

    void SampleNvml()
    {
        if (nvmlDevice == 0) return;
        if (nvmlTemp?.Invoke(nvmlDevice, 0, out uint t) == 0) GpuTemperature = (int)t;
        if (nvmlPower?.Invoke(nvmlDevice, out uint mw) == 0) GpuWatts = mw / 1000.0;
        if (nvmlMemory?.Invoke(nvmlDevice, out var m) == 0)
        {
            VramUsedGb = m.Used / 1073741824.0;
            VramTotalGb = m.Total / 1073741824.0;
        }
    }

    // ---- PDH helpers ----

    double Sum(nint counter) => Items(counter).Sum(i => i.value);

    static unsafe List<(string name, double value)> Items(nint counter)
    {
        var list = new List<(string, double)>();
        if (counter == 0) return list;
        uint size = 0;
        PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref size, out _, 0);
        if (size == 0) return list;
        nint buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref size, out uint count, buffer) != 0)
                return list;
            var items = (CounterItem*)buffer;
            for (int i = 0; i < count; i++)
                if (items[i].Status == 0)
                    list.Add((Marshal.PtrToStringUni(items[i].Name) ?? "", items[i].Value));
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return list;
    }

    public void Dispose()
    {
        if (query != 0) PdhCloseQuery(query);
        Programs.Dispose();
    }

    const uint PDH_FMT_DOUBLE = 0x00000200;

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct CounterItem
    {
        [FieldOffset(0)] public nint Name;
        [FieldOffset(8)] public uint Status;
        [FieldOffset(16)] public double Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string? source, nint userData, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(nint query, string path, nint userData, out nint counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, nint buffer);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(nint query);
}
