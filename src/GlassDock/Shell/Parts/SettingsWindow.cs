using System.Numerics;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// The Settings window: sections on the left, sliders and switches on the right.
/// Every change applies immediately (drag the icon size slider and watch the Dock)
/// and is saved to config.json. Drag the title area to move it; × or Esc closes it.
/// </summary>
public sealed class SettingsWindow : ShellPart
{
    /// <summary>The pages, in the order of the sidebar (see <see cref="ShowSection"/>; <see cref="Page"/> names them for other parts).</summary>
    enum Section { Appearance, DockStyle, DockSize, DockIcons, TimeStatus, Desktop, System, About }

    /// <summary>The pages other parts open: the Dock's style (the Dock controls icon), its size and place, the desktop.</summary>
    public static class Page
    {
        public const int DockStyle = (int)Section.DockStyle, DockSize = (int)Section.DockSize, TimeStatus = (int)Section.TimeStatus, Desktop = (int)Section.Desktop;
    }

    abstract record Row(string Label, string? Hint);
    sealed record SliderRow(string Label, string? Hint, float Min, float Max, Func<float> Get, Action<float> Set, Func<float, string> Format) : Row(Label, Hint);
    sealed record ToggleRow(string Label, string? Hint, Func<bool> Get, Action<bool> Set) : Row(Label, Hint);
    sealed record ChoiceRow(string Label, string? Hint, string[] Options, Func<int> Get, Action<int> Set) : Row(Label, Hint);
    sealed record ButtonRow(string Label, string? Hint, string Button, Action Click) : Row(Label, Hint);

    Spring progress = new(0, 0.38f, 0.82f, 0.0005f);
    Section section;
    Vector2 offset;
    (int row, int sub) hover = (-1, 0);
    int dragRow = -1;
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
    /// <summary>For screenshots: pick the section to show.</summary>
    public void ShowSection(int index) { section = (Section)Math.Clamp(index, 0, SectionNames.Length - 1); Dirty = true; }
    public void Close() { progress.Target = 0; Dirty = true; if (pendingSave) Save(); }
    public int SectionIndex => (int)section;

    AppConfig C => Ctx.Config;

    // ---------- layout ----------

    float Wd => 760 * S;
    float Ht => 720 * S;
    Box Frame => new((Ctx.Width - Wd) / 2 + offset.X, (Ctx.Height - Ht) / 2 + offset.Y, Wd, Ht);
    public override Box Bounds => Frame.Inflate(34 * S);
    Box Sidebar => new(Frame.X + 12 * S, Frame.Y + 56 * S, 176 * S, Frame.H - 68 * S);
    Box Pane => new(Sidebar.Right + 12 * S, Frame.Y + 56 * S, Frame.Right - Sidebar.Right - 24 * S, Frame.H - 68 * S);
    Box TitleBar => new(Frame.X, Frame.Y, Frame.W - 50 * S, 48 * S);
    Box CloseBox => new(Frame.Right - 42 * S, Frame.Y + 12 * S, 26 * S, 26 * S);
    Box SectionBox(int i) => new(Sidebar.X + 8 * S, Sidebar.Y + 10 * S + i * 40 * S, Sidebar.W - 16 * S, 34 * S);
    Box RowBox(int i) => new(Pane.X + 18 * S, Pane.Y + 14 * S + i * 50 * S, Pane.W - 36 * S, 48 * S);
    Box Control(int i) { var r = RowBox(i); return new Box(r.X + r.W * 0.48f, r.Y + 8 * S, r.W * 0.52f, 28 * S); }

    string[] SectionNames => [Strings.SecAppearance, Strings.SecDockStyle, Strings.SecDockSize, Strings.SecDockIcons, Strings.SecTimeStatus, Strings.SecDesktop, Strings.SecSystem, Strings.SecAbout];

