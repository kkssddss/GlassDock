using GlassDock.Graphics;

namespace GlassDock.Shell;

/// <summary>
/// Pictures built into this copy of the program from the Textures folder (a photo for the ice, one
/// for the aquarium): the folder is not part of the public source, so a copy built without them
/// draws those things by code instead. Each is read once.
/// </summary>
public static class BuiltInPictures
{
    static readonly Dictionary<string, Pixels?> loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The picture at <paramref name="path"/> (e.g. "Textures/ice.png"), or null when it wasn't built in.</summary>
    public static Pixels? Get(string path)
    {
        lock (loaded)
        {
            if (loaded.TryGetValue(path, out var known)) return known;
            return loaded[path] = Load(path);
        }
    }

    /// <summary>The built-in pictures whose path starts with <paramref name="prefix"/> (e.g. "Dave/fish/"), in order.</summary>
    public static IEnumerable<string> Names(string prefix) =>
        typeof(BuiltInPictures).Assembly.GetManifestResourceNames().Select(n => n.Replace('\\', '/'))
            .Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase);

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
