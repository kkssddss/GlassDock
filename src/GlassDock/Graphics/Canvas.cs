using System.Numerics;
using Vortice;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace GlassDock.Graphics;

/// <summary>
/// Direct2D drawing (text, icons, simple shapes) on top of a Direct3D texture,
/// sharing the same GPU device. All coordinates are device pixels.
/// </summary>
public sealed class Canvas : IDisposable
{
    readonly ID2D1Factory1 factory;
    readonly ID2D1Device device;
    readonly IDWriteFactory dwrite;
    readonly ID2D1SolidColorBrush brush;
    readonly ID2D1StrokeStyle roundStroke;
    readonly Dictionary<(float, FontWeight, TextAlignment), IDWriteTextFormat> formats = new();
    ID2D1Bitmap1? targetBitmap;

    public ID2D1DeviceContext Context { get; }
    public string Locale { get; set; } = "en-us";
    /// <summary>Multiplies the alpha of everything drawn (used for fades).</summary>
    public float Opacity { get; set; } = 1;
    public string FontFamily { get; set; } = "Segoe UI Variable Text";

    public Canvas(Gpu gpu)
    {
        factory = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.SingleThreaded, DebugLevel.None);
        using var dxgiDevice = gpu.Device.QueryInterface<IDXGIDevice>();
        device = factory.CreateDevice(dxgiDevice);
        Context = device.CreateDeviceContext(DeviceContextOptions.None);
        // ClearType needs an opaque target; ours are transparent.
        Context.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
        dwrite = DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);
        brush = Context.CreateSolidColorBrush(new Color4(1, 1, 1, 1));
        roundStroke = factory.CreateStrokeStyle(new StrokeStyleProperties
        {
            StartCap = CapStyle.Round,
            EndCap = CapStyle.Round,
            LineJoin = LineJoin.Round,
        });
    }

    public void Begin(ID3D11Texture2D target)
    {
        using var surface = target.QueryInterface<IDXGISurface>();
        targetBitmap = Context.CreateBitmapFromDxgiSurface(surface, new BitmapProperties1(
            new PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96,
            BitmapOptions.Target | BitmapOptions.CannotDraw));
        Context.Target = targetBitmap;
        Context.BeginDraw();
    }

    public void End()
    {
        Context.EndDraw();
        Context.Target = null;
        targetBitmap?.Dispose();
        targetBitmap = null;
    }

    ID2D1SolidColorBrush Brush(Color4 color)
    {
        brush.Color = new Color4(color.R, color.G, color.B, color.A * Opacity);
        return brush;
    }

    IDWriteTextFormat TextFormat(float size, FontWeight weight, TextAlignment align)
    {
        var key = (size, weight, align);
        if (!formats.TryGetValue(key, out var format))
        {
            format = dwrite.CreateTextFormat(FontFamily, null, weight, Vortice.DirectWrite.FontStyle.Normal, FontStretch.Normal, size, Locale);
            format.TextAlignment = align;
            format.ParagraphAlignment = ParagraphAlignment.Center;
            format.WordWrapping = WordWrapping.NoWrap;
            using (var sign = dwrite.CreateEllipsisTrimmingSign(format))
                format.SetTrimming(new Trimming { Granularity = TrimmingGranularity.Character }, sign);
            formats[key] = format;
        }
        return format;
    }

    /// <summary>Width of a single line of text.</summary>
    readonly Dictionary<(string, float, FontWeight), float> widths = new();

    public float Measure(string text, float size, FontWeight weight = FontWeight.Normal)
    {
        var key = (text, size, weight);
        if (widths.TryGetValue(key, out float w)) return w;
        if (widths.Count > 1024) widths.Clear();
        using var layout = dwrite.CreateTextLayout(text, TextFormat(size, weight, TextAlignment.Leading), 10000, 1000);
        return widths[key] = layout.Metrics.WidthIncludingTrailingWhitespace;
    }

    /// <summary>
    /// Set while the content is moving (a panel dropping down). Text then isn't snapped
    /// to whole pixels, so it glides with the glass instead of stepping a pixel at a
    /// time and looking stuck while the spring settles.
    /// </summary>
    public bool Moving { get; set; }

    /// <summary>
    /// Set while drawing on glass that's light behind (a bright window under clear glass):
    /// white text and glyph lines, and faint white fills (hover, tracks), turn near-black, like
    /// iOS picks its text for the content behind. Solid white fills (switch knobs) stay white.
    /// </summary>
    public bool DarkInk { get; set; }

    /// <summary>Dark text: near black, or whatever the look of the moment wants (the soft style's slate, see Shell.SoftUI).</summary>
    public static readonly Color4 PlainDarkText = new(0.07f, 0.07f, 0.09f, 1);
    public static Color4 DarkText { get; set; } = PlainDarkText;

    Color4 Adapt(Color4 c, bool fill) =>
        DarkInk && c.R > 0.9f && c.G > 0.9f && c.B > 0.9f && (!fill || c.A < 0.6f) ? new Color4(DarkText.R, DarkText.G, DarkText.B, c.A) : c;

    /// <summary>
    /// The user's own look for text in white ink (set while a part that follows it is drawn; null: white or
    /// dark as the backdrop wants). <see cref="TextLook.Edges"/>: see-through text, only its edges showing, as
    /// if pressed into the surface: its face in <see cref="TextLook.Face"/>, its upper edges in shadow
    /// (<see cref="TextLook.Dark"/>) and its lower ones lit (<see cref="TextLook.Light"/>).
    /// </summary>
    public sealed record TextLook(Color4 Face, bool Edges = false, Color4 Light = default, Color4 Dark = default);
    public TextLook? Look { get; set; }
    /// <summary>How opaque text in white ink is (the user's text opacity, while a part that follows it is drawn).</summary>
    public float TextOpacity { get; set; } = 1;

    static bool WhiteInk(Color4 c) => c.R > 0.9f && c.G > 0.9f && c.B > 0.9f;
    /// <summary>A color with its alpha multiplied by k.</summary>
    public static Color4 Faded(Color4 c, float k) => new(c.R, c.G, c.B, c.A * k);

    /// <summary>One line of text, vertically centered in the box, with a faint shadow for contrast on glass.</summary>
    public void Text(string text, float x, float y, float width, float height, float size, Color4 color,
        FontWeight weight = FontWeight.Normal, TextAlignment align = TextAlignment.Leading, bool shadow = true)
    {
        var format = TextFormat(size, weight, align);
        var options = Moving ? DrawTextOptions.NoSnap : DrawTextOptions.None;
        if (WhiteInk(color) && Look is { } look)
        {
            float a = color.A * TextOpacity;
            if (look.Edges)
            {
                float e = MathF.Max(0.8f, size / 18);
                Context.DrawText(text, format, new Rect(x - e, y - e, width, height), Brush(Faded(look.Dark, a)), options, MeasuringMode.Natural);
                Context.DrawText(text, format, new Rect(x + e, y + e, width, height), Brush(Faded(look.Light, a)), options, MeasuringMode.Natural);
            }
            else if (shadow && 0.3f * look.Face.R + 0.59f * look.Face.G + 0.11f * look.Face.B > 0.6f)   // light text: its faint shadow
            {
                float o = MathF.Max(1, size / 14);
                Context.DrawText(text, format, new Rect(x, y + o, width, height), Brush(new Color4(0, 0, 0, 0.3f * a)), options, MeasuringMode.Natural);
            }
            Context.DrawText(text, format, new Rect(x, y, width, height), Brush(Faded(look.Face, a)), options, MeasuringMode.Natural);
            return;
        }
        if (WhiteInk(color)) color = Faded(color, TextOpacity);
        var adapted = Adapt(color, fill: false);
        if (shadow && adapted == color)   // dark text needs no shadow
        {
            float o = MathF.Max(1, size / 14);
            Context.DrawText(text, format, new Rect(x, y + o, width, height), Brush(new Color4(0, 0, 0, 0.3f * color.A)), options, MeasuringMode.Natural);
        }
        Context.DrawText(text, format, new Rect(x, y, width, height), Brush(adapted), options, MeasuringMode.Natural);
    }

    public void FillRoundRect(float x, float y, float width, float height, float radius, Color4 color) =>
        Context.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(x, y, width, height), radius, radius), Brush(Adapt(color, fill: true)));

    public void StrokeRoundRect(float x, float y, float width, float height, float radius, Color4 color, float stroke) =>
        Context.DrawRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(x, y, width, height), radius, radius), Brush(Adapt(color, fill: false)), stroke, roundStroke);

    public void FillCircle(float cx, float cy, float radius, Color4 color) =>
        Context.FillEllipse(new Ellipse(new Vector2(cx, cy), radius, radius), Brush(Adapt(color, fill: true)));

    public void FillEllipse(float cx, float cy, float rx, float ry, Color4 color) =>
        Context.FillEllipse(new Ellipse(new Vector2(cx, cy), rx, ry), Brush(color));

    /// <summary>A rounded rectangle's shape, for clipping what's drawn to it (see <see cref="PushClip"/>).</summary>
    public ID2D1Geometry RoundedShape(float x, float y, float width, float height, float radius) =>
        factory.CreateRoundedRectangleGeometry(new RoundedRectangle(new System.Drawing.RectangleF(x, y, width, height), radius, radius));

    /// <summary>Draws only inside <paramref name="shape"/> until <see cref="PopClip"/>.</summary>
    /// <summary>A box with a shape cut out of it (to draw only round the shape, e.g. a shadow under something see-through).</summary>
    public ID2D1PathGeometry Outside(float x, float y, float width, float height, ID2D1Geometry shape)
    {
        using var box = factory.CreateRectangleGeometry(new RawRectF(x, y, x + width, y + height));
        var path = factory.CreatePathGeometry();
        using (var sink = path.Open())
        {
            box.CombineWithGeometry(shape, CombineMode.Exclude, sink);
            sink.Close();
        }
        return path;
    }

    public void PushClip(ID2D1Geometry shape) =>
        Context.PushLayer(new LayerParameters1 { ContentBounds = new RawRectF(float.MinValue, float.MinValue, float.MaxValue, float.MaxValue), GeometricMask = shape, MaskAntialiasMode = AntialiasMode.PerPrimitive, MaskTransform = Matrix3x2.Identity, Opacity = 1 }, null);

    public void PopClip() => Context.PopLayer();

    public void StrokeEllipse(float cx, float cy, float rx, float ry, Color4 color, float stroke) =>
        Context.DrawEllipse(new Ellipse(new Vector2(cx, cy), rx, ry), Brush(color), stroke);

    /// <summary>A filled polygon with an outline (cartoon style).</summary>
    public void FillPolygon(ReadOnlySpan<Vector2> points, Color4 fill, Color4 outline, float stroke)
    {
        using var geometry = factory.CreatePathGeometry();
        using (var sink = geometry.Open())
        {
            sink.BeginFigure(points[0], FigureBegin.Filled);
            for (int i = 1; i < points.Length; i++) sink.AddLine(points[i]);
            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }
        Context.FillGeometry(geometry, Brush(fill));
        Context.DrawGeometry(geometry, Brush(outline), stroke, roundStroke);
    }

    /// <summary>A transparent bitmap to draw into once and then reuse with <see cref="Image"/>.</summary>
    public ID2D1Bitmap1 CreateTargetBitmap(int width, int height) =>
        Context.CreateBitmap(new SizeI(Math.Max(1, width), Math.Max(1, height)), IntPtr.Zero, 0,
            new BitmapProperties1(new PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96, BitmapOptions.Target));

    /// <summary>Draws into a bitmap from <see cref="CreateTargetBitmap"/>. Only between frames (outside Begin/End).</summary>
    public void DrawInto(ID2D1Bitmap1 bitmap, Matrix3x2 transform, Action draw)
    {
        Context.Target = bitmap;
        Context.BeginDraw();
        Context.Clear(new Color4(0, 0, 0, 0));
        Context.Transform = transform;
        float opacity = Opacity;
        Opacity = 1;
        try { draw(); }
        finally
        {
            Opacity = opacity;
            Context.Transform = Matrix3x2.Identity;
            Context.EndDraw();
            Context.Target = null;
        }
    }

    public void Line(Vector2 a, Vector2 b, Color4 color, float stroke) =>
        Context.DrawLine(a, b, Brush(Adapt(color, fill: false)), stroke, roundStroke);

    /// <summary>A circular arc (angles in degrees, 0 = right, clockwise, y down).</summary>
    public void Arc(Vector2 center, float radius, float fromDeg, float toDeg, Color4 color, float stroke)
    {
        static Vector2 At(Vector2 c, float r, float deg) => c + r * new Vector2(MathF.Cos(deg * MathF.PI / 180), MathF.Sin(deg * MathF.PI / 180));
        using var geometry = factory.CreatePathGeometry();
        using (var sink = geometry.Open())
        {
            sink.BeginFigure(At(center, radius, fromDeg), FigureBegin.Hollow);
            sink.AddArc(new ArcSegment(At(center, radius, toDeg), new Size(radius, radius), 0,
                SweepDirection.Clockwise, MathF.Abs(toDeg - fromDeg) > 180 ? ArcSize.Large : ArcSize.Small));
            sink.EndFigure(FigureEnd.Open);
            sink.Close();
        }
        Context.DrawGeometry(geometry, Brush(Adapt(color, fill: false)), stroke, roundStroke);
    }

    public void FillPolygon(ReadOnlySpan<Vector2> points, Color4 color)
    {
        using var geometry = factory.CreatePathGeometry();
        using (var sink = geometry.Open())
        {
            sink.BeginFigure(points[0], FigureBegin.Filled);
            for (int i = 1; i < points.Length; i++) sink.AddLine(points[i]);
            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }
        Context.FillGeometry(geometry, Brush(Adapt(color, fill: true)));
    }

    /// <summary>An open line through the points, with round joins (curves drawn from many short segments).</summary>
    public void Polyline(ReadOnlySpan<Vector2> points, Color4 color, float stroke)
    {
        if (points.Length < 2) return;
        using var geometry = factory.CreatePathGeometry();
        using (var sink = geometry.Open())
        {
            sink.BeginFigure(points[0], FigureBegin.Hollow);
            for (int i = 1; i < points.Length; i++) sink.AddLine(points[i]);
            sink.EndFigure(FigureEnd.Open);
            sink.Close();
        }
        Context.DrawGeometry(geometry, Brush(Adapt(color, fill: false)), stroke, roundStroke);
    }

    /// <summary>Uploads BGRA premultiplied pixels as a bitmap the canvas can draw.</summary>
    public unsafe ID2D1Bitmap1 CreateBitmap(Pixels pixels)
    {
        fixed (byte* p = pixels.Data)
            return Context.CreateBitmap(new SizeI(pixels.Width, pixels.Height), (IntPtr)p, (uint)pixels.Stride,
                new BitmapProperties1(new PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied)));
    }

    public void Image(ID2D1Bitmap1 bitmap, float x, float y, float width, float height, float opacity = 1) =>
        Context.DrawBitmap(bitmap, new RawRectF(x, y, x + width, y + height), opacity * Opacity, InterpolationMode.HighQualityCubic, null, null);

    /// <summary>Part of a ready-made picture, pixel for pixel, its own corner at (<paramref name="x"/>, <paramref name="y"/>) (between pixels it is smoothed).</summary>
    public void Blit(ID2D1Bitmap1 bitmap, RawRectF part, float x, float y, float opacity = 1)
    {
        if (part.Right - part.Left < 0.5f || part.Bottom - part.Top < 0.5f || opacity * Opacity < 0.004f) return;
        Context.DrawBitmap(bitmap, new RawRectF(x + part.Left, y + part.Top, x + part.Right, y + part.Bottom), opacity * Opacity, InterpolationMode.Linear, part, null);
    }

    public void FillRect(float x, float y, float width, float height, Color4 color) =>
        Context.FillRectangle(new RawRectF(x, y, x + width, y + height), Brush(Adapt(color, fill: true)));

    /// <summary>
    /// A copy of <paramref name="source"/> at <paramref name="width"/> x <paramref name="height"/> pixels, made once with the
    /// high-quality filter: drawing that copy about its own size, turned, each frame is cheap, where scaling a 256-pixel
    /// icon down with the high-quality filter every frame is not. Between frames only (see <see cref="DrawInto"/>).
    /// </summary>
    public ID2D1Bitmap1 SmallCopy(ID2D1Bitmap1 source, int width, int height)
    {
        var copy = CreateTargetBitmap(width, height);
        DrawInto(copy, Matrix3x2.Identity, () => Image(source, 0, 0, width, height));
        return copy;
    }

    // ----- shading, for things that should look solid (3D icons, the animals on the ice) -----

    static Color4 Mix(Color4 a, Color4 b, float t) => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, a.A + (b.A - a.A) * t);
    public static Color4 Lighter(Color4 c, float t) => Mix(c, new Color4(1, 1, 1, c.A), t);
    public static Color4 Darker(Color4 c, float t) => Mix(c, new Color4(0, 0, 0, c.A), t);
    Color4 Faded(Color4 c) => new(c.R, c.G, c.B, c.A * Opacity);

    readonly Dictionary<(Color4, float), ID2D1RadialGradientBrush> balls = new();

    /// <summary>
    /// An ellipse shaded like a lit ball: brightest up and to the left where the light hits,
    /// its own color across the middle, darker round the far edge.
    /// </summary>
    public void FillBall(float cx, float cy, float rx, float ry, Color4 color, float light = 0.45f)
    {
        var key = (color, light);
        if (!balls.TryGetValue(key, out var ball))
        {
            using var stops = Context.CreateGradientStopCollection(
            [
                new GradientStop(0, Lighter(color, light)),
                new GradientStop(0.5f, color),
                new GradientStop(1, Darker(color, 0.3f)),
            ]);
            ball = Context.CreateRadialGradientBrush(new RadialGradientBrushProperties(Vector2.Zero, Vector2.Zero, 1, 1), stops);
            balls[key] = ball;
        }
        ball.Center = new Vector2(cx, cy);
        ball.GradientOriginOffset = new Vector2(-rx * 0.4f, -ry * 0.5f);
        ball.RadiusX = rx * 1.15f;
        ball.RadiusY = ry * 1.15f;
        ball.Opacity = Opacity;
        Context.FillEllipse(new Ellipse(new Vector2(cx, cy), rx, ry), ball);
    }

    /// <summary>A closed shape to keep and draw many times, moved by the transform of the moment (building it is the costly part).</summary>
    public ID2D1PathGeometry Shape(ReadOnlySpan<Vector2> points)
    {
        var geometry = factory.CreatePathGeometry();
        using (var sink = geometry.Open())
        {
            sink.BeginFigure(points[0], FigureBegin.Filled);
            for (int i = 1; i < points.Length; i++) sink.AddLine(points[i]);
            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }
        return geometry;
    }

    /// <summary>Fills a kept shape (see <see cref="Shape"/>).</summary>
    public void Fill(ID2D1Geometry geometry, Color4 color) => Context.FillGeometry(geometry, Brush(color));

    /// <summary>A rounded rectangle shaded from <paramref name="top"/> to <paramref name="bottom"/> (light from above).</summary>
    public void FillRoundRectShaded(float x, float y, float width, float height, float radius, Color4 top, Color4 bottom)
    {
        using var stops = Context.CreateGradientStopCollection([new GradientStop(0, Faded(top)), new GradientStop(1, Faded(bottom))]);
        using var fill = Context.CreateLinearGradientBrush(new LinearGradientBrushProperties(new Vector2(x, y), new Vector2(x, y + height)), stops);
        Context.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(x, y, width, height), radius, radius), fill);
    }

    /// <summary>A soft glow of <paramref name="color"/> fading out to the edge (a glossy sheen, a light).</summary>
    public void Glow(float cx, float cy, float rx, float ry, Color4 color)
    {
        using var stops = Context.CreateGradientStopCollection([new GradientStop(0, Faded(color)), new GradientStop(1, new Color4(color.R, color.G, color.B, 0))]);
        using var radial = Context.CreateRadialGradientBrush(new RadialGradientBrushProperties(new Vector2(cx, cy), Vector2.Zero, rx, ry), stops);
        Context.FillEllipse(new Ellipse(new Vector2(cx, cy), rx, ry), radial);
    }

    /// <summary>A soft round shadow, e.g. under a Dock icon.</summary>
    ID2D1RadialGradientBrush? softShadow;

    /// <summary>
    /// A soft round shadow fading out from its middle. One brush kept and moved for every shadow: the animals draw theirs
    /// every frame the screen shows, and making a gradient and a brush each time was work for nothing.
    /// </summary>
    public void SoftShadow(float cx, float cy, float rx, float ry, float opacity)
    {
        if (softShadow is null)
        {
            using var stops = Context.CreateGradientStopCollection(
            [
                new GradientStop(0, new Color4(0, 0, 0, 1)),
                new GradientStop(1, new Color4(0, 0, 0, 0)),
            ]);
            softShadow = Context.CreateRadialGradientBrush(new RadialGradientBrushProperties(Vector2.Zero, Vector2.Zero, 1, 1), stops);
        }
        softShadow.Center = new Vector2(cx, cy);
        softShadow.RadiusX = rx;
        softShadow.RadiusY = ry;
        softShadow.Opacity = opacity * Opacity;
        Context.FillEllipse(new Ellipse(new Vector2(cx, cy), rx, ry), softShadow);
    }

    public void Dispose()
    {
        foreach (var f in formats.Values) f.Dispose();
        foreach (var b in balls.Values) b.Dispose();
        roundStroke.Dispose();
        softShadow?.Dispose();
        brush.Dispose();
        dwrite.Dispose();
        Context.Dispose();
        device.Dispose();
        factory.Dispose();
    }
}
