using System.Numerics;
using GlassDock.Apps;
using GlassDock.Core;
using GlassDock.Graphics;
using GlassDock.Native;
using GlassDock.SystemInfo;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock.Shell.Parts;

/// <summary>
/// Opens from the clock: month calendar, weather (this place plus added cities), world
/// clock (this PC's time zone first), today's events, and a calculator (click its keys or
/// just type, e.g. 12*3 Enter). Cities are added right here: click +, type, Enter. A
/// Google calendar is added without signing in: the tile walks through copying the
/// calendar's private iCal address from Google Calendar's settings and pasting it.
/// </summary>
public sealed class ClockPanel : PanelPart
{
    enum Edit { None, WeatherCity, ClockCity, Calendar }
    enum Hit { None, Prev, Next, WeatherPrev, WeatherNext, AddWeather, AddClock, AddCalendar, OpenGoogle, Key, ClockRow }

    int monthOffset;
    (Hit hit, int index) hover;
    Edit editing;
    string input = "";
    string? inputError;
    bool busy;
    readonly Calculator calc = new();
    // The keypad, five across: what each key types.
    static readonly char[] Keys = ['7', '8', '9', '÷', 'C', '4', '5', '6', '×', '⌫', '1', '2', '3', '−', '%', '±', '0', '.', '+', '='];

    public ClockPanel(ShellContext ctx) : base(ctx) { }

    // Drops from the status block at the top right.
    protected override Box Content => TopBar.PanelSpot(Ctx, 620 * S, 466 * S);
    protected override bool FromBottom => Ctx.StatusInDock;   // opens upward from the time in the Dock
    Box CalendarTile => new(Content.X, Content.Y, 325 * S, 280 * S);
    Box WeatherTile => new(Content.X + 337 * S, Content.Y, 283 * S, 134 * S);
    Box ClockTile => new(Content.X + 337 * S, Content.Y + 146 * S, 283 * S, 134 * S);
    Box EventsTile => new(Content.X, Content.Y + 292 * S, 372 * S, 174 * S);
    Box CalcTile => new(Content.X + 384 * S, Content.Y + 292 * S, 236 * S, 174 * S);

    Box PrevBox => new(CalendarTile.Right - 64 * S, CalendarTile.Y + 8 * S, 24 * S, 24 * S);
    Box NextBox => new(CalendarTile.Right - 36 * S, CalendarTile.Y + 8 * S, 24 * S, 24 * S);
    static Box PlusBox(Box tile, float s) => new(tile.Right - 34 * s, tile.Y + 7 * s, 24 * s, 24 * s);
    Box WeatherPrevBox => new(WeatherTile.Right - 86 * S, WeatherTile.Y + 7 * S, 24 * S, 24 * S);
    Box WeatherNextBox => new(WeatherTile.Right - 60 * S, WeatherTile.Y + 7 * S, 24 * S, 24 * S);
    Box InputBox(Box tile) => new(tile.X + 12 * S, tile.Y + (tile == EventsTile ? 92 : 40) * S, tile.W - 24 * S, 30 * S);
    Box GoogleButton => new(EventsTile.X + 12 * S, EventsTile.Bottom - 38 * S, 170 * S, 28 * S);
    Box ClockRow(int i) => new(ClockTile.X + 8 * S, ClockTile.Y + 34 * S + i * 24 * S, ClockTile.W - 16 * S, 24 * S);
    Box KeyBox(int i)
    {
        var t = CalcTile;
        float gap = 5 * S, w = (t.W - 24 * S - 4 * gap) / 5, h = 23 * S;
        return new Box(t.X + 12 * S + (i % 5) * (w + gap), t.Y + 66 * S + (i / 5) * (h + gap), w, h);
    }

    /// <summary>For screenshots: the steps for adding a Google calendar, and a sum on the calculator.</summary>
    public void PreviewCalendarHelp()
    {
        editing = Edit.Calendar;
        foreach (char k in "128×3") calc.Press(k);
    }

    protected override void OnOpened()
    {
        monthOffset = 0;
        editing = Edit.None;
        Ctx.Weather.Tick();
        Ctx.Calendar.Tick();
    }


