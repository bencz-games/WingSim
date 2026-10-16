using WingSim.Sdk.Scripting;

namespace A320;

/// <summary>
/// A320 fuel system (FCOM DSC-28-10/20, public A320 fuel-system descriptions): the C# rewrite of what FlightGear's
/// <c>Nasal/Systems/fuel.nas</c> and the JSBSim logic of <c>a320-fuel.xml</c> did, driving WingSim's mass model.
/// <list type="bullet">
/// <item>Tanks (<c>flight_model.json</c> <c>mass.tanks</c>): left and right outer cells (691 kg), inner tanks and the
/// centre tank. The mass model burns from the tanks whose feed is pressurised: the centre first while its pumps run
/// (they out-pressure the wing pumps' sequence valves), then each inner tank into its engine; the outer cells feed no
/// engine.</item>
/// <item>Pumps: two per inner tank (L1, L2, R1, R2) run while their overhead pushbutton is ON and they have not failed;
/// with both off an engine still gravity-feeds from its inner tank (the mass model's suction feed). The centre pumps
/// (CTR TK 1, 2) depend on the MODE SEL pushbutton: MAN (0) runs them while their pushbutton is ON; AUTO (1) runs them
/// for 2 min after an engine start (the ground check), otherwise only with the slats retracted, stops each when its
/// inner tank is full (overflow; it restarts once 500 kg have been used [est quantity]), and stops them 5 min after the
/// centre tank's low level.</item>
/// <item>Transfer: when either inner tank reaches 750 kg the four outer-to-inner transfer valves open and stay latched
/// open until the next refuelling; the outer cells then drain into the inner tanks by gravity (≈ 4 kg/s per wing
/// [est, FlightGear's 9 lb/s]), never overfilling them.</item>
/// <item>Crossfeed: the X FEED pushbutton drives the crossfeed valve (≈ 2 s travel [est]); open, either side's
/// pressurised fuel reaches both engines.</item>
/// <item>Fuel used: per engine since its last start (<c>fuel.used.N.kg</c>), as the ECAM's FU, from the engines' fuel
/// flow; cumulative values and the start offsets for the imported systems graph.</item>
/// <item>Imbalance: the package's limits (<c>mass.imbalance</c>) evaluated by the mass model; this script raises
/// <c>warnings.fuel_imbalance</c> when an inner or outer pair exceeds its in-flight limit.</item>
/// </list>
/// Electrical power to the pumps and valves is assumed available: the A320's electrical network is imported
/// (<c>systems/a320-electrical.json</c>) but not yet driven (workstream A3). It also feeds the imported systems graph the
/// fuel inputs FlightGear's core and Nasal produced (<c>systems/IMPORT.md</c>): tank levels in kg, US gallons, lb and
/// fractions, the panel pushbuttons, the pump failures, the 2-minute centre pump command, the fuel used and its offsets,
/// and the fuel in FlightGear's engine and APU pipe tanks (JSBSim tanks 6–8), on which the graph's ignition decides whether
/// an engine can run (its <c>fg.engines.N.state</c>, FlightGear's engine state, which the hydraulic, pneumatic, fuel and
/// warning logic read).
/// </summary>
public sealed class FuelSystem : AircraftScript
{
    private const double InnerLowLevelKg = 750;       // transfer valves open [FCOM DSC-28-20]
    private const double CentreLowLevelKg = 100;      // centre tank low-level sensor [est: FlightGear's 220 lb]
    private const double CentreLowStopSeconds = 300;  // AUTO: centre pumps stop 5 min after the low level [FCOM]
    private const double EngineStartRunSeconds = 120; // AUTO: centre pumps run 2 min after an engine start [FCOM]
    private const double InnerFullFraction = 0.999;   // inner tank full: its centre pump stops (overflow) [FCOM]
    private const double InnerFullRestartKg = 500;    // and restarts when this much has been used [FCOM, est quantity]
    private const double SlatsExtendedDeg = 16;       // AUTO: centre pumps stop with the slats out (CONF 1 = 18°)
    private const double TransferKgPerSecond = 4.1;   // gravity transfer per wing with the valves open [est]
    private const double TransferValveSeconds = 3;    // valve travel [est: FlightGear's 0.333/s]
    private const double CrossfeedValveSeconds = 2;   // valve travel [est: FlightGear's 0.5/s]
    private const double RefuelDetectKg = 1;          // a tank gaining this much between steps was refuelled
    private const double KgPerUsGallon = 3.785411784 * 0.785; // the package's fuel density, 0.785 kg/L
    private const double LbPerKg = 2.2046226218487757;
    // The engine and APU fuel pipes of FlightGear's JSBSim model (tanks 6, 7 and 8, 10 lb each, FDE/A320-200-CFM.xml): the
    // imported graph fills them at its own flow rate (a320-fuel.json, eng-N-flow-rate, from the pumps and valves) and its
    // ignition logic runs an engine only while its pipe holds fuel (a320-ignition.json can-run-N).
    private const double PipeCapacityLb = 10;
    private static readonly int[] PipeTanks = [6, 7, 8];

