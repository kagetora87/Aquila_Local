using System.Globalization;
using System.Text.Json;

namespace AquilaLocal.Companion;

/// <summary>The weather right now in one town (from Open-Meteo, which needs no account).</summary>
public sealed record WeatherNow(
    string Town,
    double Temperature,
    double FeelsLike,
    double High,
    double Low,
    int Code,
    bool IsDay,
    double Wind,
    int Humidity,
    int UtcOffsetSeconds,
    bool Fahrenheit,
    DateTimeOffset FetchedAt)
{
    public string Unit => Fahrenheit ? "°F" : "°C";

    public string WindUnit => Fahrenheit ? "mph" : "km/h";

    public string Kind => WeatherCodes.Kind(Code);

    public string Words => WeatherCodes.Words(Code, IsDay);

    /// <summary>The time in that town now.</summary>
    public DateTimeOffset LocalTime(DateTimeOffset now) => now.ToOffset(TimeSpan.FromSeconds(UtcOffsetSeconds));

    public static string Degrees(double t) => Math.Round(t).ToString("0", CultureInfo.InvariantCulture) + "°";

    /// <summary>One line for the companion's message: the real weather (and the time there if it differs from yours).</summary>
    public string Line(DateTimeOffset now, TimeSpan yourOffset)
    {
        string time = UtcOffsetSeconds != (int)yourOffset.TotalSeconds
            ? "; it's " + LocalTime(now).ToString("dddd h:mm tt", CultureInfo.InvariantCulture) + " there"
            : "";
        return "[Real weather where you are (" + Town + "): " + Degrees(Temperature) + Unit[1..] + ", " + Words.ToLowerInvariant()
            + ", feels like " + Degrees(FeelsLike) + Unit[1..] + ", high " + Degrees(High) + " low " + Degrees(Low) + time + ". Let it colour the scene naturally; don't report it.]";
    }
}

/// <summary>WMO weather codes in plain words, and which little picture shows them.</summary>
public static class WeatherCodes
{
    public static string Kind(int code) => code switch
    {
        0 => "clear",
        1 or 2 => "partly",
        3 => "cloudy",
        45 or 48 => "fog",
        51 or 53 or 55 or 56 or 57 => "drizzle",
        61 or 63 or 65 or 66 or 67 or 80 or 81 or 82 => "rain",
        71 or 73 or 75 or 77 or 85 or 86 => "snow",
        95 or 96 or 99 => "storm",
        _ => "cloudy"
    };

    public static string Words(int code, bool isDay) => code switch
    {
        0 => isDay ? "Sunny" : "Clear",
        1 => isDay ? "Mostly sunny" : "Mostly clear",
        2 => "Partly cloudy",
        3 => "Cloudy",
        45 => "Fog",
        48 => "Freezing fog",
        51 => "Light drizzle",
        53 => "Drizzle",
        55 => "Heavy drizzle",
        56 or 57 => "Freezing drizzle",
        61 => "Light rain",
        63 => "Rain",
        65 => "Heavy rain",
        66 or 67 => "Freezing rain",
        71 => "Light snow",
        73 => "Snow",
        75 => "Heavy snow",
        77 => "Snow grains",
        80 => "Light showers",
        81 => "Showers",
        82 => "Heavy showers",
        85 or 86 => "Snow showers",
        95 => "Thunderstorm",
        96 or 99 => "Thunderstorm with hail",
        _ => "Cloudy"
    };
}

/// <summary>Reads Open-Meteo's answers (kept apart from the web calls so they can be tested).</summary>
public static class OpenMeteo
{
    public const string GeocodeUrl = "https://geocoding-api.open-meteo.com/v1/search";

    public const string ForecastUrl = "https://api.open-meteo.com/v1/forecast";

    /// <summary>"Seattle, Washington, USA" → search for "Seattle", then prefer the result whose state and country fit the rest.</summary>
    public static string SearchName(string town)
    {
        string first = (town ?? "").Split(',')[0].Trim();
        return first.Length > 80 ? first[..80] : first;
    }

    /// <summary>
    /// The search for a town: up to 100 results (a common name like "Warren" has dozens), kept to the country when
    /// the town names one. <paramref name="suffix"/> (" Township", or "Township of " in front) is for another try when no result fits.
    /// </summary>
    public static string GeocodeQuery(string town, string suffix = "")
    {
        string country = CountryCode(town);
        string name = suffix.EndsWith(' ') ? suffix + SearchName(town) : SearchName(town) + suffix;
        return GeocodeUrl + "?name=" + Uri.EscapeDataString(name) + "&count=100&language=en&format=json" + (country.Length > 0 ? "&countryCode=" + country : "");
    }

    /// <summary>The two-letter country code the town names (or implies with a US state), or "".</summary>
    public static string CountryCode(string town)
    {
        foreach (string part in (town ?? "").Split(',').Skip(1).Select(p => p.Trim().ToLowerInvariant()))
        {
            if (part is "usa" or "us" or "united states" or "united states of america" || States.ContainsKey(part) || States.ContainsValue(part))
            {
                return "US";
            }
            if (part is "uk" or "united kingdom" or "england" or "scotland" or "wales" or "northern ireland")
            {
                return "GB";
            }
            if (part is "canada")
            {
                return "CA";
            }
        }
        return "";
    }

    public static string ForecastQuery(double lat, double lon, bool fahrenheit) =>
        ForecastUrl + "?latitude=" + lat.ToString("0.####", CultureInfo.InvariantCulture) + "&longitude=" + lon.ToString("0.####", CultureInfo.InvariantCulture)
        + "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,is_day,wind_speed_10m"
        + "&daily=temperature_2m_max,temperature_2m_min&forecast_days=1&timezone=auto"
        + (fahrenheit ? "&temperature_unit=fahrenheit&wind_speed_unit=mph" : "");

