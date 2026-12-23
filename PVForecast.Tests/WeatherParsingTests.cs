using System.Text.Json;
using System.Xml.Linq;
using PVForecast.Weather;

namespace PVForecast.Tests;

public class WeatherParsingTests
{
    [Fact]
    public void Fmi_accumulations_become_hourly_means_within_one_model_run()
    {
        var hours = FmiWeatherProvider.Parse(XDocument.Load("Fixtures/fmi.xml"));

        // Response of 23.12.2026: model run at 03 UTC. Accumulated 13526.6 J/m2 at 10 UTC and 22527.3 at 11 UTC.
        var hour = Assert.Single(hours, h => h.Start == new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
        Assert.Equal((22527.3 - 13526.6) / 3600, hour.Ghi, 3);
        Assert.Equal(new Span2(3.8, 3.7), hour.Temperature);
        Assert.Equal(new Span2(4.1, 3.92), hour.Wind);
        Assert.Equal(0, hour.Beam);

        var run = new DateTimeOffset(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);
        Assert.All(hours, h =>
        {
            Assert.Equal(run, h.ModelRun);
            Assert.True(h.Start >= run && h.Ghi >= 0 && h.Beam <= h.Ghi && double.IsFinite(h.Temperature.End));
            Assert.True(h.Albedo is null or >= 0.05 and <= 0.9);
        });
        Assert.InRange(hours.Count, 48, 72);
    }

    [Fact]
    public void Open_meteo_values_are_stamped_at_the_end_of_the_hour()
    {
        const string json = """
            {"hourly":{"time":[36000,39600,43200],
            "shortwave_radiation_icon_eu":[100,200,null],"direct_radiation_icon_eu":[40,90,null],
            "temperature_2m_icon_eu":[1,2,3],"wind_speed_10m_icon_eu":[4,5,6],"cloud_cover_icon_eu":[70,80,90]}}
            """;
        var hour = Assert.Single(OpenMeteoWeatherProvider.Parse(JsonDocument.Parse(json)));

        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(36000), hour.Start);
        Assert.Equal((200, 90), (hour.Ghi, hour.Beam));
        Assert.Equal(new Span2(1, 2), hour.Temperature);
        Assert.Equal(WeatherSource.IconEu, hour.Source);
    }
}