    // Tanks in FlightGear's order (tank[0..4]: left outer, left inner, centre, right inner, right outer).
    private static readonly string[] TankNames = ["left_outer", "left_inner", "center", "right_inner", "right_outer"];
    private const int LeftOuter = 0, LeftInner = 1, Centre = 2, RightInner = 3, RightOuter = 4;

    private readonly VarRef[] _tank = new VarRef[5];
    private readonly double[] _capacity = new double[5], _unusable = new double[5];
    private readonly double[] _lastInner = new double[2];
    private readonly bool[] _innerFull = new bool[2];

    // Panel (overhead FUEL panel) and failures.
    private VarRef _swL1, _swL2, _swCtr1, _swCtr2, _swR1, _swR2, _modeSel, _xfeedSwitch;
    private VarRef _failL1, _failL2, _failCtr1, _failCtr2, _failR1, _failR2;

    // Outputs to the mass model and the cockpit.
    private VarRef _runL1, _runL2, _runCtr1, _runCtr2, _runR1, _runR2;
    private VarRef _xfeedValve, _xferValveL, _xferValveR, _xferOpen, _modeFault, _imbalanceWarning, _ctrPumpsAuto;
    private VarRef _used1, _used2;
    private VarRef _imbalanceInner, _imbalanceOuter;

    // Inputs.
    private VarRef _slatL, _slatR, _running1, _running2, _starter1, _starter2, _ff1, _ff2;

    // Imported systems graph inputs (FlightGear core and Nasal).
    private readonly VarRef[] _levelKg = new VarRef[5], _levelGal = new VarRef[5], _unusableGal = new VarRef[5];
    private VarRef _capacityGal2, _capacityGal4, _levelNorm2, _levelNorm4, _pctFull1, _pctFull5;
    private VarRef _contentsLbs2, _contentsLbs3, _contentsLbs4;
    private VarRef _fgUsed1, _fgUsed2, _fgOffsetLeft, _fgOffsetRight, _fgCtrCmd;
    private VarRef _fgFailL1, _fgFailL2, _fgFailCtr1, _fgFailCtr2, _fgFailR1, _fgFailR2;
    private readonly VarRef[] _pipeContents = new VarRef[3], _pipeFlow = new VarRef[3];
    private readonly double[] _pipeLb = new double[3];

    private double _startTimer, _centreLowTimer;
    private bool _transferLatched;
    private bool _wasRunning1 = true, _wasRunning2 = true, _starting1, _starting2;
    private double _usedTotal1, _usedTotal2, _usedOffset1, _usedOffset2;

