using Microsoft.Extensions.Diagnostics.HealthChecks;
using PVForecast.Storage;

namespace PVForecast.Api;

/// <summary>Healthy while the forecast is fresh. Also fails when the database cannot be read.</summary>
public sealed class ForecastHealthCheck(IForecastStore store, TimeProvider clock) : IHealthCheck
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(3);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        var issued = await store.GetLatestIssueAsync(cancellationToken);
        return issued is null ? HealthCheckResult.Unhealthy("No forecast yet")
            : clock.GetUtcNow() - issued > MaxAge ? HealthCheckResult.Unhealthy($"Last forecast is from {issued:u}")
            : HealthCheckResult.Healthy();
    }
}
