using System.Collections.Immutable;
using PVForecast.Forecasting;

namespace PVForecast.Storage;

/// <summary>For trying the service without a database. Keeps the last week of runs.</summary>
public sealed class InMemoryForecastStore : IForecastStore
{
    private const int MaxRuns = 7 * 24;
    private ImmutableList<ForecastRun> _runs = [];

    public Task SaveAsync(ForecastRun run, CancellationToken cancellationToken)
    {
        ImmutableInterlocked.Update(ref _runs, runs => (runs.Count < MaxRuns ? runs : runs.RemoveAt(0)).Add(run));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<IssuedInterval>> GetAsync(
        DateTimeOffset from, DateTimeOffset to, DateTimeOffset? asOf, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<IssuedInterval>>(_runs
            .Where(r => asOf is null || r.IssuedAt <= asOf)
            .SelectMany(r => r.Intervals, (r, i) => new IssuedInterval(r.IssuedAt, i))
            .Where(x => x.Interval.Time >= from && x.Interval.Time < to)
            .GroupBy(x => x.Interval.Time)
            .OrderBy(g => g.Key)
            .Select(g => g.MaxBy(x => x.IssuedAt)!)
            .ToArray());

    public Task<DateTimeOffset?> GetLatestIssueAsync(CancellationToken cancellationToken) =>
        Task.FromResult(_runs.LastOrDefault()?.IssuedAt);
}
