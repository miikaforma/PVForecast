namespace PVForecast.Solar;

public static class Atmosphere
{
    /// <summary>Radiation reaching the top of the atmosphere, W/m2 (Spencer 1971).</summary>
    public static double ExtraterrestrialRadiation(DateTimeOffset time)
    {
        var b = 2 * Math.PI * (time.UtcDateTime.DayOfYear - 1) / 365;
        return 1366.1 * (1.00011 + 0.034221 * Math.Cos(b) + 0.00128 * Math.Sin(b)
                         + 0.000719 * Math.Cos(2 * b) + 0.000077 * Math.Sin(2 * b));
    }

    /// <summary>Relative air mass (Kasten and Young 1989). Angles below the horizon use the value at the horizon.</summary>
    public static double RelativeAirMass(double zenith)
    {
        zenith = Math.Min(zenith, 90);
        return 1 / (Angle.Cos(zenith) + 0.50572 * Math.Pow(96.07995 - zenith, -1.6364));
    }

    /// <summary>
    /// Clear-sky beam radiation (Meinel 1976), W/m2. Only its shape over an hour matters:
    /// the weather model decides the amount.
    /// </summary>
    public static double ClearSkyDni(DateTimeOffset time, double zenith) =>
        zenith >= 90 ? 0 : ExtraterrestrialRadiation(time) * Math.Pow(0.7, Math.Pow(RelativeAirMass(zenith), 0.678));

    /// <summary>Clear-sky global horizontal radiation (Haurwitz 1945), W/m2.</summary>
    public static double ClearSkyGhi(double zenith)
    {
        var cos = Angle.Cos(zenith);
        return cos <= 0 ? 0 : 1098 * cos * Math.Exp(-0.057 / cos);
    }
}
