using System.Text.Json;
using System.Text.Json.Nodes;
using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.Initialization;
using WingSim.FlightDynamics.Structures;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// The A320 flexible wing (research 14 S1 §4): the calibrated beam's modes, its static deflections on the ground and in
/// cruise, the strip coupling, the limit and ultimate loads, the touchdown whip, and the engine variant's effect. Targets
/// are S1's: first symmetric bending 2.0–2.8 Hz at MTOW with the wings full and higher with them empty [est: no A320
/// GVT is public], first torsion ≥ 2.5 × the first bending, cruise tip deflection 0.5–0.9 m over the jig shape and a
/// ground droop of 0.05–0.20 m with fuel only [est, the 737's scaled by span and wing loading].
/// </summary>
public sealed class A320WingFlexTests(ITestOutputHelper output)
{
    private const double G = 9.80665, WingFuel = 6264, Mtow = 78000, Mzfw = 61000;

    private static string FlightModelPath => Path.Combine(AppContext.BaseDirectory, "data", "aircraft", A320Harness.Id, "flight_model.json");

    internal static (StructureBeamComponent Beam, VariableBus Bus) CreateBeam(double wingFuel, Action<JsonObject>? edit = null)
    {
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        var root = JsonNode.Parse(File.ReadAllText(FlightModelPath), documentOptions: options)!.AsObject();
        var beamNode = root["components"]!.AsArray().First(c => (string?)c!["type"] == "structure.beam")!.AsObject();
        edit?.Invoke(beamNode);
        string file = Path.Combine(Path.GetTempPath(), $"a320-beam-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, root.ToJsonString());
        try
        {
            var beam = FlightDynamicsModel.Load(file).Component<StructureBeamComponent>("wing");
            beam.DetachLoadSource();
            var bus = new VariableBus();
            // The wing fuel split between the inner tank and the outer cell as the beam's bays share a limit case's (flight_model.json).
            foreach (string side in (string[])["left", "right"])
            {
                bus.Register($"fuel.{side}_inner.kg", "kg", wingFuel * 0.8896);
                bus.Register($"fuel.{side}_outer.kg", "kg", wingFuel * 0.1104);
            }
            bus.Register("motion.load_factor", "g", 1.0);
            beam.Bind(bus);
            bus.Freeze();
            return (beam, bus);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>Index of the first mode whose twist (× the mean chord) dominates its plunge.</summary>
    private static int FirstTorsionMode(BeamFiniteElementModel model, double chord)
    {
        for (int k = 0; k < model.FreeDofs; k++)
        {
            var mode = model.Mode(k);
            double plunge = 0, twist = 0;
            for (int i = 0; i + 2 < mode.Length; i += BeamFiniteElementModel.DofsPerNode)
            {
                plunge += mode[i] * mode[i];
                twist += mode[i + 2] * chord * mode[i + 2] * chord;
            }
            if (twist > plunge)
                return k;
        }
        return -1;
    }

    [Fact]
    public void FirstBendingFrequencyInRangeAndTorsionAboveIt()
    {
        var (full, _) = CreateBeam(WingFuel);
        var (empty, _) = CreateBeam(0);
        double f1Full = full.Right.Model.Frequency(0), f1Empty = empty.Right.Model.Frequency(0);
        int torsion = FirstTorsionMode(full.Right.Model, 3.5);
        double fTorsion = torsion >= 0 ? full.Right.Model.Frequency(torsion) : double.NaN;
        output.WriteLine($"first bending {f1Full:0.00} Hz wings full, {f1Empty:0.00} Hz empty; first torsion (mode {torsion + 1}) {fTorsion:0.00} Hz " +
                         $"= {fTorsion / f1Full:0.0} × f1; structural mass per side {full.Right.Model.TotalMass:0} kg");
        Assert.InRange(f1Full, 2.0, 2.8);
        Assert.True(f1Empty > f1Full, "fuel lowers the first bending frequency");
        Assert.True(fTorsion >= 2.5 * f1Full, $"torsion {fTorsion:0.00} Hz");
    }

    [Fact]
    public void GroundDroopAndOneGDeflection()
    {
        var (beam, _) = CreateBeam(WingFuel);
        var side = beam.Right;
        double sideLift = Mtow * G / 2;
        var droop = side.SolveStatic(1, 0, WingFuel);
        var droopEmpty = side.SolveStatic(1, 0, 0);
        var oneG = side.SolveStatic(1, sideLift, WingFuel);
        var limit = side.SolveStatic(2.5, 2.5 * sideLift, WingFuel);
        output.WriteLine($"ground droop {droop.TipDeflection:0.000} m full, {droopEmpty.TipDeflection:0.000} m empty; MTOW 1 g {oneG.TipDeflection:0.000} m " +
                         $"(root moment {oneG.RootMoment / 1e6:0.00} MN·m), 2.5 g {limit.TipDeflection:0.000} m");
        Assert.InRange(-droop.TipDeflection, 0.05, 0.20);
        Assert.True(droop.TipDeflection < droopEmpty.TipDeflection, "fuel sags the wing on the ground");
        Assert.InRange(oneG.TipDeflection, 0.45, 0.95);
        Assert.InRange(limit.TipDeflection / oneG.TipDeflection, 2.2, 2.8);
    }

    /// <summary>Cruise at FL350, M0.78, 70 t: tip 0.5–0.9 m over the jig shape; the root moment of the strip loads = their moment plus the inertia relief (±3 %).</summary>
    [Fact]
    public void CruiseOneGDeflectionAndStripCoupling()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 70000, 30);
        var trim = A320Harness.Trim(sim, 10668, TrimSpeed.FromMach(0.78), alphaGuessRad: 0.03, throttleGuess: 0.45);
        Assert.True(trim.Converged, trim.ToString());
        sim.Run(20, () => sim.HoldAltitudeAndSpeed(10668, sim["airdata.ias_kt"]));
        var beam = sim.Aircraft.FlightModel.Component<StructureBeamComponent>("wing");
        var wing = beam.LoadSource!;
        double tip = sim["structure.wing.L.tip_deflection_m"];
        double stripMoment = sim["structure.wing.L.root_moment_nm"];
        var forces = wing.StripNormalForces;
        var span = wing.StripSpanCoordinates;
        double root = 2.0, tipSpan = 14.825;
        double liftMoment = 0;
        for (int i = 0; i < forces.Length; i++)
        {
            if (wing.StripIsLeft[i] && span[i] > root)
                liftMoment += forces[i] * Math.Min(span[i] - root, tipSpan - root) / (tipSpan - root) * beam.Left.Model.TotalArc;
        }
        double relief = sim["motion.load_factor"] * beam.Left.SolveStatic(1, 0, sim["fuel.left_inner.kg"] + sim["fuel.left_outer.kg"]).RootMoment;
        output.WriteLine($"cruise {sim["mass.total_kg"]:0} kg: tip {tip:0.000} m over the jig shape, {sim["structure.wing.L.tip_deflection_ground_m"]:0.000} m over the ground shape; " +
                         $"root moment {stripMoment / 1e6:0.00} MN·m (strips {liftMoment / 1e6:0.00} + relief {relief / 1e6:0.00}), f1 {sim["structure.wing.L.mode1_hz"]:0.00} Hz");
        Assert.InRange(tip, 0.5, 0.9);
        Assert.Equal(liftMoment + relief, stripMoment, 0.03 * Math.Abs(stripMoment));
        Assert.Equal(0, sim["damage.overstress"]);
    }

    /// <summary>Quasi-static pull at MZFW with the wing tanks empty (least relief): 2.5 g carried without overstress, 3.8 g (above the 3.75 g ultimate) flags it.</summary>
    [Fact]
    public void LimitLoadIsCarriedUltimateBreaks()
    {
        var (beam, bus) = CreateBeam(0);
        Settle(beam, bus, Mzfw, 2.5);
        double ratio = bus["structure.wing.R.root_moment_ratio"];
        Assert.Equal(0, bus["damage.overstress"]);
        Settle(beam, bus, Mzfw, 3.8);
        output.WriteLine($"MZFW 2.5 g: root moment {ratio:P0} of the limit; 3.8 g: overstress {bus["damage.overstress"]}");
        Assert.InRange(ratio, 0.85, 1.0);
        Assert.Equal(1, bus["damage.overstress"]);
    }

    private static void Settle(StructureBeamComponent beam, VariableBus bus, double mass, double nz)
    {
        bus["motion.load_factor"] = nz;
        bus["aero.wing.L.lift_n"] = nz * mass * G / 2;
        bus["aero.wing.R.lift_n"] = nz * mass * G / 2;
        for (int i = 0; i < 240 * 10; i++)
            beam.Advance(new BeamEnvironment(1.0 / 240, 0.38, 230, mass, new Vec3d(-16.4, 0, 0.6), Vec3d.Zero));
    }

    /// <summary>
    /// A heavier engine (the A320neo's LEAP-1A: 2 990 kg dry [EASA TCDS E.110] + ≈ 1.6 t of nacelle and pylon [est]) lowers
    /// the first bending mode, and the first torsion more. S1 §4 expected 2–5 % on the bending; the beam says less: the
    /// engine sits at 28 % of the beam, where the first bending shape is ≈ 0.1 of the tip's, so its 700 kg add little
    /// modal mass (S1 corrected). Criterion: both lower, the bending by less than 5 %.
    /// </summary>
    [Fact]
    public void HeavierEngineLowersTheFirstBendingMode()
    {
        var (ceo, _) = CreateBeam(WingFuel);
        var (neo, _) = CreateBeam(WingFuel, b =>
        {
            foreach (var p in b["pointMasses"]!.AsArray())
            {
                if ((string?)p!["name"] == "engine")
                    p["mass"] = 4600;
            }
        });
        double fCeo = ceo.Right.Model.Frequency(0), fNeo = neo.Right.Model.Frequency(0);
        double tCeo = ceo.Right.Model.Frequency(FirstTorsionMode(ceo.Right.Model, 3.5)), tNeo = neo.Right.Model.Frequency(FirstTorsionMode(neo.Right.Model, 3.5));
        output.WriteLine($"first bending: CFM56 {fCeo:0.000} Hz, LEAP-1A {fNeo:0.000} Hz ({100 * (fNeo / fCeo - 1):+0.0;-0.0} %); " +
                         $"first torsion {tCeo:0.00} → {tNeo:0.00} Hz ({100 * (tNeo / tCeo - 1):+0.0;-0.0} %)");
        Assert.InRange(1 - fNeo / fCeo, 0.0005, 0.05);
        Assert.True(tNeo < tCeo, "the heavier engine ahead of the axis lowers the torsion mode");
    }

    /// <summary>
    /// The wing in manoeuvres and turbulence (research 14 FECHA 1.7, the owner's "extremely flexible" wings): at 70 t,
    /// FL100, 250 KIAS. The free first-mode decay after a tip impulse damps at 4–12 % of critical (structural 2 % [S1 §2:
    /// 1–3 %] plus the quasi-steady plunge damping of the airflow); in a pull the tip follows the load factor at
    /// 0.45–0.70 m per g, the 1 g deflection per g within 25 % (no dynamic overshoot beyond the load); in moderate
    /// turbulence (MIL-F-8785C, 10⁻³) the tip moves 0.5–1.2 m per g of the load factor's spread (the gusts excite the
    /// 2.1 Hz bending mode itself) and the wing is never overstressed. Measured 2026-10-16: ζ 7.1 %, 0.56 m/g in the pull
    /// (1 g 0.49 m), tip 0.11 m rms against n_z 0.15 g rms. What the owner saw comes from the load factors, not from the
    /// wing: the temporary direct law's 0.2 back stick pulled 2.2 g at 250 kt (FECHA 1.8).
    /// </summary>
    [Fact]
    public void ManoeuvreTurbulenceAndDampingFollowTheLoadFactor()
    {
        static SimHarness Trimmed()
        {
            var sim = A320Harness.Create();
            A320Harness.Load(sim, 70000, 30);
            var trim = A320Harness.Trim(sim, 3048, TrimSpeed.Kcas(250), alphaGuessRad: 0.04, throttleGuess: 0.45);
            Assert.True(trim.Converged, trim.ToString());
            sim.Run(5, () => sim.HoldAltitudeAndSpeed(3048, 250));
            return sim;
        }

        // Free decay of the first bending mode.
        double tip1g, zeta;
        using (var sim = Trimmed())
        {
            tip1g = sim["structure.wing.L.tip_deflection_m"];
            // The tip velocity (free of the slow drift of the 1 g deflection): its successive positive peaks.
            var beam = sim.Aircraft.FlightModel.Component<StructureBeamComponent>("wing");
            var velocity = new List<double>();
            sim["structure.wing.excitation"] = 0.5;
            sim.Run(4, () =>
            {
                sim.HoldAltitudeAndSpeed(3048, 250);
                velocity.Add(beam.Left.TipVelocity);
            });
            var peaks = new List<double>();
            for (int i = 1; i + 1 < velocity.Count && peaks.Count < 3; i++)
            {
                if (velocity[i] > 0 && velocity[i] > velocity[i - 1] && velocity[i] >= velocity[i + 1])
                    peaks.Add(velocity[i]);
            }
            Assert.Equal(3, peaks.Count);
            double delta = Math.Log(peaks[0] / peaks[2]) / 2;
            zeta = delta / Math.Sqrt(4 * Math.PI * Math.PI + delta * delta);
        }

        // A pull: 0.2 back stick for 2.5 s.
        double nzMax = 0, tipMax = 0;
        using (var sim = Trimmed())
        {
            double stick = sim["controls.pitch"];
            int step = 0;
            sim.Run(5, () =>
            {
                sim["controls.pitch"] = step++ < 600 ? stick + 0.2 : stick;
                nzMax = Math.Max(nzMax, sim["motion.load_factor"]);
                tipMax = Math.Max(tipMax, sim["structure.wing.L.tip_deflection_m"]);
            });
            Assert.Equal(0, sim["damage.overstress"]);
        }

        // Moderate turbulence for a minute.
        double tipRms, nzRms, tipTop;
        using (var sim = Trimmed())
        {
            sim.Aircraft.FlightModel.Weather.Turbulence = WingSim.Environment.Weather.Turbulence.TurbulenceSettings.Moderate;
            var tip = new List<double>();
            var nz = new List<double>();
            sim.Run(60, () =>
            {
                sim.HoldAltitudeAndSpeed(3048, 250);
                tip.Add(sim["structure.wing.L.tip_deflection_m"]);
                nz.Add(sim["motion.load_factor"]);
            });
            double tm = tip.Average(), nm = nz.Average();
            tipRms = Math.Sqrt(tip.Average(x => (x - tm) * (x - tm)));
            nzRms = Math.Sqrt(nz.Average(x => (x - nm) * (x - nm)));
            tipTop = tip.Max();
            Assert.Equal(0, sim["damage.overstress"]);
        }

        output.WriteLine($"FL100 250 KIAS 70 t: 1 g tip {tip1g:0.000} m over the jig; free decay ζ {zeta:0.000}; pull to {nzMax:0.00} g: tip {tipMax:0.000} m " +
                         $"({tipMax / nzMax:0.000} m/g); moderate turbulence: tip {tipRms:0.000} m rms (max {tipTop:0.00} m), n_z {nzRms:0.000} g rms, " +
                         $"{tipRms / nzRms:0.00} m/g");
        Assert.InRange(zeta, 0.04, 0.12);
        Assert.InRange(tipMax / nzMax, 0.45, 0.70);
        Assert.InRange(tipMax / nzMax / tip1g, 0.9, 1.25);
        Assert.InRange(tipRms / nzRms, 0.5, 1.2);
    }

    /// <summary>An 8–10 ft/s touchdown in CONF FULL: the tips whip down 0.1–0.6 m and ring down to < 30 % within 3 s.</summary>
    [Fact]
    public void FirmTouchdownWhipsTheWingTipsDownThenDecays()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 62000, 28);
        A320Harness.SetConf(sim, "FULL");
        const double pitch = 4 * Math.PI / 180, speed = 68, sink = 8 * 0.3048;
        var position = SimHarness.Airport with { Height = 3.9 + 0.2 };
        sim.Aircraft.PlaceInAir(position, Math.PI / 2, speed, pitch, 40);
        sim["controls.gear.lever"] = 1;
        sim["gear.position"] = 1;
        var vBody = new Vec3d(speed * Math.Cos(pitch) - sink * Math.Sin(pitch), 0, speed * Math.Sin(pitch) + sink * Math.Cos(pitch));
        sim.Aircraft.SetState(RigidBodyState.FromGeodetic(position, 0, pitch, Math.PI / 2, vBody));
        var beam = sim.Aircraft.FlightModel.Component<StructureBeamComponent>("wing");
        var tip = new List<double>();
        var tipVelocity = new List<double>();
        int touchdown = -1;
        double sinkAtTouchdown = 0;
        for (int i = 0; i < 240 * 5; i++)
        {
            sim.Run(SimHarness.Dt);
            tip.Add(0.5 * (sim["structure.wing.L.tip_deflection_m"] + sim["structure.wing.R.tip_deflection_m"]));
            tipVelocity.Add(beam.Left.TipVelocity);
            if (touchdown < 0 && sim["gear.main.L.wow"] > 0)
            {
                touchdown = i;
                sinkAtTouchdown = -sim["airdata.vs_fpm"] / 60;
            }
        }
        Assert.True(touchdown > 0 && touchdown < 240, "no touchdown");
        double whip = tip[touchdown - 1] - tip.Skip(touchdown).Take(120).Min();
        double early = tipVelocity.Skip(touchdown).Take(120).Max(Math.Abs);
        double late = tipVelocity.Skip(touchdown + 720).Take(240).Max(Math.Abs);
        output.WriteLine($"touchdown at {sinkAtTouchdown:0.0} ft/s: whip {whip * 100:0} cm, peak tip speed {early:0.00} m/s, 3 s later {late:0.000} m/s");
        Assert.InRange(sinkAtTouchdown, 6, 11);
        Assert.InRange(whip, 0.1, 0.6);
        Assert.True(late < 0.3 * early);
        Assert.Equal(0, sim["damage.overstress"]);
    }
}
