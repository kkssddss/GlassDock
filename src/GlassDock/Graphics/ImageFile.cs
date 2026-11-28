using Vortice.Direct3D11;
using Vortice.WIC;

namespace GlassDock.Graphics;

/// <summary>Image files and CPU pixel buffers (32-bit BGRA, premultiplied alpha).</summary>
public sealed class Pixels(int width, int height, byte[] data)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public int Stride => Width * 4;
    public byte[] Data { get; } = data;
}

public static class ImageFile
{
    public static Pixels Load(string path)
    {
        using var wic = new IWICImagingFactory();
        using var decoder = wic.CreateDecoderFromFileName(path);
        using var frame = decoder.GetFrame(0);
        using var converter = wic.CreateFormatConverter();
        converter.Initialize(frame, PixelFormat.Format32bppPBGRA);
        var size = converter.Size;
        var pixels = new Pixels(size.Width, size.Height, new byte[size.Width * size.Height * 4]);
        converter.CopyPixels((uint)pixels.Stride, pixels.Data);
        return pixels;
    }

    /// <summary>Decodes an image held in memory (PNG, JPEG...).</summary>
    public static Pixels LoadFromBytes(byte[] data)
    {
        using var wic = new IWICImagingFactory();
        using var stream = wic.CreateStream(data);
        using var decoder = wic.CreateDecoderFromStream(stream, DecodeOptions.CacheOnDemand);
        using var frame = decoder.GetFrame(0);
        using var converter = wic.CreateFormatConverter();
        converter.Initialize(frame, PixelFormat.Format32bppPBGRA);
        var size = converter.Size;
        var pixels = new Pixels(size.Width, size.Height, new byte[size.Width * size.Height * 4]);
        converter.CopyPixels((uint)pixels.Stride, pixels.Data);
        return pixels;
    }

    /// <summary>Loads an image scaled and center-cropped to fill width x height (like a "Fill" wallpaper).</summary>
    public static Pixels LoadCover(string path, int width, int height)
    {
        using var wic = new IWICImagingFactory();
        using var decoder = wic.CreateDecoderFromFileName(path);
        using var frame = decoder.GetFrame(0);
        var size = frame.Size;
        float k = MathF.Max((float)width / size.Width, (float)height / size.Height);
        int sw = Math.Max(width, (int)MathF.Ceiling(size.Width * k));
        int sh = Math.Max(height, (int)MathF.Ceiling(size.Height * k));
        using var scaler = wic.CreateBitmapScaler();
        scaler.Initialize(frame, (uint)sw, (uint)sh, BitmapInterpolationMode.Fant);
        using var converter = wic.CreateFormatConverter();
        converter.Initialize(scaler, PixelFormat.Format32bppPBGRA);
        var full = new byte[sw * sh * 4];
        converter.CopyPixels((uint)(sw * 4), full);

        var result = new Pixels(width, height, new byte[width * height * 4]);
        int ox = (sw - width) / 2, oy = (sh - height) / 2;
        for (int y = 0; y < height; y++)
            Buffer.BlockCopy(full, ((y + oy) * sw + ox) * 4, result.Data, y * result.Stride, result.Stride);
        return result;
    }

    /// <summary>Saves as PNG. The pixels are written as-is (meant for opaque images).</summary>
    public static void SavePng(string path, Pixels pixels)
    {
        using var wic = new IWICImagingFactory();
        using var stream = wic.CreateStream(path, FileAccess.Write);
        using var encoder = wic.CreateEncoder(ContainerFormat.Png);
        encoder.Initialize(stream, BitmapEncoderCacheOption.NoCache);
        using var frame = encoder.CreateNewFrame(out var properties);
        frame.Initialize(properties);
        frame.SetSize((uint)pixels.Width, (uint)pixels.Height);
        Guid format = PixelFormat.Format32bppBGRA;
        frame.SetPixelFormat(ref format);
        frame.WritePixels((uint)pixels.Height, (uint)pixels.Stride, pixels.Data);
        frame.Commit();
        encoder.Commit();
        properties?.Dispose();
    }
}

public static class TextureIO
{
    public static unsafe void Upload(Gpu gpu, RenderTexture texture, Pixels pixels)
    {
        fixed (byte* p = pixels.Data)
            gpu.Context.UpdateSubresource(texture.Texture, 0, null, (IntPtr)p, (uint)pixels.Stride, 0);
    }

    public static unsafe Pixels Download(Gpu gpu, RenderTexture texture)
    {
        var desc = texture.Texture.Description;
        desc.Usage = ResourceUsage.Staging;
        desc.BindFlags = BindFlags.None;
        desc.CPUAccessFlags = CpuAccessFlags.Read;
        using var staging = gpu.Device.CreateTexture2D(desc);
        gpu.Context.CopyResource(staging, texture.Texture);

        var result = new Pixels(texture.Width, texture.Height, new byte[texture.Width * texture.Height * 4]);
        var mapped = gpu.Context.Map(staging, 0, MapMode.Read, MapFlags.None);
        try
        {
            fixed (byte* dst = result.Data)
                for (int y = 0; y < texture.Height; y++)
                    Buffer.MemoryCopy((byte*)mapped.DataPointer + y * mapped.RowPitch, dst + y * result.Stride, result.Stride, result.Stride);
        }
        finally
        {
            gpu.Context.Unmap(staging, 0);
        }
        return result;
    }
}
