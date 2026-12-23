namespace PVForecast.Solar;

/// <summary>Position of the sun. All angles in degrees; azimuth is clockwise from north.</summary>
/// <param name="Zenith">Geometric zenith angle.</param>
/// <param name="ApparentZenith">Zenith angle corrected for atmospheric refraction.</param>
public readonly record struct SolarPosition(double Zenith, double ApparentZenith, double Azimuth)
{
    /// <summary>Low-precision Meeus algorithm (as used by NOAA), accurate to about 0.01 degrees.</summary>
    public static SolarPosition At(DateTimeOffset time, double latitude, double longitude)
    {
        var julianDay = time.ToUnixTimeMilliseconds() / 86_400_000.0 + 2440587.5;
        var t = (julianDay - 2451545.0) / 36525.0;

        var meanLongitude = 280.46646 + t * (36000.76983 + t * 0.0003032);
        var meanAnomaly = 357.52911 + t * (35999.05029 - 0.0001537 * t);
        var centre = Angle.Sin(meanAnomaly) * (1.914602 - t * (0.004817 + 0.000014 * t))
                     + Angle.Sin(2 * meanAnomaly) * (0.019993 - 0.000101 * t)
                     + Angle.Sin(3 * meanAnomaly) * 0.000289;
        var ascendingNode = 125.04 - 1934.136 * t;
        var longitudeOfSun = meanLongitude + centre - 0.00569 - 0.00478 * Angle.Sin(ascendingNode);
        var obliquity = 23.0 + (26.0 + (21.448 - t * (46.815 + t * (0.00059 - t * 0.001813))) / 60) / 60
                        + 0.00256 * Angle.Cos(ascendingNode);

        var declination = Angle.Asin(Angle.Sin(obliquity) * Angle.Sin(longitudeOfSun));
        var rightAscension = Angle.Atan2(Angle.Cos(obliquity) * Angle.Sin(longitudeOfSun), Angle.Cos(longitudeOfSun));

        var siderealTime = 280.46061837 + 360.98564736629 * (julianDay - 2451545.0) + 0.000387933 * t * t
                           - 0.00478 * Angle.Sin(ascendingNode) * Angle.Cos(obliquity);
        var hourAngle = siderealTime + longitude - rightAscension;

        var elevation = Angle.Asin(Angle.Sin(latitude) * Angle.Sin(declination)
                                   + Angle.Cos(latitude) * Angle.Cos(declination) * Angle.Cos(hourAngle));
        var azimuth = 180 + Angle.Atan2(
            Angle.Sin(hourAngle),
            Angle.Cos(hourAngle) * Angle.Sin(latitude) - Angle.Tan(declination) * Angle.Cos(latitude));

        return new SolarPosition(90 - elevation, 90 - elevation - Refraction(elevation), (azimuth % 360 + 360) % 360);
    }

    /// <summary>Atmospheric refraction at 1013.25 hPa and 12 C, the same formula as NREL SPA.</summary>
    private static double Refraction(double elevation) =>
        elevation < -0.8333
            ? 0
            : 1013.25 / 1010 * 283 / 285 * 1.02 / (60 * Angle.Tan(elevation + 10.3 / (elevation + 5.11)));

    /// <summary>Cosine of the angle between the sun and the panel normal; negative when the sun is behind the panel.</summary>
    public double CosIncidence(double slope, double panelAzimuth) =>
        Angle.Cos(slope) * Angle.Cos(ApparentZenith)
        + Angle.Sin(slope) * Angle.Sin(ApparentZenith) * Angle.Cos(Azimuth - panelAzimuth);
}

internal static class Angle
{
    private const double Rad = Math.PI / 180;
    public static double Sin(double degrees) => Math.Sin(degrees * Rad);
    public static double Cos(double degrees) => Math.Cos(degrees * Rad);
    public static double Tan(double degrees) => Math.Tan(degrees * Rad);
    public static double Asin(double value) => Math.Asin(Math.Clamp(value, -1, 1)) / Rad;
    public static double Atan2(double y, double x) => Math.Atan2(y, x) / Rad;
    public static double ToRadians(double degrees) => degrees * Rad;
}
