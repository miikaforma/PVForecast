using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using PVForecast.Backtest;
using PVForecast.Forecasting;
using PVForecast.Settings;
using PVForecast.Solar;
using PVForecast.Weather;

var configuration = new ConfigurationBuilder().AddUserSecrets(typeof(Score).Assembly).AddEnvironmentVariables().Build();
var site = configuration.GetSection(SiteSettings.SectionName).Get<SiteSettings>() ?? new SiteSettings();
Validator.ValidateObject(site, new ValidationContext(site), validateAllProperties: true);
var system = site.ToPvSystem();

await using var database = new ProductionDatabase(configuration["Backtest:ConnectionString"]
    ?? throw new InvalidOperationException("Set Backtest:ConnectionString in user secrets"));
using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
var archive = new WeatherArchive(http, site, Path.Combine(Path.GetTempPath(), "pvforecast-backtest"));

var productionTask = database.GetProductionAsync();
var cbase = await database.GetCBaseAsync();
var production = await productionTask;
var first = DateOnly.FromDateTime(production.Keys.Min().UtcDateTime);
var last = DateOnly.FromDateTime(production.Keys.Max().UtcDateTime);

var newestTask = archive.GetNewestAsync(first, last);
// The archive of day-ahead forecasts starts in 2024.
var dayAheadTask = archive.GetDayAheadAsync(new DateOnly(2024, 2, 1), last);
var sources = await newestTask;
var newest = ForecastCalculator.Combine(sources);
var dayAhead = ForecastCalculator.Combine(await dayAheadTask);
var productionHours = ToHours(production);
Console.WriteLine($"Measured {first:yyyy-MM-dd} to {last:yyyy-MM-dd}. Scores cover daylight in March-October.");

// Every score below is for a period the calibration has not seen. The CBase period is left out as a block, not only
// the hours that CBase covers, so that neighbouring hours cannot leak into the test.
var cbaseDays = cbase.Keys.Select(t => t.UtcDateTime.Date).ToHashSet();
var years = productionHours.Keys.Where(InScope).Select(t => t.Year).Distinct().Order().ToArray();
var fits = await Task.WhenAll(
    years.Select(y => Task.Run(() => Fit(t => t.Year != y)))
        .Prepend(Task.Run(() => Fit(t => !cbaseDays.Contains(t.UtcDateTime.Date))))
        .Append(Task.Run(() => Fit(_ => true))));

var common = productionHours.Keys.Where(t => InScope(t) && cbase.ContainsKey(t)).Order().ToArray();
var raw = Forecast(system, newest);
var calibrated = Forecast(fits[0].Apply(system), newest);
var calibratedDayAhead = Forecast(fits[0].Apply(system), dayAhead);

Header("1. CBase period, hourly");
var cbasePairs = Pairs(common, cbase, productionHours);
var calibratedPairs = Pairs(common, ToHours(calibrated), productionHours);
Print("CBase", cbasePairs);
Print("PVForecast, not calibrated", Pairs(common, ToHours(raw), productionHours));
Print("PVForecast, calibrated", calibratedPairs);
Print("PVForecast, calibrated, day-ahead", Pairs(common, ToHours(calibratedDayAhead), productionHours));
var (low, high) = Score.CompareMae(calibratedPairs, cbasePairs);
Console.WriteLine($"  MAE difference to CBase, 95 % interval: {low:+0;-0} to {high:+0;-0} W (negative is better than CBase)");

Header("2. CBase period, 15 minutes");
var quarters = common.SelectMany(t => Enumerable.Range(0, 4).Select(q => t + q * ForecastInterval.Length)).ToArray();
var calibratedHours = ToHours(calibrated);
Print("CBase, hour repeated", Pairs(quarters, quarters.ToDictionary(t => t, t => cbase[Hour(t)]), production));
Print("PVForecast, hour repeated", Pairs(quarters, quarters.ToDictionary(t => t, t => calibratedHours[Hour(t)]), production));
Print("PVForecast, 15 min", Pairs(quarters, calibrated, production));