    public override void OnLoad()
    {
        for (int i = 0; i < 5; i++)
            _tank[i] = Context.GetVar($"fuel.{TankNames[i]}.kg");

        _swL1 = Switch("pump_left_1", 1, "L TK PUMP 1 pushbutton, 1 ON");
        _swL2 = Switch("pump_left_2", 1, "L TK PUMP 2 pushbutton, 1 ON");
        _swCtr1 = Switch("pump_center_1", 1, "CTR TK PUMP 1 pushbutton, 1 ON");
        _swCtr2 = Switch("pump_center_2", 1, "CTR TK PUMP 2 pushbutton, 1 ON");
        _swR1 = Switch("pump_right_1", 1, "R TK PUMP 1 pushbutton, 1 ON");
        _swR2 = Switch("pump_right_2", 1, "R TK PUMP 2 pushbutton, 1 ON");
        _modeSel = Switch("center_mode", 1, "MODE SEL pushbutton: 1 AUTO, 0 MAN");
        _xfeedSwitch = Switch("crossfeed", 0, "X FEED pushbutton, 1 ON (valve commanded open)");

        _failL1 = Failure("l1_pump");
        _failL2 = Failure("l2_pump");
        _failCtr1 = Failure("ctr1_pump");
        _failCtr2 = Failure("ctr2_pump");
        _failR1 = Failure("r1_pump");
        _failR2 = Failure("r2_pump");

        // The mass model's feed lines (flight_model.json) read these.
        _runL1 = Context.GetVar("fuel.pump.l1.running");
        _runL2 = Context.GetVar("fuel.pump.l2.running");
        _runCtr1 = Context.GetVar("fuel.pump.ctr1.running");
        _runCtr2 = Context.GetVar("fuel.pump.ctr2.running");
        _runR1 = Context.GetVar("fuel.pump.r1.running");
        _runR2 = Context.GetVar("fuel.pump.r2.running");
        _xfeedValve = Context.GetVar("fuel.valve.crossfeed");
        _xferValveL = Context.DefineVar("fuel.valve.transfer.left", "ratio", 0, "Left outer-to-inner transfer valves, 0 closed .. 1 open");
        _xferValveR = Context.DefineVar("fuel.valve.transfer.right", "ratio", 0, "Right outer-to-inner transfer valves, 0 closed .. 1 open");
        _xferOpen = Context.DefineVar("fuel.transfer_latched", "bool", 0, "Transfer valves latched open (an inner tank reached 750 kg) until the next refuel");
        _ctrPumpsAuto = Context.DefineVar("fuel.center_pumps_auto", "bool", 0, "AUTO mode is commanding the centre pumps on");
        _modeFault = Context.DefineVar("warnings.fuel_mode_sel_fault", "bool", 0, "MODE SEL FAULT: centre tank over 250 kg with a wing under 5 000 kg [FCOM]");
        _imbalanceWarning = Context.DefineVar("warnings.fuel_imbalance", "bool", 0, "Inner or outer tank imbalance beyond the FCOM in-flight limit");
        _used1 = Context.DefineVar("fuel.used.1.kg", "kg", 0, "Fuel used by engine 1 since its start (ECAM FU)");
        _used2 = Context.DefineVar("fuel.used.2.kg", "kg", 0, "Fuel used by engine 2 since its start (ECAM FU)");
        _imbalanceInner = Context.GetVar("fuel.imbalance.inner.exceeded");
        _imbalanceOuter = Context.GetVar("fuel.imbalance.outer.exceeded");

        _slatL = Context.GetVar("surfaces.slat.L.deg");
        _slatR = Context.GetVar("surfaces.slat.R.deg");
        _running1 = Context.GetVar("engines.1.running");
        _starter1 = Context.GetVar("engines.1.starter");
        _running2 = Context.GetVar("engines.2.running");
        _starter2 = Context.GetVar("engines.2.starter");
        _ff1 = Context.GetVar("engines.1.ff_kgph");
        _ff2 = Context.GetVar("engines.2.ff_kgph");

        // Inputs of the imported graph that FlightGear's core and fuel.nas produced (interface.json "pending").
        for (int i = 0; i < 5; i++)
        {
            int fg = i + 1;
            _levelKg[i] = Context.DefineVar($"consumables.fuel.tank.{fg}.level_kg", "kg", 0, "FlightGear tank level (imported systems graph)");
            _levelGal[i] = Context.DefineVar($"consumables.fuel.tank.{fg}.level_gal_us", "gal_us", 0, "FlightGear tank level (imported systems graph)");
            _unusableGal[i] = Context.DefineVar($"consumables.fuel.tank.{fg}.unusable_gal_us", "gal_us", 0, "FlightGear unusable fuel (imported systems graph)");
        }
        _capacityGal2 = Context.DefineVar("consumables.fuel.tank.2.capacity_gal_us", "gal_us", 0);
        _capacityGal4 = Context.DefineVar("consumables.fuel.tank.4.capacity_gal_us", "gal_us", 0);
        _levelNorm2 = Context.DefineVar("consumables.fuel.tank.2.level_norm", "ratio", 0);
        _levelNorm4 = Context.DefineVar("consumables.fuel.tank.4.level_norm", "ratio", 0);
        _pctFull1 = Context.DefineVar("fdm.propulsion.tank.1.pct_full", "%", 0);
        _pctFull5 = Context.DefineVar("fdm.propulsion.tank.5.pct_full", "%", 0);
        _contentsLbs2 = Context.DefineVar("fdm.propulsion.tank.2.contents_lbs", "lbs", 0);
        _contentsLbs3 = Context.DefineVar("fdm.propulsion.tank.3.contents_lbs", "lbs", 0);
        _contentsLbs4 = Context.DefineVar("fdm.propulsion.tank.4.contents_lbs", "lbs", 0);
        _fgUsed1 = Context.DefineVar("fdm.propulsion.engine.1.fuel_used_lbs", "lbs", 0, "Cumulative fuel used by engine 1 (imported graph)");
        _fgUsed2 = Context.DefineVar("fdm.propulsion.engine.2.fuel_used_lbs", "lbs", 0, "Cumulative fuel used by engine 2 (imported graph)");
        _fgOffsetLeft = Context.DefineVar("systems.fuel.offset_left", "lbs", 0, "Minus engine 1's fuel used at its last start (fuel.nas)");
        _fgOffsetRight = Context.DefineVar("systems.fuel.offset_right", "lbs", 0, "Minus engine 2's fuel used at its last start (fuel.nas)");
        _fgCtrCmd = Context.DefineVar("systems.fuel.ctr_pump_cmd_on_eng_start", "bool", 0, "Centre pumps commanded on for 2 min after an engine start (fuel.nas)");
        _fgFailL1 = Context.DefineVar("systems.failures.fuel.left_tank_pump_1", "bool", 0);
        _fgFailL2 = Context.DefineVar("systems.failures.fuel.left_tank_pump_2", "bool", 0);
        _fgFailCtr1 = Context.DefineVar("systems.failures.fuel.center_tank_pump_1", "bool", 0);
        _fgFailCtr2 = Context.DefineVar("systems.failures.fuel.center_tank_pump_2", "bool", 0);
        _fgFailR1 = Context.DefineVar("systems.failures.fuel.right_tank_pump_1", "bool", 0);
        _fgFailR2 = Context.DefineVar("systems.failures.fuel.right_tank_pump_2", "bool", 0);
        for (int i = 0; i < PipeTanks.Length; i++)
        {
            _pipeContents[i] = Context.DefineVar($"fdm.propulsion.tank.{PipeTanks[i]}.contents_lbs", "lbs", PipeCapacityLb,
                "Fuel in FlightGear's engine/APU pipe tank (imported graph): filled at the graph's flow, drained by the engine");
            _pipeFlow[i] = Context.GetVar($"fdm.propulsion.tank.{PipeTanks[i]}.external_flow_rate_pps");
        }
        // No refuelling panel yet: the refuel inputs of the graph stay at FlightGear's idle values.
        Context.DefineVar("systems.fuel.refuel.refuelling", "bool", 0, "Refuelling in progress (none in flight)");
        Context.DefineVar("systems.fuel.refuel.left_valve", "bool", 0);
        Context.DefineVar("systems.fuel.refuel.center_valve", "bool", 0);
        Context.DefineVar("systems.fuel.refuel.right_valve", "bool", 0);
    }

