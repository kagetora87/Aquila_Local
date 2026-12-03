using AquilaLocal.Companion;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class WeatherTests
{
    private const string Geo = "{\"results\":[" +
        "{\"name\":\"Portland\",\"latitude\":43.66,\"longitude\":-70.25,\"country\":\"United States\",\"country_code\":\"US\",\"admin1\":\"Maine\"}," +
        "{\"name\":\"Portland\",\"latitude\":45.52,\"longitude\":-122.68,\"country\":\"United States\",\"country_code\":\"US\",\"admin1\":\"Oregon\"}]}";

    [Fact]
    public void The_town_picks_the_result_in_the_right_state_by_name_or_code()
    {
        Assert.Equal("Portland", OpenMeteo.SearchName("Portland, Oregon, USA"));
        Assert.Equal(45.52, OpenMeteo.ParseGeocode(Geo, "Portland, Oregon")!.Value.Lat);
        Assert.Equal("Portland, Oregon", OpenMeteo.ParseGeocode(Geo, "Portland, OR")!.Value.Name);
        Assert.Equal(43.66, OpenMeteo.ParseGeocode(Geo, "Portland, ME")!.Value.Lat);
        Assert.Null(OpenMeteo.ParseGeocode("{}", "Nowhere"));
        Assert.Contains("name=Warren", OpenMeteo.GeocodeQuery("Warren, NJ"));
    }

    [Fact]
    public void A_common_town_name_stays_in_the_state_it_was_given()
    {
        const string warren = "{\"results\":[" +
            "{\"name\":\"Warren\",\"latitude\":42.49,\"longitude\":-83.03,\"country\":\"United States\",\"country_code\":\"US\",\"admin1\":\"Michigan\"}," +
            "{\"name\":\"Warren\",\"latitude\":41.24,\"longitude\":-80.82,\"country\":\"United States\",\"country_code\":\"US\",\"admin1\":\"Ohio\"}]}";
        Assert.Contains("count=100", OpenMeteo.GeocodeQuery("Warren, New Jersey, USA"));
        Assert.Contains("countryCode=US", OpenMeteo.GeocodeQuery("Warren, NJ"));
        Assert.Contains("name=Warren%20Township", OpenMeteo.GeocodeQuery("Warren, New Jersey, USA", " Township"));
        Assert.Contains("name=Township%20of%20Warren", OpenMeteo.GeocodeQuery("Warren, NJ", "Township of "));
        Assert.DoesNotContain("countryCode", OpenMeteo.GeocodeQuery("Paris"));
        Assert.Null(OpenMeteo.ParseGeocode(warren, "Warren, New Jersey, USA", strict: true));
        Assert.NotNull(OpenMeteo.ParseGeocode(warren, "Warren, Ohio", strict: true));
        Assert.Equal(42.49, OpenMeteo.ParseGeocode(warren, "Warren, New Jersey, USA")!.Value.Lat);
    }

    [Fact]
    public void The_forecast_reads_into_words_and_a_line_for_her()
    {
        string json = "{\"utc_offset_seconds\":-18000,\"current\":{\"temperature_2m\":41.6,\"apparent_temperature\":36.2,\"relative_humidity_2m\":81,\"weather_code\":61,\"is_day\":1,\"wind_speed_10m\":7.9}," +
            "\"daily\":{\"temperature_2m_max\":[45.1],\"temperature_2m_min\":[33.8]}}";
        var now = new DateTimeOffset(2026, 12, 1, 23, 0, 0, TimeSpan.Zero);
        WeatherNow w = OpenMeteo.ParseForecast(json, "Warren, New Jersey", true, now)!;
        Assert.Equal("rain", w.Kind);
        Assert.Equal("Light rain", w.Words);
        Assert.Equal("42°", WeatherNow.Degrees(w.Temperature));
        Assert.Equal(18, w.LocalTime(now).Hour);
        string line = w.Line(now, TimeSpan.FromHours(-8));
        Assert.Contains("42°F, light rain", line);
        Assert.Contains("6:00 PM there", line);
        Assert.DoesNotContain("there", w.Line(now, TimeSpan.FromHours(-5)));
        Assert.Null(OpenMeteo.ParseForecast("{\"current\":{}}", "x", true, now));
    }

    [Fact]
    public void Every_code_has_a_picture_kind()
    {
        foreach (int code in new[] { 0, 1, 2, 3, 45, 48, 51, 61, 71, 80, 95, 99, 1234 })
        {
            Assert.Contains(WeatherCodes.Kind(code), new[] { "clear", "partly", "cloudy", "fog", "drizzle", "rain", "snow", "storm" });
        }
        Assert.Equal("Clear", WeatherCodes.Words(0, false));
    }
}
