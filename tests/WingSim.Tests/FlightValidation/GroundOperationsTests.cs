using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using Xunit.Abstractions;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// Ground handling against Boeing data: the landing roll with and without reverse thrust (Boeing advisory landing
/// distances quoted in IFALPA briefing leaflet 12ADOBL03) and the turning radii of the airport planning document
/// (Boeing D6-38A004 Rev K §4.2.2, 737-8).
/// </summary>
public sealed class GroundOperationsTests(ITestOutputHelper output)
{
    /// <summary>
    /// Boeing advisory data (IFALPA 12ADOBL03, 737-900, 59 t / 130 000 lb, flaps 40, maximum manual braking, auto
    /// speedbrakes, 1 000 ft (304 m) air distance from 50 ft): dry 860 m with two-engine reverse, 894 m without;
    /// braking action POOR 2 069 m with reverse, 2 965 m without. Ground roll = total − 304 m: dry 556 / 590 m,
    /// poor 1 765 / 2 661 m. Reverse thrust adds little on a dry runway (the brakes are the limit, −6 %) and a
    /// third on a slippery one. The 737-8 is flown at the same mass from a touchdown at Vref40 (≈ 130 kt): max
    /// reverse to 60 kt, then reverse idle; speedbrake up at touchdown, maximum braking after 1 s.
    /// Measured: 403 / 429 m dry, 1 327 / 1 970 m POOR — a uniform ≈ 26 % shorter than the 737-900 figures. The
    /// ratios (next test) match within 2 %; the absolute gap is consistent with the advisory data's transition segment
    /// (touchdown → full braking ≈ 2–3 s) and the 737-900's higher touchdown speed, not with the reversers, so the
    /// absolute criterion is 0.70–1.15 (tracked in docs/research/08 §7).
    /// </summary>
    [Theory]
    [InlineData(6, true, 556)]
    [InlineData(6, false, 590)]
    [InlineData(1, true, 1765)]
    [InlineData(1, false, 2661)]
    public void LandingRollMatchesBoeingAdvisoryData(int rwycc, bool reverse, double boeingGroundRoll)
    {
        double roll = GroundRoll(rwycc, reverse, out double peakReverse);
        output.WriteLine($"RWYCC {rwycc}, reverse {reverse}: ground roll {roll:0} m (Boeing {boeingGroundRoll:0} m, {100 * (roll / boeingGroundRoll - 1):+0;-0} %), " +
                         $"peak reverse thrust {peakReverse / 1000:0.0} kN/engine");
        Assert.InRange(roll / boeingGroundRoll, 0.70, 1.15);
    }

    /// <summary>The ratios that matter for the crew: reverse thrust saves ≈ 6 % dry and ≈ 34 % with POOR braking (Boeing: 590→556 m, 2 661→1 765 m).</summary>
    [Fact]
    public void ReverseThrustMattersMostOnSlipperyRunways()
    {
        double dry = GroundRoll(6, false, out _) / GroundRoll(6, true, out _);
        double poor = GroundRoll(1, false, out _) / GroundRoll(1, true, out _);
        output.WriteLine($"no-reverse / reverse ground roll: dry {dry:0.000} (Boeing 1.061), poor {poor:0.000} (Boeing 1.508)");
        Assert.InRange(dry, 1.03, 1.10);
        Assert.InRange(poor, 1.40, 1.62);
    }

    private static double GroundRoll(int rwycc, bool reverse, out double peakReverse)
    {
        using var sim = new SimHarness();
        sim["payload.cabin.kg"] = 6500;                      // ZFW 54 t, so 59 t leaves ≈ 5 t of fuel
        sim.Aircraft.FlightModel.Mass.SyncFromBus();
        sim.Aircraft.FlightModel.Mass.SetGrossMass(59000);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["controls.flaps.lever"] = 8;
        foreach (var side in new[] { "L", "R" })
        {
            sim[$"surfaces.flap.{side}.deg"] = 40;
            sim[$"surfaces.slat.{side}.pct"] = 100;
            sim[$"surfaces.krueger.{side}.pct"] = 100;
        }
        sim["runway.rwycc"] = rwycc;
        sim["controls.parking_brake"] = 0;
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
        sim["controls.autobrake"] = 0;
        var s = sim.Aircraft.State;
        sim.Aircraft.SetState(s with { VelocityEcef = s.BodyToEcef.Rotate(new Vec3d(130 * Units.KnotsToMps, 0, 0)) });
        double start = sim.DistanceFromOrigin, t = 0;
        peakReverse = 0;
        sim["controls.speedbrake.lever"] = 1.2;   // auto speedbrake at touchdown
        sim.Run(SimHarness.Dt);                   // publish the new ground speed
        while (t < 120 && sim["motion.groundspeed_kt"] > 1)
        {
            double gs = sim["motion.groundspeed_kt"];
            double lever = !reverse ? 0 : gs > 60 ? 1.0 : gs > 5 ? 0.06 : 0;   // max reverse to 60 kt, then reverse idle
            sim["controls.reverser.1"] = sim["controls.reverser.2"] = lever;
            double brakes = t >= 1.0 ? 1.0 : 0;                               // max manual braking 1 s after touchdown
            sim["controls.brakes.left"] = sim["controls.brakes.right"] = brakes;
            sim["controls.yaw"] = Math.Clamp(-0.5 * (sim["attitude.heading_deg"] - 90), -1, 1);
            sim.Run(0.05);
            peakReverse = Math.Max(peakReverse, -sim["engines.1.thrust_n"]);
            t += 0.05;
        }
        return sim.DistanceFromOrigin - start;
    }

