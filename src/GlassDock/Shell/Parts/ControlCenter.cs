using System.Numerics;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using GlassDock.SystemInfo;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// Control Center: speaker and microphone volume / mute / device, and the display.
/// Like macOS, the display tile is one brightness slider (see <see cref="ScreenBrightness"/>)
/// with the screen's colors (a Mac's warm white, which is True Tone, or Windows' own) and
/// Night Shift under it, and everything else at a Mac's defaults.
/// "More" opens three tabs, one per place that can change the picture:
///   Monitor — the monitor's own brightness, contrast, color gains and white point (DDC/CI),
///   Windows — HDR, SDR brightness while HDR is on,
///   GPU     — the GPU color table per channel (brightness, contrast, gamma), vibrance (AMD: saturation), hue.
/// "Restore Mac defaults" puts all of it back except brightness.
/// What opens inside it (More, a device list) unrolls on the side away from the edge the panel hangs from, so the
/// button clicked stays under the pointer and nothing jumps: the panel opens upward from the Dock, so rows
/// added under More used to push More itself up. Hovering a control names what it does.
/// </summary>
public sealed class ControlCenter : PanelPart
{
    enum Target
    {
        None, SpeakerMute, SpeakerSlider, SpeakerPicker, MicMute, MicSlider, MicPicker, DeviceItem, Settings, Power,
        Brightness, Look, NightShift, More, Tab, MonitorSlider, HdrSwitch, SdrSlider, WindowsSettings, Reset, Channel, ColorSlider,
    }

    enum RowKind { Thin, Value, Switch, Button, Note }
    sealed record Row(RowKind Kind, Target Target, int Index, string Label, Box Box, float Value = 0, bool On = false, bool Enabled = true, string? Text = null);

    (float volume, bool muted) speaker, mic;
    List<AudioDevice> speakers = [], mics = [];
    string? speakerId, micId;
    Audio.Flow? pickerOpen;
    bool more;                   // the three display tabs are showing (or opening)
    // How much of each opening part shows, in pixels, eased toward its full height (0 when shut): slower than a click,
    // no overshoot (95% in about 0.3 s).
    Spring moreH = new(0, 0.42f, 1, 0.3f), soundList = new(0, 0.42f, 1, 0.3f), micList = new(0, 0.42f, 1, 0.3f);
    Spring tipFade = new(0, 0.16f, 1, 0.01f);
    (Target target, int index) tipFor;
    int tab;                     // 0 = monitor, 1 = Windows, 2 = NVIDIA
    bool tabChosen;
    int channel;                 // 0 = all, 1..3 = R, G, B
    (Target target, int index) hover, drag;
    float refreshTimer, brightnessTimer;
    bool colorDirty;
    (bool supported, bool enabled) hdr;
    int? sdrNits;
    bool? nightOn;               // Windows Night light, which True Tone and Night Shift run on; null = can't control it
    int audioVersion = -1;

    static readonly byte[] MonitorCodes = [DisplayControl.VcpContrast, DisplayControl.VcpRed, DisplayControl.VcpGreen, DisplayControl.VcpBlue];

    public ControlCenter(ShellContext ctx) : base(ctx) { }

    /// <summary>For pictures: "more" opens More, "pick" the speakers' list, "tip" rests the pointer on the volume.</summary>
    public void Preview(string state)
    {
        if (state == "more") { more = true; ReadWindows(); }
        if (state == "pick") pickerOpen = Audio.Flow.Render;
        if (state == "tip") hover = (Target.SpeakerSlider, 0);
        Dirty = true;
    }

    /// <summary>For screenshots: show a display tab (0 monitor, 1 Windows, 2 NVIDIA).</summary>
    public void ShowTab(int index) { more = true; tabChosen = true; tab = Math.Clamp(index, 0, 2); if (tab == 1) ReadWindows(); Dirty = true; }

    float W => 380 * S;
    float Pad => 14 * S;
    float TileGap => 12 * S;
    float DeviceRow => 30 * S;

    float ListFull(Audio.Flow flow) => (flow == Audio.Flow.Render ? speakers.Count : mics.Count) * DeviceRow + 6 * S;
    float ListShown(Audio.Flow flow) => flow == Audio.Flow.Render ? soundList.Value : micList.Value;
    float SoundH => 108 * S + soundList.Value;
    float MicH => 108 * S + micList.Value;
    float DisplayH => 144 * S + moreH.Value;
    /// <summary>Opens upward (from the Dock): what opens goes above the button that opened it, else below.</summary>
    bool Up => FromBottom;

    // This PC's battery (laptops) and each connected Bluetooth device, one row each.
    int BatteryRows => Math.Max(1, (Ctx.PcBattery is null ? 0 : 1) + Ctx.DeviceBatteries.Count);
    float BatteryH => 36 * S + BatteryRows * 28 * S + 8 * S;

    protected override Box Content => Content0 with { H = Height };
    /// <summary>The panel's height now (nothing in it depends on where the panel is, so no frame-old value is needed).</summary>
    float Height => SoundH + MicH + DisplayH + BatteryH + 44 * S + 4 * TileGap;
    protected override bool FromBottom => TopBar.OpensUp(Ctx);   // opens upward from the time in the Dock (or low on the screen)
    Box SoundTile => new(Content0.X, Content0.Y, W, SoundH);
    Box MicTile => new(Content0.X, SoundTile.Bottom + TileGap, W, MicH);
    // Display rows are laid out from the tile's top, which doesn't depend on its own height.
    // Where it drops from the status block, or rises above it from the Dock: then its height now places it (12-13: last
    // frame's height let what stays under the pointer drift a frame's growth, 4-5 px, while More opened upward).
    Box Content0 => TopBar.PanelSpot(Ctx, W, TopBar.OpensUp(Ctx) ? Height : 0);
    Box DisplayTile0 => new(Content0.X, MicTile.Bottom + TileGap, W, 0);
    Box DisplayTile => DisplayTile0 with { H = DisplayH };
    Box BatteryTile => new(Content0.X, DisplayTile.Bottom + TileGap, W, BatteryH);
    Box SettingsTile => new(Content0.X, BatteryTile.Bottom + TileGap, W - 44 * S - TileGap, 44 * S);
    /// <summary>Lock, sleep, sign out, restart, shut down (see <see cref="Apps.Power"/>).</summary>
    Box PowerTile => new(Content0.X + W - 44 * S, BatteryTile.Bottom + TileGap, 44 * S, 44 * S);

