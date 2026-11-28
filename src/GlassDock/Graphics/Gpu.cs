using System.Reflection;
using System.Text;
using SharpGen.Runtime;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace GlassDock.Graphics;

/// <summary>
/// The Direct3D 11 device shared by every window and offscreen pass, plus the
/// small pieces of state that all passes reuse (sampler, blend states, shader cache).
/// </summary>
public sealed class Gpu : IDisposable
{
    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    public ID3D11SamplerState LinearClamp { get; }
    /// <summary>Premultiplied "over": result = src + dst * (1 - src.a).</summary>
    public ID3D11BlendState PremultipliedOver { get; }
    public ID3D11BlendState Opaque { get; }

    readonly Dictionary<string, byte[]> shaderCache = new();

    public Gpu()
    {
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels,
            out ID3D11Device device, out ID3D11DeviceContext context).CheckError();
        Device = device;
        Context = context;

        LinearClamp = Device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp));

        var over = new BlendDescription();
        over.RenderTarget[0] = new RenderTargetBlendDescription
        {
            BlendEnable = true,
            SourceBlend = Blend.One,
            DestinationBlend = Blend.InverseSourceAlpha,
            BlendOperation = BlendOperation.Add,
            SourceBlendAlpha = Blend.One,
            DestinationBlendAlpha = Blend.InverseSourceAlpha,
            BlendOperationAlpha = BlendOperation.Add,
            RenderTargetWriteMask = ColorWriteEnable.All,
        };
        PremultipliedOver = Device.CreateBlendState(over);
        Opaque = Device.CreateBlendState(BlendDescription.Opaque);
    }

    /// <summary>Compiles an entry point from an embedded .hlsl file (cached per process).</summary>
    public byte[] CompileShader(string file, string entryPoint, string profile)
    {
        string key = $"{file}|{entryPoint}|{profile}";
        if (shaderCache.TryGetValue(key, out var cached))
            return cached;

        string source = LoadShaderSource(file);
        Result hr = Compiler.Compile(source, entryPoint, file, profile, out Blob blob, out Blob? errors);
        if (hr.Failure)
        {
            string message = errors?.AsString() ?? hr.ToString();
            errors?.Dispose();
            throw new InvalidOperationException($"Shader {file}:{entryPoint} failed to compile: {message}");
        }
        errors?.Dispose();
        byte[] bytes = blob.AsBytes();
        blob.Dispose();
        shaderCache[key] = bytes;
        return bytes;
    }

    static string LoadShaderSource(string file)
    {
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Shaders." + file)
            ?? throw new FileNotFoundException("Embedded shader not found: " + file);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>A texture usable both as a shader input and as a render target.</summary>
    public RenderTexture CreateRenderTexture(int width, int height, Format format = Format.B8G8R8A8_UNorm)
        => new(this, width, height, format);

    public void Dispose()
    {
        Opaque.Dispose();
        PremultipliedOver.Dispose();
        LinearClamp.Dispose();
        Context.Dispose();
        Device.Dispose();
    }
}

/// <summary>A 2D texture with a shader resource view and a render target view.</summary>
public sealed class RenderTexture : IDisposable
{
    public int Width { get; }
    public int Height { get; }
    public ID3D11Texture2D Texture { get; }
    public ID3D11ShaderResourceView View { get; }
    public ID3D11RenderTargetView Target { get; }

    public RenderTexture(Gpu gpu, int width, int height, Format format)
    {
        Width = width;
        Height = height;
        Texture = gpu.Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
        });
        View = gpu.Device.CreateShaderResourceView(Texture);
        Target = gpu.Device.CreateRenderTargetView(Texture);
    }

    public void Dispose()
    {
        Target.Dispose();
        View.Dispose();
        Texture.Dispose();
    }
}
