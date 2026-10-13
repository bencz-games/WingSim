using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.Structures;
using WingSim.Sdk.Variables;

namespace WingSim.Tests;

/// <summary>
/// Finite-element beam and modal integrator against closed-form solutions (Timoshenko &amp; Young,
/// <i>Vibration Problems in Engineering</i>; Blevins, <i>Formulas for Natural Frequency and Mode Shape</i>,
/// table 8-1), then the 737 MAX 8 wing against the targets of docs/research/04 §1.3.
/// </summary>
public sealed class BeamTests
{
    private const double G = 9.80665;
    private const double Dt = 1.0 / 240.0;

    // Uniform cantilever: L = 15 m, EI = 1e8 N·m², GJ = 5e7 N·m², m = 300 kg/m, chord 3 m.
    private const double L = 15, EI = 1e8, GJ = 5e7, Mass = 300, Chord = 3, Gyration = 0.25;

    private static BeamFiniteElementModel Uniform(int elements = 10, params BeamPointMass[] points)
    {
        var arc = new double[elements + 1];
        for (int i = 0; i <= elements; i++)
            arc[i] = L * i / elements;
        var ei = Enumerable.Repeat(EI, elements).ToArray();
        var gj = Enumerable.Repeat(GJ, elements).ToArray();
        var m = Enumerable.Repeat(Mass, elements).ToArray();
        var c = Enumerable.Repeat(Chord, elements).ToArray();
        return new BeamFiniteElementModel(arc, ei, gj, m, c, Gyration, points);
    }

    [Fact]
    public void CantileverStaticDeflectionMatchesAnalytic()
    {
        var beam = Uniform();
        var f = new double[beam.Dofs];
        var u = new double[beam.Dofs];
        const double q = 1000; // N/m
        for (int e = 0; e < beam.Elements; e++)
            beam.AddDistributedLoad(f, e, q, 0);
        beam.SolveStatic(f, u);
        int tip = beam.Elements * 3;
        Assert.Equal(q * Math.Pow(L, 4) / (8 * EI), u[tip], 1e-9);          // w = qL⁴/8EI
        Assert.Equal(q * Math.Pow(L, 3) / (6 * EI), u[tip + 1], 1e-9);      // θ = qL³/6EI
        Assert.Equal(q * L * L / 2, beam.RootMoment(u, f), 1e-6);            // M = qL²/2, bending up positive

        // Tip point load with a chordwise offset: bending PL³/3EI and twist P·d·L/GJ.
        Array.Clear(f);
        const double p = 5000, d = 1.2;
        beam.AddPointLoad(f, L, p, d);
        beam.SolveStatic(f, u);
        Assert.Equal(p * L * L * L / (3 * EI), u[tip], 1e-9);
        Assert.Equal(p * d * L / GJ, u[tip + 2], 1e-12);
        Assert.Equal(p * L, beam.RootMoment(u, f), 1e-6);
    }

    [Fact]
    public void UniformCantileverFrequenciesMatchAnalytic()
    {
        var beam = Uniform();
        // ω_n = (β_n L)²·√(EI / (m L⁴)), β_n L = 1.87510, 4.69409, 7.85476.
        double scale = Math.Sqrt(EI / (Mass * Math.Pow(L, 4))) / (2 * Math.PI);
        double[] betaL = [1.875104, 4.694091, 7.854757];
        double torsion = Math.PI / 2 * Math.Sqrt(GJ / (Mass * Math.Pow(Gyration * Chord, 2) * L * L)) / (2 * Math.PI);

        var bending = new List<double>();
        double firstTorsion = double.NaN;
        for (int k = 0; k < beam.FreeDofs && (bending.Count < 3 || double.IsNaN(firstTorsion)); k++)
        {
            var mode = beam.Mode(k);
            double w = 0, phi = 0;
            for (int i = 0; i < mode.Length; i += 3) { w += Math.Abs(mode[i]); phi += Math.Abs(mode[i + 2]); }
            if (w > phi) bending.Add(beam.Frequency(k));
            else if (double.IsNaN(firstTorsion)) firstTorsion = beam.Frequency(k);
        }
        for (int n = 0; n < 3; n++)
        {
            double analytic = betaL[n] * betaL[n] * scale;
            Assert.InRange(bending[n] / analytic - 1, 0, n < 2 ? 0.01 : 0.02); // FE converges from above
        }
        Assert.InRange(firstTorsion / torsion - 1, 0, 0.01);

        // Mass normalisation φᵀMφ = 1.
        var full = new double[beam.Dofs];
        var mphi = new double[beam.Dofs];
        beam.Mode(0).CopyTo(full.AsSpan(3));
        beam.MultiplyMass(full, mphi);
        double norm = 0;
        for (int i = 0; i < full.Length; i++)
            norm += full[i] * mphi[i];
        Assert.Equal(1.0, norm, 1e-9);
    }

