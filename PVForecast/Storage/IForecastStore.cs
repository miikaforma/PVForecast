using PVForecast.Forecasting;

namespace PVForecast.Storage;

public interface IForecastStore
{
    Task SaveAsync(ForecastRun run, CancellationToken cancellationToken);

    /// <summary>
    /// Intervals starting in [from, to), sorted by time, each from the newest run that covers it. With
    /// <paramref name="asOf"/>, only runs issued by then count: the forecast as it was known at that moment.
    /// </summary>
    Task<IReadOnlyList<IssuedInterval>> GetAsync(
        DateTimeOffset from, DateTimeOffset to, DateTimeOffset? asOf, CancellationToken cancellationToken);

    /// <summary>When the newest run was issued, or null if there is none.</summary>
    Task<DateTimeOffset?> GetLatestIssueAsync(CancellationToken cancellationToken);
}
