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
/// Opens from the clock: today's date over this month's calendar, the weather (this place plus added
/// cities) and the world clock (this PC's time zone first). Cities are added right here: click +,
/// type, Enter; right-click one to remove it.
/// </summary>
public sealed class ClockPanel : PanelPart
{
    enum Edit { None, WeatherCity, ClockCity }
    enum Hit { None, WeatherPrev, WeatherNext, AddWeather, AddClock, ClockRow }

    (Hit hit, int index) hover;
    Edit editing;
    string input = "";
    string? inputError;
    bool busy;

    public ClockPanel(ShellContext ctx) : base(ctx) { }

    // Drops from the status block at the top right.
    protected override Box Content => TopBar.PanelSpot(Ctx, 300 * S, CalendarH + (12 + 134 + 12 + 134) * S);
    protected override bool FromBottom => TopBar.OpensUp(Ctx);   // opens upward from the time in the Dock (or low on the screen)
    Box CalendarTile => new(Content.X, Content.Y, Content.W, CalendarH);
    Box WeatherTile => new(Content.X, CalendarTile.Bottom + 12 * S, Content.W, 134 * S);
    Box ClockTile => new(Content.X, WeatherTile.Bottom + 12 * S, Content.W, 134 * S);

    // ---------- the calendar: the date in words, then the month, today ringed ----------
    const float DateRow = 42, HeadRow = 20, DayRow = 21, CalendarEnd = 10;
    float CalendarH => (DateRow + HeadRow + Weeks * DayRow + CalendarEnd) * S;
    DateTime Today => Ctx.Now.Date;
    DateTime MonthStart => new(Today.Year, Today.Month, 1);
    /// <summary>Empty cells before the 1st: the week starts on the day Windows is set to start it on.</summary>
    int Lead => ((int)MonthStart.DayOfWeek - (int)firstDay + 7) % 7;
    int Weeks => (Lead + DateTime.DaysInMonth(Today.Year, Today.Month) + 6) / 7;
    DayOfWeek firstDay = FirstDayOfWeek();

    /// <summary>
    /// The user's first day of the week (Monday in China, Sunday in the US, or what they chose). GlassDock
    /// runs without culture data, where every week would start on Sunday, so Windows is asked.
    /// </summary>
    static DayOfWeek FirstDayOfWeek()
    {
        var buffer = new char[4];
        // LOCALE_IFIRSTDAYOFWEEK: "0" is Monday ... "6" Sunday
        if (GetLocaleInfoEx(null, 0x100C, buffer, buffer.Length) > 1 && buffer[0] is >= '0' and <= '6') return (DayOfWeek)((buffer[0] - '0' + 1) % 7);
        return DayOfWeek.Monday;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetLocaleInfoEx(string? locale, uint type, char[] data, int size);

    static Box PlusBox(Box tile, float s) => new(tile.Right - 34 * s, tile.Y + 7 * s, 24 * s, 24 * s);
    Box WeatherPrevBox => new(WeatherTile.Right - 86 * S, WeatherTile.Y + 7 * S, 24 * S, 24 * S);
    Box WeatherNextBox => new(WeatherTile.Right - 60 * S, WeatherTile.Y + 7 * S, 24 * S, 24 * S);
    Box InputBox(Box tile) => new(tile.X + 12 * S, tile.Y + 40 * S, tile.W - 24 * S, 30 * S);
    Box ClockRow(int i) => new(ClockTile.X + 8 * S, ClockTile.Y + 34 * S + i * 24 * S, ClockTile.W - 16 * S, 24 * S);
    protected override void OnOpened()
    {
        editing = Edit.None;
        firstDay = FirstDayOfWeek();   // the user may have changed it since
        Ctx.Weather.Tick();
    }


    public override void CollectGlass(List<GlassShape> shapes)
    {
        var style = GlassStyle.Panel(S);
        foreach (var tile in new[] { CalendarTile, WeatherTile, ClockTile })
            AddTile(shapes, tile, style, 26 * S);
    }

    protected override void DrawContent(Canvas c)
    {
        float pad = 14 * S;
        DrawCalendar(c, pad);
        DrawWeather(c, pad);
        DrawWorldClock(c, pad);
    }

    void DrawCalendar(Canvas c, float pad)
    {
        var t = CalendarTile;
        var today = Today;
        c.Text(Strings.LongDate(today), t.X + pad, t.Y + 9 * S, t.W - 2 * pad - 50 * S, 26 * S, 15 * S, Ink.Primary, FontWeight.SemiBold);
        c.Text(today.Year.ToString(), t.X, t.Y + 12 * S, t.W - pad, 20 * S, 12 * S, Ink.Secondary, align: TextAlignment.Trailing);
        float cw = (t.W - 2 * pad) / 7, y = t.Y + DateRow * S;
        for (int i = 0; i < 7; i++)
        {
            var day = (DayOfWeek)(((int)firstDay + i) % 7);
            c.Text(Strings.WeekdayLetter(day), t.X + pad + i * cw, y, cw, HeadRow * S, 10.5f * S, Ink.Secondary, FontWeight.SemiBold, TextAlignment.Center);
        }
        y += HeadRow * S;
        int lead = Lead, days = DateTime.DaysInMonth(today.Year, today.Month);
        for (int d = 1; d <= days; d++)
        {
            int cell = lead + d - 1;
            float x = t.X + pad + cell % 7 * cw, top = y + cell / 7 * DayRow * S;
            var date = MonthStart.AddDays(d - 1);
            bool weekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            if (date == today)
            {
                // a red disc with white figures, whatever the glass behind (dark ink would vanish on red)
                c.FillCircle(x + cw / 2, top + DayRow * S / 2, 10.5f * S, Ink.Red);
                bool dark = c.DarkInk;
                c.DarkInk = false;
                c.Text(d.ToString(), x, top, cw, DayRow * S, 12 * S, Ink.Primary, FontWeight.SemiBold, TextAlignment.Center, shadow: false);
                c.DarkInk = dark;
            }
            else c.Text(d.ToString(), x, top, cw, DayRow * S, 12 * S, weekend ? Ink.Secondary : Ink.Primary, align: TextAlignment.Center);
        }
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

    // ---------- input ----------

    (Hit, int) HitTest(Vector2 p)
    {
        if (PlusBox(WeatherTile, S).Contains(p)) return (Hit.AddWeather, 0);
        if (Ctx.Weather.Reports.Count > 1 && WeatherPrevBox.Contains(p)) return (Hit.WeatherPrev, 0);
        if (Ctx.Weather.Reports.Count > 1 && WeatherNextBox.Contains(p)) return (Hit.WeatherNext, 0);
        if (PlusBox(ClockTile, S).Contains(p)) return (Hit.AddClock, 0);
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
        var (hit, _) = HitTest(p);
        switch (hit)
        {
            case Hit.WeatherPrev: WeatherIndex = (WeatherIndex - 1 + Ctx.Weather.Reports.Count) % Ctx.Weather.Reports.Count; Ctx.Store.Save(); break;
            case Hit.WeatherNext: WeatherIndex = (WeatherIndex + 1) % Ctx.Weather.Reports.Count; Ctx.Store.Save(); break;
            case Hit.AddWeather: StartEdit(Edit.WeatherCity); break;
            case Hit.AddClock: StartEdit(Edit.ClockCity); break;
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
        if (editing == Edit.None || busy) return;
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