    public override void CollectGlass(List<GlassShape> shapes)
    {
        var style = GlassStyle.Panel(S);
        foreach (var tile in new[] { CalendarTile, WeatherTile, ClockTile, EventsTile, CalcTile })
            AddTile(shapes, tile, style, 26 * S);
    }

    protected override void DrawContent(Canvas c)
    {
        float pad = 14 * S;
        DrawCalendar(c, pad);
        DrawWeather(c, pad);
        DrawWorldClock(c, pad);
        DrawEvents(c, pad);
        DrawCalculator(c, pad);
    }

    void Header(Canvas c, Box t, string text, float pad, float rightReserve = 0)
    {
        c.Text(text, t.X + pad, t.Y + pad - 4 * S, t.W - 2 * pad - rightReserve, 20 * S, 12 * S, Ink.Secondary, FontWeight.SemiBold);
    }

    void SmallButton(Canvas c, Box b, Hit hit, Action<Vector2> glyph)
    {
        if (hover.hit == hit) c.FillCircle(b.CenterX, b.CenterY, b.W / 2, Ink.Hover);
        glyph(new Vector2(b.CenterX, b.CenterY));
    }

    void Plus(Canvas c, Box b, Hit hit) => SmallButton(c, b, hit, p =>
    {
        c.Line(p - new Vector2(5 * S, 0), p + new Vector2(5 * S, 0), Ink.Secondary, 1.7f * S);
        c.Line(p - new Vector2(0, 5 * S), p + new Vector2(0, 5 * S), Ink.Secondary, 1.7f * S);
    });

    void DrawInput(Canvas c, Box tile, string placeholder)
    {
        var b = InputBox(tile);
        c.FillRoundRect(b.X, b.Y, b.W, b.H, b.H / 2, new Color4(0, 0, 0, 0.22f));
        c.StrokeRoundRect(b.X, b.Y, b.W, b.H, b.H / 2, new Color4(1, 1, 1, 0.45f), 1);
        string shown = input.Length == 0 ? placeholder : input + (DateTime.Now.Millisecond < 500 ? "|" : "");
        c.Text(shown, b.X + 12 * S, b.Y, b.W - 24 * S, b.H, 12.5f * S, input.Length == 0 ? Ink.Secondary : Ink.Primary);
        if (busy) c.Text("…", b.X, b.Y, b.W - 12 * S, b.H, 12.5f * S, Ink.Secondary, align: TextAlignment.Trailing);
        if (inputError is not null)
            c.Text(inputError, b.X, b.Bottom + 4 * S, b.W, 18 * S, 11 * S, Ink.Orange);
    }

    // ---------- tiles ----------

    void DrawCalendar(Canvas c, float pad)
    {
        var t = CalendarTile;
        var month = new DateTime(Ctx.Now.Year, Ctx.Now.Month, 1).AddMonths(monthOffset);
        Header(c, t, Strings.MonthTitle(month.Year, month.Month), pad, 70 * S);
        SmallButton(c, PrevBox, Hit.Prev, p => Glyphs.ChevronSide(c, p, 4.5f * S, true, S, Ink.Secondary));
        SmallButton(c, NextBox, Hit.Next, p => Glyphs.ChevronSide(c, p, 4.5f * S, false, S, Ink.Secondary));

        float colW = (t.W - 2 * pad) / 7, rowH = 29 * S, top = t.Y + pad + 22 * S;
        for (int d = 0; d < 7; d++)
            c.Text(Strings.WeekdayShort(d), t.X + pad + d * colW, top, colW, 18 * S, 11 * S, Ink.Secondary, align: TextAlignment.Center);
        var start = month.AddDays(-(int)month.DayOfWeek);
        for (int cell = 0; cell < 42; cell++)
        {
            var day = start.AddDays(cell);
            int row = cell / 7, col = cell % 7;
            if (row == 5 && day.Month != month.Month) break;
            float cx = t.X + pad + col * colW + colW / 2, cy = top + 22 * S + row * rowH + rowH / 2;
            bool today = day.Date == Ctx.Now.Date;
            if (today) c.FillCircle(cx, cy, 14.5f * S, Ink.Red);
            c.Text(day.Day.ToString(), cx - colW / 2, cy - rowH / 2, colW, rowH, 12.5f * S,
                day.Month == month.Month ? Ink.Primary : Ink.Dim, today ? FontWeight.Bold : FontWeight.Normal, TextAlignment.Center, shadow: !today);
        }
    }

