using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Structures;
using WingSim.Physics.RigidBody;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>The flexible wing (structure.beam) flying in the full 737 MAX 8 package.</summary>
public sealed class B737WingFlexTests(ITestOutputHelper output) : IDisposable
{
    private readonly SimHarness _sim = new();

    public void Dispose() => _sim.Dispose();

    private StructureBeamComponent Beam => _sim.Aircraft.FlightModel.Component<StructureBeamComponent>("wing");

    [Fact]
    public void CruiseOneGDeflectionAndStripCoupling()
    {
        // First the Schrenk reference loading (per-side lift), then the package's strip coupling.
        var beam = Beam;
        beam.DetachLoadSource();
        var position = SimHarness.Airport with { Height = 10668 };
        _sim.Aircraft.PlaceInAir(position, Math.PI / 2, 231.3, 2.0 * Math.PI / 180, 85);
        _sim["controls.stab_trim"] = 4.5;
        _sim.Run(40, () => _sim.HoldAltitudeAndSpeed(10668, 264.7));

        // Package mass (~67 t, 3.6 t per wing tank): between the 60 t and MTOW cases of docs/research/04 §1.3.
        double fallbackTip = _sim["structure.wing.L.tip_deflection_m"];
        double fallbackGround = _sim["structure.wing.L.tip_deflection_ground_m"];
        double moment = _sim["structure.wing.L.root_moment_nm"];
        Assert.InRange(fallbackTip, 0.4, 0.8);           // relative to the jig shape
        Assert.InRange(fallbackGround, 0.5, 0.9);        // what the passenger sees relative to the ground shape
        Assert.InRange(moment, 1.0e6, 2.0e6);
        Assert.InRange(_sim["structure.wing.L.root_moment_ratio"], 0.2, 0.5);
        Assert.Equal(0, _sim["damage.overstress"]);
        Assert.Equal(fallbackTip, _sim["structure.wing.R.tip_deflection_m"], 0.01);

        // Strip normal forces (the integration path): the root moment is the moment of the strip loads
        // about the side of body along the elastic axis plus the inertia relief of the beam at this nz.
        beam.ResolveLoadSource(_sim.Aircraft.FlightModel.Components);
        _sim.Run(10, () => _sim.HoldAltitudeAndSpeed(10668, 264.7));
        double stripTip = _sim["structure.wing.L.tip_deflection_m"];
        var wing = beam.LoadSource!;
        var forces = wing.StripNormalForces;
        var span = wing.StripSpanCoordinates;
        double liftMoment = 0;
        for (int i = 0; i < forces.Length; i++)
        {
            if (wing.StripIsLeft[i] && span[i] > 1.95)
                liftMoment += forces[i] * (span[i] - 1.95) / 15.0 * beam.Left.Model.TotalArc;
        }
        double relief = _sim["motion.load_factor"] * beam.Left.SolveStatic(1, 0, _sim["fuel.left.kg"]).RootMoment;
        double stripMoment = _sim["structure.wing.L.root_moment_nm"];
        output.WriteLine($"cruise ~{_sim["mass.total_kg"]:0} kg: tip {fallbackTip:0.000} m (Schrenk) / {stripTip:0.000} m (strips), " +
                         $"vs ground shape {fallbackGround:0.000} m, root moment {moment / 1e6:0.00} / {stripMoment / 1e6:0.00} MN·m, " +
                         $"f1 {_sim["structure.wing.L.mode1_hz"]:0.00} Hz");
        Assert.Equal(liftMoment + relief, stripMoment, 0.03 * stripMoment);
        // The strip loading is more inboard than Schrenk (washout from +0.5° at the root to −2.5° at the tip,
        // only body carry-over lift inside the fuselage per NACA TR-1307): the tip, which weighs outboard
        // load most, bends ~20 % less for a ~10 % smaller root moment; still clearly flexed upward.
        Assert.InRange(stripTip, 0.7 * fallbackTip, 0.95 * fallbackTip);
        Assert.InRange(stripMoment, 0.8 * moment, 1.0 * moment);
        Assert.Equal(0, _sim["structure.wing.fault"]);
    }

    [Fact]
    public void FirmTouchdownWhipsTheWingTipsDownThenDecays()
    {
        // ~8 ft/s firm landing in the landing configuration (flaps 30, slats fully extended) at 150 kt,
        // 4° nose up, main gear 0.2 m above the runway: clean, 150 kt is below the stall speed, and a
        // longer drop would accelerate the sink well past 8 ft/s before the tyres touch.
        const double pitch = 4 * Math.PI / 180, speed = 77, sink = 8 * 0.3048;
        var position = SimHarness.Airport with { Height = 3.45 + 0.2 };
        _sim["controls.flaps.lever"] = 7;
        _sim["surfaces.flap.L.deg"] = _sim["surfaces.flap.R.deg"] = 30;
        _sim["surfaces.slat.L.pct"] = _sim["surfaces.slat.R.pct"] = 100;
        _sim.Aircraft.PlaceInAir(position, Math.PI / 2, speed, pitch, 40);
        _sim["controls.gear.lever"] = 1;
        _sim["gear.position"] = 1;
        var vBody = new Vec3d(speed * Math.Cos(pitch) - sink * Math.Sin(pitch), 0, speed * Math.Sin(pitch) + sink * Math.Cos(pitch));
        _sim.Aircraft.SetState(RigidBodyState.FromGeodetic(position, 0, pitch, Math.PI / 2, vBody));

        var tip = new List<double>();
        var tipVelocity = new List<double>();
        int touchdown = -1;
        double sinkAtTouchdown = 0, peakGearLoad = 0;
        for (int i = 0; i < 240 * 5; i++)
        {
            _sim.Run(SimHarness.Dt);
            tip.Add(0.5 * (_sim["structure.wing.L.tip_deflection_m"] + _sim["structure.wing.R.tip_deflection_m"]));
            tipVelocity.Add(Beam.Left.TipVelocity);
            peakGearLoad = Math.Max(peakGearLoad, _sim["gear.main.L.load_n"]);
            if (touchdown < 0 && _sim["gear.main.L.wow"] > 0)
            {
                touchdown = i;
                sinkAtTouchdown = -_sim["airdata.vs_fpm"] / 60;
            }
        }
        Assert.True(touchdown > 0 && touchdown < 240, "no touchdown");
        Assert.InRange(sinkAtTouchdown, 6, 10.5); // ft/s

        double before = tip[touchdown - 1];
        double lowest = tip.Skip(touchdown).Take(120).Min();
        double whip = before - lowest;
        double early = tipVelocity.Skip(touchdown).Take(120).Max(Math.Abs);
        double late = tipVelocity.Skip(touchdown + 600).Take(240).Max(Math.Abs);
        output.WriteLine($"touchdown at {sinkAtTouchdown:0.0} ft/s: tip {before:0.000} m → min {lowest:0.000} m (whip {whip * 100:0} cm), " +
                         $"peak tip speed {early:0.00} m/s, 2.5 s later {late:0.000} m/s, peak gear load {peakGearLoad / 1000:0} kN");

        // Load-factor spike on the fuel, engine and structure (≈9–11 cm of droop per g, doubled by the
        // dynamic overshoot of a ~0.2 s pulse) plus the lift lost as the nose comes down: the tips whip
        // down by a clearly visible 10–60 cm …
        Assert.InRange(whip, 0.1, 0.6);
        // … and ring at the first bending mode with structural + aerodynamic damping.
        Assert.True(late < 0.3 * early);
        Assert.Equal(0, _sim["damage.overstress"]);
    }
}
