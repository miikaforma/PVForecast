using System.Globalization;
using System.Xml.Linq;
using Microsoft.Extensions.Options;
using PVForecast.Settings;

namespace PVForecast.Weather;

/// <summary>FMI open data, HARMONIE model: about 2.5 km grid, hourly steps, roughly 2.5 days ahead, CC BY 4.0.</summary>
public sealed class FmiWeatherProvider(HttpClient http, IOptions<SiteSettings> site) : IWeatherProvider
{
    private const string Query =
        "wfs?service=WFS&version=2.0.0&request=getFeature" +
        "&storedquery_id=fmi::forecast::harmonie::surface::point::multipointcoverage&timestep=60" +
        "&parameters=Temperature,WindSpeedMS,TotalCloudCover,RadiationGlobalAccumulation," +
        "RadiationNetSurfaceSWAccumulation,RadiationSWAccumulation";

    // Radiation is accumulated in J/m2. Packing noise makes night values wobble by a few tens of joules.
    private const double AccumulationNoise = 1000;

    // Below this mean radiation the ratio of net to global radiation is mostly noise.
    private const double MinGhiForAlbedo = 10;

    public string Name => "FMI";

    public async Task<IReadOnlyList<WeatherHour>> GetAsync(
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var url = string.Create(CultureInfo.InvariantCulture,
            $"{Query}&latlon={site.Value.GridLatitude},{site.Value.GridLongitude}" +
            $"&starttime={from.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}&endtime={to.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}");

        using var response = await http.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return Parse(await XDocument.LoadAsync(stream, LoadOptions.None, cancellationToken));
    }

    public static IReadOnlyList<WeatherHour> Parse(XDocument document)
    {
        var times = Lines(document, "positions")
            .Select(x => DateTimeOffset.FromUnixTimeSeconds(long.Parse(x[2], CultureInfo.InvariantCulture))).ToArray();
        var rows = Lines(document, "doubleOrNilReasonTupleList")
            .Select(x => Array.ConvertAll(x, v => double.Parse(v, CultureInfo.InvariantCulture))).ToArray();
        if (times.Length == 0 || times.Length != rows.Length)
            throw new InvalidDataException($"FMI returned {times.Length} times and {rows.Length} rows");

        var fields = document.Descendants().Where(e => e.Name.LocalName == "field")
            .Select(e => (string?)e.Attribute("name")).ToArray();
        int Column(string name) => Array.IndexOf(fields, name) is >= 0 and var i
            ? i
            : throw new InvalidDataException($"FMI response has no {name}");

        int temperature = Column("Temperature"), wind = Column("WindSpeedMS"), cloud = Column("TotalCloudCover"),
            global = Column("RadiationGlobalAccumulation"), net = Column("RadiationNetSurfaceSWAccumulation"),
            direct = Column("RadiationSWAccumulation");

        var modelRun = document.Descendants()
            .Where(e => e.Name.LocalName == "TimeInstant" && e.Attributes().Any(a => a.Value.StartsWith("analysis-time")))
            .Select(e => (DateTimeOffset?)DateTimeOffset.Parse(e.Value.Trim(), CultureInfo.InvariantCulture))
            .FirstOrDefault();

        var hours = new List<WeatherHour>();
        for (var i = 1; i < times.Length; i++)
        {
            if (times[i] - times[i - 1] != TimeSpan.FromHours(1)) continue;
            // Accumulation restarts with each model run, so a difference across the start is meaningless.
            if (times[i - 1] < modelRun) continue;

            var (a, b) = (rows[i - 1], rows[i]);
            var (ghi, netSw, beam) = (b[global] - a[global], b[net] - a[net], b[direct] - a[direct]);
            if (a.Concat(b).Any(double.IsNaN) || ghi < -AccumulationNoise || beam < -AccumulationNoise) continue;

            ghi = Math.Max(0, ghi / 3600);
            beam = Math.Clamp(beam / 3600, 0, ghi);
            hours.Add(new WeatherHour(times[i - 1], WeatherSource.Fmi, modelRun, ghi, beam,
                ghi < MinGhiForAlbedo ? null : Math.Clamp(1 - netSw / 3600 / ghi, 0.05, 0.9),
                new Span2(a[temperature], b[temperature]), new Span2(a[wind], b[wind]), new Span2(a[cloud], b[cloud])));
        }

        return hours;
    }

    private static IEnumerable<string[]> Lines(XDocument document, string element) =>
        (document.Descendants().FirstOrDefault(e => e.Name.LocalName == element)?.Value ?? "")
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