    int WeatherIndex
    {
        get => Math.Clamp(Ctx.Config.Weather.Selected, 0, Math.Max(0, Ctx.Weather.Reports.Count - 1));
        set => Ctx.Config.Weather.Selected = value;
    }

    void DrawWeather(Canvas c, float pad)
    {
        var t = WeatherTile;
        var reports = Ctx.Weather.Reports;
        var report = reports.Count > 0 ? reports[WeatherIndex] : null;
        Header(c, t, report is null ? Strings.Weather : $"{Strings.Weather} · {report.City}", pad, 96 * S);
        Plus(c, PlusBox(t, S), Hit.AddWeather);
        if (reports.Count > 1)
        {
            SmallButton(c, WeatherPrevBox, Hit.WeatherPrev, p => Glyphs.ChevronSide(c, p, 4 * S, true, S, Ink.Secondary));
            SmallButton(c, WeatherNextBox, Hit.WeatherNext, p => Glyphs.ChevronSide(c, p, 4 * S, false, S, Ink.Secondary));
        }
        if (editing == Edit.WeatherCity) { DrawInput(c, t, Strings.TypeCity); return; }
        if (report is null)
        {
            string msg = Ctx.Weather.Failed ? Strings.WeatherFailed : Ctx.Config.Weather.Auto && Ctx.Weather.HereCity is null ? Strings.Locating : Strings.WeatherLoading;
            c.Text(msg, t.X + pad, t.Y + 44 * S, t.W - 2 * pad, 30 * S, 12.5f * S, Ink.Secondary);
            return;
        }
        float y = t.Y + 40 * S;
        Glyphs.Weather(c, report.Code, t.X + pad + 20 * S, y + 22 * S, 40 * S, Ink.Primary, S);
        c.Text($"{report.Temperature:0}°", t.X + pad + 52 * S, y, 90 * S, 30 * S, 24 * S, Ink.Primary, FontWeight.SemiBold);
        c.Text($"{Strings.WeatherText(report.Code)} · {Strings.RainChance(report.RainChanceToday)}", t.X + pad + 52 * S, y + 28 * S, 170 * S, 18 * S, 11.5f * S, Ink.Secondary);
        if (report.UsAqi is int aqi)
        {
            c.Text(Strings.AirQuality, t.X, y + 2 * S, t.W - pad, 16 * S, 11 * S, Ink.Secondary, align: TextAlignment.Trailing);
            c.Text($"{aqi} · {Strings.AqiText(aqi)}", t.X + t.W / 2, y + 18 * S, t.W / 2 - pad, 20 * S, 13 * S, Ink.Primary, FontWeight.SemiBold, TextAlignment.Trailing);
        }
        float fy = t.Bottom - 30 * S, fx = t.X + pad;
        foreach (var day in report.Days.Skip(1).Take(2))
        {
            string label = day.Date == Ctx.Now.Date.AddDays(1) ? Strings.Tomorrow : Strings.Weekday(day.Date.DayOfWeek);
            c.Text(label, fx, fy, 44 * S, 20 * S, 11.5f * S, Ink.Secondary);
            Glyphs.Weather(c, day.Code, fx + 50 * S, fy + 10 * S, 15 * S, Ink.Secondary, S);
            c.Text($"{day.Max:0}°/{day.Min:0}°", fx + 62 * S, fy, 66 * S, 20 * S, 11.5f * S, Ink.Secondary);
            fx += (t.W - 2 * pad) / 2;
        }
    }

