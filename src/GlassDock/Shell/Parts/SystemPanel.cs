using GlassDock.Graphics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>Drops from the CPU / GPU numbers: processor, graphics, memory, network, disk.</summary>
public sealed class SystemPanel : PanelPart
{
    public SystemPanel(ShellContext ctx) : base(ctx) { }

    protected override Box Content => TopBar.PanelSpot(Ctx, 360 * S, 404 * S);
    protected override bool FromBottom => TopBar.OpensUp(Ctx);   // opens upward from the time in the Dock (or low on the screen)
    Box CpuTile => new(Content.X, Content.Y, Content.W, 126 * S);
    Box GpuTile => new(Content.X, Content.Y + 138 * S, Content.W, 82 * S);
    Box Small(int i) => new(Content.X + (i % 2) * (Content.W / 2 + 6 * S), Content.Y + 232 * S, Content.W / 2 - 6 * S, 80 * S);
    Box DiskTile => new(Content.X, Content.Y + 324 * S, Content.W, 80 * S);

    public override void CollectGlass(List<GlassShape> shapes)
    {
        var style = GlassStyle.Panel(S);
        AddTile(shapes, CpuTile, style, 26 * S);
        AddTile(shapes, GpuTile, style, 26 * S);
        for (int i = 0; i < 2; i++) AddTile(shapes, Small(i), style, 22 * S);
        AddTile(shapes, DiskTile, style, 22 * S);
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
            st.VramUsedGb is double used ? $"{Strings.Vram} {used:0.0}{(st.VramTotalGb is double total ? $" / {total:0} GB" : " GB")}" : null,
        }.Where(x => x is not null));
        c.Text(Strings.Gpu, gpu.X + pad, gpu.Y + pad - 4 * S, gpu.W - 2 * pad, 20 * S, 12 * S, Ink.Secondary, FontWeight.SemiBold);
        c.Text(gpuInfo, gpu.X + pad, gpu.Y + pad - 4 * S, gpu.W - 2 * pad, 20 * S, 11.5f * S, Ink.Secondary, align: TextAlignment.Trailing);
        c.Text($"{st.GpuPercent:0}%", gpu.X + pad, gpu.Y + 34 * S, 80 * S, 30 * S, 22 * S, Ink.Primary, FontWeight.SemiBold);
        Meter(c, new Box(gpu.X + pad + 84 * S, gpu.Y + 46 * S, gpu.W - 2 * pad - 84 * S, 7 * S), st.GpuPercent / 100);

        SmallTile(c, Small(0), Strings.Memory, Size(st.MemoryUsedGb), Strings.OfTotal($"{st.MemoryUsedGb / Math.Max(1, st.MemoryTotalGb) * 100:0}%", Size(st.MemoryTotalGb)));
        SmallTile(c, Small(1), Strings.Network, "↓ " + Rate(st.NetDownBytesPerSec), "↑ " + Rate(st.NetUpBytesPerSec), bigSize: 14);
        SmallTile(c, DiskTile, Strings.DiskC, Size(st.DiskFreeGb), Strings.FreeOf(Size(st.DiskTotalGb)));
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
