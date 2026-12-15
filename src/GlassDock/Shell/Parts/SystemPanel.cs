using GlassDock.Graphics;
using GlassDock.SystemInfo;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// Drops from the CPU / GPU numbers: processor, graphics, memory, network, disk on the left; on the right the
/// programs using the processor and the graphics card most, as now (those using too much in orange), and a
/// button to Windows' Task Manager over them.
/// </summary>
public sealed class SystemPanel : PanelPart
{
    bool overButton;

    public SystemPanel(ShellContext ctx) : base(ctx) { }

    /// <summary>"Task Manager ›", at the top right of the programs using the processor.</summary>
    Box TaskButton
    {
        get
        {
            float w = Ctx.Canvas.Measure(Strings.TaskManager, 11.5f * S, FontWeight.SemiBold) + 30 * S, h = 22 * S;
            return new Box(CpuApps.Right - 8 * S - w, CpuApps.Y + 6 * S, w, h);
        }
    }

    public override void OnPointerMove(System.Numerics.Vector2 p)
    {
        bool over = Animated(TaskButton).Contains(p);
        if (over != overButton) { overButton = over; Dirty = true; }
    }

    public override void OnPointerLeave()
    {
        if (overButton) { overButton = false; Dirty = true; }
    }

    public override void OnPointerUp(System.Numerics.Vector2 p)
    {
        if (!Animated(TaskButton).Contains(p)) return;
        Ctx.SetPanel(null);
        Dock.OpenTaskManager();
    }

    // Wider rather than taller, so it still fits a laptop's 768-high screen at 125% (614 units).
    const float LeftW = 360, RightW = 300, Gap = 12, Tall = 404;
    protected override Box Content => TopBar.PanelSpot(Ctx, (LeftW + Gap + RightW) * S, Tall * S);
    protected override bool FromBottom => TopBar.OpensUp(Ctx);   // opens upward from the time in the Dock (or low on the screen)
    Box CpuTile => new(Content.X, Content.Y, LeftW * S, 126 * S);
    Box GpuTile => new(Content.X, Content.Y + 138 * S, LeftW * S, 82 * S);
    Box Small(int i) => new(Content.X + (i % 2) * (LeftW * S / 2 + 6 * S), Content.Y + 232 * S, LeftW * S / 2 - 6 * S, 80 * S);
    Box DiskTile => new(Content.X, Content.Y + 324 * S, LeftW * S, 80 * S);
    Box CpuApps => new(Content.X + (LeftW + Gap) * S, Content.Y, RightW * S, (Tall - Gap) / 2 * S);
    Box GpuApps => CpuApps with { Y = Content.Y + (Tall + Gap) / 2 * S };

    public override void CollectGlass(List<GlassShape> shapes)
    {
        var style = GlassStyle.Panel(S);
        AddTile(shapes, CpuTile, style, 26 * S);
        AddTile(shapes, GpuTile, style, 26 * S);
        for (int i = 0; i < 2; i++) AddTile(shapes, Small(i), style, 22 * S);
        AddTile(shapes, DiskTile, style, 22 * S);
        AddTile(shapes, CpuApps, style, 22 * S);
        AddTile(shapes, GpuApps, style, 22 * S);
    }

    static string Size(double gb) => gb >= 100 ? $"{gb:0} GB" : $"{gb:0.0} GB";

    static string Rate(double bytesPerSec) => bytesPerSec switch
    {
        >= 1e6 => $"{bytesPerSec / 1e6:0.0} MB/s",
        >= 1e3 => $"{bytesPerSec / 1e3:0} KB/s",
        _ => $"{bytesPerSec:0} B/s",
    };

