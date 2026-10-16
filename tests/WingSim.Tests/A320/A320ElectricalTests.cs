using System.Text.Json;
using WingSim.FlightDynamics.Initialization;
using WingSim.Sdk.Variables;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// One 10-minute A320 flight with every system in its normal state, shared by the tests that check nothing abnormal
/// happens in it (research 14 P1 §5.1): placed at 10 000 ft and 250 KCAS, it climbs to FL250 at 280 KCAS and cruises.
/// Each step records the RAT's position, the AC bus voltages and every abnormal indication of the imported electrical
/// and hydraulic systems; the end of the flight records every latch of the imported systems graph.
/// </summary>
public sealed class A320NormalFlight : IDisposable
{
    public const double Seconds = 600;

    /// <summary>
    /// Abnormal indications of the imported systems (overhead fault lights, the emergency electrical configuration, the
    /// ECAM's electrical and hydraulic warnings): each must stay 0 in normal flight.
    /// </summary>
    public static readonly string[] AbnormalIndications =
    [
        "systems.electrical.some_electric_thingie.emer_elec_config",
        "systems.electrical.some_electric_thingie.emer_gen_operate",
        "systems.electrical.some_electric_thingie.galley_shed",
        "systems.electrical.light.gen_1_fault", "systems.electrical.light.gen_2_fault",
        "systems.electrical.light.idg_1_fault", "systems.electrical.light.idg_2_fault",
        "systems.electrical.light.bat_1_fault", "systems.electrical.light.bat_2_fault",
        "systems.electrical.light.ac_ess_feed_fault", "systems.electrical.light.rat_emer_gen_control_fault",
        "systems.electrical.relay.tr_contactor_1.fault", "systems.electrical.relay.tr_contactor_2.fault",
        "ecam.warnings.logic.gen_1_fault_set", "ecam.warnings.logic.gen_2_fault_set",
        "ecam.warnings.logic.gen_1_inop", "ecam.warnings.logic.gen_2_inop", "ecam.warnings.logic.dc_ess_fault",
        "systems.hydraulic.warnings.blue_lo_pr", "systems.hydraulic.warnings.green_lo_pr", "systems.hydraulic.warnings.yellow_lo_pr",
        "ecam.warnings.hyd.blue_abnorm_lo_pr", "ecam.warnings.hyd.green_abnorm_lo_pr", "ecam.warnings.hyd.yellow_abnorm_lo_pr",
        "ecam.warnings.logic.adr_off",
    ];

    /// <summary>The AC buses (powered at 110 V and above) and the DC buses (25 V and above) of the imported network.</summary>
    public static readonly string[] AcBuses = ["ac_1", "ac_2", "ac_ess", "ac_ess_shed"];

    public static readonly string[] DcBuses = ["dc_1", "dc_2", "dc_ess", "dc_ess_shed", "dc_bat", "dc_hot_1", "dc_hot_2"];

