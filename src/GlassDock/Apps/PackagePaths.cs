using System.Runtime.InteropServices;
using System.Text;

namespace GlassDock.Apps;

/// <summary>
/// A Store app lives in a folder named for its version (…\WindowsApps\Contoso.App_1.2.3.0_x64__8wekyb3d8bbwe\…);
/// an update installs it in a new folder and removes the old one. A path saved earlier (a program kept in
/// the Dock) then names a folder that is gone: the kept icon was a blank tile and could not start
/// the program (log: "the shell has no item for it (0x80070002)"). This finds the same file in the version
/// installed now, by the package's family (its name and publisher, which an update keeps).
/// </summary>
public static class PackagePaths
{
    // stale path -> the file in the installed version (null: none), and when that was looked up
    static readonly Dictionary<string, (string? current, DateTime at)> seen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The path itself when it exists or is not in a package; else the same file in the version installed now, if any.</summary>
    public static string Current(string path)
    {
        const string apps = @"\WindowsApps\";
        int at = path.IndexOf(apps, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return path;
        int start = at + apps.Length, end = path.IndexOf('\\', start);
        if (end < 0 || Exists(path)) return path;

        lock (seen)
            if (seen.TryGetValue(path, out var known)
                && (known.current is { } c ? Exists(c) : DateTime.UtcNow - known.at < TimeSpan.FromSeconds(30)))
                return known.current ?? path;

        // The folder is Name_Version_Architecture_ResourceId_PublisherId; the family is Name_PublisherId.
        var parts = path[start..end].Split('_');
        string? found = null;
        if (parts.Length == 5)
        {
            string rest = path[end..];
            found = InstallFolders(parts[0] + "_" + parts[4]).Select(f => f + rest).FirstOrDefault(Exists);
        }
        lock (seen) seen[path] = (found, DateTime.UtcNow);
        return found ?? path;
    }

    static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>Where each installed package of the family is (usually one), for this user.</summary>
    static List<string> InstallFolders(string family)
    {
        var folders = new List<string>();
        try
        {
            uint count = 0, length = 0;
            if (GetPackagesByPackageFamily(family, ref count, null, ref length, null) != ERROR_INSUFFICIENT_BUFFER || count == 0) return folders;
            var names = new nint[count];
            var buffer = new char[length];
            if (GetPackagesByPackageFamily(family, ref count, names, ref length, buffer) != 0) return folders;
            foreach (string fullName in new string(buffer, 0, (int)length).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                uint size = 0;
                if (GetPackagePathByFullName(fullName, ref size, null) != ERROR_INSUFFICIENT_BUFFER) continue;
                var sb = new StringBuilder((int)size);
                if (GetPackagePathByFullName(fullName, ref size, sb) == 0) folders.Add(sb.ToString());
            }
        }
        catch (Exception) { /* no package API: nothing found */ }
        return folders;
    }

    const int ERROR_INSUFFICIENT_BUFFER = 122;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetPackagesByPackageFamily(string family, ref uint count, [Out] nint[]? fullNames, ref uint bufferLength, [Out] char[]? buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetPackagePathByFullName(string fullName, ref uint length, StringBuilder? path);
}
