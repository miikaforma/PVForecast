namespace PVForecast.Solar;

/// <summary>Weather at one instant. Radiation in W/m2, temperature in C, wind in m/s at 10 m.</summary>
public readonly record struct Conditions(
    double Ghi, double Dni, double Dhi, double Albedo, double Temperature, double Wind);

public readonly record struct PanelOutput(double Irradiance, double ModuleTemperature, double PowerW);

/// <summary>
/// Converts weather into AC power. The chain follows FMI's open PV forecast package (MIT,
/// https://github.com/fmidev/fmi-open-pv-forecast-packaged), with system losses and an inverter limit added.
/// </summary>
public sealed class PvModel(PvSystem system)
{
    private const double ReflectanceConstant = 0.169;

    private readonly double _diffuseTransmission = 1 - DiffuseReflectance(system.Slope, sky: true);
    private readonly double _groundTransmission = 1 - DiffuseReflectance(system.Slope, sky: false);

    public PanelOutput Calculate(DateTimeOffset time, SolarPosition sun, Conditions weather)
    {
        var cosIncidence = Math.Max(0, sun.CosIncidence(system.Slope, system.Azimuth));

        var visibleSun = system.Horizon?.VisibleSun(sun) ?? 1;

        var beam = weather.Dni * visibleSun * cosIncidence * (1 - BeamReflectance(cosIncidence));
        var sky = SkyDiffuseOnPanel(time, sun, weather, cosIncidence, visibleSun) * _diffuseTransmission;
        var ground = weather.Ghi * weather.Albedo * (1 - Angle.Cos(system.Slope)) / 2 * _groundTransmission;
        var absorbed = beam + sky + ground;

        var moduleTemperature = ModuleTemperature(absorbed, weather);
        var dc = system.PeakPowerW * absorbed / 1000 * RelativeEfficiency(absorbed, moduleTemperature);
        var ac = dc * (1 - system.LossFraction);

        return new PanelOutput(absorbed, moduleTemperature, Math.Min(ac, system.InverterLimitW ?? double.PositiveInfinity));
    }

    /// <summary>Sky diffuse radiation on the panel, Perez-Driesse (2024), a continuous version of Perez (1990).</summary>
    private double SkyDiffuseOnPanel(
        DateTimeOffset time, SolarPosition sun, Conditions weather, double cosIncidence, double visibleSun)
    {
        if (weather.Dhi <= 0) return 0;

        var zenith = Angle.ToRadians(sun.ApparentZenith);
        var brightness = weather.Dhi * Atmosphere.RelativeAirMass(sun.ApparentZenith)
                         / Atmosphere.ExtraterrestrialRadiation(time);
        var clearness = weather.Dni / (weather.Dhi + weather.Dni);
        clearness /= 1 - 1.041 * Math.Pow(zenith, 3) * (clearness - 1);

        var f1 = PerezSpline.Evaluate(0, clearness) + PerezSpline.Evaluate(1, clearness) * brightness
                                                    + PerezSpline.Evaluate(2, clearness) * zenith;
        var f2 = PerezSpline.Evaluate(3, clearness) + PerezSpline.Evaluate(4, clearness) * brightness
                                                    + PerezSpline.Evaluate(5, clearness) * zenith;
        f1 = Math.Clamp(f1, 0, 0.9);

        // The bright area around the sun disappears behind an obstacle together with the sun. Under an overcast sky the
        // model still has such an area, but it is not tied to the sun, so there the obstacle must not matter.
        var circumsolar = cosIncidence / Math.Max(Angle.Cos(sun.ApparentZenith), Angle.Cos(85))
                          * (1 - Math.Clamp(clearness, 0, 1) * (1 - visibleSun));
        return Math.Max(0, weather.Dhi * (0.5 * (1 - f1) * (1 + Angle.Cos(system.Slope))
                                          + f1 * circumsolar
                                          + f2 * Angle.Sin(system.Slope)));
    }