    Box MuteBox(Box tile) => new(tile.X + Pad, tile.Y + 34 * S, 40 * S, 40 * S);
    Box SliderBox(Box tile) => new(tile.X + Pad + 52 * S, tile.Y + 38 * S, tile.W - 2 * Pad - 52 * S, 32 * S);
    // A tile's device list unrolls between its slider and its picker when the panel opens upward (the picker keeps its
    // place on screen), under the picker when it drops down. The rows sit where they end up and are uncovered as it opens.
    Box PickerBox(Box tile, Audio.Flow flow) => new(tile.X + Pad, tile.Y + 82 * S + (Up ? ListShown(flow) : 0), tile.W - 2 * Pad, 28 * S);
    Box ListClip(Box tile, Audio.Flow flow) => new(tile.X, tile.Y + (Up ? 78 : 108) * S, tile.W, ListShown(flow));
    Box DeviceItemBox(Box tile, Audio.Flow flow, int i)
    {
        float top = Up ? tile.Y + 78 * S + ListShown(flow) - ListFull(flow) + 2 * S : tile.Y + 116 * S;
        return new(tile.X + Pad, top + i * DeviceRow, tile.W - 2 * Pad, DeviceRow - 2 * S);
    }

    // The display tile: More's rows open under its title when the panel opens upward (the slider, the colours and the
    // line with More under them keep their place), under that line when it drops down.
    float MoreShift => Up ? moreH.Value : 0;
    Box BrightBox => new(DisplayTile0.X + Pad, DisplayTile0.Y + 34 * S + MoreShift, W - 2 * Pad, 32 * S);
    Box BrightTrack => new(BrightBox.X + 40 * S, BrightBox.Y, BrightBox.W - 40 * S, BrightBox.H);
    // The colors switch (Mac | Windows) and Night Shift, side by side under the slider, and a
    // line under them saying what the colors are now, with More at its end.
    Box PillBox(int i)
    {
        float w = (W - 2 * Pad - 8 * S) / 2;
        return new(DisplayTile0.X + Pad + i * (w + 8 * S), DisplayTile0.Y + 76 * S + MoreShift, w, 32 * S);
    }
    Box MoreBox => new(DisplayTile0.Right - Pad - 64 * S, PillBox(0).Bottom + 1 * S, 64 * S, 24 * S);
    Box HintBox => new(DisplayTile0.X + Pad + 4 * S, PillBox(0).Bottom + 4 * S, W - 2 * Pad - 12 * S - MoreBox.W, 18 * S);
    Box MoreClip => new(DisplayTile0.X, DisplayTile0.Y + (Up ? 30 : 130) * S, W, moreH.Value);
    /// <summary>More's rows are drawn (open, opening or closing).</summary>
    bool MoreShowing => more || moreH.Value > 0.5f;
    /// <summary>More's full height: its rows and a gap.</summary>
    float MoreFullH => MoreContentH(DisplayRows(0)) + 8 * S;
    float MoreContentH(List<Row> rows) => MathF.Max(tab == 2 ? 38 * S + 26 * S : 28 * S, rows.Select(r => r.Box.Bottom).DefaultIfEmpty(0).Max());
    /// <summary>Where the tabs are: their place when fully open, which doesn't move while More opens.</summary>
    float TabsY => Up ? MoreClip.Bottom - MoreFullH + 2 * S : MoreClip.Y + 8 * S;
    Box TabBox => new(DisplayTile0.X + Pad, TabsY, W - 2 * Pad, 28 * S);
    Box ChannelBox => new(DisplayTile0.X + Pad, TabsY + 38 * S, W - 2 * Pad, 26 * S);

    // A window that stays put while the panel is open, as tall as its content can get: More and the lists grow and shrink
    // inside it. Resized and moved every frame, a window shows its old picture shifted for a frame (the edge folders'
    // flicker, 12-11); the region follows the content at once.
    public override Box Bounds
    {
        get
        {
            var c = Content;
            float room = c.H - moreH.Value - soundList.Value - micList.Value + 380 * S + (Math.Max(speakers.Count, mics.Count) * DeviceRow + 6 * S);
            var b = Up ? new Box(c.X, MathF.Min(c.Y, MathF.Max(c.Bottom - room, MathF.Min(c.Y, 0))), W, 0) : new Box(c.X, c.Y, W, 0);
            b = Up ? b with { H = c.Bottom - b.Y } : b with { H = MathF.Max(c.H, MathF.Min(room, Ctx.Height - c.Y)) };
            return b.Inflate(30 * S);
        }
    }
    public override IEnumerable<Box> HitAreas
    {
        get
        {
            var c = Content;
            var b = c.Inflate(30 * S);
            return Up ? [new Box(b.X, b.Y, b.W, c.Bottom - b.Y)] : [new Box(b.X, c.Y, b.W, b.Bottom - c.Y)];
        }
    }
    public override bool QuickRegion => true;

    /// <summary>Everything but brightness as on a Mac: neutral colors, the monitor at 6500K, True Tone on, Night Shift off.</summary>
    bool AtMacDefaults
    {
        get
        {
            var look = Ctx.Config.Look;
            return Ctx.Config.Color.IsDefault && look.TrueTone && !look.NightShift && Ctx.Display?.ColorPreset is null or DisplayControl.Preset6500K;
        }
    }

