using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// The A320's ADIRS over the flight model's sensors (research 14 A4 §2.5, §4, §5; the contract of A3 §2.6): three ADRs
/// and three IRs that read the truth within their error budget in normal flight, the consolidation that rejects a
/// deviating ADR and lets two agreeing wrong ones out-vote the right one (XL888T), the disagreement of the last two,
/// the IR modes driven by the ADIRS panel and the supply (battery backup, ON BAT), the radio altimeters near the ground,
/// and no allocation in the step with every sensor.
/// </summary>
public sealed class A320AdirsTests(ITestOutputHelper output)
{
    private const double CruiseHeight = 3048; // FL100

    private static SimHarness Cruise(double kcas = 250)
    {
        var sim = A320Harness.Create();
        A320Harness.SetConf(sim, "0");
        var trim = A320Harness.Trim(sim, CruiseHeight, TrimSpeed.Kcas(kcas), alphaGuessRad: 0.04, throttleGuess: 0.5);
        Assert.True(trim.Converged, trim.ToString());
        return sim;
    }

    private static void Fly(SimHarness sim, double seconds, double kcas = 250) =>
        sim.Run(seconds, () => sim.HoldAltitudeAndSpeed(CruiseHeight, kcas));

    /// <summary>
    /// Ten seconds of level flight at FL100 / 250 kt: every ADR and IR word valid and within its error budget of the
    /// truth (CAS: the residual position error of CS 25.1323, ±3 % or 5 kt, is far wider than what the SSEC leaves; the
    /// rest [est]), the consolidated values valid, nobody rejected.
    /// </summary>
    [Fact]
    public void AdirsReadTheTruthInNormalFlight()
    {
        using var sim = Cruise();
        double worstCas = 0, worstAlpha = 0, worstTheta = 0, worstPhi = 0, worstNz = 0, worstQ = 0, worstHdg = 0, worstMach = 0;
        Fly(sim, 2);
        sim.Run(10, () =>
        {
            sim.HoldAltitudeAndSpeed(CruiseHeight, 250);
            for (int n = 1; n <= 3; n++)
            {
                worstCas = Math.Max(worstCas, Math.Abs(sim[$"adr.{n}.cas_kt"] - sim["airdata.ias_kt"]));
                worstMach = Math.Max(worstMach, Math.Abs(sim[$"adr.{n}.mach"] - sim["airdata.mach"]));
                worstAlpha = Math.Max(worstAlpha, Math.Abs(sim[$"adr.{n}.alpha_deg"] - sim["airdata.alpha_deg"]));
                worstTheta = Math.Max(worstTheta, Math.Abs(sim[$"ir.{n}.theta_deg"] - sim["attitude.pitch_deg"]));
                worstPhi = Math.Max(worstPhi, Math.Abs(sim[$"ir.{n}.phi_deg"] - sim["attitude.roll_deg"]));
                worstNz = Math.Max(worstNz, Math.Abs(sim[$"ir.{n}.n_z"] - sim["motion.load_factor"]));
                worstQ = Math.Max(worstQ, Math.Abs(sim[$"ir.{n}.q_dps"] - sim["motion.q_dps"]));
                double dh = (sim[$"ir.{n}.hdg_true_deg"] - sim["attitude.heading_deg"] + 540) % 360 - 180;
                worstHdg = Math.Max(worstHdg, Math.Abs(dh));
                Assert.Equal(0, sim[$"adr.{n}.valid"]);
                Assert.Equal(0, sim[$"ir.{n}.valid"]);
                Assert.Equal(0, sim[$"ir.{n}.hdg_valid"]);
                Assert.Equal(0, sim[$"ir.{n}.nav_valid"]);
            }
        });
        output.WriteLine($"worst over 10 s and three units: CAS {worstCas:0.00} kt, Mach {worstMach:0.0000}, AoA {worstAlpha:0.00}°, " +
                         $"pitch {worstTheta:0.000}°, bank {worstPhi:0.000}°, heading {worstHdg:0.000}°, n_z {worstNz:0.000} g, q {worstQ:0.000}°/s");
        output.WriteLine($"voted: CAS {sim["adr.voted.cas_kt"]:0.00} kt (true {sim["airdata.ias_kt"]:0.00}), AoA {sim["adr.voted.alpha_deg"]:0.00}° " +
                         $"(true {sim["airdata.alpha_deg"]:0.00}), n_z {sim["ir.voted.n_z"]:0.000}");
        // The words are up to 1/16 s + 30 ms old (ADR) and 1/50 s + 20 ms (IR): the errors include that latency.
        Assert.True(worstCas < 1.5, $"CAS {worstCas:0.00} kt");
        Assert.True(worstMach < 0.003);
        Assert.True(worstAlpha < 0.5, $"AoA {worstAlpha:0.00}°");
        Assert.True(worstTheta < 0.1 && worstPhi < 0.2, $"attitude {worstTheta:0.000}° / {worstPhi:0.000}°");
        Assert.True(worstHdg < 0.2, $"heading {worstHdg:0.000}°");
        Assert.True(worstNz < 0.05, $"n_z {worstNz:0.000} g");
        Assert.True(worstQ < 0.3, $"q {worstQ:0.000}°/s");
        Assert.Equal(0, sim["adr.voted.speed_valid"]);
        Assert.Equal(0, sim["adr.voted.alpha_valid"]);
        Assert.Equal(0, sim["ir.voted.valid"]);
        for (int n = 1; n <= 3; n++)
        {
            Assert.Equal(0, sim[$"adr.{n}.rejected"]);
            Assert.Equal(0, sim[$"ir.{n}.rejected"]);
        }
    }

