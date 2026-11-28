using System.Numerics;
using GlassDock.Graphics;
using Vortice.Direct2D1;

namespace GlassDock.Shell;

/// <summary>
/// Picture frames for one of the animals on the ice, built into the program from
/// Sprites/&lt;kind&gt;/&lt;animation&gt;_&lt;n&gt;.png when that folder is there ("stand", "move", "hit1", ...).
/// The folder is not part of the public source: pictures brought in from elsewhere stay with the
/// copy they were built into, and without them the animals are drawn by code instead.
///
/// Each frame is placed by its feet: the bottom of what's drawn, at the middle of its lowest rows,
/// so frames of different sizes (an arm swung overhead, a splash) don't make the animal jump about.
/// The pictures face left.
/// </summary>
public sealed class SpriteSet
{
    public sealed class Frame(Pixels pixels, Vector2 feet)
    {
        public Pixels Pixels { get; } = pixels;
        /// <summary>Where its feet are, in the picture's pixels.</summary>
        public Vector2 Feet { get; } = feet;
        public int Width => Pixels.Width;
        public int Height => Pixels.Height;
        /// <summary>Where something is drawn, in the picture's pixels.</summary>
        public Box Body { get; } = BodyOf(pixels);
        internal ID2D1Bitmap1? Bitmap;
    }

    static Box BodyOf(Pixels p)
    {
        int x0 = p.Width, y0 = p.Height, x1 = -1, y1 = -1;
        for (int y = 0; y < p.Height; y++)
            for (int x = 0; x < p.Width; x++)
                if (p.Data[(y * p.Width + x) * 4 + 3] > 40) { x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y); }
        return x1 < 0 ? new Box(0, 0, p.Width, p.Height) : new Box(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    readonly Dictionary<string, List<Frame>> animations = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, SpriteSet?> loaded = new();

    /// <summary>The frames for <paramref name="kind"/>, or null when none were built in (or they lack a standing and a hit picture).</summary>
    public static SpriteSet? For(string kind)
    {
        lock (loaded)
        {
            if (!loaded.TryGetValue(kind, out var set)) loaded[kind] = set = Load(kind);
            return set;
        }
    }

    static SpriteSet? Load(string kind)
    {
        var assembly = typeof(SpriteSet).Assembly;
        string prefix = $"Sprites/{kind}/";
        var set = new SpriteSet();
        var indexed = new Dictionary<string, List<(int index, Frame frame)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in assembly.GetManifestResourceNames())
        {
            string path = name.Replace('\\', '/');
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
            string file = Path.GetFileNameWithoutExtension(path[prefix.Length..]);   // e.g. "move_3"
            int cut = file.LastIndexOf('_');
            if (cut < 0 || !int.TryParse(file[(cut + 1)..], out int index)) continue;
            try
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                var pixels = ImageFile.LoadFromBytes(bytes);
                string animation = file[..cut];
                if (!indexed.TryGetValue(animation, out var list)) indexed[animation] = list = [];
                list.Add((index, new Frame(pixels, FeetOf(pixels))));
            }
            catch (Exception e) { Core.Log.Write($"sprite {path}: {e.Message}"); }
        }
        foreach (var (animation, list) in indexed) set.animations[animation] = [.. list.OrderBy(f => f.index).Select(f => f.frame)];
        if (set.animations.Count > 0) Core.Log.Write($"sprites for {kind}: " + string.Join(", ", set.animations.Select(a => $"{a.Key} {a.Value.Count}")));
        return set.animations.ContainsKey("stand") && set.animations.ContainsKey("hit1") ? set : null;
    }

    /// <summary>The lowest row with anything drawn, at the middle of what's drawn in the rows just above it.</summary>
    static Vector2 FeetOf(Pixels p)
    {
        bool Drawn(int x, int y) => p.Data[(y * p.Width + x) * 4 + 3] > 40;
        int bottom = -1;
        for (int y = p.Height - 1; y >= 0 && bottom < 0; y--)
            for (int x = 0; x < p.Width; x++)
                if (Drawn(x, y)) { bottom = y; break; }
        if (bottom < 0) return new Vector2(p.Width / 2f, p.Height);
        int top = Math.Max(0, bottom - Math.Max(3, p.Height / 5));
        double sum = 0;
        int count = 0;
        for (int y = top; y <= bottom; y++)
            for (int x = 0; x < p.Width; x++)
                if (Drawn(x, y)) { sum += x; count++; }
        return new Vector2((float)(sum / count) + 0.5f, bottom + 1);
    }

    /// <summary>An animation's frames ("stand" when it has no such animation).</summary>
    public IReadOnlyList<Frame> this[string animation] => animations.TryGetValue(animation, out var list) ? list : animations["stand"];

    /// <summary>The frame as a picture the canvas can draw (made once).</summary>
    public static ID2D1Bitmap1 Bitmap(Canvas c, Frame frame) => frame.Bitmap ??= c.CreateBitmap(frame.Pixels);

}
