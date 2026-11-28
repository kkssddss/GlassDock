using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using GlassDock.Core;
using Windows.Devices.Geolocation;

namespace GlassDock.SystemInfo;

public sealed record DayForecast(DateTime Date, int Code, double Max, double Min, int RainChance);

public sealed record WeatherReport(string City, double Temperature, int Code, int RainChanceToday, int? UsAqi, List<DayForecast> Days, DateTime Fetched);

/// <summary>
/// Weather, a short forecast and air quality from Open-Meteo (free, no key) for
/// "here" (Windows location, or the network's location as a fallback, like a
/// web search does) and for any cities the user adds. Runs in the background;
/// the UI reads <see cref="Reports"/> and watches <see cref="Version"/>.
/// </summary>
public sealed class Weather
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    readonly ConfigStore store;
    DateTime nextFetch = DateTime.MinValue;
    int running;
    Place? here;

    /// <summary>One report per place: "here" first (when auto location is on), then the added cities.</summary>
    public IReadOnlyList<WeatherReport?> Reports { get; private set; } = [];
    public bool Failed { get; private set; }
    public int Version { get; private set; }
    public string? HereCity => here?.Name;

    public Weather(ConfigStore store) => this.store = store;

    public List<Place> Places()
    {
        var list = new List<Place>();
        var w = store.Config.Weather;
        if (w.Auto && here is not null) list.Add(here);
        list.AddRange(w.Cities);
        return list;
    }

    /// <summary>Fetches at most every 30 minutes (5 after a failure); <see cref="Refresh"/> forces it.</summary>
    public void Tick()
    {
        if (DateTime.Now < nextFetch) return;
        if (Interlocked.Exchange(ref running, 1) == 1) return;
        nextFetch = DateTime.Now.AddMinutes(30);
        _ = Task.Run(async () =>
        {
            try
            {
                if (store.Config.Weather.Auto && here is null)
                {
                    here = await Locate();
                    if (here is not null) Shell.Strings.LocalCity = here.Name;
                }
                var reports = new List<WeatherReport?>();
                foreach (var place in Places())
                {
                    try { reports.Add(await Fetch(place)); }
                    catch (Exception e) { Log.Write($"weather {place.Name}: {e.Message}"); reports.Add(null); }
                }
                Reports = reports;
                Failed = reports.Count == 0 || reports.All(r => r is null);
                if (Failed) nextFetch = DateTime.Now.AddMinutes(5);
            }
            catch (Exception e)
            {
                Log.Write("weather: " + e.Message);
                Failed = true;
                nextFetch = DateTime.Now.AddMinutes(5);
            }
            finally
            {
                Version++;
                Interlocked.Exchange(ref running, 0);
            }
        });
    }

    public void Refresh() => nextFetch = DateTime.MinValue;

    /// <summary>Looks up a city by name (any language); null when nothing matches.</summary>
    public static async Task<(Place place, string timeZone)?> FindCity(string name)
    {
        string url = "https://geocoding-api.open-meteo.com/v1/search?count=1&language=" + (Shell.Strings.Chinese ? "zh" : "en")
            + "&name=" + Uri.EscapeDataString(name.Trim());
        using var geo = JsonDocument.Parse(await Http.GetStringAsync(url));
        if (!geo.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0) return null;
        var r = results[0];
        var place = new Place(r.GetProperty("name").GetString() ?? name, r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble());
        string zone = r.TryGetProperty("timezone", out var tz) ? tz.GetString() ?? "" : "";
        return (place, zone);
    }

    /// <summary>This PC's position: Windows location if allowed, otherwise the network's approximate location.</summary>
    static async Task<Place?> Locate()
    {
        try
        {
            if (await Geolocator.RequestAccessAsync() == GeolocationAccessStatus.Allowed)
            {
                var locator = new Geolocator { DesiredAccuracy = PositionAccuracy.Default };
                var pos = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(10));
                double lat = pos.Coordinate.Point.Position.Latitude, lon = pos.Coordinate.Point.Position.Longitude;
                return new Place(await CityName(lat, lon) ?? Shell.Strings.Here, lat, lon);
            }
        }
        catch (Exception e) { Log.Write("windows location: " + e.Message); }
        try
        {
            using var ip = JsonDocument.Parse(await Http.GetStringAsync("https://ipwho.is/"));
            var root = ip.RootElement;
            if (root.TryGetProperty("success", out var ok) && ok.GetBoolean())
                return new Place(root.GetProperty("city").GetString() ?? Shell.Strings.Here, root.GetProperty("latitude").GetDouble(), root.GetProperty("longitude").GetDouble());
        }
        catch (Exception e) { Log.Write("network location: " + e.Message); }
        return null;
    }

    static async Task<string?> CityName(double lat, double lon)
    {
        try
        {
            string url = $"https://api.bigdatacloud.net/data/reverse-geocode-client?latitude={lat.ToString(CultureInfo.InvariantCulture)}&longitude={lon.ToString(CultureInfo.InvariantCulture)}&localityLanguage={(Shell.Strings.Chinese ? "zh" : "en")}";
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            foreach (var key in new[] { "city", "locality" })
                if (doc.RootElement.TryGetProperty(key, out var v) && v.GetString() is { Length: > 0 } s) return s;
        }
        catch (Exception e) { Log.Write("reverse geocode: " + e.Message); }
        return null;
    }

    async Task<WeatherReport> Fetch(Place place)
    {
        string lat = place.Latitude.ToString(CultureInfo.InvariantCulture);
        string lon = place.Longitude.ToString(CultureInfo.InvariantCulture);
        string unit = store.Config.Weather.Unit == "C" ? "celsius" : "fahrenheit";
        string forecastUrl = $"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}&temperature_unit={unit}" +
            "&current=temperature_2m,weather_code&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max" +
            "&timezone=auto&forecast_days=3";
        using var forecast = JsonDocument.Parse(await Http.GetStringAsync(forecastUrl));
        var current = forecast.RootElement.GetProperty("current");
        var daily = forecast.RootElement.GetProperty("daily");
        var days = new List<DayForecast>();
        for (int i = 0; i < daily.GetProperty("time").GetArrayLength(); i++)
        {
            var rain = daily.GetProperty("precipitation_probability_max")[i];
            days.Add(new DayForecast(
                DateTime.ParseExact(daily.GetProperty("time")[i].GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                daily.GetProperty("weather_code")[i].GetInt32(),
                daily.GetProperty("temperature_2m_max")[i].GetDouble(),
                daily.GetProperty("temperature_2m_min")[i].GetDouble(),
                rain.ValueKind == JsonValueKind.Number ? rain.GetInt32() : 0));
        }

        int? aqi = null;
        try
        {
            using var air = JsonDocument.Parse(await Http.GetStringAsync(
                $"https://air-quality-api.open-meteo.com/v1/air-quality?latitude={lat}&longitude={lon}&current=us_aqi"));
            var v = air.RootElement.GetProperty("current").GetProperty("us_aqi");
            if (v.ValueKind == JsonValueKind.Number) aqi = (int)Math.Round(v.GetDouble());
        }
        catch (Exception e) { Log.Write("air quality: " + e.Message); }

        return new WeatherReport(place.Name, current.GetProperty("temperature_2m").GetDouble(), current.GetProperty("weather_code").GetInt32(),
            days.Count > 0 ? days[0].RainChance : 0, aqi, days, DateTime.Now);
    }
}
