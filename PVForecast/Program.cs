using Microsoft.Extensions.Options;
using Npgsql;
using PVForecast.Api;
using PVForecast.Forecasting;
using PVForecast.Settings;
using PVForecast.Storage;
using PVForecast.Weather;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;

// Console and daily log files, configured in the "Serilog" section (appsettings.json or SERILOG__ variables).
services.AddSerilog((_, logger) => logger.ReadFrom.Configuration(builder.Configuration));

services.AddOptions<SiteSettings>().BindConfiguration(SiteSettings.SectionName).ValidateDataAnnotations().ValidateOnStart();
services.AddOptions<CalibrationSettings>().BindConfiguration(CalibrationSettings.SectionName).ValidateDataAnnotations().ValidateOnStart();
services.AddOptions<DatabaseSettings>().BindConfiguration(DatabaseSettings.SectionName).ValidateDataAnnotations().ValidateOnStart();

services.AddHttpClient<IWeatherProvider, FmiWeatherProvider>("fmi", http =>
{
    http.BaseAddress = new Uri("https://opendata.fmi.fi/");
    http.Timeout = TimeSpan.FromSeconds(60);
});
services.AddHttpClient<IWeatherProvider, OpenMeteoWeatherProvider>("open-meteo", http =>
{
    http.BaseAddress = new Uri("https://api.open-meteo.com/");
    http.Timeout = TimeSpan.FromSeconds(60);
});
// HttpClient's own logging prints request URLs, which contain the location.
services.ConfigureHttpClientDefaults(http => http.RemoveAllLoggers());

services.AddSingleton(TimeProvider.System);
services.AddSingleton<IForecastStore>(provider =>
{
    var database = provider.GetRequiredService<IOptions<DatabaseSettings>>().Value;
    return database.Enabled
        ? new TimescaleForecastStore(NpgsqlDataSource.Create(
            // The slim container image has no Kerberos library, and password logins do not need it.
            new NpgsqlConnectionStringBuilder(database.ConnectionString) { GssEncryptionMode = GssEncryptionMode.Disable }))
        : new InMemoryForecastStore();
});
services.AddTransient<ForecastUpdater>();
services.AddHostedService<ForecastWorker>();

services.AddHealthChecks().AddCheck<ForecastHealthCheck>("forecast");
services.AddOpenApi();

var app = builder.Build();
app.MapOpenApi();
app.MapHealthChecks("/health");
app.MapForecastEndpoints();
app.Run();

public partial class Program;