    /// <summary>
    /// A blocked CAPT pitot (inlet, drain open): ADR 1's CAS bleeds toward 0 and is rejected; ADR 2 and 3 keep the
    /// consolidated speed right and valid. A fault of ADR 2 then leaves one source: no monitoring is possible any more.
    /// </summary>
    [Fact]
    public void ADeviatingAdrIsRejectedAndTheOthersVote()
    {
        using var sim = Cruise();
        Fly(sim, 2);
        sim["failures.pitot.capt.inlet_blocked"] = 1;
        double rejectedAfter = double.NaN, t = 0;
        sim.Run(20, () =>
        {
            sim.HoldAltitudeAndSpeed(CruiseHeight, 250);
            t += sim.StepSeconds;
            if (double.IsNaN(rejectedAfter) && sim["adr.1.rejected"] == 1)
                rejectedAfter = t;
        });
        output.WriteLine($"pitot 1 blocked: ADR 1 CAS {sim["adr.1.cas_kt"]:0.0} kt, rejected after {rejectedAfter:0.00} s; voted " +
                         $"{sim["adr.voted.cas_kt"]:0.0} kt (true {sim["airdata.ias_kt"]:0.0}), speed valid {sim["adr.voted.speed_valid"]}");
        Assert.InRange(rejectedAfter, 1, 20);
        Assert.Equal(sim["airdata.ias_kt"], sim["adr.voted.cas_kt"], 1.5);
        Assert.Equal(0, sim["adr.voted.speed_valid"]);
        Assert.Equal(0, sim["adr.disagree"]);
        Assert.Equal(0, sim["adr.2.rejected"] + sim["adr.3.rejected"]);

        sim["failures.adr.2"] = 1;
        Fly(sim, 1);
        output.WriteLine($"ADR 2 fault too: speed valid {sim["adr.voted.speed_valid"]} (1 = one source), ADR 2 FAULT light " +
                         $"{sim["controls.navigation.adirscp.lights.adr_2_fault"]}");
        Assert.Equal(1, sim["adr.voted.speed_valid"]);
        Assert.Equal(1, sim["controls.navigation.adirscp.lights.adr_2_fault"]);
        Assert.Equal(sim["airdata.ias_kt"], sim["adr.voted.cas_kt"], 1.5);
    }

