using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using PVForecast.Forecasting;
using PVForecast.Storage;

namespace PVForecast.Api;

public sealed record ForecastResponse(
    [property: Description("Length of each interval as an ISO 8601 duration.")] string Resolution,
    [property: Description("Newest issue time among the returned intervals.")] DateTimeOffset? IssuedAt,
    double TotalEnergyKwh,
    IReadOnlyList<ForecastResponseInterval> Intervals);

public sealed record ForecastResponseInterval(
    [property: Description("Start of the interval, UTC.")] DateTimeOffset Start,
    [property: Description("End of the interval, UTC.")] DateTimeOffset End,
    [property: Description("Mean AC power, W.")] double PowerW,
    [property: Description("Energy produced during the interval, kWh.")] double EnergyKwh,
    [property: Description("Weather models behind the interval, joined with +.")] string Source,
    [property: Description("When this interval was forecast.")] DateTimeOffset IssuedAt,
    [property: Description("Global horizontal radiation, W/m2.")] double Ghi,
    [property: Description("Direct normal radiation, W/m2.")] double Dni,
    [property: Description("Diffuse horizontal radiation, W/m2.")] double Dhi,
    [property: Description("Radiation absorbed by the panels, W/m2.")] double PanelIrradiance,
    [property: Description("Air temperature, C.")] double Temperature,
    [property: Description("Panel temperature, C.")] double ModuleTemperature,
    [property: Description("Wind speed at 10 m, m/s.")] double Wind,
    [property: Description("Total cloud cover, %.")] double? CloudCover,
    [property: Description("Ground reflectivity, 0-1.")] double Albedo);

public static class ForecastEndpoints
{
    private static readonly TimeSpan MaxRange = TimeSpan.FromDays(366);

    public static void MapForecastEndpoints(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/v1/forecast", GetForecast)
            .WithName("GetForecast")
            .WithSummary("PV production forecast")
            .WithDescription("Intervals starting in [from, to). Past intervals show the last forecast made for them.");

    private static async Task<Results<Ok<ForecastResponse>, ValidationProblem>> GetForecast(
        IForecastStore store, TimeProvider clock, CancellationToken cancellationToken,
        [Description("First interval; rounded down to the resolution. Default: now.")] DateTimeOffset? from = null,
        [Description("End of the range, exclusive. Default: 7 days after from.")] DateTimeOffset? to = null,
        [Description("PT15M (default) or PT1H.")] string resolution = "PT15M",
        [Description("Return the forecast as it was known at this time.")] DateTimeOffset? asOf = null)
    {
        TimeSpan length;
        switch (resolution.ToUpperInvariant())
        {
            case "PT15M": length = ForecastInterval.Length; break;
            case "PT1H" or "PT60M": length = TimeSpan.FromHours(1); break;
            default: return Invalid("resolution", "Use PT15M or PT1H.");
        }

        var start = Floor(from ?? clock.GetUtcNow(), length);
        var end = to ?? start + ForecastUpdater.Horizon;
        if (end <= start) return Invalid("to", "Must be after from.");
        if (end - start > MaxRange) return Invalid("to", $"The range can be at most {MaxRange.TotalDays:0} days.");

        // An hour that has started belongs to the range as a whole.
        var stored = await store.GetAsync(start, Floor(end - TimeSpan.FromTicks(1), length) + length, asOf, cancellationToken);
        var quartersPerInterval = (int)(length / ForecastInterval.Length);
        var intervals = stored
            .GroupBy(x => Floor(x.Interval.Time, length))
            .Where(g => g.Count() == quartersPerInterval)
            .Select(g => Combine(g.Key, length, g.ToArray()))
            .ToArray();

        return TypedResults.Ok(new ForecastResponse(
            quartersPerInterval == 1 ? "PT15M" : "PT1H",
            intervals.Length == 0 ? null : intervals.Max(i => i.IssuedAt),
            Math.Round(intervals.Sum(i => i.EnergyKwh), 3),
            intervals));
    }

    private static ForecastResponseInterval Combine(DateTimeOffset start, TimeSpan length, IssuedInterval[] parts)
    {
        double Mean(Func<ForecastInterval, double> value, int decimals = 1) =>
            Math.Round(parts.Average(p => value(p.Interval)), decimals);

        var power = parts.Average(p => p.Interval.PowerW);
        return new ForecastResponseInterval(
            start, start + length, Math.Round(power, 1), Math.Round(power * length.TotalHours / 1000, 4),
            parts[0].Interval.Source, parts.Min(p => p.IssuedAt),
            Mean(i => i.Ghi), Mean(i => i.Dni), Mean(i => i.Dhi), Mean(i => i.PanelIrradiance),
            Mean(i => i.Temperature), Mean(i => i.ModuleTemperature), Mean(i => i.Wind),
            parts.All(p => p.Interval.CloudCover.HasValue) ? Mean(i => i.CloudCover!.Value) : null,
            Mean(i => i.Albedo, 2));
    }

    private static DateTimeOffset Floor(DateTimeOffset time, TimeSpan length) =>
        new(time.UtcTicks - time.UtcTicks % length.Ticks, TimeSpan.Zero);

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
