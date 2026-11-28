using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;

namespace GlassDock.Graphics;

/// <summary>
/// A per-pixel transparent drawing surface for a window: a premultiplied-alpha
/// swap chain shown through DirectComposition (the window has no GDI bitmap).
/// </summary>
public sealed class CompositionSurface : IDisposable
{
    readonly Gpu gpu;
    readonly IDCompositionDevice composition;
    readonly IDCompositionTarget target;
    readonly IDCompositionVisual visual;
    readonly IDXGISwapChain1 swapChain;
    ID3D11Texture2D? backBuffer;
    ID3D11RenderTargetView? backBufferView;

    public int Width { get; private set; }
    public int Height { get; private set; }

    public CompositionSurface(Gpu gpu, nint hwnd, int width, int height)
    {
        this.gpu = gpu;
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);

        using var dxgiDevice = gpu.Device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        using var factory = adapter.GetParent<IDXGIFactory2>();
        swapChain = factory.CreateSwapChainForComposition(gpu.Device, new SwapChainDescription1
        {
            Width = (uint)Width,
            Height = (uint)Height,
            Format = Format.B8G8R8A8_UNorm,
            BufferCount = 2,
            BufferUsage = Usage.RenderTargetOutput,
            SampleDescription = new SampleDescription(1, 0),
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = AlphaMode.Premultiplied,
            Scaling = Scaling.Stretch,
        });

        composition = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);
        composition.CreateTargetForHwnd(hwnd, true, out target).CheckError();
        composition.CreateVisual(out visual).CheckError();
        visual.SetContent(swapChain).CheckError();
        target.SetRoot(visual).CheckError();
        composition.Commit().CheckError();
    }

    public void Resize(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width == Width && height == Height) return;
        ReleaseBackBuffer();
        swapChain.ResizeBuffers(2, (uint)width, (uint)height, Format.B8G8R8A8_UNorm, SwapChainFlags.None).CheckError();
        Width = width;
        Height = height;
    }

    /// <summary>The back buffer to draw the next frame into (cleared to transparent).</summary>
    public (ID3D11Texture2D texture, ID3D11RenderTargetView view) BeginFrame()
    {
        if (backBufferView is null)
        {
            backBuffer = swapChain.GetBuffer<ID3D11Texture2D>(0);
            backBufferView = gpu.Device.CreateRenderTargetView(backBuffer);
        }
        gpu.Context.ClearRenderTargetView(backBufferView, new Vortice.Mathematics.Color4(0, 0, 0, 0));
        return (backBuffer!, backBufferView);
    }

    public void Present(bool vsync = false)
    {
        swapChain.Present(vsync ? 1u : 0u, PresentFlags.None);
        ReleaseBackBuffer();
    }

    void ReleaseBackBuffer()
    {
        gpu.Context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
        backBufferView?.Dispose();
        backBuffer?.Dispose();
        backBufferView = null;
        backBuffer = null;
    }

    public void Dispose()
    {
        ReleaseBackBuffer();
        visual.Dispose();
        target.Dispose();
        composition.Dispose();
        swapChain.Dispose();
    }
}
