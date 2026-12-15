using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace GlassDock.Graphics;

/// <summary>
/// Reads what is on one monitor through DXGI desktop duplication, so glass can
/// refract it. Windows marked with WDA_EXCLUDEFROMCAPTURE (ours) are left out
/// of the image, so the glass never sees itself.
/// </summary>
public sealed class DesktopCapture : IDisposable
{
    readonly Gpu gpu;
    readonly IDXGIOutput1 output;
    IDXGIOutputDuplication? duplication;

    /// <summary>Monitor bounds in virtual-screen pixels.</summary>
    public Int4 Bounds { get; }
    public int FramesCaptured { get; private set; }

    public DesktopCapture(Gpu gpu, nint monitor)
    {
        this.gpu = gpu;
        using var dxgiDevice = gpu.Device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        for (uint i = 0; adapter.EnumOutputs(i, out IDXGIOutput? candidate).Success; i++)
        {
            var desc = candidate!.Description;
            if (desc.Monitor == monitor)
            {
                output = candidate.QueryInterface<IDXGIOutput1>();
                candidate.Dispose();
                var r = desc.DesktopCoordinates;
                Bounds = new Int4(r.Left, r.Top, r.Right, r.Bottom);
                Start();
                return;
            }
            candidate.Dispose();
        }
        throw new InvalidOperationException("The monitor is not driven by the GPU this device runs on.");
    }

    /// <summary>Waits for this monitor's next refresh (the host's loop, between an animal's pictures).</summary>
    public void WaitForVBlank() => output.WaitForVBlank();

    void Start()
    {
        duplication?.Dispose();
        duplication = output.DuplicateOutput(gpu.Device);
    }

    /// <summary>
    /// Copies the rectangle (x, y, width of dst, height of dst), given in virtual-screen
    /// pixels, into <paramref name="dst"/> if the screen changed. Returns true when a new image was copied.
    /// </summary>
    public bool TryCopy(RenderTexture dst, int x, int y, uint timeoutMs)
    {
        if (duplication is null)
            Start();

        Result hr = duplication!.AcquireNextFrame(timeoutMs, out OutduplFrameInfo info, out IDXGIResource? resource);
        if (hr == Vortice.DXGI.ResultCode.WaitTimeout)
            return false;
        if (hr == Vortice.DXGI.ResultCode.AccessLost)
        {
            // Mode change, secure desktop (UAC), full-screen exclusive app...: start over.
            duplication.Dispose();
            duplication = null;
            return false;
        }
        hr.CheckError();

        try
        {
            if (info.LastPresentTime == 0 && FramesCaptured > 0)
                return false;   // only the mouse moved

            using var frame = resource!.QueryInterface<ID3D11Texture2D>();
            // Clip the requested rectangle to the monitor; out-of-monitor parts keep old pixels.
            int left = Math.Max(x, Bounds.X), top = Math.Max(y, Bounds.Y);
            int right = Math.Min(x + dst.Width, Bounds.Z), bottom = Math.Min(y + dst.Height, Bounds.W);
            if (right <= left || bottom <= top)
                return false;
            var box = new Box(left - Bounds.X, top - Bounds.Y, 0, right - Bounds.X, bottom - Bounds.Y, 1);
            gpu.Context.CopySubresourceRegion(dst.Texture, 0, (uint)(left - x), (uint)(top - y), 0, frame, 0, box);
            FramesCaptured++;
            return true;
        }
        finally
        {
            resource?.Dispose();
            duplication.ReleaseFrame();
        }
    }

    public void Dispose()
    {
        duplication?.Dispose();
        output.Dispose();
    }
}
