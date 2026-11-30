using System.Numerics;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// The Settings window: four pages on the left (the Dock, the desktop, the time and weather, and
/// everything else), sliders and switches on the right under small headings, scrolling when a page is
/// long. Every change applies immediately (drag the icon size slider and watch the Dock) and is saved
/// to config.json. Drag the title area to move it; × or Esc closes it.
/// </summary>
public sealed class SettingsWindow : ShellPart
{
    /// <summary>The pages, in the order of the sidebar (see <see cref="ShowSection"/>; <see cref="Page"/> names them for other parts).</summary>
    enum Section { Dock, Desktop, Time, General }

    /// <summary>The pages other parts open.</summary>
    public static class Page
    {
        public const int Dock = (int)Section.Dock, Desktop = (int)Section.Desktop, Time = (int)Section.Time, General = (int)Section.General;
    }

    abstract record Row(string Label, string? Hint);
    /// <summary>A small heading over the rows that belong together.</summary>
    sealed record HeaderRow(string Label) : Row(Label, null);
    /// <summary>A slider; <paramref name="Paint"/>: the colors it picks from, shown along its track (by value).</summary>
    sealed record SliderRow(string Label, string? Hint, float Min, float Max, Func<float> Get, Action<float> Set, Func<float, string> Format, Func<float, Color4>? Paint = null) : Row(Label, Hint);
    /// <summary>A row of color swatches (see <see cref="TextColors.Choices"/>): automatic, see-through, the fixed colors, the user's own.</summary>
    sealed record SwatchRow(string Label, string? Hint, Func<int> Get, Action<int> Set) : Row(Label, Hint);
    sealed record ToggleRow(string Label, string? Hint, Func<bool> Get, Action<bool> Set) : Row(Label, Hint);
    sealed record ChoiceRow(string Label, string? Hint, string[] Options, Func<int> Get, Action<int> Set) : Row(Label, Hint);
    /// <summary>A button; <paramref name="Can"/>: whether it would do anything now (if not it's greyed out and does nothing).</summary>
    sealed record ButtonRow(string Label, string? Hint, string Button, Action Click, Func<bool>? Can = null) : Row(Label, Hint)
    {
        public bool Enabled => Can?.Invoke() ?? true;
    }

    Spring progress = new(0, 0.38f, 0.82f, 0.0005f);
    Section section;
    Vector2 offset;
    float scroll;
    (int row, int sub) hover = (-1, 0);
    int dragRow = -1;
    /// <summary>The button row held down (it's drawn pressed in until the mouse is let go).</summary>
    int pressedRow = -1;
    bool hoverClose, moving;
    Vector2 moveStart;
    float saveTimer;
    bool pendingSave;
    int hoverSection = -1;

    public SettingsWindow(ShellContext ctx) : base(ctx) { }

    public bool IsOpen => progress.Target > 0;
    public override bool Visible => progress.Target > 0 || progress.Value > 0.01f;
    public override bool Activatable => true;

    public void Open() { progress.Target = 1; Dirty = true; }
    /// <summary>Shows a page (see <see cref="Page"/>), from its top.</summary>
    public void ShowSection(int index) { section = (Section)Math.Clamp(index, 0, SectionNames.Length - 1); scroll = 0; hover = (-1, 0); Dirty = true; }
    public void Close() { progress.Target = 0; Dirty = true; if (pendingSave) Save(); }

    AppConfig C => Ctx.Config;

    // ---------- layout ----------

    float Wd => 760 * S;
    float Ht => 680 * S;
    Box Frame => new((Ctx.Width - Wd) / 2 + offset.X, (Ctx.Height - Ht) / 2 + offset.Y, Wd, Ht);
    public override Box Bounds => Frame.Inflate(34 * S);
    Box Sidebar => new(Frame.X + 12 * S, Frame.Y + 56 * S, 176 * S, Frame.H - 68 * S);
    Box Pane => new(Sidebar.Right + 12 * S, Frame.Y + 56 * S, Frame.Right - Sidebar.Right - 24 * S, Frame.H - 68 * S);
    Box TitleBar => new(Frame.X, Frame.Y, Frame.W - 50 * S, 48 * S);
    Box CloseBox => new(Frame.Right - 42 * S, Frame.Y + 12 * S, 26 * S, 26 * S);
    Box SectionBox(int i) => new(Sidebar.X + 8 * S, Sidebar.Y + 10 * S + i * 40 * S, Sidebar.W - 16 * S, 34 * S);

    // Rows are 50 px apart, headings 38; the page scrolls when they don't all fit.
    static float Step(Row r) => r is HeaderRow ? 38 : 50;
    float PageHeight(List<Row> rows) => (14 + rows.Sum(Step) + 12) * S;
    float MaxScroll(List<Row> rows) => MathF.Max(0, PageHeight(rows) - Pane.H);

