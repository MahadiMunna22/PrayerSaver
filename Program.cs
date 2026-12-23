using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shapes = System.Windows.Shapes;

record Config(string City = "Bern", string Country = "CH", int Method = 3,
              int SunriseMinutes = 15, int ZenithMinutes = 10, int SunsetMinutes = 15,
              bool ShowWeather = true, string TemperatureUnit = "celsius",
              double? Latitude = null, double? Longitude = null, int RamadanOffsetDays = 0);

record Geo(string Key, double Lat, double Lon);

record Weather(string Key, DateTime Fetched, double Temp, double? Feels, int Humidity, double Wind, int Code, bool IsDay, bool Fahrenheit);

record Win(string Name, DateTime Start, DateTime End, DateTime GreenEnd, DateTime RedStart);

// A time in which prayer is disliked/forbidden (sunrise, zenith, sunset).
record Forbidden(string Name, DateTime Start, DateTime End);

// A day of fasting in Ramadan. Shown from the Maghrib before it until its own Maghrib (iftar).
record Fast(DateTime Start, DateTime Sehri, DateTime End);

static class Store
{
    public static readonly string Dir = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PrayerSaver");
    public static string ConfigPath => System.IO.Path.Combine(Dir, "config.json");

    static readonly HttpClient Http = new(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    // Hand-edited file: forgive key casing, comments and trailing commas.
    static readonly JsonSerializerOptions Lenient = new()
    {
        PropertyNameCaseInsensitive = true, AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip
    };

    public static Config LoadConfig()
    {
        System.IO.Directory.CreateDirectory(Dir);
        if (!System.IO.File.Exists(ConfigPath))
            System.IO.File.WriteAllText(ConfigPath,
                JsonSerializer.Serialize(new Config(), new JsonSerializerOptions { WriteIndented = true }));
        return JsonSerializer.Deserialize<Config>(System.IO.File.ReadAllText(ConfigPath), Lenient) ?? new Config();
    }

    static readonly string[] Keys = { "Fajr", "Sunrise", "Dhuhr", "Asr", "Sunset", "Maghrib", "Isha" };

    // Always Gregorian, even on locales whose default calendar is Hijri.
    static string D(DateTime d, string f) => d.ToString(f, CultureInfo.InvariantCulture);

    static string Safe(string s) => string.Concat(s.Split(System.IO.Path.GetInvalidFileNameChars())).Trim();

    // AlAdhan calendar (12 months of days) → times per date. A day with unusable times is left out.
    static Dictionary<DateTime, Dictionary<string, DateTime>> ParseYear(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var days = new Dictionary<DateTime, Dictionary<string, DateTime>>();
        foreach (var month in doc.RootElement.GetProperty("data").EnumerateObject())
            foreach (var day in month.Value.EnumerateArray())
                try
                {
                    var d = DateTime.ParseExact(day.GetProperty("date").GetProperty("gregorian").GetProperty("date").GetString()!,
                        "dd-MM-yyyy", CultureInfo.InvariantCulture);
                    var t = day.GetProperty("timings");
                    days[d] = InOrder(Keys.ToDictionary(k => k, k => d +
                        TimeSpan.ParseExact(t.GetProperty(k).GetString()!.Substring(0, 5), "hh\\:mm", CultureInfo.InvariantCulture)));
                }
                catch { }
        return days.Count > 0 ? days : throw new InvalidOperationException("No prayer times received");
    }

    // Far north in summer, sunset and Isha can fall after midnight.
    static Dictionary<string, DateTime> InOrder(Dictionary<string, DateTime> t)
    {
        string[] order = { "Dhuhr", "Asr", "Sunset", "Maghrib", "Isha" };
        for (int i = 1; i < order.Length; i++)
            if (t[order[i]] < t[order[i - 1]]) t[order[i]] = t[order[i]].AddDays(1);
        return t;
    }

    // Fajr angle, Isha angle or minutes after Maghrib, Maghrib angle or minutes after sunset. Keyed by AlAdhan method.
    // shortcut: Moonsighting (15) and custom (99) use method 3 offline, add their rules if someone needs them.
    static readonly Dictionary<int, (double Fajr, double Isha, double IshaMin, double Maghrib, double MaghribMin)> Methods = new()
    {
        [0] = (16, 14, 0, 4, 0), [1] = (18, 18, 0, 0, 0), [2] = (15, 15, 0, 0, 0), [3] = (18, 17, 0, 0, 0),
        [4] = (18.5, 0, 90, 0, 0), [5] = (19.5, 17.5, 0, 0, 0), [7] = (17.7, 14, 0, 4.5, 0),
        [8] = (19.5, 0, 90, 0, 0), [9] = (18, 17.5, 0, 0, 0), [10] = (18, 0, 90, 0, 0), [11] = (20, 18, 0, 0, 0),
        [12] = (12, 12, 0, 0, 0), [13] = (18, 17, 0, 0, 0), [14] = (16, 15, 0, 0, 0), [16] = (18.2, 18.2, 0, 0, 0),
        [17] = (20, 18, 0, 0, 0), [18] = (18, 18, 0, 0, 0), [19] = (18, 17, 0, 0, 0), [20] = (20, 18, 0, 0, 0),
        [21] = (19, 17, 0, 0, 0), [22] = (18, 0, 77, 0, 3), [23] = (18, 18, 0, 0, 5),
    };

    // Offline fallback: times for a day from the sun's position (praytimes.org formulas, as used by AlAdhan).
    // Null when the sun does not rise or set that day.
    public static Dictionary<string, DateTime>? CalcDay(DateTime d, double lat, double lon, int method)
    {
        var m = Methods.TryGetValue(method, out var known) ? known : Methods[3];
        const double R = Math.PI / 180;
        static double Mod24(double h) => (h % 24 + 24) % 24;
        double jd = d.Date.ToOADate() + 2415018.5 - lon / 360;
        (double Decl, double Noon) Sun(double hour)
        {
            double D = jd + hour / 24 - 2451545, g = (357.529 + 0.98560028 * D) * R, q = 280.459 + 0.98564736 * D;
            double L = (q + 1.915 * Math.Sin(g) + 0.02 * Math.Sin(2 * g)) * R, e = (23.439 - 0.00000036 * D) * R;
            double ra = Mod24(Math.Atan2(Math.Cos(e) * Math.Sin(L), Math.Cos(L)) / R / 15);
            return (Math.Asin(Math.Sin(e) * Math.Sin(L)), Mod24(12 - (Mod24(q / 15) - ra)));
        }
        // Time at which the sun is `angle` degrees below the horizon, before (-1) or after (+1) noon; NaN if it never is.
        double At(double angle, double hour, int side)
        {
            var (decl, noon) = Sun(hour);
            return noon + side / 15.0 / R * Math.Acos((-Math.Sin(angle * R) - Math.Sin(decl) * Math.Sin(lat * R)) / (Math.Cos(decl) * Math.Cos(lat * R)));
        }
        double sunrise = At(0.833, 6, -1), sunset = At(0.833, 18, 1), night = Mod24(sunrise - sunset);
        if (double.IsNaN(night)) return null;
        // Where twilight lasts all night, it is limited to a share of the night (angle-based rule).
        double Twilight(double angle, double hour, int side)
        {
            double from = side < 0 ? sunrise : sunset, limit = angle / 60 * night, t = At(angle, hour, side);
            return Math.Abs(t - from) <= limit ? t : from + side * limit;
        }
        double maghrib = m.Maghrib > 0 ? Twilight(m.Maghrib, 18, 1) : sunset + m.MaghribMin / 60;
        double asr = At(-Math.Atan(1 / (1 + Math.Tan(Math.Abs(lat * R - Sun(13).Decl)))) / R, 13, 1);
        double local = TimeZoneInfo.Local.GetUtcOffset(d.Date.AddHours(12)).TotalHours - lon / 15;
        DateTime T(double h, double minutes = 0) => d.Date.AddMinutes(Math.Floor(Mod24(h + local + (minutes + 0.5) / 60) * 60));
        // Diyanet adds fixed safety minutes; Umm al-Qura delays Isha by 30 minutes in Ramadan.
        int tr = method == 13 ? 1 : 0;
        double ramadan = method == 4 && IsRamadan(d) ? 30 : 0;
        return InOrder(new()
        {
            ["Fajr"] = T(Twilight(m.Fajr, 5, -1)), ["Sunrise"] = T(sunrise, -7 * tr), ["Dhuhr"] = T(Sun(12).Noon, 5 * tr), ["Asr"] = T(asr, 4 * tr),
            ["Sunset"] = T(sunset, 7 * tr), ["Maghrib"] = T(maghrib, 7 * tr),
            ["Isha"] = T(m.IshaMin > 0 ? maghrib + m.IshaMin / 60 : Twilight(m.Isha, 18, 1), ramadan),
        });
    }

    // A whole year at once, so prayer times keep working without internet.
    public static async Task<Dictionary<DateTime, Dictionary<string, DateTime>>> LoadYear(int year, Config c)
    {
        // Coordinates in the config win over the city name.
        var at = c.Latitude is double la && c.Longitude is double lo
            ? (Lat: la.ToString(CultureInfo.InvariantCulture), Lon: lo.ToString(CultureInfo.InvariantCulture)) : default;
        var place = at.Lat != null ? $"{at.Lat}_{at.Lon}" : $"{Safe(c.City)}_{Safe(c.Country)}";
        var cache = System.IO.Path.Combine(Dir, $"year-{year}_{place}_{c.Method}.json");
        if (System.IO.File.Exists(cache))
        {
            try { return ParseYear(await System.IO.File.ReadAllTextAsync(cache)); }
            catch { /* corrupt cache: fetch again */ }
        }
        var json = await Http.GetStringAsync("https://api.aladhan.com/v1/" + (at.Lat != null
            ? $"calendar/{year}?latitude={at.Lat}&longitude={at.Lon}"
            : $"calendarByCity/{year}?city={Uri.EscapeDataString(c.City)}&country={Uri.EscapeDataString(c.Country)}") + $"&method={c.Method}");
        var r = ParseYear(json); // validate before caching
        try
        {
            // Moving the mouse can end the process mid-write, so never leave a half-written cache.
            await System.IO.File.WriteAllTextAsync(cache + ".tmp", json);
            System.IO.File.Move(cache + ".tmp", cache, true);
        }
        catch { /* still usable without a cache */ }
        return r;
    }

    static string GeoPath => System.IO.Path.Combine(Dir, "location.json");

    // City → coordinates via Open-Meteo geocoding, cached in location.json. Config Latitude/Longitude win.
    public static async Task<(double, double)> Locate(Config c)
    {
        if (c.Latitude is double la && c.Longitude is double lo) return (la, lo);
        var key = $"{c.City}|{c.Country}".ToLowerInvariant();
        try
        {
            var g = JsonSerializer.Deserialize<Geo>(System.IO.File.ReadAllText(GeoPath));
            if (g?.Key == key) return (g.Lat, g.Lon);
        }
        catch { }
        bool iso = c.Country.Length == 2;
        var code = c.Country.Equals("UK", StringComparison.OrdinalIgnoreCase) ? "GB" : c.Country; // ISO name for the UK
        var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(c.City)}&count=10" +
                  (iso ? $"&countryCode={Uri.EscapeDataString(code)}" : "");
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        if (!doc.RootElement.TryGetProperty("results", out var res) || res.GetArrayLength() == 0)
            throw new InvalidOperationException($"city \"{c.City}, {c.Country}\" not found");
        var hit = res.EnumerateArray().FirstOrDefault(r => !iso && r.TryGetProperty("country", out var cn) &&
                      string.Equals(cn.GetString(), c.Country, StringComparison.OrdinalIgnoreCase));
        if (hit.ValueKind != JsonValueKind.Object) hit = res[0];
        var geo = new Geo(key, hit.GetProperty("latitude").GetDouble(), hit.GetProperty("longitude").GetDouble());
        try { await System.IO.File.WriteAllTextAsync(GeoPath, JsonSerializer.Serialize(geo)); } catch { }
        return (geo.Lat, geo.Lon);
    }

