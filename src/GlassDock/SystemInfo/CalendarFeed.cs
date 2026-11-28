using System.Globalization;
using System.Net.Http;
using GlassDock.Core;

namespace GlassDock.SystemInfo;

public sealed record CalendarEvent(DateTime Start, DateTime End, bool AllDay, string Title, int Feed);

/// <summary>
/// Today's events from iCalendar (.ics) links, the "secret address" that Google
/// Calendar, Outlook and iCloud can all publish. Handles time zones given as UTC
/// or as Windows/IANA ids, all-day events, and common recurrence rules.
/// </summary>
public sealed class CalendarFeed
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    readonly ConfigStore store;
    DateTime nextFetch = DateTime.MinValue;
    int running;

    public List<CalendarEvent> Today { get; private set; } = [];
    public int Version { get; private set; }

    public CalendarFeed(ConfigStore store) => this.store = store;

    public void Refresh() => nextFetch = DateTime.MinValue;

    public void Tick()
    {
        var urls = store.Config.CalendarUrls;
        if (urls.Count == 0 || DateTime.Now < nextFetch) return;
        if (Interlocked.Exchange(ref running, 1) == 1) return;
        nextFetch = DateTime.Now.AddMinutes(15);
        _ = Task.Run(async () =>
        {
            var all = new List<CalendarEvent>();
            for (int i = 0; i < urls.Count; i++)
            {
                try
                {
                    string url = urls[i].Replace("webcal://", "https://", StringComparison.OrdinalIgnoreCase);
                    all.AddRange(EventsOn(Parse(await Http.GetStringAsync(url), i), DateTime.Today));
                }
                catch (Exception e) { Log.Write($"calendar {i}: {e.Message}"); }
            }
            Today = all.OrderBy(e => !e.AllDay).ThenBy(e => e.Start).ToList();
            Version++;
            Interlocked.Exchange(ref running, 0);
        });
    }

    sealed class RawEvent
    {
        public DateTime Start, End;
        public bool AllDay;
        public string Title = "";
        public string? Rule;
        public HashSet<DateTime> Exceptions = [];
    }

    static List<RawEvent> Parse(string ics, int feed)
    {
        // Unfold continuation lines (a line starting with a space continues the previous one).
        var lines = new List<string>();
        foreach (var raw in ics.Replace("\r\n", "\n").Split('\n'))
        {
            if ((raw.StartsWith(' ') || raw.StartsWith('\t')) && lines.Count > 0) lines[^1] += raw[1..];
            else lines.Add(raw);
        }

        var events = new List<RawEvent>();
        RawEvent? e = null;
        foreach (var line in lines)
        {
            if (line == "BEGIN:VEVENT") { e = new RawEvent(); continue; }
            if (line == "END:VEVENT") { if (e is not null) events.Add(e); e = null; continue; }
            if (e is null) continue;
            int colon = line.IndexOf(':');
            if (colon < 0) continue;
            string head = line[..colon], value = line[(colon + 1)..];
            string name = head.Split(';')[0];
            switch (name)
            {
                case "SUMMARY": e.Title = Unescape(value); break;
                case "DTSTART": e.Start = ParseTime(head, value, out e.AllDay); break;
                case "DTEND": e.End = ParseTime(head, value, out _); break;
                case "RRULE": e.Rule = value; break;
                case "EXDATE":
                    foreach (var v in value.Split(',')) e.Exceptions.Add(ParseTime(head, v, out _).Date);
                    break;
            }
        }
        foreach (var ev in events)
            if (ev.End == default) ev.End = ev.AllDay ? ev.Start.AddDays(1) : ev.Start.AddHours(1);
        return events;
    }

    static string Unescape(string s) => s.Replace("\\n", " ").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");

    static DateTime ParseTime(string head, string value, out bool allDay)
    {
        allDay = head.Contains("VALUE=DATE") && !head.Contains("VALUE=DATE-TIME") || value.Length == 8;
        if (allDay)
            return DateTime.ParseExact(value[..8], "yyyyMMdd", CultureInfo.InvariantCulture);
        var t = DateTime.ParseExact(value.TrimEnd('Z')[..15], "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        if (value.EndsWith('Z'))
            return DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime();
        int tz = head.IndexOf("TZID=", StringComparison.Ordinal);
        if (tz >= 0)
        {
            string id = head[(tz + 5)..].Split(';')[0].Trim('"');
            try
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById(id);
                return TimeZoneInfo.ConvertTime(t, zone, TimeZoneInfo.Local);
            }
            catch (Exception)
            {
                if (TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out string? win))
                    try { return TimeZoneInfo.ConvertTime(t, TimeZoneInfo.FindSystemTimeZoneById(win), TimeZoneInfo.Local); } catch (Exception) { }
            }
        }
        return t;   // floating time: already local
    }

    static IEnumerable<CalendarEvent> EventsOn(List<RawEvent> events, DateTime day)
    {
        int feed = 0;
        foreach (var e in events)
        {
            var length = e.End - e.Start;
            foreach (var start in Occurrences(e, day))
            {
                var end = start + length;
                if (start < day.AddDays(1) && end > day)
                    yield return new CalendarEvent(start, end, e.AllDay, e.Title, feed);
            }
        }
    }

    /// <summary>Start times of the event that could touch the given day (recurrence: DAILY/WEEKLY/MONTHLY/YEARLY).</summary>
    static IEnumerable<DateTime> Occurrences(RawEvent e, DateTime day)
    {
        if (e.Rule is null) { yield return e.Start; yield break; }

        var parts = e.Rule.Split(';').Select(p => p.Split('=')).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
        string freq = parts.GetValueOrDefault("FREQ", "");
        int interval = int.TryParse(parts.GetValueOrDefault("INTERVAL"), out int iv) ? Math.Max(1, iv) : 1;
        int? count = int.TryParse(parts.GetValueOrDefault("COUNT"), out int c) ? c : null;
        DateTime? until = parts.TryGetValue("UNTIL", out var u) ? ParseTime("", u, out _) : null;
        var byDay = parts.TryGetValue("BYDAY", out var bd)
            ? bd.Split(',').Select(d => d[^2..]).Select(d => d switch { "MO" => DayOfWeek.Monday, "TU" => DayOfWeek.Tuesday, "WE" => DayOfWeek.Wednesday, "TH" => DayOfWeek.Thursday, "FR" => DayOfWeek.Friday, "SA" => DayOfWeek.Saturday, _ => DayOfWeek.Sunday }).ToHashSet()
            : null;

        int produced = 0;
        var cursor = e.Start;
        var lastDay = day.AddDays(1);
        for (int guard = 0; guard < 5000 && cursor < lastDay; guard++)
        {
            IEnumerable<DateTime> candidates = [cursor];
            if (freq == "WEEKLY" && byDay is not null)
            {
                var weekStart = cursor.AddDays(-(int)cursor.DayOfWeek);
                candidates = Enumerable.Range(0, 7).Select(i => weekStart.AddDays(i)).Where(d => byDay.Contains(d.DayOfWeek) && d >= e.Start);
            }
            foreach (var s in candidates)
            {
                if (until is not null && s > until) yield break;
                if (count is not null && produced >= count) yield break;
                produced++;
                if (!e.Exceptions.Contains(s.Date) && s.Date >= day.AddDays(-7)) yield return s;
            }
            cursor = freq switch
            {
                "DAILY" => cursor.AddDays(interval),
                "WEEKLY" => cursor.AddDays(7 * interval),
                "MONTHLY" => cursor.AddMonths(interval),
                "YEARLY" => cursor.AddYears(interval),
                _ => lastDay,
            };
        }
    }
}
