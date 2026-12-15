using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace GlassDock.Core;

/// <summary>
/// Everything the user can set, stored as %APPDATA%\GlassDock\config.json and edited in the Settings window.
/// The defaults are the author's own settings as of 2026-12-07 (looks and behaviour only: not their apps,
/// paths, dragged positions, display colour calibration or administrator mode).
/// </summary>
public sealed class AppConfig
{
    public const int CurrentVersion = 13;
    public int Version { get; set; }

    /// <summary>Hide the Windows taskbar while GlassDock runs (it comes back on exit, even after a crash).</summary>
    public bool HideTaskbar { get; set; } = true;

    /// <summary>Run with administrator rights through a scheduled task, to control apps that run as administrator (see AdminMode).</summary>
    public bool RunAsAdmin { get; set; }

    /// <summary>
    /// Learn the tray icons the way the taskbar does (see Apps.TrayHost), so the tray's clicks
    /// and right-clicks are the programs' own. Off: they are GlassDock's best guesses.
    /// </summary>
    public bool TrayHost { get; set; } = true;

    /// <summary>The UI's language: "auto" (the Windows display language), "zh" or "en". Other languages than English need their pack built in.</summary>
    public string Language { get; set; } = "auto";

    public AppearanceSettings Appearance { get; set; } = new();
    public DockSettings Dock { get; set; } = new();
    public DesktopSettings Desktop { get; set; } = new();
    public WeatherSettings Weather { get; set; } = new();

    /// <summary>World clock rows; "Local" is this PC's own time zone.</summary>
    public List<WorldClockCity> WorldClocks { get; set; } = [];


    /// <summary>Extra Dock icons after the taskbar apps; an item with actions runs them in order when clicked.</summary>
    public List<DockExtra> DockExtras { get; set; } = [];

    /// <summary>A Dock extra name not used yet ("Notepad", "Notepad 2", …); names identify extras.</summary>
    public string UniqueExtraName(string name)
    {
        string unique = name;
        for (int n = 2; DockExtras.Any(e => e.Name.Equals(unique, StringComparison.OrdinalIgnoreCase)); n++) unique = $"{name} {n}";
        return unique;
    }

    public DisplayColor Color { get; set; } = new();
    public DisplayLook Look { get; set; } = new();
}

/// <summary>
/// The Mac's display options besides brightness, both off by default (the screen's colours
/// left alone). Both run on Windows Night light (see SystemInfo.NightLight).
/// </summary>
public sealed class DisplayLook
{
    public bool TrueTone { get; set; }
    public bool NightShift { get; set; }
    /// <summary>True Tone's white in Kelvin (6500 = neutral). A desktop has no light sensor, so it's fixed.</summary>
    public int TrueToneKelvin { get; set; } = 5700;
    public int NightShiftKelvin { get; set; } = 4000;
}

public sealed class AppearanceSettings
{
    /// <summary>Overall size of the top bar, Dock and panels (1 = 100%).</summary>
    public float Scale { get; set; } = 0.9758852f;
    /// <summary>0 = frosted, 1 = crystal clear.</summary>
    public float Clarity { get; set; }
    /// <summary>Strength of the rim reflections and sheen (1 = subtle, 2 = very shiny).</summary>
    public float Reflection { get; set; }
    public bool Clock24h { get; set; } = true;
    public bool ShowStats { get; set; } = true;
    /// <summary>How dark the top bar's glass is (0 = clear, 1 = dark), so it doesn't glare on bright wallpapers.</summary>
    public float BarTint { get; set; }
    /// <summary>The Dynamic Island (right-click it to turn it off).</summary>
    public bool Island { get; set; } = true;
    /// <summary>Keep the Dynamic Island visible (a small glass ball) even when nothing is going on.</summary>
    public bool IslandAlways { get; set; }
    /// <summary>Where the island was dragged to, relative to its home at the top center (pixels at 100%).</summary>
    public float IslandX { get; set; }
    /// <summary>The status block (CPU / GPU, time, Control Center): "dock" (in the Dock, beside the tray) or "free" (on its own, dragged anywhere).</summary>
    public string StatusPlace { get; set; } = "dock";