    void DrawWorldClock(Canvas c, float pad)
    {
        var t = ClockTile;
        Header(c, t, Strings.WorldClock, pad, 40 * S);
        Plus(c, PlusBox(t, S), Hit.AddClock);
        if (editing == Edit.ClockCity) { DrawInput(c, t, Strings.TypeCity); return; }
        var cities = Ctx.Config.WorldClocks;
        for (int i = 0; i < cities.Count && i < 4; i++)
        {
            var row = ClockRow(i);
            if (hover.hit == Hit.ClockRow && hover.index == i) c.FillRoundRect(row.X, row.Y, row.W, row.H, 8 * S, new Color4(1, 1, 1, 0.08f));
            c.Text(Strings.CityName(cities[i]), row.X + 6 * S, row.Y, row.W / 2, row.H, 12.5f * S, Ink.Primary);
            c.Text(Strings.Time24(ZoneTime(cities[i])), row.X + row.W / 2, row.Y, row.W / 2 - 6 * S, row.H, 12.5f * S, Ink.Primary, FontWeight.SemiBold, TextAlignment.Trailing);
        }
    }

    DateTime ZoneTime(WorldClockCity city)
    {
        if (city.Zone == WorldClockCity.LocalZone) return Ctx.Now;
        try { return TimeZoneInfo.ConvertTimeFromUtc(Ctx.Now.ToUniversalTime(), TimeZoneInfo.FindSystemTimeZoneById(city.Zone)); }
        catch (Exception) { return Ctx.Now; }
    }

    void DrawEvents(Canvas c, float pad)
    {
        var t = EventsTile;
        if (editing == Edit.Calendar)
        {
            // How to add one, step by step: no signing in, just a private link.
            Header(c, t, Strings.AddCalendar, pad, 40 * S);
            Plus(c, PlusBox(t, S), Hit.AddCalendar);
            string[] steps = [Strings.CalendarStep1, Strings.CalendarStep2, Strings.CalendarStep3];
            for (int i = 0; i < steps.Length; i++)
                c.Text(steps[i], t.X + pad, t.Y + 32 * S + i * 19 * S, t.W - 2 * pad, 19 * S, 11.5f * S, Ink.Secondary);
            DrawInput(c, t, Strings.PasteCalendar);
            var g = GoogleButton;
            c.FillRoundRect(g.X, g.Y, g.W, g.H, g.H / 2, hover.hit == Hit.OpenGoogle ? Ink.Hover : Ink.Fill);
            c.Text(Strings.OpenGoogleCalendar, g.X, g.Y, g.W, g.H, 12 * S, Ink.Primary, align: TextAlignment.Center);
            return;
        }
        Header(c, t, Strings.Today, pad, 40 * S);
        Plus(c, PlusBox(t, S), Hit.AddCalendar);
        if (Ctx.Config.CalendarUrls.Count == 0)
        {
            c.Text(Strings.AddCalendarHint, t.X + pad, t.Y + 44 * S, t.W - 2 * pad, 30 * S, 12.5f * S, Ink.Secondary);
            return;
        }
        var events = Ctx.Calendar.Today;
        if (events.Count == 0)
        {
            c.Text(Strings.NoEvents, t.X + pad, t.Y + 44 * S, t.W - 2 * pad, 30 * S, 12.5f * S, Ink.Secondary);
            return;
        }
        Color4[] colors = [Ink.Blue, Ink.Green, Ink.Orange];
        for (int i = 0; i < events.Count && i < 5; i++)
        {
            var e = events[i];
            float y = t.Y + 34 * S + i * 26 * S;
            c.FillRoundRect(t.X + pad, y + 4 * S, 3 * S, 18 * S, 1.5f * S, colors[i % colors.Length]);
            string when = e.AllDay ? Strings.AllDay : $"{e.Start:HH:mm}–{e.End:HH:mm}";
            c.Text(when, t.X + pad + 12 * S, y, 96 * S, 26 * S, 12 * S, Ink.Secondary);
            c.Text(e.Title, t.X + pad + 110 * S, y, t.W - 124 * S - pad, 26 * S, 12.5f * S, Ink.Primary);
        }
    }

