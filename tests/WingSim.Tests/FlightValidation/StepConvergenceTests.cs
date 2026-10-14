using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// Step convergence of the whole aircraft (research 14, spec A0 §4; research 13 §22): the same scenario flown at 240,
/// 480 and 960 Hz, with 960 Hz as the reference. Every continuous metric must agree within 1 % at 240 Hz and 0.5 % at
/// 480 Hz, and the observed order p = log₂(|x₂₄₀ − x₄₈₀| / |x₄₈₀ − x₉₆₀|) is reported: p &lt; 0.8 points at a hidden
/// first-order coupling (forces held over the step, a derivative by differences, the one-step latency between the
/// package scripts and the flight model) even when the 1 % criterion holds. The scenarios are open loop (controls
/// frozen or scheduled in time), so the comparison measures the model, not a pilot loop sampled at different rates.
/// </summary>
public sealed class StepConvergenceTests(ITestOutputHelper output)
{
    private static readonly int[] Rates = [240, 480, 960];

    /// <summary>One metric at the three rates.</summary>
    private sealed record Metric(string Name, string Unit, double[] Values, bool Continuous = true)
    {
        public double Reference => Values[2];
        public double Error240 => Math.Abs(Values[0] - Reference) / Math.Abs(Reference);
        public double Error480 => Math.Abs(Values[1] - Reference) / Math.Abs(Reference);

        public double Order
        {
            get
            {
                double a = Math.Abs(Values[0] - Values[1]), b = Math.Abs(Values[1] - Values[2]);
                // Differences at rounding level (an event on the same instant at every rate) have no order.
                double scale = 1e-9 * Math.Abs(Reference);
                return a > scale && b > scale ? Math.Log2(a / b) : double.NaN;
            }
        }
    }

    /// <summary>
    /// Stabilised approach, flaps 30, 140 KCAS, gear down, trimmed on a −1.4° path (≈ 5.8 ft/s), released at a main-wheel
    /// height of 15 ft with the thrust levers at idle and the column frozen at the trim. The idle cut raises the sink to
    /// ≈ 7.6 ft/s at the wheels: a firm touchdown, below the 10 ft/s of CS 25.473.
    /// </summary>
    [Fact]
    public void TouchdownLoadsConvergeWithTheStep()
    {
        var runs = Rates.Select(Touchdown).ToArray();
        var metrics = new[]
        {
            new Metric("peak load, main L", "kN", runs.Select(r => r.PeakLoadL / 1000).ToArray()),
            new Metric("peak load, main R", "kN", runs.Select(r => r.PeakLoadR / 1000).ToArray()),
            new Metric("peak n_z at the CG", "g", runs.Select(r => r.PeakNz).ToArray()),
            new Metric("max strut stroke, main L", "m", runs.Select(r => r.MaxStroke).ToArray()),
            new Metric("first main-gear WOW", "s", runs.Select(r => r.FirstWow).ToArray()),
            new Metric("peak |q| after touchdown", "°/s", runs.Select(r => r.PeakQ).ToArray()),
        };
        Report("Touchdown (flaps 30, 140 KCAS, idle from 15 ft)", metrics, $"sink at touchdown {string.Join(" / ", runs.Select(r => $"{r.SinkFps:0.00}"))} ft/s");
        Check(metrics);
    }

    /// <summary>On the ground at 130 kt, engines at idle, full pedal braking with anti-skid and the ground spoilers up, to 5 kt.</summary>
    [Fact]
    public void MaxBrakingStopConvergesWithTheStep()
    {
        var runs = Rates.Select(MaxBraking).ToArray();
        var metrics = new[]
        {
            new Metric("distance to 5 kt", "m", runs.Select(r => r.Distance).ToArray()),
            new Metric("time to 5 kt", "s", runs.Select(r => r.Time).ToArray()),
            new Metric("peak brake temperature rise", "K", runs.Select(r => r.BrakeTempRise).ToArray()),
            new Metric("anti-skid cycles, main L", "", runs.Select(r => (double)r.AntiSkidCycles).ToArray(), Continuous: false),
        };
        Report("Maximum braking from 130 kt", metrics, "");
        Check(metrics);
    }

    /// <summary>TOGA take-off roll (flaps 5, 0.97 thrust lever) from brake release to VR = 145 KCAS.</summary>
    [Fact]
    public void TakeoffRollConvergesWithTheStep()
    {
        var runs = Rates.Select(TakeoffRoll).ToArray();
        var metrics = new[]
        {
            new Metric("distance to VR", "m", runs.Select(r => r.Distance).ToArray()),
            new Metric("time to VR", "s", runs.Select(r => r.Time).ToArray()),
        };
        Report("Take-off roll to VR", metrics, "");
        Check(metrics);
    }

    private void Report(string title, Metric[] metrics, string note)
    {
        output.WriteLine($"{title}: 240 / 480 / 960 Hz, error against 960 Hz, observed order p {note}");
        foreach (var m in metrics)
        {
            output.WriteLine($"  {m.Name,-28} {m.Values[0],10:G6} {m.Values[1],10:G6} {m.Values[2],10:G6} {m.Unit,-4} " +
                             $"err240 {100 * m.Error240,7:0.000} %  err480 {100 * m.Error480,7:0.000} %  p {m.Order,5:0.00}" +
                             (m.Continuous ? m.Order < 0.8 && m.Error240 > 1e-4 ? "  (p < 0.8: first-order coupling)" : "" : "  (discrete limit cycle: not required to converge)"));
        }
    }