    /// <summary>
    /// The last two ADRs disagreeing: ADR 1 failed (its words flagged and left out at once), then the F/O pitot blocked:
    /// ADR 2 and ADR 3 part beyond the threshold for the confirmation time and the disagreement latches (ADR DISAGREE,
    /// the alternate-law trigger of A3), even after the pitot clears.
    /// </summary>
    [Fact]
    public void TheLastTwoDisagreeingLatchADisagreement()
    {
        using var sim = Cruise();
        Fly(sim, 2);
        sim["failures.adr.1"] = 1;
        Fly(sim, 1);
        Assert.Equal(0, sim["adr.voted.speed_valid"]);
        Assert.Equal(0, sim["adr.1.rejected"]); // flagged, not rejected: its own failure warning
        sim["failures.pitot.fo.inlet_blocked"] = 1;
        Fly(sim, 15);
        output.WriteLine($"ADR 1 failed, pitot 2 blocked: ADR 2 {sim["adr.2.cas_kt"]:0.0} kt, ADR 3 {sim["adr.3.cas_kt"]:0.0} kt, " +
                         $"disagree {sim["adr.disagree"]}, speed valid {sim["adr.voted.speed_valid"]}");
        Assert.Equal(1, sim["adr.disagree"]);
        Assert.Equal(2, sim["adr.voted.speed_valid"]);
        sim["failures.pitot.fo.inlet_blocked"] = 0;
        Fly(sim, 10);
        Assert.Equal(1, sim["adr.disagree"]);
    }

    /// <summary>
    /// XL888T (BEA final report on D-AXLA, 2010): AoA vanes 1 and 2 frozen at the cruise angle, vane 3 healthy. As the
    /// aircraft slows down and its angle of attack rises, the healthy ADR 3 departs from the median of the three, the two
    /// frozen ones, and is rejected: the consolidated AoA stays at the frozen value, valid. (What the protections then do
    /// is research 14 A3, <c>TwoFrozenAoaProbesDefeatTheHealthyOne</c>.)
    /// </summary>
    [Fact]
    public void TwoFrozenAoaVanesOutVoteTheHealthyOne()
    {
        using var sim = Cruise();
        Fly(sim, 2);
        double frozen = sim["adr.voted.alpha_deg"];
        sim["failures.aoa.1"] = 1;
        sim["failures.aoa.2"] = 1;
        double t = 0, rejected = double.NaN;
        sim.Run(120, () =>
        {
            sim.HoldAltitudeAndSpeed(CruiseHeight, 165);
            t += sim.StepSeconds;
            if (double.IsNaN(rejected) && sim["adr.3.rejected"] == 1)
                rejected = t;
        });
        output.WriteLine($"frozen at {frozen:0.00}°: true AoA now {sim["airdata.alpha_deg"]:0.00}°, ADR 3 {sim["adr.3.alpha_deg"]:0.00}° " +
                         $"rejected after {rejected:0.0} s; consolidated {sim["adr.voted.alpha_deg"]:0.00}°, valid {sim["adr.voted.alpha_valid"]}");
        Assert.True(sim["airdata.alpha_deg"] > frozen + 6, "the AoA must have risen well past the monitoring threshold");
        Assert.InRange(rejected, 1, 110);
        Assert.Equal(1, sim["adr.3.rejected"]);
        Assert.Equal(frozen, sim["adr.voted.alpha_deg"], 0.3);
        Assert.Equal(0, sim["adr.voted.alpha_valid"]);
    }

    /// <summary>
    /// The IR modes from the ADIRS panel (FCOM DSC-34-NAV-20): IR 1 to OFF in flight loses it (words flagged, the
    /// consolidation goes on with IR 2 and 3); back to NAV in flight it cannot align (the aircraft moves: IR 1 FAULT
    /// flashes); to ATT it erects in level flight and gives attitude after 30 s, heading only once entered.
    /// </summary>
    [Fact]
    public void IrModesFollowTheAdirsPanel()
    {
        using var sim = Cruise();
        Fly(sim, 2);
        sim["controls.navigation.adirscp.switches.ir_1_mode"] = 0;
        Fly(sim, 1);
        Assert.Equal(0, sim["iru.1.mode"]);
        Assert.Equal(1, sim["ir.1.valid"]);
        Assert.Equal(0, sim["ir.voted.valid"]);
        Assert.Equal(0, sim["systems.navigation.adr.operating_1"]);

        sim["controls.navigation.adirscp.switches.ir_1_mode"] = 1;
        bool flashed = false, steady = true;
        sim.Run(5, () =>
        {
            sim.HoldAltitudeAndSpeed(CruiseHeight, 250);
            flashed |= sim["controls.navigation.adirscp.lights.ir_1_fault"] == 1;
            steady &= sim["controls.navigation.adirscp.lights.ir_1_fault"] == 1;
        });
        Assert.Equal(1, sim["iru.1.mode"]);
        Assert.True(flashed && !steady, "IR 1 FAULT flashes on an alignment attempted in flight");

        sim["controls.navigation.adirscp.switches.ir_1_mode"] = 2;
        Fly(sim, 29);
        Assert.Equal(3, sim["iru.1.mode"]);
        Assert.Equal(1, sim["ir.1.valid"]);
        Fly(sim, 2);
        output.WriteLine($"IR 1 in ATT: pitch {sim["ir.1.theta_deg"]:0.00}° (true {sim["attitude.pitch_deg"]:0.00}°), bank {sim["ir.1.phi_deg"]:0.00}°, " +
                         $"valid {sim["ir.1.valid"]}, heading valid {sim["ir.1.hdg_valid"]}");
        Assert.Equal(0, sim["ir.1.valid"]);
        Assert.Equal(sim["attitude.pitch_deg"], sim["ir.1.theta_deg"], 0.5);
        Assert.Equal(1, sim["ir.1.hdg_valid"]);
        sim["iru.1.att_heading_entry_deg"] = sim["attitude.heading_deg"];
        Fly(sim, 1);
        Assert.Equal(0, sim["ir.1.hdg_valid"]);
        Assert.Equal(1, sim["ir.1.nav_valid"]);
    }