    Box RowBox(List<Row> rows, int i)
    {
        float y = Pane.Y + 14 * S - scroll;
        for (int k = 0; k < i; k++) y += Step(rows[k]) * S;
        return new Box(Pane.X + 18 * S, y, Pane.W - 36 * S, (Step(rows[i]) - 2) * S);
    }

    Box Control(List<Row> rows, int i) { var r = RowBox(rows, i); return new Box(r.X + r.W * 0.48f, r.Y + 8 * S, r.W * 0.52f, 28 * S); }

    /// <summary>A choice's segmented control: wider when it has more options.</summary>
    Box ChoiceBox(List<Row> rows, int row, int options)
    {
        var ctl = Control(rows, row);
        float w = MathF.Min(ctl.W, MathF.Max(140, options * 64) * S);
        return new Box(ctl.Right - w, ctl.Y, w, 30 * S);
    }

    /// <summary>A row is on screen (and can be clicked) only inside the page, not scrolled out of it.</summary>
    bool OnPage(Box row) => row.Y >= Pane.Y - 2 * S && row.Bottom <= Pane.Bottom + 2 * S;

    string[] SectionNames => [Strings.SecDock, Strings.SecDesktop, Strings.SecTime, Strings.SecGeneral];

    List<Row> Rows() => section switch
    {
        Section.Dock => DockRows(),
        Section.Desktop => DesktopRows(),
        // The time and the figures beside it, and the weather in the time's panel.
        Section.Time =>
        [
            new ChoiceRow(Strings.SetStatusPlace, Strings.SetStatusPlaceHint, Strings.StatusPlaces, () => C.Appearance.StatusPlace == "dock" ? 0 : 1, i => { C.Appearance.StatusPlace = i == 0 ? "dock" : "free"; Ctx.SetPanel(null); }),
            // the ring is the Dock's own (and the soft style's time is always a plain button)
            .. (C.Appearance.StatusPlace == "dock" && C.Dock.Style != "soft"
                ? new Row[] { new ChoiceRow(Strings.SetClockFace, Strings.SetClockFaceHint, Strings.ClockFaces, () => C.Appearance.ClockFace == "ring" ? 1 : 0, i => C.Appearance.ClockFace = i == 1 ? "ring" : "digital") }
                : []),
            new ToggleRow(Strings.Set24h, Strings.Set24hHint, () => C.Appearance.Clock24h, v => C.Appearance.Clock24h = v),
            new ToggleRow(Strings.SetStats, Strings.SetStatsHint, () => C.Appearance.ShowStats, v => C.Appearance.ShowStats = v),
            new SliderRow(Strings.SetBarTint, Strings.SetBarTintHint, 0, 1, () => C.Appearance.BarTint, v => C.Appearance.BarTint = v, v => $"{v * 100:0}%"),
            new ChoiceRow(Strings.SetUnit, Strings.SetUnitHint, ["°F", "°C"], () => C.Weather.Unit == "C" ? 1 : 0, i => { C.Weather.Unit = i == 1 ? "C" : "F"; Ctx.Weather.Refresh(); }),
            new ToggleRow(Strings.SetAutoLocation, Strings.SetAutoLocationHint, () => C.Weather.Auto, v => { C.Weather.Auto = v; C.Weather.Selected = 0; Ctx.Weather.Refresh(); }),
        ],
        _ => GeneralRows(),
    };

    /// <summary>
    /// The desktop's folders: where they are and how they open only while they're on; moving them back to
    /// the top left only while they're on the desktop (not in the Dock), and only once they've been moved.
    /// </summary>
    List<Row> DesktopRows()
    {
        var d = C.Desktop;
        var rows = new List<Row> { new ToggleRow(Strings.SetDesktopGroups, Strings.SetDesktopGroupsHint, () => d.Enabled, v => d.Enabled = v) };
        if (d.Enabled)
        {
            rows.Add(new ChoiceRow(Strings.SetFolderPlace, Strings.SetFolderPlaceHint, Strings.FolderPlaces, () => d.Place == "desktop" ? 1 : 0, i => d.Place = i == 1 ? "desktop" : "dock"));
            if (d.Place == "desktop")
                rows.Add(new ButtonRow(Strings.SetDesktopHome, Strings.SetDesktopHomeHint, Strings.DesktopToCorner, () => { d.X = 0; d.Y = 0; Changed(true); }, () => d.X != 0 || d.Y != 0));
            rows.Add(new SliderRow(Strings.SetHoverOpen, Strings.SetHoverOpenHint, 0.2f, 2, () => d.HoverSeconds, v => d.HoverSeconds = Snap(v, 0.1f), v => $"{v:0.0} s"));
            rows.Add(new SliderRow(Strings.SetLevels, Strings.SetLevelsHint, 2, 5, () => d.Levels, v => d.Levels = (int)MathF.Round(v), v => $"{MathF.Round(v):0}"));
        }
        rows.Add(new ToggleRow(Strings.SetHideIcons, Strings.SetHideIconsHint, () => d.HideIcons, v => d.HideIcons = v));
        return rows;
    }