    public A320NormalFlight()
    {
        Sim = A320Harness.Create();
        A320Harness.Load(Sim, 64000, 28);
        A320Harness.SetConf(Sim, "0");
        Trim = A320Harness.Trim(Sim, 3048, TrimSpeed.Kcas(250), alphaGuessRad: 0.04, throttleGuess: 0.6);
        var bus = Sim.Aircraft.Instance.Variables;
        Latches = ImportedLatches(Sim);

        var ratGraph = bus.Resolve("systems.hydraulic.sources.rat.position");
        var ratExport = bus.Resolve("hydraulic.rat.position");
        var ac1 = bus.Resolve("systems.electrical.bus.ac_1");
        var ac2 = bus.Resolve("systems.electrical.bus.ac_2");
        var ac = AcBuses.Select(b => bus.Resolve("systems.electrical.bus." + b)).ToArray();
        var dc = DcBuses.Select(b => bus.Resolve("systems.electrical.bus." + b)).ToArray();
        var abnormal = AbnormalIndications.Select(bus.Resolve).ToArray();
        AbnormalFirst = Enumerable.Repeat(double.NaN, abnormal.Length).ToArray();
        AbnormalLast = new double[abnormal.Length];
        double time = 0;
        MinAc = Enumerable.Repeat(double.MaxValue, ac.Length).ToArray();
        MinDc = Enumerable.Repeat(double.MaxValue, dc.Length).ToArray();
        MinAc12 = double.MaxValue;
        MaxAc12 = double.MinValue;
        Sim.Run(Seconds, () =>
        {
            Sim.HoldAltitudeAndSpeed(7620, 280);
            MaxRatGraph = Math.Max(MaxRatGraph, bus[ratGraph]);
            MaxRatExport = Math.Max(MaxRatExport, bus[ratExport]);
            MinAc12 = Math.Min(MinAc12, Math.Min(bus[ac1], bus[ac2]));
            MaxAc12 = Math.Max(MaxAc12, Math.Max(bus[ac1], bus[ac2]));
            for (int i = 0; i < ac.Length; i++)
                MinAc[i] = Math.Min(MinAc[i], bus[ac[i]]);
            for (int i = 0; i < dc.Length; i++)
                MinDc[i] = Math.Min(MinDc[i], bus[dc[i]]);
            for (int i = 0; i < abnormal.Length; i++)
            {
                if (bus[abnormal[i]] == 0)
                    continue;
                if (double.IsNaN(AbnormalFirst[i]))
                    AbnormalFirst[i] = time;
                AbnormalLast[i] = time;
            }
            time += Sim.StepSeconds;
        });
        FinalAltitudeFt = Sim["airdata.altitude_ft"];
        LatchValues = Latches.Select(l => bus[l.Var]).ToArray();
    }

    public SimHarness Sim { get; }
    public TrimResult Trim { get; }
    public double MaxRatGraph { get; private set; }
    public double MaxRatExport { get; private set; }
    public double MinAc12 { get; private set; }
    public double MaxAc12 { get; private set; }
    public double[] MinAc { get; }
    public double[] MinDc { get; }
    /// <summary>First and last time (s after placement) each abnormal indication was set; NaN: never.</summary>
    public double[] AbnormalFirst { get; }

    public double[] AbnormalLast { get; }
    public double FinalAltitudeFt { get; }
    public IReadOnlyList<(string File, string Var)> Latches { get; }
    public double[] LatchValues { get; }

    /// <summary>
    /// The latches of the package's imported systems graph: JSBSim switches whose default is their own output (they hold
    /// until a test changes them) and FlightGear flip-flops.
    /// </summary>
    public static List<(string File, string Var)> ImportedLatches(SimHarness sim)
    {
        var latches = new List<(string, string)>();
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        foreach (string file in sim.Aircraft.Package.Manifest.Systems!.Files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(sim.Aircraft.Package.Directory, file)), options);
            foreach (var channel in doc.RootElement.GetProperty("channels").EnumerateArray())
            {
                foreach (var block in channel.GetProperty("blocks").EnumerateArray())
                {
                    string op = block.GetProperty("op").GetString()!;
                    string[] outs = block.TryGetProperty("out", out var o) ? o.EnumerateArray().Select(x => x.GetString()!).ToArray() : [];
                    if (outs.Length == 0)
                        continue;
                    bool selfHeld = op == "switch" && block.TryGetProperty("default", out var d) && d.ValueKind == JsonValueKind.String
                                    && outs.Contains(d.GetString());
                    if (selfHeld || op == "fg_flipflop")
                        latches.Add((file, outs[^1]));
                }
            }
        }
        return latches;
    }

    public void Dispose() => Sim.Dispose();
}

