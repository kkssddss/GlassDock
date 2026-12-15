using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace GlassDock.SystemInfo;

/// <summary>A program's use: every process of one program file added up, in percent of the whole processor / graphics card.</summary>
public sealed record ProgramUse(string Name, float Cpu, float Gpu);

/// <summary>A program using too much (see <see cref="ProcessUsage.High"/>): the figures that are high, averaged; null for the one that isn't.</summary>
public sealed record ProgramAlert(string Key, string Name, float? Cpu, float? Gpu);

/// <summary>
/// Which programs use the processor and the graphics card, and which use too much.
/// CPU: every process's run time from one system call (NtQuerySystemInformation: about 3 ms for 300
/// processes here, no process opened), as a share of all logical processors since the last sample, as
/// Task Manager counts it. GPU: the GPU Engine counters' per-process busy share (its busiest engine), which
/// <see cref="SystemStats"/> reads with its other counters. A program's processes count together (Chrome's
/// dozens are one Chrome), and so do program files that give the same name.
/// </summary>
public sealed class ProcessUsage : IDisposable
{
    // Too much: one program at 30% of the whole processor (about five of sixteen threads, one and a bit of
    // four cores) or 60% of the graphics card, on average over the last 10 seconds, so a short burst (an app
    // starting, a page loading) doesn't count. Or the whole processor at 90% / card at 95%: then whatever
    // takes 10% or more. A program stays high until it falls under four fifths of what made it high.
    public const float CpuHigh = 30, GpuHigh = 60, CpuFull = 90, GpuFull = 95, ShareOfFull = 10;
    const double Window = 10, MinSpan = 6;

    readonly int cores = Math.Max(1, Environment.ProcessorCount);
    nint buffer;
    int bufferSize;
    Dictionary<(long pid, long created), long> lastTimes = [];
    long lastStamp;

    readonly Queue<(double t, float cpu, float gpu)> totals = new();
    readonly Dictionary<string, Queue<(double t, float cpu, float gpu)>> history = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> high = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, double> unnamed = new(StringComparer.OrdinalIgnoreCase);   // file → when to try its name again

    /// <summary>The programs using the processor most, this sample.</summary>
    public IReadOnlyList<ProgramUse> TopCpu { get; private set; } = [];
    /// <summary>The programs using the graphics card most, this sample.</summary>
    public IReadOnlyList<ProgramUse> TopGpu { get; private set; } = [];
    /// <summary>The programs using too much, most first (at most four).</summary>
    public IReadOnlyList<ProgramAlert> High { get; private set; } = [];

