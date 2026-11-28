namespace GlassDock.Core;

/// <summary>Plain text log in %APPDATA%\GlassDock\glassdock.log (kept small).</summary>
public static class Log
{
    static readonly object gate = new();
    public static string Dir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GlassDock");
    static string FilePath => Path.Combine(Dir, "glassdock.log");

    public static void Write(string message)
    {
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(Dir);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 512 * 1024)
                    File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
        }
        catch (Exception) { /* logging must never break the shell */ }
    }
}
