using System.Diagnostics;
using System.Runtime.InteropServices;
using GlassDock.Core;

namespace GlassDock.Diagnostics;

/// <summary>
/// Where the main loop's processor time goes: the cycles this thread spends in each named piece of work (the
/// messages, the chores, the copy behind the glass, and each window's tick, placing, glass, drawing, hand-over to
/// the graphics card and present), and one log line a minute after the start and then every ten minutes with the
/// biggest pieces as shares of one core, next to the whole process and its other threads. What eats the CPU
/// is then a reading in the log, on any machine.
/// One cycle count per switch (a few thousand a second while something moves), no allocation.
/// </summary>
public static partial class CpuBook
{
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryThreadCycleTime(nint thread, out ulong cycles);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetThreadTimes(nint thread, out long created, out long exited, out long kernel, out long user);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentThread();

    static readonly Dictionary<(string What, string Part), ulong> spent = [];
    static (string What, string Part) open = ("", "");
    static ulong mark, periodCycles;
    static double periodStart = -1, nextLog = 60;
    static double threadCpuAt, processCpuAt;
    static int loops;

    static ulong Cycles() { QueryThreadCycleTime(GetCurrentThread(), out ulong c); return c; }

    static double ThreadCpu()
    {
        GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user);
        return (kernel + user) / 1e7;
    }

    /// <summary>From here on the main thread works on <paramref name="what"/> (of <paramref name="part"/>, if a window's).</summary>
    public static void Enter(string what, string part = "")
    {
        ulong now = Cycles();
        if (open.What.Length > 0)
        {
            spent.TryGetValue(open, out ulong had);
            spent[open] = had + (now - mark);
        }
        open = (what, part);
        mark = now;
    }

    /// <summary>One more round of the loop; at the time, the line.</summary>
    public static void Loop(double now)
    {
        loops++;
        if (periodStart < 0) { Begin(now); return; }
        if (now < nextLog) return;
        Enter("");   // closes the open piece
        double span = now - periodStart;
        double thread = ThreadCpu() - threadCpuAt;
        double process = Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds - processCpuAt;
        ulong total = Cycles() - periodCycles;
        ulong counted = 0;
        foreach (var v in spent.Values) counted += v;
        double perCycle = total > 0 ? thread / total : 0;   // seconds of processor a cycle, this period
        string Share(ulong cycles) => $"{cycles * perCycle / span * 100:0.0}%";
        var top = spent.OrderByDescending(kv => kv.Value).Take(14)
            .Select(kv => $"{kv.Key.What}{(kv.Key.Part.Length > 0 ? " " + kv.Key.Part : "")} {Share(kv.Value)}");
        Log.Write($"cpu over {span / 60:0} min (% of one core): GlassDock {process / span * 100:0.0}%, its main loop {thread / span * 100:0.0}% "
            + $"({loops / span:0} rounds a second), other threads {(process - thread) / span * 100:0.0}%; main loop by piece: {string.Join(", ", top)}, "
            + $"between pieces {Share(total > counted ? total - counted : 0)}");
        nextLog = now + 600;
        Begin(now);
    }

    static void Begin(double now)
    {
        spent.Clear();
        loops = 0;
        periodStart = now;
        threadCpuAt = ThreadCpu();
        processCpuAt = Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds;
        periodCycles = Cycles();
        open = ("", "");
    }
}