    /// <summary>
    /// The rows of the current display tab (none until "More" is open), with their boxes: only what can work
    /// right now. With HDR on the monitor locks its brightness and colours and the GPU's colour table isn't
    /// used; in a preset (6500K, as a Mac) the monitor's red, green and blue are its own; without NVIDIA
    /// there's no vibrance or hue; at the defaults there's nothing to restore.
    /// </summary>
    List<Row> DisplayRows() => DisplayRows(TabsY);

    /// <summary>The rows laid out from the tabs at <paramref name="tabsY"/> (0: to measure them).</summary>
    List<Row> DisplayRows(float tabsY)
    {
        var rows = new List<Row>();
        if (!MoreShowing) return rows;
        var d = Ctx.Display;
        float x = DisplayTile0.X + Pad, w = W - 2 * Pad, y = tabsY + 38 * S;
        Box Next(float h) { var b = new Box(x, y, w, h); y += h + 4 * S; return b; }
        void Restore() { if (!AtMacDefaults) rows.Add(new Row(RowKind.Button, Target.Reset, 0, Strings.ResetColor, Next(30 * S))); }
        switch (tab)
        {
            case 0:   // the monitor itself
                if (hdr.enabled)
                {
                    rows.Add(new Row(RowKind.Note, Target.None, 0, Strings.HdrLocksMonitor, Next(22 * S)));
                    Restore();
                    break;
                }
                if (d?.Brightness is int b) rows.Add(new Row(RowKind.Thin, Target.MonitorSlider, DisplayControl.VcpBrightness, Strings.MonitorBrightness, Next(28 * S), b / 100f));
                string[] names = [Strings.Contrast, Strings.GainRed, Strings.GainGreen, Strings.GainBlue];
                bool gains = d?.ColorPreset is null or >= 11;   // red, green and blue are set only in the monitor's own (user) colours
                for (int i = 0; i < MonitorCodes.Length; i++)
                    if ((i == 0 || gains) && d?.Monitor(MonitorCodes[i]) is int v) rows.Add(new Row(RowKind.Thin, Target.MonitorSlider, MonitorCodes[i], names[i], Next(28 * S), v / 100f));
                if (d?.ColorPreset is int preset)
                {
                    string name = Strings.ColorPresetName(preset) + (preset == DisplayControl.Preset6500K ? " · " + Strings.SameAsMac : "");
                    rows.Add(new Row(RowKind.Value, Target.None, 0, Strings.WhitePoint, Next(24 * S), Text: name));
                }
                if (rows.Count == 0) rows.Add(new Row(RowKind.Note, Target.None, 0, Strings.NoDdc, Next(30 * S)));
                else rows.Add(new Row(RowKind.Note, Target.None, 0, Strings.MonitorNote, Next(22 * S)));
                Restore();
                break;
            case 1:   // Windows
                if (hdr.supported) rows.Add(new Row(RowKind.Switch, Target.HdrSwitch, 0, "HDR", Next(30 * S), On: hdr.enabled));
                if (hdr.enabled && sdrNits is int nits)
                    rows.Add(new Row(RowKind.Thin, Target.SdrSlider, 0, Strings.SdrBrightness, Next(28 * S), (nits - 80) / 400f, Text: $"{nits} nits"));
                rows.Add(new Row(RowKind.Button, Target.WindowsSettings, 0, Strings.OpenDisplaySettings, Next(30 * S)));
                break;
            default:  // the GPU's color table, NVIDIA's or AMD's vibrance and hue
                y += 34 * S;   // under the channel selector
                var color = Ctx.Config.Color;
                bool nvidia = d?.HasVibrance == true;
                if (!hdr.enabled)
                {
                    rows.Add(new Row(RowKind.Thin, Target.ColorSlider, 0, Strings.Brightness, Next(26 * S), color.Brightness[channel] / 100f, Text: $"{color.Brightness[channel]:0}%"));
                    rows.Add(new Row(RowKind.Thin, Target.ColorSlider, 1, Strings.Contrast, Next(26 * S), color.Contrast[channel] / 100f, Text: $"{color.Contrast[channel]:0}%"));
                    rows.Add(new Row(RowKind.Thin, Target.ColorSlider, 2, Strings.Gamma, Next(26 * S), (color.Gamma[channel] - 0.3f) / 2.5f, Text: $"{color.Gamma[channel]:0.00}"));
                }
                if (nvidia)
                {
                    rows.Add(new Row(RowKind.Thin, Target.ColorSlider, 3, d!.HasAmd ? Strings.Saturation : Strings.Vibrance, Next(26 * S), color.Vibrance / 100f, Text: $"{color.Vibrance:0}%"));
                    rows.Add(new Row(RowKind.Thin, Target.ColorSlider, 4, Strings.Hue, Next(26 * S), color.Hue / 359f, Text: $"{color.Hue:0}°"));
                }
                if (hdr.enabled) rows.Add(new Row(RowKind.Note, Target.None, 0, Strings.HdrNoGamma, Next(20 * S)));
                else if (!nvidia) rows.Add(new Row(RowKind.Note, Target.None, 0, Strings.NoNvidia, Next(20 * S)));
                else if (d?.GammaLimited == true) rows.Add(new Row(RowKind.Note, Target.None, 0, Strings.GammaLimited, Next(20 * S)));
                Restore();
                break;
        }
        return rows;
    }

    static Box TrackOf(Row r, float s) => new(r.Box.X + 92 * s, r.Box.Y + 6 * s, r.Box.W - 92 * s - 62 * s, r.Box.H - 12 * s);

    protected override void OnOpened()
    {
        pickerOpen = null;
        more = false;   // like macOS, the panel always opens on the simple view
        moreH.Snap(0); soundList.Snap(0); micList.Snap(0); tipFade.Snap(0);
        ReadAudio(devices: true);
        ReadWindows();
        ReadNightLight();
        Ctx.Brightness?.Refresh();
        // With HDR on, the monitor's brightness and the GPU color table are locked; Windows' SDR brightness is what works.
        if (!tabChosen) tab = hdr.enabled ? 1 : 0;
    }