    /// <summary>
    /// Everything about the Dock on one page: its style (and only what the chosen style has of its own: the
    /// line's distance, the tank's height, the glass's clarity and reflections, the animals), then its size
    /// and place, then what's in it.
    /// </summary>
    List<Row> DockRows()
    {
        var d = C.Dock;
        var rows = new List<Row>
        {
            new HeaderRow(Strings.HeadStyle),
            new ChoiceRow(Strings.SetDockStyle, Strings.SetDockStyleHint, Strings.DockStyleNames, () => Math.Max(0, Array.IndexOf(Dock.Styles, d.Style)), i => { d.Style = Dock.Styles[i]; Dirty = true; }),
        };
        // Each style's look is fixed; only what a style has of its own can be set.
        switch (d.Style)
        {
            case "line":
                rows.Add(new SliderRow(Strings.SetShelfGap, Strings.SetShelfGapHint, 0, 80, () => d.ShelfGap, v => d.ShelfGap = v, v => $"{v:0} px"));
                break;
            case "aquarium":
                rows.Add(new SliderRow(Strings.SetTankHeight, Strings.SetTankHeightHint, 0, 240, () => d.TankHeight, v => d.TankHeight = v, v => $"{v:0} px"));
                break;
            case "soft":
                rows.Add(new ChoiceRow(Strings.SetSoftBar, Strings.SetSoftBarHint, Strings.SoftBarNames, () => d.SoftBar ? 0 : 1, i => d.SoftBar = i == 0));
                rows.Add(new ChoiceRow(Strings.SetSoftTone, Strings.SetSoftToneHint, Strings.SoftTones, () => SoftUI.ToneIndex(d.SoftTone), i => d.SoftTone = SoftUI.Tones[i]));
                rows.Add(new SliderRow(Strings.SetSoftLight, Strings.SetSoftLightHint, 0, 1, () => d.SoftLight, v => d.SoftLight = v, v => $"{v * 100:0}%"));
                rows.Add(new SliderRow(Strings.SetSoftClear, Strings.SetSoftClearHint, 0, 0.8f, () => d.SoftClear, v => d.SoftClear = v, v => $"{v * 100:0}%"));
                rows.Add(new SliderRow(Strings.SetSoftDepth, Strings.SetSoftDepthHint, 0, 1.5f, () => d.SoftDepth, v => d.SoftDepth = v, v => $"{v * 100:0}%"));
                rows.Add(new SliderRow(Strings.SetSoftRound, Strings.SetSoftRoundHint, 0, 1, () => d.SoftRound, v => d.SoftRound = v, v => $"{v * 100:0}%"));
                break;
        }
        if (d.Style != "soft")   // every style but the soft one is glass (and so are its panels)
        {
            rows.Add(new SliderRow(Strings.SetClarity, Strings.SetClarityHint, 0, 1, () => C.Appearance.Clarity, v => C.Appearance.Clarity = v, v => $"{v * 100:0}%"));
            rows.Add(new SliderRow(Strings.SetReflection, Strings.SetReflectionHint, 0, 2.5f, () => C.Appearance.Reflection, v => C.Appearance.Reflection = v, v => $"{v:0.00}"));
        }
        if (d.Style != "aquarium")   // the animals don't live in the aquarium
        {
            rows.Add(new ChoiceRow(Strings.SetCritter, Strings.SetCritterHint, Strings.CritterNames, () => Math.Max(0, Array.IndexOf(Critters, d.Critter)), i => { d.Critter = Critters[i]; Dirty = true; }));
            if (d.Critter != "none")
            {
                rows.Add(new ChoiceRow(Strings.SetCritterAction, Strings.SetCritterActionHint, Strings.CritterActionNames, () => Math.Max(0, Array.IndexOf(CritterActions, d.CritterAction)), i => d.CritterAction = CritterActions[i]));
                rows.Add(new SliderRow(Strings.SetCritterSize, Strings.SetCritterSizeHint, 40, 150, () => d.CritterSize, v => d.CritterSize = v, v => $"{v:0}%"));
            }
        }
        rows.AddRange(TextRows(d));
        rows.AddRange(
        [
            new HeaderRow(Strings.HeadSize),
            new SliderRow(Strings.SetIconSize, Strings.SetIconSizeHint, 24, 160, () => d.IconSize, v => d.IconSize = v, v => $"{v:0} px"),
            new SliderRow(Strings.SetMagnify, Strings.SetMagnifyHint, 1, 3, () => d.Magnify, v => d.Magnify = v, v => $"{v:0.00}×"),
            new SliderRow(Strings.SetMagnifyRange, Strings.SetMagnifyRangeHint, 1, 8, () => d.MagnifyRange, v => d.MagnifyRange = v, Strings.IconWidths),
            new SliderRow(Strings.SetGap, Strings.SetGapHint, 0, 64, () => d.Gap, v => d.Gap = v, v => $"{v:0} px"),
            .. SizeRows(d),
            // Up to the top of the screen; past a little way up the Dock floats over windows instead of keeping room.
            new SliderRow(Strings.SetBottom, Strings.SetBottomHint, 0, MathF.Max(120, MathF.Floor(Ctx.Height / S - 150)), () => d.BottomMargin, v => d.BottomMargin = v, v => $"{v:0} px"),
            new HeaderRow(Strings.HeadIcons),
            new ToggleRow(Strings.SetSystemIcons, Strings.SetSystemIconsHint, () => d.SystemIcons, v => d.SystemIcons = v),
            new ToggleRow(Strings.SetLabels, Strings.SetLabelsHint, () => d.Labels, v => d.Labels = v),
            new ToggleRow(Strings.SetTrayLine, Strings.SetTrayLineHint, () => d.TrayLine, v => d.TrayLine = v),
            new ToggleRow(Strings.SetDockBounce, Strings.SetDockBounceHint, () => d.Bounce, v => d.Bounce = v),
            new ToggleRow(Strings.SetLaunchers, Strings.SetLaunchersHint, () => d.LaunchSection, v => d.LaunchSection = v),
        ]);
        return rows;
    }