    /// <summary>The time in the Dock: "digital" (numbers only) or "ring" (the numbers in a ring, like a watch).</summary>
    public string ClockFace { get; set; } = "digital";
    /// <summary>Where the status block was dragged to, from its home at the top right (pixels at 100%).</summary>
    public float StatusX { get; set; }
    public float StatusY { get; set; }
    public float IslandY { get; set; }
}

public sealed class DockSettings
{
    public float IconSize { get; set; } = 27.977615f;
    /// <summary>Size of the icon under the pointer (1 = no magnification, 1.6 = like macOS).</summary>
    public float Magnify { get; set; } = 1.3736461f;
    /// <summary>How many icon widths around the pointer grow too.</summary>
    public float MagnifyRange { get; set; } = 1;
    public float Gap { get; set; } = 34.31432f;
    public float BottomMargin { get; set; } = 74.38879f;
    /// <summary>How far the Dock's middle is from the screen's middle, sideways (pixels at 100%; dragging the Dock sets it).</summary>
    public float OffsetX { get; set; }
    /// <summary>
    /// Hidden until wanted: no room kept at the bottom of the screen; once the pointer has left the Dock it falls
    /// off the screen, and the pointer touching the bottom edge under it brings it back.
    /// </summary>
    public bool AutoHide { get; set; }
    /// <summary>The Dock's width at least (pixels at 100%; 0 = just round its icons, which is also the least it can be).</summary>
    public float Width { get; set; } = 556.835f;
    /// <summary>The Dock's height at least (pixels at 100%; 0 = just round its icons, which is also the least it can be).</summary>
    public float Height { get; set; } = 10.134762f;
    /// <summary>In a Dock taller than its icons need: how far up they sit (with the line under them), pixels at 100%.</summary>
    public float IconRise { get; set; } = 23.569021f;
    /// <summary>The soft style's tone: "blue" (a pale blue-white), "light" (a light grey) or "dark" (easier on the eyes over a dark wallpaper).</summary>
    public string SoftTone { get; set; } = "blue";
    /// <summary>The soft style's depth: how strongly things rise out of the surface (1 = as designed, 0 = flat).</summary>
    public float SoftDepth { get; set; } = 0.99677217f;
    /// <summary>The soft style: how white its surface is (0 a mid grey, 1 nearly white; in the dark tone, nearly black to slate).</summary>
    public float SoftLight { get; set; } = 0.7950578f;
    /// <summary>The soft style: how much of the desktop shows through its surfaces, frosted (0 solid, up to 0.8).</summary>
    public float SoftClear { get; set; } = 0.08463266f;
    /// <summary>The soft style: how round its corners are (0 nearly square, 1 round).</summary>
    public float SoftRound { get; set; } = 0.36165506f;
    /// <summary>The soft style: the apps (and the folders, the launchers) in one long bar each, instead of a button each.</summary>
    public bool SoftBar { get; set; } = true;
    /// <summary>
    /// The color of the Dock's text (the time, the figures, the names): "auto" (white or dark, whichever reads
    /// on what's behind), "clear" (see-through: only its edges show, as if pressed into the surface), "custom"
    /// (<see cref="TextHue"/> and <see cref="TextShade"/>), or a color as "#RRGGBB".
    /// </summary>
    public string TextColor { get; set; } = "auto";
    /// <summary>The custom text color: its hue (0 to 360) and how dark or light it is (0 dark, 0.5 full, 1 light).</summary>
    public float TextHue { get; set; } = 139.59537f;
    public float TextShade { get; set; } = 0.5f;
    /// <summary>How opaque the Dock's text is (0.2 to 1).</summary>
    public float TextOpacity { get; set; } = 1;
    public bool Labels { get; set; } = true;
    public bool SystemIcons { get; set; } = true;
    /// <summary>Taskbar-pinned apps (exe paths) removed from the Dock; they still show while running.</summary>
    public List<string> Hidden { get; set; } = [];
    /// <summary>"none" (just the icons), "glass" (a clear glass slab), "line" (only a line under the icons), "ice" (snow under the icons), "soft" (Neumorphism); each look is fixed, the animals are a switch of their own.</summary>
    public string Style { get; set; } = "none";
    /// <summary>The animals on the Dock (on the ice, the line, or the slab's top edge): "all", "king", "penguin", "yeti", "bigyeti" or "none".</summary>
    public string Critter { get; set; } = "penguin";
    /// <summary>What the animals do: "mix" (walk, slip, slide, now and then dance), "walk", "roll" (curl up and slide about) or "dance".</summary>
    public string CritterAction { get; set; } = "walk";
    /// <summary>How big the animals are, in percent (100: the pictures one screen pixel per picture pixel at 100% scale).</summary>
    public float CritterSize { get; set; } = 84.08157f;
    /// <summary>A picture of the user's own for the All apps icon (a full path), or null for the drawn one.</summary>
    public string? AllAppsIcon { get; set; }
    /// <summary>Older settings' switches for the glass slab and the line, read once to pick the style (version 9); each style's look is fixed now.</summary>
    public bool Background { get; set; } = true;
    public bool Shelf { get; set; }
    /// <summary>How far below the icons that line sits (pixels at 100%); the animals walk on it, clear of the icons.</summary>
    public float ShelfGap { get; set; } = 10.119223f;
    /// <summary>A line in the Dock and, right of it, the tray: one icon that opens the notification-area programs and the user's dropped items.</summary>
    public bool TrayLine { get; set; } = true;
    /// <summary>Tray programs (exe paths) the user took out of the tray.</summary>
    public List<string> TrayHidden { get; set; } = [];
    /// <summary>The order the tray's icons were dragged into (their paths; ones not in it come after, as they come).</summary>
    public List<string> TrayOrder { get; set; } = [];
    /// <summary>The order the user dragged the Dock's icons into (slot keys); icons not in it go last.</summary>
    public List<string> Order { get; set; } = [];
    /// <summary>Files, folders and programs dropped on the Dock; they go in the tray.</summary>
    public List<string> RightItems { get; set; } = [];
    /// <summary>Icons bounce when an app starts.</summary>
    public bool Bounce { get; set; } = true;
    /// <summary>The section at the Dock's right end with the one-click launchers (and a + to make one).</summary>
    public bool LaunchSection { get; set; }
    /// <summary>One-click launchers: each opens several apps at once.</summary>
    public List<LaunchGroup> Launchers { get; set; } = [];
}