    public static string WeatherKey(Config c) =>
        $"{c.City}|{c.Country}|{c.Latitude}|{c.Longitude}|{c.TemperatureUnit}".ToLowerInvariant();

    static string WeatherPath => System.IO.Path.Combine(Dir, "weather.json");

    // Last weather reading, so the screensaver can show it instantly on start.
    public static Weather? CachedWeather()
    {
        try { return JsonSerializer.Deserialize<Weather>(System.IO.File.ReadAllText(WeatherPath)); }
        catch { return null; }
    }

    // Open-Meteo first; MET Norway when it cannot be reached. Both are free and need no API key.
    public static async Task<Weather> LoadWeather(Config c)
    {
        var (lat, lon) = await Locate(c);
        bool f = c.TemperatureUnit.StartsWith("f", StringComparison.OrdinalIgnoreCase);
        Weather w;
        try { w = await OpenMeteo(c, lat, lon, f); }
        catch (Exception first)
        {
            try { w = await MetNorway(c, lat, lon, f); }
            catch (Exception second) { throw new InvalidOperationException($"{first.Message} Backup: {second.Message}"); }
        }
        try { await System.IO.File.WriteAllTextAsync(WeatherPath, JsonSerializer.Serialize(w)); } catch { }
        return w;
    }

    static async Task<Weather> OpenMeteo(Config c, double lat, double lon, bool f)
    {
        var url = "https://api.open-meteo.com/v1/forecast" +
                  $"?latitude={lat.ToString(CultureInfo.InvariantCulture)}&longitude={lon.ToString(CultureInfo.InvariantCulture)}" +
                  "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,is_day" +
                  (f ? "&temperature_unit=fahrenheit&wind_speed_unit=mph" : "");
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        var cur = doc.RootElement.GetProperty("current");
        return new Weather(WeatherKey(c), DateTime.Now,
            cur.GetProperty("temperature_2m").GetDouble(),
            cur.GetProperty("apparent_temperature").GetDouble(),
            (int)Math.Round(cur.GetProperty("relative_humidity_2m").GetDouble()),
            cur.GetProperty("wind_speed_10m").GetDouble(),
            cur.GetProperty("weather_code").GetInt32(),
            cur.GetProperty("is_day").GetInt32() == 1,
            f);
    }

