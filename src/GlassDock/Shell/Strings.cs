using System.Runtime.InteropServices;
using GlassDock.Core;

namespace GlassDock.Shell;

/// <summary>
/// All UI text. The English is here; other languages come from a language pack built into the program
/// when its file is there (Languages/zh-CN.txt: "Key=text" lines, \n for a new line, {0} for a value),
/// which isn't part of the public source. Which one shows is a setting (Settings, System, Language);
/// "auto" follows the Windows display language. The app runs with invariant globalization, so dates
/// are formatted by hand here.
/// </summary>
public static partial class Strings
{
    /// <summary>"auto", "zh" or "en", from the settings; read at start (changing it starts GlassDock again).</summary>
    public static string Language { get; set; } = "auto";
    static readonly bool windowsChinese = (GetUserDefaultUILanguage() & 0x3FF) == 0x04;
    /// <summary>Windows itself is in Chinese.</summary>
    public static bool WindowsChinese => windowsChinese;
    /// <summary>Whether the Chinese language pack is built in.</summary>
    public static bool HasChinese => Pack.Count > 0;
    public static bool Chinese => HasChinese && (Language == "zh" || Language == "auto" && windowsChinese);
    public static string Locale => Chinese ? "zh-cn" : "en-us";

    static Dictionary<string, string>? pack;
    static Dictionary<string, string> Pack => pack ??= LoadPack("Languages/zh-CN.txt");

