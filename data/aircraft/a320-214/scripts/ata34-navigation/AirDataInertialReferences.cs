using WingSim.Sdk.Scripting;

namespace A320;

/// <summary>
/// A320 ADIRS, ATA 34: the ADIRS control panel (ADIRS CP) and the electrical supply of the three ADIRUs (FCOM
/// DSC-34-NAV-10/20). It decides, for each ADIRU, whether its ADR sends air data and in which mode its IR runs; the
/// air data and inertial computation itself is <c>Adiru.cs</c> over the flight model's sensors (research 14 A4), and the
/// imported FlightGear ADR logic (<c>systems/a320-adr.json</c>, kept for the ECAM and warning logic until it leaves the
/// package, research 14 P1 decision 1) reads the operating flags and the panel lights this script produces. Rewritten
/// from the behaviour of FlightGear's <c>Nasal/Systems/ADIRS/ADR.nas</c> (<c>ADIRU.update</c>, <c>ADIRSControlPanel</c>)
/// against the FCOM.
/// <list type="bullet">
/// <item>Panel, normal operation: the three IR mode selectors on NAV (1; 0 OFF, 2 ATT), the three ADR and IR
/// pushbuttons in (1; 0 OFF: that part stops sending its data).</item>
/// <item>Supply [FCOM DSC-34-NAV-10 "Electrical supply"]: ADIRU 1 from the AC ESS SHED bus, backed by the DC HOT BUS 1
/// without time limit; ADIRU 2 from AC BUS 2, backed by the DC HOT BUS 2 for 5 min; ADIRU 3 from AC BUS 1, backed by the
/// DC HOT BUS 1 for 5 min (the AC/DC switching of the ATT HDG selector is not modelled). An AC bus supplies at 110 V or
/// more, a DC hot bus at 25 V or more (the imported network's own thresholds). An ADIRU rides through a supply
/// interruption shorter than <see cref="PowerHoldUpSeconds"/> [est: the momentary interruptions avionics must ride
/// through, RTCA DO-160 §16]; longer, it shuts down and its IR loses its alignment.</item>
/// <item>The IR's mode, written to the flight model's inertial unit (<c>adirs.N.ir_mode_cmd</c>, its <c>modeVar</c>: 0 OFF,
/// 2 NAV, 3 ATT): NAV aligns on the ground and navigates once aligned; ATT gives attitude only (heading entered on the
/// MCDU); OFF or no supply switches the unit off.</item>
/// <item>An ADR operates while its ADIRU is energised (mode selector not OFF), supplied, and its pushbutton is in
/// (<c>systems.navigation.adr.operating_N</c>); an IR is aligned while its unit navigates
/// (<c>systems.navigation.aligned_N</c>).</item>
/// <item>ADIRS CP lights [FCOM DSC-34-NAV-20]: ADR and IR OFF (pushbutton released); ADR FAULT (the ADR's own fault,
/// <c>failures.adr.N</c>); IR FAULT steady when the IR is lost, flashing (1 Hz) when the alignment is disturbed (excess
/// motion) or impossible; ON BAT when an energised ADIRU runs on its battery backup only.</item>
/// </list>
/// </summary>
public sealed class AirDataInertialReferences : AircraftScript
{
    private const double AcPoweredVolts = 110;
    private const double DcPoweredVolts = 25;
    private const double LimitedBackupSeconds = 300;   // ADIRU 2 and 3 on their hot bus [FCOM DSC-34-NAV-10]

    /// <summary>Supply interruption an ADIRU rides through, s [est: RTCA DO-160 §16 momentary interruptions, 200 ms].</summary>
    public const double PowerHoldUpSeconds = 0.2;

    // ADIRU n: main AC bus, backup DC hot bus, backup limited in time.
    private static readonly (string Main, string Backup, bool Limited)[] Supply =
    [
        ("systems.electrical.bus.ac_ess_shed", "systems.electrical.bus.dc_hot_1", false),
        ("systems.electrical.bus.ac_2", "systems.electrical.bus.dc_hot_2", true),
        ("systems.electrical.bus.ac_1", "systems.electrical.bus.dc_hot_1", true),
    ];

    private readonly VarRef[] _mode = new VarRef[3], _adrPb = new VarRef[3], _irPb = new VarRef[3], _operating = new VarRef[3];
    private readonly VarRef[] _main = new VarRef[3], _backup = new VarRef[3], _irCommand = new VarRef[3], _aligned = new VarRef[3];
    private readonly VarRef[] _adrFailure = new VarRef[3], _irFailure = new VarRef[3], _iruMode = new VarRef[3], _alignFault = new VarRef[3];
    private readonly VarRef[] _adrOffLight = new VarRef[3], _adrFaultLight = new VarRef[3], _irOffLight = new VarRef[3], _irFaultLight = new VarRef[3];
    private readonly double[] _onBackupSeconds = new double[3], _unpoweredSeconds = new double[3];
    private VarRef _onBat;
    private double _clock;

