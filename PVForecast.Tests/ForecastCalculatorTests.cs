using PVForecast.Forecasting;
using PVForecast.Solar;
using PVForecast.Weather;

namespace PVForecast.Tests;

public class ForecastCalculatorTests
{
    private static readonly PvSystem South = new(61.5, 23.75, 5000, 30, 180, null, 0, 5);

    public static WeatherHour Hour(DateTimeOffset start, double ghi, double beam, string source = WeatherSource.Fmi, double? albedo = 0.2) =>
        new(start, source, null, ghi, beam, albedo, new(15, 16), new(3, 4), new(50, 60));

    private static DateTimeOffset Utc(int month, int day, int hour = 0) => new(2026, month, day, hour, 0, 0, TimeSpan.Zero);

    /// <summary>A day with an arbitrary share of clear-sky radiation in each hour.</summary>
    private static WeatherHour[] Day(DateTimeOffset date, int seed)
    {
        var random = new Random(seed);
        return Enumerable.Range(0, 24).Select(h =>
        {
            var start = date.AddHours(h);
            var clear = Enumerable.Range(0, 60).Average(m =>
                Atmosphere.ClearSkyGhi(SolarPosition.At(start.AddMinutes(m), South.Latitude, South.Longitude).ApparentZenith));
            var ghi = clear * random.NextDouble();
            return Hour(start, ghi, ghi * random.NextDouble() * 0.8);
        }).ToArray();
    }

    [Theory]
    [InlineData(3, 20)]
    [InlineData(6, 21)]
    [InlineData(9, 22)]
    [InlineData(12, 21)]
    public void Each_hour_keeps_its_radiation_total(int month, int day)
    {
        for (var seed = 0; seed < 20; seed++)
        {
            var hours = Day(Utc(month, day), seed);
            var quarters = ForecastCalculator.Calculate(South, hours);

            Assert.Equal(96, quarters.Count);
            foreach (var hour in hours)
            {
                var parts = quarters.Where(q => q.Time >= hour.Start && q.Time < hour.Start.AddHours(1)).ToArray();
                Assert.Equal(hour.Ghi, parts.Average(p => p.Ghi), 6);
                Assert.All(parts, p => Assert.True(p.PowerW >= 0 && p.Dni is >= 0 and < 1600 && p.Dhi >= 0 && double.IsFinite(p.PowerW)));
            }
        }
    }

    [Fact]
    public void Steady_sky_gives_a_smooth_quarter_hour_curve()
    {
        // Clear June day: half the clear-sky radiation in every hour, so any jump comes from the method itself.
        var hours = Enumerable.Range(0, 24).Select(h =>
        {
            var start = Utc(6, 21).AddHours(h);
            double Mean(Func<DateTimeOffset, double, double> f) => Enumerable.Range(0, 60).Average(m =>
                f(start.AddMinutes(m + 0.5), SolarPosition.At(start.AddMinutes(m + 0.5), South.Latitude, South.Longitude).ApparentZenith));
            var beam = 0.8 * Mean((t, z) => Atmosphere.ClearSkyDni(t, z) * Math.Max(0, Math.Cos(z * Math.PI / 180)));
            return Hour(start, beam + 0.15 * Mean((_, z) => Atmosphere.ClearSkyGhi(z)), beam);
        }).ToArray();

        var power = ForecastCalculator.Calculate(South, hours).Select(q => q.PowerW).ToArray();
        var peak = Array.IndexOf(power, power.Max());

        // Solar noon is at about 10:27 UTC at this longitude.
        Assert.InRange(peak, 40, 43);
        for (var i = 1; i < power.Length; i++)
        {
            if (i <= peak) Assert.True(power[i] >= power[i - 1] - 1, $"dip at {i}");
            else Assert.True(power[i] <= power[i - 1] + 1, $"bump at {i}");
        }
        Assert.InRange(power.Max(), 2500, 4500);
    }

    [Fact]
    public void Inverter_limits_power_and_losses_reduce_it()
    {
        var hours = new[] { Hour(Utc(6, 21, 10), 800, 650) };
        double Power(PvSystem s) => ForecastCalculator.Calculate(s, hours).Average(q => q.PowerW);

        var full = Power(South);
        Assert.Equal(full * 0.9, Power(South with { LossFraction = 0.1 }), 3);
        Assert.Equal(2000, Power(South with { InverterLimitW = 2000 }), 3);
    }

    [Fact]
    public void Radiation_is_averaged_over_independent_models()
    {
        var t = Utc(6, 21, 10);
        var result = ForecastCalculator.Combine(
        [
            Hour(t.AddHours(1), 500, 0, WeatherSource.Ecmwf), Hour(t, 100, 40, WeatherSource.IconEu),
            Hour(t, 900, 900, WeatherSource.MetNordic), Hour(t, 300, 60, WeatherSource.Fmi)
        ]);

        Assert.Equal(["fmi_harmonie+icon_eu", "ecmwf_ifs"], result.Select(h => h.Source));
        Assert.Equal([t, t.AddHours(1)], result.Select(h => h.Start));
        Assert.Equal([(200, 50), (500, 0)], result.Select(h => (h.Ghi, h.Beam)));
    }

    [Fact]
    public void Obstacles_block_direct_sun_only()
    {
        // 45 degrees of obstacle in the east (90), open elsewhere.
        var horizon = new Horizon(Enumerable.Range(0, 24).Select(i => i == 6 ? 45.0 : 0));
        Assert.Equal(0, horizon.VisibleSun(new SolarPosition(60, 60, 90)));
        Assert.Equal(1, horizon.VisibleSun(new SolarPosition(40, 40, 90)));
        Assert.Equal(1, horizon.VisibleSun(new SolarPosition(89, 89, 180)));
        Assert.Equal(1, horizon.VisibleSun(new SolarPosition(89, 89, 359)));

        var walled = South with { Horizon = new Horizon([80]) };
        double Power(PvSystem s, double beam) => ForecastCalculator.Calculate(s, [Hour(Utc(6, 21, 10), 400, beam)]).Average(q => q.PowerW);
        Assert.Equal(Power(South, 0), Power(walled, 0), 6);
        Assert.InRange(Power(walled, 300), 1, Power(South, 300) / 2);
    }

    [Fact]
    public void Ground_reflectivity_carries_over_to_sources_without_it()
    {
        var t = Utc(3, 10, 10);
        var result = ForecastCalculator.Calculate(South,
            [Hour(t, 300, 100, albedo: 0.7), Hour(t.AddHours(1), 300, 100, WeatherSource.IconEu, albedo: null)]);

        Assert.All(result, q => Assert.Equal(0.7, q.Albedo));
    }
}
