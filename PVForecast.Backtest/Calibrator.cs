using System.Globalization;
using PVForecast.Forecasting;
using PVForecast.Settings;
using PVForecast.Solar;
using PVForecast.Weather;

namespace PVForecast.Backtest;

/// <summary>
/// Finds the losses, panel angles and horizon that explain measured production. Uses only hours that every weather
/// source calls clear: then the weather is known well enough for the remaining error to come from the installation.
/// </summary>
public static class Calibrator
{
    public const int Directions = 24;

    /// <param name="weather">Combined weather, sorted by time.</param>
    /// <param name="sources">The separate sources behind it, used to find clear hours.</param>
    public static CalibrationSettings Fit(PvSystem system, IReadOnlyList<WeatherHour> weather,
        IReadOnlyCollection<WeatherHour> sources, IReadOnlyDictionary<DateTimeOffset, double> production)
    {
        // March and October are needed to see the low sun in the south. Winter is left out: snow on the panels would
        // look like shade.
        var clear = sources.Where(h => h.Start.Month is >= 3 and <= 10).GroupBy(h => h.Start)
            .Where(g => g.All(h => IsClear(system, h))).Select(g => g.Key).ToHashSet();
        // Prepared with their neighbours, which shape the hour, but only clear hours with a measurement are scored.
        var hours = weather.Where(h => clear.Contains(h.Start) || clear.Contains(h.Start.AddHours(1)) || clear.Contains(h.Start.AddHours(-1))).ToArray();
        var scored = ForecastCalculator.Prepare(system.Latitude, system.Longitude, hours)
            .Where(i => clear.Contains(i.Time.AddMinutes(-i.Time.Minute)) && production.ContainsKey(i.Time)).ToArray();
        var actual = scored.Select(i => production[i.Time]).ToArray();

        double Cost(double[] p)
        {
            var model = new PvModel(Apply(system, p));
            var sum = 0.0;
            for (var i = 0; i < scored.Length; i++)
            {
                var power = 0.0;
                foreach (var step in scored[i].Steps) power += model.Calculate(step.Time, step.Sun, step.Weather).PowerW;
                // Absolute rather than squared error: a cloud the forecast missed must not pull the result.
                sum += Math.Abs(power / scored[i].Steps.Length - actual[i]);
            }

            // A slight pull towards an open horizon, for directions the sun never shines from.
            return sum / scored.Length + 0.02 * p.Skip(3).Sum();
        }

        // Shade and panel angle can partly imitate each other, so the search starts from several angles.
        var starts =
            from slope in new[] { system.Slope, system.Slope + 15 }
            from azimuth in new[] { system.Azimuth - 15, system.Azimuth, system.Azimuth + 15 }
            select (double[])[system.LossFraction * 100, slope, azimuth, .. new double[Directions]];
        var best = starts.Where(s => s.Index().All(x => IsAllowed(x.Item, x.Index)))
            .AsParallel().Select(start => Search(start, Cost)).MinBy(r => r.Cost).Parameters;
        return ToSettings(best);
    }

    private static (double[] Parameters, double Cost) Search(double[] best, Func<double[], double> costOf)
    {
        var cost = costOf(best);

        bool Try(int parameter, double value)
        {
            if (!IsAllowed(value, parameter)) return false;
            var trial = (double[])best.Clone();
            trial[parameter] = value;
            var trialCost = costOf(trial);
            if (trialCost >= cost - 0.01) return false;
            (best, cost) = (trial, trialCost);
            return true;
        }

        // Coarse to fine. Small nudges cannot find an obstacle that is much higher than the lowest clear sun, so the
        // coarse rounds try every height.
        foreach (var step in new double[] { 5, 2, 1 })
        for (var (round, improved) = (0, true); improved && round < 8; round++)
        {
            improved = false;
            for (var i = 0; i < best.Length; i++)
            {
                if (step == 5 && i >= 3)
                    for (var height = 0; height <= 45; height += 5) improved |= Try(i, height);
                else
                    foreach (var direction in (int[])[1, -1])
                        while (Try(i, best[i] + direction * step)) improved = true;
            }
        }

        return (best, cost);
    }

    private static bool IsAllowed(double value, int parameter) => parameter switch
    {
        0 => value is >= -10 and <= 40,
        1 => value is >= 0 and <= 60,
        2 => value is >= 90 and <= 270,
        _ => value is >= 0 and <= 45
    };

    private static PvSystem Apply(PvSystem system, double[] p) =>
        system with { LossFraction = p[0] / 100, Slope = p[1], Azimuth = p[2], Horizon = new Horizon(p[3..]) };

    private static CalibrationSettings ToSettings(double[] p) => new()
    {
        SystemLossPercent = p[0], Slope = p[1], Azimuth = p[2],
        Horizon = string.Join(' ', p[3..].Select(v => v.ToString(CultureInfo.InvariantCulture)))
    };

    private static bool IsClear(PvSystem system, WeatherHour hour)
    {
        var (ghi, beam) = (0.0, 0.0);
        for (var minute = 2.5; minute < 60; minute += 5)
        {
            var time = hour.Start.AddMinutes(minute);
            var zenith = SolarPosition.At(time, system.Latitude, system.Longitude).ApparentZenith;
            ghi += Atmosphere.ClearSkyGhi(zenith) / 12;
            beam += Atmosphere.ClearSkyDni(time, zenith) * Math.Max(0, Math.Cos(zenith * Math.PI / 180)) / 12;
        }

        return ghi > 15 && hour.Ghi > 0.88 * ghi && hour.Beam > 0.75 * beam;
    }
}