/// <summary>One icon that opens several apps at once (those already running are left alone).</summary>
public sealed class LaunchGroup
{
    public string Name { get; set; } = "";
    /// <summary>Programs, shortcuts or files to open, in order.</summary>
    public List<string> Apps { get; set; } = [];
    /// <summary>The user's own icon (a picture, an .ico or a program's icon); none = the apps' own icons.</summary>
    public string? Icon { get; set; }
}

/// <summary>
/// The desktop kept clean, like Fences: the desktop's files grouped into a few folders
/// (Windows' own icons hidden), as coloured tabs on an edge of the screen (or a section of
/// the Dock). Resting the pointer on a tab slides its folder out; resting on a folder in it
/// slides the next one out beside it, a few at most. The user's own folders hold what they
/// put in them, which the sorting by type never moves.
/// </summary>
public sealed class DesktopSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>"edge" (tabs on an edge of the screen, see <see cref="Edge"/>) or "dock" (a section of the Dock, the trees grow up from it).</summary>
    public string Place { get; set; } = "edge";
    /// <summary>Which edge the tabs are on: "left", "right", "top" or "bottom".</summary>
    public string Edge { get; set; } = "left";
    /// <summary>Where along that edge the tabs' middle is, 0 (top or left end) to 1; they're dragged there by their handle.</summary>
    public float Along { get; set; } = 0.5f;
    /// <summary>The tabs show at rest (true), or everything is tucked away into a thin pill until the pointer reaches it.</summary>
    public bool ShowTabs { get; set; } = true;
    /// <summary>Hide Windows' own desktop icons while GlassDock runs (they come back when it quits).</summary>
    public bool HideIcons { get; set; } = true;
    /// <summary>Seconds the pointer rests on a folder before it opens and stays open.</summary>
    public float HoverSeconds { get; set; } = 0.2f;
    /// <summary>Folders open at once, one inside the other (2 to 6); going deeper folds the outermost one away.</summary>
    public int Levels { get; set; } = 3;
    /// <summary>The folders, in order. A file goes in the first one listing its extension; "folder" takes folders, "*" the rest.</summary>
    public List<DesktopGroup> Groups { get; set; } = DesktopGroup.Defaults();
    /// <summary>The user's own folders (the + under the tabs), after the sorted ones: what's put in them stays there.</summary>
    public List<CustomFolder> Custom { get; set; } = [];
}