    public override void OnStart()
    {
        for (int i = 0; i < 5; i++)
        {
            _capacity[i] = Context.GetVar($"fuel.{TankNames[i]}.capacity_kg").Value;
            _unusable[i] = Context.GetVar($"fuel.{TankNames[i]}.unusable_kg").Value;
        }
        OnReset();
    }

    public override void OnReset()
    {
        _startTimer = _centreLowTimer = 0;
        _transferLatched = false;
        _wasRunning1 = _wasRunning2 = true;
        _starting1 = _starting2 = false;
        _usedTotal1 = _usedTotal2 = _usedOffset1 = _usedOffset2 = 0;
        _lastInner[0] = _lastInner[1] = double.NaN;
        _innerFull[0] = _innerFull[1] = false;
        _xferValveL.Value = _xferValveR.Value = 0;
        _xfeedValve.Value = _xfeedSwitch.AsBool ? 1 : 0;
        // The pipes of a new flight are primed: fuel stays in the lines between flights (JSBSim's FDM file starts them
        // empty, which only FlightGear's own start sequence refills).
        for (int i = 0; i < _pipeLb.Length; i++)
            _pipeContents[i].Value = _pipeLb[i] = PipeCapacityLb;
    }

    public override void OnSimulate(double dt)
    {
        double innerL = _tank[LeftInner].Value, innerR = _tank[RightInner].Value;

        // A refuel (the load sheet or the instructor adding fuel) re-closes the transfer valves.
        if ((innerL > _lastInner[0] + RefuelDetectKg) || (innerR > _lastInner[1] + RefuelDetectKg))
        {
            _transferLatched = false;
            _xferValveL.Value = _xferValveR.Value = 0;
        }

        Engines(dt);
        CentrePumps(dt, innerL, innerR);
        _runL1.AsBool = _swL1.AsBool && !_failL1.AsBool;
        _runL2.AsBool = _swL2.AsBool && !_failL2.AsBool;
        _runR1.AsBool = _swR1.AsBool && !_failR1.AsBool;
        _runR2.AsBool = _swR2.AsBool && !_failR2.AsBool;
        _xfeedValve.Value = Travel(_xfeedValve.Value, _xfeedSwitch.AsBool ? 1 : 0, CrossfeedValveSeconds, dt);

        // Outer-to-inner transfer: latched open by the first inner tank at the low level.
        if (innerL <= InnerLowLevelKg || innerR <= InnerLowLevelKg)
            _transferLatched = true;
        _xferOpen.AsBool = _transferLatched;
        _xferValveL.Value = Travel(_xferValveL.Value, _transferLatched ? 1 : 0, TransferValveSeconds, dt);
        _xferValveR.Value = Travel(_xferValveR.Value, _transferLatched ? 1 : 0, TransferValveSeconds, dt);
        Transfer(LeftOuter, LeftInner, _xferValveL.Value, dt);
        Transfer(RightOuter, RightInner, _xferValveR.Value, dt);
        _lastInner[0] = _tank[LeftInner].Value;
        _lastInner[1] = _tank[RightInner].Value;

        double leftWing = _tank[LeftOuter].Value + _tank[LeftInner].Value;
        double rightWing = _tank[RightOuter].Value + _tank[RightInner].Value;
        _modeFault.AsBool = _modeSel.AsBool && _tank[Centre].Value >= 250 && (leftWing < 5000 || rightWing < 5000);
        _imbalanceWarning.AsBool = _imbalanceInner.AsBool || _imbalanceOuter.AsBool;
        Pipes(dt);
        PublishGraphInputs();
    }

