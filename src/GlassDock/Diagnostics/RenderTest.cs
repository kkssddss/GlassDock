using System.Numerics;
using GlassDock.Graphics;

namespace GlassDock.Diagnostics;

/// <summary>
/// Renders the glass layout of the design mockup over a backdrop image and saves
/// the result as a PNG, entirely offscreen. Used to tune the material without
/// putting any window on screen.
///
/// Usage: GlassDock.exe --render-test backdrop.png out.png
/// </summary>
public static class RenderTest
{
    public static int Run(string backdropPath, string outputPath)
    {
        try
        {
            var backdropPixels = ImageFile.Load(backdropPath);
            int w = backdropPixels.Width, h = backdropPixels.Height;
            float scale = w / 1280f;   // layout below is in 1280-wide logical pixels

            using var gpu = new Gpu();
            using var backdrop = gpu.CreateRenderTexture(w, h);
            TextureIO.Upload(gpu, backdrop, backdropPixels);

            using var blur = new BlurChain(gpu);
            blur.Run(backdrop.View, w, h);

            using var target = gpu.CreateRenderTexture(w, h);
            gpu.Context.CopyResource(target.Texture, backdrop.Texture);

            var clear = GlassStyle.Clear(scale);
            var panel = GlassStyle.Panel(scale);
            GlassShape S(float x, float y, float sw, float sh, float r, GlassStyle style) =>
                GlassShape.Create(x * scale, y * scale, sw * scale, sh * scale, r * scale, style);

            GlassShape[] shapes =
            [
                S(10, 7, 1260, 36, 18, clear),     // top bar
                S(300, 670, 680, 78, 30, clear),   // Dock
                S(16, 455, 300, 197, 22, panel),   // note card
                S(890, 52, 380, 134, 26, panel),   // Control Center: sound
                S(890, 198, 380, 134, 26, panel),  // Control Center: microphone
                S(890, 344, 380, 248, 26, panel),  // Control Center: display
                S(904, 88, 40, 40, 20, clear),     // round mute button
                S(904, 234, 40, 40, 20, clear),    // round mute button
            ];

            using var renderer = new GlassRenderer(gpu);
            var started = System.Diagnostics.Stopwatch.StartNew();
            renderer.Draw(target.Target, w, h, backdrop.View, w, h, blur, Vector2.Zero, shapes, new Vector2(-0.55f, -0.83f));
            var pixels = TextureIO.Download(gpu, target);
            started.Stop();

            ImageFile.SavePng(outputPath, pixels);
            File.WriteAllText(outputPath + ".log", $"ok {w}x{h}, {shapes.Length} shapes, draw+readback {started.ElapsedMilliseconds} ms\n");
            return 0;
        }
        catch (Exception e)
        {
            File.WriteAllText(outputPath + ".log", e.ToString());
            return 1;
        }
    }
}