    /// <summary>
    /// AC BUS 2 lost (FCOM DSC-34-NAV-10): ADIRU 2 runs on the DC HOT BUS 2 for 5 min with the ON BAT light, then shuts
    /// down: its ADR stops (no computed data), its IR goes off.
    /// </summary>
    [Fact]
    public void AdiruTwoRunsOnItsBatteryForFiveMinutes()
    {
        using var sim = Cruise();
        Fly(sim, 2);
        sim["failures.electrical.ac_bus.2.fault"] = 1;
        Fly(sim, 5);
        output.WriteLine($"AC BUS 2 {sim["systems.electrical.bus.ac_2"]:0} V, DC HOT 2 {sim["systems.electrical.bus.dc_hot_2"]:0.0} V: " +
                         $"ON BAT {sim["controls.navigation.adirscp.lights.on_bat"]}, ADR 2 valid {sim["adr.2.valid"]}, IR 2 mode {sim["iru.2.mode"]}");
        Assert.True(sim["systems.electrical.bus.ac_2"] < 110);
        Assert.Equal(1, sim["controls.navigation.adirscp.lights.on_bat"]);
        Assert.Equal(0, sim["adr.2.valid"]);
        Assert.Equal(2, sim["iru.2.mode"]);
        Fly(sim, 300);
        output.WriteLine($"after 5 min: ON BAT {sim["controls.navigation.adirscp.lights.on_bat"]}, ADR 2 valid {sim["adr.2.valid"]}, IR 2 mode {sim["iru.2.mode"]}");
        Assert.Equal(0, sim["controls.navigation.adirscp.lights.on_bat"]);
        Assert.Equal(1, sim["adr.2.valid"]);
        Assert.Equal(0, sim["iru.2.mode"]);
        Assert.Equal(1, sim["controls.navigation.adirscp.lights.ir_2_fault"]);
        Assert.Equal(0, sim["adr.voted.speed_valid"]); // ADR 1 and 3 remain
    }