    static Dictionary<string, string> LoadPack(string name)
    {
        var texts = new Dictionary<string, string>();
        using var stream = typeof(Strings).Assembly.GetManifestResourceStream(name);
        if (stream is null) return texts;
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            int eq = line.IndexOf('=');
            if (eq <= 0 || line.StartsWith('#')) continue;
            texts[line[..eq]] = line[(eq + 1)..].Replace("\\n", "\n").Replace("\\\\", "\\");
        }
        return texts;
    }

    /// <summary>The text for <paramref name="key"/> in the language shown: the pack's (with <paramref name="args"/> filled in), else <paramref name="en"/>.</summary>
    static string T(string key, string en, params object?[] args) =>
        Chinese && Pack.TryGetValue(key, out var text) ? (args.Length > 0 ? string.Format(text, args) : text) : en;

    /// <summary>The pack's own text for <paramref name="key"/> (empty without it), for the few places that choose the language themselves.</summary>
    static string Z(string key, params object?[] args) =>
        Pack.TryGetValue(key, out var text) ? (args.Length > 0 ? string.Format(text, args) : text) : "";

    static string[] WeekZh => Z("Weekdays").Split('|');
    static readonly string[] WeekEn = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
    static readonly string[] MonthEn = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    static readonly string[] MonthLongEn = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

    public static bool Use24h { get; set; } = true;

    static string Time(DateTime t) => Use24h ? t.ToString("HH:mm")
        : Chinese ? (t.Hour < 12 ? Z("Am") : Z("Pm")) + (t.Hour % 12 == 0 ? 12 : t.Hour % 12) + t.ToString(":mm")
        : (t.Hour % 12 == 0 ? 12 : t.Hour % 12) + t.ToString(":mm") + (t.Hour < 12 ? " AM" : " PM");
    public static string Weekday(DayOfWeek d) => Chinese ? Z("WeekPrefix") + WeekZh[(int)d] : WeekEn[(int)d];
    public static string Time24(DateTime t) => t.ToString("HH:mm");
    /// <summary>A weekday as a calendar column's head: one character, or "Mo".</summary>
    public static string WeekdayLetter(DayOfWeek d) => Chinese ? WeekZh[(int)d] : WeekEn[(int)d][..2];
    /// <summary>Just the time ("13:28"), for the status block and the big clock in All apps.</summary>
    public static string TimeOnly(DateTime t) => Time(t);
    /// <summary>The date in words, e.g. "Thursday, November 26".</summary>
    public static string LongDate(DateTime t) => Chinese
        ? Z("LongDate", t.Month, t.Day, WeekZh[(int)t.DayOfWeek])
        : $"{t.DayOfWeek}, {MonthLongEn[t.Month - 1]} {t.Day}";

    public static string Desktop => T("Desktop", "Desktop");

    // ---- clock panel ----
    public static string WorldClock => T("WorldClock", "World Clock");
    public static string Weather => T("Weather", "Weather");
    public static string WeatherLoading => T("WeatherLoading", "Getting the weather…");
    public static string WeatherFailed => T("WeatherFailed", "Couldn't get the weather. Retrying soon.");
    public static string Tomorrow => T("Tomorrow", "Tomorrow");
    public static string RainChance(int p) => T("RainChance", $"{p}% chance of rain", p);
    public static string AirQuality => T("AirQuality", "Air quality");

    public static string WeatherText(int code) => code switch
    {
        0 => T("WeatherText.1", "Clear"),
        1 => T("WeatherText.2", "Mostly clear"),
        2 => T("WeatherText.3", "Partly cloudy"),
        3 => T("WeatherText.4", "Cloudy"),
        45 or 48 => T("WeatherText.5", "Fog"),
        51 or 53 or 55 or 56 or 57 => T("WeatherText.6", "Drizzle"),
        61 => T("WeatherText.7", "Light rain"),
        63 => T("WeatherText.8", "Rain"),
        65 => T("WeatherText.9", "Heavy rain"),
        66 or 67 => T("WeatherText.10", "Freezing rain"),
        71 => T("WeatherText.11", "Light snow"),
        73 => T("WeatherText.12", "Snow"),
        75 or 77 => T("WeatherText.13", "Heavy snow"),
        80 or 81 or 82 => T("WeatherText.14", "Showers"),
        85 or 86 => T("WeatherText.15", "Snow showers"),
        95 or 96 or 99 => T("WeatherText.16", "Thunderstorm"),
        _ => "—",
    };

    /// <summary>US AQI category.</summary>
    public static string AqiText(int aqi) => aqi switch
    {
        <= 50 => T("AqiText.1", "Good"),
        <= 100 => T("AqiText.2", "Moderate"),
        <= 150 => T("AqiText.3", "Unhealthy for sensitive groups"),
        <= 200 => T("AqiText.4", "Unhealthy"),
        <= 300 => T("AqiText.5", "Very unhealthy"),
        _ => T("AqiText.6", "Hazardous"),
    };

    public static List<WorldClockCity> DefaultWorldClocks() =>
    [
        new(T("CityLocal", "Local"), "Local", WorldClockCity.LocalZone),
        new(T("CityBeijing", "Beijing"), "Beijing", "China Standard Time"),
    ];

    /// <summary>The detected city name for this PC's own row, when known.</summary>
    public static string? LocalCity { get; set; }

    public static string CityName(WorldClockCity c) => c.Zone == WorldClockCity.LocalZone && LocalCity is not null ? LocalCity : Chinese ? c.NameZh : c.NameEn;

    // ---- control center ----
    public static string Sound => T("Sound", "Sound");
    public static string Microphone => T("Microphone", "Microphone");
    public static string NoDevice => T("NoDevice", "No device");
    public static string Display => T("Display", "Display");
    public static string ResetColor => T("ResetColor", "Restore Mac defaults");
    // The screen's colors, a switch with two sides: a Mac's slightly warm white (True Tone) or Windows' own.
    public static string LookMac => "Mac";
    public static string LookWindows => "Windows";
    public static string LookMacHint => T("LookMacHint", "Mac: a slightly warm white, as on a Mac's screen");
    public static string LookWindowsHint => T("LookWindowsHint", "Windows: the colors as Windows has them, untouched");
    public static string LookNightHint => T("LookNightHint", "Night Shift is on: a warm screen, easier on the eyes at night");
    public static string LookUnavailable => T("LookUnavailable", "Windows Night light can't be controlled on this PC");
    public static string NightShift => T("NightShift", "Night Shift");
    public static string WhitePoint => T("WhitePoint", "White point");
    public static string SameAsMac => T("SameAsMac", "same as a Mac");
    public static string ColorPresetName(int v) => v switch
    {
        1 => "sRGB", 2 => T("ColorPresetName.1", "Native"), 3 => "4000K", 4 => "5000K", 5 => "6500K", 6 => "7500K", 7 => "8200K",
        8 => "9300K", 9 => "10000K", 10 => "11500K", >= 11 and <= 13 => T("ColorPresetName.2", $"User {v - 10}", v - 10), _ => $"#{v}",
    };
    public static string More => T("More", "More");
    public static string Less => T("Less", "Less");
    public static string ChannelAll => T("ChannelAll", "All");
    public static string ChannelRed => T("ChannelRed", "Red");
    public static string ChannelGreen => T("ChannelGreen", "Green");
    public static string ChannelBlue => T("ChannelBlue", "Blue");
    public static string Brightness => T("Brightness", "Brightness");
    public static string Contrast => T("Contrast", "Contrast");
    public static string Gamma => T("Gamma", "Gamma");
    public static string Vibrance => T("Vibrance", "Digital vibrance");
    public static string Hue => T("Hue", "Hue");
    public static string MonitorBrightness => T("MonitorBrightness", "Screen brightness");
    public static string TabMonitor => T("TabMonitor", "Monitor");
    public static string TabWindows => "Windows";
    public static string TabGpu => T("TabGpu", "GPU");
    public static string Saturation => T("Saturation", "Saturation");
    public static string TipMute => T("TipMute", "Mute");
    public static string TipUnmute => T("TipUnmute", "Unmute");
    public static string TipVolume => T("TipVolume", "Volume");
    public static string TipSpeakerPicker => T("TipSpeakerPicker", "Where the sound plays");
    public static string TipMicMute => T("TipMicMute", "Mute the microphone");
    public static string TipMicUnmute => T("TipMicUnmute", "Unmute the microphone");
    public static string TipMicVolume => T("TipMicVolume", "Microphone volume");
    public static string TipMicPicker => T("TipMicPicker", "Which microphone");
    public static string TipBrightness => T("TipBrightness", "Brightness");
    public static string TipLookMac => T("TipLookMac", "A Mac's colours: white a little warm");
    public static string TipLookWindows => T("TipLookWindows", "Windows' own colours, untouched");
    public static string TipNightShift => T("TipNightShift", "Night Shift: a warmer screen for the evening");
    public static string TipMore => T("TipMore", "More: the monitor, HDR, the graphics card");
    public static string TipLess => T("TipLess", "Hide the extra settings");
    public static string TipTabMonitor => T("TipTabMonitor", "The monitor's own settings, as its buttons");
    public static string TipTabWindows => T("TipTabWindows", "HDR and SDR brightness");
    public static string TipTabGpu => T("TipTabGpu", "The graphics card's colours");
    public static string TipPower => T("TipPower", "Lock, sleep, sign out, restart, shut down");
    public static string GainRed => T("GainRed", "Red gain");
    public static string GainGreen => T("GainGreen", "Green gain");
    public static string GainBlue => T("GainBlue", "Blue gain");
    public static string MonitorNote => T("MonitorNote", "Changes the monitor itself, like its own buttons");
    public static string HdrLocksMonitor => T("HdrLocksMonitor", "HDR locks the monitor; the slider above uses SDR brightness");
    public static string HdrNoGamma => T("HdrNoGamma", "With HDR on, Windows ignores the color table");
    public static string SdrBrightness => T("SdrBrightness", "SDR brightness");
    public static string OpenDisplaySettings => T("OpenDisplaySettings", "Open Windows display settings");
    public static string NoDdc => T("NoDdc", "This display doesn't allow brightness control");
    public static string NoNvidia => T("NoNvidia", "Needs an NVIDIA or AMD GPU");
    public static string GammaLimited => T("GammaLimited", "Windows limited this adjustment");

    // ---- system monitor ----
    public static string Cpu => "CPU";
    public static string Gpu => T("Gpu", "GPU");
    public static string Memory => T("Memory", "Memory");
    public static string Network => T("Network", "Network");
    public static string DiskC => T("DiskC", "Disk C:");
    public static string OfTotal(string used, string total) => T("OfTotal", $"{used} of {total}", used, total);
    public static string FreeOf(string total) => T("FreeOf", $"free of {total}", total);
    public static string Vram => T("Vram", "VRAM");
    public static string CpuPrograms => T("CpuPrograms", "Programs using the CPU");
    public static string GpuPrograms => T("GpuPrograms", "Programs using the GPU");
    public static string NothingBusy => T("NothingBusy", "Nothing busy");
    public static string HighUse => T("HighUse", "High use");

    /// <summary>Start-menu entries in the user's language that are not apps (uninstallers, help files).</summary>
    public static string[] CatalogNoiseWords => HasChinese ? Z("CatalogNoise").Split('|') : [];

    // ---- launcher ----
    public static string Search => T("Search", "Search");
    public static string NoResults => T("NoResults", "No results");

    public static string IslandPreview => T("IslandPreview", "This is how the island shows a message");

    // ---- dock / menus ----
    public static string Start => T("Start", "Start");
    public static string AllApps => T("AllApps", "All apps");
    public static string TaskView => T("TaskView", "Task view");
    public static string Quit => T("Quit", "Quit GlassDock");
    // Asked before the first start, so in both languages at once.
    public static string PickLanguage => Z("PickLanguage") + " / Choose your language";
    public static string PickLanguageHint => Z("PickLanguageHint") + "\nYou can change it later in Settings, General, Language.";
    // The first start on a PC: where everything is, for someone with no one around to explain it.
    public static string WelcomeTitle => T("WelcomeTitle", "Welcome to GlassDock");
    public static string WelcomeText => T("WelcomeText",
        "GlassDock is running: the Dock is at the bottom of the screen, the menu bar at the top.\n\n" +
        "• The Windows taskbar is hidden for now, and the desktop's icons went into the coloured cards at the left edge of the screen, sorted by type (point at a card to open it; a file you just made is first in its card, with a red dot).\n\n" +
        "• The programs from the notification area (chat apps, Steam…) are behind the ^ on the right of the Dock: click to open, right-click for their own menu.\n\n" +
        "• Right-click an empty part of the Dock → \"GlassDock settings…\" to change its look, switch things on and off, or start it with Windows.\n\n" +
        "• The same menu has \"Quit GlassDock\": the taskbar and the desktop icons come back at once.");
    public static string Settings => T("Settings", "GlassDock settings…");
    public static string CloseWindows => T("CloseWindows", "Close window");
    public static string CloseAllWindows => T("CloseAllWindows", "Close all windows");
    public static string Open => T("Open", "Open");
    public static string NewWindow => T("NewWindow", "New window");
    public static string ShowWindow => T("ShowWindow", "Show");
    public static string Recent => T("Recent", "Recent");
    public static string Frequent => T("Frequent", "Frequent");
    public static string Tasks => T("Tasks", "Tasks");
    public static string ShowInExplorer => T("ShowInExplorer", "Show in File Explorer");
    public static string KeepInDock => T("KeepInDock", "Keep in the Dock");
    public static string RemoveFromDock => T("RemoveFromDock", "Remove from the Dock");

    // ---- clock panel additions ----
    public static string TypeCity => T("TypeCity", "Type a city, press Enter");
    public static string CityNotFound => T("CityNotFound", "City not found");
    public static string RemoveCity => T("RemoveCity", "Remove this city");
    public static string TimerDone => T("TimerDone", "Timer done");
    public static string Muted => T("Muted", "Muted");
    public static string Unmuted => T("Unmuted", "Sound on");
    public static string Connected(string device) => T("Connected", $"Connected {device}", device);
    public static string Locating => T("Locating", "Finding your location…");
    public static string Here => T("Here", "Current location");

    // ---- settings window ----
    public static string SettingsTitle => T("SettingsTitle", "GlassDock settings");
    public static string SecAppearance => T("SecAppearance", "Appearance");
    public static string SetBarTint => T("SetBarTint", "Its glass, on its own");
    public static string SetBarTintHint => T("SetBarTintHint", "How dark its glass is when it isn't in the Dock");
    public static string SetIslandAlways => T("SetIslandAlways", "Always show the island");
    public static string SetIslandAlwaysHint => T("SetIslandAlwaysHint", "Off: only for music, timers and volume");
    public static string SetIslandHome => T("SetIslandHome", "Island position");
    public static string SetIslandHomeHint => T("SetIslandHomeHint", "Drag the island with the mouse to move it");
    public static string IslandToCenter => T("IslandToCenter", "Back to center");
    public static string IslandOff => T("IslandOff", "Turn off the island");
    public static string GlassDockSettings => T("GlassDockSettings", "GlassDock settings");
    public static string SecSystem => T("SecSystem", "System");
    public static string SecAbout => T("SecAbout", "About");
    public static string SetScale => T("SetScale", "Overall size");
    public static string SetClarity => T("SetClarity", "Glass clarity");
    public static string SetClarityHint => T("SetClarityHint", "Right = clearer, left = more frosted");
    public static string SetReflection => T("SetReflection", "Glass reflections");
    public static string SetStats => T("SetStats", "Show CPU / GPU use");
    public static string SetIconSize => T("SetIconSize", "Dock icon size");
    public static string SetMagnify => T("SetMagnify", "Magnification under the pointer");
    public static string SetMagnifyHint => T("SetMagnifyHint", "e.g. 1.0 = none, 1.6 = like a Mac, 2.0 = twice the size");
    public static string SetMagnifyRange => T("SetMagnifyRange", "How many neighbours grow too");
    public static string SetGap => T("SetGap", "Space between icons");
    public static string SetBottom => T("SetBottom", "Dock distance from the screen bottom");
    public static string SetAutoHide => T("SetAutoHide", "Hide the Dock automatically");
    public static string SetAutoHideHint => T("SetAutoHideHint", "It falls off the screen once the pointer leaves it; touch the bottom edge under it to bring it back");
    public static string AutoHideOn => T("AutoHideOn", "Turn hiding on");
    public static string AutoHideOff => T("AutoHideOff", "Turn hiding off");
    public static string SetLabels => T("SetLabels", "Show the app name under the pointer");
    public static string SetSystemIcons => T("SetSystemIcons", "Show Start / All apps / Task view");
    public static string BatteryTitle => T("BatteryTitle", "Battery");
    public static string ThisPc => T("ThisPc", "This PC");
    public static string NoBatteryInfo => T("NoBatteryInfo", "doesn't report battery");
    public static string NoBluetoothDevices => T("NoBluetoothDevices", "No Bluetooth devices connected");
    public static string BatteryLow(string name, int percent) => T("BatteryLow", $"{name} battery low · {percent}%", name, percent);
    public static string DeviceConnected(string name, int? percent) => percent is int p ? T("DeviceConnected.1", $"{name} connected · {p}%", name, p) : T("DeviceConnected.2", $"{name} connected", name);
    public static string NoWindows => T("NoWindows", "No open windows");
    public static string DockControl => T("DockControl", "Dock controls");
    public static string SetDockWidth => T("SetDockWidth", "Dock width");
    public static string SetDockWidthHint => T("SetDockWidthHint", "At least wide enough for its icons");
    public static string SetDockTall => T("SetDockTall", "Dock height");
    public static string SetDockTallHint => T("SetDockTallHint", "At least tall enough for its icons");
    public static string SetIconRise => T("SetIconRise", "Icons' height in the Dock");
    public static string SetSoftBar => T("SetSoftBar", "App buttons");
    public static string SetSoftBarHint => T("SetSoftBarHint", "All the apps in one long bar, or each on a button of its own");
    public static string[] SoftBarNames => [T("SoftBarOne", "One bar"), T("SoftBarEach", "Each its own")];
    public static string SetSoftTone => T("SetSoftTone", "Tone");
    public static string SetSoftToneHint => T("SetSoftToneHint", "Blue-white, light grey, or dark: easier on the eyes over a dark wallpaper");
    /// <summary>In the order of <see cref="SoftUI.Tones"/>.</summary>
    public static string[] SoftTones => [T("SoftToneBlue", "Blue-white"), T("SoftToneLight", "Grey"), T("SoftToneDark", "Dark")];
    public static string SetSoftLight => T("SetSoftLight", "Whiteness");
    public static string SetSoftLightHint => T("SetSoftLightHint", "How white the surface is");
    public static string SetSoftClear => T("SetSoftClear", "See-through");
    public static string SetSoftClearHint => T("SetSoftClearHint", "0 is solid; higher lets the desktop show through, frosted");
    public static string SetSoftRound => T("SetSoftRound", "Roundness");
    public static string SetSoftRoundHint => T("SetSoftRoundHint", "From square corners to round buttons");
    public static string SetSoftDepth => T("SetSoftDepth", "Depth");
    public static string SetSoftDepthHint => T("SetSoftDepthHint", "How strongly the buttons and panels rise out");
    public static string SetIconRiseHint => T("SetIconRiseHint", "In a taller Dock: how far up the icons sit");
    public static string Auto => T("Auto", "Auto");
    public static string SetCritter => T("SetCritter", "Animals");
    public static string[] CritterNames => Chinese ? Z("CritterNames").Split('|') : ["All", "Penguin king", "Penguin", "Little yeti", "Yeti", "None"];
    public static string SetCritterAction => T("SetCritterAction", "What the animals do");
    public static string SetCritterSize => T("SetCritterSize", "Animal size");
    public static string SetCritterSizeHint => T("SetCritterSizeHint", "100% is their own size");
    public static string SetCritterActionHint => T("SetCritterActionHint", "Mix = walk, slip in a fright, slide off as a ball, dance, in turn");
    public static string[] CritterActionNames => Chinese ? Z("CritterActionNames").Split('|') : ["Mix", "Walk", "Roll", "Dance"];
    public static string SetDockBounce => T("SetDockBounce", "Icons bounce when an app opens");
    public static string SetUnit => T("SetUnit", "Temperature unit");
    public static string SetAutoLocation => T("SetAutoLocation", "Weather for where I am");
    public static string Set24h => T("Set24h", "24-hour clock");
    public static string SetHideTaskbar => T("SetHideTaskbar", "Hide the Windows taskbar");
    public static string SetAutostart => T("SetAutostart", "Start GlassDock with Windows");
    public static string SetScaleHint => T("SetScaleHint", "Status bar, Dock and panels together");
    public static string SetReflectionHint => T("SetReflectionHint", "How bright the glass edges shine; 0 = none");
    public static string SetStatsHint => T("SetStatsHint", "e.g. CPU 12%  GPU 30%; click for more");
    public static string SetIconSizeHint => T("SetIconSizeHint", "How big each Dock icon is, e.g. 56 px");
    public static string SetMagnifyRangeHint => T("SetMagnifyRangeHint", "Icons this many icon widths either side grow too");
    public static string IconWidths(float v) => T("IconWidths", $"{v:0.0} icon widths", v);
    public static string SetGapHint => T("SetGapHint", "The gap between two icons, e.g. 10 px");
    public static string SetBottomHint => T("SetBottomHint", "Up to the top of the screen; or drag the Dock by its controls icon (or empty space), any way");
    public static string SetLabelsHint => T("SetLabelsHint", "A label above the icon, e.g. Google Chrome");
    public static string SetSystemIconsHint => T("SetSystemIconsHint", "The three buttons at the Dock's left end");
    public static string SetCritterHint => T("SetCritterHint", "They walk on the Dock, ice or not");
    public static string SetShelfGap => T("SetShelfGap", "Line distance below the icons");
    public static string SetShelfGapHint => T("SetShelfGapHint", "How far below the icons the line sits");
    public static string SetDockBounceHint => T("SetDockBounceHint", "Like a Mac: the icon bounces while the app starts");
    public static string SetUnitHint => T("SetUnitHint", "Weather in °F or °C");
    public static string SetAutoLocationHint => T("SetAutoLocationHint", "Weather for where this PC is");
    public static string Set24hHint => T("Set24hHint", "e.g. on = 21:30, off = 9:30 PM");
    public static string SetHideTaskbarHint => T("SetHideTaskbarHint", "No taskbar tool needed; back when it quits");
    public static string SetTrayLine => T("SetTrayLine", "Tray in the Dock");
    public static string SetTrayLineHint => T("SetTrayLineHint", "The ^ right of the line opens the tray");
    public static string TrayHideOne => T("TrayHideOne", "Don't show in the tray");
    public static string QuitApp => T("QuitApp", "Quit");
    public static string TrayRestore => T("TrayRestore", "Bring back hidden tray programs");
    public static string TrayTitle => T("TrayTitle", "Tray");
    public static string TrayEmpty => T("TrayEmpty", "Nothing here yet. Drop files, folders or apps on the Dock to keep them here");
    public static string TrayOpenMenu => T("TrayOpenMenu", "Open the tray");
    public static string TrayClose => T("TrayClose", "Close the tray");
    public static string MoveToDock => T("MoveToDock", "Put in the Dock");
    public static string RemoveFromTray => T("RemoveFromTray", "Remove from the tray");
    public static string DockSettings => T("DockSettings", "Dock settings…");
    public static string DockToBottom => T("DockToBottom", "Put the Dock back at the bottom");
    public static string SetIsland => T("SetIsland", "Show the Dynamic Island");
    public static string SetIslandHint => T("SetIslandHint", "A glass ball at the top; right-click it to turn it off");
    public static string SecDesktop => T("SecDesktop", "Desktop");
    public static string SetDesktopGroups => T("SetDesktopGroups", "Group desktop files");
    public static string SetDesktopGroupsHint => T("SetDesktopGroupsHint", "Desktop files sorted into folders by type");
    public static string SetHideIcons => T("SetHideIcons", "Hide Windows' desktop icons");
    public static string SetHideIconsHint => T("SetHideIconsHint", "A clean desktop; back when GlassDock quits");
    public static string SetHoverOpen => T("SetHoverOpen", "Rest time to open");
    public static string SetHoverOpenHint => T("SetHoverOpenHint", "Rest this long and the folder opens and stays");
    public static string SetLevels => T("SetLevels", "Folders open at once");
    public static string SetLevelsHint => T("SetLevelsHint", "e.g. 3; opening one more folds the first one away");
    public static string SetEdge => T("SetEdge", "Which edge");
    public static string SetEdgeHint => T("SetEdgeHint", "Or drag the tabs there by the handle under them");
    public static string[] EdgeNames => [T("EdgeNames.1", "Left"), T("EdgeNames.2", "Right"), T("EdgeNames.3", "Top"), T("EdgeNames.4", "Bottom")];
    public static string SetShowTabs => T("SetShowTabs", "Tabs showing");
    public static string SetShowTabsHint => T("SetShowTabsHint", "Off: just a thin bar, the tabs come out when the pointer reaches it");
    public static string TabsShow => T("TabsShow", "Coloured tabs showing");
    public static string TabsTuck => T("TabsTuck", "All tucked away (out when reached)");
    public static string NewFolderName => T("NewFolderName", "New folder");
    public static string NewOwnFolder => T("NewOwnFolder", "New folder of your own");
    public static string RenameFolder => T("RenameFolder", "Rename");
    public static string RenameOwnFolder => T("RenameOwnFolder", "Rename this card");
    public static string RecolorFolder => T("RecolorFolder", "Another colour");
    public static string DeleteOwnFolder => T("DeleteOwnFolder", "Remove this card (its files go back to being sorted)");
    public static string PutInFolder(string name) => T("PutInFolder", $"Put in “{name}”", name);
    public static string TakeOutOfFolder => T("TakeOutOfFolder", "Take out, back to being sorted");
    public static string DropFilesHere => T("DropFilesHere", "Drag files here");
    // a file's or folder's right-click menu, in Windows' own words
    public static string OpenWith => T("OpenWith", "Open with…");
    public static string CutFile => T("CutFile", "Cut");
    public static string CopyFile => T("CopyFile", "Copy");
    public static string PasteFile => T("PasteFile", "Paste");
    public static string CopyFilePath => T("CopyFilePath", "Copy as path");
    public static string MakeShortcut => T("MakeShortcut", "Create shortcut");
    public static string DeleteFile => T("DeleteFile", "Delete");
    public static string FileProperties => T("FileProperties", "Properties");
    public static string MoreOptions => T("MoreOptions", "Show more options");
    public static string NewFolderHere => T("NewFolderHere", "New folder");
    public static string NewTextFile => T("NewTextFile", "New text document");
    public static string NewTextName => T("NewTextName", "New Text Document");
    public static string CannotMake => T("CannotMake", "Couldn't make it there");
    public static string FileGone(string name) => T("FileGone", $"“{name}” isn't there any more", name);
    public static string ExtensionChanges => T("ExtensionChanges", "If you change a file name's extension, the file might become unusable.\n\nChange it anyway?");
    public static string TaskManager => T("TaskManager", "Task Manager");
    public static string DesktopEmpty => T("DesktopEmpty", "Empty");
    public static string DesktopMore(int n) => T("DesktopMore", $"{n} more…", n);
    public static string OpenInExplorer => T("OpenInExplorer", "Open in File Explorer");
    public static string FoldersToDock => T("FoldersToDock", "Put the folders in the Dock");
    public static string FoldersToDesktop => T("FoldersToDesktop", "Put the folders on the screen's edge");
    public static string DesktopSettings => T("DesktopSettings", "Desktop settings…");
    public static string SetFolderPlace => T("SetFolderPlace", "Where the folders go");
    public static string SetFolderPlaceHint => T("SetFolderPlaceHint", "Coloured tabs on an edge of the screen, or a section of the Dock");
    public static string[] FolderPlaces => [T("FolderPlaces.1", "Screen edge"), T("FolderPlaces.2", "Dock")];
    public static string SetStatusPlace => T("SetStatusPlace", "Where the time and CPU go");
    public static string SetStatusPlaceHint => T("SetStatusPlaceHint", "Time, CPU and Control Center: Dock or anywhere");
    public static string[] StatusPlaces => [T("StatusPlaces.1", "Dock"), T("StatusPlaces.2", "Anywhere")];
    public static string SetClockFace => T("SetClockFace", "Time in the Dock");
    public static string SetClockFaceHint => T("SetClockFaceHint", "Just the numbers, or a ring round them like a watch");
    public static string[] ClockFaces => [T("ClockFaces.2", "Numbers only"), T("ClockFaces.1", "Ring")];
    public static string StatusToDock => T("StatusToDock", "Put the status bar in the Dock");
    public static string StatusOut => T("StatusOut", "Take the status bar out of the Dock");
    public static string StatsHide => T("StatsHide", "Hide CPU / GPU");
    public static string StatsShow => T("StatsShow", "Show CPU / GPU");
    public static string SetDockStyle => T("SetDockStyle", "Dock style");
    public static string SetDockStyleHint => T("SetDockStyleHint", "Each its own look: just the icons, a glass slab, a line, snow, soft buttons");
    public static string[] DockStyleNames => Chinese ? Z("DockStyleNames").Split('|') : ["Plain", "Glass", "Line", "Ice", "Soft"];
    public static string NewLauncher => T("NewLauncher", "New one-click launch…");
    public static string LauncherOpenAll => T("LauncherOpenAll", "Open them all");
    public static string LauncherChooseApps => T("LauncherChooseApps", "Choose apps…");
    public static string LauncherAddFiles => T("LauncherAddFiles", "Add from files…");
    public static string NewLauncherFromFiles => T("NewLauncherFromFiles", "New from files…");
    public static string PickTitle => T("PickTitle", "Choose the apps to open together");
    public static string PickCount(int n) => n == 0 ? T("PickCountNone", "Click apps to tick them") : T("PickCount", $"{n} chosen", n);
    public static string PickCancel => T("PickCancel", "Cancel");
    public static string PickDone => T("PickDone", "Done");
    public static string LauncherRemoveApp(string name) => T("LauncherRemoveApp", $"Remove {name}", name);
    public static string LauncherIcon => T("LauncherIcon", "Change the icon…");
    public static string LauncherIconReset => T("LauncherIconReset", "Use the default icon");
    public static string LauncherDelete => T("LauncherDelete", "Delete this one-click launch");
    public static string PickApps => T("PickApps", "Choose the apps to open together");
    public static string PickIcon => T("PickIcon", "Choose an icon (a picture, an .ico or a program)");
    public static string FilterApps => T("FilterApps", "Apps and shortcuts");
    public static string FilterIcons => T("FilterIcons", "Pictures and icons");
    public static string FilterAll => T("FilterAll", "All files");
    public static string SetLaunchers => T("SetLaunchers", "One-click launch in the Dock");
    public static string SetLaunchersHint => T("SetLaunchersHint", "One icon opens several apps at once");
    public static string GroupApps => T("GroupApps", "Apps");
    public static string GroupFolders => T("GroupFolders", "Folders");
    public static string GroupDocuments => T("GroupDocuments", "Documents");
    public static string GroupPictures => T("GroupPictures", "Pictures");
    public static string GroupMedia => T("GroupMedia", "Media");
    public static string GroupArchives => T("GroupArchives", "Archives");
    public static string GroupOther => T("GroupOther", "Other");
    public static string StatusHome => T("StatusHome", "Put the status bar back at the top right");
    public static string SetAutostartHint => T("SetAutostartHint", "Opens GlassDock when you sign in");
    public static string SetRunAsAdmin => T("SetRunAsAdmin", "Run as administrator");
    public static string AdminBadge => T("AdminBadge", "Admin");
    public static string AdminSwitchFailed => T("AdminSwitchFailed", "It runs as administrator: turn on Run as administrator to switch to it");
    public static string SetRunAsAdminHint => T("SetRunAsAdminHint", "To control apps that run as administrator (e.g. games); Windows asks once");
    public static string OpenFolder => T("OpenFolder", "Open log folder");
    // The Settings window's pages and headings.
    public static string SecDock => T("SecDock", "Dock");
    public static string SecTime => T("SecTime", "Time & weather");
    public static string SecGeneral => T("SecGeneral", "General");
    public static string HeadStyle => T("HeadStyle", "Style");
    public static string HeadSize => T("HeadSize", "Size & position");
    public static string HeadText => T("HeadText", "Text");
    public static string SetTextColor => T("SetTextColor", "Text color");
    public static string SetTextColorHint => T("SetTextColorHint", "The time, figures and names: automatic, see-through, or a color");
    public static string SetTextHue => T("SetTextHue", "Hue");
    public static string SetTextShade => T("SetTextShade", "Dark or light");
    public static string SetTextOpacity => T("SetTextOpacity", "Text opacity");
    public static string SetTextOpacityHint => T("SetTextOpacityHint", "From faint to solid");
    public static string HeadIcons => T("HeadIcons", "Icons");
    public static string HeadIsland => T("HeadIsland", "Dynamic Island");
    public static string AboutTitle => T("AboutTitle", "GlassDock preview");
    public static string AboutHint => T("AboutHint", "A Mac-like liquid glass Dock and desktop for Windows");
    public static string OpenHomepage => T("OpenHomepage", "Project page");
    public static string AboutProblem => T("AboutProblem", "If something goes wrong");
    public static string AboutProblemHint => T("AboutProblemHint", "The log says what went wrong: send it to the developer");
    public static string MoreDockSettings => T("MoreDockSettings", "More Dock settings…");
    // The power menu (the Control Center's power button, right-clicking Start).
    public static string PowerLock => T("PowerLock", "Lock");
    public static string PowerSleep => T("PowerSleep", "Sleep");
    public static string PowerSignOut => T("PowerSignOut", "Sign out");
    public static string PowerRestart => T("PowerRestart", "Restart");
    public static string PowerShutDown => T("PowerShutDown", "Shut down");
    public static string SetLanguage => T("SetLanguage", "Language");
    public static string SetLanguageHint => T("SetLanguageHint", "GlassDock starts again in the new language");
    /// <summary>Automatic, then each language in its own words.</summary>
    public static string[] LanguageNames => [T("LanguageAuto", "Automatic"), Z("LanguageChinese") is { Length: > 0 } own ? own : "Chinese", "English"];

    [LibraryImport("kernel32.dll")]
    private static partial ushort GetUserDefaultUILanguage();
}