    private static void Check(Metric[] metrics)
    {
        foreach (var m in metrics.Where(m => m.Continuous))
        {
            Assert.True(m.Error240 <= 0.01, $"{m.Name}: 240 Hz differs from 960 Hz by {100 * m.Error240:0.000} %");
            Assert.True(m.Error480 <= 0.005, $"{m.Name}: 480 Hz differs from 960 Hz by {100 * m.Error480:0.000} %");
        }
    }

    private sealed record TouchdownResult(double PeakLoadL, double PeakLoadR, double PeakNz, double MaxStroke, double FirstWow, double PeakQ, double SinkFps);

    private static TouchdownResult Touchdown(int hz)
    {
        using var sim = new SimHarness(hz);
        sim["controls.flaps.lever"] = 7; // flaps 30
        const double gamma = -1.4 * MathUtil.DegToRad;
        double mainBelowCg = 3.98 - sim.Aircraft.FlightModel.Mass.Cg.Z; // main wheels below the CG, gear extended
        var frame = new LocalTangentFrame(SimHarness.Airport);
        var start = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(200, 0, 0))) with { Height = 15 * Units.FeetToMeters + mainBelowCg };
        var trim = sim.Aircraft.PlaceInAir(start, Math.PI / 2, TrimSpeed.Kcas(140), gamma, gearDown: true);
        Assert.True(trim.Converged, trim.ToString());
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;

        double dt = sim.StepSeconds, t = 0, firstWow = double.NaN, peakL = 0, peakR = 0, peakNz = 0, stroke = 0, peakQ = 0, sink = 0;
        int steps = (int)Math.Round(12.0 / dt);
        for (int i = 0; i < steps; i++)
        {
            double vs = sim["airdata.vs_fpm"];
            sim.Aircraft.Step(dt);
            t += dt;
            bool wow = sim["gear.main.L.wow"] > 0.5 || sim["gear.main.R.wow"] > 0.5;
            if (wow && double.IsNaN(firstWow))
            {
                firstWow = t;
                sink = -vs / 60;
            }
            peakL = Math.Max(peakL, sim["gear.main.L.load_n"]);
            peakR = Math.Max(peakR, sim["gear.main.R.load_n"]);
            peakNz = Math.Max(peakNz, sim["motion.load_factor"]);
            stroke = Math.Max(stroke, sim["gear.main.L.strut_m"]);
            if (!double.IsNaN(firstWow))
                peakQ = Math.Max(peakQ, Math.Abs(sim["motion.q_dps"]));
        }
        Assert.False(double.IsNaN(firstWow), "no touchdown");
        return new TouchdownResult(peakL, peakR, peakNz, stroke, firstWow, peakQ, sink);
    }

    private sealed record StopResult(double Distance, double Time, double BrakeTempRise, int AntiSkidCycles);

    private static StopResult MaxBraking(int hz)
    {
        using var sim = new SimHarness(hz);
        sim.Aircraft.PlaceOnGround(sim.Origin, Math.PI / 2);
        sim["controls.parking_brake"] = 0;
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
        sim["controls.speedbrake.lever"] = 1.2; // UP: flight and ground spoilers (FlightControls.LeverUp)
        var s = sim.Aircraft.State;
        sim.Aircraft.SetState(s with { VelocityEcef = s.BodyToEcef.Rotate(new Vec3d(130 * Units.KnotsToMps, 0, 0)) });
        double temp0 = Math.Max(sim["gear.main.L.brake_temp_c"], sim["gear.main.R.brake_temp_c"]);
        var origin = sim.Aircraft.State.PositionEcef;
        double dt = sim.StepSeconds, t = 0, peakTemp = temp0, previousGs = 130, previousDistance = 0;
        int cycles = 0;
        bool antiSkid = false;
        while (t < 90)
        {
            sim["controls.brakes.left"] = sim["controls.brakes.right"] = 1;
            sim.Aircraft.Step(dt);
            t += dt;
            peakTemp = Math.Max(peakTemp, Math.Max(sim["gear.main.L.brake_temp_c"], sim["gear.main.R.brake_temp_c"]));
            bool active = sim["gear.main.L.antiskid_active"] > 0.5;
            if (active && !antiSkid)
                cycles++;
            antiSkid = active;
            double gs = sim["motion.groundspeed_kt"];
            double distance = (sim.Aircraft.State.PositionEcef - origin).Length;
            if (gs <= 5)
            {
                // Interpolate the 5 kt crossing inside the step.
                double f = (previousGs - 5) / (previousGs - gs);
                return new StopResult(previousDistance + f * (distance - previousDistance), t - dt + f * dt, peakTemp - temp0, cycles);
            }
            previousGs = gs;
            previousDistance = distance;
        }
        Assert.Fail("did not stop in 90 s");
        return null!;
    }

    private sealed record RollResult(double Distance, double Time);

    private static RollResult TakeoffRoll(int hz)
    {
        using var sim = new SimHarness(hz);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["controls.flaps.lever"] = 3; // flaps 5
        sim["controls.parking_brake"] = 1;
        sim.Run(20);
        sim["controls.parking_brake"] = 0;
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0.97;
        var origin = sim.Aircraft.State.PositionEcef;
        double dt = sim.StepSeconds, t = 0, previousIas = sim["airdata.ias_kt"], previousDistance = 0;
        while (t < 90)
        {
            sim.Aircraft.Step(dt);
            t += dt;
            double ias = sim["airdata.ias_kt"];
            double distance = (sim.Aircraft.State.PositionEcef - origin).Length;
            if (ias >= 145)
            {
                double f = (145 - previousIas) / (ias - previousIas);
                return new RollResult(previousDistance + f * (distance - previousDistance), t - dt + f * dt);
            }
            previousIas = ias;
            previousDistance = distance;
        }
        Assert.Fail("no VR in 90 s");
        return null!;
    }
}