    /// <summary>The color of the Dock's text (and, for a color of their own, its hue and shade), and how opaque it is.</summary>
    IEnumerable<Row> TextRows(DockSettings d)
    {
        yield return new HeaderRow(Strings.HeadText);
        yield return new SwatchRow(Strings.SetTextColor, Strings.SetTextColorHint, () => TextColors.Index(d.TextColor), i => d.TextColor = TextColors.Choices[i]);
        if (d.TextColor == "custom")
        {
            yield return new SliderRow(Strings.SetTextHue, null, 0, 360, () => d.TextHue, v => d.TextHue = v, v => $"{v:0}°", v => TextColors.Custom(v, 0.5f));
            yield return new SliderRow(Strings.SetTextShade, null, 0, 1, () => d.TextShade, v => d.TextShade = v, v => $"{v * 100:0}%", v => TextColors.Custom(d.TextHue, v));
        }
        yield return new SliderRow(Strings.SetTextOpacity, Strings.SetTextOpacityHint, 0.2f, 1, () => d.TextOpacity, v => d.TextOpacity = v, v => $"{v * 100:0}%");
    }

    /// <summary>The Dock's width when the style has something spanning it, its height and the icons' height in it when it has a slab.</summary>
    IEnumerable<Row> SizeRows(DockSettings d)
    {
        if (Dock.HasWidth(d.Style))
            yield return new SliderRow(Strings.SetDockWidth, Strings.SetDockWidthHint, 0, MathF.Floor(Ctx.Width / S), () => d.Width, v => d.Width = v, v => v < 1 ? Strings.Auto : $"{v:0} px");
        if (!Dock.HasBody(d.Style)) yield break;
        yield return new SliderRow(Strings.SetDockTall, Strings.SetDockTallHint, 0, 400, () => d.Height, v => d.Height = v, v => v < 1 ? Strings.Auto : $"{v:0} px");
        yield return new SliderRow(Strings.SetIconRise, Strings.SetIconRiseHint, 0, 300, () => d.IconRise, v => d.IconRise = v, v => $"{v:0} px");
    }

    /// <summary>The size of everything, the Dynamic Island, the system (taskbar, starting with Windows, language), and what GlassDock is.</summary>
    List<Row> GeneralRows() =>
    [
        new HeaderRow(Strings.SecAppearance),
        new SliderRow(Strings.SetScale, Strings.SetScaleHint, 0.75f, 1.75f, () => C.Appearance.Scale, v => C.Appearance.Scale = v, v => $"{v * 100:0}%"),
        new HeaderRow(Strings.HeadIsland),
        new ToggleRow(Strings.SetIsland, Strings.SetIslandHint, () => C.Appearance.Island, v => C.Appearance.Island = v),
        .. IslandRows(),
        new HeaderRow(Strings.SecSystem),
        new ToggleRow(Strings.SetHideTaskbar, Strings.SetHideTaskbarHint, () => C.HideTaskbar, v => C.HideTaskbar = v),
        .. AutostartRows(),
        new ToggleRow(Strings.SetRunAsAdmin, Strings.SetRunAsAdminHint, () => C.RunAsAdmin && AdminMode.Elevated, SetRunAsAdmin),
        .. LanguageRows(),
        new HeaderRow(Strings.SecAbout),
        new ButtonRow(Strings.AboutTitle, Strings.AboutHint, Strings.OpenHomepage, () => AppLauncher.Open("https://github.com/kkssddss/GlassDock")),
        new ButtonRow(Strings.AboutProblem, Strings.AboutProblemHint, Strings.OpenFolder, () => AppLauncher.Open(Log.Dir)),
    ];

