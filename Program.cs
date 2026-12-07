using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Shapes = System.Windows.Shapes;

record Config(string City = "Bern", string Country = "CH", int Method = 3,
              int SunriseMinutes = 15, int ZenithMinutes = 10, int SunsetMinutes = 15,
              bool ShowWeather = true, string TemperatureUnit = "celsius",
              double? Latitude = null, double? Longitude = null);

record Geo(string Key, double Lat, double Lon);

record Weather(string Key, DateTime Fetched, double Temp, double Feels, int Humidity, double Wind, int Code, bool IsDay, bool Fahrenheit);

record Win(string Name, DateTime Start, DateTime End, DateTime GreenEnd, DateTime RedStart);

// A time in which prayer is disliked/forbidden (sunrise, zenith, sunset).
record Forbidden(string Name, DateTime Start, DateTime End);

static class Store
{
    public static readonly string Dir = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PrayerSaver");
    public static string ConfigPath => System.IO.Path.Combine(Dir, "config.json");

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static Config LoadConfig()
    {
        System.IO.Directory.CreateDirectory(Dir);
        if (!System.IO.File.Exists(ConfigPath))
            System.IO.File.WriteAllText(ConfigPath,
                JsonSerializer.Serialize(new Config(), new JsonSerializerOptions { WriteIndented = true }));
        return JsonSerializer.Deserialize<Config>(System.IO.File.ReadAllText(ConfigPath)) ?? new Config();
    }

    static readonly string[] Keys = { "Fajr", "Sunrise", "Dhuhr", "Asr", "Sunset", "Maghrib", "Isha" };

    // Always Gregorian, even on locales whose default calendar is Hijri.
    static string D(DateTime d, string f) => d.ToString(f, CultureInfo.InvariantCulture);

    static string Safe(string s) => string.Concat(s.Split(System.IO.Path.GetInvalidFileNameChars())).Trim();

    static Dictionary<string, DateTime> Parse(string json, DateTime d)
    {
        using var doc = JsonDocument.Parse(json);
        var t = doc.RootElement.GetProperty("data").GetProperty("timings");
        var r = new Dictionary<string, DateTime>();
        foreach (var k in Keys)
        {
            var s = t.GetProperty(k).GetString()!.Substring(0, 5);
            r[k] = d.Date + TimeSpan.ParseExact(s, "hh\\:mm", CultureInfo.InvariantCulture);
        }
        return r;
    }

    public static async Task<Dictionary<string, DateTime>> LoadDay(DateTime d, Config c)
    {
        var cache = System.IO.Path.Combine(Dir, $"{D(d, "yyyy-MM-dd")}_{Safe(c.City)}_{Safe(c.Country)}_{c.Method}.json");
        if (System.IO.File.Exists(cache))
        {
            try { return Parse(await System.IO.File.ReadAllTextAsync(cache), d); }
            catch { /* corrupt cache: fetch again */ }
        }
        var url = $"https://api.aladhan.com/v1/timingsByCity/{D(d, "dd-MM-yyyy")}" +
                  $"?city={Uri.EscapeDataString(c.City)}&country={Uri.EscapeDataString(c.Country)}&method={c.Method}";
        var json = await Http.GetStringAsync(url);
        var r = Parse(json, d); // validate before caching
        await System.IO.File.WriteAllTextAsync(cache, json);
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
        var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(c.City)}&count=10" +
                  (iso ? $"&countryCode={Uri.EscapeDataString(c.Country)}" : "");
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        if (!doc.RootElement.TryGetProperty("results", out var res) || res.GetArrayLength() == 0)
            throw new InvalidOperationException("City not found for weather");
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

