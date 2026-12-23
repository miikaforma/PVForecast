using System.ComponentModel.DataAnnotations;

namespace PVForecast.Settings;

public sealed class DatabaseSettings : IValidatableObject
{
    public const string SectionName = "TimescaleDB";

    /// <summary>When false, forecasts are kept in memory only and history is lost on restart.</summary>
    public bool Enabled { get; set; } = true;

    public string? ConnectionString { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (Enabled && string.IsNullOrWhiteSpace(ConnectionString))
            yield return new ValidationResult(
                "TimescaleDB:ConnectionString is required. Set TimescaleDB:Enabled to false to run without a database.");
    }
}