    void ReadWindows()
    {
        var win = Ctx.WinDisplay;
        if (win is null) return;
        hdr = win.Hdr();
        sdrNits = hdr.enabled ? win.SdrNits() : null;
        Dirty = true;
    }

    /// <summary>Follows Night light when it was switched in Windows (quick settings, Settings) since we last set it.</summary>
    void ReadNightLight()
    {
        nightOn = NightLight.IsOn();
        if (nightOn is not bool on || NightLight.Busy || Ctx.Offscreen) return;
        var look = Ctx.Config.Look;
        if (on == (look.TrueTone || look.NightShift)) return;
        if (on) look.NightShift = true;
        else look.TrueTone = look.NightShift = false;
        Ctx.Store.Save();
    }

    void SetLook(Action<Core.DisplayLook> change)
    {
        change(Ctx.Config.Look);
        NightLight.Apply(Ctx.Config.Look);
        nightOn = Ctx.Config.Look.TrueTone || Ctx.Config.Look.NightShift;
        Ctx.Store.Save();
    }

    /// <summary>Takes the latest values from the background audio watcher (no audio calls on the UI thread).</summary>
    void ReadAudio(bool devices)
    {
        if (devices) Ctx.AudioWatch.RefreshDevices();
        var st = Ctx.AudioWatch.State;
        if (st is null) return;
        audioVersion = Ctx.AudioWatch.Version;
        speaker = (st.SpeakerVolume, st.SpeakerMuted);
        mic = (st.MicVolume, st.MicMuted);
        speakers = st.Speakers;
        mics = st.Mics;
        speakerId = st.SpeakerId;
        micId = st.MicId;
        Dirty = true;
    }

    public override bool Tick(float dt)
    {
        bool moving = base.Tick(dt);
        if (IsOpen && drag.target == Target.None && Ctx.AudioWatch.Version != audioVersion)
        {
            refreshTimer += dt;
            if (refreshTimer > 0.3f) { refreshTimer = 0; ReadAudio(devices: false); }   // volume keys, other apps
        }
        if (IsOpen && Ctx.Brightness is { Value: null } brightness)
        {
            // The monitor answers DDC/CI a moment after start-up.
            brightnessTimer += dt;
            if (brightnessTimer > 0.5f) { brightnessTimer = 0; brightness.Refresh(); Dirty |= brightness.Value is not null; }
        }
        if (!IsOpen && colorDirty) { colorDirty = false; Ctx.Store.Save(); }
        soundList.Target = pickerOpen == Audio.Flow.Render ? ListFull(Audio.Flow.Render) : 0;
        micList.Target = pickerOpen == Audio.Flow.Capture ? ListFull(Audio.Flow.Capture) : 0;
        if (MoreShowing) moreH.Target = more ? MoreFullH : 0;   // a tab of another height eases to it too
        var tip = TipText(drag.target != Target.None ? drag : hover) is null ? (Target.None, 0) : drag.target != Target.None ? drag : hover;
        if (tip.Item1 != Target.None) tipFor = tip;
        tipFade.Target = tip.Item1 != Target.None && IsOpen ? 1 : 0;
        bool sliding = soundList.Step(dt) | micList.Step(dt) | moreH.Step(dt) | tipFade.Step(dt);
        if (sliding) Dirty = true;
        return moving | sliding;
    }

    public override void CollectGlass(List<GlassShape> shapes)
    {
        var style = GlassStyle.Panel(S);
        AddTile(shapes, SoundTile, style, 26 * S);
        AddTile(shapes, MicTile, style, 26 * S);
        AddTile(shapes, DisplayTile, style, 26 * S);
        AddTile(shapes, BatteryTile, style, 26 * S);
        AddTile(shapes, SettingsTile, style, 22 * S);
        AddTile(shapes, PowerTile, style, 22 * S);
    }

    // ---------- drawing ----------

    protected override void DrawContent(Canvas c)
    {
        DrawAudioTile(c, SoundTile, Strings.Sound, speaker, speakers, speakerId, Audio.Flow.Render);
        DrawAudioTile(c, MicTile, Strings.Microphone, mic, mics, micId, Audio.Flow.Capture);
        DrawDisplayTile(c);
        DrawBatteryTile(c);
        var st = SettingsTile;
        if (hover.target == Target.Settings) c.FillRoundRect(st.X, st.Y, st.W, st.H, 22 * S, new Color4(1, 1, 1, 0.12f));
        Glyphs.ControlCenter(c, st.X + 30 * S, st.CenterY, 16 * S, S);
        c.Text(Strings.GlassDockSettings, st.X + 52 * S, st.Y, st.W - 64 * S, st.H, 13 * S, Ink.Primary, FontWeight.SemiBold);
        var pw = PowerTile;
        if (hover.target == Target.Power) c.FillCircle(pw.CenterX, pw.CenterY, pw.W / 2, new Color4(1, 1, 1, 0.12f));
        Glyphs.Power(c, pw.CenterX, pw.CenterY, 18 * S, Ink.Primary, S);
        DrawTip(c);
    }

    // ---------- what a control does, on hover (12-13: "show what it does on hover, like the apps' names") ----------

    string? TipText((Target target, int index) h) => h.target switch
    {
        Target.SpeakerMute => speaker.muted ? Strings.TipUnmute : Strings.TipMute,
        Target.SpeakerSlider => $"{Strings.TipVolume} {(speaker.muted ? 0 : speaker.volume) * 100:0}%",
        Target.SpeakerPicker => Strings.TipSpeakerPicker,
        Target.MicMute => mic.muted ? Strings.TipMicUnmute : Strings.TipMicMute,
        Target.MicSlider => $"{Strings.TipMicVolume} {(mic.muted ? 0 : mic.volume) * 100:0}%",
        Target.MicPicker => Strings.TipMicPicker,
        Target.Brightness when Ctx.Brightness?.Value is float level => $"{Strings.TipBrightness} {level * 100:0}%",
        Target.Look when nightOn is not null => h.index == 0 ? Strings.TipLookMac : Strings.TipLookWindows,
        Target.NightShift when nightOn is not null => Strings.TipNightShift,
        Target.More => more ? Strings.TipLess : Strings.TipMore,
        Target.Tab => h.index switch { 0 => Strings.TipTabMonitor, 1 => Strings.TipTabWindows, _ => Strings.TipTabGpu },
        Target.Power => Strings.TipPower,
        _ => null,
    };

