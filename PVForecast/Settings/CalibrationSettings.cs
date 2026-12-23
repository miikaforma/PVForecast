using System.ComponentModel.DataAnnotations;
using PVForecast.Solar;

namespace PVForecast.Settings;

/// <summary>
/// Values found by PVForecast.Backtest from measured production. They replace the matching site settings; anything
/// left out keeps its site value.
/// </summary>
public sealed class CalibrationSettings
{
    public const string SectionName = "Calibration";

    public bool Enabled { get; set; } = true;

    /// <summary>Can be slightly negative when the panels do better than their nameplate says.</summary>
    [Range(-10, 50)] public double? SystemLossPercent { get; set; }

    [Range(0, 90)] public double? Slope { get; set; }
    [Range(0, 360)] public double? Azimuth { get; set; }

    /// <summary>
    /// Obstacle heights in degrees, separated by spaces, at even steps clockwise from north. 24 values are 15 degrees apart.
    /// </summary>
    [RegularExpression(@"\s*\d+(\.\d+)?(\s+\d+(\.\d+)?)*\s*")] public string? Horizon { get; set; }

    public PvSystem Apply(PvSystem system) => !Enabled
        ? system
        : system with
        {
            LossFraction = SystemLossPercent / 100 ?? system.LossFraction,
            Slope = Slope ?? system.Slope,
            Azimuth = Azimuth ?? system.Azimuth,
            Horizon = string.IsNullOrWhiteSpace(Horizon)
                ? system.Horizon
                : new Horizon(Horizon.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)))
        };
}