    /// <summary>The island's own settings, only while it's on; back to the middle only once it's been moved.</summary>
    IEnumerable<Row> IslandRows()
    {
        var a = C.Appearance;
        if (!a.Island) yield break;
        yield return new ToggleRow(Strings.SetIslandAlways, Strings.SetIslandAlwaysHint, () => a.IslandAlways, v => a.IslandAlways = v);
        yield return new ButtonRow(Strings.SetIslandHome, Strings.SetIslandHomeHint, Strings.IslandToCenter, () => { a.IslandX = 0; a.IslandY = 0; Changed(true); }, () => a.IslandX != 0 || a.IslandY != 0);
    }

    static float Snap(float v, float step) => MathF.Round(v / step) * step;

    /// <summary>Starting with Windows, unless GlassDock runs as administrator (then its task starts it at sign-in).</summary>
    IEnumerable<Row> AutostartRows()
    {
        if (C.RunAsAdmin) yield break;
        yield return new ToggleRow(Strings.SetAutostart, Strings.SetAutostartHint, () => Autostart.Enabled, v => Autostart.Enabled = v);
    }

    /// <summary>
    /// On: Windows asks once, then GlassDock starts again with administrator rights (see AdminMode); said no,
    /// nothing changes. Off: the task goes and GlassDock starts again without them.
    /// </summary>
    void SetRunAsAdmin(bool on)
    {
        string exe = Environment.ProcessPath!;
        C.RunAsAdmin = on;
        Ctx.Store.Save();
        if (on)
        {
            if (AdminMode.Elevated) AdminMode.Setup(exe, run: false);   // already: only the task is made
            else if (!AdminMode.RequestOn(exe)) { C.RunAsAdmin = false; Ctx.Store.Save(); }
            return;
        }
        if (AdminMode.Elevated) { AdminMode.TurnOff(exe); Ctx.Quit(); }
    }

    /// <summary>The language, when there's more than English to choose from; changing it starts GlassDock again in it.</summary>
    IEnumerable<Row> LanguageRows()
    {
        if (!Strings.HasChinese) yield break;
        yield return new ChoiceRow(Strings.SetLanguage, Strings.SetLanguageHint, Strings.LanguageNames,
            () => Math.Max(0, Array.IndexOf(Languages, C.Language)),
            i =>
            {
                if (C.Language == Languages[i]) return;
                C.Language = Languages[i];
                Ctx.Store.Save();
                Ctx.Restart();
            });
    }

    static readonly string[] Languages = ["auto", "zh", "en"];
    static readonly string[] Critters = ["all", "king", "penguin", "yeti", "bigyeti", "none"];
    static readonly string[] CritterActions = ["mix", "walk", "roll", "dance"];

    // ---------- drawing ----------

    float P => Math.Clamp(progress.Value, 0, 1);

    public override void CollectGlass(List<GlassShape> shapes)
    {
        var f = Animated(Frame);
        shapes.Add(GlassShape.Create(f.X, f.Y, f.W, f.H, 28 * S, GlassStyle.Panel(S) with { Tint = new Vector4(0.06f, 0.07f, 0.12f, 0.16f), ShadowOpacity = 0.35f, ShadowSize = 40 * S }));
        if (Ctx.Soft) return;   // the soft style's sidebar is pressed into the window (see Draw)
        var sb = Animated(Sidebar);
        shapes.Add(GlassShape.Create(sb.X, sb.Y, sb.W, sb.H, 18 * S, GlassStyle.Clear(S) with { ShadowOpacity = 0.05f, Tint = new Vector4(1, 1, 1, 0.04f), Legibility = 1 }));
    }

    Box Animated(Box b)
    {
        float k = 0.94f + 0.06f * P;
        var f = Frame;
        return new Box(f.CenterX + (b.X - f.CenterX) * k, f.CenterY + (b.Y - f.CenterY) * k + (1 - P) * 20 * S, b.W * k, b.H * k);
    }