    /// <summary>Share of beam radiation reflected by the panel glass (Martin and Ruiz 2001).</summary>
    private static double BeamReflectance(double cosIncidence)
    {
        var atNormal = Math.Exp(-1 / ReflectanceConstant);
        return (Math.Exp(-cosIncidence / ReflectanceConstant) - atNormal) / (1 - atNormal);
    }

    private static double DiffuseReflectance(double slope, bool sky)
    {
        // A flat panel sees no ground, and the ground formula is undefined there.
        if (!sky && slope == 0) return 1;

        var b = Angle.ToRadians(slope);
        var p = sky
            ? Math.Sin(b) + (Math.PI - b - Math.Sin(b)) / (1 + Math.Cos(b))
            : Math.Sin(b) + (b - Math.Sin(b)) / (1 - Math.Cos(b));
        return Math.Exp(-1 / ReflectanceConstant * (4 / (3 * Math.PI) * p - 0.074 * p * p));
    }

    /// <summary>King (2004), coefficients for close roof mounting.</summary>
    private double ModuleTemperature(double absorbed, Conditions weather)
    {
        var windAtPanel = weather.Wind * Math.Pow(system.PanelHeight / 10, 0.1429);
        return absorbed * Math.Exp(-2.98 - 0.0471 * windAtPanel) + weather.Temperature;
    }

    /// <summary>Efficiency relative to the nameplate rating (Huld 2010), limited to the range where it is dependable.</summary>
    private static double RelativeEfficiency(double absorbed, double moduleTemperature)
    {
        if (absorbed < 0.1) return 0;

        var ln = Math.Log(absorbed / 1000);
        var dt = moduleTemperature - 25;
        var efficiency = 1 - 0.017162 * ln - 0.040289 * ln * ln
                         + dt * (-0.004681 + 0.000148 * ln + 0.000169 * ln * ln)
                         + 0.000005 * dt * dt;
        return Math.Clamp(efficiency, 0.5, 1);
    }

    /// <summary>Quadratic B-splines for the six Perez-Driesse coefficients (values as published in pvlib, BSD-3).</summary>
    private static class PerezSpline
    {
        private const int Degree = 2;

        private static readonly double[] Knots =
            [0, 0, 0, 0.061, 0.187, 0.333, 0.487, 0.643, 0.778, 0.839, 1, 1, 1];

        private static readonly double[][] Coefficients =
        [
            [-0.053, -0.008, 0.131, 0.328, 0.557, 0.861, 1.212, 1.099, 0.544, 0.544],
            [0.529, 0.588, 0.770, 0.471, 0.241, -0.323, -1.239, -1.847, 0.157, 0.157],
            [-0.028, -0.062, -0.167, -0.216, -0.300, -0.355, -0.444, -0.365, -0.213, -0.213],
            [-0.071, -0.060, -0.026, 0.069, 0.086, 0.240, 0.305, 0.275, 0.118, 0.118],
            [0.061, 0.072, 0.106, -0.105, -0.085, -0.467, -0.797, -1.132, -1.455, -1.455],
            [-0.019, -0.022, -0.032, -0.028, -0.012, -0.008, 0.047, 0.124, 0.292, 0.292]
        ];

        /// <summary>De Boor's algorithm.</summary>
        public static double Evaluate(int coefficient, double x)
        {
            x = Math.Clamp(x, 0, 1);
            var c = Coefficients[coefficient];
            var k = Degree;
            while (k < c.Length - 1 && x >= Knots[k + 1]) k++;

            Span<double> d = [c[k - 2], c[k - 1], c[k]];
            for (var r = 1; r <= Degree; r++)
            for (var j = Degree; j >= r; j--)
            {
                var left = Knots[j + k - Degree];
                var alpha = (x - left) / (Knots[j + 1 + k - r] - left);
                d[j] = (1 - alpha) * d[j - 1] + alpha * d[j];
            }

            return d[Degree];
        }
    }
}
