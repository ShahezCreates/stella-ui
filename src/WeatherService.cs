using System;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace Frost;

public class WeatherInfo
{
    public static double R(double v) => Math.Round(v, MidpointRounding.AwayFromZero);
    public double temp { get; set; }
    public double feels { get; set; }
    public int code { get; set; }
    public bool isDay { get; set; }
    public double wind { get; set; }
    public int humidity { get; set; }
    public double? hi { get; set; }
    public double? lo { get; set; }
    public string city { get; set; } = "";
    public string sunrise { get; set; }
    public string sunset { get; set; }
    public string unit { get; set; } = "C";

    public string Description => Describe(code);

    public static string Describe(int code) => code switch
    {
        0 => "Clear", 1 => "Mostly clear", 2 => "Partly cloudy", 3 => "Overcast",
        45 or 48 => "Fog", 51 or 53 or 55 => "Drizzle", 56 or 57 => "Freezing drizzle",
        61 => "Light rain", 63 => "Rain", 65 => "Heavy rain", 66 or 67 => "Freezing rain",
        71 => "Light snow", 73 => "Snow", 75 => "Heavy snow", 77 => "Snow grains",
        80 or 81 => "Rain showers", 82 => "Heavy showers", 85 or 86 => "Snow showers",
        95 => "Thunderstorm", 96 or 99 => "Thunderstorm with hail", _ => "—"
    };

    // clear | partly | cloudy | fog | rain | snow | thunder
    public string Category => code switch
    {
        0 => "clear", 1 or 2 => "partly", 3 => "cloudy", 45 or 48 => "fog",
        >= 51 and <= 67 => "rain", >= 80 and <= 82 => "rain",
        >= 71 and <= 77 => "snow", 85 or 86 => "snow", >= 95 => "thunder", _ => "cloudy"
    };
}

/// <summary>Fetches live weather from Open-Meteo (free, no API key). Location comes from
/// the city in settings, or is estimated from the computer's IP address.</summary>
public class WeatherService : IDisposable
{
    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15) };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 15 * 60 * 1000 };
    double? lat, lon; string city = ""; string locFor = null;

    public WeatherInfo Current { get; private set; }
    public string LastError { get; private set; }
    public event Action<WeatherInfo> Updated;

    public WeatherService()
    {
        http.DefaultRequestHeaders.UserAgent.ParseAdd("StellaUI-Desktop/1.0");
        timer.Tick += async (_, _) => await RefreshAsync();
        timer.Start();
    }

    public async Task RefreshAsync()
    {
        var s = App.Settings;
        try
        {
            string want = s.City?.Trim() ?? "";
            if (lat == null || locFor != want)
            {
                if (want.Length > 0) await GeocodeAsync(want); else await LocateByIpAsync();
                locFor = want;
            }
            if (lat == null) { LastError = "Couldn't find your location"; return; }

            string unit = s.Fahrenheit ? "&temperature_unit=fahrenheit&wind_speed_unit=kmh" : "";
            string url = string.Format(CultureInfo.InvariantCulture,
                "https://api.open-meteo.com/v1/forecast?latitude={0:0.####}&longitude={1:0.####}" +
                "&current=temperature_2m,apparent_temperature,weather_code,is_day,wind_speed_10m,relative_humidity_2m" +
                "&daily=temperature_2m_max,temperature_2m_min,sunrise,sunset&timezone=auto&forecast_days=1{2}", lat, lon, unit);
            using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
            var cur = doc.RootElement.GetProperty("current");
            var daily = doc.RootElement.GetProperty("daily");
            var w = new WeatherInfo
            {
                temp = cur.GetProperty("temperature_2m").GetDouble(),
                feels = cur.GetProperty("apparent_temperature").GetDouble(),
                code = cur.GetProperty("weather_code").GetInt32(),
                isDay = cur.GetProperty("is_day").GetInt32() == 1,
                wind = cur.GetProperty("wind_speed_10m").GetDouble(),
                humidity = cur.TryGetProperty("relative_humidity_2m", out var hu) && hu.ValueKind == JsonValueKind.Number ? hu.GetInt32() : 0,
                hi = First(daily, "temperature_2m_max"),
                lo = First(daily, "temperature_2m_min"),
                sunrise = FirstStr(daily, "sunrise"),
                sunset = FirstStr(daily, "sunset"),
                city = city,
                unit = s.Fahrenheit ? "F" : "C"
            };
            Current = w; LastError = null;
            Updated?.Invoke(w);
        }
        catch (Exception ex) { LastError = ex.Message; }
    }

    static double? First(JsonElement daily, string name) =>
        daily.TryGetProperty(name, out var a) && a.GetArrayLength() > 0 && a[0].ValueKind == JsonValueKind.Number ? a[0].GetDouble() : null;
    static string FirstStr(JsonElement daily, string name) =>
        daily.TryGetProperty(name, out var a) && a.GetArrayLength() > 0 ? a[0].GetString() : null;

    async Task GeocodeAsync(string name)
    {
        string url = "https://geocoding-api.open-meteo.com/v1/search?count=1&language=en&format=json&name=" + Uri.EscapeDataString(name);
        using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
        if (doc.RootElement.TryGetProperty("results", out var r) && r.GetArrayLength() > 0)
        {
            lat = r[0].GetProperty("latitude").GetDouble();
            lon = r[0].GetProperty("longitude").GetDouble();
            city = r[0].GetProperty("name").GetString();
        }
        else { lat = null; LastError = "City not found"; }
    }

    async Task LocateByIpAsync()
    {
        try
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync("https://get.geojs.io/v1/ip/geo.json"));
            var r = doc.RootElement;
            lat = double.Parse(r.GetProperty("latitude").GetString(), CultureInfo.InvariantCulture);
            lon = double.Parse(r.GetProperty("longitude").GetString(), CultureInfo.InvariantCulture);
            city = r.TryGetProperty("city", out var c) ? c.GetString() : "";
            return;
        }
        catch { }
        try
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync("https://ipapi.co/json/"));
            var r = doc.RootElement;
            lat = r.GetProperty("latitude").GetDouble();
            lon = r.GetProperty("longitude").GetDouble();
            city = r.TryGetProperty("city", out var c) ? c.GetString() : "";
        }
        catch { }
    }

    public void Dispose() { timer.Dispose(); http.Dispose(); }
}