    /// <summary>
    /// FlightGear's pipe tanks as JSBSim's FGTank integrates them: the graph's external flow in, the consumer's fuel flow out,
    /// within 0 … 10 lb. Engine 1 draws from tank 6, engine 2 from tank 7; the APU (tank 8) has no consumer until it is
    /// modelled (P1.2).
    /// </summary>
    private void Pipes(double dt)
    {
        for (int i = 0; i < _pipeLb.Length; i++)
        {
            double burnLbPerSecond = i switch
            {
                0 => Math.Max(0, _ff1.Value) * LbPerKg / 3600,
                1 => Math.Max(0, _ff2.Value) * LbPerKg / 3600,
                _ => 0,
            };
            _pipeLb[i] = Math.Clamp(_pipeLb[i] + (_pipeFlow[i].Value - burnLbPerSecond) * dt, 0, PipeCapacityLb);
            _pipeContents[i].Value = _pipeLb[i];
        }
    }

    /// <summary>Fuel used per engine, the FU reset at each engine start and the 2-minute centre pump command.</summary>
    private void Engines(double dt)
    {
        _usedTotal1 += Math.Max(0, _ff1.Value) / 3600 * dt;
        _usedTotal2 += Math.Max(0, _ff2.Value) / 3600 * dt;
        // A start: the starter engages on an engine that is not running (the FU resets, as fuel.nas did when FlightGear's
        // engine reached STARTING); the start completes when it then reaches RUNNING. A placement that sets the engines
        // running has no starter phase and starts no timer.
        bool run1 = _running1.AsBool, run2 = _running2.AsBool;
        if (!run1 && _starter1.AsBool && !_starting1)
        {
            _starting1 = true;
            _usedOffset1 = _usedTotal1;
        }
        if (!run2 && _starter2.AsBool && !_starting2)
        {
            _starting2 = true;
            _usedOffset2 = _usedTotal2;
        }
        if ((run1 && !_wasRunning1 && _starting1) || (run2 && !_wasRunning2 && _starting2))
            _startTimer = EngineStartRunSeconds;
        if (run1)
            _starting1 = false;
        if (run2)
            _starting2 = false;
        _wasRunning1 = run1;
        _wasRunning2 = run2;
        _startTimer = Math.Max(0, _startTimer - dt);
        _used1.Value = _usedTotal1 - _usedOffset1;
        _used2.Value = _usedTotal2 - _usedOffset2;
    }

