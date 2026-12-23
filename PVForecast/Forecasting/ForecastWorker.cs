namespace PVForecast.Forecasting;

/// <summary>Updates the forecast at start-up and then once an hour.</summary>
public sealed class ForecastWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ForecastWorker> logger)
    : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);

    // A few minutes past the hour, when hourly model updates have been published.
    private const int MinutePastHour = 10;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                // A new updater each time, so that HttpClient can pick up DNS changes.
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ForecastUpdater>().UpdateAsync(stoppingToken);
                delay = DelayUntilNext(clock.GetUtcNow());
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Forecast update failed; retrying in {Delay}", RetryDelay);
                delay = RetryDelay;
            }

            await Task.Delay(delay, clock, stoppingToken);
        }
    }

    public static TimeSpan DelayUntilNext(DateTimeOffset now)
    {
        var next = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, MinutePastHour, 0, now.Offset);
        return (next > now ? next : next.AddHours(1)) - now;
    }
}
