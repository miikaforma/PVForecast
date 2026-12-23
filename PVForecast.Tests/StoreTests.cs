using Npgsql;
using PVForecast.Forecasting;
using PVForecast.Storage;
using PVForecast.Weather;
using Testcontainers.PostgreSql;

namespace PVForecast.Tests;

public sealed class TimescaleFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(
        Environment.GetEnvironmentVariable("TIMESCALE_IMAGE") ?? "timescale/timescaledb:2.13.0-pg13").Build();

    public NpgsqlDataSource DataSource { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        DataSource = NpgsqlDataSource.Create(_container.GetConnectionString());
        await using var command = DataSource.CreateCommand(await File.ReadAllTextAsync("Fixtures/schema.sql"));
        await command.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        await DataSource.DisposeAsync();
        await _container.DisposeAsync();
    }
}

/// <summary>Both stores must behave the same.</summary>
public class StoreTests(TimescaleFixture timescale) : IClassFixture<TimescaleFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset T = new(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);

    public async Task InitializeAsync()
    {
        await using var command = timescale.DataSource.CreateCommand("TRUNCATE pv_forecast_history, pv_forecast_latest");
        await command.ExecuteNonQueryAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static ForecastRun Run(DateTimeOffset issued, DateTimeOffset first, int count, double power) => new(issued,
        Enumerable.Range(0, count).Select(i => new ForecastInterval(first + i * ForecastInterval.Length, power + i,
            WeatherSource.Fmi, i == 0 ? null : T, 1, 2, 3, 4, 5, 6, 7, i == 0 ? null : 8, 0.5)).ToArray());

    private IForecastStore Create(bool database) =>
        database ? new TimescaleForecastStore(timescale.DataSource) : new InMemoryForecastStore();

    [Theory, InlineData(true), InlineData(false)]
    public async Task Newest_run_wins_and_earlier_forecasts_stay_available(bool database)
    {
        var store = Create(database);
        Assert.Null(await store.GetLatestIssueAsync(default));

        var first = Run(T, T, 8, 100);
        await store.SaveAsync(first, default);
        await store.SaveAsync(Run(T.AddHours(1), T.AddHours(1), 8, 200), default);

        var latest = await store.GetAsync(T, T.AddHours(2), null, default);
        Assert.Equal([100, 101, 102, 103, 200, 201, 202, 203], latest.Select(x => x.Interval.PowerW));
        Assert.Equal(T.AddHours(1), await store.GetLatestIssueAsync(default));

        var asOf = await store.GetAsync(T, T.AddDays(1), T.AddMinutes(30), default);
        Assert.Equal(first.Intervals, asOf.Select(x => x.Interval with { Albedo = Math.Round(x.Interval.Albedo, 3) }));
        Assert.All(asOf, x => Assert.Equal(T, x.IssuedAt));
    }

    [Fact]
    public async Task Hourly_view_covers_complete_hours_only()
    {
        await new TimescaleForecastStore(timescale.DataSource).SaveAsync(Run(T, T.AddMinutes(45), 5, 1000), default);

        await using var command = timescale.DataSource.CreateCommand("SELECT time, power_w, energy_kwh FROM pv_forecast_hourly");
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(T.AddHours(1), reader.GetFieldValue<DateTimeOffset>(0));
        Assert.Equal(1002.5, reader.GetFloat(1), 0.01);
        Assert.Equal(1.0025, reader.GetFloat(2), 0.0001);
        Assert.False(await reader.ReadAsync());
    }
}