/// <summary>
/// The A320's electrical power in flight (research 14 P1 §5.1, the owner's report: the RAT out in normal flight). The
/// imported network (systems/a320-electrical.json) runs on the inputs the package's ATA 24/29/34 scripts and the
/// FlightGear-core script produce; FCOM DSC-24-20 is the reference for the generators, the RAT and the emergency
/// generator.
/// </summary>
public sealed class A320ElectricalTests(A320NormalFlight flight, ITestOutputHelper output) : IClassFixture<A320NormalFlight>
{
    /// <summary>
    /// Latches of the imported graph that are set in normal flight, with the value they must have and why it is normal.
    /// Any other latch must be clear: a latch set in a normal flight is an abnormal state (the RAT, the emergency
    /// electrical configuration, a "power supply was off" memory) fed by an input nobody produces.
    /// </summary>
    /// <summary>
    /// The imported graph starts every placement from JSBSim's initial conditions, its circuits unpressurised: the
    /// hydraulic pressures rise at FlightGear's 500 psi/s, so BLUE LO PR shows for ≈ 3.5 s after an air start (backlog
    /// 08 §12, a running-start initial condition for the A3 chapters). Indications that clear within this window are
    /// reported, not failed.
    /// </summary>
    private const double PlacementSettleSeconds = 5;

    private static readonly Dictionary<string, (double Value, string Why)> NormalLatches = new(StringComparer.Ordinal)
    {
        ["controls.electrical.switches.bat_1_latch"] = (1, "memory of BAT 1 having been switched on (BAT AUTO)"),
        ["controls.electrical.switches.bat_2_latch"] = (1, "memory of BAT 2 having been switched on (BAT AUTO)"),
        ["systems.pneumatics.psi.engine_left_src"] = (2, "bleed source of the left duct: engine 1 (2), the normal source in flight"),
        ["systems.pneumatics.psi.engine_right_src"] = (2, "bleed source of the right duct: engine 2 (2)"),
        ["systems.air_conditioning.landing_switch"] = (1, "airborne memory of the air conditioning (set at lift-off, reset after landing)"),
        ["systems.fbw.pitch.out_of_trim"] = (1, "research 14 A3: the imported FBW's pitch PID runs open loop (its law inputs, fbw.nas, are " +
                                               "pending) while the temporary direct law flies the aircraft; an internal state, not an indication"),
    };

    /// <summary>
    /// Ten minutes of climb and cruise with every system normal: the RAT stays stowed (the imported rule and the exported
    /// position the exterior model reads), AC BUS 1 and 2 stay at 115 V from the generators, and every AC and DC bus stays
    /// powered.
    /// </summary>
    [Fact]
    public void RatStowedInNormalFlight()
    {
        output.WriteLine($"{flight.Trim}; after {A320NormalFlight.Seconds:0} s at {flight.FinalAltitudeFt:0} ft: RAT max {flight.MaxRatGraph} " +
                         $"(export {flight.MaxRatExport}), AC 1/2 {flight.MinAc12:0.0}..{flight.MaxAc12:0.0} V");
        Assert.True(flight.Trim.Converged, flight.Trim.ToString());
        Assert.True(flight.FinalAltitudeFt > 24000, $"the flight climbed only to {flight.FinalAltitudeFt:0} ft");
        Assert.Equal(0, flight.MaxRatGraph);
        Assert.Equal(0, flight.MaxRatExport);
        Assert.InRange(flight.MinAc12, 112, 118);
        Assert.InRange(flight.MaxAc12, 112, 118);
        for (int i = 0; i < A320NormalFlight.AcBuses.Length; i++)
            Assert.True(flight.MinAc[i] >= 110, $"{A320NormalFlight.AcBuses[i]} dropped to {flight.MinAc[i]:0.0} V");
        for (int i = 0; i < A320NormalFlight.DcBuses.Length; i++)
            Assert.True(flight.MinDc[i] >= 25, $"{A320NormalFlight.DcBuses[i]} dropped to {flight.MinDc[i]:0.0} V");
    }

