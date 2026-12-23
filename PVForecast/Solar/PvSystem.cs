namespace PVForecast.Solar;

/// <summary>One group of fixed panels behind one inverter.</summary>
/// <param name="Slope">Degrees from horizontal.</param>
/// <param name="Azimuth">Degrees clockwise from north; 180 is south.</param>
/// <param name="LossFraction">Wiring, inverter conversion, soiling and mismatch losses, 0-1.</param>
/// <param name="PanelHeight">Metres above ground, used to scale wind speed.</param>
/// <param name="Horizon">Trees, buildings and hills that block direct sun. Null for an open horizon.</param>
public sealed record PvSystem(
    double Latitude, double Longitude, double PeakPowerW, double Slope, double Azimuth,
    double? InverterLimitW, double LossFraction, double PanelHeight, Horizon? Horizon = null);
