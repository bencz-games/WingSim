using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Weather;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// Crosswind approach and de-crab at flaps 30, gear down, 140 KIAS. The 737 FCTM technique: crab on final, then in
/// the flare align the nose with the runway using rudder, with upwind aileron to stop the drift. A touchdown with a
/// little crab left (up to ≈ 5°) is acceptable.
/// <para>References:
/// <list type="bullet">
/// <item>Flight Safety Foundation ALAR briefing note 8.7: a 10 kt crosswind needs a 4–5° crab wings level, or about
/// 3° of into-wind bank in a steady sideslip.</item>
/// <item>Boeing 737NG FCTM (landing, crosswind): sideslip-only (zero crab) landings are not recommended with crosswind
/// components in excess of 17 kt at flaps 15, 20 kt at flaps 30 and 23 kt at flaps 40, "to ensure adequate ground
/// clearance" and "based on maintaining adequate control margin" (quoted in training forums; an older edition quoted
/// on code7700.com gives 26 kt for all flaps).</item>
/// <item>How Boeing sets that number (Boeing, "Crosswind Guidelines", W037s.16–17, flight operations symposium): the
/// crosswind at which a sideslip-only landing at light weight (1.1 OEW), aft CG and Vref needs 2/3 of the lateral
/// control (rolling moment) or 2/3 of the pedal, the remaining 1/3 being kept for gust recovery (747-400 flaps 30:
/// 43 % wheel, 30 % rudder at 15.8 kt → 16 kt; 767-300ER: 48 % wheel, 67 % rudder at 25.4 kt → 24 kt).</item>
/// <item>Demonstrated landing crosswind: 33 kt.</item>
/// </list></para>
/// <para>Evidence on the limits, at 140 KIAS with flaps 30 (AeroProbe):
/// <list type="bullet">
/// <item>Directional stability Cnβ is 0.175/rad (Boeing 747 in the approach: 0.184).</item>
/// <item>Rudder power Cnδr is 0.155/rad up to 10° of rudder. It falls to 0.087/rad at the full 26°, following the
/// DATCOM K′ curve for a plain flap (747: 0.105/rad; JSBSim's 737 uses a linear 0.20).</item>
/// <item>Dihedral effect Clβ is −0.31/rad at C_L 1.6. Full wheel gives a rolling-moment coefficient of 0.051.</item>
/// <item>A 26 kt sideslip (β ≈ 10.5°) uses ≈ 93 % of the rudder and ≈ 96 % of the wheel: the edge of the envelope,
/// far beyond the FCTM's 20 kt at flaps 30, and only a measured output here (backlog 08 §1).</item>
/// <item>The 33 kt demonstrated crosswind is flown by leaving ≈ 5° of crab at touchdown. That keeps the rudder below
/// full deflection.</item>
/// </list></para>
/// </summary>
public sealed class CrosswindApproachTests(ITestOutputHelper output)
{
    private const double Kcas = 140, Altitude = 300;

    private sealed record Result(double Crab, double Bank, double Rudder, double RudderLimit, double Wheel, double Drift3s, double AlignTime);