    Box? TargetBox((Target target, int index) h)
    {
        switch (h.target)
        {
            case Target.SpeakerMute: return MuteBox(SoundTile);
            case Target.SpeakerSlider: return SliderBox(SoundTile);
            case Target.SpeakerPicker: return PickerBox(SoundTile, Audio.Flow.Render);
            case Target.MicMute: return MuteBox(MicTile);
            case Target.MicSlider: return SliderBox(MicTile);
            case Target.MicPicker: return PickerBox(MicTile, Audio.Flow.Capture);
            case Target.Brightness: return BrightTrack;
            case Target.NightShift: return PillBox(1);
            case Target.More: return MoreBox;
            case Target.Power: return PowerTile;
            case Target.Look: { var b = PillBox(0); return h.index == 0 ? b with { W = b.W / 2 } : b with { X = b.X + b.W / 2, W = b.W / 2 }; }
            case Target.Tab: { var t = TabBox; return t with { X = t.X + h.index * t.W / 3, W = t.W / 3 }; }
            default: return null;
        }
    }

    /// <summary>A small dark label above the control under the pointer (under it near the top), fading in and out.</summary>
    void DrawTip(Canvas c)
    {
        if (tipFade.Value < 0.02f || TipText(tipFor) is not string text || TargetBox(tipFor) is not Box at) return;
        float size = 12 * S, h = 26 * S, w = MathF.Min(c.Measure(text, size) + 22 * S, W - 8 * S);
        var content = Content;
        float x = Math.Clamp(at.CenterX - w / 2, content.X + 4 * S, content.Right - w - 4 * S);
        float y = at.Y - h - 6 * S;
        if (y < content.Y + 2 * S) y = at.Bottom + 6 * S;
        float opacity = c.Opacity;
        bool dark = c.DarkInk;
        c.Opacity = opacity * tipFade.Value;
        c.DarkInk = false;   // white on its own dark label, whatever the glass behind
        c.FillRoundRect(x, y, w, h, h / 2, new Color4(0.08f, 0.08f, 0.1f, 0.88f));
        c.Text(text, x + 8 * S, y, w - 16 * S, h, size, new Color4(1, 1, 1, 1), align: TextAlignment.Center);
        c.DarkInk = dark;
        c.Opacity = opacity;
    }

    void DrawAudioTile(Canvas c, Box tile, string title, (float volume, bool muted) state, List<AudioDevice> devices, string? currentId, Audio.Flow flow)
    {
        bool isSpeaker = flow == Audio.Flow.Render;
        c.Text(title, tile.X + Pad, tile.Y + Pad - 4 * S, tile.W, 20 * S, 12 * S, Ink.Secondary, FontWeight.SemiBold);
        var mute = MuteBox(tile);
        Widgets.RoundButton(c, mute, state.muted, hover.target == (isSpeaker ? Target.SpeakerMute : Target.MicMute));
        var glyphColor = state.muted ? Ink.Red : Ink.Primary;
        if (isSpeaker) Glyphs.Speaker(c, mute.CenterX + 1 * S, mute.CenterY, 18 * S, state.muted, glyphColor, S);
        else Glyphs.Mic(c, mute.CenterX, mute.CenterY, 18 * S, state.muted, glyphColor, S);
        Widgets.ThickSlider(c, SliderBox(tile), state.muted ? 0 : state.volume);

        string name = devices.FirstOrDefault(d => d.Id == currentId)?.Name ?? (devices.Count == 0 ? Strings.NoDevice : devices[0].Name);
        bool open = pickerOpen == flow;
        Widgets.PickerRow(c, PickerBox(tile, flow), name, open, hover.target == (isSpeaker ? Target.SpeakerPicker : Target.MicPicker), S);
        float shown = ListShown(flow);
        if (shown < 0.5f) return;
        var clip = ListClip(tile, flow);
        c.Context.PushAxisAlignedClip(new Vortice.RawRectF(clip.X, clip.Y, clip.Right, clip.Bottom), AntialiasMode.Aliased);
        float opacity = c.Opacity;
        c.Opacity = opacity * Math.Clamp(shown / ListFull(flow), 0, 1);
        for (int i = 0; i < devices.Count; i++)
        {
            var b = DeviceItemBox(tile, flow, i);
            if (open && hover.target == Target.DeviceItem && hover.index == i) c.FillRoundRect(b.X, b.Y, b.W, b.H, 10 * S, Ink.Hover);
            if (devices[i].Id == currentId) Glyphs.Check(c, b.X + 14 * S, b.CenterY, 10 * S, Ink.Primary, S);
            c.Text(devices[i].Name, b.X + 30 * S, b.Y, b.W - 36 * S, b.H, 12.5f * S, Ink.Primary);
        }
        c.Opacity = opacity;
        c.Context.PopAxisAlignedClip();
    }