    public override void Draw(Canvas c)
    {
        var saved = c.Context.Transform;
        float k = 0.94f + 0.06f * P;
        var center = new Vector2(Frame.CenterX, Frame.CenterY);
        c.Context.Transform = Matrix3x2.CreateTranslation(-center) * Matrix3x2.CreateScale(k) * Matrix3x2.CreateTranslation(center + new Vector2(0, (1 - P) * 20 * S)) * saved;
        c.Opacity = P;
        c.DarkInk = Ink.IsLight(GlassBrightness(Frame, 0.16f));   // dark text when the glass is light behind

        var f = Frame;
        c.Text(Strings.SettingsTitle, f.X + 24 * S, f.Y + 10 * S, f.W - 100 * S, 36 * S, 16 * S, Ink.Primary, FontWeight.SemiBold);
        var cb = CloseBox;
        c.FillCircle(cb.CenterX, cb.CenterY, cb.W / 2, hoverClose ? new Color4(1, 0.35f, 0.33f, 0.95f) : Ink.Fill);
        c.Line(new Vector2(cb.CenterX - 5 * S, cb.CenterY - 5 * S), new Vector2(cb.CenterX + 5 * S, cb.CenterY + 5 * S), Ink.Primary, 1.6f * S);
        c.Line(new Vector2(cb.CenterX + 5 * S, cb.CenterY - 5 * S), new Vector2(cb.CenterX - 5 * S, cb.CenterY + 5 * S), Ink.Primary, 1.6f * S);

        var names = SectionNames;
        if (Ctx.Soft) SoftUI.Groove(c, new Vector2(Sidebar.Right + 6 * S, Sidebar.Y + 8 * S), new Vector2(Sidebar.Right + 6 * S, Sidebar.Bottom - 8 * S), S);
        for (int i = 0; i < names.Length; i++)
        {
            var b = SectionBox(i);
            if (i == (int)section && Ctx.Soft) SoftUI.Raised(c, b, 10 * S, 3 * S, 7 * S);
            else if (i == (int)section) c.FillRoundRect(b.X, b.Y, b.W, b.H, 10 * S, new Color4(1, 1, 1, 0.22f));
            else if (i == hoverSection) c.FillRoundRect(b.X, b.Y, b.W, b.H, 10 * S, new Color4(1, 1, 1, 0.1f));
            c.Text(names[i], b.X + 14 * S, b.Y, b.W - 20 * S, b.H, 13.5f * S, Ink.Primary, i == (int)section ? FontWeight.SemiBold : FontWeight.Normal);
        }

        var rows = Rows();
        scroll = Math.Clamp(scroll, 0, MaxScroll(rows));   // a page can get shorter (a switch hides rows)
        var pane = Pane;
        c.Context.PushAxisAlignedClip(new Vortice.RawRectF(pane.X, pane.Y, pane.Right, pane.Bottom), AntialiasMode.Aliased);
        for (int i = 0; i < rows.Count; i++)
        {
            var r = RowBox(rows, i);
            if (r.Bottom < pane.Y || r.Y > pane.Bottom) continue;
            var row = rows[i];
            if (row is HeaderRow)
            {
                c.Text(row.Label, r.X, r.Y + 10 * S, r.W, 20 * S, 12 * S, Ink.Secondary, FontWeight.SemiBold);
                c.Line(new Vector2(r.X, r.Bottom - 3 * S), new Vector2(r.Right, r.Bottom - 3 * S), new Color4(1, 1, 1, 0.14f), 1 * S);
                continue;
            }
            c.Text(row.Label, r.X, r.Y + 6 * S, r.W * 0.46f, 22 * S, 13.5f * S, Ink.Primary);
            if (row.Hint is not null)
                c.Text(row.Hint, r.X, r.Y + 28 * S, row is ButtonRow ? r.W * 0.6f : r.W * 0.46f, 18 * S, 11 * S, Ink.Secondary);
            var ctl = Control(rows, i);
            switch (row)
            {
                case SliderRow s:
                {
                    var track = new Box(ctl.X, ctl.Y + 6 * S, ctl.W - 70 * S, 16 * S);
                    float value = (s.Get() - s.Min) / (s.Max - s.Min);
                    if (s.Paint is { } paint) ColorTrack(c, track, value, t => paint(s.Min + t * (s.Max - s.Min)));
                    else Widgets.ThinSlider(c, track, value);
                    c.Text(s.Format(s.Get()), ctl.Right - 62 * S, ctl.Y, 62 * S, ctl.H, 12.5f * S, Ink.Primary, align: TextAlignment.Trailing);
                    break;
                }
                case ToggleRow t:
                    if (Ctx.Soft) Widgets.SoftSwitch(c, new Box(ctl.Right - 52 * S, ctl.Y, 52 * S, 30 * S), t.Get());
                    else Switch(c, new Box(ctl.Right - 52 * S, ctl.Y, 52 * S, 30 * S), t.Get());
                    break;
                case ChoiceRow ch:
                    Widgets.Segmented(c, ChoiceBox(rows, i, ch.Options.Length), ch.Options, ch.Get(), S);
                    break;
                case SwatchRow sw:
                {
                    int chosen = sw.Get();
                    for (int sk = 0; sk < TextColors.Choices.Length; sk++) Swatch(c, SwatchBox(ctl, sk), sk, sk == chosen);
                    break;
                }
                case ButtonRow btn:
                {
                    var b = new Box(ctl.Right - 150 * S, ctl.Y, 150 * S, 30 * S);
                    bool can = btn.Enabled, down = can && pressedRow == i && hover.row == i;
                    float opacity = c.Opacity;
                    if (!can) c.Opacity = opacity * 0.4f;   // nothing to do now: greyed out
                    if (Ctx.Soft) Widgets.SoftButton(c, b, btn.Button, down, S);
                    else
                    {
                        var fill = down ? new Color4(1, 1, 1, 0.36f) : can && hover.row == i ? new Color4(1, 1, 1, 0.26f) : Ink.Fill;
                        c.FillRoundRect(b.X, b.Y, b.W, b.H, b.H / 2, fill);
                        c.Text(btn.Button, b.X, b.Y, b.W, b.H, 12.5f * S, Ink.Primary, align: TextAlignment.Center);
                    }
                    c.Opacity = opacity;
                    break;
                }
            }
        }
        c.Context.PopAxisAlignedClip();

        // A thin bar at the page's right edge when it scrolls: how much there is and where this is.
        float max = MaxScroll(rows);
        if (max > 0)
        {
            float track = pane.H - 16 * S, thumb = MathF.Max(30 * S, track * pane.H / PageHeight(rows));
            float y = pane.Y + 8 * S + (track - thumb) * scroll / max;
            c.FillRoundRect(pane.Right - 7 * S, y, 3 * S, thumb, 1.5f * S, new Color4(1, 1, 1, 0.35f));
        }

        c.DarkInk = false;
        c.Opacity = 1;
        c.Context.Transform = saved;
    }

