using WingSim.Environment.Atmosphere;

namespace WingSim.Tests;

public class AtmosphereTests
{
    [Theory]
    [InlineData(0, 288.15, 101325.0, 1.2250)]
    [InlineData(11019.13, 216.65, 22632.1, 0.36392)] // 11 km geopotential
    [InlineData(20063.1, 216.65, 5474.89, 0.08803)]  // 20 km geopotential
    public void MatchesUsStandardAtmosphere1976(double h, double t, double p, double rho)
    {
        var s = StandardAtmosphere.Sample(h);
        Assert.Equal(t, s.Temperature, 0.01);
        Assert.Equal(p, s.Pressure, p * 1e-4);
        Assert.Equal(rho, s.Density, rho * 1e-3);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3000)]
    [InlineData(12500)]
    [InlineData(40000)]
    public void PressureAltitudeIsInverseOfPressure(double h) =>
        Assert.Equal(h, StandardAtmosphere.PressureAltitude(StandardAtmosphere.Pressure(h)), 1e-3);

    [Fact]
    public void SeaLevelSpeedOfSound() =>
        Assert.Equal(340.294, StandardAtmosphere.Sample(0).SpeedOfSound, 1e-2);
}