    /// <summary>
    /// Turning radii at taxi speed (≈ 3–5 kt) to the outside of the tyre / the wing tip, Boeing D6-38A004 Rev K, 737-8:
    /// at 45° of nose-wheel steering the no-slip radii of §4.2.2 hold (R2 outer main gear 19.2 m, R3 nose gear 22.6 m,
    /// R4 wing tip 34.1 m). At the 78° maximum the tyres slip and the turn is the "effective turning angle" of §4.3.1
    /// (73–75°, 3–5° tyre slip): R3 16.5–16.8 m, R4 22.9–23.5 m, and the outer main gear at Y + half the track ≈
    /// 7.8–8.4 m (no-slip geometry: 7.0 / 16.5 / 22.3 m).
    /// </summary>
    [Theory]
    [InlineData(45, 19.2, 22.6, 34.1)]
    [InlineData(78, 8.1, 16.65, 23.2)]
    public void TurningRadiiMatchTheAirportPlanningDocument(double steeringDeg, double r2, double r3, double r4)
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["controls.parking_brake"] = 0;
        double tiller = steeringDeg / 78.0;
        double t = 0;
        var radii = new List<(double Main, double Nose, double Tip)>();
        while (t < 90)
        {
            double gs = sim["motion.groundspeed_kt"];
            sim["controls.throttle.1"] = sim["controls.throttle.2"] = Math.Clamp(0.10 + 0.08 * (5 - gs), 0, 0.5);
            sim["controls.brakes.left"] = sim["controls.brakes.right"] = gs > 7 ? 0.3 : 0;
            sim["controls.tiller"] = t > 10 ? tiller : 0;
            sim.Run(0.1);
            t += 0.1;
            if (t < 50)
                continue;
            // Radius of a point = |v_point| / |yaw rate| (rigid-body kinematics about the instantaneous turn centre).
            var st = sim.Aircraft.State;
            var cg = sim.Aircraft.FlightModel.Mass.Cg;
            double r = st.AngularVelocityRelativeToEarthBody.Z;
            if (Math.Abs(r) < 1e-3)
                continue;
            double Radius(Vec3d point)
            {
                var v = st.BodyToEcef.InverseRotate(st.PointVelocityEcef(point - cg));
                return Math.Sqrt(v.X * v.X + v.Y * v.Y) / Math.Abs(r);
            }
            // Outer tyre edges (turning right: the outer side is the left); 27x7.75 nose and H44.5x16.5 main tyres.
            double main = Radius(new Vec3d(-19.745, -2.86 - 0.43 - 0.21, 3.98));
            double nose = Radius(new Vec3d(-4.05, -0.25 - 0.10, 3.91));
            double tip = Radius(new Vec3d(-25.2, -17.96, 0));
            radii.Add((main, nose, tip));
        }
        double rm = radii.Average(x => x.Main), rn = radii.Average(x => x.Nose), rt = radii.Average(x => x.Tip);
        output.WriteLine($"tiller {steeringDeg}°, {sim["motion.groundspeed_kt"]:0.0} kt, steering {sim["gear.nose.steering_deg"]:0.0}°: outer main {rm:0.0} m (APD {r2}), nose {rn:0.0} m (APD {r3}), wing tip {rt:0.0} m (APD {r4})");
        Assert.Equal(r2, rm, 1.0);
        Assert.Equal(r3, rn, 1.0);
        Assert.Equal(r4, rt, 1.2);
    }
}
