using WingSim.Environment.Atmosphere;

namespace WingSim.Tests;

public class AtmosphereColumnTests
{
    [Theory]
    [InlineData(0, 288.15, 101325.0, 1.2250)]
    [InlineData(11019.13, 216.65, 22632.1, 0.36392)]   // 11 km geopotential (US-1976 Table I)
    [InlineData(20063.1, 216.65, 5474.89, 0.08803)]    // 20 km geopotential
    [InlineData(32161.9, 228.65, 868.019, 0.013225)]   // 32 km geopotential
    public void StandardColumnMatchesUsStandardAtmosphere1976(double h, double t, double p, double rho)
    {
        var s = AtmosphereColumn.Standard.Sample(h);
        Assert.Equal(t, s.Temperature, 0.01);
        Assert.Equal(p, s.Pressure, p * 1e-4);
        Assert.Equal(rho, s.Density, rho * 1e-3);
        Assert.Equal(0, s.VaporPressure);
    }

    [Theory]
    [InlineData(-300)]
    [InlineData(1234)]
    [InlineData(9000)]
    [InlineData(15000)]
    [InlineData(25000)]
    public void StandardColumnEqualsStandardAtmosphere(double h)
    {
        var a = AtmosphereColumn.Standard.Sample(h);
        var b = StandardAtmosphere.Sample(h);
        Assert.Equal(b.Pressure, a.Pressure, b.Pressure * 1e-10);
        Assert.Equal(b.Temperature, a.Temperature, 1e-9);
    }

    /// <summary>
    /// ISA ± ΔT column vs. an independent fine RK4 integration of dp/dh = −p·g(h)/(R·T(h)) in geometric
    /// height with inverse-square gravity: the exact layer solution must agree to far better than 1 m.
    /// </summary>
    [Theory]
    [InlineData(-25)]
    [InlineData(15)]
    [InlineData(30)]
    public void IsaDeviationMatchesNumericalHydrostaticIntegration(double deltaT)
    {
        var column = AtmosphereColumn.Isa(deltaT, 100500);
        const double re = StandardAtmosphere.EarthRadius;
        double T(double h) => StandardAtmosphere.Temperature(h) + deltaT;
        double G(double h) => StandardAtmosphere.G0 * (re / (re + h)) * (re / (re + h));
        double F(double h, double p) => -p * G(h) / (StandardAtmosphere.GasConstant * T(h));

        double p = 100500, hh = 0, step = 1.0;
        while (hh < 15000 - 1e-9)
        {
            double k1 = F(hh, p), k2 = F(hh + step / 2, p + step / 2 * k1);
            double k3 = F(hh + step / 2, p + step / 2 * k2), k4 = F(hh + step, p + step * k3);
            p += step / 6 * (k1 + 2 * k2 + 2 * k3 + k4);
            hh += step;
            if (Math.Abs(hh % 1000) < 1e-6)
            {
                var s = column.Sample(hh);
                double heightError = Math.Abs(s.Pressure - p) / (s.Density * G(hh));
                Assert.True(heightError < 0.01, $"h={hh}: {heightError:F4} m");
            }
        }
    }

    [Fact]
    public void FacadeKeepsQnhAndIsaDeviationSemantics()
    {
        var model = new AtmosphereModel { Qnh = 102000, IsaDeviation = -10 };
        Assert.Equal(102000, model.Sample(0).Pressure, 1e-6);
        Assert.Equal(288.15 - 10, model.Sample(0).Temperature, 1e-9);
        Assert.Equal(StandardAtmosphere.Temperature(3000) - 10, model.Sample(3000).Temperature, 1e-9);
        // Cold air is denser, so pressure falls faster with height than on a standard day.
        Assert.True(model.Sample(3000).Pressure < AtmosphereColumn.Isa(0, 102000).Pressure(3000));
    }

    [Fact]
    public void InversionIsContinuousAndHydrostatic()
    {
        var column = AtmosphereColumn.FromLevels(
        [
            new AtmosphereLevel(0, 278.0, 276.0),
            new AtmosphereLevel(300, 285.0, 270.0),   // radiation inversion: +7 K in 300 m
            new AtmosphereLevel(1500, 278.0, 265.0),
            new AtmosphereLevel(3000, 268.0),
        ], PressureAnchor.AtSeaLevel(101800));

        Assert.Equal(101800, column.Pressure(0), 1e-6);
        Assert.Equal(278.0, column.Temperature(0), 1e-9);
        Assert.Equal(285.0, column.Temperature(300), 1e-9);
        Assert.Equal(281.5, column.Temperature(150), 0.01);
        Assert.True(column.Temperature(150) > column.Temperature(0));

        foreach (double z in new[] { 300.0, 1500.0, 3000.0 })
        {
            Assert.Equal(column.Pressure(z - 1e-6), column.Pressure(z + 1e-6), 1e-3);
            Assert.Equal(column.Temperature(z - 1e-6), column.Temperature(z + 1e-6), 1e-6);
        }

        // Hydrostatic balance dp/dh = −ρ·g(h) everywhere (geometric height, inverse-square gravity).
        foreach (double z in new[] { 100.0, 700.0, 2200.0, 8000.0 })
        {
            const double d = 0.5;
            double dpdh = (column.Pressure(z + d) - column.Pressure(z - d)) / (2 * d);
            double g = StandardAtmosphere.G0 * Math.Pow(StandardAtmosphere.EarthRadius / (StandardAtmosphere.EarthRadius + z), 2);
            Assert.Equal(-column.Sample(z).Density * g, dpdh, Math.Abs(dpdh) * 2e-3);
        }

        // Above the sounding the profile continues as ISA with the top level's deviation.
        double dev = column.IsaDeviation(3000);
        Assert.Equal(StandardAtmosphere.Temperature(9000) + dev, column.Temperature(9000), 1e-6);
    }