    void DrawCalculator(Canvas c, float pad)
    {
        var t = CalcTile;
        Header(c, t, Strings.Calculator, pad);
        c.Text(calc.Pending, t.X + t.W / 2, t.Y + pad - 4 * S, t.W / 2 - pad, 20 * S, 12 * S, Ink.Secondary, align: TextAlignment.Trailing);
        // The number, shrinking to fit when it's long.
        float size = 26 * S, room = t.W - 2 * pad;
        while (size > 12 * S && c.Measure(calc.Display, size, FontWeight.Light) > room) size -= 1 * S;
        c.Text(calc.Display, t.X + pad, t.Y + 26 * S, room, 34 * S, size, Ink.Primary, FontWeight.Light, TextAlignment.Trailing);
        for (int i = 0; i < Keys.Length; i++)
        {
            var b = KeyBox(i);
            char k = Keys[i];
            bool op = k is '÷' or '×' or '−' or '+' or '=';
            bool lit = op && calc.Op == k;
            bool hovered = hover.hit == Hit.Key && hover.index == i;
            var fill = op ? (lit ? new Color4(1, 1, 1, 0.92f) : new Color4(1f, 0.62f, 0.04f, hovered ? 1f : 0.88f))
                : k is 'C' or '⌫' or '%' or '±' ? new Color4(1, 1, 1, hovered ? 0.34f : 0.24f)
                : hovered ? Ink.Hover : Ink.Fill;
            c.FillRoundRect(b.X, b.Y, b.W, b.H, b.H / 2, fill);
            c.Text(k.ToString(), b.X, b.Y, b.W, b.H, 13.5f * S, lit ? new Color4(1f, 0.62f, 0.04f, 1) : Ink.Primary, FontWeight.SemiBold, TextAlignment.Center, shadow: false);
        }
    }

    // ---------- input ----------

    (Hit, int) HitTest(Vector2 p)
    {
        if (PrevBox.Contains(p)) return (Hit.Prev, 0);
        if (NextBox.Contains(p)) return (Hit.Next, 0);
        if (PlusBox(WeatherTile, S).Contains(p)) return (Hit.AddWeather, 0);
        if (Ctx.Weather.Reports.Count > 1 && WeatherPrevBox.Contains(p)) return (Hit.WeatherPrev, 0);
        if (Ctx.Weather.Reports.Count > 1 && WeatherNextBox.Contains(p)) return (Hit.WeatherNext, 0);
        if (PlusBox(ClockTile, S).Contains(p)) return (Hit.AddClock, 0);
        if (PlusBox(EventsTile, S).Contains(p)) return (Hit.AddCalendar, 0);
        if (Ctx.Config.CalendarUrls.Count == 0 && editing != Edit.Calendar && new Box(EventsTile.X, EventsTile.Y + 36 * S, EventsTile.W, 40 * S).Contains(p)) return (Hit.AddCalendar, 0);
        if (editing == Edit.Calendar && GoogleButton.Contains(p)) return (Hit.OpenGoogle, 0);
        for (int i = 0; i < Keys.Length; i++)
            if (KeyBox(i).Contains(p)) return (Hit.Key, i);
        if (editing != Edit.ClockCity)
            for (int i = 0; i < Ctx.Config.WorldClocks.Count && i < 4; i++)
                if (ClockRow(i).Contains(p)) return (Hit.ClockRow, i);
        return (Hit.None, 0);
    }

    public override void OnPointerMove(Vector2 p)
    {
        var h = HitTest(p);
        if (h != hover) { hover = h; Dirty = true; }
    }

    public override void OnPointerLeave() { hover = (Hit.None, 0); Dirty = true; }

    public override void OnPointerUp(Vector2 p)
    {
        var (hit, index) = HitTest(p);
        switch (hit)
        {
            case Hit.Prev: monthOffset--; break;
            case Hit.Next: monthOffset++; break;
            case Hit.WeatherPrev: WeatherIndex = (WeatherIndex - 1 + Ctx.Weather.Reports.Count) % Ctx.Weather.Reports.Count; Ctx.Store.Save(); break;
            case Hit.WeatherNext: WeatherIndex = (WeatherIndex + 1) % Ctx.Weather.Reports.Count; Ctx.Store.Save(); break;
            case Hit.AddWeather: StartEdit(Edit.WeatherCity); break;
            case Hit.AddClock: StartEdit(Edit.ClockCity); break;
            case Hit.AddCalendar: StartEdit(Edit.Calendar); break;
            case Hit.OpenGoogle: AppLauncher.Open("https://calendar.google.com/calendar/r/settings"); break;
            case Hit.Key: calc.Press(Keys[index]); break;
        }
        Dirty = true;
    }

