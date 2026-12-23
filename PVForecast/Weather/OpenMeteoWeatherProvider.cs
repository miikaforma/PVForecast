using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using PVForecast.Settings;

namespace PVForecast.Weather;

/// <summary>
/// Open-Meteo: MET Nordic as a backup for FMI, ICON-EU and ECMWF for later days. Data is CC BY 4.0 and the free
/// service is for non-commercial use only.
/// </summary>
public sealed class OpenMeteoWeatherProvider(HttpClient http, IOptions<SiteSettings> site) : IWeatherProvider
{
    private static readonly string[] Models = [WeatherSource.MetNordic, WeatherSource.IconEu, WeatherSource.Ecmwf];

    public string Name => "Open-Meteo";

    public async Task<IReadOnlyList<WeatherHour>> GetAsync(
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var url = string.Create(CultureInfo.InvariantCulture,
            $"v1/forecast?latitude={site.Value.GridLatitude}&longitude={site.Value.GridLongitude}" +
            $"&hourly=shortwave_radiation,direct_radiation,temperature_2m,wind_speed_10m,cloud_cover" +
            $"&models={string.Join(',', Models)}&timezone=GMT&timeformat=unixtime&wind_speed_unit=ms" +
            $"&start_hour={from.UtcDateTime:yyyy-MM-ddTHH:mm}&end_hour={to.UtcDateTime:yyyy-MM-ddTHH:mm}");

        using var response = await http.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        return Parse(document);
    }

    /// <param name="variableSuffix">For example _previous_day1 for archived day-ahead forecasts.</param>
    public static IReadOnlyList<WeatherHour> Parse(JsonDocument document, string variableSuffix = "")
    {
        var hourly = document.RootElement.GetProperty("hourly");
        var times = hourly.GetProperty("time").EnumerateArray()
            .Select(t => DateTimeOffset.FromUnixTimeSeconds(t.GetInt64())).ToArray();

        var hours = new List<WeatherHour>();
        foreach (var model in Models)
        {
            double?[] Read(string name) => hourly.TryGetProperty($"{name}{variableSuffix}_{model}", out var values)
                ? values.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Null ? (double?)null : v.GetDouble()).ToArray()
                : new double?[times.Length];

            var (ghi, beam) = (Read("shortwave_radiation"), Read("direct_radiation"));
            var (temperature, wind, cloud) = (Read("temperature_2m"), Read("wind_speed_10m"), Read("cloud_cover"));

            // Radiation stamped T is the mean of the hour ending at T; the other values are readings at T.
            for (var i = 1; i < times.Length; i++)
            {
                if (ghi[i] is not { } g || beam[i] is not { } b
                    || temperature[i - 1] is not { } t0 || temperature[i] is not { } t1
                    || wind[i - 1] is not { } w0 || wind[i] is not { } w1) continue;

                g = Math.Max(0, g);
                hours.Add(new WeatherHour(times[i - 1], model, null, g, Math.Clamp(b, 0, g), null,
                    new Span2(t0, t1), new Span2(w0, w1),
                    new Span2(cloud[i - 1] ?? double.NaN, cloud[i] ?? double.NaN)));
            }
        }

        return hours;
    }
}
