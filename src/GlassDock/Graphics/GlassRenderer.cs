using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace GlassDock.Graphics;

/// <summary>How a piece of glass looks. Lengths are in device pixels.</summary>
public readonly record struct GlassStyle(
    float Bezel,          // width of the curved rim
    float Refraction,     // how far the rim bends the backdrop, in pixels
    float Dispersion,     // color split of the refraction (0..1)
    float Frost,          // 0 = clear, 0.5 = slightly soft, 1 = fully frosted, 2 = blurred beyond recognition
    float RimLight,       // strength of the specular rim and sheen
    float ShadowOpacity,
    float ShadowSize,
    Vector4 Tint,         // rgb + amount
    float Legibility = 0, // 0..1: frost and darken where the backdrop is bright or busy, so text on it reads
    float Opacity = 1,    // fades the whole piece of glass (full-screen pages fade in instead of popping in)
    float Vivid = 0)      // how much more vivid it makes what's behind it (0: the usual 1.2; 1: unchanged)
{
    /// <summary>0 = frosted .. 1 = crystal clear (user setting).</summary>
    public static float Clarity { get; set; } = 0.85f;
    /// <summary>Rim reflection strength (user setting).</summary>
    public static float Reflection { get; set; } = 1.5f;

    /// <summary>Glass for the status block and the Dock: well frosted, with the glassy rim and sheen.</summary>
    public static GlassStyle Clear(float scale) =>
        new(22 * scale, (14 + 6 * Clarity) * scale, 0.08f, 0.5f + 0.6f * (1 - Clarity), Reflection, 0.22f, 24 * scale, new Vector4(1, 1, 1, 0.06f * (1 - Clarity)));

    /// <summary>
    /// Panel tiles: deeply frosted (beyond the heavy blur at the default clarity), keeping the
    /// backdrop's colors, with the glassy rim; text on them turns dark when they're light.
    /// </summary>
    public static GlassStyle Panel(float scale) =>
        new(22 * scale, (14 + 6 * Clarity) * scale, 0.08f, 0.9f + 0.7f * (1 - Clarity), Reflection, 0.18f, 24 * scale, new Vector4(0.08f, 0.09f, 0.16f, 0.06f + 0.1f * (1 - Clarity)), Legibility: 1);

    /// <summary>
    /// Without the drop shadow: for glass whose window region hugs it (the Dock, a menu, a card, a sheet). The region
    /// clips drawing as plain rectangles, so a shadow reaching past it showed as a square-cornered band round the
    /// rounded glass (seen on the Dock, 12-06).
    /// </summary>
    public GlassStyle Unshadowed => this with { ShadowOpacity = 0 };

    public GlassStyle WithBezelFor(float width, float height, float radius)
    {
        // Keep the rim inside small shapes: never wider than about half the shape.
        float bezel = MathF.Min(Bezel, MathF.Min(radius * 1.1f, MathF.Min(width, height) / 2.2f));
        float ratio = Bezel > 0 ? bezel / Bezel : 1;
        return this with { Bezel = bezel, Refraction = Refraction * ratio };
    }
}

/// <summary>One rounded rectangle of glass, laid out exactly like five float4 registers in Glass.hlsl.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct GlassShape
{
    public const int Registers = 5;

    public Vector4 Rect;      // x, y, width, height
    public Vector4 Geometry;  // radius, bezel, refraction, dispersion
    public Vector4 Surface;   // frost, rim light, shadow opacity, shadow size
    public Vector4 Tint;
    public Vector4 Extra;     // legibility, opacity, unused

    public static GlassShape Create(float x, float y, float width, float height, float radius, GlassStyle style)
    {
        var s = style.WithBezelFor(width, height, radius);
        return new GlassShape
        {
            Rect = new Vector4(x, y, width, height),
            Geometry = new Vector4(radius, s.Bezel, s.Refraction, s.Dispersion),
            Surface = new Vector4(s.Frost, s.RimLight, s.ShadowOpacity, s.ShadowSize),
            Tint = s.Tint,
            Extra = new Vector4(s.Legibility, Math.Clamp(s.Opacity, 0, 1), s.Vivid, 0),
        };
    }
}

/// <summary>Draws glass shapes over a target, refracting a backdrop texture.</summary>
public sealed class GlassRenderer : IDisposable
{
    public const int MaxShapes = 32;

    [InlineArray(MaxShapes)]
    struct ShapeBlock
    {
        GlassShape first;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FrameConstants
    {
        public Vector2 TargetSize;
        public Vector2 BackdropOrigin;
        public Vector2 BackdropSize;
        public Vector2 LightDir;
        public uint ShapeCount;
        public float Pad0, Pad1, Pad2;
        public ShapeBlock Shapes;
    }

    readonly Gpu gpu;
    readonly ID3D11VertexShader vertexShader;
    readonly ID3D11PixelShader pixelShader;
    readonly ID3D11Buffer constants;

    public GlassRenderer(Gpu gpu)
    {
        this.gpu = gpu;
        vertexShader = gpu.Device.CreateVertexShader(gpu.CompileShader("Glass.hlsl", "VSMain", "vs_5_0"));
        pixelShader = gpu.Device.CreatePixelShader(gpu.CompileShader("Glass.hlsl", "PSMain", "ps_5_0"));
        constants = gpu.Device.CreateBuffer(new BufferDescription((uint)Unsafe.SizeOf<FrameConstants>(), BindFlags.ConstantBuffer));
    }

    /// <param name="target">Where to draw. Glass is blended over what is already there.</param>
    /// <param name="backdropOrigin">Backdrop pixel that lines up with the target's top-left corner.</param>
    /// <param name="lightDir">Direction the light comes from (y down), e.g. top-left = (-0.55, -0.83).</param>
    public void Draw(ID3D11RenderTargetView target, int targetWidth, int targetHeight,
        ID3D11ShaderResourceView backdrop, int backdropWidth, int backdropHeight, BlurChain blur,
        Vector2 backdropOrigin, ReadOnlySpan<GlassShape> shapes, Vector2 lightDir)
    {
        var frame = new FrameConstants
        {
            TargetSize = new Vector2(targetWidth, targetHeight),
            BackdropOrigin = backdropOrigin,
            BackdropSize = new Vector2(backdropWidth, backdropHeight),
            LightDir = Vector2.Normalize(lightDir),
            ShapeCount = (uint)Math.Min(shapes.Length, MaxShapes),
        };
        for (int i = 0; i < frame.ShapeCount; i++)
            frame.Shapes[i] = shapes[i];

        var ctx = gpu.Context;
        ctx.UpdateSubresource(in frame, constants);
        ctx.OMSetRenderTargets(target);
        ctx.RSSetViewport(0, 0, targetWidth, targetHeight);
        ctx.OMSetBlendState(gpu.PremultipliedOver);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(vertexShader);
        ctx.PSSetShader(pixelShader);
        ctx.PSSetConstantBuffer(0, constants);
        ctx.PSSetSampler(0, gpu.LinearClamp);
        ctx.PSSetShaderResources(0, [backdrop, blur.Soft, blur.Heavy, blur.Deep]);
        ctx.Draw(3, 0);
        ctx.PSSetShaderResources(0, [null!, null!, null!, null!]);
    }

    public void Dispose()
    {
        constants.Dispose();
        pixelShader.Dispose();
        vertexShader.Dispose();
    }
}