    void DrawDisplayTile(Canvas c)
    {
        var tile = DisplayTile;
        var d = Ctx.Display;
        string title = more && d?.MonitorName is { Length: > 0 } monitorName ? $"{Strings.Display} · {monitorName}" : Strings.Display;
        c.Text(title, tile.X + Pad, tile.Y + Pad - 4 * S, tile.W - 2 * Pad, 20 * S, 12 * S, Ink.Secondary, FontWeight.SemiBold);

        var moreBox = MoreBox;
        if (hover.target == Target.More) c.FillRoundRect(moreBox.X, moreBox.Y, moreBox.W, moreBox.H, moreBox.H / 2, Ink.Hover);
        c.Text(more ? Strings.Less : Strings.More, moreBox.X, moreBox.Y, moreBox.W - 20 * S, moreBox.H, 12 * S, Ink.Secondary, FontWeight.SemiBold, TextAlignment.Trailing);
        Glyphs.Chevron(c, new Vector2(moreBox.Right - 11 * S, moreBox.CenterY), 3.5f * S, up: more, S);

        // The one slider: brightness only, colors untouched.
        var bright = BrightBox;
        if (Ctx.Brightness?.Value is float level)
        {
            Glyphs.Sun(c, bright.X + 16 * S, bright.CenterY, 22 * S, Ink.Primary, S);
            Widgets.ThickSlider(c, BrightTrack, level);
        }
        else c.Text(Strings.NoDdc, bright.X, bright.Y, bright.W, bright.H, 12 * S, Ink.Dim);

        var look = Ctx.Config.Look;
        DrawLookSwitch(c, PillBox(0), look.TrueTone);
        DrawPill(c, PillBox(1), Strings.NightShift, look.NightShift, hover.target == Target.NightShift, moon: true);
        string hint = nightOn is null ? Strings.LookUnavailable : look.NightShift ? Strings.LookNightHint : look.TrueTone ? Strings.LookMacHint : Strings.LookWindowsHint;
        var hb = HintBox;
        c.Text(hint, hb.X, hb.Y, hb.W, hb.H, 11 * S, Ink.Secondary);

        if (!MoreShowing) return;
        var mc = MoreClip;
        c.Context.PushAxisAlignedClip(new Vortice.RawRectF(mc.X, mc.Y, mc.Right, mc.Bottom), AntialiasMode.Aliased);
        float opacity = c.Opacity;
        c.Opacity = opacity * Math.Clamp(moreH.Value / MathF.Max(1, MoreFullH), 0, 1);
        Widgets.Segmented(c, TabBox, [Strings.TabMonitor, Strings.TabWindows, d?.GpuMaker ?? Strings.TabGpu], tab, S);
        if (tab == 2) Widgets.Segmented(c, ChannelBox, [Strings.ChannelAll, Strings.ChannelRed, Strings.ChannelGreen, Strings.ChannelBlue], channel, S);
        DrawRows(c);
        c.Opacity = opacity;
        c.Context.PopAxisAlignedClip();
    }

    void DrawRows(Canvas c)
    {
        foreach (var r in DisplayRows())
        {
            bool hot = hover.target == r.Target && hover.index == r.Index;
            switch (r.Kind)
            {
                case RowKind.Thin:
                    c.Text(r.Label, r.Box.X, r.Box.Y, 90 * S, r.Box.H, 12 * S, r.Enabled ? Ink.Secondary : Ink.Dim);
                    Widgets.ThinSlider(c, TrackOf(r, S), r.Value, r.Enabled);
                    c.Text(r.Enabled ? r.Text ?? $"{r.Value * 100:0}%" : "—", r.Box.Right - 58 * S, r.Box.Y, 58 * S, r.Box.H, 12 * S, Ink.Primary, align: TextAlignment.Trailing);
                    break;
                case RowKind.Value:
                    c.Text(r.Label, r.Box.X, r.Box.Y, 90 * S, r.Box.H, 12 * S, Ink.Secondary);
                    c.Text(r.Text ?? "", r.Box.X + 92 * S, r.Box.Y, r.Box.W - 92 * S, r.Box.H, 12 * S, Ink.Primary, align: TextAlignment.Trailing);
                    break;
                case RowKind.Switch:
                {
                    c.Text(r.Label, r.Box.X, r.Box.Y, r.Box.W - 60 * S, r.Box.H, 12.5f * S, r.Enabled ? Ink.Primary : Ink.Dim);
                    var sw = new Box(r.Box.Right - 48 * S, r.Box.Y + 2 * S, 48 * S, 26 * S);
                    c.FillRoundRect(sw.X, sw.Y, sw.W, sw.H, sw.H / 2, r.On ? Ink.Green : new Color4(1, 1, 1, r.Enabled ? 0.18f : 0.08f));
                    float rr = sw.H / 2 - 3 * S, kx = r.On ? sw.Right - sw.H / 2 : sw.X + sw.H / 2;
                    c.FillCircle(kx, sw.CenterY, rr, r.Enabled ? Ink.Primary : Ink.Dim);
                    break;
                }
                case RowKind.Button:
                    c.FillRoundRect(r.Box.X, r.Box.Y, r.Box.W, r.Box.H, r.Box.H / 2, hot && r.Enabled ? Ink.Hover : Ink.Fill);
                    c.Text(r.Label, r.Box.X, r.Box.Y, r.Box.W, r.Box.H, 12.5f * S, r.Enabled ? Ink.Primary : Ink.Dim, align: TextAlignment.Center);
                    break;
                case RowKind.Note:
                    c.Text(r.Label, r.Box.X, r.Box.Y, r.Box.W, r.Box.H, 11 * S, Ink.Dim);
                    break;
            }
        }
    }

    /// <summary>
    /// The screen's colors, a switch with two sides: a Mac's slightly warm white (True Tone) on
    /// the left, Windows' own colors on the right. Dimmed when Night light can't be controlled.
    /// </summary>
    void DrawLookSwitch(Canvas c, Box b, bool mac)
    {
        bool enabled = nightOn is not null;
        int on = mac ? 0 : 1;
        float opacity = c.Opacity;
        if (!enabled) c.Opacity = opacity * 0.45f;
        var halves = Widgets.Segmented(c, b, [Strings.LookMac, Strings.LookWindows], on, S);
        if (enabled && hover.target == Target.Look && hover.index != on)
        {
            var h = halves[hover.index];
            c.FillRoundRect(h.X, h.Y, h.W, h.H, h.H / 2, new Color4(1, 1, 1, 0.10f));
        }
        c.Opacity = opacity;
    }