    /// <summary>
    /// The Dock's style (what the Dock's own controls icon opens): glass, ice or aquarium, then only what
    /// the chosen style has: the slab, the line and the animals for glass; the slab, the snowy ground or
    /// the band of ice and the animals for ice; how tall the tank is for the aquarium.
    /// </summary>
    List<Row> DockStyleRows()
    {
        var d = C.Dock;
        var rows = new List<Row>
        {
            new ChoiceRow(Strings.SetDockStyle, Strings.SetDockStyleHint, Strings.DockStyleNames, () => Math.Max(0, Array.IndexOf(DockStyles, d.Style)), i => { d.Style = DockStyles[i]; Dirty = true; }),
        };
        if (d.Style == "aquarium")
        {
            rows.Add(new SliderRow(Strings.SetTankHeight, Strings.SetTankHeightHint, 0, 240, () => d.TankHeight, v => d.TankHeight = v, v => $"{v:0} px"));
            return rows;
        }
        rows.Add(new ToggleRow(Strings.SetDockBackground, Strings.SetDockBackgroundHint, () => d.Background, v => { d.Background = v; Dirty = true; }));
        rows.Add(new ToggleRow(d.Style == "ice" ? Strings.SetSnowGround : Strings.SetDockShelf, d.Style == "ice" ? Strings.SetSnowGroundHint : Strings.SetDockShelfHint, () => d.Shelf, v => { d.Shelf = v; Dirty = true; }));
        if (d.Style == "ice" && d.Background)
            rows.Add(new SliderRow(Strings.SetIceGap, Strings.SetIceGapHint, 0, 80, () => d.IceGap, v => d.IceGap = v, v => $"{v:0} px"));
        if (d.Style != "ice" && d.Shelf)
            rows.Add(new SliderRow(Strings.SetShelfGap, Strings.SetShelfGapHint, 0, 80, () => d.ShelfGap, v => d.ShelfGap = v, v => $"{v:0} px"));
        rows.Add(new ChoiceRow(Strings.SetCritter, Strings.SetCritterHint, Strings.CritterNames, () => Math.Max(0, Array.IndexOf(Critters, d.Critter)), i => { d.Critter = Critters[i]; Dirty = true; }));
        if (d.Critter != "none")
        {
            rows.Add(new ChoiceRow(Strings.SetCritterAction, Strings.SetCritterActionHint, Strings.CritterActionNames, () => Math.Max(0, Array.IndexOf(CritterActions, d.CritterAction)), i => d.CritterAction = CritterActions[i]));
            rows.Add(new SliderRow(Strings.SetCritterSize, Strings.SetCritterSizeHint, 40, 150, () => d.CritterSize, v => d.CritterSize = v, v => $"{v:0}%"));
        }
        return rows;
    }