    /// <summary>The centre tank pumps: MAN by their pushbuttons, AUTO by the slats, the inner tanks and the low level.</summary>
    private void CentrePumps(double dt, double innerL, double innerR)
    {
        _centreLowTimer = _tank[Centre].Value <= CentreLowLevelKg ? _centreLowTimer + dt : 0;
        bool lowStop = _centreLowTimer >= CentreLowStopSeconds;
        bool slatsOut = Math.Max(_slatL.Value, _slatR.Value) >= SlatsExtendedDeg;
        _innerFull[0] = Full(_innerFull[0], innerL, _capacity[LeftInner]);
        _innerFull[1] = Full(_innerFull[1], innerR, _capacity[RightInner]);
        bool startCheck = _startTimer > 0;
        bool auto1 = !lowStop && (startCheck || (!slatsOut && !_innerFull[0]));
        bool auto2 = !lowStop && (startCheck || (!slatsOut && !_innerFull[1]));
        bool manual = !_modeSel.AsBool;
        _ctrPumpsAuto.AsBool = !manual && (auto1 || auto2);
        _runCtr1.AsBool = _swCtr1.AsBool && !_failCtr1.AsBool && (manual || auto1);
        _runCtr2.AsBool = _swCtr2.AsBool && !_failCtr2.AsBool && (manual || auto2);
    }

    /// <summary>Inner tank "full" latch: set at 99.9 % of capacity, cleared once 500 kg have been used.</summary>
    private static bool Full(bool latched, double kg, double capacity) =>
        kg >= InnerFullFraction * capacity || (latched && kg > capacity - InnerFullRestartKg);

    private void Transfer(int outer, int inner, double valve, double dt)
    {
        if (valve <= 0)
            return;
        double available = _tank[outer].Value - _unusable[outer];
        double room = _capacity[inner] - _tank[inner].Value;
        double kg = Math.Min(TransferKgPerSecond * valve * dt, Math.Min(available, room));
        if (kg <= 0)
            return;
        _tank[outer].Value -= kg;
        _tank[inner].Value += kg;
    }

    private static double Travel(double position, double target, double seconds, double dt)
    {
        double step = dt / seconds;
        return Math.Abs(target - position) <= step ? target : position + Math.Sign(target - position) * step;
    }

    private void PublishGraphInputs()
    {
        for (int i = 0; i < 5; i++)
        {
            double kg = _tank[i].Value;
            _levelKg[i].Value = kg;
            _levelGal[i].Value = kg / KgPerUsGallon;
            _unusableGal[i].Value = _unusable[i] / KgPerUsGallon;
        }
        _capacityGal2.Value = _capacity[LeftInner] / KgPerUsGallon;
        _capacityGal4.Value = _capacity[RightInner] / KgPerUsGallon;
        _levelNorm2.Value = _tank[LeftInner].Value / _capacity[LeftInner];
        _levelNorm4.Value = _tank[RightInner].Value / _capacity[RightInner];
        _pctFull1.Value = 100 * _tank[LeftOuter].Value / _capacity[LeftOuter];
        _pctFull5.Value = 100 * _tank[RightOuter].Value / _capacity[RightOuter];
        _contentsLbs2.Value = _tank[LeftInner].Value * LbPerKg;
        _contentsLbs3.Value = _tank[Centre].Value * LbPerKg;
        _contentsLbs4.Value = _tank[RightInner].Value * LbPerKg;
        _fgUsed1.Value = _usedTotal1 * LbPerKg;
        _fgUsed2.Value = _usedTotal2 * LbPerKg;
        _fgOffsetLeft.Value = -_usedOffset1 * LbPerKg;
        _fgOffsetRight.Value = -_usedOffset2 * LbPerKg;
        _fgCtrCmd.AsBool = _startTimer > 0;
        _fgFailL1.AsBool = _failL1.AsBool;
        _fgFailL2.AsBool = _failL2.AsBool;
        _fgFailCtr1.AsBool = _failCtr1.AsBool;
        _fgFailCtr2.AsBool = _failCtr2.AsBool;
        _fgFailR1.AsBool = _failR1.AsBool;
        _fgFailR2.AsBool = _failR2.AsBool;
    }

    private VarRef Switch(string name, double initial, string description) =>
        Context.DefineVar($"controls.fuel.switches.{name}", "bool", initial, description);

    private VarRef Failure(string item) =>
        Context.DefineVar($"failures.fuel.{item}.fail", "bool", 0, $"Fuel {item.Replace('_', ' ')} failed (no pressure)");
}
