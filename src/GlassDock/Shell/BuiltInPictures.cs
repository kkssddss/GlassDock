using GlassDock.Graphics;

namespace GlassDock.Shell;

/// <summary>
/// Pictures built into this copy of the program (the ground under the animals, from the Sprites
/// folder): the folder is not part of the public source, so a copy built without them draws
/// those things by code instead. Each is read once.
/// </summary>
public static class BuiltInPictures
{
    static readonly Dictionary<string, Pixels?> loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The picture at <paramref name="path"/> (e.g. "Sprites/ground/left.png"), or null when it wasn't built in.</summary>
    public static Pixels? Get(string path)
    {
        lock (loaded)
        {
            if (loaded.TryGetValue(path, out var known)) return known;
            return loaded[path] = Load(path);
        }
    }

    static Pixels? Load(string path)
    {
        var assembly = typeof(BuiltInPictures).Assembly;
        string? name = assembly.GetManifestResourceNames().FirstOrDefault(n => n.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase));
        if (name is null) return null;
        try
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return ImageFile.LoadFromBytes(bytes);
        }
        catch (Exception e)
        {
            Core.Log.Write($"picture {path}: {e.Message}");
            return null;
        }
    }
}
