using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.Initialization;
using WingSim.Physics.RigidBody;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Energy audit of the integrator (research 14, spec A0 §3). In the rotating ECEF frame the Jacobi integral
/// E_t = ½m|v_e|² + m(U − ½|Ω×r|²) changes only by the work of the applied force (Coriolis does no work), and the
/// rotational energy E_r = ½ωᵀIω only by the work of the moment (ω·(ω×(Iω + h)) = 0). The work is summed with the RK4
/// weights over the four stage evaluations (<see cref="IIntegrationObserver"/>), so the discrete balance closes to the
/// integrator's truncation error: anything larger means a load applied outside the force model, a mass that changed
/// within a step or a stage that mutated state.
/// </summary>
public sealed class EnergyAuditTests(ITestOutputHelper output)
{
    /// <summary>NASA check case 3 (damped tumbling brick): both balances to 1e-9.</summary>
    [Fact]
    public void TumblingBrickEnergyBalanceIsExact()
    {
        var audit = new WorkAudit();
        var run = NasaEomCases.Run(3, 240, audit);
        var s0 = run.States[0];
        var s1 = run.States[^1];
        double mass = NasaEomCases.BrickMass;
        var inertia = NasaEomCases.BrickInertia;

        double er0 = NasaEomCheckCaseTests.RotationalEnergy(s0, inertia);
        double dEr = NasaEomCheckCaseTests.RotationalEnergy(s1, inertia) - er0;
        double rotationalError = Math.Abs(dEr - audit.MomentWork);
        double dEt = TranslationalEnergyChange(s0, s1, mass);
        double kinetic = 0.5 * mass * s1.VelocityEcef.LengthSquared;
        double translationalError = Math.Abs(dEt - audit.ForceWork);
        output.WriteLine($"Rotation: E_r(0) = {er0:E6} J, ΔE_r = {dEr:E9} J, W_M = {audit.MomentWork:E9} J, |ΔE_r − W_M| = {rotationalError:E3} J " +
                         $"({rotationalError / er0:E3} of E_r(0))");
        output.WriteLine($"Translation: kinetic energy gained {kinetic:E6} J, ΔE_t = {dEt:E3} J, W_F = {audit.ForceWork:E3} J " +
                         $"({translationalError / kinetic:E3} of the kinetic energy)");
        // The spec's single bound (1e-9·max(|W|, E_r(0))) cannot hold for the sum: m·U ≈ 1.4e8 J carries ~3e-8 J of
        // rounding, 1e4 × E_r(0). Each balance is held to 1e-9 of its own scale instead.
        Assert.True(rotationalError <= 1e-9 * Math.Max(Math.Abs(audit.MomentWork), er0), $"rotational balance off by {rotationalError:E3} J");
        Assert.True(translationalError <= 1e-9 * kinetic, $"translational balance off by {translationalError:E3} J");
    }

    /// <summary>
    /// 737 MAX 8 trimmed at FL100, 250 KCAS, calm air; both fuel controls to CUTOFF (windmilling engines: drag at
    /// constant mass) and 120 s hands off (the phugoid trades height for speed). Energy lost = work of the air loads.
    /// </summary>
    [Fact]
    public void GlideWithEnginesCutLosesExactlyTheWorkOfTheAirLoads()
    {
        using var sim = new SimHarness();
        var start = SimHarness.Airport with { Height = 10_000 * Units.FeetToMeters };
        var trim = sim.Aircraft.PlaceInAir(start, Math.PI / 2, TrimSpeed.Kcas(250));
        Assert.True(trim.Converged, trim.ToString());
        sim["controls.engine.1.fuel_control"] = 0;
        sim["controls.engine.2.fuel_control"] = 0;
        var (balance, breakdown) = Audit(sim, 120, perStep: null);
        output.WriteLine(balance.ToString());
        output.WriteLine(breakdown);
        output.WriteLine($"After 120 s: {sim["airdata.ias_kt"]:0.0} KCAS, {sim["airdata.altitude_msl_m"]:0} m, N1 {sim["engines.1.n1_pct"]:0.0} %");
        Assert.True(balance.Error <= 1e-6 * Math.Abs(balance.Work), $"|ΔE − W| = {balance.Error:E3} J for W = {balance.Work:E6} J");
    }