    protected override void DrawContent(Canvas c)
    {
        var st = Ctx.Stats;
        float pad = 14 * S;

        var cpu = CpuTile;
        c.Text(Strings.Cpu, cpu.X + pad, cpu.Y + pad - 4 * S, cpu.W, 20 * S, 12 * S, Ink.Secondary, FontWeight.SemiBold);
        c.Text($"{st.CpuPercent:0}%", cpu.X + pad, cpu.Y + 34 * S, 80 * S, 30 * S, 22 * S, Ink.Primary, FontWeight.SemiBold);
        Meter(c, new Box(cpu.X + pad + 84 * S, cpu.Y + 46 * S, cpu.W - 2 * pad - 84 * S, 7 * S), st.CpuPercent / 100);
        var cores = st.CorePercents;
        if (cores.Length > 0)
        {
            float area = cpu.W - 2 * pad, gap = 3 * S, w = (area - gap * (cores.Length - 1)) / cores.Length, h = 34 * S, bottom = cpu.Bottom - pad;
            for (int i = 0; i < cores.Length; i++)
            {
                float bh = Math.Max(2 * S, h * cores[i] / 100);
                c.FillRoundRect(cpu.X + pad + i * (w + gap), bottom - bh, w, bh, Math.Min(2 * S, w / 2), new Color4(1, 1, 1, 0.85f));
            }
        }

        var gpu = GpuTile;
        string gpuInfo = string.Join(" · ", new[]
        {
            st.GpuTemperature is int t ? $"{t}°C" : null,
            st.GpuWatts is double watts ? $"{watts:0} W" : null,
            st.VramUsedGb is double used ? $"{Strings.Vram} {used:0.0}{(st.VramTotalGb is double total ? $" / {total:0} GB" : " GB")}" : null,
        }.Where(x => x is not null));
        c.Text(Strings.Gpu, gpu.X + pad, gpu.Y + pad - 4 * S, gpu.W - 2 * pad, 20 * S, 12 * S, Ink.Secondary, FontWeight.SemiBold);
        c.Text(gpuInfo, gpu.X + pad, gpu.Y + pad - 4 * S, gpu.W - 2 * pad, 20 * S, 11.5f * S, Ink.Secondary, align: TextAlignment.Trailing);
        c.Text($"{st.GpuPercent:0}%", gpu.X + pad, gpu.Y + 34 * S, 80 * S, 30 * S, 22 * S, Ink.Primary, FontWeight.SemiBold);
        Meter(c, new Box(gpu.X + pad + 84 * S, gpu.Y + 46 * S, gpu.W - 2 * pad - 84 * S, 7 * S), st.GpuPercent / 100);

        SmallTile(c, Small(0), Strings.Memory, Size(st.MemoryUsedGb), Strings.OfTotal($"{st.MemoryUsedGb / Math.Max(1, st.MemoryTotalGb) * 100:0}%", Size(st.MemoryTotalGb)));
        SmallTile(c, Small(1), Strings.Network, "↓ " + Rate(st.NetDownBytesPerSec), "↑ " + Rate(st.NetUpBytesPerSec), bigSize: 14);
        SmallTile(c, DiskTile, Strings.DiskC, Size(st.DiskFreeGb), Strings.FreeOf(Size(st.DiskTotalGb)));

        var programs = st.Programs;
        ProgramsTile(c, CpuApps, Strings.CpuPrograms, st.CpuName, programs.TopCpu, p => p.Cpu, ProcessUsage.CpuHigh);
        var b = TaskButton;
        c.FillRoundRect(b.X, b.Y, b.W, b.H, b.H / 2, overButton ? Ink.Hover : Ink.Fill);
        c.Text(Strings.TaskManager, b.X + 10 * S, b.Y, b.W - 24 * S, b.H, 11.5f * S, overButton ? Ink.Primary : Ink.Secondary, FontWeight.SemiBold);
        Glyphs.ChevronSide(c, new System.Numerics.Vector2(b.Right - 11 * S, b.CenterY), 4 * S, left: false, S, overButton ? Ink.Primary : Ink.Secondary);
        ProgramsTile(c, GpuApps, Strings.GpuPrograms, st.GpuName, programs.TopGpu, p => p.Gpu, ProcessUsage.GpuHigh);
    }

    /// <summary>A list of the busiest programs: name, share and a thin meter under each; too much in orange.</summary>
    void ProgramsTile(Canvas c, Box t, string title, string device, IReadOnlyList<ProgramUse> list, Func<ProgramUse, float> use, float high)
    {
        float pad = 14 * S;
        c.Text(title, t.X + pad, t.Y + pad - 4 * S, t.W - 2 * pad, 20 * S, 12 * S, Ink.Secondary, FontWeight.SemiBold);
        if (device.Length > 0) c.Text(device, t.X + pad, t.Y + 28 * S, t.W - 2 * pad, 16 * S, 11 * S, Ink.Secondary);
        float y = t.Y + 50 * S, row = 23 * S, w = t.W - 2 * pad;
        if (list.Count == 0)
        {
            c.Text(Strings.NothingBusy, t.X + pad, y, w, 20 * S, 12.5f * S, Ink.Secondary);
            return;
        }
        var hot = c.DarkInk ? new Color4(0.78f, 0.33f, 0f, 1) : Ink.Orange;
        foreach (var p in list.Take(6))
        {
            float v = use(p);
            string figure = v >= 10 ? $"{v:0}%" : $"{v:0.0}%";
            c.Text(p.Name, t.X + pad, y, w - 56 * S, 18 * S, 12.5f * S, Ink.Primary);
            c.Text(figure, t.X + pad, y, w, 18 * S, 12.5f * S, v >= high ? hot : Ink.Primary, FontWeight.SemiBold, TextAlignment.Trailing);
            var meter = new Box(t.X + pad, y + 18.5f * S, w, 2.5f * S);
            c.FillRoundRect(meter.X, meter.Y, meter.W, meter.H, meter.H / 2, Ink.Fill);
            c.FillRoundRect(meter.X, meter.Y, Math.Max(meter.H, meter.W * Math.Clamp(v / 100, 0, 1)), meter.H, meter.H / 2, v >= high ? hot : Ink.Secondary);
            y += row;
        }
    }

    void SmallTile(Canvas c, Box t, string title, string big, string sub, float bigSize = 18)
    {
        float pad = 12 * S;
        c.Text(title, t.X + pad, t.Y + pad - 4 * S, t.W - 2 * pad, 18 * S, 12 * S, Ink.Secondary, FontWeight.SemiBold);
        c.Text(big, t.X + pad, t.Y + 28 * S, t.W - 2 * pad, 26 * S, bigSize * S, Ink.Primary, FontWeight.SemiBold);
        c.Text(sub, t.X + pad, t.Y + 54 * S, t.W - 2 * pad, 18 * S, 11.5f * S, Ink.Secondary);
    }

    void Meter(Canvas c, Box b, float value)
    {
        c.FillRoundRect(b.X, b.Y, b.W, b.H, b.H / 2, Ink.Fill);
        c.FillRoundRect(b.X, b.Y, Math.Max(b.H, b.W * Math.Clamp(value, 0, 1)), b.H, b.H / 2, Ink.Primary);
    }
}
