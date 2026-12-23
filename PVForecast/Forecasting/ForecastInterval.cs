namespace PVForecast.Forecasting;

/// <summary>Forecast for the 15 minutes starting at <see cref="Time"/> (UTC). All values are means over the interval.</summary>
public sealed record ForecastInterval(
    DateTimeOffset Time, double PowerW, string Source, DateTimeOffset? ModelRun,
    double Ghi, double Dni, double Dhi, double PanelIrradiance,
    double Temperature, double ModuleTemperature, double Wind, double? CloudCover, double Albedo)
{
    public static readonly TimeSpan Length = TimeSpan.FromMinutes(15);
}

/// <summary>Everything calculated at one point in time.</summary>
public sealed record ForecastRun(DateTimeOffset IssuedAt, IReadOnlyList<ForecastInterval> Intervals);

/// <summary>An interval together with the time its forecast was made.</summary>
public sealed record IssuedInterval(DateTimeOffset IssuedAt, ForecastInterval Interval);
