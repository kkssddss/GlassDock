namespace GlassDock.SystemInfo;

/// <summary>
/// One brightness control for the screen, like the slider in macOS Control Center.
/// It only makes the picture brighter or darker and never touches its colors:
///   HDR on  → Windows' SDR content brightness (monitors lock their own brightness in HDR),
///   HDR off → the monitor's own backlight over DDC/CI.
/// Writes go through worker threads that apply only the latest value, so dragging
/// the slider never waits on the driver or the monitor.
/// </summary>
public sealed class ScreenBrightness
{
    public enum Source { None, Windows, Monitor }

    const double MinNits = 80, MaxNits = 480;

    readonly DisplayControl? monitor;
    readonly WindowsDisplay? windows;
    readonly AutoResetEvent signal = new(false);
    double pendingNits = double.NaN;
    Thread? worker;

    public ScreenBrightness(DisplayControl? monitor, WindowsDisplay? windows)
    {
        this.monitor = monitor;
        this.windows = windows;
    }

    /// <summary>Which control the slider is driving right now.</summary>
    public Source Using { get; private set; }

    /// <summary>Slider position 0..1, or null when this screen can't be dimmed from software.</summary>
    public float? Value { get; private set; }

    /// <summary>The SDR brightness in nits when <see cref="Using"/> is Windows.</summary>
    public double? Nits { get; private set; }

    /// <summary>Re-reads the current state (cheap; call when the panel opens or HDR changes).</summary>
    public void Refresh()
    {
        if (windows is not null && windows.Hdr().enabled && windows.SdrNits() is int nits)
        {
            Using = Source.Windows;
            Nits = nits;
            Value = FromNits(nits);
        }
        else if (monitor?.Brightness is int percent)
        {
            Using = Source.Monitor;
            Nits = null;
            Value = percent / 100f;
        }
        else
        {
            Using = Source.None;
            Nits = null;
            Value = null;
        }
    }

    public void Set(float value)
    {
        value = Math.Clamp(value, 0, 1);
        switch (Using)
        {
            case Source.Monitor:
                Value = value;
                monitor!.SetBrightness((int)MathF.Round(value * 100));
                break;
            case Source.Windows:
                Value = value;
                Nits = ToNits(value);
                Interlocked.Exchange(ref pendingNits, Nits.Value);
                StartWorker();
                signal.Set();
                break;
        }
    }

    void StartWorker()
    {
        if (worker is not null) return;
        worker = new Thread(() =>
        {
            while (signal.WaitOne())
            {
                double nits = Interlocked.Exchange(ref pendingNits, double.NaN);
                if (!double.IsNaN(nits)) windows!.SetSdrNits(nits);
            }
        }) { IsBackground = true, Name = "sdr brightness" };
        worker.Start();
    }

    // Even steps in perceived lightness (roughly the cube root of luminance) rather than
    // in nits, so the dark end of the slider isn't cramped into a few pixels.
    static float FromNits(double nits)
    {
        double lo = Math.Cbrt(MinNits), hi = Math.Cbrt(MaxNits);
        return (float)Math.Clamp((Math.Cbrt(nits) - lo) / (hi - lo), 0, 1);
    }

    static double ToNits(float value)
    {
        double lo = Math.Cbrt(MinNits), hi = Math.Cbrt(MaxNits);
        double c = lo + value * (hi - lo);
        return Math.Clamp(c * c * c, MinNits, MaxNits);
    }
}