    public override void OnRightClick(Vector2 p)
    {
        var items = new List<(string?, Action?)>();
        var (hit, index) = HitTest(p);
        if (hit == Hit.ClockRow && Ctx.Config.WorldClocks[index].Zone != WorldClockCity.LocalZone)
            items.Add((Strings.RemoveCity, () => { Ctx.Config.WorldClocks.RemoveAt(index); Ctx.Store.Save(); Dirty = true; }));
        else if (WeatherTile.Contains(p))
        {
            int city = WeatherIndex - (Ctx.Config.Weather.Auto && Ctx.Weather.HereCity is not null ? 1 : 0);
            if (city >= 0 && city < Ctx.Config.Weather.Cities.Count)
                items.Add((Strings.RemoveCity, () => { Ctx.Config.Weather.Cities.RemoveAt(city); WeatherIndex = 0; Ctx.Store.Save(); Ctx.Weather.Refresh(); }));
        }
        else if (EventsTile.Contains(p) && Ctx.Config.CalendarUrls.Count > 0)
            items.Add((Strings.RemoveCalendars, () => { Ctx.Config.CalendarUrls.Clear(); Ctx.Store.Save(); Dirty = true; }));
        if (items.Count > 0) items.Add((null, null));
        Ctx.ShowMenu(items);
    }

    void StartEdit(Edit what)
    {
        editing = editing == what ? Edit.None : what;
        input = "";
        inputError = null;
    }

    public override void OnChar(char ch)
    {
        // Typing with no box open goes to the calculator: 12*3 Enter, Backspace, C.
        if (editing == Edit.None)
        {
            if (ch is (>= '0' and <= '9') or '.' or ',' or '+' or '-' or '*' or 'x' or 'X' or '/' or '=' or '%' or '\r' or '\b' or 'c' or 'C')
            {
                calc.Press(ch);
                Dirty = true;
            }
            return;
        }
        if (busy) return;
        switch (ch)
        {
            case '\b': if (input.Length > 0) input = input[..^1]; break;
            case (char)0x16: input += (Win32.ClipboardText() ?? "").Trim(); break;   // Ctrl+V
            case '\r': Commit(); break;
            default: if (!char.IsControl(ch)) input += ch; break;
        }
        inputError = null;
        Dirty = true;
    }

    void Commit()
    {
        string text = input.Trim();
        if (text.Length == 0) { editing = Edit.None; return; }
        if (editing == Edit.Calendar)
        {
            if (!text.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("webcal", StringComparison.OrdinalIgnoreCase))
            {
                inputError = Strings.BadCalendarLink;
                return;
            }
            Ctx.Config.CalendarUrls.Add(text);
            Ctx.Store.Save();
            Ctx.Calendar.Refresh();
            editing = Edit.None;
            return;
        }
        var what = editing;
        busy = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var found = await Weather.FindCity(text);
                if (found is null) { inputError = Strings.CityNotFound; return; }
                var (place, zone) = found.Value;
                if (what == Edit.WeatherCity)
                {
                    Ctx.Config.Weather.Cities.Add(place);
                    Ctx.Config.Weather.Selected = Ctx.Config.Weather.Cities.Count - 1 + (Ctx.Config.Weather.Auto && Ctx.Weather.HereCity is not null ? 1 : 0);
                    Ctx.Weather.Refresh();
                }
                else if (zone.Length > 0)
                {
                    Ctx.Config.WorldClocks.Add(new WorldClockCity(place.Name, place.Name, zone));
                }
                Ctx.Store.Save();
                editing = Edit.None;
            }
            catch (Exception e)
            {
                Log.Write("find city: " + e.Message);
                inputError = Strings.CityNotFound;
            }
            finally
            {
                busy = false;
                Dirty = true;
            }
        });
    }
}
