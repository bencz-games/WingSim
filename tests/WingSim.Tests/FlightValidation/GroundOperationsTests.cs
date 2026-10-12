using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using Xunit.Abstractions;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// Ground handling against Boeing data: the turning radii of the airport planning document (Boeing D6-38A004 Rev K
/// §4.2.2, 737-8). The landing roll, with and without reverse thrust, is flown end to end in LandingDistanceTests.
/// </summary>
public sealed class GroundOperationsTests(ITestOutputHelper output)
{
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