    /// <summary>
    /// The class of the owner's bug: after ten minutes of normal flight with all systems normal, no latch of the imported
    /// systems graph holds an abnormal state (only the normal latches above, at their normal value), and no electrical or
    /// hydraulic abnormal indication was set after the placement settled. An input that nothing produces (FlightGear's Nasal, its core) and that
    /// leaves a system dead shows up here as a latch or a fault light.
    /// </summary>
    [Fact]
    public void NoAbnormalLatchInNormalFlight()
    {
        output.WriteLine($"{flight.Latches.Count} latches in the imported graph");
        var wrong = new List<string>();
        for (int i = 0; i < flight.Latches.Count; i++)
        {
            var (file, name) = flight.Latches[i];
            double value = flight.LatchValues[i];
            if (NormalLatches.TryGetValue(name, out var normal))
            {
                if (value != normal.Value)
                    wrong.Add($"{file} {name} = {value} (normal {normal.Value}: {normal.Why})");
            }
            else if (value != 0)
            {
                wrong.Add($"{file} {name} = {value}");
            }
        }
        for (int i = 0; i < A320NormalFlight.AbnormalIndications.Length; i++)
        {
            if (double.IsNaN(flight.AbnormalFirst[i]))
                continue;
            string when = $"{A320NormalFlight.AbnormalIndications[i]} set from {flight.AbnormalFirst[i]:0.00} to {flight.AbnormalLast[i]:0.00} s";
            output.WriteLine(when);
            if (flight.AbnormalLast[i] >= PlacementSettleSeconds)
                wrong.Add(when);
        }
        Assert.True(wrong.Count == 0, "Abnormal states in a normal flight:\n" + string.Join("\n", wrong));
        var stale = NormalLatches.Keys.Where(k => !flight.Latches.Any(l => l.Var == k)).ToList();
        Assert.True(stale.Count == 0, "Normal-latch entries that are no latch of the graph any more: " + string.Join(", ", stale));
    }