    public override void OnLoad()
    {
        for (int i = 0; i < 3; i++)
        {
            int n = i + 1;
            const string Panel = "controls.navigation.adirscp.";
            _mode[i] = Context.DefineVar($"{Panel}switches.ir_{n}_mode", "enum", 1, $"IR {n} mode selector: 0 OFF, 1 NAV, 2 ATT");
            _adrPb[i] = Context.DefineVar($"{Panel}switches.adr_{n}", "bool", 1, $"ADR {n} pushbutton: 1 in (normal), 0 OFF");
            _irPb[i] = Context.DefineVar($"{Panel}switches.ir_{n}", "bool", 1, $"IR {n} pushbutton: 1 in (normal), 0 OFF (the IR stops sending its data)");
            _adrOffLight[i] = Context.DefineVar($"{Panel}lights.adr_{n}_off", "bool", 0, $"ADR {n} OFF light");
            _adrFaultLight[i] = Context.DefineVar($"{Panel}lights.adr_{n}_fault", "bool", 0, $"ADR {n} FAULT light");
            _irOffLight[i] = Context.DefineVar($"{Panel}lights.ir_{n}_off", "bool", 0, $"IR {n} OFF light");
            _irFaultLight[i] = Context.DefineVar($"{Panel}lights.ir_{n}_fault", "bool", 0, $"IR {n} FAULT light (steady: IR lost; flashing: alignment fault)");
            _operating[i] = Context.DefineVar($"systems.navigation.adr.operating_{n}", "bool", 1, $"ADR {n} operating (sends air data)");
            _aligned[i] = Context.DefineVar($"systems.navigation.aligned_{n}", "bool", 1, $"IR {n} aligned and navigating");
            _irCommand[i] = Context.DefineVar($"adirs.{n}.ir_mode_cmd", "", 2, $"Mode commanded to inertial unit {n}: 0 OFF, 2 NAV, 3 ATT (flight_model.json modeVar)");
            _adrFailure[i] = Context.DefineVar($"failures.adr.{n}", "", 0, $"ADR {n} fault: its outputs flagged (failure warning), ADR {n} FAULT light");
            _irFailure[i] = Context.GetVar($"failures.ir.{n}");
            _iruMode[i] = Context.GetVar($"iru.{n}.mode");
            _alignFault[i] = Context.GetVar($"iru.{n}.align_fault");
            _main[i] = Context.GetVar(Supply[i].Main);
            _backup[i] = Context.GetVar(Supply[i].Backup);
        }
        _onBat = Context.DefineVar("controls.navigation.adirscp.lights.on_bat", "bool", 0, "ADIRS ON BAT light: an ADIRU on its battery backup only");
    }

    /// <summary>A new flight: the panel in its normal state, the units supplied and navigating, no time on the backup.</summary>
    public override void OnReset()
    {
        for (int i = 0; i < 3; i++)
        {
            _mode[i].Value = 1;
            _adrPb[i].Value = 1;
            _irPb[i].Value = 1;
            _irCommand[i].Value = 2;
            _onBackupSeconds[i] = 0;
            _unpoweredSeconds[i] = 0;
        }
        _clock = 0;
    }

    public override void OnSimulate(double dt)
    {
        _clock += dt;
        bool flash = _clock % 1.0 < 0.5;
        bool onBattery = false;
        for (int i = 0; i < 3; i++)
        {
            int selector = (int)Math.Round(_mode[i].Value);
            bool energised = selector != 0;
            bool main = _main[i].Value >= AcPoweredVolts;
            _onBackupSeconds[i] = energised && !main ? _onBackupSeconds[i] + dt : 0;
            bool backup = !main && _backup[i].Value >= DcPoweredVolts && (!Supply[i].Limited || _onBackupSeconds[i] < LimitedBackupSeconds);
            _unpoweredSeconds[i] = main || backup ? 0 : _unpoweredSeconds[i] + dt;
            bool supplied = _unpoweredSeconds[i] < PowerHoldUpSeconds;
            bool running = energised && supplied;
            onBattery |= running && backup;

            _irCommand[i].Value = !running ? 0 : selector == 2 ? 3 : 2;
            _operating[i].Value = running && _adrPb[i].AsBool ? 1 : 0;
            double iru = _iruMode[i].Value;
            _aligned[i].Value = iru == 2 ? 1 : 0;

            _adrOffLight[i].Value = _adrPb[i].AsBool ? 0 : 1;
            _adrFaultLight[i].Value = _adrFailure[i].AsBool ? 1 : 0;
            _irOffLight[i].Value = _irPb[i].AsBool ? 0 : 1;
            bool irLost = _irFailure[i].Value is >= 0.5 and < 1.5 || (energised && !supplied);
            bool alignFault = _alignFault[i].AsBool && iru is 1 or 4;
            _irFaultLight[i].Value = irLost || (alignFault && flash) ? 1 : 0;
        }
        _onBat.Value = onBattery ? 1 : 0;
    }
}