    /// <summary>Swatch k of a swatch row, right-aligned in its control's place.</summary>
    Box SwatchBox(Box ctl, int k)
    {
        float pitch = 28 * S, d = 20 * S, x0 = ctl.Right - TextColors.Choices.Length * pitch;
        return new Box(x0 + k * pitch + (pitch - d) / 2, ctl.Y + 15 * S - d / 2, d, d);
    }

    /// <summary>
    /// One swatch: automatic half white, half dark; see-through a checkerboard; the user's own a ring of every
    /// hue round the color they made; the fixed colors plain. The chosen one has a ring round it.
    /// </summary>
    void Swatch(Canvas c, Box b, int k, bool chosen)
    {
        float r = b.W / 2;
        var o = new System.Numerics.Vector2(b.CenterX, b.CenterY);
        var rim = new Color4(0, 0, 0, 0.22f);
        if (chosen) c.StrokeRoundRect(b.X - 4 * S, b.Y - 4 * S, b.W + 8 * S, b.H + 8 * S, r + 4 * S, Ctx.Soft ? SoftUI.Accent : new Color4(1, 1, 1, 0.95f), 2 * S);
        switch (TextColors.Choices[k])
        {
            case "auto":
                c.FillCircle(o.X, o.Y, r, new Color4(1, 1, 1, 1));
                c.Context.PushAxisAlignedClip(new Vortice.RawRectF(o.X, b.Y - 1, b.Right + 1, b.Bottom + 1), AntialiasMode.Aliased);
                c.FillCircle(o.X, o.Y, r, new Color4(0.11f, 0.11f, 0.13f, 1));
                c.Context.PopAxisAlignedClip();
                break;
            case "clear":
            {
                using var shape = c.RoundedShape(b.X, b.Y, b.W, b.H, r);
                c.PushClip(shape);
                c.FillCircle(o.X, o.Y, r, new Color4(0.97f, 0.97f, 0.97f, 1));
                float cell = b.W / 4;
                for (int y = 0; y < 4; y++)
                    for (int x = (y % 2); x < 4; x += 2)
                        c.FillRoundRect(b.X + x * cell, b.Y + y * cell, cell, cell, 0, new Color4(0.74f, 0.75f, 0.78f, 1));
                c.PopClip();
                break;
            }
            case "custom":
                for (int w = 0; w < 24; w++)   // a ring of every hue
                {
                    float a0 = w / 24f * MathF.Tau, a1 = (w + 1.2f) / 24f * MathF.Tau;
                    c.FillPolygon([o, o + r * new System.Numerics.Vector2(MathF.Cos(a0), MathF.Sin(a0)), o + r * new System.Numerics.Vector2(MathF.Cos(a1), MathF.Sin(a1))], TextColors.Hsl(w * 15, 0.85f, 0.55f));
                }
                c.FillCircle(o.X, o.Y, r * 0.5f, TextColors.Swatch(C.Dock, k));
                break;
            default:
                c.FillCircle(o.X, o.Y, r, TextColors.Swatch(C.Dock, k));
                break;
        }
        c.StrokeRoundRect(b.X, b.Y, b.W, b.H, r, rim, 1 * S);
    }

    /// <summary>A slider whose track shows the colors it picks from, its knob filled with the one picked.</summary>
    void ColorTrack(Canvas c, Box b, float value, Func<float, Color4> paint)
    {
        float h = 8 * S, y = b.CenterY - h / 2;
        using (var shape = c.RoundedShape(b.X, y, b.W, h, h / 2))
        {
            c.PushClip(shape);
            const int steps = 48;
            float w = b.W / steps;
            for (int k = 0; k < steps; k++) c.FillRoundRect(b.X + k * w, y, w + 1, h, 0, paint((k + 0.5f) / steps));
            c.PopClip();
        }
        float x = b.X + Math.Clamp(value, 0, 1) * b.W, knob = 9 * S;
        c.SoftShadow(x, b.CenterY + 2 * S, knob * 1.1f, knob * 0.8f, 0.3f);
        c.FillCircle(x, b.CenterY, knob, new Color4(1, 1, 1, 1));
        c.FillCircle(x, b.CenterY, knob - 3 * S, paint(Math.Clamp(value, 0, 1)));
    }

