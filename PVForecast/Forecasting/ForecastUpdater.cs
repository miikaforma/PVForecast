using Microsoft.Extensions.Options;
using PVForecast.Settings;
using PVForecast.Storage;
using PVForecast.Weather;

namespace PVForecast.Forecasting;

/// <summary>Fetches weather, calculates a new forecast run and stores it.</summary>
public sealed class ForecastUpdater(
    IEnumerable<IWeatherProvider> providers, IForecastStore store, IOptions<SiteSettings> site,
    IOptions<CalibrationSettings> calibration, TimeProvider clock, ILogger<ForecastUpdater> logger)
{
    public static readonly TimeSpan Horizon = TimeSpan.FromDays(7);

    /// <exception cref="InvalidOperationException">No source returned usable weather.</exception>
    public async Task<ForecastRun> UpdateAsync(CancellationToken cancellationToken)
    {
        // Whole seconds, so that the stored value is identical to the one returned.
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(clock.GetUtcNow().ToUnixTimeSeconds());
        var thisHour = new DateTimeOffset(issuedAt.Year, issuedAt.Month, issuedAt.Day, issuedAt.Hour, 0, 0, TimeSpan.Zero);
        // Starting one hour early lets the current hour be smoothed against the previous one.
        var (from, to) = (thisHour.AddHours(-1), thisHour + Horizon);

        var results = await Task.WhenAll(providers.Select(p => FetchAsync(p, from, to, cancellationToken)));
        var hours = ForecastCalculator.Combine(results.SelectMany(h => h));
        var intervals = ForecastCalculator.Calculate(calibration.Value.Apply(site.Value.ToPvSystem()), hours)
            .Where(i => i.Time + ForecastInterval.Length > issuedAt).ToArray();
        if (intervals.Length == 0) throw new InvalidOperationException("No weather source returned usable data");

        var run = new ForecastRun(issuedAt, intervals);
        await store.SaveAsync(run, cancellationToken);
        logger.LogInformation("Stored forecast until {End} from {Sources}", intervals[^1].Time + ForecastInterval.Length,
            string.Join(", ", intervals.CountBy(i => i.Source).Select(s => $"{s.Key} ({s.Value / 4.0:0.#} h)")));
        return run;
    }

    /// <summary>One failing source must not stop the others.</summary>
    private async Task<IReadOnlyList<WeatherHour>> FetchAsync(
        IWeatherProvider provider, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        try
        {
            var hours = await provider.GetAsync(from, to, cancellationToken);
            if (hours.Count == 0) logger.LogWarning("{Provider} returned no usable weather", provider.Name);
            return hours;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "{Provider} failed; continuing with the other sources", provider.Name);
            return [];
        }
    }
}