    // Current conditions from Open-Meteo (free, no API key).
    public static async Task<Weather> LoadWeather(Config c)
    {
        var (lat, lon) = await Locate(c);
        bool f = c.TemperatureUnit.StartsWith("f", StringComparison.OrdinalIgnoreCase);
        var url = "https://api.open-meteo.com/v1/forecast" +
                  $"?latitude={lat.ToString(CultureInfo.InvariantCulture)}&longitude={lon.ToString(CultureInfo.InvariantCulture)}" +
                  "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,is_day" +
                  (f ? "&temperature_unit=fahrenheit&wind_speed_unit=mph" : "");
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        var cur = doc.RootElement.GetProperty("current");
        var w = new Weather(WeatherKey(c), DateTime.Now,
            cur.GetProperty("temperature_2m").GetDouble(),
            cur.GetProperty("apparent_temperature").GetDouble(),
            (int)Math.Round(cur.GetProperty("relative_humidity_2m").GetDouble()),
            cur.GetProperty("wind_speed_10m").GetDouble(),
            cur.GetProperty("weather_code").GetInt32(),
            cur.GetProperty("is_day").GetInt32() == 1,
            f);
        try { await System.IO.File.WriteAllTextAsync(WeatherPath, JsonSerializer.Serialize(w)); } catch { }
        return w;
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

    // Remove cached days older than yesterday so the folder doesn't grow forever.
    public static void Prune(DateTime today)
    {
        try
        {
            foreach (var f in System.IO.Directory.EnumerateFiles(Dir, "????-??-??_*.json"))
            {
                var n = System.IO.Path.GetFileName(f);
                if (DateTime.TryParseExact(n.Substring(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var fd) && fd < today.AddDays(-1))
                    System.IO.File.Delete(f);
            }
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

    public static List<Win> BuildWindows(Dictionary<DateTime, Dictionary<string, DateTime>> days)
    {
        var list = new List<Win>();
        foreach (var (d, t) in days)
        {
            if (!days.TryGetValue(d.AddDays(1), out var n)) continue;

            var night = n["Fajr"] - t["Sunset"];
            var mid = t["Sunset"] + night / 2;
            var third = t["Sunset"] + night / 3;

            var fajrS = t["Fajr"]; var fajrE = t["Sunrise"];
            list.Add(Mk("Fajr", fajrS, fajrE, fajrS + (fajrE - fajrS) / 2, fajrE - M(20)));

            var dhS = t["Dhuhr"]; var dhE = t["Asr"];
            list.Add(Mk("Dhuhr", dhS, dhE, dhS + (dhE - dhS) / 2, dhE - M(30)));

            var asrS = t["Asr"]; var asrE = t["Sunset"];
            list.Add(Mk("Asr", asrS, asrE, asrE - M(40), asrE - M(15)));

            var mgS = t["Maghrib"]; var mgE = t["Isha"]; var mgW = mgE - mgS;
            list.Add(Mk("Maghrib", mgS, mgE, mgS + Mn(M(20), mgW * 0.5), mgE - Mn(M(20), mgW * 0.25)));

            var isS = t["Isha"];
            if (mid > isS) list.Add(Mk("Isha", isS, mid, third, mid - M(30)));
        }
        return list.OrderBy(w => w.Start).ToList();
    }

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
    string? error;
    bool loading;
    DateTime loadedDay, retryAt = DateTime.MaxValue;
    Config cfg = new();
    Weather? weather, shownWeather;
    bool weatherLoading;
    DateTime weatherAt = DateTime.MaxValue;
    object? zoneKey;
    double drawn = -1;
    Color drawnCol;
    readonly TextBlock name, countdown, best, next, clock, dateTb, weatherTb;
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

    static TextBlock Tb(double size, Brush b) => new TextBlock
    {
        FontFamily = new FontFamily("Segoe UI"), FontSize = size, Foreground = b,
        HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center
    };

    public SaverWindow()
    {
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; Topmost = true;
        ShowInTaskbar = false; Background = Brushes.Black; Cursor = Cursors.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = SystemParameters.VirtualScreenLeft; Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth; Height = SystemParameters.VirtualScreenHeight;

        var root = new Canvas();

        double cx = SystemParameters.PrimaryScreenWidth / 2 - SystemParameters.VirtualScreenLeft;
        double cy = SystemParameters.PrimaryScreenHeight / 2 - SystemParameters.VirtualScreenTop + 100;

        var box = new Grid { Width = 460, Height = 460 };
        Canvas.SetLeft(box, cx - 230);
        Canvas.SetTop(box, cy - 230);

        var ring = new Canvas { Width = 460, Height = 460 };
        var track = new Shapes.Ellipse
        {
            Width = 400, Height = 400, Stroke = new SolidColorBrush(Color.FromRgb(34, 34, 34)), StrokeThickness = 14
        };
        Canvas.SetLeft(track, 30); Canvas.SetTop(track, 30);
        arc = new Shapes.Path { StrokeThickness = 14, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };

        ring.Children.Add(track);
        zones = new Shapes.Path[3];
        for (int i = 0; i < 3; i++)
        {
            zones[i] = new Shapes.Path { StrokeThickness = 14, Opacity = 0.3 };
            ring.Children.Add(zones[i]);
        }
        ring.Children.Add(arc);

        name = Tb(52, Brushes.White); countdown = Tb(38, Brushes.White);
        next = Tb(20, Brushes.Gray);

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
        sp.Children.Add(name); sp.Children.Add(countdown); sp.Children.Add(bestPill); sp.Children.Add(next);

        box.Children.Add(ring); box.Children.Add(sp);

        clock = Tb(88, Brushes.White);
        clock.FontWeight = FontWeights.Light;
        dateTb = Tb(28, new SolidColorBrush(Color.FromRgb(170, 170, 170)));
        var head = new StackPanel { Width = 900 };
        weatherTb = Tb(24, new SolidColorBrush(Color.FromRgb(140, 140, 140)));
        weatherTb.FontFamily = new FontFamily("Segoe UI, Segoe UI Symbol");
        weatherTb.Margin = new Thickness(0, 6, 0, 0);
        head.Children.Add(clock); head.Children.Add(dateTb); head.Children.Add(weatherTb);
        Canvas.SetLeft(head, cx - 450);
        Canvas.SetTop(head, cy - 200 - 255);

        root.Children.Add(head);
        root.Children.Add(box);
        Content = root;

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
        catch { weatherAt = DateTime.Now.AddMinutes(5); }
        finally { weatherLoading = false; }
    }

    void ShowWeather(DateTime now)
    {
        // Hide readings older than 3 hours rather than show stale weather.
        var w = weather != null && now - weather.Fetched <= TimeSpan.FromHours(3) ? weather : null;
        if (ReferenceEquals(w, shownWeather) && (w != null || weatherTb.Text.Length == 0)) return;
        shownWeather = w;
        if (w is null) { weatherTb.Text = ""; return; }
        var (icon, text) = Store.Describe(w.Code, w.IsDay);
        var u = w.Fahrenheit ? "°F" : "°C";
        var wind = w.Fahrenheit ? "mph" : "km/h";
        weatherTb.Text = $"{icon}  {Math.Round(w.Temp):0}{u}  {text}  ·  feels {Math.Round(w.Feels):0}°" +
                         $"  ·  {w.Humidity}%  ·  wind {Math.Round(w.Wind):0} {wind}";
    }

    async Task Load()
    {
        loading = true;
        var today = DateTime.Today;
        try
        {
            cfg = Store.LoadConfig();
            var offs = new[] { -1, 0, 1, 2 };
            var tasks = offs.Select(o => Store.LoadDay(today.AddDays(o), cfg)).ToArray();
            try { await Task.WhenAll(tasks); } catch { /* inspected per task below */ }

            var days = new Dictionary<DateTime, Dictionary<string, DateTime>>();
            string? err = null;
            for (int i = 0; i < offs.Length; i++)
            {
                if (tasks[i].IsCompletedSuccessfully) days[today.AddDays(offs[i])] = tasks[i].Result;
                else if (offs[i] == 0) err = tasks[i].Exception?.GetBaseException().Message ?? "Failed to load";
            }
            error = err;
            wins = Store.BuildWindows(days);
            forbidden = Store.BuildForbidden(days, cfg);
            if (cfg.ShowWeather && weatherAt == DateTime.MaxValue)
            {
                // Show the last reading right away; fetch a new one if it is older than 15 min.
                weather = Store.CachedWeather();
                if (weather?.Key != Store.WeatherKey(cfg)) weather = null; // city or unit changed
                weatherAt = weather?.Fetched.AddMinutes(15) ?? DateTime.MinValue;
            }
            Store.Prune(today);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            wins ??= new();
        }
        finally
        {
            loadedDay = today;
            retryAt = error != null ? DateTime.Now.AddMinutes(5) : DateTime.MaxValue;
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
        bestPill.Background = B(Color.FromArgb(40, c.R, c.G, c.B));
        bestPill.BorderBrush = B(Color.FromArgb(140, c.R, c.G, c.B));
        bestPill.Visibility = Visibility.Visible;
    }

    void HideBest() => bestPill.Visibility = Visibility.Collapsed;

    void Tick()
    {
        var now = DateTime.Now;
        clock.Text = now.ToString("HH:mm");
        dateTb.Text = now.ToString("dddd, d MMMM yyyy", CultureInfo.CurrentCulture);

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
            name.Text = "Loading…"; countdown.Text = ""; next.Text = "";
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
            next.Text = $"until {EndLabel[cur.Name]} {cur.End:HH:mm}";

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
            if (nxt is null || prev is null)
            {
                name.Text = "No prayer times"; countdown.Text = "";
                next.Text = error ?? "Check config.json / network";
                arc.Data = null; drawn = -1; HideZones();
                return;
            }
            double total = (nxt.Start - prev.End).TotalSeconds;
            double F(DateTime x) => Math.Clamp((x - prev.End).TotalSeconds / total, 0, 1);
            t = F(now);
            target = nxt.Start;
            col = Grey;
            // Mark the upcoming forbidden times inside this gap (e.g. sunrise and zenith before Dhuhr).
            SetZones(("gap", prev), forbidden.Where(f => f.End > prev.End && f.Start < nxt.Start)
                                    .Select(f => (F(f.Start), F(f.End), Purple)).ToArray());
            name.Text = $"Next: {nxt.Name}";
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