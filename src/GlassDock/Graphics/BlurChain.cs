using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace GlassDock.Graphics;

/// <summary>
/// Produces three blurred copies of a backdrop texture:
/// <see cref="Soft"/> (half resolution, a few pixels of blur) for clear glass,
/// <see cref="Heavy"/> (quarter resolution, wide blur) for frosted panels, and
/// <see cref="Deep"/> (1/16 resolution, very wide blur) for full-screen pages like All apps,
/// which also tells the shell how bright the backdrop is (<see cref="ReadDeep"/>).
/// </summary>
public sealed class BlurChain : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct BlurParams
    {
        public Vector2 SourceTexel;
        public Vector2 Direction;
    }

    readonly Gpu gpu;
    readonly ID3D11VertexShader vertexShader;
    readonly ID3D11PixelShader downsample;
    readonly ID3D11PixelShader gaussian;
    readonly ID3D11Buffer constants;
    RenderTexture? halfA, halfB, quarterA, quarterB, eighthA, eighthB, deepA, deepB;

    /// <summary>Run at least once: the blurred pictures exist.</summary>
    public bool Ready => halfA is not null && quarterA is not null && deepA is not null;

    public ID3D11ShaderResourceView Soft => halfA?.View ?? throw new InvalidOperationException("Run() first.");
    public ID3D11ShaderResourceView Heavy => quarterA?.View ?? throw new InvalidOperationException("Run() first.");
    public ID3D11ShaderResourceView Deep => deepA?.View ?? throw new InvalidOperationException("Run() first.");

    /// <summary>The deepest blur copied back to the CPU (tiny: 1/16 of the screen each way).</summary>
    public Pixels ReadDeep() => TextureIO.Download(gpu, deepA ?? throw new InvalidOperationException("Run() first."));

    public BlurChain(Gpu gpu)
    {
        this.gpu = gpu;
        vertexShader = gpu.Device.CreateVertexShader(gpu.CompileShader("Blur.hlsl", "VSMain", "vs_5_0"));
        downsample = gpu.Device.CreatePixelShader(gpu.CompileShader("Blur.hlsl", "PSDownsample", "ps_5_0"));
        gaussian = gpu.Device.CreatePixelShader(gpu.CompileShader("Blur.hlsl", "PSGaussian", "ps_5_0"));
        constants = gpu.Device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<BlurParams>(), BindFlags.ConstantBuffer));
    }

    public void Run(ID3D11ShaderResourceView source, int width, int height)
    {
        EnsureTargets(width, height);
        Pass(downsample, source, width, height, halfA!, Vector2.Zero);
        Pass(gaussian, halfA!.View, halfA.Width, halfA.Height, halfB!, Vector2.UnitX);
        Pass(gaussian, halfB!.View, halfB.Width, halfB.Height, halfA, Vector2.UnitY);

        Pass(downsample, halfA.View, halfA.Width, halfA.Height, quarterA!, Vector2.Zero);
        for (int i = 0; i < 2; i++)
        {
            Pass(gaussian, quarterA!.View, quarterA.Width, quarterA.Height, quarterB!, Vector2.UnitX);
            Pass(gaussian, quarterB!.View, quarterB.Width, quarterB.Height, quarterA, Vector2.UnitY);
        }

        Pass(downsample, quarterA.View, quarterA.Width, quarterA.Height, eighthA!, Vector2.Zero);
        Pass(gaussian, eighthA!.View, eighthA.Width, eighthA.Height, eighthB!, Vector2.UnitX);
        Pass(gaussian, eighthB!.View, eighthB.Width, eighthB.Height, eighthA, Vector2.UnitY);
        Pass(downsample, eighthA.View, eighthA.Width, eighthA.Height, deepA!, Vector2.Zero);
        for (int i = 0; i < 2; i++)
        {
            Pass(gaussian, deepA!.View, deepA.Width, deepA.Height, deepB!, Vector2.UnitX);
            Pass(gaussian, deepB!.View, deepB.Width, deepB.Height, deepA, Vector2.UnitY);
        }
    }

    void EnsureTargets(int width, int height)
    {
        int hw = Math.Max(1, width / 2), hh = Math.Max(1, height / 2);
        int qw = Math.Max(1, width / 4), qh = Math.Max(1, height / 4);
        int ew = Math.Max(1, width / 8), eh = Math.Max(1, height / 8);
        int dw = Math.Max(1, width / 16), dh = Math.Max(1, height / 16);
        if (halfA is not null && halfA.Width == hw && halfA.Height == hh)
            return;
        DisposeTargets();
        halfA = gpu.CreateRenderTexture(hw, hh);
        halfB = gpu.CreateRenderTexture(hw, hh);
        quarterA = gpu.CreateRenderTexture(qw, qh);
        quarterB = gpu.CreateRenderTexture(qw, qh);
        eighthA = gpu.CreateRenderTexture(ew, eh);
        eighthB = gpu.CreateRenderTexture(ew, eh);
        deepA = gpu.CreateRenderTexture(dw, dh);
        deepB = gpu.CreateRenderTexture(dw, dh);
    }

    void Pass(ID3D11PixelShader shader, ID3D11ShaderResourceView source, int sourceWidth, int sourceHeight, RenderTexture target, Vector2 direction)
    {
        var ctx = gpu.Context;
        var p = new BlurParams { SourceTexel = new Vector2(1f / sourceWidth, 1f / sourceHeight), Direction = direction };
        ctx.UpdateSubresource(in p, constants);

        ctx.OMSetRenderTargets(target.Target);
        ctx.RSSetViewport(0, 0, target.Width, target.Height);
        ctx.OMSetBlendState(gpu.Opaque);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(vertexShader);
        ctx.PSSetShader(shader);
        ctx.PSSetConstantBuffer(0, constants);
        ctx.PSSetSampler(0, gpu.LinearClamp);
        ctx.PSSetShaderResource(0, source);
        ctx.Draw(3, 0);
        ctx.PSSetShaderResource(0, null!);  // unbind so the texture can be a render target next
    }

    void DisposeTargets()
    {
        halfA?.Dispose(); halfB?.Dispose(); quarterA?.Dispose(); quarterB?.Dispose();
        eighthA?.Dispose(); eighthB?.Dispose(); deepA?.Dispose(); deepB?.Dispose();
        halfA = halfB = quarterA = quarterB = eighthA = eighthB = deepA = deepB = null;
    }

    public void Dispose()
    {
        DisposeTargets();
        constants.Dispose();
        gaussian.Dispose();
        downsample.Dispose();
        vertexShader.Dispose();
    }
}
