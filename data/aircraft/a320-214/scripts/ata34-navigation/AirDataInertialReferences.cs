using WingSim.Sdk.Scripting;

namespace A320;

/// <summary>
/// A320 ADIRS, ATA 34, first part (research 14 P1 §5.1): whether each of the three air data references (ADR) is operating,
/// the input the imported ADR logic (<c>systems/a320-adr.json</c>) gates its outputs with. The air data computation itself
/// (probes, CAS, Mach, altitudes, AoA) is the imported graph; the A4 workstream replaces both with WingSim's sensors.
/// Rewritten from the behaviour of FlightGear's <c>Nasal/Systems/ADIRS/ADR.nas</c> (<c>ADIRU.update</c>, the power and mode
/// logic; alignment, BITE light sequences and the MCDU messages are left to A4) against FCOM DSC-34-NAV-10.
/// <para>
/// Without it no ADR was ever operating, so the graph's "speed above 100 kt" (ADR 1 CAS) stayed false: the RAT's
/// automatic extension after a loss of both AC buses could not happen.
/// </para>
/// <list type="bullet">
/// <item>Panel (ADIRS CP, normal operation): the three IR mode selectors on NAV (1; 0 OFF, 2 ATT), the three ADR
/// pushbuttons in (1; 0 OFF: the ADR stops sending its data).</item>
/// <item>Supply [FCOM DSC-34-NAV-10 "Electrical supply"]: ADIRU 1 from the AC ESS SHED bus, backed by the DC HOT BUS 1
/// without time limit; ADIRU 2 from AC BUS 2, backed by the DC HOT BUS 2 for 5 min; ADIRU 3 from AC BUS 1, backed by the
/// DC HOT BUS 1 for 5 min. An AC bus supplies at 110 V or more, a DC hot bus at 25 V or more (the imported network's own
/// thresholds).</item>
/// <item>An ADR operates while its ADIRU is energised (mode selector not OFF), supplied, and its pushbutton is in.</item>
/// </list>
/// </summary>
public sealed class AirDataInertialReferences : AircraftScript
{
    private const double AcPoweredVolts = 110;
    private const double DcPoweredVolts = 25;
    private const double LimitedBackupSeconds = 300;   // ADIRU 2 and 3 on their hot bus [FCOM DSC-34-NAV-10]

    // ADIRU n: main AC bus, backup DC hot bus, backup limited in time.
    private static readonly (string Main, string Backup, bool Limited)[] Supply =
    [
        ("systems.electrical.bus.ac_ess_shed", "systems.electrical.bus.dc_hot_1", false),
        ("systems.electrical.bus.ac_2", "systems.electrical.bus.dc_hot_2", true),
        ("systems.electrical.bus.ac_1", "systems.electrical.bus.dc_hot_1", true),
    ];

    private readonly VarRef[] _mode = new VarRef[3], _adrPb = new VarRef[3], _operating = new VarRef[3];
    private readonly VarRef[] _main = new VarRef[3], _backup = new VarRef[3];
    private readonly double[] _onBackupSeconds = new double[3];

    public override void OnLoad()
    {
        for (int i = 0; i < 3; i++)
        {
            int n = i + 1;
            _mode[i] = Context.DefineVar($"controls.navigation.adirscp.switches.ir_{n}_mode", "enum", 1, $"IR {n} mode selector: 0 OFF, 1 NAV, 2 ATT");
            _adrPb[i] = Context.DefineVar($"controls.navigation.adirscp.switches.adr_{n}", "bool", 1, $"ADR {n} pushbutton: 1 in (normal), 0 OFF");
            _operating[i] = Context.DefineVar($"systems.navigation.adr.operating_{n}", "bool", 1, $"ADR {n} operating (imported ADR logic input)");
            _main[i] = Context.GetVar(Supply[i].Main);
            _backup[i] = Context.GetVar(Supply[i].Backup);
        }
    }

    /// <summary>A new flight: the panel in its normal state, no time spent on the backup supply.</summary>
    public override void OnReset()
    {
        for (int i = 0; i < 3; i++)
        {
            _mode[i].Value = 1;
            _adrPb[i].Value = 1;
            _onBackupSeconds[i] = 0;
        }
    }

    public override void OnSimulate(double dt)
    {
        for (int i = 0; i < 3; i++)
        {
            bool energised = _mode[i].Value >= 0.5;
            bool main = _main[i].Value >= AcPoweredVolts;
            _onBackupSeconds[i] = energised && !main ? _onBackupSeconds[i] + dt : 0;
            bool backup = _backup[i].Value >= DcPoweredVolts && (!Supply[i].Limited || _onBackupSeconds[i] < LimitedBackupSeconds);
            _operating[i].Value = energised && (main || backup) && _adrPb[i].AsBool ? 1 : 0;
        }
    }
}