    /// <summary>
    /// Ground roll from 100 kt with the engines cut and the brakes at half pedal: the gear forces, computed once per step
    /// and held over the four RK stages (<c>LandingGearComponent</c>), enter the balance like any other load.
    /// </summary>
    [Fact]
    public void GroundRollEnergyBalanceHoldsWithHeldGearForces()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(sim.Origin, Math.PI / 2);
        sim["controls.parking_brake"] = 0;
        sim["controls.engine.1.fuel_control"] = 0;
        sim["controls.engine.2.fuel_control"] = 0;
        var s = sim.Aircraft.State;
        sim.Aircraft.SetState(s with { VelocityEcef = s.BodyToEcef.Rotate(new Vec3d(100 * Units.KnotsToMps, 0, 0)) });
        var (balance, breakdown) = Audit(sim, 12, () => sim["controls.brakes.left"] = sim["controls.brakes.right"] = 0.5);
        output.WriteLine(balance.ToString());
        output.WriteLine(breakdown);
        output.WriteLine($"After 12 s: ground speed {sim["motion.groundspeed_kt"]:0.0} kt, brake {sim["gear.main.L.brake_pressure_psi"]:0} psi");
        Assert.True(sim["motion.groundspeed_kt"] < 90, "the roll must decelerate (the audit would be trivial otherwise)");
        Assert.True(balance.Error <= 1e-6 * Math.Abs(balance.Work), $"|ΔE − W| = {balance.Error:E3} J for W = {balance.Work:E6} J");
    }

    internal sealed record Balance(double DeltaTranslational, double DeltaRotational, double ForceWork, double MomentWork)
    {
        public double Work => ForceWork + MomentWork;
        public double Error => Math.Abs(DeltaTranslational + DeltaRotational - Work);

        public override string ToString() =>
            $"ΔE_t = {DeltaTranslational:E9} J, ΔE_r = {DeltaRotational:E6} J, W_F = {ForceWork:E9} J, W_M = {MomentWork:E6} J; " +
            $"|ΔE − W| = {Error:E3} J = {Error / Math.Abs(Work):E3} of |W|";
    }

    /// <summary>Runs the harness for <paramref name="seconds"/> with the audit attached; mass properties must not change.</summary>
    internal static (Balance Balance, string Breakdown) Audit(SimHarness sim, double seconds, Action? perStep)
    {
        var fm = sim.Aircraft.FlightModel;
        var audit = new WorkAudit(fm);
        var mass0 = fm.Mass.Properties;
        var s0 = sim.Aircraft.State;
        sim.Aircraft.IntegrationObserver = audit;
        sim.Run(seconds, perStep);
        sim.Aircraft.IntegrationObserver = null;
        var s1 = sim.Aircraft.State;
        var mass1 = fm.Mass.Properties;
        Assert.Equal(mass0.Mass, mass1.Mass);
        Assert.Equal(mass0.Inertia, mass1.Inertia);
        Assert.Equal(audit.FirstMass, mass0.Mass);
        var balance = new Balance(
            TranslationalEnergyChange(s0, s1, mass0.Mass),
            NasaEomCheckCaseTests.RotationalEnergy(s1, mass0.Inertia) - NasaEomCheckCaseTests.RotationalEnergy(s0, mass0.Inertia),
            audit.ForceWork, audit.MomentWork);
        return (balance, audit.Breakdown());
    }

    /// <summary>Change of the Jacobi integral ½m|v_e|² + m(U − ½|Ω×r|²) between two states, J (differences taken term by term).</summary>
    internal static double TranslationalEnergyChange(in RigidBodyState s0, in RigidBodyState s1, double mass) =>
        0.5 * mass * (s1.VelocityEcef.LengthSquared - s0.VelocityEcef.LengthSquared)
        + mass * (Wgs84.GravitationalPotential(s1.PositionEcef) - Wgs84.GravitationalPotential(s0.PositionEcef))
        + mass * (Wgs84.CentrifugalPotential(s1.PositionEcef) - Wgs84.CentrifugalPotential(s0.PositionEcef));

    /// <summary>
    /// Sums the work of the stage loads with the RK4 weights: W = Σ b_k·Δt·(F_k·v_k + M_k·ω_k), body axes, v relative to
    /// the Earth and ω inertial. With a flight model it also splits the work per component (diagnostics only: each
    /// component is evaluated again at the stage state, which the side-effect-free stage contract allows).
    /// </summary>
    internal sealed class WorkAudit(FlightDynamicsModel? model = null) : IIntegrationObserver
    {
        private readonly Dictionary<string, (double Force, double Moment)> _perComponent = [];

        public double ForceWork { get; private set; }
        public double MomentWork { get; private set; }
        public double FirstMass { get; } = model?.Mass.Properties.Mass ?? 0;

        public void OnStage(int stage, double weight, in RigidBodyState state, in Wrench loads)
        {
            var v = state.VelocityBody;
            var w = state.AngularVelocityBody;
            ForceWork += weight * Vec3d.Dot(loads.Force, v);
            MomentWork += weight * Vec3d.Dot(loads.Moment, w);
            if (model is null)
                return;
            var step = model.CurrentStep;
            var windEcef = step.NedToEcef.Rotate(step.WindNed);
            var ctx = new LoadContext(state, step, state.BodyToEcef.InverseRotate(state.VelocityEcef - windEcef),
                state.AngularVelocityRelativeToEarthBody - model.AtmosphereCoupling.GustRateBody);
            foreach (var c in model.Components)
            {
                var part = new Wrench();
                c.AddLoads(ctx, ref part, false);
                var sum = _perComponent.GetValueOrDefault(c.Name);
                _perComponent[c.Name] = (sum.Force + weight * Vec3d.Dot(part.Force, v), sum.Moment + weight * Vec3d.Dot(part.Moment, w));
            }
        }

        public string Breakdown()
        {
            if (_perComponent.Count == 0)
                return "";
            var lines = _perComponent.OrderBy(kv => kv.Value.Force + kv.Value.Moment)
                .Where(kv => Math.Abs(kv.Value.Force + kv.Value.Moment) > 1)
                .Select(kv => $"  {kv.Key,-24} W_F {kv.Value.Force / 1e6,10:0.000} MJ  W_M {kv.Value.Moment / 1e6,10:0.000} MJ");
            double total = _perComponent.Values.Sum(p => p.Force + p.Moment);
            return $"Work per component (sum {total / 1e6:0.000} MJ, audit {(ForceWork + MomentWork) / 1e6:0.000} MJ):{System.Environment.NewLine}"
                   + string.Join(System.Environment.NewLine, lines);
        }
    }
}
