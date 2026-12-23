using PVForecast.Solar;
using PVForecast.Weather;

namespace PVForecast.Forecasting;

/// <summary>
/// Turns hourly weather into 15-minute PV power. Weather models give hourly radiation, so within each hour it is
/// spread along the path of the sun. Every hour keeps its radiation total; short-lived clouds are not visible.
/// </summary>
public static class ForecastCalculator
{
    private const int StepsPerInterval = 3;
    private const int IntervalsPerHour = 4;
    private const int StepsPerHour = StepsPerInterval * IntervalsPerHour;
    private const double DefaultAlbedo = 0.2;

    // Beam radiation far above clear-sky level only appears when the sun barely rises and tiny numbers are divided.
    private const double MaxBeamIndex = 1.5;

    // W/m2, hourly mean under a clear sky.
    private const double MinClearSkyForInterpolation = 5;

    /// <summary>
    /// Merges the sources into one hour each, sorted by time. Radiation is the average of the models, because their
    /// cloud errors partly cancel out: in the backtest this beat every single model. FMI and MET Nordic are the same
    /// weather model underneath, so only one of them counts. Everything else comes from the most detailed source.
    /// </summary>
    public static IReadOnlyList<WeatherHour> Combine(IEnumerable<WeatherHour> hours) => hours
        .GroupBy(h => h.Start)
        .OrderBy(g => g.Key)
        .Select(g =>
        {
            var members = g.OrderBy(h => Array.IndexOf(WeatherSource.Priority, h.Source)).ToList();
            if (members[0].Source == WeatherSource.Fmi) members.RemoveAll(h => h.Source == WeatherSource.MetNordic);
            return members[0] with
            {
                Source = string.Join('+', members.Select(h => h.Source)),
                Ghi = members.Average(h => h.Ghi),
                Beam = members.Average(h => h.Beam)
            };
        })
        .ToArray();

    /// <param name="hours">Sorted by time, at most one per hour. Gaps are allowed.</param>
    public static IReadOnlyList<ForecastInterval> Calculate(PvSystem system, IReadOnlyList<WeatherHour> hours) =>
        Calculate(system, Prepare(system.Latitude, system.Longitude, hours));

    /// <summary>
    /// The part that depends on the location but not on the panels. Reuse the result to try many panel setups.
    /// </summary>
    public static IReadOnlyList<PreparedInterval> Prepare(double latitude, double longitude, IReadOnlyList<WeatherHour> hours)
    {
        var shapes = hours.Select(h => new HourShape(latitude, longitude, h)).ToArray();
        var albedo = FillAlbedo(hours);
        var result = new List<PreparedInterval>(hours.Count * IntervalsPerHour);

        for (var i = 0; i < hours.Count; i++)
        {
            var before = i > 0 && hours[i].Start - hours[i - 1].Start == TimeSpan.FromHours(1) ? shapes[i - 1] : null;
            var after = i + 1 < hours.Count && hours[i + 1].Start - hours[i].Start == TimeSpan.FromHours(1) ? shapes[i + 1] : null;
            AddHour(hours[i], shapes[i], before, after, albedo[i], result);
        }

        return result;
    }

    private static void AddHour(WeatherHour hour, HourShape shape, HourShape? before, HourShape? after,
        double albedo, List<PreparedInterval> result)
    {
        // An hour with the sun barely up says nothing useful about its neighbours.
        if (before is { IsRepresentative: false }) before = null;
        if (after is { IsRepresentative: false }) after = null;

        var beam = Spread(shape.Beam, shape.ClearBeam, shape.BeamIndex, before?.BeamIndex, after?.BeamIndex);
        var diffuse = Spread(shape.Diffuse, shape.ClearGhi, shape.DiffuseIndex, before?.DiffuseIndex, after?.DiffuseIndex);

        for (var q = 0; q < IntervalsPerHour; q++)
        {
            var steps = new Step[StepsPerInterval];
            for (var i = 0; i < StepsPerInterval; i++)
            {
                var s = q * StepsPerInterval + i;
                var fraction = (s + 0.5) / StepsPerHour;
                var dni = shape.CosZenith[s] > 0 ? beam[s] / shape.CosZenith[s] : 0;
                steps[i] = new Step(shape.Times[s], shape.Sun[s], new Conditions(beam[s] + diffuse[s], dni, diffuse[s],
                    albedo, hour.Temperature.At(fraction), hour.Wind.At(fraction)));
            }

            var cloud = hour.CloudCover.At((q + 0.5) / IntervalsPerHour);
            result.Add(new PreparedInterval(hour.Start + q * ForecastInterval.Length, hour.Source, hour.ModelRun,
                double.IsNaN(cloud) ? null : cloud, steps));
        }
    }