    /// <summary>The best match for the town, or null: (latitude, longitude, short name like "Seattle, Washington").</summary>
    /// <param name="strict">Only a result that fits every state and country the town names; otherwise null.</param>
    public static (double Lat, double Lon, string Name)? ParseGeocode(string json, string town, bool strict = false)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out JsonElement results) || results.ValueKind != JsonValueKind.Array || results.GetArrayLength() == 0)
            {
                return null;
            }
            List<string> rest = (town ?? "").Split(',').Skip(1).Select(p => p.Trim().ToLowerInvariant()).Where(p => p.Length > 0).ToList();
            JsonElement best = results[0];
            int bestScore = -1;
            foreach (JsonElement r in results.EnumerateArray())
            {
                string admin = Str(r, "admin1").ToLowerInvariant();
                string country = Str(r, "country").ToLowerInvariant();
                string code = Str(r, "country_code").ToLowerInvariant();
                int score = 0;
                foreach (string part in rest)
                {
                    if (admin.Length > 0 && (admin == part || admin.StartsWith(part, StringComparison.Ordinal) || StateCode(admin) == part))
                    {
                        score += 2;
                    }
                    if (country == part || code == part || (code == "us" && part is "usa" or "united states" or "us") || (code == "gb" && part is "uk" or "england" or "scotland" or "wales"))
                    {
                        score += 2;
                    }
                }
                if (score > bestScore)
                {
                    best = r;
                    bestScore = score;
                }
            }
            if (strict && bestScore < 2 * rest.Count)
            {
                return null;
            }
            double lat = best.GetProperty("latitude").GetDouble();
            double lon = best.GetProperty("longitude").GetDouble();
            string name = Str(best, "name");
            string region = Str(best, "admin1");
            return (lat, lon, region.Length > 0 && region != name ? name + ", " + region : name);
        }
        catch (Exception ex) when (ex is JsonException || ex is KeyNotFoundException || ex is InvalidOperationException || ex is FormatException)
        {
            return null;
        }
    }

    public static WeatherNow? ParseForecast(string json, string town, bool fahrenheit, DateTimeOffset now)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            JsonElement c = root.GetProperty("current");
            JsonElement d = root.GetProperty("daily");
            int offset = root.TryGetProperty("utc_offset_seconds", out JsonElement o) && o.TryGetInt32(out int off) ? off : 0;
            return new WeatherNow(
                town,
                c.GetProperty("temperature_2m").GetDouble(),
                c.TryGetProperty("apparent_temperature", out JsonElement a) && a.ValueKind == JsonValueKind.Number ? a.GetDouble() : c.GetProperty("temperature_2m").GetDouble(),
                d.GetProperty("temperature_2m_max")[0].GetDouble(),
                d.GetProperty("temperature_2m_min")[0].GetDouble(),
                c.GetProperty("weather_code").GetInt32(),
                !c.TryGetProperty("is_day", out JsonElement day) || day.ValueKind != JsonValueKind.Number || day.GetInt32() == 1,
                c.TryGetProperty("wind_speed_10m", out JsonElement w) && w.ValueKind == JsonValueKind.Number ? w.GetDouble() : 0,
                c.TryGetProperty("relative_humidity_2m", out JsonElement h) && h.ValueKind == JsonValueKind.Number ? (int)Math.Round(h.GetDouble()) : 0,
                offset,
                fahrenheit,
                now);
        }
        catch (Exception ex) when (ex is JsonException || ex is KeyNotFoundException || ex is InvalidOperationException || ex is FormatException || ex is IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static readonly Dictionary<string, string> States = new(StringComparer.OrdinalIgnoreCase)
    {
        ["alabama"] = "al", ["alaska"] = "ak", ["arizona"] = "az", ["arkansas"] = "ar", ["california"] = "ca", ["colorado"] = "co", ["connecticut"] = "ct",
        ["delaware"] = "de", ["florida"] = "fl", ["georgia"] = "ga", ["hawaii"] = "hi", ["idaho"] = "id", ["illinois"] = "il", ["indiana"] = "in", ["iowa"] = "ia",
        ["kansas"] = "ks", ["kentucky"] = "ky", ["louisiana"] = "la", ["maine"] = "me", ["maryland"] = "md", ["massachusetts"] = "ma", ["michigan"] = "mi",
        ["minnesota"] = "mn", ["mississippi"] = "ms", ["missouri"] = "mo", ["montana"] = "mt", ["nebraska"] = "ne", ["nevada"] = "nv", ["new hampshire"] = "nh",
        ["new jersey"] = "nj", ["new mexico"] = "nm", ["new york"] = "ny", ["north carolina"] = "nc", ["north dakota"] = "nd", ["ohio"] = "oh", ["oklahoma"] = "ok",
        ["oregon"] = "or", ["pennsylvania"] = "pa", ["rhode island"] = "ri", ["south carolina"] = "sc", ["south dakota"] = "sd", ["tennessee"] = "tn", ["texas"] = "tx",
        ["utah"] = "ut", ["vermont"] = "vt", ["virginia"] = "va", ["washington"] = "wa", ["west virginia"] = "wv", ["wisconsin"] = "wi", ["wyoming"] = "wy",
        ["district of columbia"] = "dc"
    };

    private static string StateCode(string admin) => States.TryGetValue(admin, out string? code) ? code : "";
}