    /// <summary>
    /// Approach in a uniform 90° crosswind from the left. The pilot holds altitude and speed. With
    /// <paramref name="decrabTo"/> null the aircraft is flown in a crab, wings level, rudder free. Otherwise, after
    /// 40 s of crab, the rudder brings the nose to that residual crab angle (into the wind, °; 0 = full sideslip)
    /// and the bank stops the drift.
    /// </summary>
    private static Result Fly(double crosswindKt, double? decrabTo)
    {
        using var sim = new SimHarness();
        sim["controls.flaps.lever"] = 7;
        var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = Altitude }, 0, TrimSpeed.Kcas(Kcas), 0, gearDown: true);
        Assert.True(trim.Converged, trim.ToString());
        sim.Wind.BoundaryLayer = BoundaryLayer.Default with { Height = 0 };
        sim.Wind.SetLayers([new WindLayer(0, 270 * MathUtil.DegToRad, crosswindKt * Units.KnotsToMps)]);
        sim["controls.yaw_damper"] = 1;

        double hdgI = 0, trkI = 0, rollI = 0;
        bool decrab = false;
        double targetHeading = -(decrabTo ?? 0); // the nose stays left (into the wind) by the residual crab
        void Step()
        {
            sim.HoldAltitudeAndSpeed(Altitude, Kcas);
            double heading = MathUtil.WrapPi(sim["attitude.heading_deg"] * MathUtil.DegToRad) * MathUtil.RadToDeg;
            double track = MathUtil.WrapPi(sim["motion.track_deg"] * MathUtil.DegToRad) * MathUtil.RadToDeg;
            double phi = sim["attitude.roll_deg"], p = sim["motion.p_dps"];
            double bankWanted;
            if (decrab)
            {
                double e = heading - targetHeading;
                hdgI = Math.Clamp(hdgI + 0.1 * e * SimHarness.Dt, -1, 1);
                sim["controls.yaw"] = Math.Clamp(-0.12 * e - hdgI - 0.15 * sim["motion.r_dps"], -1, 1);
                trkI = Math.Clamp(trkI + 0.5 * track * SimHarness.Dt, -12, 12);
                bankWanted = Math.Clamp(-2.0 * track - trkI, -15, 15);
            }
            else
            {
                sim["controls.yaw"] = 0;
                trkI = Math.Clamp(trkI + 0.3 * track * SimHarness.Dt, -8, 8);
                bankWanted = Math.Clamp(-1.5 * track - trkI, -10, 10);
            }
            // Wheel: PI on the bank error (the dihedral effect of a steady sideslip needs a standing wheel input).
            rollI = Math.Clamp(rollI + 0.03 * (bankWanted - phi) * SimHarness.Dt, -1, 1);
            sim["controls.roll"] = Math.Clamp(0.06 * (bankWanted - phi) + rollI - 0.06 * p, -1, 1);
        }

        sim.Run(40, Step);
        double alignTime = double.NaN, drift = 0;
        if (decrabTo is not null)
        {
            decrab = true;
            trkI = 0;
            var frame = new Core.Geodesy.LocalTangentFrame(SimHarness.Airport);
            double east0 = frame.EcefToLocal(sim.Aircraft.State.PositionEcef).X;
            double t = 0;
            for (int i = 0; i < 300; i++)   // 30 s: alignment, then the steady sideslip
            {
                sim.Run(0.1, Step);
                t += 0.1;
                double heading = MathUtil.WrapPi(sim["attitude.heading_deg"] * MathUtil.DegToRad) * MathUtil.RadToDeg;
                if (double.IsNaN(alignTime) && Math.Abs(heading - targetHeading) < 1)
                    alignTime = t;
                if (t <= 3.05)
                    drift = Math.Max(drift, Math.Abs(frame.EcefToLocal(sim.Aircraft.State.PositionEcef).X - east0));
            }
        }
        else
        {
            sim.Run(20, Step);
        }
        double crab = MathUtil.WrapPi((sim["attitude.heading_deg"] - sim["motion.track_deg"]) * MathUtil.DegToRad) * MathUtil.RadToDeg;
        double ias = Math.Max(sim["airdata.ias_kt"], 1);
        double limit = Math.Max(4, 26 * Math.Min(1, (170 / ias) * (170 / ias)));   // FlightControls: flaps-down blow-down
        return new Result(crab, sim["attitude.roll_deg"], sim["surfaces.rudder.deg"], limit, sim["controls.roll"], drift, alignTime);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(25)]
    public void CrabAngleIsTheWindTriangle(double crosswindKt)
    {
        var r = Fly(crosswindKt, null);
        double cw = crosswindKt * Units.KnotsToMps, tas = 140 * Units.KnotsToMps * 1.015; // ≈ TAS at 300 m
        double expected = -Math.Atan(cw / Math.Sqrt(tas * tas - cw * cw)) * MathUtil.RadToDeg;
        output.WriteLine($"{crosswindKt} kt crosswind, crab: heading − track {r.Crab:0.00}° (wind triangle {expected:0.00}°), bank {r.Bank:0.0}°");
        Assert.Equal(expected, r.Crab, 0.6);
        Assert.InRange(Math.Abs(r.Bank), 0, 1.5);
    }

    /// <summary>
    /// Steady sideslip, nose on the runway heading, 10 kt: ≈ 3° of into-wind bank (Flight Safety Foundation) with a
    /// fraction of the rudder.
    /// </summary>
    [Theory]
    [InlineData(10, 1.5, 4.5, 0.0, 0.5)]
    public void SteadySideslipNeedsIntoWindBankAndRudder(double crosswindKt, double minBank, double maxBank, double minRudder, double maxRudder)
    {
        var r = Fly(crosswindKt, 0);
        output.WriteLine($"{crosswindKt} kt crosswind, sideslip: crab {r.Crab:0.00}°, bank {r.Bank:0.0}° (into wind = left), rudder {r.Rudder:0.0}° of {r.RudderLimit:0.0}°, wheel {r.Wheel:0.00}");
        Assert.InRange(Math.Abs(r.Crab), 0, 1.0);
        Assert.InRange(-r.Bank, minBank, maxBank);
        Assert.InRange(r.Rudder / r.RudderLimit, minRudder, maxRudder + 1e-6);
        Assert.InRange(Math.Abs(r.Wheel), 0, 0.95);
    }

    /// <summary>
    /// The FCTM's sideslip-only limit at flaps 30, 20 kt, is where Boeing's criterion puts 2/3 of the lateral control or
    /// 2/3 of the pedal (class summary). Flown here at 140 KIAS and the harness's mass, not at 1.1 OEW and Vref, so the
    /// band around 2/3 is wide: the larger of the wheel and the rudder fractions within 0.5–0.85, crab ≤ 1°, into-wind
    /// bank. Beyond it, the 26 kt sideslip is printed as a measured output, not judged (backlog 08 §1: wheel 0.956, the
    /// roll authority against the dihedral effect Clβ with the flaps down).
    /// </summary>
    [Fact]
    public void SideslipAtTheFctmLimitUsesAboutTwoThirdsOfTheControls()
    {
        var r = Fly(20, 0);
        double rudder = r.Rudder / r.RudderLimit, wheel = Math.Abs(r.Wheel);
        output.WriteLine($"20 kt crosswind (FCTM sideslip-only limit, flaps 30), sideslip: crab {r.Crab:0.00}°, bank {r.Bank:0.0}°, " +
                         $"rudder {r.Rudder:0.0}° of {r.RudderLimit:0.0}° ({100 * rudder:0} %), wheel {100 * wheel:0} % (Boeing's criterion: 2/3 of either)");
        foreach (double kt in new[] { 17.0, 23.0, 26.0 })
        {
            var m = Fly(kt, 0);
            output.WriteLine($"  measured, {kt} kt sideslip: crab {m.Crab:0.00}°, bank {m.Bank:0.0}°, rudder {100 * m.Rudder / m.RudderLimit:0} %, wheel {100 * Math.Abs(m.Wheel):0} %");
        }
        Assert.InRange(Math.Abs(r.Crab), 0, 1.0);
        Assert.InRange(-r.Bank, 1.0, 8.0);
        Assert.InRange(Math.Max(rudder, wheel), 0.5, 0.85);
    }

    /// <summary>
    /// The demonstrated 33 kt crosswind: the 737 technique de-crabs to ≈ 5° of residual crab at touchdown, which keeps
    /// the rudder below full deflection and the bank shallow (nacelle and wingtip clearance).
    /// </summary>
    [Fact]
    public void DemonstratedCrosswindIsFlownWithAResidualCrab()
    {
        var r = Fly(33, 5);
        output.WriteLine($"33 kt crosswind, de-crab to 5°: crab {r.Crab:0.00}°, bank {r.Bank:0.0}°, rudder {r.Rudder:0.0}° of {r.RudderLimit:0.0}°, wheel {r.Wheel:0.00}");
        Assert.InRange(Math.Abs(r.Crab), 4, 6);
        Assert.True(r.Rudder < 0.95 * r.RudderLimit, "rudder margin");
        Assert.InRange(Math.Abs(r.Wheel), 0, 0.95);
        Assert.InRange(-r.Bank, 0, 7);
    }

    /// <summary>
    /// De-crab at 20 kt in the flare: the rudder brings the nose onto the runway heading within 3 s. The drift in those
    /// 3 s (touchdown follows the de-crab within ~2–4 s) stays under 5 m.
    /// </summary>
    [Fact]
    public void DecrabAlignsTheNoseWithoutDrifting()
    {
        var r = Fly(20, 0);
        output.WriteLine($"20 kt de-crab: aligned (±1°) after {r.AlignTime:0.0} s, lateral drift over 3 s {r.Drift3s:0.0} m, steady bank {r.Bank:0.0}°, rudder {r.Rudder:0.0}°");
        Assert.True(r.AlignTime <= 3, $"aligned after {r.AlignTime:0.0} s");
        Assert.True(r.Drift3s < 5, $"drift {r.Drift3s:0.0} m");
    }

    /// <summary>
    /// Touchdown with the 5° residual crab of the 33 kt technique, 130 kt, in the 33 kt crosswind. The main-gear side
    /// loads stay below the limit load (the 25.485 side load, 0.8 × the vertical reaction; the package's ultimate
    /// side load / 1.5), the gear holds, and the tyres take the crab down to the ≈ 2° slip angle that their side force
    /// against the 33 kt crosswind needs within 2 s.
    /// </summary>
    [Fact]
    public void CrabbedTouchdownLoadsTheGearWithinLimits()
    {
        using var sim = new SimHarness();
        sim.Wind.BoundaryLayer = BoundaryLayer.Default with { Height = 0 };
        sim.Wind.SetLayers([new WindLayer(0, 270 * MathUtil.DegToRad, 33 * Units.KnotsToMps)]);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, -5 * MathUtil.DegToRad); // nose 5° left of the runway (into the wind)
        sim["controls.flaps.lever"] = 7;
        sim["surfaces.flap.L.deg"] = sim["surfaces.flap.R.deg"] = 30;
        sim["surfaces.slat.L.pct"] = sim["surfaces.slat.R.pct"] = 100;
        sim["controls.parking_brake"] = 0;
        sim["controls.speedbrake.lever"] = 1.2;
        var s = sim.Aircraft.State;
        // Moving straight down the runway (north) at 130 kt while the nose points 5° left.
        var geo = s.Geodetic;
        var north = Core.Geodesy.Wgs84.NedToEcef(geo.Latitude, geo.Longitude).Rotate(new Vec3d(1, 0, 0));
        sim.Aircraft.SetState(s with { VelocityEcef = north * (130 * Units.KnotsToMps) });
        double maxSide = 0, alignTime = double.NaN, t = 0;
        while (t < 8)
        {
            sim.Run(0.05, () => sim["controls.yaw"] = Math.Clamp(-0.1 * MathUtil.WrapPi(sim["attitude.heading_deg"] * MathUtil.DegToRad) * MathUtil.RadToDeg, -1, 1));
            t += 0.05;
            maxSide = Math.Max(maxSide, Math.Max(Math.Abs(sim["gear.main.L.side_force_n"]), Math.Abs(sim["gear.main.R.side_force_n"])));
            double crab = MathUtil.WrapPi((sim["attitude.heading_deg"] - sim["motion.track_deg"]) * MathUtil.DegToRad) * MathUtil.RadToDeg;
            if (double.IsNaN(alignTime) && Math.Abs(crab) < 2.5)
                alignTime = t;
        }
        const double limitSide = 410_000 / 1.5;
        output.WriteLine($"5° crabbed touchdown at 130 kt, 33 kt crosswind: peak main-gear side load {maxSide / 1000:0} kN (limit {limitSide / 1000:0} kN), " +
                         $"crab below 2.5° after {alignTime:0.0} s, gear damage {sim["damage.gear.main.L"] + sim["damage.gear.main.R"]}");
        Assert.True(maxSide < limitSide, "side load within the limit");
        Assert.Equal(0, sim["damage.gear.main.L"] + sim["damage.gear.main.R"]);
        Assert.True(alignTime < 2, "the tyres take out most of the crab");
    }
}