    public static IReadOnlyList<ForecastInterval> Calculate(PvSystem system, IReadOnlyList<PreparedInterval> intervals)
    {
        var model = new PvModel(system);
        return intervals.Select(interval =>
        {
            var steps = interval.Steps;
            var outputs = Array.ConvertAll(steps, s => model.Calculate(s.Time, s.Sun, s.Weather));
            return new ForecastInterval(interval.Time, outputs.Average(o => o.PowerW), interval.Source, interval.ModelRun,
                steps.Average(s => s.Weather.Ghi), steps.Average(s => s.Weather.Dni), steps.Average(s => s.Weather.Dhi),
                outputs.Average(o => o.Irradiance), steps.Average(s => s.Weather.Temperature),
                outputs.Average(o => o.ModuleTemperature), steps.Average(s => s.Weather.Wind),
                interval.CloudCover, steps[0].Weather.Albedo);
        }).ToArray();
    }

    /// <summary>Weather and sun for one interval, in shorter steps.</summary>
    public sealed record PreparedInterval(
        DateTimeOffset Time, string Source, DateTimeOffset? ModelRun, double? CloudCover, Step[] Steps);

    public readonly record struct Step(DateTimeOffset Time, SolarPosition Sun, Conditions Weather);

    /// <summary>
    /// Distributes an hourly mean over the hour. The clear-sky index is interpolated towards the neighbouring hours to
    /// avoid jumps on the hour, then the result is scaled so that the hourly mean is exactly what the source said.
    /// </summary>
    private static double[] Spread(double mean, double[] clear, double index, double? before, double? after)
    {
        var values = new double[StepsPerHour];
        if (mean <= 0) return values;

        for (var s = 0; s < StepsPerHour; s++)
        {
            var offset = (s + 0.5) / StepsPerHour - 0.5;
            var neighbour = (offset < 0 ? before : after) ?? index;
            values[s] = clear[s] * (index + (neighbour - index) * Math.Abs(offset));
        }

        var spreadMean = values.Average();
        // No clear-sky radiation at all: only twilight glow is left, which has no shape worth modelling.
        if (spreadMean <= 0) Array.Fill(values, mean);
        else for (var s = 0; s < StepsPerHour; s++) values[s] *= mean / spreadMean;
        return values;
    }

    /// <summary>
    /// Reflectivity comes from FMI only, and only in daylight. Other hours reuse the latest known value, so snow on the
    /// ground carries over to nights and later days.
    /// </summary>
    private static double[] FillAlbedo(IReadOnlyList<WeatherHour> hours)
    {
        var latest = hours.FirstOrDefault(h => h.Albedo.HasValue)?.Albedo ?? DefaultAlbedo;
        return hours.Select(h => latest = h.Albedo ?? latest).ToArray();
    }

    /// <summary>The sun's path through one hour and how the hour's radiation compares with a clear sky.</summary>
    private sealed class HourShape
    {
        public DateTimeOffset[] Times { get; } = new DateTimeOffset[StepsPerHour];
        public SolarPosition[] Sun { get; } = new SolarPosition[StepsPerHour];
        public double[] CosZenith { get; } = new double[StepsPerHour];
        public double[] ClearBeam { get; } = new double[StepsPerHour];
        public double[] ClearGhi { get; } = new double[StepsPerHour];
        public double Beam { get; }
        public double Diffuse { get; }
        public double BeamIndex { get; }
        public double DiffuseIndex { get; }

        public bool IsRepresentative { get; }

        public HourShape(double latitude, double longitude, WeatherHour hour)
        {
            for (var s = 0; s < StepsPerHour; s++)
            {
                Times[s] = hour.Start.AddMinutes((s + 0.5) * 60 / StepsPerHour);
                Sun[s] = SolarPosition.At(Times[s], latitude, longitude);
                CosZenith[s] = Math.Max(0, Angle.Cos(Sun[s].ApparentZenith));
                ClearBeam[s] = Atmosphere.ClearSkyDni(Times[s], Sun[s].ApparentZenith) * CosZenith[s];
                ClearGhi[s] = Atmosphere.ClearSkyGhi(Sun[s].ApparentZenith);
            }

            var clearBeam = ClearBeam.Average();
            Beam = Math.Min(hour.Beam, MaxBeamIndex * clearBeam);
            Diffuse = hour.Ghi - Beam;
            BeamIndex = clearBeam > 0 ? Beam / clearBeam : 0;

            var clearGhi = ClearGhi.Average();
            DiffuseIndex = clearGhi > 0 ? Diffuse / clearGhi : 0;
            IsRepresentative = clearGhi >= MinClearSkyForInterpolation;
        }
    }
}