    /// <summary>A macOS Control Center style toggle: blue when on, dimmed when Night light can't be controlled.</summary>
    void DrawPill(Canvas c, Box b, string label, bool on, bool hot, bool moon)
    {
        bool enabled = nightOn is not null;
        c.FillRoundRect(b.X, b.Y, b.W, b.H, b.H / 2, on && enabled ? Ink.Blue : hot && enabled ? Ink.Hover : Ink.Fill);
        var ink = enabled ? Ink.Primary : Ink.Dim;
        if (moon) Glyphs.Moon(c, b.X + 20 * S, b.CenterY, 16 * S, ink, S);
        else Glyphs.Sun(c, b.X + 20 * S, b.CenterY, 18 * S, ink, S);
        c.Text(label, b.X + 36 * S, b.Y, b.W - 42 * S, b.H, 12.5f * S, ink, FontWeight.SemiBold);
    }

    void DrawBatteryTile(Canvas c)
    {
        var t = BatteryTile;
        c.Text(Strings.BatteryTitle, t.X + Pad, t.Y + Pad - 4 * S, t.W - 2 * Pad, 20 * S, 12 * S, Ink.Secondary, FontWeight.SemiBold);
        float y = t.Y + 36 * S;
        void Row(string name, int? percent, bool charging)
        {
            c.Text(name, t.X + Pad, y, t.W - 2 * Pad - 120 * S, 28 * S, 12.5f * S, Ink.Primary);
            if (percent is int p)
            {
                c.Text($"{p}%", t.Right - Pad - 110 * S, y, 64 * S, 28 * S, 12.5f * S, Ink.Primary, FontWeight.SemiBold, TextAlignment.Trailing);
                Glyphs.Battery(c, t.Right - Pad - 36 * S, y + 14 * S, 34 * S, p, charging, S);
            }
            else c.Text(Strings.NoBatteryInfo, t.Right - Pad - 150 * S, y, 150 * S, 28 * S, 11.5f * S, Ink.Dim, align: TextAlignment.Trailing);
            y += 28 * S;
        }
        if (Ctx.PcBattery is { } pc) Row(Strings.ThisPc, pc.percent, pc.charging);
        foreach (var d in Ctx.DeviceBatteries) Row(d.Name, d.Percent, d.Charging);
        if (Ctx.PcBattery is null && Ctx.DeviceBatteries.Count == 0)
            c.Text(Strings.NoBluetoothDevices, t.X + Pad, y, t.W - 2 * Pad, 28 * S, 12.5f * S, Ink.Secondary);
    }

    // ---------- input ----------

    (Target, int) HitTest(Vector2 p)
    {
        if (MuteBox(SoundTile).Contains(p)) return (Target.SpeakerMute, 0);
        if (SliderBox(SoundTile).Contains(p)) return (Target.SpeakerSlider, 0);
        if (PickerBox(SoundTile, Audio.Flow.Render).Contains(p)) return (Target.SpeakerPicker, 0);
        if (MuteBox(MicTile).Contains(p)) return (Target.MicMute, 0);
        if (SliderBox(MicTile).Contains(p)) return (Target.MicSlider, 0);
        if (PickerBox(MicTile, Audio.Flow.Capture).Contains(p)) return (Target.MicPicker, 0);
        if (pickerOpen is Audio.Flow flow)
        {
            var tile = flow == Audio.Flow.Render ? SoundTile : MicTile;
            var clip = ListClip(tile, flow);
            int count = flow == Audio.Flow.Render ? speakers.Count : mics.Count;
            for (int i = 0; i < count; i++)
                if (DeviceItemBox(tile, flow, i) is var b && b.Contains(p) && clip.Contains(p)) return (Target.DeviceItem, i);
        }
        if (MoreBox.Contains(p)) return (Target.More, 0);
        if (Ctx.Brightness?.Value is not null && BrightTrack.Inflate(4 * S).Contains(p)) return (Target.Brightness, 0);
        if (nightOn is not null && PillBox(0).Contains(p)) return (Target.Look, p.X < PillBox(0).CenterX ? 0 : 1);
        if (nightOn is not null && PillBox(1).Contains(p)) return (Target.NightShift, 0);
        if (more && MoreClip.Contains(p))
        {
            if (TabBox.Contains(p)) return (Target.Tab, Math.Clamp((int)((p.X - TabBox.X) / (TabBox.W / 3)), 0, 2));
            if (tab == 2 && ChannelBox.Contains(p)) return (Target.Channel, Math.Clamp((int)((p.X - ChannelBox.X) / (ChannelBox.W / 4)), 0, 3));
            foreach (var r in DisplayRows())
                if (r.Target != Target.None && r.Enabled && r.Box.Contains(p)) return (r.Target, r.Index);
        }
        if (SettingsTile.Contains(p)) return (Target.Settings, 0);
        if (PowerTile.Contains(p)) return (Target.Power, 0);
        return (Target.None, 0);
    }

    public override void OnPointerMove(Vector2 p)
    {
        if (drag.target != Target.None) { Drag(p); return; }
        var h = HitTest(p);
        if (h != hover) { hover = h; Dirty = true; }
    }

    public override void OnPointerLeave()
    {
        if (drag.target == Target.None && hover.target != Target.None) { hover = (Target.None, 0); Dirty = true; }
    }

    public override bool OnPointerDown(Vector2 p)
    {
        var h = HitTest(p);
        if (h.Item1 is Target.SpeakerSlider or Target.MicSlider or Target.Brightness or Target.MonitorSlider or Target.SdrSlider or Target.ColorSlider)
        {
            drag = h;
            Drag(p);
            return true;
        }
        return false;
    }

    Row? DragRow => DisplayRows().FirstOrDefault(r => r.Target == drag.target && r.Index == drag.index);