    static async Task<Weather> MetNorway(Config c, double lat, double lon, bool f)
    {
        // MET Norway requires a User-Agent and at most 4 decimals.
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.met.no/weatherapi/locationforecast/2.0/compact" +
            $"?lat={lat.ToString("0.####", CultureInfo.InvariantCulture)}&lon={lon.ToString("0.####", CultureInfo.InvariantCulture)}");
        req.Headers.UserAgent.ParseAdd("PrayerSaver/1.0");
        using var res = await Http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var hours = doc.RootElement.GetProperty("properties").GetProperty("timeseries").EnumerateArray().ToList();
        // The forecast can start before the current hour: take the latest entry that has begun.
        var hour = hours.LastOrDefault(h => h.GetProperty("time").GetDateTimeOffset() <= DateTimeOffset.UtcNow);
        if (hour.ValueKind != JsonValueKind.Object) hour = hours[0];
        var data = hour.GetProperty("data");
        var now = data.GetProperty("instant").GetProperty("details");
        var symbol = data.GetProperty("next_1_hours").GetProperty("summary").GetProperty("symbol_code").GetString()!;
        double temp = now.GetProperty("air_temperature").GetDouble(), wind = now.GetProperty("wind_speed").GetDouble(); // °C, m/s
        return new Weather(WeatherKey(c), DateTime.Now,
            f ? temp * 9 / 5 + 32 : temp,
            null, // not provided
            (int)Math.Round(now.GetProperty("relative_humidity").GetDouble()),
            wind * (f ? 2.23694 : 3.6),
            WmoCode(symbol), !symbol.EndsWith("_night"), f);
    }

