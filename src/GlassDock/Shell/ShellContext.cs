using System.Collections.Concurrent;
using System.Numerics;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using GlassDock.SystemInfo;
using Vortice.Direct2D1;

namespace GlassDock.Shell;

/// <summary>State and services shared by every part of the shell on one monitor.</summary>
public sealed class ShellContext
{
    /// <summary>Device pixels per layout unit: monitor DPI / 96 times the user's size setting.</summary>
    public required float S { get; set; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required Canvas Canvas { get; init; }
    public required ConfigStore Store { get; init; }
    public required IconCache Icons { get; init; }
    public AppConfig Config => Store.Config;
    /// <summary>The soft style (Neumorphism) is chosen: the panels and windows are soft surfaces too, not glass.</summary>
    public bool Soft => Config.Dock.Style == "soft";
    /// <summary>The desktop's files sorted into the folder groups (the host keeps it up to date).</summary>
    public DesktopGroups DesktopGroups { get; } = new();
    /// <summary>The status block (time, CPU / GPU, Control Center) sits in the Dock: its panels open upward from there.</summary>
    public bool StatusInDock => Config.Appearance.StatusPlace == "dock";

    public SystemStats Stats { get; } = new();
    public Audio Audio { get; } = new();
    /// <summary>Volume / mute / devices read on a background thread (the UI only reads snapshots).</summary>
    public AudioWatcher AudioWatch { get; } = new();
    public DisplayControl? Display { get; set; }
    public WindowsDisplay? WinDisplay { get; set; }
    /// <summary>The one Mac-style brightness slider (picks Windows SDR brightness or the monitor's backlight).</summary>
    public ScreenBrightness? Brightness { get; set; }
    public required Weather Weather { get; init; }

    public List<DockApp> Apps { get; set; } = [];
    public string ActiveTitle { get; set; } = "";
    public DateTime Now { get; set; } = DateTime.Now;
    /// <summary>Mouse position in monitor pixels.</summary>
    public Vector2 Cursor { get; set; }
    /// <summary>Top-left of this monitor in desktop coordinates (other windows' rectangles are in those).</summary>
    public (int X, int Y) Origin { get; set; }
    /// <summary>Height the Dock keeps free at the bottom of the screen.</summary>
    public float DockReserved { get; set; }
    /// <summary>The window previews that pop up over a hovered Dock icon.</summary>
    public Parts.WindowPreview? Preview { get; set; }
    /// <summary>Where the status block is (top right, or where the user dragged it); panels drop from it.</summary>
    public Box StatusBlock { get; set; }
    /// <summary>How bright the screen behind the shell is, for picking text colors on blurred pages.</summary>
    public BackdropBrightness Backdrop { get; } = new();
    /// <summary>Rendering for a screenshot: read system state, never change it.</summary>
    public bool Offscreen { get; init; }

    /// <summary>This PC's battery (null on a desktop), refreshed in the background.</summary>
    public (int percent, bool charging)? PcBattery { get; set; }
    /// <summary>Connected Bluetooth devices and their battery, refreshed in the background.</summary>
    public List<DeviceBattery> DeviceBatteries { get; set; } = [];

    /// <summary>Countdown timer started from the clock panel (shown in the Dynamic Island).</summary>
    public DateTime? TimerEnd { get; set; }
    public TimeSpan TimerLength { get; set; }
    /// <summary>Privacy dots: some app is using the microphone / camera right now.</summary>
    public bool MicInUse { get; set; }
    public bool CameraInUse { get; set; }
    public Action OpenSettings { get; set; } = () => { };
    /// <summary>
    /// After a click meant to bring a window to the front: a moment later, if it didn't come (Windows doesn't let a
    /// program that isn't running as administrator bring up one that is, a game for instance), the Settings window
    /// opens on its General page, where GlassDock can be set to run as administrator.
    /// </summary>
    public Action<nint> CheckSwitched { get; set; } = _ => { };
    /// <summary>Opens the Settings window on its Dock page (from the Dock's right-click menus).</summary>
    public Action OpenDockSettings { get; set; } = () => { };
    /// <summary>Opens, or closes again, the Dock's controls (its look: style, size, what's in its scene).</summary>
    public Action ToggleDockControls { get; set; } = () => { };
    /// <summary>Quits GlassDock (as the Quit menu item does).</summary>
    public Action Quit { get; set; } = () => { };
    /// <summary>Starts GlassDock again (e.g. in another language): a new copy waits for this one to quit.</summary>
    public Action Restart { get; set; } = () => { };
    /// <summary>Every launchable app, for the Launchpad (the render test's demo mode shows built-in apps only).</summary>
    public Func<List<CatalogApp>> ReadCatalog { get; set; } = AppCatalog.Read;
    /// <summary>Opens the Settings window on its Desktop page.</summary>
    public Action OpenDesktopSettings { get; set; } = () => { };
    /// <summary>Re-applies settings after a change. full = false while a slider is being dragged (skips the slow screen-space update).</summary>
    public Action<bool> ApplySettings { get; set; } = _ => { };

    /// <summary>The open pull-down or pop-up: "time", "cc", "sys", "apps", "tasks", "tray" or null.</summary>
    public string? OpenPanel { get; set; }
    public Action<string?> SetPanel { get; set; } = _ => { };
    public Action<string> Notify { get; set; } = _ => { };
    /// <summary>What a background thread leaves to be done on the UI thread, before the next frame.</summary>
    public ConcurrentQueue<Action> OnUi { get; } = new();
    /// <summary>
    /// Opens All apps to pick apps: (already ticked paths, then what to do with the ticked
    /// ones as (name, path) when Done is clicked).
    /// </summary>
    public Action<IEnumerable<string>, Action<List<(string Name, string Path)>>> PickApps { get; set; } = (_, _) => { };
    /// <summary>A right-click menu is up (the Dock keeps its previews and labels out of its way).</summary>
    public Func<bool> MenuOpen { get; set; } = () => false;
    /// <summary>
    /// Shows a context menu at the cursor: (label, action), null label = separator.
    /// GlassDock's own Settings… / Quit are added at the end.
    /// </summary>
    public Action<IReadOnlyList<(string? label, Action? action)>> ShowMenu { get; set; } = _ => { };
    /// <summary>Same, but only the given items (an app's menu in the Dock or Launchpad).</summary>
    public Action<IReadOnlyList<(string? label, Action? action)>> ShowAppMenu { get; set; } = _ => { };

    /// <summary>Opens the panel, or closes it if it is the one already open.</summary>
    public Action<string> TogglePanel { get; set; } = _ => { };
}

/// <summary>
/// App icons as Direct2D bitmaps. The shell is asked for icons on a background STA
/// thread (it can be slow for some apps); bitmaps are made on the UI thread in <see cref="Pump"/>.
/// </summary>
public sealed class IconCache : IDisposable
{
    readonly Canvas canvas;
    readonly Dictionary<string, ID2D1Bitmap1?> bitmaps = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, HashSet<ShellPart>> pending = new(StringComparer.OrdinalIgnoreCase);   // and which parts wait for each
    /// <summary>The part being ticked or drawn (the host sets it): who an icon not there yet is wanted by.</summary>
    public ShellPart? For { get; set; }
    /// <summary>The parts waiting for what the last <see cref="Pump"/> brought in; null: not known, so any of them.</summary>
    public HashSet<ShellPart>? Waited { get; private set; }
    readonly BlockingCollection<(string key, int size)> requests = new();
    readonly ConcurrentQueue<(string key, Pixels? pixels)> ready = new();

