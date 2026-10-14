using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Lateral fuel imbalance acts through the point masses: the heavy wing moves the CG sideways, the lift (on the
/// centre line) then rolls the aircraft towards it about the CG, and the pilot needs a steady wheel (and a little
/// rudder) to fly wings level. Checked on the 737 MAX 8 against an analytic moment balance, at the published limit
/// (453 kg, FCOM Limitations), and for linearity in the imbalance; plus the IMBAL alert.
/// </summary>
public sealed class FuelImbalanceTests(ITestOutputHelper output)
{
    private const double Altitude = 3000, Kcas = 250;

    /// <summary>
    /// Wings-level flight with an imbalance Δ = right − left: the measured wheel matches the analytic balance
    /// (rolling moment m·g·y_cg = g·Δ·y_tank about the CG against the control power of the wheel and the rudder, both
    /// measured with the numerical wind tunnel at the same condition) within 10 %, and grows linearly with Δ.
    /// </summary>
    [Fact]
    public void ImbalanceNeedsTheAnalyticWheelToFlyWingsLevelLinearly()
    {
        double[] imbalances = [-453, 227, 453, 906];
        var wheel = new double[imbalances.Length];
        var predicted = new double[imbalances.Length];
        for (int k = 0; k < imbalances.Length; k++)
        {
            using var sim = new SimHarness();
            double delta = imbalances[k];
            sim["fuel.center.kg"] = 30;
            sim["fuel.left.kg"] = 3000 - delta / 2;
            sim["fuel.right.kg"] = 3000 + delta / 2;
            var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = Altitude }, Math.PI / 2, TrimSpeed.Kcas(Kcas));
            Assert.True(trim.Converged, trim.ToString());

            // Analytic: the rolling moment of the lift about the displaced CG, and the control power at this condition.
            double mass = sim["mass.total_kg"], cgY = sim["mass.cg_y_m"];
            double tankY = sim.Aircraft.FlightModel.Document.Mass.Tanks.Single(t => t.Name == "right").Position[1];
            Assert.Equal(delta * tankY / mass, cgY, 1e-6);
            double rolling = mass * Units.StandardGravity * cgY;    // N·m, right wing down for Δ > 0
            var (lw, nw) = ControlMoment(sim, "controls.roll", 0.1);
            var (lr, nr) = ControlMoment(sim, "controls.yaw", 0.1);
            // [Lw Lr; Nw Nr]·[w; r] = [−rolling; 0] (the imbalance makes no yawing moment: thrust and drag act on the centre line).
            double det = lw * nr - lr * nw;
            predicted[k] = -rolling * nr / det;
            double predictedRudder = rolling * nw / det;

            // Fly 60 s holding altitude, speed, wings level (PI on bank) and zero sideslip (PI on β).
            double rollIntegral = 0, yawIntegral = 0, wheelSum = 0, rudderSum = 0, bankSum = 0;
            int samples = 0, step = 0, steps = (int)(60 / SimHarness.Dt);
            sim.Run(60, () =>
            {
                sim.HoldAltitudeAndSpeed(Altitude, Kcas);
                double bank = sim["attitude.roll_deg"], p = sim["motion.p_dps"], beta = sim["airdata.beta_deg"];
                rollIntegral += -0.02 * bank * SimHarness.Dt;
                yawIntegral += 0.05 * beta * SimHarness.Dt;
                sim["controls.roll"] = Math.Clamp(rollIntegral - 0.05 * bank - 0.08 * p, -1, 1);
                sim["controls.yaw"] = Math.Clamp(yawIntegral + 0.1 * beta, -1, 1);
                if (++step > steps - (int)(15 / SimHarness.Dt))
                {
                    wheelSum += sim["controls.roll"];
                    rudderSum += sim["controls.yaw"];
                    bankSum += Math.Abs(bank);
                    samples++;
                }
            });
            wheel[k] = wheelSum / samples;
            output.WriteLine($"Δ {delta,5:+0;-0} kg: y_cg {cgY * 1000:+0.0;-0.0} mm, moment {rolling / 1000:+0.0;-0.0} kN·m (q̄ {sim["airdata.qbar_pa"]:0} Pa); " +
                             $"wheel {wheel[k]:+0.0000;-0.0000} (analytic {predicted[k]:+0.0000;-0.0000}), pedals {rudderSum / samples:+0.0000;-0.0000} " +
                             $"(analytic {predictedRudder:+0.0000;-0.0000}), mean |bank| {bankSum / samples:0.00}°");
            Assert.True(bankSum / samples < 0.2, "wings level");
            Assert.Equal(predicted[k], wheel[k], 0.10 * Math.Abs(predicted[k]));
            Assert.True(Math.Sign(wheel[k]) == -Math.Sign(delta), "the wheel goes against the heavy wing");
        }
        // Linear: wheel per kg of imbalance is the same at every Δ (±5 %).
        double perKg = wheel[2] / imbalances[2];
        for (int k = 0; k < imbalances.Length; k++)
            Assert.Equal(perKg, wheel[k] / imbalances[k], 0.05 * Math.Abs(perKg));
    }

    /// <summary>
    /// Rolling and yawing moment (N·m) of a cockpit control at <paramref name="input"/>: the package's control law moves
    /// the surfaces (scripts settled, no flight-model time), the numerical wind tunnel measures the difference.
    /// </summary>
    private static (double Roll, double Yaw) ControlMoment(SimHarness sim, string control, double input)
    {
        var probe = sim.Probe();
        double qbarSb = 0.5 * sim.Aircraft.FlightModel.CurrentStep.Air.Density * probe.Speed * probe.Speed * probe.S * probe.B;
        string[] surfaces = sim.Aircraft.Instance.Variables.Variables.Select(v => v.Name)
            .Where(n => n.StartsWith("surfaces.", StringComparison.Ordinal) && (n.Contains("aileron") || n.Contains("spoiler") || n.Contains("rudder"))
                        && n.EndsWith(".deg", StringComparison.Ordinal))
            .ToArray();
        (string, double)[] Settle(double value)
        {
            sim[control] = value;
            for (int i = 0; i < 240 * 3; i++)
                sim.Aircraft.Instance.Simulate(SimHarness.Dt);
            return surfaces.Select(s => (s, sim[s])).ToArray();
        }
        var plus = Settle(input);
        var minus = Settle(-input);
        Settle(0);
        var a = probe.WithSurfaces(plus);
        var b = probe.WithSurfaces(minus);
        return ((a.Roll - b.Roll) / (2 * input) * qbarSb, (a.Yaw - b.Yaw) / (2 * input) * qbarSb);
    }

    /// <summary>IMBAL (FCOM): over 453 kg between the main tanks, held until the imbalance is back under 91 kg.</summary>
    [Fact]
    public void ImbalAlertHasTheFcomHysteresis()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2, settleSeconds: 1);
        sim["fuel.left.kg"] = 3000;
        sim["fuel.right.kg"] = 3400;
        sim.Run(0.1);
        Assert.Equal(0, sim["warnings.fuel_imbal"]);
        Assert.Equal(400, sim["fuel.imbalance.main.kg"], 1.0);
        Assert.Equal(453, sim["fuel.imbalance.main.limit_kg"], 9);
        sim["fuel.right.kg"] = 3460;
        sim.Run(0.1);
        Assert.Equal(1, sim["warnings.fuel_imbal"]);
        Assert.Equal(1, sim["fuel.imbalance.main.exceeded"]);
        sim["fuel.right.kg"] = 3100;                       // 100 kg: still shown
        sim.Run(0.1);
        Assert.Equal(1, sim["warnings.fuel_imbal"]);
        Assert.Equal(0, sim["fuel.imbalance.main.exceeded"]);
        sim["fuel.right.kg"] = 3080;                       // 80 kg: cleared
        sim.Run(0.1);
        Assert.Equal(0, sim["warnings.fuel_imbal"]);

        sim["fuel.left.kg"] = 400;                          // LOW under 453 kg
        sim.Run(0.1);
        Assert.Equal(1, sim["warnings.fuel_low.1"]);
        Assert.Equal(0, sim["warnings.fuel_low.2"]);
    }
}