    // MET Norway symbol (e.g. "lightrainshowers_day") → the closest WMO code used by Describe.
    public static int WmoCode(string symbol)
    {
        var s = symbol.Split('_')[0];
        bool light = s.StartsWith("light"), heavy = s.StartsWith("heavy"), showers = s.Contains("showers");
        if (s.Contains("thunder")) return 95;
        if (s.Contains("sleet")) return 68;
        if (s.Contains("snow")) return showers ? 85 : light ? 71 : heavy ? 75 : 73;
        if (s.Contains("rain")) return showers ? 80 : light ? 61 : heavy ? 65 : 63;
        return s switch { "clearsky" => 0, "fair" => 1, "partlycloudy" => 2, "cloudy" => 3, "fog" => 45, _ => -1 };
    }

    // WMO weather codes → symbol + description.
    public static (string Icon, string Text) Describe(int code, bool isDay) => code switch
    {
        0 => (isDay ? "☀" : "☾", "Clear"),
        1 => (isDay ? "☀" : "☾", "Mainly clear"),
        2 => ("⛅", "Partly cloudy"),
        3 => ("☁", "Overcast"),
        45 or 48 => ("☁", "Fog"),
        51 or 53 or 55 => ("☂", "Drizzle"),
        56 or 57 => ("☂", "Freezing drizzle"),
        61 => ("☂", "Light rain"),
        63 => ("☂", "Rain"),
        65 => ("☂", "Heavy rain"),
        66 or 67 => ("☂", "Freezing rain"),
        68 => ("❄", "Sleet"),
        71 => ("❄", "Light snow"),
        73 => ("❄", "Snow"),
        75 => ("❄", "Heavy snow"),
        77 => ("❄", "Snow grains"),
        80 or 81 or 82 => ("☂", "Rain showers"),
        85 or 86 => ("❄", "Snow showers"),
        95 => ("⚡", "Thunderstorm"),
        96 or 99 => ("⚡", "Thunderstorm, hail"),
        _ => ("·", "Unknown"),
    };

    // Remove past years and the one-day files of earlier versions.
    public static void Prune(DateTime today)
    {
        try
        {
            foreach (var f in System.IO.Directory.EnumerateFiles(Dir, "????-??-??_*.json")) System.IO.File.Delete(f);
            foreach (var f in System.IO.Directory.EnumerateFiles(Dir, "year-????_*.json"))
                if (int.TryParse(System.IO.Path.GetFileName(f).AsSpan(5, 4), out var y) && y < today.AddDays(-1).Year)
                    System.IO.File.Delete(f);
        }
        catch { /* best effort */ }
    }

    static TimeSpan M(double minutes) => TimeSpan.FromMinutes(minutes);
    static TimeSpan Mn(TimeSpan a, TimeSpan b) => a < b ? a : b;
    static DateTime Cl(DateTime v, DateTime lo, DateTime hi) => v < lo ? lo : v > hi ? hi : v;

    static Win Mk(string name, DateTime s, DateTime e, DateTime g, DateTime r)
    {
        g = Cl(g, s, e);
        r = Cl(r, g, e);
        return new Win(name, s, e, g, r);
    }

    public static List<Win> BuildWindows(Dictionary<DateTime, Dictionary<string, DateTime>> days, Config c)
    {
        var list = new List<Win>();
        foreach (var (d, t) in days)
        {
            // Tomorrow missing: today's Fajr is within a couple of minutes, and only Isha depends on it.
            var nextFajr = days.TryGetValue(d.AddDays(1), out var n) ? n["Fajr"] : t["Fajr"].AddDays(1);

            var night = nextFajr.ToUniversalTime() - t["Sunset"].ToUniversalTime(); // real length when the clocks change
            var mid = t["Sunset"] + night / 2;
            var third = t["Sunset"] + night / 3;

            var fajrS = t["Fajr"]; var fajrE = t["Sunrise"];
            list.Add(Mk("Fajr", fajrS, fajrE, fajrS + (fajrE - fajrS) / 2, fajrE - M(20)));

            var dhS = t["Dhuhr"]; var dhE = t["Asr"];
            list.Add(Mk("Dhuhr", dhS, dhE, dhS + (dhE - dhS) / 2, dhE - M(30)));

            var asrS = t["Asr"];
            var asrE = t["Sunset"] - M(Math.Max(0, c.SunsetMinutes)); // the forbidden time before sunset is not part of Asr
            if (asrE < asrS) asrE = asrS;
            list.Add(Mk("Asr", asrS, asrE, t["Sunset"] - M(40), asrE - M(15)));

            var mgS = t["Maghrib"]; var mgE = t["Isha"]; var mgW = mgE - mgS;
            list.Add(Mk("Maghrib", mgS, mgE, mgS + Mn(M(20), mgW * 0.5), mgE - Mn(M(20), mgW * 0.25)));

            var isS = t["Isha"];
            if (mid > isS) list.Add(Mk("Isha", isS, mid, third, mid - M(30)));
        }
        return list.OrderBy(w => w.Start).ToList();
    }

    static bool IsRamadan(DateTime d) => new UmAlQuraCalendar().GetMonth(d) == 9;

    // Each photo in wallpapers/ is shown from its time until the next one.
    public static List<(DateTime Start, string Name)> BuildPhotos(Dictionary<DateTime, Dictionary<string, DateTime>> days) =>
        days.Values.SelectMany(d => new[] { "Fajr", "Sunrise", "Dhuhr", "Asr", "Maghrib", "Isha" }.Select(k => (d[k], k)))
            .OrderBy(p => p.Item1).ToList();

    // Without prayer times, only day and night are told apart.
    public static string PhotoAt(List<(DateTime Start, string Name)> photos, DateTime now) =>
        photos.LastOrDefault(p => p.Start <= now).Name ?? (now.Hour is >= 6 and < 18 ? "Dhuhr" : "Isha");