    List<Row> Rows() => section switch
    {
        Section.Appearance =>
        [
            new SliderRow(Strings.SetScale, Strings.SetScaleHint, 0.75f, 1.75f, () => C.Appearance.Scale, v => C.Appearance.Scale = v, v => $"{v * 100:0}%"),
            new SliderRow(Strings.SetClarity, Strings.SetClarityHint, 0, 1, () => C.Appearance.Clarity, v => C.Appearance.Clarity = v, v => $"{v * 100:0}%"),
            new SliderRow(Strings.SetReflection, Strings.SetReflectionHint, 0, 2.5f, () => C.Appearance.Reflection, v => C.Appearance.Reflection = v, v => $"{v:0.00}"),
        ],
        // How big the Dock is and where it sits.
        Section.DockSize =>
        [
            new SliderRow(Strings.SetIconSize, Strings.SetIconSizeHint, 24, 160, () => C.Dock.IconSize, v => C.Dock.IconSize = v, v => $"{v:0} px"),
            new SliderRow(Strings.SetMagnify, Strings.SetMagnifyHint, 1, 3, () => C.Dock.Magnify, v => C.Dock.Magnify = v, v => $"{v:0.00}×"),
            new SliderRow(Strings.SetMagnifyRange, Strings.SetMagnifyRangeHint, 1, 8, () => C.Dock.MagnifyRange, v => C.Dock.MagnifyRange = v, Strings.IconWidths),
            new SliderRow(Strings.SetGap, Strings.SetGapHint, 0, 64, () => C.Dock.Gap, v => C.Dock.Gap = v, v => $"{v:0} px"),
            new SliderRow(Strings.SetDockWidth, Strings.SetDockWidthHint, 0, MathF.Floor(Ctx.Width / S), () => C.Dock.Width, v => C.Dock.Width = v, v => v < 1 ? Strings.Auto : $"{v:0} px"),
            new SliderRow(Strings.SetDockTall, Strings.SetDockTallHint, 0, 400, () => C.Dock.Height, v => C.Dock.Height = v, v => v < 1 ? Strings.Auto : $"{v:0} px"),
            // Up to the top of the screen; past a little way up the Dock floats over windows instead of keeping room.
            new SliderRow(Strings.SetBottom, Strings.SetBottomHint, 0, MathF.Max(120, MathF.Floor(Ctx.Height / S - 150)), () => C.Dock.BottomMargin, v => C.Dock.BottomMargin = v, v => $"{v:0} px"),
        ],
        Section.DockStyle => DockStyleRows(),
        // What's in the Dock besides the apps, and how its icons behave.
        Section.DockIcons =>
        [
            new ToggleRow(Strings.SetSystemIcons, Strings.SetSystemIconsHint, () => C.Dock.SystemIcons, v => C.Dock.SystemIcons = v),
            new ToggleRow(Strings.SetLabels, Strings.SetLabelsHint, () => C.Dock.Labels, v => C.Dock.Labels = v),
            new ToggleRow(Strings.SetTrayLine, Strings.SetTrayLineHint, () => C.Dock.TrayLine, v => C.Dock.TrayLine = v),
            new ToggleRow(Strings.SetDockBounce, Strings.SetDockBounceHint, () => C.Dock.Bounce, v => C.Dock.Bounce = v),
            new ToggleRow(Strings.SetLaunchers, Strings.SetLaunchersHint, () => C.Dock.LaunchSection, v => C.Dock.LaunchSection = v),
        ],
        // The time and the figures beside it, the weather in the time's panel, and the Dynamic Island.
        Section.TimeStatus =>
        [
            new ChoiceRow(Strings.SetStatusPlace, Strings.SetStatusPlaceHint, Strings.StatusPlaces, () => C.Appearance.StatusPlace == "dock" ? 0 : 1, i => { C.Appearance.StatusPlace = i == 0 ? "dock" : "free"; Ctx.SetPanel(null); }),
            new ChoiceRow(Strings.SetClockFace, Strings.SetClockFaceHint, Strings.ClockFaces, () => C.Appearance.ClockFace == "digital" ? 1 : 0, i => C.Appearance.ClockFace = i == 1 ? "digital" : "ring"),
            new ToggleRow(Strings.Set24h, Strings.Set24hHint, () => C.Appearance.Clock24h, v => C.Appearance.Clock24h = v),
            new ToggleRow(Strings.SetStats, Strings.SetStatsHint, () => C.Appearance.ShowStats, v => C.Appearance.ShowStats = v),
            new SliderRow(Strings.SetBarTint, Strings.SetBarTintHint, 0, 1, () => C.Appearance.BarTint, v => C.Appearance.BarTint = v, v => $"{v * 100:0}%"),
            new ChoiceRow(Strings.SetUnit, Strings.SetUnitHint, ["°F", "°C"], () => C.Weather.Unit == "C" ? 1 : 0, i => { C.Weather.Unit = i == 1 ? "C" : "F"; Ctx.Weather.Refresh(); }),
            new ToggleRow(Strings.SetAutoLocation, Strings.SetAutoLocationHint, () => C.Weather.Auto, v => { C.Weather.Auto = v; C.Weather.Selected = 0; Ctx.Weather.Refresh(); }),
            new ToggleRow(Strings.SetIsland, Strings.SetIslandHint, () => C.Appearance.Island, v => C.Appearance.Island = v),
            new ToggleRow(Strings.SetIslandAlways, Strings.SetIslandAlwaysHint, () => C.Appearance.IslandAlways, v => C.Appearance.IslandAlways = v),
            new ButtonRow(Strings.SetIslandHome, Strings.SetIslandHomeHint, Strings.IslandToCenter, () => { C.Appearance.IslandX = 0; C.Appearance.IslandY = 0; Changed(true); }),
        ],
        Section.Desktop =>
        [
            new ToggleRow(Strings.SetDesktopGroups, Strings.SetDesktopGroupsHint, () => C.Desktop.Enabled, v => C.Desktop.Enabled = v),
            new ChoiceRow(Strings.SetFolderPlace, Strings.SetFolderPlaceHint, Strings.FolderPlaces, () => C.Desktop.Place == "desktop" ? 1 : 0, i => C.Desktop.Place = i == 1 ? "desktop" : "dock"),
            new ToggleRow(Strings.SetHideIcons, Strings.SetHideIconsHint, () => C.Desktop.HideIcons, v => C.Desktop.HideIcons = v),
            new SliderRow(Strings.SetHoverOpen, Strings.SetHoverOpenHint, 0.2f, 2, () => C.Desktop.HoverSeconds, v => C.Desktop.HoverSeconds = Snap(v, 0.1f), v => $"{v:0.0} s"),
            new SliderRow(Strings.SetLevels, Strings.SetLevelsHint, 2, 5, () => C.Desktop.Levels, v => C.Desktop.Levels = (int)MathF.Round(v), v => $"{MathF.Round(v):0}"),
            new ButtonRow(Strings.SetDesktopHome, Strings.SetDesktopHomeHint, Strings.DesktopToCorner, () => { C.Desktop.X = 0; C.Desktop.Y = 0; Changed(true); }),
        ],
        Section.System =>
        [
            new ToggleRow(Strings.SetHideTaskbar, Strings.SetHideTaskbarHint, () => C.HideTaskbar, v => C.HideTaskbar = v),
            new ToggleRow(Strings.SetAutostart, Strings.SetAutostartHint, () => Autostart.Enabled, v => Autostart.Enabled = v),
            .. LanguageRows(),
        ],
        _ =>
        [
            new ButtonRow(Strings.AboutText, ConfigStore.FilePath, Strings.OpenFile, () => AppLauncher.Open("notepad.exe", $"\"{ConfigStore.FilePath}\"")),
            new ButtonRow("", Log.Dir, Strings.OpenFolder, () => AppLauncher.Open(Log.Dir)),
        ],
    };

