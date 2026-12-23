using System.ComponentModel.DataAnnotations;
using PVForecast.Solar;

namespace PVForecast.Settings;

/// <summary>The PV installation. Values without a default must be configured, so a forgotten one stops the start-up.</summary>
public sealed class SiteSettings
{
    public const string SectionName = "Site";

    [Required, Range(-90, 90)] public double? Latitude { get; set; }
    [Required, Range(-180, 180)] public double? Longitude { get; set; }
    [Required, Range(1, 10_000)] public int? PanelQty { get; set; }

    /// <summary>Nameplate power of one panel, W.</summary>
    [Required, Range(1, 2_000)] public double? PanelOutputW { get; set; }

    /// <summary>Degrees from horizontal.</summary>
    [Required, Range(0, 90)] public double? Slope { get; set; }

    /// <summary>Degrees clockwise from north; 180 is south.</summary>
    [Required, Range(0, 360)] public double? Azimuth { get; set; }

    /// <summary>Largest AC output of the inverter, kW. Leave empty for no limit.</summary>
    [Range(0.1, 1_000)] public double? InverterCapacityKw { get; set; }

    /// <summary>Wiring, inverter conversion, soiling and mismatch losses together. An estimate until calibrated.</summary>
    [Range(0, 50)] public double SystemLossPercent { get; set; } = 8;

    /// <summary>Panel height above ground, m. Only affects cooling by wind.</summary>
    [Range(0.5, 100)] public double PanelHeight { get; set; } = 5;

    // Two decimals is about 1 km, finer than the weather grids, and keeps the exact address out of requests.
    public double GridLatitude => Math.Round(Latitude!.Value, 2);
    public double GridLongitude => Math.Round(Longitude!.Value, 2);

    public PvSystem ToPvSystem() => new(
        Latitude!.Value, Longitude!.Value, PanelQty!.Value * PanelOutputW!.Value, Slope!.Value, Azimuth!.Value,
        InverterCapacityKw * 1000, SystemLossPercent / 100, PanelHeight);
}