    public static List<Fast> BuildFasts(Dictionary<DateTime, Dictionary<string, DateTime>> days, Config c) =>
        days.Where(d => IsRamadan(d.Key.AddDays(-c.RamadanOffsetDays)))
            .Select(d => new Fast(days.TryGetValue(d.Key.AddDays(-1), out var eve) ? eve["Maghrib"] : d.Key, d.Value["Fajr"], d.Value["Maghrib"]))
            .ToList();

    public static List<Forbidden> BuildForbidden(Dictionary<DateTime, Dictionary<string, DateTime>> days, Config c)
    {
        var list = new List<Forbidden>();
        foreach (var t in days.Values)
        {
            // Sun rising: from sunrise until it has risen about a spear's length.
            if (c.SunriseMinutes > 0)
                list.Add(new("Sunrise", t["Sunrise"], t["Sunrise"] + M(c.SunriseMinutes)));
            // Sun at its zenith: the minutes just before Dhuhr begins.
            if (c.ZenithMinutes > 0)
                list.Add(new("Zenith", t["Dhuhr"] - M(c.ZenithMinutes), t["Dhuhr"]));
            // Sun setting: from when it yellows until it has set.
            if (c.SunsetMinutes > 0)
                list.Add(new("Sunset", t["Sunset"] - M(c.SunsetMinutes), t["Sunset"]));
        }
        return list.OrderBy(f => f.Start).ToList();
    }
}

class SaverWindow : Window
{
    List<Win>? wins;
    List<Forbidden> forbidden = new();
    List<Fast> fasts = new();
    string? error;
    bool loading, incomplete, missing;
    DateTime loadedDay, retryAt = DateTime.MaxValue;
    Config cfg = new();
    Weather? weather;
    bool weatherLoading;
    string? weatherError;
    DateTime weatherAt = DateTime.MaxValue;
    object? zoneKey;
    double drawn = -1;
    Color drawnCol;
    Image wallpaper = Wallpaper(), oldWallpaper = Wallpaper();
    string? wallpaperShown;
    List<(DateTime Start, string Name)> photos = new();
    readonly TextBlock name, countdown, best, next, clock, dateTb, sehri, sehriInfo, iftar, iftarInfo, weatherTb, weatherInfo, countdownInfo;
    readonly TranslateTransform shift = new();
    readonly Border bestPill;
    readonly Shapes.Path arc;
    readonly Shapes.Path[] zones;
    double shown, spin;
    Point? last;

    static readonly Color Green = Color.FromRgb(46, 204, 113);
    static readonly Color Orange = Color.FromRgb(243, 156, 18);
    static readonly Color Red = Color.FromRgb(231, 76, 60);
    static readonly Color Purple = Color.FromRgb(155, 89, 182);
    static readonly Color Grey = Color.FromRgb(120, 120, 120);

    // Brushes are frozen and reused instead of allocated every frame.
    static readonly Dictionary<Color, SolidColorBrush> Brushes_ = new();
    static SolidColorBrush B(Color c)
    {
        if (!Brushes_.TryGetValue(c, out var b))
        {
            b = new SolidColorBrush(c);
            b.Freeze();
            Brushes_[c] = b;
        }
        return b;
    }

    static readonly Dictionary<string, string> EndLabel = new()
    {
        ["Fajr"] = "sunrise", ["Dhuhr"] = "Asr", ["Asr"] = "sunset",
        ["Maghrib"] = "Isha", ["Isha"] = "midnight"
    };

    static string Fmt(TimeSpan r) => $"{(int)r.TotalHours:00}:{r.Minutes:00}:{r.Seconds:00}";
    static string FmtShort(TimeSpan r) => r.TotalHours >= 1 ? Fmt(r) : $"{r.Minutes:00}:{r.Seconds:00}";