    public IconCache(Canvas canvas)
    {
        this.canvas = canvas;
        var worker = new Thread(Work) { IsBackground = true, Name = "icons" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    /// <summary>The icon, or null while it loads (or when there is none).</summary>
    public ID2D1Bitmap1? Get(string key, int size = 256)
    {
        if (bitmaps.TryGetValue(key, out var bitmap)) return bitmap;
        if (!pending.TryGetValue(key, out var waiting)) { pending[key] = waiting = []; requests.Add((key, size)); }
        if (For is not null) waiting.Add(For);
        return null;
    }

    /// <summary>Asked for and not here yet (false too once it is known that there is none).</summary>
    public bool Loading(string key) => pending.ContainsKey(key);

    /// <summary>Turns finished loads into bitmaps; returns true when something new arrived.</summary>
    public bool Pump()
    {
        bool any = false;
        Waited = [];
        while (ready.TryDequeue(out var r))
        {
            if (pending.Remove(r.key, out var waiting) && waiting.Count > 0) Waited?.UnionWith(waiting);
            else Waited = null;
            bitmaps[r.key] = r.pixels is null ? null : canvas.CreateBitmap(r.pixels);
            any = true;
        }
        return any;
    }

    void Work()
    {
        foreach (var (key, size) in requests.GetConsumingEnumerable())
        {
            Pixels? pixels = null;
            string? note = null;
            try
            {
                string path = Environment.ExpandEnvironmentVariables(key);
                string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
                // A picture as an icon (a Dock item's own image) loads whole; small requests (desktop files) get the shell's icon.
                pixels = size >= 256 && ext is ".png" or ".jpg" or ".jpeg" or ".bmp" && File.Exists(path) ? ImageFile.Load(path) : IconLoader.Load(path, size, out note);
            }
            catch (Exception e) { note = e.Message; }
            // Once a session each (the key is asked for once): why an icon is blank, or where it came from instead.
            if (pixels is null || note is not null) Log.Write($"icon {key}: {(pixels is null ? "none, " : "")}{note}");
            ready.Enqueue((key, pixels));
        }
    }

    public void Dispose()
    {
        requests.CompleteAdding();
        foreach (var b in bitmaps.Values) b?.Dispose();
    }
}