    [Fact]
    public void HumidAirIsLighter()
    {
        // 30 °C, 100 % RH at sea level: e/p ≈ 0.042, T_v ≈ 1.016·T ⇒ ρ about 1.6 % lower and density
        // altitude about 550 ft higher than the same dry day (doc 03 §3.2).
        var dry = AtmosphereColumn.FromLevels([new AtmosphereLevel(0, 303.15)], PressureAnchor.AtSeaLevel(101325)).Sample(0);
        var wet = AtmosphereColumn.FromLevels([new AtmosphereLevel(0, 303.15, 303.15)], PressureAnchor.AtSeaLevel(101325)).Sample(0);
        Assert.Equal(101325, wet.Pressure, 1e-6);
        Assert.Equal(1.0, wet.RelativeHumidity, 1e-9);
        Assert.Equal(4246, wet.VaporPressure, 15.0);  // IAPWS e_s(30 °C) = 42.46 hPa
        Assert.Equal(-0.0158, wet.Density / dry.Density - 1, 0.0005);
        double extraFt = (wet.DensityAltitude - dry.DensityAltitude) * 3.28084;
        Assert.InRange(extraFt, 500, 600);
        Assert.Equal(303.15, wet.DewPoint, 1e-6);
        Assert.True(wet.SpeedOfSound > dry.SpeedOfSound);
    }

    [Fact]
    public void DensityAltitudeMatchesClosedForm()
    {
        // Dry ISA+15 at sea level. Troposphere: DA = (T0/L)[1 − (ρ/ρ0)^0.234969] (geopotential).
        var s = AtmosphereColumn.Isa(15).Sample(0);
        double expected = 288.15 / 0.0065 * (1 - Math.Pow(s.Density / (101325 / (StandardAtmosphere.GasConstant * 288.15)), 0.234969));
        Assert.Equal(StandardAtmosphere.GeopotentialToGeometric(expected), s.DensityAltitude, 0.5);
        Assert.InRange(s.DensityAltitude * 3.28084, 1700, 1760);  // ≈ 1724 ft (rule of thumb: ~120 ft/°C)

        foreach (double h in new[] { 0.0, 5000.0, 11000.0, 15000.0, 25000.0 })
            Assert.Equal(h, StandardAtmosphere.Sample(h).DensityAltitude, 1e-3);
    }

    [Fact]
    public void QnhAnchorsTheStationAndColdDaysOverRead()
    {
        // Field at 800 m, QNH 1020 hPa, ISA−20: the altimeter set to QNH reads the field elevation exactly...
        var levels = new[] { new AtmosphereLevel(800, StandardAtmosphere.Temperature(800) - 20) };
        var column = AtmosphereColumn.FromQnh(levels, 102000, 800);
        Assert.Equal(800, AtmosphereModel.IndicatedAltitude(column.Pressure(800), 102000), 1e-6);
        Assert.Equal(102000, column.Qnh(800), 1e-6);

        // ...but 2000 m above it the altimeter over-reads by ≈ ΔT/T·Δh (ICAO cold-temperature correction).
        double indicated = AtmosphereModel.IndicatedAltitude(column.Pressure(2800), 102000);
        Assert.InRange(indicated - 2800, 120, 180);
    }

    [Fact]
    public void HumidityRelations()
    {
        foreach (double t in new[] { 233.15, 263.15, 288.15, 313.15 })
            Assert.Equal(t, Humidity.DewPoint(Humidity.SaturationVaporPressure(t)), 1e-9);
        Assert.Equal(611.2, Humidity.SaturationVaporPressure(273.15), 1e-9);
        Assert.Equal(2339, Humidity.SaturationVaporPressure(293.15), 10.0);  // IAPWS 23.39 hPa at 20 °C; Magnus within 0.3 %
    }

    [Fact]
    public void TotalAirTemperature()
    {
        // FL350 ISA, M 0.78: TAT = SAT·(1 + 0.2·M²) ≈ −27.6 °C.
        double sat = StandardAtmosphere.Temperature(10668);
        double tat = AirDataRelations.TotalAirTemperature(sat, 0.78);
        Assert.Equal(sat * (1 + 0.2 * 0.78 * 0.78), tat, 1e-9);
        Assert.Equal(-27.6, tat - 273.15, 0.1);
    }

    [Fact]
    public void SamplingDoesNotAllocate()
    {
        var column = AtmosphereColumn.FromLevels(
            [new AtmosphereLevel(0, 290, 285), new AtmosphereLevel(500, 293, 280), new AtmosphereLevel(4000, 270, 250)],
            PressureAnchor.AtSeaLevel(101325));
        double sum = column.Sample(100).Density;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++)
            sum += column.Sample(i).Density;
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
        Assert.True(sum > 0);
    }
}
