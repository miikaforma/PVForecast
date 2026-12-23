using System.Text.Json;
using PVForecast.Solar;

namespace PVForecast.Tests;

/// <summary>Compares the C# model with pvlib and FMI's Python package. See tools/generate_reference.py.</summary>
public class ReferenceTests
{
    private static readonly Reference Data = JsonSerializer.Deserialize<Reference>(
        File.ReadAllText("Fixtures/reference.json"), JsonSerializerOptions.Web)!;

    [Fact]
    public void Sun_position_matches_pvlib()
    {
        Assert.NotEmpty(Data.Sun);
        Assert.All(Data.Sun, expected =>
        {
            var actual = SolarPosition.At(expected.Time, Data.Latitude, Data.Longitude);
            Assert.Equal(expected.Zenith, actual.Zenith, 0.02);
            Assert.Equal(expected.Azimuth, actual.Azimuth, 0.03);
            if (expected.Zenith < 90) Assert.Equal(expected.ApparentZenith, actual.ApparentZenith, 0.03);
        });
    }

    [Fact]
    public void Panel_model_matches_fmi_package()
    {
        Assert.NotEmpty(Data.Panels);
        Assert.All(Data.Panels, expected =>
        {
            var model = new PvModel(new PvSystem(Data.Latitude, Data.Longitude, Data.PeakPowerW, expected.Slope,
                expected.Azimuth, InverterLimitW: null, LossFraction: 0, Data.PanelHeight));
            var actual = model.Calculate(expected.Time, SolarPosition.At(expected.Time, Data.Latitude, Data.Longitude),
                new Conditions(expected.Ghi, expected.Dni, expected.Dhi, expected.Albedo, expected.T, expected.Wind));

            Assert.Equal(expected.Irradiance, actual.Irradiance, Tolerance(expected.Irradiance));
            Assert.Equal(expected.ModuleTemperature, actual.ModuleTemperature, 0.1);
            Assert.Equal(expected.PowerW, actual.PowerW, Tolerance(expected.PowerW));
        });
    }

    /// <summary>1 W, or 0.1 % for the extreme values that random low-sun inputs produce.</summary>
    private static double Tolerance(double expected) => Math.Max(1, expected * 0.001);

    private sealed record Reference(double Latitude, double Longitude, double PanelHeight, double PeakPowerW, Sun[] Sun, Panel[] Panels);
    private sealed record Sun(DateTimeOffset Time, double Zenith, double ApparentZenith, double Azimuth);
    private sealed record Panel(DateTimeOffset Time, double Slope, double Azimuth, double Ghi, double Dni, double Dhi,
        double Albedo, double T, double Wind, double Irradiance, double ModuleTemperature, double PowerW);
}