    /// <summary>
    /// Both generators switched off above 100 kt [FCOM DSC-24-20, "Emergency generation"]: AC BUS 1 and 2 are lost, the RAT
    /// extends at once (the imported rule: both AC buses below 1 V, ADR 1 CAS above 100 kt for 1 s, DC HOT BUS 1
    /// powered), fully out in 2.5 s; the emergency generator, driven by the blue circuit the RAT pressurises, couples and
    /// supplies the AC ESS bus about 8 s after the loss, as the FCOM states ("about 8 s", the batteries supplying the
    /// essential buses meanwhile). The RAT stays out when the generators come back: it is stowed on the ground only.
    /// </summary>
    [Fact]
    public void RatDeploysOnDualAcLoss()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 64000, 28);
        foreach (var (name, value) in sim.Aircraft.Package.Manifest.StartStates["cruise"])
            sim[name] = value;   // the game's cruise start state over the ground one
        var trim = A320Harness.Trim(sim, 3048, TrimSpeed.Kcas(250), alphaGuessRad: 0.04, throttleGuess: 0.6);
        Assert.True(trim.Converged, trim.ToString());
        var bus = sim.Aircraft.Instance.Variables;
        sim.Run(5, () => sim.HoldAltitudeAndSpeed(3048, 250));
        Assert.True(sim["systems.electrical.bus.ac_1"] > 110 && sim["systems.electrical.bus.ac_2"] > 110, "AC 1/2 powered before the test");
        Assert.Equal(0, sim["hydraulic.rat.position"]);

        VarHandle H(string n) => bus.Resolve(n);
        var ac1 = H("systems.electrical.bus.ac_1");
        var ac2 = H("systems.electrical.bus.ac_2");
        var acEss = H("systems.electrical.bus.ac_ess");
        var deploy = H("systems.electrical.some_electric_thingie.rat_deploy");
        var ratGraph = H("systems.hydraulic.sources.rat.position");
        var rat = H("hydraulic.rat.position");
        var emerGlc = H("systems.electrical.relay.emer_glc.output");
        var bluePsi = H("systems.hydraulic.blue_psi");

        sim["controls.electrical.switches.gen_1"] = 0;
        sim["controls.electrical.switches.gen_2"] = 0;
        double t = 0, acLost = double.NaN, deployed = double.NaN, extended = double.NaN, emerOnLine = double.NaN, essGap = 0;
        double maxExportError = 0;
        while (t < 15)
        {
            sim.Run(sim.StepSeconds, () => sim.HoldAltitudeAndSpeed(3048, 250));
            t += sim.StepSeconds;
            if (double.IsNaN(acLost) && bus[ac1] < 1 && bus[ac2] < 1)
                acLost = t;
            if (double.IsNaN(deployed) && bus[deploy] >= 1)
                deployed = t;
            if (double.IsNaN(extended) && bus[ratGraph] >= 1)
                extended = t;
            if (double.IsNaN(emerOnLine) && bus[emerGlc] >= 110 && bus[acEss] >= 110)
                emerOnLine = t;
            if (bus[acEss] < 110)
                essGap += sim.StepSeconds;
            maxExportError = Math.Max(maxExportError, Math.Abs(bus[rat] - bus[ratGraph]));
        }
        output.WriteLine($"GEN 1+2 OFF at 0: AC 1/2 lost {acLost:0.000} s, RAT deploy {deployed:0.000} s, fully out {extended:0.000} s, " +
                         $"EMER GEN on line {emerOnLine:0.000} s, AC ESS unpowered {essGap:0.00} s, blue {bus[bluePsi]:0} psi, AC ESS {bus[acEss]:0} V");
        Assert.InRange(acLost, 0, 0.05);                         // the line contactors open with the GEN pushbuttons
        Assert.InRange(deployed - acLost, 0, 0.15);              // automatic extension at once (ADR 1 CAS > 100 kt already)
        Assert.InRange(extended - deployed, 2.4, 2.6);           // 2.5 s of travel (the imported RAT kinematics)
        Assert.InRange(emerOnLine - acLost, 7, 9);               // "about 8 s" [FCOM DSC-24-20]
        Assert.True(essGap < 0.5, $"AC ESS unpowered for {essGap:0.00} s: the batteries supply it through the static inverter meanwhile");
        Assert.True(bus[bluePsi] >= 2500, $"the RAT pressurises the blue circuit: {bus[bluePsi]:0} psi");
        Assert.True(maxExportError < 1e-9, "the exported RAT position (the exterior model) follows the imported rule");

        // Generators back: AC 1/2 return, the RAT stays out (stowed on the ground only).
        sim["controls.electrical.switches.gen_1"] = 1;
        sim["controls.electrical.switches.gen_2"] = 1;
        sim.Run(5, () => sim.HoldAltitudeAndSpeed(3048, 250));
        output.WriteLine($"GEN 1+2 ON again: AC 1 {bus[ac1]:0} V, AC 2 {bus[ac2]:0} V, RAT {bus[rat]:0.00}");
        Assert.True(bus[ac1] > 110 && bus[ac2] > 110);
        Assert.Equal(1, bus[rat]);
    }

    private static SimHarness Cruise()
    {
        var sim = A320Harness.Create();
        A320Harness.Load(sim, 64000, 28);
        foreach (var (name, value) in sim.Aircraft.Package.Manifest.StartStates["cruise"])
            sim[name] = value;   // the game's cruise start state over the ground one
        var trim = A320Harness.Trim(sim, 3048, TrimSpeed.Kcas(250), alphaGuessRad: 0.04, throttleGuess: 0.6);
        Assert.True(trim.Converged, trim.ToString());
        sim.Run(5, () => sim.HoldAltitudeAndSpeed(3048, 250));
        return sim;
    }

    /// <summary>
    /// Engine 1 shut down in flight [FCOM DSC-24-20, "AC generation": a generator is connected while its IDG turns within
    /// its speed range; "if one generator fails, its network is supplied by the other through the bus tie contactors"]:
    /// the windmilling N2 falls below the IDG's under-speed limit (the GCU's 4 730 rpm drive speed, 52 % N2 at the
    /// CFM56-5B gearbox ratio), GEN 1 goes off line, AC BUS 1 is fed again from GEN 2 through the bus tie after a short
    /// break (the A320's transfers are break-power transfers), and the RAT stays stowed (both AC buses are never lost
    /// together).
    /// </summary>
    [Fact]
    public void IdgUnderSpeedTakesTheGeneratorOffLine()
    {
        using var sim = Cruise();
        sim["controls.engine.1.master"] = 0;
        double ac1Unpowered = 0, ac2Unpowered = 0, offLineN2 = double.NaN;
        int steps = (int)(60 / sim.StepSeconds);
        for (int i = 0; i < steps; i++)
        {
            sim.Run(sim.StepSeconds, () => sim.HoldAltitudeAndSpeed(3048, 250));
            if (sim["systems.electrical.bus.ac_1"] < 110)
                ac1Unpowered += sim.StepSeconds;
            if (sim["systems.electrical.bus.ac_2"] < 110)
                ac2Unpowered += sim.StepSeconds;
            if (double.IsNaN(offLineN2) && sim["systems.electrical.relay.gen_1_glc.contact_pos"] == 0)
                offLineN2 = sim["engines.1.n2_pct"];
        }
        output.WriteLine($"engine 1 off: GEN 1 off line at N2 {offLineN2:0.0} %, N2 now {sim["engines.1.n2_pct"]:0.0} %, AC 1 unpowered {ac1Unpowered:0.00} s, " +
                         $"bus tie {sim["systems.electrical.relay.ac_bus_ac_bus_tie_1.contact_pos"]}, RAT {sim["hydraulic.rat.position"]}");
        Assert.InRange(offLineN2, 45, 56);
        Assert.Equal(0, sim["systems.electrical.relay.gen_1_glc.contact_pos"]);
        Assert.Equal(1, sim["systems.electrical.relay.ac_bus_ac_bus_tie_1.contact_pos"]);
        Assert.True(ac1Unpowered < 0.5, $"AC BUS 1 unpowered for {ac1Unpowered:0.00} s: the bus tie transfer is a short break");
        Assert.Equal(0, ac2Unpowered);
        Assert.True(sim["systems.electrical.bus.ac_1"] >= 110);
        Assert.Equal(0, sim["hydraulic.rat.position"]);
    }

    /// <summary>
    /// IDG 1 disconnected in flight [FCOM DSC-24-20, "IDG": the disconnection is irreversible in flight, the IDG can be
    /// reconnected on the ground only]: GEN 1 goes off line at once, AC BUS 1 transfers to GEN 2; releasing the pushbutton
    /// (or anything writing "connected" again) does not reconnect it. The IDG failure (oil overheat or low pressure,
    /// <c>failures.electrical.idg.2.fault</c>) stops IDG 2's drive the same way; with both generators lost above 100 kt
    /// the RAT extends. (The imported IDG FAULT light tests the drive speed after the disconnect, so it never lights on
    /// the failure: backlog 08 §14.)
    /// </summary>
    [Fact]
    public void IdgDisconnectIsIrreversibleInFlight()
    {
        using var sim = Cruise();
        sim["controls.electrical.switches.idg_1_disc"] = 0;
        sim.Run(1, () => sim.HoldAltitudeAndSpeed(3048, 250));
        sim["controls.electrical.switches.idg_1_disc"] = 1;
        sim.Run(5, () => sim.HoldAltitudeAndSpeed(3048, 250));
        output.WriteLine($"IDG 1 disconnected: drive {sim["systems.electrical.sources.idg_1.drive_rpm"]:0} rpm, GLC 1 {sim["systems.electrical.relay.gen_1_glc.contact_pos"]}, " +
                         $"AC 1 {sim["systems.electrical.bus.ac_1"]:0} V, pushbutton {sim["controls.electrical.switches.idg_1_disc"]}");
        Assert.Equal(0, sim["controls.electrical.switches.idg_1_disc"]);
        Assert.Equal(0, sim["systems.electrical.sources.idg_1.drive_rpm"]);
        Assert.Equal(0, sim["systems.electrical.relay.gen_1_glc.contact_pos"]);
        Assert.True(sim["systems.electrical.bus.ac_1"] >= 110, "AC BUS 1 from GEN 2 through the bus tie");

        sim["failures.electrical.idg.2.fault"] = 1;
        sim.Run(5, () => sim.HoldAltitudeAndSpeed(3048, 250));
        output.WriteLine($"IDG 2 failed: drive {sim["systems.electrical.sources.idg_2.drive_rpm"]:0} rpm, IDG 2 FAULT {sim["systems.electrical.light.idg_2_fault"]}, " +
                         $"AC 2 {sim["systems.electrical.bus.ac_2"]:0} V, RAT {sim["hydraulic.rat.position"]:0.00}");
        Assert.Equal(0, sim["systems.electrical.sources.idg_2.drive_rpm"]);
        Assert.Equal(0, sim["systems.electrical.relay.gen_2_glc.contact_pos"]);
        Assert.Equal(1, sim["hydraulic.rat.position"]);
    }

    /// <summary>
    /// The game's path from the setup's preview to a cruise start: the aircraft placed on the ground, then in the air.
    /// The placement resets the imported graph to a new flight; the battery's state of charge (declared 80 % in
    /// FlightGear's -set.xml, read by the battery voltage law through the component's other output) must come back with
    /// it, or the voltage law, fed 0 % while the batteries briefly supply at the reset, diverges to NaN on every bus.
    /// </summary>
    [Fact]
    public void GroundThenAirPlacementKeepsTheBatteriesCharged()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 64000, 28);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        foreach (var (name, value) in sim.Aircraft.Package.Manifest.StartStates["cruise"])
            sim[name] = value;   // the game's cruise start state over the ground one
        var trim = A320Harness.Trim(sim, 3048, TrimSpeed.Kcas(250), alphaGuessRad: 0.04, throttleGuess: 0.6);
        output.WriteLine($"{trim}; battery 1 {sim["systems.electrical.sources.bat_1.percent"]:0.0} %, {sim["systems.electrical.sources.bat_1.volt"]:0.00} V");
        // The game's path (a preview on the ground, then a start in the air) trims as a direct air start does: the
        // placement starts a new flight bit for bit (FlightDynamicsModel.Reset; research 14 FECHA 1.5, which did not
        // converge before, "no further progress" at 0.86 m/s²).
        using var direct = A320Harness.Create();
        A320Harness.Load(direct, 64000, 28);
        foreach (var (name, value) in direct.Aircraft.Package.Manifest.StartStates["cruise"])
            direct[name] = value;
        var reference = A320Harness.Trim(direct, 3048, TrimSpeed.Kcas(250), alphaGuessRad: 0.04, throttleGuess: 0.6);
        output.WriteLine($"direct: {reference}");
        Assert.True(trim.Converged, trim.ToString());
        Assert.True(reference.Converged, reference.ToString());
        Assert.Equal(reference.AlphaRad, trim.AlphaRad, 4);
        var bad = sim.Aircraft.Instance.Variables.Variables.Where(v => v.Name.StartsWith("systems.electrical.", StringComparison.Ordinal)
                                                                        && !double.IsFinite(sim[v.Name])).Select(v => v.Name).ToList();
        Assert.True(bad.Count == 0, "non-finite: " + string.Join(", ", bad));
        Assert.InRange(sim["systems.electrical.sources.bat_1.percent"], 79, 81);
        Assert.InRange(sim["systems.electrical.bus.dc_hot_1"], 25, 32);
    }
}