    /// <summary>
    /// The radio altimeters (research 14 A4 §5; the flare law's input): about 0 ft on the ground at rest (the installation
    /// offset), and the height of the antennas within ARINC 707's ±1.5 ft or 2 % on a 3° approach over the flat airfield.
    /// </summary>
    [Fact]
    public void RadioAltimetersOnTheGroundAndOnApproach()
    {
        using var ground = A320Harness.Create();
        ground.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        ground.Run(1);
        output.WriteLine($"on the ground: RA 1 {ground["ra.1.height_ft"]:0.00} ft, RA 2 {ground["ra.2.height_ft"]:0.00} ft");
        Assert.InRange(ground["ra.1.height_ft"], -2.5, 2.5);
        Assert.InRange(ground["ra.2.height_ft"], -2.5, 2.5);
        Assert.Equal(0, ground["ra.1.valid"]);
        for (int n = 1; n <= 3; n++)
            Assert.Equal(2, ground[$"iru.{n}.mode"]); // a ground placement finds the IRs aligned (running start)

        using var sim = A320Harness.Create();
        A320Harness.SetConf(sim, "FULL");
        var trim = A320Harness.Trim(sim, 150, TrimSpeed.Kcas(140), gammaRad: -3 * Math.PI / 180, gearDown: true, alphaGuessRad: 0.08, throttleGuess: 0.4);
        Assert.True(trim.Converged, trim.ToString());
        double worst = 0;
        sim.Run(5, () =>
        {
            // Antenna 1 at x = −9, y = −0.4, z = 1.95 (flight_model.json): its height above the flat ground.
            double agl = sim["airdata.height_agl_m"];
            double pitch = sim["attitude.pitch_deg"] * Math.PI / 180, roll = sim["attitude.roll_deg"] * Math.PI / 180;
            var cg = sim.Aircraft.FlightModel.Mass.Cg;
            double dx = -9.0 - cg.X, dy = -0.4 - cg.Y, dz = 1.95 - cg.Z;
            double down = -Math.Sin(pitch) * dx + Math.Cos(pitch) * Math.Sin(roll) * dy + Math.Cos(pitch) * Math.Cos(roll) * dz;
            double truthFt = (agl - down - 2.30) * Units.MetersToFeet;
            worst = Math.Max(worst, Math.Abs(sim["ra.1.height_ft"] - truthFt) - Math.Max(1.5, 0.02 * truthFt));
        });
        output.WriteLine($"approach: RA 1 {sim["ra.1.height_ft"]:0.0} ft, AGL of the CG {sim["airdata.height_agl_m"] * Units.MetersToFeet:0.0} ft; " +
                         $"worst excess over ±1.5 ft or 2 %: {worst:0.00} ft");
        Assert.True(worst <= 0, $"RA error beyond ARINC 707 by {worst:0.00} ft");
        Assert.Equal(0, sim["ra.1.valid"]);
    }

    /// <summary>
    /// The first step after an air placement already carries the trimmed condition in every word (the placement settles
    /// the systems on a flight model that is not stepping; <c>OnPlaced</c> restarts the links from the published state),
    /// and the crew's altimeters are on STD at FL350 and on the QNH at FL100.
    /// </summary>
    [Fact]
    public void WordsCarryTheStartStateFromTheFirstStep()
    {
        using var sim = A320Harness.Create();
        A320Harness.SetConf(sim, "0");
        var trim = A320Harness.Trim(sim, 10668, TrimSpeed.FromMach(0.78), alphaGuessRad: 0.03, throttleGuess: 0.45);
        Assert.True(trim.Converged, trim.ToString());
        sim.Run(sim.StepSeconds);
        output.WriteLine($"first step at FL350: ADR 1 CAS {sim["adr.1.cas_kt"]:0.0} kt (true {sim["airdata.ias_kt"]:0.0}), Mach " +
                         $"{sim["adr.1.mach"]:0.000}, alt {sim["adr.1.alt_ft"]:0} ft, STD {sim["instruments.capt.baro_std"]}; IR 1 n_z {sim["ir.1.n_z"]:0.000}");
        Assert.Equal(sim["airdata.ias_kt"], sim["adr.1.cas_kt"], 1.0);
        Assert.Equal(sim["airdata.mach"], sim["adr.1.mach"], 0.003);
        Assert.Equal(1, sim["instruments.capt.baro_std"]);
        Assert.Equal(1, sim["ir.1.n_z"], 0.05);
        Assert.Equal(0, sim["adr.voted.speed_valid"]);
        Assert.Equal(0, sim["ir.voted.valid"]);

        using var low = Cruise();
        low.Run(low.StepSeconds);
        Assert.Equal(0, low["instruments.capt.baro_std"]);
        Assert.Equal(Math.Round(low["weather.qnh_local_hpa"]), low["instruments.capt.baro_hpa"]);
        Assert.Equal(low["airdata.ias_kt"], low["adr.2.cas_kt"], 1.0);
    }

    /// <summary>The step of the aircraft with every sensor and the ADIRS avionics allocates nothing (research 14 A4 §11).</summary>
    [Fact]
    public void SensorsAllocateNothing()
    {
        using var sim = Cruise();
        Fly(sim, 1);
        long bytes = AllocationAssert.SteadyState(() => sim.Run(1));
        output.WriteLine($"{bytes} B allocated over 240 steps");
        Assert.Equal(0, bytes);
    }
}