public sealed class DesktopGroup
{
    public string Name { get; set; } = "";
    public List<string> Extensions { get; set; } = [];

    public static List<DesktopGroup> Defaults() =>
    [
        new() { Name = Shell.Strings.GroupApps, Extensions = [".lnk", ".url", ".exe", ".appref-ms", ".bat", ".cmd", ".msc"] },
        new() { Name = Shell.Strings.GroupFolders, Extensions = ["folder"] },
        new() { Name = Shell.Strings.GroupDocuments, Extensions = [".pdf", ".doc", ".docx", ".xls", ".xlsx", ".csv", ".ppt", ".pptx", ".txt", ".md", ".rtf", ".odt", ".ods", ".json", ".xml", ".log"] },
        new() { Name = Shell.Strings.GroupPictures, Extensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".heic", ".svg", ".ico", ".tif", ".tiff", ".psd"] },
        new() { Name = Shell.Strings.GroupMedia, Extensions = [".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm", ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg"] },
        new() { Name = Shell.Strings.GroupArchives, Extensions = [".zip", ".rar", ".7z", ".tar", ".gz", ".iso"] },
        new() { Name = Shell.Strings.GroupOther, Extensions = ["*"] },
    ];
}

/// <summary>A folder of the user's own: the files and folders they put in it (by path; nothing is moved on disk), in the order they came.</summary>
public sealed class CustomFolder
{
    public string Name { get; set; } = "";
    /// <summary>Its tab's colour, one of the tabs' own (see Shell.Parts.EdgeFolders.Colors).</summary>
    public int Color { get; set; }
    public List<string> Paths { get; set; } = [];
}

public sealed class WeatherSettings
{
    /// <summary>Use this PC's location (Windows location, or the network as a fallback) as the first city.</summary>
    public bool Auto { get; set; } = true;
    /// <summary>"F" or "C".</summary>
    public string Unit { get; set; } = "F";
    public List<Place> Cities { get; set; } = [];
    public int Selected { get; set; }
}

public sealed record Place(string Name, double Latitude, double Longitude);

public sealed record WorldClockCity(string NameZh, string NameEn, string Zone)
{
    public const string LocalZone = "Local";
}

public sealed class DockExtra
{
    public string Name { get; set; } = "";
    public string? Path { get; set; }
    public string? Args { get; set; }
    public string? Icon { get; set; }
    /// <summary>Process names (without .exe, separated by |) that count as this item running.</summary>
    public string? Process { get; set; }
    /// <summary>Old step-by-step chains (launch, wait, click…): only read once, to turn them into a LaunchGroup.</summary>
    public List<LegacyStep>? Actions { get; set; }
}

/// <summary>What's kept of an old chain step: the programs it launched.</summary>
public sealed class LegacyStep
{
    public string Do { get; set; } = "";
    public string? Path { get; set; }
}

/// <summary>Display color, NVIDIA Control Panel style. Index 0 = all channels, 1..3 = red, green, blue.</summary>
public sealed class DisplayColor
{
    public float[] Brightness { get; set; } = [50, 50, 50, 50];   // percent, 50 = unchanged
    public float[] Contrast { get; set; } = [50, 50, 50, 50];     // percent, 50 = unchanged
    public float[] Gamma { get; set; } = [1, 1, 1, 1];            // 0.3 .. 2.8, 1 = unchanged
    public float Vibrance { get; set; } = 50;                     // percent, 50 = driver default
    public float Hue { get; set; }                                // degrees

