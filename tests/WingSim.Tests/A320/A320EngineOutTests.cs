using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Analysis;
using WingSim.FlightDynamics.Initialization;
using WingSim.Physics.RigidBody;
using WingSim.Tests.Performance;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// One engine inoperative: the air minimum control speed (CS 25.149: critical engine out, TOGA on the other, gear up,
/// take-off flaps, ≤ 5° of bank towards the live engine, the rudder and the roll control within their travel) found on the
/// quasi-steady aerodynamics, and the second-segment climb gradient (CS 25.121(b): ≥ 2.4 % gross) flown in the take-off
/// harness at the AC's climb-limited weight.
/// </summary>
public sealed class A320EngineOutTests(ITestOutputHelper output)
{
    /// <summary>
    /// VMCA, CONF 1+F, sea level ISA, light weight (CS 25.149(c): the most unfavourable weight), aft CG: the lowest CAS at
    /// which side force, yawing and rolling moments balance with |rudder| ≤ 25° and the lateral stick within full travel
    /// (ailerons ±25° and roll spoilers 2–5 up to 35° on the down-going wing, as the direct law maps them). Criterion 100–115
    /// KCAS [est: the A320-214's published VMCA (FCOM-derived) is ≈ 106–111 kt]; the package's V2 floor uses 109 kt.
    /// </summary>
    [Fact]
    public void AirMinimumControlSpeed()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 50000, 35);
        A320Harness.SetConf(sim, "1+F");
        double weight = sim["mass.total_kg"] * Units.StandardGravity;
        const double bank = 5 * MathUtil.DegToRad, arm = 5.62;
        double vmca = double.NaN, rudderAt = 0, aileronAt = 0, betaAt = 0;
        for (double kcas = 140; kcas >= 90; kcas -= 1)
        {
            var trim = A320Harness.Trim(sim, 100, TrimSpeed.Kcas(kcas), 3 * Math.PI / 180);
            if (!trim.Converged)
                break;
            // Live engine at TOGA, dead one windmilling, at this speed (the engine stand at the same condition).
            var rig = new PropulsionRig(A320Harness.Id);
            rig.SetCondition(100, trim.TrueAirspeed);
            rig["controls.engine.1.master"] = 0;
            rig["controls.throttle.2"] = 1;
            rig.Run(25);
            double yawMoment = -arm * rig["engines.2.thrust_n"] + arm * rig["engines.1.thrust_n"]; // N·m, nose left (−)
            var probe = new AeroProbe(sim.Aircraft.FlightModel, sim.Aircraft.Instance.Variables, trim.State);
            // Unknowns x = (β rad, rudder deg, lateral stick ×25 "deg"); residuals: CY + W sinφ/(qS), Cn + N_T/(qSb), Cl.
            var x = new Vec3d(0, 0, 0);
            Vec3d Residual(Vec3d u)
            {
                var v = sim.Aircraft.Instance.Variables;
                double r0 = v["surfaces.rudder.deg"], aL = v["surfaces.aileron.L.deg"], aR = v["surfaces.aileron.R.deg"];
                double stick = u.Z / 25;
                double spoiler = Math.Max(0, (Math.Abs(stick) - 0.1) / 0.9) * 35;
                double[] savedL = new double[4], savedR = new double[4];
                for (int k = 0; k < 4; k++)
                {
                    savedL[k] = v[$"surfaces.spoiler.L{k + 2}.deg"];
                    savedR[k] = v[$"surfaces.spoiler.R{k + 2}.deg"];
                    v[$"surfaces.spoiler.L{k + 2}.deg"] = stick < 0 ? spoiler : 0;
                    v[$"surfaces.spoiler.R{k + 2}.deg"] = stick > 0 ? spoiler : 0;
                }
                v["surfaces.rudder.deg"] = u.Y;
                v["surfaces.aileron.L.deg"] = aL + u.Z;
                v["surfaces.aileron.R.deg"] = aR - u.Z;
                var c = probe.Evaluate(dBeta: u.X);
                v["surfaces.rudder.deg"] = r0;
                v["surfaces.aileron.L.deg"] = aL;
                v["surfaces.aileron.R.deg"] = aR;
                for (int k = 0; k < 4; k++)
                {
                    v[$"surfaces.spoiler.L{k + 2}.deg"] = savedL[k];
                    v[$"surfaces.spoiler.R{k + 2}.deg"] = savedR[k];
                }
                double qs = probe.Speed * probe.Speed * 0.5 * sim.Aircraft.FlightModel.CurrentStep.Air.Density * probe.S;
                return new Vec3d(c.Side + weight * Math.Sin(bank) / qs, c.Yaw + yawMoment / (qs * probe.B), c.Roll);
            }
            for (int it = 0; it < 12; it++)
            {
                var r = Residual(x);
                double[] h = [0.002, 0.5, 0.5];
                var cols = new Vec3d[3];
                for (int j = 0; j < 3; j++)
                {
                    var dx = new Vec3d(j == 0 ? h[0] : 0, j == 1 ? h[1] : 0, j == 2 ? h[2] : 0);
                    cols[j] = (Residual(x + dx) - r) / h[j];
                }
                var jac = new Mat3d(cols[0].X, cols[1].X, cols[2].X, cols[0].Y, cols[1].Y, cols[2].Y, cols[0].Z, cols[1].Z, cols[2].Z);
                x -= jac.Inverted() * r;
            }
            if (kcas == 140)
            {
                double Cn(double rudder) => probe.WithSurfaces(("surfaces.rudder.deg", rudder)).Yaw;
                double Cb(double beta) => probe.Evaluate(dBeta: beta * MathUtil.DegToRad).Yaw;
                output.WriteLine($"Cn per rudder: 5° {Cn(5) - Cn(0):0.00000}, 10° {Cn(10) - Cn(0):0.00000}, 25° {Cn(25) - Cn(0):0.00000}; Cnβ {(Cb(1) - Cb(-1)) / 2:0.00000}/deg; " +
                                 $"needed {-yawMoment / (0.5 * sim.Aircraft.FlightModel.CurrentStep.Air.Density * probe.Speed * probe.Speed * probe.S * probe.B):0.00000}");
            }
            output.WriteLine($"{kcas:0} KCAS: β {x.X * MathUtil.RadToDeg:+0.0;-0.0}°, rudder {x.Y:+0.0;-0.0}°, stick {x.Z / 25:+0.00;-0.00}, live thrust {rig["engines.2.thrust_n"] / 1000:0.0} kN, dead {rig["engines.1.thrust_n"] / 1000:0.0} kN");
            if (Math.Abs(x.Y) > 25 || Math.Abs(x.Z) > 25)
                break;
            (vmca, rudderAt, aileronAt, betaAt) = (kcas, x.Y, x.Z, x.X * MathUtil.RadToDeg);
        }
        output.WriteLine($"VMCA {vmca:0} KCAS (rudder {rudderAt:0.0}°, stick {aileronAt / 25:0.00}, β {betaAt:0.0}° at 5° bank)");
        Assert.InRange(vmca, 100, 115);
    }

    /// <summary>
    /// Second-segment climb (CS 25.121(b): 2.4 % gross for a twin), gear up, take-off flaps, V2, one engine at TOGA and
    /// the other windmilling, quasi-steady: the drag in level flight at V2 (the trimmed thrust) against the live engine's
    /// TOGA thrust there. Reference: the AC take-off weight curves (§3-3-1/§3-3-2) flatten where the weight becomes
    /// climb-limited: ≈ 76.7 t (169 000 lb) at 8 000 ft ISA+15, ≈ 85 t at sea level ISA — with the AFM's improved-climb
    /// V2 on a long runway (here 1.27 VS1g, CONF 1+F). Criteria: 8 000 ft ISA+15, 76.7 t, improved climb: 2.4 % − 0.4 / +0.6
    /// (the sideslip, rudder and lateral-trim drag of the engine-out trim, ≈ 0.1–0.3 %, is not included); sea level, MTOW,
    /// minimum V2: ≥ 2.4 % (the AC is far from climb-limited there). The minimum-V2 and CONF 2 rows are printed for the
    /// budget (CONF 2 at altitude is the climb-limited setting the take-off harness avoids).
    /// </summary>
    [Theory]
    [InlineData(0, 0, 78000, "1+F", 1.13, 0.024, 0.08)]
    [InlineData(8000, 15, 76700, "1+F", 1.27, 0.020, 0.030)]
    [InlineData(8000, 15, 76700, "1+F", 1.13, -1, 1)]
    [InlineData(8000, 15, 76700, "2", 1.13, -1, 1)]
    public void SecondSegmentGradient(double altitudeFt, double isaDeviation, double massKg, string conf, double v2Ratio, double min, double max)
    {
        var atmosphere = new WingSim.Environment.Atmosphere.AtmosphereModel { IsaDeviation = isaDeviation };
        using var sim = A320Harness.Create(atmosphere: atmosphere);
        A320Harness.Load(sim, massKg, 28);
        A320Harness.SetConf(sim, conf);
        int setting = conf == "1+F" ? 1 : conf == "2" ? 2 : 3;
        var speeds = A320Takeoff.Speeds(massKg, setting, v2Ratio);
        var trim = A320Harness.Trim(sim, altitudeFt * Units.FeetToMeters + 300, TrimSpeed.Kcas(speeds.V2));
        Assert.True(trim.Converged, trim.ToString());
        double drag = sim["engines.1.thrust_n"] + sim["engines.2.thrust_n"];
        var rig = new PropulsionRig(A320Harness.Id);
        rig.SetCondition(altitudeFt * Units.FeetToMeters + 300, trim.TrueAirspeed);
        rig["controls.throttle.2"] = 1;
        rig["controls.engine.1.master"] = 0;
        rig.Run(25);
        double weight = sim["mass.total_kg"] * Units.StandardGravity;
        double gradient = (rig["engines.2.thrust_n"] + rig["engines.1.thrust_n"] - drag) / weight;
        output.WriteLine($"{altitudeFt:0} ft ISA{isaDeviation:+0;-0} {massKg / 1000:0.0} t CONF {conf} V2 {speeds.V2:0} KCAS: drag {drag / 1000:0.0} kN (L/D {weight / drag:0.0}, α {trim.AlphaRad * 180 / Math.PI:0.0}°), " +
                         $"live TOGA {rig["engines.2.thrust_n"] / 1000:0.0} kN, windmill {rig["engines.1.thrust_n"] / 1000:0.0} kN → gradient {gradient:P2} (before trim drag)");
        Assert.InRange(gradient, min, max);
    }
}
