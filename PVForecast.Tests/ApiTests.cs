using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using PVForecast.Api;
using PVForecast.Forecasting;
using PVForecast.Settings;
using PVForecast.Weather;

namespace PVForecast.Tests;

public class ApiTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 21, 9, 20, 0, TimeSpan.Zero);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Provider(string name, Func<DateTimeOffset, DateTimeOffset, IReadOnlyList<WeatherHour>> get) : IWeatherProvider
    {
        public string Name => name;
        public Task<IReadOnlyList<WeatherHour>> GetAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            Task.FromResult(get(from, to));
    }

    private static Provider Broken => new("broken", (_, _) => throw new HttpRequestException("down"));

    private static Provider Working => new("working", (from, to) => Enumerable.Range(0, (int)(to - from).TotalHours)
        .Select(h => ForecastCalculatorTests.Hour(from.AddHours(h), 400, 250, WeatherSource.IconEu)).ToArray());

    private static WebApplicationFactory<Program> App(params IWeatherProvider[] providers) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Test");
            builder.UseSetting("TimescaleDB:Enabled", "false");
            foreach (var (key, value) in new[]
                     {
                         ("Latitude", "61.5"), ("Longitude", "23.75"), ("PanelQty", "10"), ("PanelOutputW", "400"),
                         ("Slope", "30"), ("Azimuth", "180")
                     })
                builder.UseSetting($"Site:{key}", value);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IHostedService>();
                services.RemoveAll<IWeatherProvider>();
                foreach (var provider in providers) services.AddSingleton(provider);
                services.AddSingleton<TimeProvider>(new FixedClock());
            });
        });

    [Fact]
    public async Task Serves_quarters_and_hours_even_when_one_source_is_down()
    {
        await using var app = App(Broken, Working);
        var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health")).StatusCode);

        await app.Services.CreateScope().ServiceProvider.GetRequiredService<ForecastUpdater>().UpdateAsync(default);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);

        var quarters = (await client.GetFromJsonAsync<ForecastResponse>("/api/v1/forecast"))!;
        Assert.Equal(Now.AddMinutes(-5), quarters.Intervals[0].Start);
        Assert.Equal(7 * 96 - 1, quarters.Intervals.Count);
        Assert.Equal(Now, quarters.IssuedAt);
        Assert.All(quarters.Intervals, i =>
        {
            Assert.Equal(TimeSpan.FromMinutes(15), i.End - i.Start);
            Assert.Equal(i.PowerW / 4000, i.EnergyKwh, 0.0002);
        });

        const string range = "from=2026-06-21T10:00:00Z&to=2026-06-21T13:00:00Z";
        var hours = (await client.GetFromJsonAsync<ForecastResponse>($"/api/v1/forecast?resolution=PT1H&{range}"))!;
        var same = (await client.GetFromJsonAsync<ForecastResponse>($"/api/v1/forecast?{range}"))!;
        Assert.Equal((3, 12), (hours.Intervals.Count, same.Intervals.Count));
        Assert.Equal(same.TotalEnergyKwh, hours.TotalEnergyKwh, 0.002);
        Assert.True(hours.TotalEnergyKwh > 1);
    }

    [Theory]
    [InlineData("resolution=PT5M")]
    [InlineData("from=2026-06-02T00:00:00Z&to=2026-06-01T00:00:00Z")]
    [InlineData("from=2020-01-01T00:00:00Z&to=2026-01-01T00:00:00Z")]
    [InlineData("from=yesterday")]
    public async Task Rejects_bad_requests(string query)
    {
        await using var app = App(Working);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.CreateClient().GetAsync($"/api/v1/forecast?{query}")).StatusCode);
    }

    [Fact]
    public async Task Update_fails_when_every_source_is_down()
    {
        await using var app = App(Broken);
        var updater = app.Services.CreateScope().ServiceProvider.GetRequiredService<ForecastUpdater>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.UpdateAsync(default));
    }

    [Fact]
    public async Task Missing_panel_details_stop_the_start_up()
    {
        await using var app = App(Working).WithWebHostBuilder(b => b.UseSetting("Site:Slope", ""));
        // The test host may be disposed before it can pass on the validation error, so only the refusal is certain here.
        Assert.NotNull(Record.Exception(() => app.CreateClient()));

        var errors = new List<ValidationResult>();
        var incomplete = new SiteSettings
            { Latitude = 61.5, Longitude = 23.75, PanelQty = 10, PanelOutputW = 400, Azimuth = 180 };
        Assert.False(Validator.TryValidateObject(incomplete, new ValidationContext(incomplete), errors, true));
        Assert.Contains("Slope", Assert.Single(errors).ErrorMessage);
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(10, 60)]
    [InlineData(40, 30)]
    public void Next_update_is_ten_past(int minute, int expectedDelay) =>
        Assert.Equal(TimeSpan.FromMinutes(expectedDelay),
            ForecastWorker.DelayUntilNext(new DateTimeOffset(2026, 6, 21, 9, minute, 0, TimeSpan.Zero)));
}