    [Fact]
    public void OffsetPointMassCouplesBendingAndTorsion()
    {
        // An engine-like mass ahead of the axis lowers the torsion frequency and gives the first modes twist.
        var bare = Uniform();
        var engine = Uniform(10, new BeamPointMass(4000, 4.5, 2.6, 1.2, 2000));
        double bareTwist = Math.Abs(bare.Mode(0)[^1]);
        double coupledTwist = 0;
        for (int i = 2; i < engine.FreeDofs; i += 3)
            coupledTwist = Math.Max(coupledTwist, Math.Abs(engine.Mode(1)[i]));
        Assert.True(bareTwist < 1e-9);
        Assert.True(coupledTwist > 1e-3);
        Assert.True(engine.Frequency(0) < bare.Frequency(0));
    }

    [Fact]
    public void ZeroOrderHoldIsExactAndConservesEnergyWithoutDamping()
    {
        var o = new ModalOscillator();
        double omega = 2 * Math.PI * 2.6;
        o.Configure(omega, 0, Dt);
        o.Displacement = 1;
        double e0 = o.Energy;
        for (int i = 0; i < 1_000_000; i++)
            o.Step(0);
        Assert.Equal(1.0, o.Energy / e0, 1e-9);

        // Step response with damping matches q(t) = Q/ω²·(1 − e^{−ζωt}(cos ω_d t + ζω/ω_d sin ω_d t)).
        const double zeta = 0.03, force = 7.0;
        o.Configure(omega, zeta, Dt);
        o.Displacement = 0;
        o.Velocity = 0;
        const int steps = 1000;
        for (int i = 0; i < steps; i++)
            o.Step(force);
        double t = steps * Dt, wd = omega * Math.Sqrt(1 - zeta * zeta), s = zeta * omega;
        double exact = force / (omega * omega) * (1 - Math.Exp(-s * t) * (Math.Cos(wd * t) + s / wd * Math.Sin(wd * t)));
        Assert.Equal(exact, o.Displacement, 1e-12);

        // Unconditionally stable: a 200 Hz mode at 240 Hz (ω·dt ≈ 5) still decays.
        o.Configure(2 * Math.PI * 200, 0.02, Dt);
        o.Displacement = 1;
        o.Velocity = 0;
        for (int i = 0; i < 10_000; i++)
            o.Step(0);
        Assert.True(Math.Abs(o.Displacement) < 1e-6);
    }

    [Fact]
    public void DampedEnergyDecayMatchesLogarithmicDecrement()
    {
        var o = new ModalOscillator();
        const double zeta = 0.05;
        double omega = 2 * Math.PI * 2.5;
        o.Configure(omega, zeta, Dt);
        o.Displacement = 1;

        // Successive positive peaks: ln(x_n / x_{n+1}) = 2πζ/√(1 − ζ²).
        var peaks = new List<double>();
        double prev2 = double.NaN, prev = o.Displacement;
        double prevEnergy = o.Energy;
        for (int i = 0; i < 240 * 4; i++)
        {
            o.Step(0);
            Assert.True(o.Energy <= prevEnergy * (1 + 1e-12)); // energy never grows
            prevEnergy = o.Energy;
            if (prev2 < prev && prev > o.Displacement && prev > 0)
                peaks.Add(prev);
            prev2 = prev;
            prev = o.Displacement;
        }
        double expected = 2 * Math.PI * zeta / Math.Sqrt(1 - zeta * zeta);
        for (int i = 0; i + 1 < peaks.Count; i++)
            Assert.Equal(expected, Math.Log(peaks[i] / peaks[i + 1]), 0.01 * expected); // ±1 % (sampled peaks)
    }

