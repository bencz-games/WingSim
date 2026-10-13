using WingSim.Environment.Atmosphere;

namespace WingSim.Tests;

/// <summary>
/// Derived flight conditions (JSBSim <c>FGAuxiliary</c> equivalents): the air-data relations against their
/// definitions and the <c>airdata.*</c> / <c>motion.*</c> outputs of the 737 against analytic values.
/// </summary>
public sealed class AirDataTests
{
    [Fact]
    public void AtSeaLevelIsaCalibratedAndEquivalentAirspeedEqualTrueAirspeed()
    {
        var sl = StandardAtmosphere.Sample(0);
        foreach (double tas in new[] { 50.0, 120.0, 250.0 })
        {
            double mach = tas / sl.SpeedOfSound;
            Assert.Equal(tas, AirDataRelations.CalibratedAirspeed(sl.Pressure, mach), 1e-3);
            // ρ(0) from the gas law is 1.2250002 kg/m³ against the tabulated 1.225: equal to 1e-7 relative.
            Assert.Equal(tas, AirDataRelations.EquivalentAirspeed(tas, sl.Density), tas * 1e-6);
            Assert.Equal(mach, AirDataRelations.MachFromCalibratedAirspeed(tas, sl.Pressure), 1e-6);
        }
    }

    [Fact]
    public void AtAltitudeCasIsBelowTasAndInvertsExactly()
    {
        var air = StandardAtmosphere.Sample(10_668); // FL350
        double mach = 0.78;
        double cas = AirDataRelations.CalibratedAirspeed(air.Pressure, mach);
        // FL350, M0.78 ≈ 264 KCAS (impact pressure 11.8 kPa on a 23.8 kPa static; standard air-data tables).
        Assert.InRange(cas * Core.Units.Units.MpsToKnots, 260, 268);
        Assert.Equal(mach, AirDataRelations.MachFromCalibratedAirspeed(cas, air.Pressure), 1e-9);
    }

    [Fact]
    public void PublishedDerivedAirDataMatchesItsDefinitions()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3000 }, 0.3, 140, 0.05, 80);
        sim.Run(5);

        double tas = sim["airdata.tas_mps"];
        var air = sim.Aircraft.FlightModel.CurrentStep.Air;
        Assert.Equal(tas * Math.Sqrt(air.Density / StandardAtmosphere.SeaLevelDensity) * Core.Units.Units.MpsToKnots,
            sim["airdata.eas_kt"], 1e-6);

        double vs = sim["airdata.vs_fpm"] / Core.Units.Units.MpsToFeetPerMinute;
        double gs = sim["motion.groundspeed_kt"] * Core.Units.Units.KnotsToMps;
        Assert.Equal(Math.Atan2(vs, gs) * 180 / Math.PI, sim["motion.flight_path_deg"], 1e-6);

        // Trimmed, wings level: the pilot feels the CG load factor (no rotation), α barely moves.
        Assert.Equal(sim["motion.load_factor"], sim["motion.pilot.load_factor"], 0.02);
        Assert.InRange(sim["airdata.alpha_dot_dps"], -0.5, 0.5);

        // A pull: α rises, and the pilot ahead of the CG feels the pitch acceleration (q̇·x) on top of the CG nz.
        sim["controls.pitch"] = 0.6;
        double maxAlphaDot = 0, maxDifference = 0;
        sim.Run(1.0, () =>
        {
            maxAlphaDot = Math.Max(maxAlphaDot, sim["airdata.alpha_dot_dps"]);
            maxDifference = Math.Max(maxDifference, Math.Abs(sim["motion.pilot.load_factor"] - sim["motion.load_factor"]));
        });
        Assert.True(maxAlphaDot > 0.5, $"α̇ during a pull {maxAlphaDot:0.00}°/s");
        Assert.True(maxDifference > 0.005, $"pilot − CG load factor {maxDifference:0.000} g");
    }
}
