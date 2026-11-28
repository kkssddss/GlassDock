using System.Text;
using GlassDock.Apps;
using GlassDock.Native;

namespace GlassDock.Diagnostics;

/// <summary>
/// Writes what the right-click menus would offer, without showing anything:
/// each taskbar app (file, windows) and the file behind each Start menu entry.
/// </summary>
public static class MenuTest
{
    public static int Run(string outFile)
    {
        var sb = new StringBuilder();
        sb.AppendLine("== taskbar apps ==");
        foreach (var app in TaskbarApps.Read())
        {
            sb.AppendLine($"{app.Name} | pinned {app.Pinned} | file {AppLauncher.FileOf(app.Path) ?? "-"} | shortcut {app.Shortcut ?? "-"}");
            foreach (var w in app.Windows) sb.AppendLine("    window: " + Win32.WindowText(w));
        }
        sb.AppendLine();
        sb.AppendLine("== start menu entries ==");
        var apps = Core.Sta.Run(() =>
        {
            var list = AppCatalog.Read();
            return list.Select(a => (a, file: AppCatalog.TargetFile(a))).ToList();
        }).Result;
        sb.AppendLine($"{apps.Count} entries, {apps.Count(x => x.file is not null)} with a file");
        foreach (var (a, file) in apps) sb.AppendLine($"{a.Name} | {a.ParsingName} | {file ?? "-"}");
        File.WriteAllText(outFile, sb.ToString());
        return 0;
    }
}