    static Image Wallpaper() => new Image
    {
        Stretch = Stretch.UniformToFill, Opacity = 0,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    // Crossfades to the photo of the current prayer period. Dimmed so the text stays readable.
    void ShowWallpaper(DateTime now)
    {
        var n = Store.PhotoAt(photos, now);
        if (wins is null || n == wallpaperShown) return;
        wallpaperShown = n;
        (wallpaper, oldWallpaper) = (oldWallpaper, wallpaper);
        wallpaper.Source = new BitmapImage(new Uri($"pack://application:,,,/wallpapers/{n.ToLowerInvariant()}.jpg"));
        wallpaper.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, TimeSpan.FromSeconds(2)));
        oldWallpaper.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromSeconds(2)));
    }

    static TextBlock Tb(double size, Brush b) => new TextBlock
    {
        FontFamily = new FontFamily("Segoe UI"), FontSize = size, Foreground = b,
        HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center
    };

    // Caption above a large value, anchored to a corner of the screen.
    static StackPanel Corner(HorizontalAlignment side, VerticalAlignment edge, double maxWidth, TextBlock caption, TextBlock value)
    {
        var p = new StackPanel
        {
            HorizontalAlignment = side, VerticalAlignment = edge,
            Margin = new Thickness(48), MaxWidth = maxWidth
        };
        foreach (var tb in new[] { caption, value })
        {
            tb.HorizontalAlignment = side;
            tb.TextAlignment = side == HorizontalAlignment.Left ? TextAlignment.Left : TextAlignment.Right;
            tb.TextWrapping = TextWrapping.Wrap;
            p.Children.Add(tb);
        }
        value.FontWeight = FontWeights.Light;
        return p;
    }

    public SaverWindow()
    {
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; Topmost = true;
        ShowInTaskbar = false; Background = Brushes.Black; Cursor = Cursors.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = SystemParameters.VirtualScreenLeft; Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth; Height = SystemParameters.VirtualScreenHeight;

        var root = new Canvas { RenderTransform = shift };

        // The stage covers the primary monitor; it shrinks when the screen is too short for the layout.
        double scale = Math.Min(1, SystemParameters.PrimaryScreenHeight / 760);
        double w = SystemParameters.PrimaryScreenWidth / scale, h = SystemParameters.PrimaryScreenHeight / scale;
        var stage = new Grid { Width = w, Height = h, LayoutTransform = new ScaleTransform(scale, scale) };
        Canvas.SetLeft(stage, -SystemParameters.VirtualScreenLeft);
        Canvas.SetTop(stage, -SystemParameters.VirtualScreenTop);

        // Kept outside the drifting root so no black edge shows.
        var back = new Grid
        {
            Width = SystemParameters.PrimaryScreenWidth, Height = SystemParameters.PrimaryScreenHeight, ClipToBounds = true
        };
        back.Children.Add(wallpaper); back.Children.Add(oldWallpaper);
        Canvas.SetLeft(back, -SystemParameters.VirtualScreenLeft);
        Canvas.SetTop(back, -SystemParameters.VirtualScreenTop);

        // Centred, 100 below the middle to leave room for the clock.
        var box = new Grid { Width = 460, Height = 460, Margin = new Thickness(0, 200, 0, 0) };

        var ring = new Canvas { Width = 460, Height = 460 };
        var track = new Shapes.Ellipse
        {
            Width = 414, Height = 414, Stroke = B(Color.FromArgb(38, 255, 255, 255)), StrokeThickness = 14
        };
        Canvas.SetLeft(track, 23); Canvas.SetTop(track, 23);
        arc = new Shapes.Path { StrokeThickness = 14, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };

        ring.Children.Add(track);
        zones = new Shapes.Path[3];
        for (int i = 0; i < 3; i++)
        {
            zones[i] = new Shapes.Path { StrokeThickness = 14, Opacity = 0.3 };
            ring.Children.Add(zones[i]);
        }
        ring.Children.Add(arc);

        name = Tb(52, Brushes.White); countdown = Tb(56, Brushes.White);
        var soft = B(Color.FromRgb(208, 208, 208));
        next = Tb(20, soft);
        next.MaxWidth = 340; next.TextWrapping = TextWrapping.Wrap; // error messages can be long
        countdownInfo = Tb(20, soft);

        best = Tb(20, Brushes.White);
        best.FontWeight = FontWeights.SemiBold;
        bestPill = new Border
        {
            Child = best,
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(18, 5, 18, 6),
            MinWidth = 200,
            Margin = new Thickness(0, 10, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(name); sp.Children.Add(bestPill); sp.Children.Add(next);

        box.Children.Add(ring); box.Children.Add(sp);

        clock = Tb(88, Brushes.White);
        clock.FontWeight = FontWeights.Light;
        dateTb = Tb(28, soft);
        var head = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, h / 2 - 355, 0, 0) };
        head.Children.Add(clock); head.Children.Add(dateTb);

        sehri = Tb(56, Brushes.White); sehriInfo = Tb(20, soft);
        iftar = Tb(56, Brushes.White); iftarInfo = Tb(20, soft);

        weatherTb = Tb(56, Brushes.White);
        weatherTb.FontFamily = new FontFamily("Segoe UI, Segoe UI Symbol");
        weatherInfo = Tb(20, soft);

        double side = Math.Max(200, w / 2 - 230 - 48 - 24); // free width beside the ring
        stage.Children.Add(head);
        stage.Children.Add(box);
        stage.Children.Add(Corner(HorizontalAlignment.Left, VerticalAlignment.Bottom, side, countdownInfo, countdown));
        stage.Children.Add(Corner(HorizontalAlignment.Right, VerticalAlignment.Bottom, side, weatherInfo, weatherTb));
        stage.Children.Add(Corner(HorizontalAlignment.Left, VerticalAlignment.Top, side, sehriInfo, sehri));
        stage.Children.Add(Corner(HorizontalAlignment.Right, VerticalAlignment.Top, side, iftarInfo, iftar));
        root.Children.Add(stage);
        var screen = new Canvas();
        screen.Children.Add(back); screen.Children.Add(root);
        Content = screen;

        MouseMove += (_, e) =>
        {
            var p = e.GetPosition(this);
            if (last is null) { last = p; return; }
            if ((p - last.Value).Length > 8) Application.Current.Shutdown();
        };
        MouseDown += (_, _) => Application.Current.Shutdown();
        KeyDown += (_, _) => Application.Current.Shutdown();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += (_, _) => Tick();
        Loaded += async (_, _) => { timer.Start(); await Load(); };
    }

    async Task LoadWeather()
    {
        weatherLoading = true;
        try
        {
            weather = await Store.LoadWeather(cfg);
            weatherAt = DateTime.Now.AddMinutes(15);
        }
        catch (Exception ex) { weatherError = ex.Message; weatherAt = DateTime.Now.AddMinutes(1); }
        finally { weatherLoading = false; }
    }

    void ShowWeather(DateTime now)
    {
        // Offline, the last reading stays for a day, marked with its time.
        var w = weather != null && now - weather.Fetched <= TimeSpan.FromHours(24) ? weather : null;
        if (w is null)
        {
            weatherTb.Text = "";
            weatherInfo.Text = !cfg.ShowWeather ? "" : weatherError != null ? $"Weather unavailable: {weatherError}" : "Loading weather…";
            return;
        }
        var (icon, text) = Store.Describe(w.Code, w.IsDay);
        var wind = w.Fahrenheit ? "mph" : "km/h";
        weatherTb.Text = $"{icon} {Math.Round(w.Temp):0}{(w.Fahrenheit ? "°F" : "°C")}";
        weatherInfo.Text = $"{text}{(w.Feels is double feels ? $"  ·  feels {Math.Round(feels):0}°" : "")}  ·  {w.Humidity}%  ·  wind {Math.Round(w.Wind):0} {wind}" +
                           (now - w.Fetched > TimeSpan.FromMinutes(30) ? $"  ·  updated {w.Fetched:HH:mm}" : "");
    }

    async Task Load()
    {
        loading = true;
        var today = DateTime.Today;
        try
        {
            cfg = Store.LoadConfig();
            if (cfg.ShowWeather && weatherAt == DateTime.MaxValue)
            {
                // Show the last reading right away; fetch a new one if it is older than 15 min.
                weather = Store.CachedWeather();
                if (weather?.Key != Store.WeatherKey(cfg)) weather = null; // city or unit changed
                weatherAt = weather?.Fetched.AddMinutes(15) ?? DateTime.MinValue;
            }
            // The next year is fetched ahead so the times never run out while offline.
            var range = new[] { -1, 0, 1, 2 }.Select(o => today.AddDays(o)).ToArray();
            var tasks = range.Select(d => d.Year).Append(today.Year + 1).Distinct().Select(y => Store.LoadYear(y, cfg)).ToArray();
            try { await Task.WhenAll(tasks); } catch { /* inspected below */ }

            var loaded = tasks.Where(t => t.IsCompletedSuccessfully).SelectMany(t => t.Result).ToDictionary(d => d.Key, d => d.Value);
            var days = range.Where(loaded.ContainsKey).ToDictionary(d => d, d => loaded[d]);
            var failed = tasks.FirstOrDefault(t => !t.IsCompletedSuccessfully);
            incomplete = failed != null;
            string? err = null;
            missing = days.Count < range.Length;
            if (missing)
            {
                // Never downloaded for this place: calculate instead, and keep retrying the download.
                try
                {
                    var (lat, lon) = await Store.Locate(cfg);
                    foreach (var d in range.Where(d => !days.ContainsKey(d)))
                        if (Store.CalcDay(d, lat, lon, cfg.Method) is { } calculated) days[d] = calculated;
                    if (!days.ContainsKey(today)) err = "The sun does not rise or set here today";
                }
                catch { err = "Offline: connect once, or set Latitude and Longitude in config.json"; }
            }
            error = err;
            // Without today's times, tomorrow's Fajr would wrongly show as the next prayer.
            wins = days.ContainsKey(today) ? Store.BuildWindows(days, cfg) : new();
            forbidden = Store.BuildForbidden(days, cfg);
            fasts = Store.BuildFasts(days, cfg);
            photos = days.ContainsKey(today) ? Store.BuildPhotos(days) : new();
            Store.Prune(today);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            weatherError ??= ex.Message; // unreadable config: weather cannot load either
            wins ??= new();
        }
        finally
        {
            loadedDay = today;
            retryAt = error != null || missing ? DateTime.Now.AddSeconds(30) : incomplete ? DateTime.Now.AddHours(1) : DateTime.MaxValue;
            zoneKey = null;
            loading = false;
        }
    }

    static Geometry ArcGeo(double from, double to)
    {
        double r = 200; var c = new Point(230, 230);
        Point P(double f) => new(c.X + r * Math.Sin(f * 2 * Math.PI), c.Y - r * Math.Cos(f * 2 * Math.PI));
        to = Math.Min(to, from + 0.9999);
        var fig = new PathFigure { StartPoint = P(from) };
        fig.Segments.Add(new ArcSegment(P(to), new Size(r, r), 0, to - from > 0.5, SweepDirection.Clockwise, true));
        return new PathGeometry(new[] { fig });
    }

    void SetZones(object key, params (double from, double to, Color c)[] segs)
    {
        if (Equals(key, zoneKey)) return;
        zoneKey = key;
        for (int i = 0; i < zones.Length; i++)
        {
            if (i < segs.Length && segs[i].to - segs[i].from > 0.001)
            {
                zones[i].Stroke = B(segs[i].c);
                zones[i].Data = ArcGeo(segs[i].from, segs[i].to);
            }
            else zones[i].Data = null;
        }
    }

    void HideZones() { zoneKey = null; foreach (var z in zones) z.Data = null; }

    void SetBest(string text, Color c)
    {
        best.Text = text;
        best.Foreground = B(c);
        bestPill.Background = B(Color.FromArgb(150, 0, 0, 0)); // keeps the label readable on any photo
        bestPill.BorderBrush = B(Color.FromArgb(140, c.R, c.G, c.B));
        bestPill.Visibility = Visibility.Visible;
    }

    void HideBest() => bestPill.Visibility = Visibility.Collapsed;

    void Tick()
    {
        var now = DateTime.Now;
        clock.Text = now.ToString("HH:mm");
        dateTb.Text = now.ToString("dddd, d MMMM yyyy", CultureInfo.CurrentCulture);

        var fast = fasts.FirstOrDefault(f => f.Start <= now && now < f.End);
        sehriInfo.Text = fast is null ? "" : "Sehri ends"; sehri.Text = $"{fast?.Sehri:HH:mm}";
        iftarInfo.Text = fast is null ? "" : "Iftar"; iftar.Text = $"{fast?.End:HH:mm}";

        ShowWallpaper(now);

        // Drift a few pixels every minute to avoid burn-in.
        shift.X = now.Minute % 5 * 2 - 4;
        shift.Y = now.Minute / 5 % 5 * 2 - 4;

        if (cfg.ShowWeather && !weatherLoading && now >= weatherAt) _ = LoadWeather();
        ShowWeather(now);

        // Reload after midnight (screensaver may run for days) or retry after an error.
        if (!loading && wins != null && (loadedDay != now.Date || now >= retryAt)) _ = Load();

        if (wins is null)
        {
            spin = (spin + 0.012) % 1.0;
            arc.Stroke = B(Color.FromRgb(90, 90, 90));
            HideZones(); HideBest();
            arc.Data = ArcGeo(spin, spin + 0.25);
            drawn = -1;
            name.Text = "Loading…"; countdown.Text = ""; countdownInfo.Text = ""; next.Text = "";
            return;
        }

        var cur = wins.FirstOrDefault(w => w.Start <= now && now < w.End);
        var forb = forbidden.FirstOrDefault(f => f.Start <= now && now < f.End);
        double t; DateTime target; Color col;

        if (cur != null)
        {
            double total = (cur.End - cur.Start).TotalSeconds;
            double F(DateTime x) => (x - cur.Start).TotalSeconds / total;
            t = F(now);
            SetZones(("win", cur), (0, F(cur.GreenEnd), Green), (F(cur.GreenEnd), F(cur.RedStart), Orange), (F(cur.RedStart), 1, Red));
            target = cur.End;
            name.Text = cur.Name;
            countdownInfo.Text = $"{cur.Name} ends in";
            var endLabel = cur.Name == "Asr" && cfg.SunsetMinutes > 0 ? "forbidden time" : EndLabel[cur.Name];
            next.Text = $"until {endLabel} {cur.End:HH:mm}";

            col = now < cur.GreenEnd ? Green : now < cur.RedStart ? Orange : Red;
            if (forb != null)
                SetBest($"Forbidden · {forb.Name.ToLowerInvariant()} · {FmtShort(forb.End - now)}", Purple);
            else if (col == Green)
                SetBest($"Best time · {FmtShort(cur.GreenEnd - now)}", Green);
            else if (col == Orange)
                SetBest("Best time passed", Orange);
            else
                SetBest("Last minutes", Red);
        }
        else if (forb != null)
        {
            // Sun rising / at zenith outside any prayer window: no prayer now.
            t = (now - forb.Start) / (forb.End - forb.Start);
            target = forb.End;
            col = Purple;
            SetZones(("forbidden", forb));
            name.Text = forb.Name;
            countdownInfo.Text = "Forbidden time ends in";
            SetBest("Forbidden time · do not pray", Purple);
            var nxt = wins.FirstOrDefault(w => w.Start >= forb.End);
            next.Text = nxt != null && nxt.Start == forb.End
                ? $"{nxt.Name} starts {nxt.Start:HH:mm}"
                : $"ends {forb.End:HH:mm}";
        }
        else
        {
            var nxt = wins.FirstOrDefault(w => w.Start > now);
            var prev = wins.LastOrDefault(w => w.End <= now);
            HideBest();
            if (nxt is null)
            {
                name.Text = "No prayer times"; countdown.Text = ""; countdownInfo.Text = "";
                next.Text = error ?? "Check config.json / network";
                arc.Data = null; drawn = -1; HideZones();
                return;
            }
            var from = prev?.End ?? now.Date; // yesterday may be missing
            double total = (nxt.Start - from).TotalSeconds;
            double F(DateTime x) => Math.Clamp((x - from).TotalSeconds / total, 0, 1);
            t = F(now);
            target = nxt.Start;
            col = Grey;
            // Mark the upcoming forbidden times inside this gap (e.g. sunrise and zenith before Dhuhr).
            SetZones(("gap", from), forbidden.Where(f => f.End > from && f.Start < nxt.Start)
                                    .Select(f => (F(f.Start), F(f.End), Purple)).ToArray());
            name.Text = $"Next: {nxt.Name}";
            countdownInfo.Text = $"{nxt.Name} starts in";
            next.Text = $"starts {nxt.Start:HH:mm}";
        }

        t = Math.Clamp(t, 0, 1);
        shown += (t - shown) * 0.06;
        // Only rebuild the arc geometry when it visibly changes.
        if (Math.Abs(shown - drawn) > 1e-4 || col != drawnCol)
        {
            arc.Stroke = B(col);
            arc.Data = ArcGeo(0, Math.Max(shown, 0.002));
            drawn = shown; drawnCol = col;
        }
        countdown.Text = Fmt(target - now);
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        var mode = args.Length > 0 && args[0].Length >= 2 ? args[0].Substring(0, 2).ToLowerInvariant() : "/c";
        if (mode == "/p") return;
        if (mode == "/s")
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.Run(new SaverWindow());
            return;
        }
        Store.LoadConfig();
        Process.Start(new ProcessStartInfo("notepad.exe", Store.ConfigPath) { UseShellExecute = true });
    }
}