    /// <summary>Takes a sample. <paramref name="gpuByPid"/>: each process's share of the card; the totals are the whole machine's.</summary>
    public void Sample(IReadOnlyDictionary<long, double> gpuByPid, float cpuTotal, float gpuTotal)
    {
        long stamp = Stopwatch.GetTimestamp();
        double seconds = lastStamp == 0 ? 0 : (stamp - lastStamp) / (double)Stopwatch.Frequency;
        lastStamp = stamp;
        if (!Query()) return;

        // per program file: its share now, and one of its processes (for its name)
        var cpu = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        var gpu = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        var anyPid = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var times = new Dictionary<(long, long), long>(lastTimes.Count + 16);
        double whole = seconds * 1e7 * cores;   // 100 ns units of all processors together
        int offset = 0;
        while (true)
        {
            long pid = Marshal.ReadInt64(buffer, offset + 80);
            if (pid != 0)   // 0: the idle "process"
            {
                long created = Marshal.ReadInt64(buffer, offset + 32);
                long time = Marshal.ReadInt64(buffer, offset + 40) + Marshal.ReadInt64(buffer, offset + 48);   // user + kernel
                int length = (ushort)Marshal.ReadInt16(buffer, offset + 56);
                nint text = Marshal.ReadIntPtr(buffer, offset + 64);
                string file = text != 0 && length > 0 ? Marshal.PtrToStringUni(text, length / 2) : "System";
                times[(pid, created)] = time;
                anyPid.TryAdd(file, pid);
                if (whole > 0 && lastTimes.TryGetValue((pid, created), out long before) && time > before)
                    cpu[file] = cpu.GetValueOrDefault(file) + (float)(100 * (time - before) / whole);
                if (gpuByPid.TryGetValue(pid, out double g) && g > 0)
                    gpu[file] = gpu.GetValueOrDefault(file) + (float)g;
            }
            int next = Marshal.ReadInt32(buffer, offset);
            if (next == 0) break;
            offset += next;
        }
        lastTimes = times;
        if (whole <= 0) return;   // the first sample only sets the starting times

        // A program is what its files call themselves: a game's client in two files is one row, not the same name twice.
        var byName = new Dictionary<string, (float cpu, float gpu)>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in cpu.Keys.Union(gpu.Keys, StringComparer.OrdinalIgnoreCase))
        {
            float c = cpu.GetValueOrDefault(file), g = gpu.GetValueOrDefault(file);
            if (c < 0.1f && g < 0.1f) continue;
            string name = DisplayName(file, anyPid.GetValueOrDefault(file));
            var (c0, g0) = byName.GetValueOrDefault(name);
            byName[name] = (c0 + c, g0 + g);
        }
        var now = byName.Select(kv => new ProgramUse(kv.Key, Math.Min(100, kv.Value.cpu), Math.Min(100, kv.Value.gpu))).ToList();
        TopCpu = [.. now.Where(p => p.Cpu >= 0.1f).OrderByDescending(p => p.Cpu).Take(6)];
        TopGpu = [.. now.Where(p => p.Gpu >= 0.1f).OrderByDescending(p => p.Gpu).Take(6)];
        High = Judge(now, cpuTotal, gpuTotal);
    }

    /// <summary>Averages over the last <see cref="Window"/> seconds and picks the programs using too much.</summary>
    List<ProgramAlert> Judge(List<ProgramUse> now, float cpuTotal, float gpuTotal)
    {
        double t = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        totals.Enqueue((t, cpuTotal, gpuTotal));
        while (totals.Peek().t < t - Window) totals.Dequeue();
        var busy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in now)
        {
            if (p.Cpu < 0.5f && p.Gpu < 0.5f) continue;   // a sample missing from a program's list counts as nothing
            busy.Add(p.Name);
            if (!history.TryGetValue(p.Name, out var q)) history[p.Name] = q = new();
            q.Enqueue((t, p.Cpu, p.Gpu));
        }
        foreach (var (file, q) in history.ToList())
        {
            while (q.Count > 0 && q.Peek().t < t - Window) q.Dequeue();
            // Closed or idle now: no longer high, even while its 10-second average still is (measured: a
            // 42% program stayed listed 4 s after it had ended).
            if (q.Count == 0 || !busy.Contains(file)) { history.Remove(file); high.Remove(file); }
        }
        int samples = totals.Count;
        if (samples < 3 || t - totals.Peek().t < MinSpan) return [];

        float wholeCpu = totals.Average(x => x.cpu), wholeGpu = totals.Average(x => x.gpu);
        var alerts = new List<(ProgramAlert alert, float weight)>();
        foreach (var (file, q) in history)
        {
            float c = q.Sum(x => x.cpu) / samples, g = q.Sum(x => x.gpu) / samples;
            bool was = high.Contains(file);
            float keep = was ? 0.8f : 1;   // once high, it stays so until clearly lower
            bool cpuHigh = c >= CpuHigh * keep || wholeCpu >= CpuFull * keep && c >= ShareOfFull * keep;
            bool gpuHigh = g >= GpuHigh * keep || wholeGpu >= GpuFull * keep && g >= ShareOfFull * keep;
            if (!cpuHigh && !gpuHigh) { high.Remove(file); continue; }
            high.Add(file);
            alerts.Add((new ProgramAlert(file, file, cpuHigh ? c : null, gpuHigh ? g : null), MathF.Max(c / CpuHigh, g / GpuHigh)));
        }
        high.IntersectWith(alerts.Select(a => a.alert.Key));
        return [.. alerts.OrderByDescending(a => a.weight).Take(4).Select(a => a.alert)];
    }

    /// <summary>For the render test's picture of the card: as if these used too much.</summary>
    internal void Pretend(IReadOnlyList<ProgramAlert> high) => High = high;

    /// <summary>Every process, into the buffer (grown when it doesn't fit).</summary>
    bool Query()
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (buffer == 0)
            {
                bufferSize = Math.Max(bufferSize, 1 << 20);
                buffer = Marshal.AllocHGlobal(bufferSize);
            }
            int status = NtQuerySystemInformation(SystemProcessInformation, buffer, bufferSize, out int needed);
            if (status == 0) return true;
            if (status != STATUS_INFO_LENGTH_MISMATCH) return false;
            Marshal.FreeHGlobal(buffer);
            buffer = 0;
            bufferSize = Math.Max(bufferSize * 2, needed + (64 << 10));
        }
        return false;
    }

    /// <summary>A program's name as its file describes it ("Google Chrome"), else its file name; looked up once.</summary>
    string DisplayName(string file, long pid)
    {
        if (names.TryGetValue(file, out var known)) return known;
        string name = Path.GetFileNameWithoutExtension(file);
        // every busy program is named each sample: one whose process can't be opened is tried again only after a while
        double t = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        if (unnamed.TryGetValue(file, out double retry) && t < retry) return name;
        string? path = ProcessPath(pid);
        if (path is not null)
        {
            try
            {
                if (FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() is { Length: > 0 and <= 40 } description) name = description;
            }
            catch (Exception) { }
        }
        // A process that couldn't be opened this time may be next time: only a name read from its file is kept.
        if (path is not null || pid <= 4) { names[file] = name; unnamed.Remove(file); }
        else unnamed[file] = t + 30;
        return name;
    }

    static string? ProcessPath(long pid)
    {
        nint h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == 0) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    public void Dispose()
    {
        if (buffer != 0) Marshal.FreeHGlobal(buffer);
        buffer = 0;
    }

    const int SystemProcessInformation = 5;
    const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int infoClass, nint buffer, int length, out int returned);
    [DllImport("kernel32.dll")] static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(nint process, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
}
