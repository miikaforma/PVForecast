namespace PVForecast.Weather;

/// <summary>
/// One hour of forecast weather. Radiation is the mean over the hour starting at <see cref="Start"/>;
/// temperature, wind and cloud cover are readings at the start and end of the hour.
/// </summary>
/// <param name="Beam">Direct radiation on a horizontal surface, W/m2.</param>
/// <param name="Albedo">Ground reflectivity 0-1, or null when the source does not provide it.</param>
public sealed record WeatherHour(
    DateTimeOffset Start, string Source, DateTimeOffset? ModelRun,
    double Ghi, double Beam, double? Albedo,
    Span2 Temperature, Span2 Wind, Span2 CloudCover);

/// <summary>A quantity at the start and end of an interval.</summary>
public readonly record struct Span2(double Start, double End)
{
    public double At(double fraction) => Start + (End - Start) * fraction;
}

public static class WeatherSource
{
    public const string Fmi = "fmi_harmonie";
    public const string MetNordic = "metno_nordic";
    public const string IconEu = "icon_eu";
    public const string Ecmwf = "ecmwf_ifs";

    /// <summary>Most detailed first.</summary>
    public static readonly string[] Priority = [Fmi, MetNordic, IconEu, Ecmwf];
}

public interface IWeatherProvider
{
    string Name { get; }
    Task<IReadOnlyList<WeatherHour>> GetAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);
}
