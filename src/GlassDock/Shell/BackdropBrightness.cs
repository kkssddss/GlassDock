using GlassDock.Graphics;

namespace GlassDock.Shell;

/// <summary>
/// How bright the screen behind the shell is, from the deepest blur level (a tiny
/// copy, 1/16 of the screen each way, refreshed a few times a second). Text drawn
/// straight on a blurred page uses it to pick white or near-black, the way iOS picks
/// vibrant text for the content behind it.
/// </summary>
public sealed class BackdropBrightness
{
    float[] luma = [];
    int width, height;
    float scaleX = 1, scaleY = 1;

    /// <summary>Takes a new copy of the deep blur; <paramref name="screenW"/>/<paramref name="screenH"/> map it to screen pixels.</summary>
    public void Update(Pixels deep, int screenW, int screenH)
    {
        var next = new float[deep.Width * deep.Height];
        for (int y = 0; y < deep.Height; y++)
            for (int x = 0; x < deep.Width; x++)
            {
                int i = y * deep.Stride + x * 4;   // BGRA
                next[y * deep.Width + x] = (0.114f * deep.Data[i] + 0.587f * deep.Data[i + 1] + 0.299f * deep.Data[i + 2]) / 255f;
            }
        luma = next;
        width = deep.Width;
        height = deep.Height;
        scaleX = deep.Width / (float)Math.Max(1, screenW);
        scaleY = deep.Height / (float)Math.Max(1, screenH);
    }

    /// <summary>Average brightness (0..1) behind an area of the screen; 0.3 (dark-ish) before anything is known.</summary>
    public float At(Box area)
    {
        if (luma.Length == 0) return 0.3f;
        int x0 = Math.Clamp((int)(area.X * scaleX), 0, width - 1), x1 = Math.Clamp((int)MathF.Ceiling(area.Right * scaleX), x0 + 1, width);
        int y0 = Math.Clamp((int)(area.Y * scaleY), 0, height - 1), y1 = Math.Clamp((int)MathF.Ceiling(area.Bottom * scaleY), y0 + 1, height);
        float sum = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
                sum += luma[y * width + x];
        return sum / ((x1 - x0) * (y1 - y0));
    }
}