    void Switch(Canvas c, Box b, bool on)
    {
        c.FillRoundRect(b.X, b.Y, b.W, b.H, b.H / 2, on ? Ink.Green : new Color4(1, 1, 1, 0.18f));
        float r = b.H / 2 - 3 * S;
        float x = on ? b.Right - b.H / 2 : b.X + b.H / 2;
        c.SoftShadow(x, b.CenterY + 2 * S, r * 1.1f, r * 0.8f, 0.25f);
        c.FillCircle(x, b.CenterY, r, Ink.Primary);
    }

    // ---------- input ----------

    public override bool Tick(float dt)
    {
        bool movingNow = progress.Step(dt);
        if (pendingSave && (saveTimer -= dt) <= 0) Save();
        return movingNow;
    }

    void Changed(bool full)
    {
        pendingSave = true;
        saveTimer = 0.4f;
        Ctx.ApplySettings(full);
        Dirty = true;
    }

    void Save()
    {
        pendingSave = false;
        Ctx.Store.Save();
    }

    int RowAt(List<Row> rows, Vector2 p)
    {
        if (!Pane.Contains(p)) return -1;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i] is HeaderRow || !OnPage(RowBox(rows, i))) continue;
            if (Control(rows, i).Inflate(6 * S).Contains(p) || (rows[i] is ToggleRow && RowBox(rows, i).Contains(p))) return i;
        }
        return -1;
    }

    public override void OnPointerMove(Vector2 p)
    {
        if (moving) { offset += p - moveStart; moveStart = p; Dirty = true; return; }
        if (dragRow >= 0) { SetSlider(dragRow, p); return; }
        int row = RowAt(Rows(), p);
        int sec = -1;
        for (int i = 0; i < SectionNames.Length; i++) if (SectionBox(i).Contains(p)) sec = i;
        bool close = CloseBox.Contains(p);
        if (row != hover.row || sec != hoverSection || close != hoverClose) { hover = (row, 0); hoverSection = sec; hoverClose = close; Dirty = true; }
    }

    public override void OnCaptureLost()
    {
        if (pressedRow >= 0) { pressedRow = -1; Dirty = true; }
    }

    public override void OnPointerLeave()
    {
        hover = (-1, 0);
        hoverSection = -1;
        hoverClose = false;
        Dirty = true;
    }

    public override void OnWheel(Vector2 p, int delta)
    {
        if (!Pane.Contains(p) || dragRow >= 0) return;
        float next = Math.Clamp(scroll - delta / 120f * 60 * S, 0, MaxScroll(Rows()));
        if (next == scroll) return;
        scroll = next;
        hover = (RowAt(Rows(), p), 0);
        Dirty = true;
    }

    public override bool OnPointerDown(Vector2 p)
    {
        if (TitleBar.Contains(p)) { moving = true; moveStart = p; return true; }
        var rows = Rows();
        int row = RowAt(rows, p);
        if (row >= 0 && rows[row] is SliderRow) { dragRow = row; SetSlider(row, p); return true; }
        if (row >= 0 && rows[row] is ButtonRow { Enabled: true }) { pressedRow = row; Dirty = true; return true; }   // drawn pressed in while held
        return false;
    }

    void SetSlider(int row, Vector2 p)
    {
        var rows = Rows();
        if (row >= rows.Count || rows[row] is not SliderRow s) return;
        var ctl = Control(rows, row);
        var track = new Box(ctl.X, ctl.Y, ctl.W - 70 * S, ctl.H);
        s.Set(s.Min + Widgets.ValueAt(track, p) * (s.Max - s.Min));
        Changed(false);
    }

    public override void OnPointerUp(Vector2 p)
    {
        if (moving) { moving = false; return; }
        if (dragRow >= 0) { dragRow = -1; Changed(true); return; }
        int held = pressedRow;
        if (held >= 0) { pressedRow = -1; Dirty = true; }
        if (CloseBox.Contains(p)) { Close(); return; }
        for (int i = 0; i < SectionNames.Length; i++)
            if (SectionBox(i).Contains(p)) { ShowSection(i); return; }
        var rows = Rows();
        int row = RowAt(rows, p);
        if (row < 0) return;
        switch (rows[row])
        {
            case ToggleRow t: t.Set(!t.Get()); Changed(true); break;
            case ChoiceRow ch:
            {
                var b = ChoiceBox(rows, row, ch.Options.Length);
                int i = (int)MathF.Floor((p.X - b.X) / (b.W / ch.Options.Length));
                if (i >= 0 && i < ch.Options.Length) { ch.Set(i); Changed(true); }
                break;
            }
            case ButtonRow btn when btn.Enabled && (held < 0 || held == row): btn.Click(); Dirty = true; break;
            case SwatchRow sw:
            {
                var ctl = Control(rows, row);
                for (int k = 0; k < TextColors.Choices.Length; k++)
                    if (SwatchBox(ctl, k).Inflate(4 * S).Contains(p)) { sw.Set(k); Changed(true); break; }
                break;
            }
        }
    }
}