    void Drag(Vector2 p)
    {
        switch (drag.target)
        {
            case Target.SpeakerSlider:
                speaker = (Widgets.ValueAt(SliderBox(SoundTile), p), false);
                Ctx.Audio.SetVolume(Audio.Flow.Render, speaker.volume);
                break;
            case Target.MicSlider:
                mic = (Widgets.ValueAt(SliderBox(MicTile), p), false);
                Ctx.Audio.SetVolume(Audio.Flow.Capture, mic.volume);
                break;
            case Target.Brightness when Ctx.Brightness is { } brightness:
                brightness.Set(Widgets.ValueAt(BrightTrack, p));
                if (brightness.Nits is double nits) sdrNits = (int)Math.Round(nits);   // keep the Windows tab in step
                break;
            case Target.MonitorSlider when DragRow is { } row:
                Ctx.Display?.SetMonitor((byte)drag.index, (int)MathF.Round(Widgets.ValueAt(TrackOf(row, S), p) * 100));
                break;
            case Target.SdrSlider when DragRow is { } row:
                sdrNits = 80 + (int)MathF.Round(Widgets.ValueAt(TrackOf(row, S), p) * 400);
                Ctx.WinDisplay?.SetSdrNits(sdrNits.Value);
                break;
            case Target.ColorSlider when DragRow is { } row:
                SetColorValue(drag.index, Widgets.ValueAt(TrackOf(row, S), p));
                break;
        }
        Dirty = true;
    }

    void SetColorValue(int i, float v)
    {
        var color = Ctx.Config.Color;
        switch (i)
        {
            case 0: color.Brightness[channel] = v * 100; break;
            case 1: color.Contrast[channel] = v * 100; break;
            case 2: color.Gamma[channel] = 0.3f + v * 2.5f; break;
            case 3: color.Vibrance = v * 100; break;
            default: color.Hue = v * 359; break;
        }
        Ctx.Display?.ApplyColor(color);
        colorDirty = true;
    }

    public override void OnPointerUp(Vector2 p)
    {
        if (drag.target != Target.None)
        {
            // The tabs' own brightness sliders move the same thing the main slider shows.
            if (drag.target is Target.MonitorSlider or Target.SdrSlider) Ctx.Brightness?.Refresh();
            drag = (Target.None, 0);
            Dirty = true;
            return;
        }
        var (target, index) = HitTest(p);
        switch (target)
        {
            case Target.More:
                more = !more;
                if (more) ReadWindows();
                break;
            case Target.SpeakerMute:
                speaker.muted = !speaker.muted;
                Ctx.Audio.SetMute(Audio.Flow.Render, speaker.muted);
                break;
            case Target.MicMute:
                mic.muted = !mic.muted;
                Ctx.Audio.SetMute(Audio.Flow.Capture, mic.muted);
                break;
            case Target.SpeakerPicker:
                pickerOpen = pickerOpen == Audio.Flow.Render ? null : Audio.Flow.Render;
                break;
            case Target.MicPicker:
                pickerOpen = pickerOpen == Audio.Flow.Capture ? null : Audio.Flow.Capture;
                break;
            case Target.DeviceItem:
            {
                var list = pickerOpen == Audio.Flow.Render ? speakers : mics;
                if (index < list.Count && Ctx.Audio.SetDefault(list[index].Id))
                {
                    if (list == speakers) speakerId = list[index].Id; else micId = list[index].Id;
                    pickerOpen = null;
                    Ctx.AudioWatch.RefreshDevices();
                }
                break;
            }
            case Target.Tab:
                tab = index;
                tabChosen = true;
                if (tab == 1) ReadWindows();
                break;
            case Target.Channel:
                channel = index;
                break;
            case Target.Look:   // left: the Mac's colors (True Tone); right: Windows' own
                SetLook(look => look.TrueTone = index == 0);
                break;
            case Target.NightShift:
                SetLook(look => look.NightShift = !look.NightShift);
                break;
            case Target.Reset:
                // Everything but brightness back to a Mac's: neutral GPU colors (any calibration
                // stays), the monitor's 6500K preset, True Tone on, Night Shift off.
                Ctx.Config.Color.Reset();
                Ctx.Display?.ApplyColor(Ctx.Config.Color);
                if (Ctx.Display?.ColorPreset is int preset && preset != DisplayControl.Preset6500K) Ctx.Display.SetColorPreset(DisplayControl.Preset6500K);
                SetLook(look => { look.TrueTone = true; look.NightShift = false; });
                break;
            case Target.HdrSwitch:
                Ctx.WinDisplay?.SetHdr(!hdr.enabled);
                ReadWindows();
                Ctx.Brightness?.Refresh();   // the main slider switches between SDR brightness and the backlight
                break;
            case Target.WindowsSettings:
                Ctx.SetPanel(null);
                AppLauncher.Open("ms-settings:display");
                break;
            case Target.Settings:
                Ctx.SetPanel(null);
                Ctx.OpenSettings();
                break;
            case Target.Power:
                Ctx.SetPanel(null);
                Ctx.ShowMenu(Apps.Power.Menu());
                break;
        }
        Dirty = true;
    }

    public override void OnWheel(Vector2 p, int delta)
    {
        // Scroll over a volume slider to nudge it, like the system tray.
        float step = delta / 120f * 0.02f;
        if (SliderBox(SoundTile).Inflate(6 * S).Contains(p)) { speaker = (Math.Clamp(speaker.volume + step, 0, 1), false); Ctx.Audio.SetVolume(Audio.Flow.Render, speaker.volume); }
        else if (SliderBox(MicTile).Inflate(6 * S).Contains(p)) { mic = (Math.Clamp(mic.volume + step, 0, 1), false); Ctx.Audio.SetVolume(Audio.Flow.Capture, mic.volume); }
        else if (BrightBox.Inflate(6 * S).Contains(p) && Ctx.Brightness is { Value: float level } brightness) brightness.Set(level + step);
        Dirty = true;
    }
}