    // ------------------------------------------------------------------------------------------
    // 737 MAX 8 wing
    // ------------------------------------------------------------------------------------------

    internal static (StructureBeamComponent Beam, VariableBus Bus) Create737(double wingFuel)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "data", "aircraft", "b737-max8", "flight_model.json");
        var beam = FlightDynamicsModel.Load(path).Component<StructureBeamComponent>("wing");
        beam.DetachLoadSource(); // these tests drive the per-side lift variables directly
        var bus = new VariableBus();
        bus.Register("fuel.left.kg", "kg", wingFuel);
        bus.Register("fuel.right.kg", "kg", wingFuel);
        bus.Register("motion.load_factor", "g", 1.0);
        beam.Bind(bus);
        bus.Freeze();
        return (beam, bus);
    }

    private static BeamEnvironment Flight(double mass = 70000, double density = 0.38, double tas = 230) =>
        new(Dt, density, tas, mass, new Vec3d(-18.5, 0, 0.6), Vec3d.Zero);

    [Fact]
    public void B737FirstBendingModeDropsWithFuel()
    {
        double previous = double.MaxValue;
        foreach (double fuel in new[] { 0.0, 1935, 3870 })
        {
            var (beam, _) = Create737(fuel);
            double f1 = beam.Right.Model.Frequency(0);
            Assert.InRange(f1, 2.2, 3.0);   // docs/research/04 §1.3: 2.85 / 2.59 / 2.38 Hz [est]
            Assert.True(f1 < previous);
            previous = f1;
            Assert.True(beam.Right.Model.Frequency(beam.Right.ModeCount - 1) < 40); // retained modes well below 240 Hz
            Assert.Equal(f1, beam.Left.Model.Frequency(0), 12);
        }
    }

    [Fact]
    public void B737TipDeflectionAtOneAndLimitLoadFactor()
    {
        var (beam, _) = Create737(3870);
        var side = beam.Right;
        double sideLift = 82191 * G / 2; // MTOW, wing tanks full
        var oneG = side.SolveStatic(1, sideLift, 3870);
        var limit = side.SolveStatic(2.5, 2.5 * sideLift, 3870);
        Assert.InRange(oneG.TipDeflection, 0.6, 0.9);           // relative to the jig shape
        Assert.InRange(limit.TipDeflection, 1.5, 2.2);
        Assert.InRange(oneG.RootMoment, 1.2e6, 2.0e6);          // ≈1.6 MN·m (docs/research/04 §1.2)

        // Relative to the ground (3D model) shape the 1 g flight deflection is still in the band.
        var droopFull = side.SolveStatic(1, 0, 3870);
        var droopEmpty = side.SolveStatic(1, 0, 0);
        Assert.InRange(oneG.TipDeflection - droopFull.TipDeflection, 0.6, 0.95);
        Assert.InRange(-droopEmpty.TipDeflection, 0.03, 0.15);
        Assert.InRange(-droopFull.TipDeflection, 0.03, 0.15);
        Assert.True(droopFull.TipDeflection < droopEmpty.TipDeflection); // fuel sags the wing on the ground
    }

    [Fact]
    public void B737OverstressEnvelopeAndFlag()
    {
        var (beam, bus) = Create737(0);
        Assert.True(beam.PositiveLimitMoment > 3e6 && beam.PositiveLimitMoment < 6e6);
        Assert.True(beam.NegativeLimitMoment < 0);

        // MZFW with empty wing tanks (least inertia relief): 2.4 g is inside, 2.9 g outside the envelope.
        const double mzfw = 65952;
        Settle(beam, bus, mzfw, 2.4);
        Assert.Equal(0, bus["damage.overstress"]);
        Assert.InRange(bus["structure.wing.R.root_moment_ratio"], 0.7, 1.0);
        Settle(beam, bus, mzfw, 2.9);
        Assert.Equal(1, bus["damage.overstress"]);
        Assert.Equal(0, bus["damage.wing.ultimate"]);
    }

    private static void Settle(StructureBeamComponent beam, VariableBus bus, double mass, double nz)
    {
        bus["motion.load_factor"] = nz;
        bus["aero.wing.L.lift_n"] = nz * mass * G / 2;
        bus["aero.wing.R.lift_n"] = nz * mass * G / 2;
        for (int i = 0; i < 240 * 10; i++)
            beam.Advance(Flight(mass));
    }

    [Fact]
    public void B737DynamicResponseSettlesOnStaticSolution()
    {
        var (beam, bus) = Create737(3870);
        const double mass = 82191;
        bus["motion.load_factor"] = 0;
        Settle(beam, bus, mass, 0);  // start unloaded (jig), then a 1 g step: overshoot, then settle
        bus["motion.load_factor"] = 1;
        bus["aero.wing.L.lift_n"] = mass * G / 2;
        bus["aero.wing.R.lift_n"] = mass * G / 2;
        double peak = 0;
        for (int i = 0; i < 240 * 15; i++)
        {
            beam.Advance(Flight(mass));
            peak = Math.Max(peak, beam.Right.TipDeflection);
        }
        var target = beam.Right.SolveStatic(1, mass * G / 2, 3870);
        Assert.Equal(target.TipDeflection, beam.Right.TipDeflection, 3e-3);
        Assert.Equal(target.TipDeflection, bus["structure.wing.L.tip_deflection_m"], 3e-3);
        Assert.True(peak > target.TipDeflection * 1.2); // lightly damped step response overshoots
        Assert.Equal(target.RootMoment, bus["structure.wing.R.root_moment_nm"], 0.01 * target.RootMoment);

        // Bones: the bend chain sums to the tip slope relative to the ground shape.
        double slope = 0;
        for (int i = 1; i <= 11; i++)
            slope += bus[$"structure.wing.R.bend.{i:00}"];
        Assert.Equal(target.TipSlope - beam.Right.ReferenceTipSlope, slope, 0.05 * target.TipSlope); // 6 retained modes vs the exact static slope
    }

    [Fact]
    public void B737FreeVibrationEnergyDecays()
    {
        var (beam, bus) = Create737(1935);
        bus["motion.load_factor"] = 0;
        beam.Advance(Flight(density: 0, tas: 0)); // initialise at rest (no loads, no air)
        bus["structure.wing.excitation"] = 0.5;  // 0.5 m/s at the tip
        beam.Advance(Flight(density: 0, tas: 0));
        double e0 = beam.Right.ModalEnergy;
        double f1 = beam.Right.Model.Frequency(0);
        for (int i = 0; i < 240 * 5; i++)
            beam.Advance(Flight(density: 0, tas: 0));
        double structural = beam.Right.ModalEnergy / e0;
        Assert.Equal(Math.Exp(-2 * 0.02 * 2 * Math.PI * f1 * 5), structural, 0.1 * structural); // E ∝ e^{−2ζωt}

        // In flight the plunge damping adds several % of critical (docs/research/04 §1.4: 4–8 %).
        // Energy of the deviation from the (pitching-moment loaded) equilibrium.
        var (flying, flyingBus) = Create737(1935);
        flyingBus["motion.load_factor"] = 0;
        flying.Advance(Flight(density: 0.38, tas: 230));
        var equilibrium = new double[flying.Right.ModeCount];
        for (int k = 0; k < equilibrium.Length; k++)
            equilibrium[k] = flying.Right.Modes[k].Displacement;
        double Deviation()
        {
            double e = 0;
            for (int k = 0; k < equilibrium.Length; k++)
            {
                var m = flying.Right.Modes[k];
                double dq = m.Displacement - equilibrium[k];
                e += 0.5 * (m.Velocity * m.Velocity + m.Omega * m.Omega * dq * dq);
            }
            return e;
        }
        flyingBus["structure.wing.excitation"] = 0.5;
        flying.Advance(Flight(density: 0.38, tas: 230));
        double e1 = Deviation();
        for (int i = 0; i < 240 * 5; i++)
            flying.Advance(Flight(density: 0.38, tas: 230));
        double inFlight = Deviation() / e1;
        double zetaTotal = -Math.Log(inFlight) / (2 * 2 * Math.PI * f1 * 5);
        Assert.InRange(zetaTotal, 0.05, 0.12);
    }

    [Fact]
    public void B737ModesRebuildWhenFuelChanges()
    {
        var (beam, bus) = Create737(3870);
        bus["aero.wing.L.lift_n"] = 70000 * G / 2;
        bus["aero.wing.R.lift_n"] = 70000 * G / 2;
        for (int i = 0; i < 240; i++)
            beam.Advance(Flight());
        double f1 = beam.Right.Model.Frequency(0);
        int rebuilds = beam.Right.Rebuilds;
        double tip = beam.Right.TipDeflection;

        bus["fuel.right.kg"] = 3870 - 50; // < 2 % of the side mass: keep the modes
        beam.Advance(Flight());
        Assert.Equal(rebuilds, beam.Right.Rebuilds);

        bus["fuel.right.kg"] = 2000;      // large change: rebuild, continuous state
        beam.Advance(Flight());
        Assert.Equal(rebuilds + 1, beam.Right.Rebuilds);
        Assert.True(beam.Right.Model.Frequency(0) > f1);
        Assert.Equal(tip, beam.Right.TipDeflection, 0.02);
        Assert.Equal(rebuilds, beam.Left.Rebuilds); // the other side keeps its fuel and its modes
    }

    [Fact]
    public void B737StepIsDeterministicAndAllocationFree()
    {
        static void Step(StructureBeamComponent beam, VariableBus bus, BeamEnvironment env, int i)
        {
            double t = i * Dt;
            bus["motion.load_factor"] = 1 + 0.3 * Math.Sin(2 * Math.PI * 1.1 * t);
            bus["aero.wing.L.lift_n"] = 343e3 * (1 + 0.3 * Math.Sin(2 * Math.PI * 1.1 * t));
            bus["aero.wing.R.lift_n"] = 343e3 * (1 + 0.2 * Math.Sin(2 * Math.PI * 0.7 * t));
            bus["fuel.left.kg"] = 3000 - 0.5 * (i % 2000); // crosses the rebuild threshold several times per 2000 steps
            bus["fuel.right.kg"] = 3000 - 0.5 * (i % 2000);
            var omega = new Vec3d(0.2 * Math.Sin(3 * t), 0.05 * Math.Cos(2 * t), 0);
            beam.Advance(env with { AngularVelocityBody = omega });
        }

        static double[] Run()
        {
            var (beam, bus) = Create737(3000);
            var env = new BeamEnvironment(Dt, 1.0, 120, 70000, new Vec3d(-18.5, 0, 0.6), Vec3d.Zero);
            for (int i = 0; i < 2000; i++)
                Step(beam, bus, env, i);
            return bus.Values.ToArray();
        }

        Assert.Equal(Run(), Run()); // bit-identical

        // Allocation: one beam, warmed up, then the same 2000-step loop (fuel rebuilds included) measured in steady
        // state. Tiered JIT / on-stack replacement can allocate on this thread in an early repetition under the full
        // parallel suite; a genuine per-step allocation shows up in every repetition (AllocationAssert.SteadyState).
        var (b2, bus2) = Create737(3000);
        var env2 = new BeamEnvironment(Dt, 1.0, 120, 70000, new Vec3d(-18.5, 0, 0.6), Vec3d.Zero);
        for (int i = 0; i < 2000; i++)
            Step(b2, bus2, env2, i);
        long allocated = AllocationAssert.SteadyState(() =>
        {
            for (int i = 0; i < 2000; i++)
                Step(b2, bus2, env2, i);
        });
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void B737RollAccelerationBendsWingsAntisymmetrically()
    {
        var (beam, bus) = Create737(3870);
        bus["motion.load_factor"] = 0;
        var env = Flight(density: 0, tas: 0);
        beam.Advance(env);
        // Right wing down (positive roll acceleration): the right wing lags behind (bends up relative to
        // the fuselage), the left one bends down.
        for (int i = 1; i <= 24; i++)
            beam.Advance(env with { AngularVelocityBody = new Vec3d(0.5 * i * Dt * 10, 0, 0) });
        Assert.True(beam.Right.TipDeflection > 0.005);
        Assert.True(beam.Left.TipDeflection < -0.005);
    }
}
