using System.Globalization;
using System.Net;
using System.Text.Json;
using PVForecast.Settings;
using PVForecast.Weather;

namespace PVForecast.Backtest;

/// <summary>Past weather forecasts from Open-Meteo, cached on disk because they never change.</summary>
public sealed class WeatherArchive(HttpClient http, SiteSettings site, string cacheDirectory)
{
    private static readonly string[] Variables =
        ["shortwave_radiation", "direct_radiation", "temperature_2m", "wind_speed_10m", "cloud_cover"];

    /// <summary>The newest forecast available for each hour, usually a few hours old.</summary>
    public Task<IReadOnlyList<WeatherHour>> GetNewestAsync(DateOnly from, DateOnly to) =>
        GetAsync("historical-forecast-api", "", [WeatherSource.MetNordic, WeatherSource.IconEu, WeatherSource.Ecmwf], from, to);

    /// <summary>What was forecast 24 hours earlier. ECMWF is not archived this way.</summary>
    public Task<IReadOnlyList<WeatherHour>> GetDayAheadAsync(DateOnly from, DateOnly to) =>
        GetAsync("previous-runs-api", "_previous_day1", [WeatherSource.MetNordic, WeatherSource.IconEu], from, to);

    private async Task<IReadOnlyList<WeatherHour>> GetAsync(
        string host, string suffix, string[] models, DateOnly from, DateOnly to)
    {
        Directory.CreateDirectory(cacheDirectory);
        var result = new List<WeatherHour>();
        var starts = new List<DateOnly>();
        for (var start = from; start <= to; start = start.AddMonths(3)) starts.Add(start);

        // A few at a time, to stay polite towards a free service.
        await Parallel.ForEachAsync(starts, new ParallelOptions { MaxDegreeOfParallelism = 2 }, async (start, _) =>
        {
            // Overlaps the next part by a day, because an hour needs the readings at both of its ends.
            var end = start.AddMonths(3) < to ? start.AddMonths(3) : to;
            var file = Path.Combine(cacheDirectory, string.Create(CultureInfo.InvariantCulture,
                $"{host}_{site.GridLatitude}_{site.GridLongitude}_{string.Join('-', models)}_{start:yyyyMMdd}_{end:yyyyMMdd}.json"));
            if (!File.Exists(file))
            {
                var json = await DownloadAsync(string.Create(CultureInfo.InvariantCulture,
                    $"https://{host}.open-meteo.com/v1/forecast?latitude={site.GridLatitude}&longitude={site.GridLongitude}" +
                    $"&start_date={start:yyyy-MM-dd}&end_date={end:yyyy-MM-dd}" +
                    $"&hourly={string.Join(',', Variables.Select(v => v + suffix))}" +
                    $"&models={string.Join(',', models)}" +
                    $"&timezone=GMT&timeformat=unixtime&wind_speed_unit=ms"));
                await File.WriteAllTextAsync(file, json);
            }

            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(file));
            var hours = OpenMeteoWeatherProvider.Parse(document, suffix);
            lock (result) result.AddRange(hours);
        });

        return result.DistinctBy(h => (h.Start, h.Source)).ToArray();
    }

    /// <summary>Long date ranges count as many calls, so the limit per minute is easy to reach.</summary>
    private async Task<string> DownloadAsync(string url)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var response = await http.GetAsync(url);
            var body = await response.Content.ReadAsStringAsync();
            if (response.IsSuccessStatusCode) return body;
            if (response.StatusCode != HttpStatusCode.TooManyRequests || !body.Contains("inute") || attempt == 5)
                throw new HttpRequestException($"Open-Meteo: {(int)response.StatusCode} {body}");
            Console.WriteLine("Open-Meteo limit per minute reached, waiting");
            await Task.Delay(TimeSpan.FromSeconds(61));
        }
    }
}
