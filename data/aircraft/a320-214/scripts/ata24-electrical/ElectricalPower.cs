using WingSim.Sdk.Scripting;

namespace A320;

/// <summary>
/// A320 electrical power, ATA 24, first part (research 14 P1 §5.1): the overhead ELEC and EMER ELEC PWR panels and the
/// electrical failures, the inputs the imported network needs to run. The network itself (IDG and CSD driven by N2,
/// GCU, line contactors, AC and DC buses, TRs, batteries and charge limiters, static inverter, RAT-driven emergency
/// generator) is still the imported FlightGear graph <c>systems/a320-electrical.json</c>, the oracle until the C# chapter
/// replaces it (P1 decision 1).
/// <para>
/// Why AC BUS 1 and 2 were dead in normal flight (owner's report: the RAT out in cruise): the graph's generator line
/// contactors close only once FlightGear's simulator clock passes 10 s (<c>gen-1-glc/contact-pos</c>: open while
/// <c>/sim/time/elapsed-sec</c> &lt; 10), and nothing produced that clock (<see cref="FlightGearCore"/> does now); the
/// batteries were OFF (FlightGear's cold-and-dark initial value of <c>bat-1</c>/<c>bat-2</c>, set ON by its autoconfig
/// Nasal), and the AC ESS FEED pushbutton read ALTN. This script holds the panels in the state of an aircraft in normal
/// operation (FCOM PRO-NOR-SOP: every ELEC pushbutton in, BAT AUTO, the IDGs connected) and lets the cockpit change them.
/// </para>
/// <list type="bullet">
/// <item>ELEC panel [FCOM DSC-24-70; FlightGear <c>Nasal/Systems/electrical.nas</c> <c>init</c> and
/// <c>AircraftConfig/acconfig.nas</c> <c>taxi_b</c>]: BAT 1/2 (1 AUTO), GEN 1/2 and APU GEN (1 ON: the generator field is
/// energised and its line contactor may close; OFF opens it and resets the fault circuit), BUS TIE (1 AUTO), AC ESS FEED
/// (0 NORM: AC BUS 1 feeds AC ESS; 1 ALTN: AC BUS 2), GALLEY (1 AUTO), EXT PWR (0). COMMERCIAL is not modelled. The
/// external power itself (a ground power unit at the stand, FlightGear's <c>ground-cart</c>) is a ground service WingSim
/// does not have yet, so its input stays the imported graph's "not connected"; the APU, whose speed drives the APU
/// generator, is ATA 49, not yet written (research 14 P1 report): its generator stays off line.</item>
/// <item>IDG 1/2 [FCOM DSC-24-20 "IDG"]: the guarded IDG pushbutton disconnects the drive from the engine (the
/// FlightGear variable <c>idg-N-disc</c>: 1 connected, 0 disconnected). It cannot be reconnected in flight: only on the
/// ground, by maintenance, which is a new flight here (<see cref="OnReset"/>). A disconnected IDG stops driving its
/// generator whatever the panel says afterwards; the graph then drops the GEN (drive below 4 730 rpm, its 400 Hz limit).</item>
/// <item>EMER ELEC PWR panel [FCOM DSC-24-70]: RAT &amp; EMER GEN MAN ON (guarded, 0), EMER GEN TEST (0), GEN 1 LINE
/// (0: the line contactor of GEN 1 in its normal state).</item>
/// <item>Failures (research 14 A1 contract, <c>failures.electrical.&lt;item&gt;.fault</c>, 1 failed): GEN 1/2, APU GEN, IDG
/// 1/2, EMER GEN, TR 1/2, ESS TR, STAT INV and the AC 1/2, AC ESS, DC 1/2, DC ESS and DC BAT buses, each feeding the
/// failure input of the imported network (<c>systems.failures.electrical.*</c>, FlightGear's names).</item>
/// </list>
/// The generator comes on line when its IDG turns fast enough: the graph's drive speed is N2 × 90.3 (CFM56-5B gearbox
/// ratio) and the GCU accepts it above 4 730 rpm, ≈ 52 % N2, below the engine's ground idle (≈ 58 % N2), as FCOM DSC-24-20
/// states (the generator supplies its network as soon as the engine runs). The RAT's automatic extension (both AC buses
/// lost above 100 kt) is the imported rule <c>some-electric-thingie/rat-deploy</c>; its position reaches WingSim through
/// the interface's exports (<c>hydraulic.rat.*</c>).
/// </summary>
public sealed class ElectricalPower : AircraftScript
{
    private VarRef _idg1Disc, _idg2Disc;
    private bool _idg1Disconnected, _idg2Disconnected;
    private readonly List<(VarRef Switch, double Normal)> _panel = [];