    static float Snap(float v, float step) => MathF.Round(v / step) * step;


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
    static readonly string[] DockStyles = ["glass", "ice", "aquarium"];
    static readonly string[] CritterActions = ["mix", "walk", "roll", "dance"];

    /// <summary>A choice's segmented control: wider when it has more options.</summary>
    Box ChoiceBox(int row, int options)
    {
        var ctl = Control(row);
        float w = MathF.Min(ctl.W, MathF.Max(140, options * 50) * S);
        return new Box(ctl.Right - w, ctl.Y, w, 30 * S);
    }

    // ---------- drawing ----------

    float P => Math.Clamp(progress.Value, 0, 1);

    public override void CollectGlass(List<GlassShape> shapes)
    {
        var f = Animated(Frame);
        shapes.Add(GlassShape.Create(f.X, f.Y, f.W, f.H, 28 * S, GlassStyle.Panel(S) with { Tint = new Vector4(0.06f, 0.07f, 0.12f, 0.16f), ShadowOpacity = 0.35f, ShadowSize = 40 * S }));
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
        for (int i = 0; i < names.Length; i++)
        {
            var b = SectionBox(i);
            if (i == (int)section) c.FillRoundRect(b.X, b.Y, b.W, b.H, 10 * S, new Color4(1, 1, 1, 0.22f));
            else if (i == hoverSection) c.FillRoundRect(b.X, b.Y, b.W, b.H, 10 * S, new Color4(1, 1, 1, 0.1f));
            c.Text(names[i], b.X + 14 * S, b.Y, b.W - 20 * S, b.H, 13.5f * S, Ink.Primary, i == (int)section ? FontWeight.SemiBold : FontWeight.Normal);
        }

        var rows = Rows();
        for (int i = 0; i < rows.Count; i++)
        {
            var r = RowBox(i);
            var row = rows[i];
            c.Text(row.Label, r.X, r.Y + 6 * S, r.W * 0.46f, 22 * S, 13.5f * S, Ink.Primary);
            if (row.Hint is not null)
                c.Text(row.Hint, r.X, r.Y + 28 * S, row is ButtonRow ? r.W * 0.6f : r.W * 0.46f, 18 * S, 11 * S, Ink.Secondary);
            var ctl = Control(i);
            switch (row)
            {
                case SliderRow s:
                {
                    var track = new Box(ctl.X, ctl.Y + 6 * S, ctl.W - 70 * S, 16 * S);
                    Widgets.ThinSlider(c, track, (s.Get() - s.Min) / (s.Max - s.Min));
                    c.Text(s.Format(s.Get()), ctl.Right - 62 * S, ctl.Y, 62 * S, ctl.H, 12.5f * S, Ink.Primary, align: TextAlignment.Trailing);
                    break;
                }
                case ToggleRow t:
                    Switch(c, new Box(ctl.Right - 52 * S, ctl.Y, 52 * S, 30 * S), t.Get());
                    break;
                case ChoiceRow ch:
                    Widgets.Segmented(c, ChoiceBox(i, ch.Options.Length), ch.Options, ch.Get(), S);
                    break;
                case ButtonRow btn:
                {
                    var b = new Box(ctl.Right - 150 * S, ctl.Y, 150 * S, 30 * S);
                    c.FillRoundRect(b.X, b.Y, b.W, b.H, b.H / 2, hover.row == i ? new Color4(1, 1, 1, 0.26f) : Ink.Fill);
                    c.Text(btn.Button, b.X, b.Y, b.W, b.H, 12.5f * S, Ink.Primary, align: TextAlignment.Center);
                    break;
                }
            }
        }

        c.DarkInk = false;
        c.Opacity = 1;
        c.Context.Transform = saved;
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

    int RowAt(Vector2 p)
    {
        var rows = Rows();
        for (int i = 0; i < rows.Count; i++)
            if (Control(i).Inflate(6 * S).Contains(p) || (rows[i] is ToggleRow && RowBox(i).Contains(p))) return i;
        return -1;
    }

    public override void OnPointerMove(Vector2 p)
    {
        if (moving) { offset += p - moveStart; moveStart = p; Dirty = true; return; }
        if (dragRow >= 0) { SetSlider(dragRow, p); return; }
        int row = RowAt(p);
        int sec = -1;
        for (int i = 0; i < SectionNames.Length; i++) if (SectionBox(i).Contains(p)) sec = i;
        bool close = CloseBox.Contains(p);
        if (row != hover.row || sec != hoverSection || close != hoverClose) { hover = (row, 0); hoverSection = sec; hoverClose = close; Dirty = true; }
    }

    public override void OnPointerLeave()
    {
        hover = (-1, 0);
        hoverSection = -1;
        hoverClose = false;
        Dirty = true;
    }

    public override bool OnPointerDown(Vector2 p)
    {
        if (TitleBar.Contains(p)) { moving = true; moveStart = p; return true; }
        int row = RowAt(p);
        if (row >= 0 && Rows()[row] is SliderRow) { dragRow = row; SetSlider(row, p); return true; }
        return false;
    }

    void SetSlider(int row, Vector2 p)
    {
        if (Rows()[row] is not SliderRow s) return;
        var ctl = Control(row);
        var track = new Box(ctl.X, ctl.Y, ctl.W - 70 * S, ctl.H);
        s.Set(s.Min + Widgets.ValueAt(track, p) * (s.Max - s.Min));
        Changed(false);
    }

    public override void OnPointerUp(Vector2 p)
    {
        if (moving) { moving = false; return; }
        if (dragRow >= 0) { dragRow = -1; Changed(true); return; }
        if (CloseBox.Contains(p)) { Close(); return; }
        for (int i = 0; i < SectionNames.Length; i++)
            if (SectionBox(i).Contains(p)) { section = (Section)i; hover = (-1, 0); Dirty = true; return; }
        int row = RowAt(p);
        if (row < 0) return;
        switch (Rows()[row])
        {
            case ToggleRow t: t.Set(!t.Get()); Changed(true); break;
            case ChoiceRow ch:
            {
                var b = ChoiceBox(row, ch.Options.Length);
                int i = (int)MathF.Floor((p.X - b.X) / (b.W / ch.Options.Length));
                if (i >= 0 && i < ch.Options.Length) { ch.Set(i); Changed(true); }
                break;
            }
            case ButtonRow btn: btn.Click(); break;
        }
    }
}