Header("3. Each year, calibrated on the other years");
var unseen = new List<Pair>();
foreach (var (index, year) in years.Index())
{
    var fit = fits[index + 1].Apply(system);
    var hours = productionHours.Keys.Where(t => t.Year == year && InScope(t)).ToArray();
    Print($"{year} CBase", Pairs(hours, cbase, productionHours));
    unseen.AddRange(Print($"{year} newest", Pairs(hours, ToHours(Forecast(fit, newest)), productionHours)));
    Print($"{year} day-ahead", Pairs(hours, ToHours(Forecast(fit, dayAhead)), productionHours));
}

Header("4. The same by month");
foreach (var month in unseen.GroupBy(p => p.Time.Month).OrderBy(g => g.Key)) Print($"month {month.Key}", month.ToArray());
Header("5. The same by hour, UTC");
foreach (var hour in unseen.GroupBy(p => p.Time.Hour).OrderBy(g => g.Key)) Print($"hour {hour.Key:00}", hour.ToArray());

Header("6. November-February, newest");
var winter = productionHours.Keys.Where(t => IsDaylight(t) && !InScope(t) && cbase.ContainsKey(t)).ToArray();
Print("CBase", Pairs(winter, cbase, productionHours));
Print("not calibrated", Pairs(winter, ToHours(raw), productionHours));
Print("calibrated", Pairs(winter, ToHours(calibrated), productionHours));

Console.WriteLine("\nCalibration found without: the CBase period, then each year in turn; last with everything");
foreach (var fit in fits)
    Console.WriteLine($"  loss {fit.SystemLossPercent} %, slope {fit.Slope}, azimuth {fit.Azimuth}, horizon {fit.Horizon}");

if (args.Contains("--save"))
{
    var file = Path.GetFullPath("calibration.json");
    await File.WriteAllTextAsync(file, JsonSerializer.Serialize(
        new Dictionary<string, CalibrationSettings> { [CalibrationSettings.SectionName] = fits[^1] },
        new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Saved the last one to {file}");
}

return;

CalibrationSettings Fit(Func<DateTimeOffset, bool> include) =>
    Calibrator.Fit(system, newest, sources, production.Where(p => include(p.Key)).ToDictionary());

static Dictionary<DateTimeOffset, double> Forecast(PvSystem system, IReadOnlyList<WeatherHour> weather) =>
    ForecastCalculator.Calculate(system, weather).ToDictionary(i => i.Time, i => i.PowerW);

bool InScope(DateTimeOffset hour) => hour.Month is >= 3 and <= 10 && IsDaylight(hour);

bool IsDaylight(DateTimeOffset hour) =>
    SolarPosition.At(hour.AddMinutes(30), system.Latitude, system.Longitude).Zenith < 90;

static DateTimeOffset Hour(DateTimeOffset time) => time.AddMinutes(-time.Minute);

static Dictionary<DateTimeOffset, double> ToHours(Dictionary<DateTimeOffset, double> quarters) => quarters
    .GroupBy(q => Hour(q.Key)).Where(g => g.Count() == 4).ToDictionary(g => g.Key, g => g.Average(q => q.Value));

static Pair[] Pairs(IEnumerable<DateTimeOffset> times, Dictionary<DateTimeOffset, double> forecast,
    Dictionary<DateTimeOffset, double> actual) => times.Where(forecast.ContainsKey).Select(t => new Pair(t, forecast[t], actual[t])).ToArray();

static void Header(string title) =>
    Console.WriteLine($"\n{title,-44}{"n",7}{"MAE W",8}{"RMSE W",8}{"bias W",8}{"energy",9}");

static Pair[] Print(string name, Pair[] pairs)
{
    if (pairs.Length == 0) return pairs;
    var s = Score.Of(pairs);
    Console.WriteLine($"  {name,-42}{s.Count,7}{s.Mae,8:0}{s.Rmse,8:0}{s.Bias,8:+0;-0;0}{s.EnergyErrorPercent,8:+0.0;-0.0}%");
    return pairs;
}