    // Failure inputs: the WingSim failure variable (A1) → the imported network's FlightGear failure input.
    private static readonly (string Item, string Fg, string Description)[] Failures =
    [
        ("gen.1", "gen_1", "Generator 1 (GCU trips it off line)"),
        ("gen.2", "gen_2", "Generator 2 (GCU trips it off line)"),
        ("apu_gen", "apu", "APU generator"),
        ("idg.1", "idg_1", "IDG 1 (oil outlet overheat or low pressure: IDG 1 FAULT; the drive stops)"),
        ("idg.2", "idg_2", "IDG 2 (oil outlet overheat or low pressure: IDG 2 FAULT; the drive stops)"),
        ("emer_gen", "emer_gen", "Emergency generator"),
        ("tr.1", "tr_1", "Transformer-rectifier 1"),
        ("tr.2", "tr_2", "Transformer-rectifier 2"),
        ("ess_tr", "ess_tr", "Essential transformer-rectifier"),
        ("stat_inv", "stat_inv", "Static inverter"),
        ("ac_bus.1", "ac_1_bus", "AC BUS 1"),
        ("ac_bus.2", "ac_2_bus", "AC BUS 2"),
        ("ac_ess_bus", "ac_ess_bus", "AC ESS bus"),
        ("dc_bus.1", "dc_1_bus", "DC BUS 1"),
        ("dc_bus.2", "dc_2_bus", "DC BUS 2"),
        ("dc_ess_bus", "dc_ess_bus", "DC ESS bus"),
        ("dc_bat_bus", "dc_bat_bus", "DC BAT bus"),
    ];

    private readonly VarRef[] _failure = new VarRef[Failures.Length];
    private readonly VarRef[] _fgFailure = new VarRef[Failures.Length];

    public override void OnLoad()
    {
        // ELEC panel: the normal-operation state of every pushbutton (FlightGear names: the cockpit controls and the
        // imported network read them).
        Panel("bat_1", 1, "BAT 1 pushbutton: 1 AUTO, 0 OFF");
        Panel("bat_2", 1, "BAT 2 pushbutton: 1 AUTO, 0 OFF");
        Panel("gen_1", 1, "GEN 1 pushbutton: 1 ON, 0 OFF (line contactor open, fault reset)");
        Panel("gen_2", 1, "GEN 2 pushbutton: 1 ON, 0 OFF (line contactor open, fault reset)");
        Panel("apu", 1, "APU GEN pushbutton: 1 ON, 0 OFF");
        Panel("bus_tie", 1, "BUS TIE pushbutton: 1 AUTO, 0 OFF");
        Panel("ac_ess_feed", 0, "AC ESS FEED pushbutton: 0 NORM (AC BUS 1), 1 ALTN (AC BUS 2)");
        Panel("galley", 1, "GALLEY pushbutton: 1 AUTO, 0 OFF");
        Panel("ext_pwr", 0, "EXT PWR pushbutton: 1 ON (external power on line), 0 off");
        _idg1Disc = Panel("idg_1_disc", 1, "IDG 1: 1 connected, 0 disconnected (guarded pushbutton, no reconnection in flight)");
        _idg2Disc = Panel("idg_2_disc", 1, "IDG 2: 1 connected, 0 disconnected (guarded pushbutton, no reconnection in flight)");
        // EMER ELEC PWR panel.
        Panel("emer_elec_man_on", 0, "RAT & EMER GEN MAN ON pushbutton (guarded): 1 extends the RAT and couples the EMER GEN");
        Panel("emer_gen_test", 0, "EMER GEN TEST pushbutton (held)");
        Panel("gen_1_line_contactor", 0, "GEN 1 LINE pushbutton: 1 OFF (GEN 1 line contactor open, smoke procedure)");

        for (int i = 0; i < Failures.Length; i++)
        {
            var (item, fg, description) = Failures[i];
            _failure[i] = Context.DefineVar($"failures.electrical.{item}.fault", "bool", 0, description);
            _fgFailure[i] = Context.DefineVar($"systems.failures.electrical.{fg}", "bool", 0, "Failure input of the imported network (FlightGear name)");
        }
    }

    private VarRef Panel(string name, double normal, string description)
    {
        var v = Context.DefineVar($"controls.electrical.switches.{name}", "bool", normal, description);
        _panel.Add((v, normal));
        return v;
    }

    /// <summary>A new flight: the panels back in their normal state, the IDGs reconnected (on the ground, by maintenance).</summary>
    public override void OnReset()
    {
        foreach (var (control, normal) in _panel)
            control.Value = normal;
        _idg1Disconnected = _idg2Disconnected = false;
    }

    public override void OnSimulate(double dt)
    {
        // A disconnected IDG stays disconnected for the rest of the flight [FCOM DSC-24-20].
        _idg1Disconnected |= _idg1Disc.Value < 0.5;
        _idg2Disconnected |= _idg2Disc.Value < 0.5;
        if (_idg1Disconnected)
            _idg1Disc.Value = 0;
        if (_idg2Disconnected)
            _idg2Disc.Value = 0;
        for (int i = 0; i < _failure.Length; i++)
            _fgFailure[i].Value = _failure[i].AsBool ? 1 : 0;
    }
}