    [JsonIgnore]
    public bool IsDefault =>
        Brightness.All(v => v == 50) && Contrast.All(v => v == 50) && Gamma.All(v => v == 1) && Vibrance == 50 && Hue == 0;

    public void Reset()
    {
        Array.Fill(Brightness, 50f);
        Array.Fill(Contrast, 50f);
        Array.Fill(Gamma, 1f);
        Vibrance = 50;
        Hue = 0;
    }
}

public sealed class ConfigStore
{
    public static string Dir => Log.Dir;
    public static string FilePath => System.IO.Path.Combine(Dir, "config.json");
    /// <summary>There are settings already: not this user's first start.</summary>
    public static bool Exists => File.Exists(FilePath);
    public AppConfig Config { get; private set; } = new();
    /// <summary>There was no settings file yet: GlassDock's first start for this user.</summary>
    public bool FirstRun { get; private set; }
    /// <summary>Bumped on every save; the host watches it to apply changes.</summary>
    public int Revision { get; private set; }
    DateTime lastWrite;

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // keep non-English text readable in the file
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public void Load()
    {
        if (File.Exists(FilePath))
        {
            Config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath), Json) ?? Fresh();
            lastWrite = File.GetLastWriteTimeUtc(FilePath);
        }
        else
        {
            Config = Fresh();
            FirstRun = true;
            MigrateFromV0();
        }
        Upgrade();
        Revision++;
        Save();
    }

    /// <summary>
    /// A first start's settings: the defaults, already at the current version, so <see cref="Upgrade"/>
    /// leaves them alone (its steps are for older files: run on the defaults, they turned the animals and
    /// the island back off).
    /// </summary>
    static AppConfig Fresh() => new() { Version = AppConfig.CurrentVersion, WorldClocks = Shell.Strings.DefaultWorldClocks() };

    /// <summary>For offscreen screenshots: a first start's settings, in memory only (nothing read or saved).</summary>
    public void UseFresh()
    {
        Config = Fresh();
        Upgrade();
    }

    /// <summary>Brings settings from an older version up to date.</summary>
    void Upgrade()
    {
        if (Config.Version < 2)
        {
            // Version 2: world clock starts with this PC's own time zone.
            Config.WorldClocks = Shell.Strings.DefaultWorldClocks();
        }
        if (Config.Version < 3)
        {
            // Version 3: folders open after under a second (1.5 s was the first default).
            if (Config.Desktop.HoverSeconds == 1.5f) Config.Desktop.HoverSeconds = 0.7f;
        }
        if (Config.Version < 5)
        {
            // Version 5: the Dynamic Island was set aside (it can still be turned on in Settings).
            Config.Appearance.Island = false;
        }
        if (Config.Version < 6)
        {
            // Version 6: the grass became ice, and the sheep and the chick made way for the
            // penguins, the little yeti and Rocky (all of them, unless the hedgehog was picked).
            if (Config.Dock.Style == "ranch") Config.Dock.Style = "ice";
            if (Config.Dock.Critter is "sheep" or "chick") Config.Dock.Critter = "all";
        }
        if (Config.Version < 7)
        {
            // Version 7: the one-click launchers are hidden unless turned on (Settings, Behaviour).
            Config.Dock.LaunchSection = false;
        }
        if (Config.Version < 8)
        {
            // Version 8: no animals unless picked (Settings, Dock).
            Config.Dock.Critter = "none";
        }
        if (Config.Version < 9)
        {
            // Version 9: each style's look is fixed; glass with no slab but the line is the line style now.
            if (Config.Dock.Style == "glass" && !Config.Dock.Background && Config.Dock.Shelf) Config.Dock.Style = "line";
            if (Config.Dock.Style == "classic") Config.Dock.Style = "soft";
        }
        if (Config.Version < 10)
        {
            // Version 10: the soft style is blue-white unless dark was picked, and the time is plain numbers
            // (the ring can still be picked in Settings, Time & weather).
            if (Config.Dock.SoftTone != "dark") Config.Dock.SoftTone = "blue";
            Config.Appearance.ClockFace = "digital";
        }
        if (Config.Version < 11)
        {
            // Version 11: the aquarium style was taken out; a Dock that had it is plain.
            if (Config.Dock.Style == "aquarium") Config.Dock.Style = "none";
        }
        if (Config.Version < 12)
        {
            // Version 12: the desktop's folders are tabs on the screen's left edge (the row at the top left is gone;
            // the Dock can still be picked from the tabs' menu or in Settings, Desktop).
            Config.Desktop.Place = "edge";
        }
        if (Config.Version < 13)
        {
            // Version 13: three folders out at once (opening a fourth folds the first one back).
            Config.Desktop.Levels = 3;
        }
        // Old step-by-step chains (launch, wait for a window, click a button…) became one-click
        // launchers: the programs they launched, opened together.
        foreach (var extra in Config.DockExtras.Where(e => e.Actions is { Count: > 0 }).ToList())
        {
            var apps = extra.Actions!.Where(a => a.Do == "launch" && !string.IsNullOrWhiteSpace(a.Path)).Select(a => a.Path!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (apps.Count > 0) Config.Dock.Launchers.Add(new LaunchGroup { Name = extra.Name, Apps = apps, Icon = extra.Icon });
            Config.DockExtras.Remove(extra);
        }
        Config.Version = AppConfig.CurrentVersion;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Config, Json));
            lastWrite = File.GetLastWriteTimeUtc(FilePath);
            Revision++;
        }
        catch (Exception e) { Log.Write("config save: " + e.Message); }
    }

    /// <summary>True when someone edited config.json by hand since we last read or wrote it.</summary>
    public bool ChangedOnDisk()
    {
        try { return File.Exists(FilePath) && File.GetLastWriteTimeUtc(FilePath) > lastWrite.AddMilliseconds(50); }
        catch (Exception) { return false; }
    }

    /// <summary>GlassDock 0.x kept its icons in dock.json; items with action chains are carried over.</summary>
    void MigrateFromV0()
    {
        string old = System.IO.Path.Combine(Dir, "dock.json");
        if (!File.Exists(old)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(old), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (!doc.RootElement.TryGetProperty("items", out var items)) return;
            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("actions", out var actions) || actions.GetArrayLength() == 0) continue;
                Config.DockExtras.Add(new DockExtra
                {
                    Name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                    Path = item.TryGetProperty("path", out var p) ? p.GetString() : null,
                    Icon = item.TryGetProperty("icon", out var i) ? i.GetString() : null,
                    Process = item.TryGetProperty("process", out var pr) ? pr.GetString() : null,
                    Actions = JsonSerializer.Deserialize<List<LegacyStep>>(actions.GetRawText(), Json),
                });
            }
            Log.Write($"migrated {Config.DockExtras.Count} custom item(s) from dock.json");
        }
        catch (Exception e) { Log.Write("migrate dock.json: " + e.Message); }
    }
}

/// <summary>Start with Windows through the per-user Run key (no administrator rights needed).</summary>
public static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "GlassDock";

    public static bool PointsTo(string exe)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(Name) is string value && value.Trim('"').Equals(exe, StringComparison.OrdinalIgnoreCase);
    }

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(Name) is string;
        }
        set
        {
            if (value) Set(Environment.ProcessPath!);
            else
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                key.DeleteValue(Name, false);
            }
        }
    }

    /// <summary>Start <paramref name="exe"/> with Windows.</summary>
    public static void Set(string exe)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(Name, $"\"{exe}\"");
    }
}
