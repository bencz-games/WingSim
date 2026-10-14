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

    /// <summary>
    /// The state is ellipsoidal, the air is laid out above mean sea level (backlog 08 §10, research 14 B1 §3.5): where
    /// the geoid lies N = −50 m below the ellipsoid, a CG at h = 3 000 m above the ellipsoid is H = h − N = 3 050 m above
    /// MSL. <c>airdata.altitude_msl_m</c> reads H, the static pressure is the column's at H (not at h: 50 m higher is
    /// ≈ 4.5 hPa less at this height), so is the density, and the indicated altitude at standard setting is H's pressure
    /// altitude. With N = 0 nothing changes (every flat-world test).
    /// </summary>
    [Fact]
    public void AltitudeMslUsesTheGeoid()
    {
        const double n = -50, h = 3000;
        using var sim = new SimHarness();
        sim.World.Undulation = n;
        sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = h }, 0.3, 140, 0.05, 80);
        var s = sim.Aircraft.State;
        Assert.Equal(h, s.Geodetic.Height, 1e-6);
        sim.Run(SimHarness.Dt); // one step: the environment of the step is sampled at its start state s

        double msl = s.Geodetic.Height - n;
        Assert.Equal(sim.Aircraft.State.Geodetic.Height + 50, sim["airdata.altitude_msl_m"], 1e-9);
        var step = sim.Aircraft.FlightModel.CurrentStep;
        Assert.Equal(msl, step.AltitudeMsl, 1e-9);
        var expected = sim.Atmosphere.Sample(msl);
        Assert.Equal(expected.Pressure, step.Air.Pressure, 1e-9);
        Assert.Equal(expected.Density, step.Air.Density, 1e-12);
        Assert.Equal(StandardAtmosphere.PressureAltitude(expected.Pressure) * Core.Units.Units.MetersToFeet, sim["airdata.altitude_ft"], 1e-3);
        double ellipsoidal = sim.Atmosphere.Sample(h).Pressure;
        Assert.InRange(ellipsoidal - step.Air.Pressure, 440, 452); // 50 m at 3 km: ρ·g·Δh = 0.909 × 9.80 × 50 ≈ 446 Pa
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
