using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Auxiliary;
using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.Initialization;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Propulsion;

/// <summary>Operating state of a <see cref="TurboshaftComponent"/> (<c>engines.N.state</c>, same numbering as the turbofan).</summary>
public enum TurboshaftState
{
    Off = 0,
    Cranking = 1,
    Starting = 2,
    Running = 3,
    Shutdown = 4,
    FlameOut = 5,
    Windmilling = 6,
    Relight = 7,
}

/// <summary>
/// Single-shaft, constant-speed turboprop core (Allison T56): one rotor geared to the propeller (13 820 rpm,
/// 13.54 : 1 → 1 020 propeller rpm), so the rotor speed is held by the propeller governor in the flight range and
/// by the fuel governor in the ground (beta) range, and the power lever sets the turbine inlet temperature.
/// <para>
/// Power comes from a one-dimensional Brayton cycle at the current rotor speed and inlet conditions: compressor
/// pressure ratio and corrected flow scale with the corrected speed, the combustor raises the gas to the
/// scheduled TIT (fuel flow from the energy balance), the turbine expands to the exhaust, whose remaining
/// pressure gives the residual jet thrust. The core flow is calibrated at load so that the rated shaft power and
/// jet thrust come out at the rated TIT (SL static ISA); lapse with altitude, temperature and ram, specific fuel
/// consumption and the power absorbed by an unlit, windmilling compressor all follow from the same cycle
/// (Saravanamuttoo et al., <i>Gas Turbine Theory</i>, ch. 2–3; Walsh &amp; Fletcher, <i>Gas Turbine Performance</i>).
/// </para>
/// <para>
/// Controls (P-3/C-130 NATOPS logic): power lever as a coordinator angle — 0° maximum reverse, ground idle,
/// flight idle (gate) at 34°, take-off at 90° — with the flight range on <c>throttleVar</c> and the ground range
/// on <c>reverserVar</c> (on the ground only; idle on the ground is ground idle). Condition lever FEATHER /
/// GROUND STOP / RUN / AIR START. Start button with starter cut-out, ignition and fuel at 16 %, start TIT limiting
/// below 94 %. Negative torque sensing drives the blades towards feather while the propeller drives the engine,
/// the safety coupling decouples it beyond its limit, and autofeather feathers an engine that loses power with
/// the levers advanced. Values per type are documented in the aircraft package.
/// </para>
/// </summary>
public sealed class TurboshaftComponent : FlightComponent, ITrimmablePropulsion, IStartableEngine
{
    private const double CpAir = 1005, GammaAir = 1.4, CpGas = 1148, GammaGas = 1.333;
    private const double KAir = (GammaAir - 1) / GammaAir, KGas = (GammaGas - 1) / GammaGas;
    private const double CelsiusOffset = 273.15;

    private readonly TurboshaftDefinition _def;
    private readonly Vec3d _position, _direction;
    private readonly LookupTable1D _titSchedule, _betaSchedule;
    private readonly double _ratedOmega, _propRatedRpm;
    private double _flowRef = 1;           // kg/s at SL static, 100 %
    private double _nozzleRef = 1.05;      // exhaust total / ambient static pressure at the rating point

    private VariableBus _bus = null!;
    private PropellerShaft.DriverHandles _shaft;
    private VarHandle _throttle, _reverser, _condition, _start, _lowRpm, _autofeather, _ground, _feed;
    private VarHandle _outState, _outRunning, _outRpm, _outRpmPct, _outShp, _outEshp, _outTorquePct, _outTorque, _outTit,
        _outTitRedline, _outTitExceed, _outFf, _outThrust, _outJet, _outPla, _outStarter, _outIgnition, _outNts, _outDecoupled,
        _outFeatherCmd, _outStarved;
    private bool _inputsResolved;

    private TurboshaftState _state = TurboshaftState.Running;
    private EngineFailures _failures;
    private double _tit;                   // true TIT, K (lit) — follows the command at the slew limits
    private double _titIndicated = double.NaN;
    private double _governorIntegral;
    private double _shaftPower, _fuelFlow, _jetThrust, _shaftTorque;
    private double _lightOffTimer, _groundTimer = 10, _airTimer; // placed on the ground: ground idle at once
    private bool _starter, _ignition, _nts, _decoupled, _autofeathered, _autofeatherArmed, _starved, _feathering;
    private double _timeAboveContinuous, _timeAboveMilitary;
    private double _pla;
    private double _startTit, _lastRpmPct = double.NaN;
    private double _decoupleTimer, _dt;
    private const double DecouplePersistence = 0.25; // s [est]

    public TurboshaftComponent(TurboshaftDefinition def) : base(def.Name)
    {
        ArgumentNullException.ThrowIfNull(def);
        _def = def;
        _position = Vec(def.Position);
        _direction = Vec(def.Direction).Normalized();
        _titSchedule = Table(def.TitSchedule, "titSchedule");
        _betaSchedule = Table(def.BetaSchedule, "betaSchedule");
        _ratedOmega = def.RatedRpm * Units.RpmToRadPerSec;
        _propRatedRpm = def.RatedRpm / def.GearRatio;
        _tit = def.TitSchedule[0][1] + CelsiusOffset;
        Calibrate();
    }

    private LookupTable1D Table(List<double[]> rows, string what) => rows is { Count: >= 2 }
        ? new LookupTable1D(rows.Select(r => r[0]).ToArray(), rows.Select(r => r[1]).ToArray())
        : throw new Packages.PackageException($"propulsion.turboshaft '{Name}': {what} needs at least two points.");

    public TurboshaftDefinition Definition => _def;
    public TurboshaftState State => _state;

    /// <summary>Shaft power delivered to the propeller, hp.</summary>
    public double ShaftHorsepower => _shaftPower * Units.WattsToHorsepower;

    /// <summary>Residual jet thrust, N.</summary>
    public double JetThrust => _jetThrust;

    /// <summary>Indicated turbine inlet temperature, °C.</summary>
    public double Tit => _titIndicated;

    /// <summary>Core mass flow at the rating point (calibrated), kg/s.</summary>
    public double RatedAirflow => _flowRef;

    public override double FuelFlow => _fuelFlow;

    public bool IsLit => _state is TurboshaftState.Running or TurboshaftState.Starting or TurboshaftState.Relight;

    /// <inheritdoc/>
    public bool HoldSteadyState { get; set; }

    /// <inheritdoc/>
    public VarHandle ThrottleHandle => _throttle;

    // The rotor's angular momentum is carried by the propeller (its inertia is reflected to the shaft there).

    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        int n = _def.Index;
        double reflected = _def.RotorInertia * _def.GearRatio * _def.GearRatio;
        _shaft = PropellerShaft.RegisterDriver(bus, n, Name, _propRatedRpm, reflected);
        _throttle = bus.Register(_def.ThrottleVar, "ratio");
        _reverser = Optional(_def.ReverserVar, "ratio", 0);
        _condition = Optional(_def.ConditionVar, "enum", 2);
        _start = Optional(_def.StartVar, "bool", 0);
        _lowRpm = Optional(_def.LowRpmVar, "bool", 0);
        _autofeather = Optional(_def.AutofeatherVar, "bool", 0);
        _ground = VarHandle.Invalid;

        string p = $"engines.{n}.";
        _feed = bus.Register(p + "fuel_feed", "bool", 1);
        _failures.Bind(bus, n, Name);
        _outState = bus.Register(p + "state", "enum", (double)_state, Name,
            "0 off, 1 cranking, 2 starting, 3 running, 4 shutdown, 5 flame-out, 6 windmilling, 7 relight");
        _outRunning = bus.Register(p + "running", "bool", 1, Name, "Combustion at or above the running speed");
        _outRpm = bus.Register(p + "rpm", "rpm", _def.RatedRpm, Name, "Engine (rotor) speed");
        _outRpmPct = bus.Register(p + "rpm_pct", "%", 100, Name, "Engine speed, % of rated (the T56 single spool)");
        _outShp = bus.Register(p + "shp", "hp", 0, Name, "Shaft horsepower at the propeller shaft (torquemeter)");
        _outEshp = bus.Register(p + "eshp", "hp", 0, Name, "Equivalent shaft horsepower (SHP + jet thrust at 2.5 lbf/hp static)");
        _outTorquePct = bus.Register(p + "torque_pct", "%", 0, Name, "Shaft torque, % of the rated (take-off) torque");
        _outTorque = bus.Register(p + "torque_nm", "N·m", 0, Name, "Shaft torque at the propeller");
        _outTit = bus.Register(p + "tit_c", "°C", 15, Name, "Indicated turbine inlet temperature");
        _outTitRedline = bus.Register(p + "tit_redline_c", "°C", _def.TitTakeoffLimit, Name, "Applicable TIT limit");
        _outTitExceed = bus.Register(p + "tit_exceedance", "bool", 0, Name);
        _outFf = bus.Register(p + "ff_kgph", "kg/h", 0, Name);
        _outThrust = bus.Register(p + "thrust_n", "N", 0, Name, "Propeller + residual jet thrust");
        _outJet = bus.Register(p + "jet_thrust_n", "N", 0, Name);
        _outPla = bus.Register(p + "pla_deg", "deg", _def.FlightIdleCoordinator, Name, "Power lever (coordinator) angle");
        _outStarter = bus.Register(p + "starter", "bool", 0, Name);
        _outIgnition = bus.Register(p + "ignition", "bool", 0, Name);
        _outNts = bus.Register(p + "nts", "bool", 0, Name, "Negative torque sensing active");
        _outDecoupled = bus.Register(p + "decoupled", "bool", 0, Name, "Reduction-gear safety coupling disengaged");
        _outFeatherCmd = bus.Register(p + "feather_cmd", "bool", 0, Name, "Feathering commanded (condition lever, autofeather)");
        _outStarved = bus.Register(p + "starved", "bool", 0, Name);
    }

    private VarHandle Optional(string name, string unit, double initial) =>
        string.IsNullOrEmpty(name) ? VarHandle.Invalid : _bus.Register(name, unit, initial);

    private void ResolveInputs()
    {
        _ground = string.IsNullOrEmpty(_def.GroundVar)
            ? VarHandle.Invalid
            : _bus.TryResolve(_def.GroundVar, out var h) ? h
            : throw new Packages.PackageException($"{Name}: engine input variable '{_def.GroundVar}' does not exist.");
        _inputsResolved = true;
    }

    // ------------------------------------------------------------------ initial conditions

    /// <inheritdoc/>
    public override void Reset()
    {
        _state = TurboshaftState.Running;
        _tit = _def.TitSchedule[0][1] + CelsiusOffset;
        _titIndicated = double.NaN;
        _governorIntegral = 0;
        _shaftPower = _fuelFlow = _jetThrust = _shaftTorque = 0;
        _lightOffTimer = _airTimer = 0;
        _groundTimer = 10;
        _starter = _ignition = _nts = _decoupled = _autofeathered = _autofeatherArmed = _starved = _feathering = false;
        _timeAboveContinuous = _timeAboveMilitary = 0;
        _pla = _startTit = 0;
        _lastRpmPct = double.NaN;
        _decoupleTimer = _dt = 0;
    }

    /// <inheritdoc/>
    public void StartRunning()
    {
        _state = TurboshaftState.Running;
        _decoupled = _nts = _autofeathered = _starved = _feathering = false;
        _titIndicated = double.NaN;
        _governorIntegral = 0;
        if (_bus is null)
            return;
        if (_condition.IsValid) _bus[_condition] = 2;
        if (_start.IsValid) _bus[_start] = 0;
    }

    /// <inheritdoc/>
    public void SetColdAndDark()
    {
        _state = TurboshaftState.Off;
        _shaftPower = _fuelFlow = _jetThrust = _shaftTorque = 0;
        _titIndicated = double.NaN;
        _starter = _ignition = _nts = _decoupled = _autofeathered = _feathering = false;
        if (_bus is null)
            return;
        if (_condition.IsValid) _bus[_condition] = 1; // GROUND STOP
        if (_start.IsValid) _bus[_start] = 0;
        if (_throttle.IsValid) _bus[_throttle] = 0;
        _bus[_shaft.Torque] = 0;
    }

    /// <inheritdoc/>
    public override void Repair()
    {
        _decoupled = false;
        _autofeathered = false;
        _failures.Repair();
    }

    // ------------------------------------------------------------------ simulation

    public override void PreStep(StepContext env, in RigidBodyState state)
    {
        if (!_inputsResolved)
            ResolveInputs();
        double dt = env.Dt;
        _dt = dt;
        var air = env.Air;
        double oat = air.Temperature - CelsiusOffset;
        if (double.IsNaN(_titIndicated))
        {
            _tit = IsLit ? (_titSchedule.Evaluate(_def.FlightIdleCoordinator) + CelsiusOffset) : air.Temperature;
            _titIndicated = _tit - CelsiusOffset;
        }
        bool hold = HoldSteadyState;
        _bus[_shaft.HoldSteady] = hold ? 1 : 0;

        bool onGround = _ground.IsValid && _bus[_ground] >= 0.5;
        // Weight-on-wheels debounce: a touchdown arms the ground range after 0.5 s; a bounce shorter than 1 s does not disarm it.
        _airTimer = onGround ? 0 : _airTimer + dt;
        _groundTimer = onGround ? _groundTimer + dt : _airTimer > 1.0 ? 0 : _groundTimer;
        int condition = _condition.IsValid ? (int)Math.Round(Math.Clamp(_bus[_condition], 0, 3)) : 2;
        bool fuelLever = condition >= 2;                      // RUN or AIR START
        bool fed = env.FuelAvailable && _bus[_feed] >= 0.5;
        _starved = fuelLever && !fed;
        // Failures (research 14 A1 §3.3): a seized core releases the reduction-gear safety coupling (the propeller is
        // free and the protection feathers it); a flame-out failure starves the combustion.
        bool seized = _failures.Seized;
        if (seized)
            _decoupled = true;
        bool combustible = fed && !seized && !_failures.Flameout;

        // Power lever → coordinator angle (flight idle gate in the air).
        double thr = Math.Clamp(_bus[_throttle], 0, 1);
        double rev = _reverser.IsValid ? Math.Clamp(_bus[_reverser], 0, 1) : 0;
        if (thr < 0.01 && _groundTimer > 0.5)
            _pla = _def.GroundIdleCoordinator * (1 - rev);
        else
            _pla = _def.FlightIdleCoordinator + (_def.TakeoffCoordinator - _def.FlightIdleCoordinator) * thr;
        bool flightRange = _pla >= _def.FlightIdleCoordinator - 1e-9;

        // Rotor speed from the propeller shaft (hold: the governed speed the propeller is about to hold).
        double propRpm = _bus[_shaft.PropRpm];
        double rpmPct = _decoupled ? 0 : propRpm * _def.GearRatio / _def.RatedRpm * 100;
        double setPct = flightRange ? 100 : _lowRpm.IsValid && _bus[_lowRpm] >= 0.5 ? _def.LowRpm : _def.GroundRpm;
        if (hold && IsLit)
            rpmPct = setPct;

        var previous = _state;
        UpdateStartAndState(condition, fuelLever, combustible, onGround, env.AltitudeMsl, rpmPct, dt);
        if (previous != _state && _state is TurboshaftState.Starting or TurboshaftState.Relight)
            _startTit = air.Temperature + 400;   // light-off

        // Fuel control: TIT command.
        double titLimit = (rpmPct < _def.RunningRpm ? _def.TitStartLimit : _def.TitTakeoffLimit) + CelsiusOffset;
        if (IsLit)
        {
            double command;
            if (_state != TurboshaftState.Running)
            {
                // Start fuel schedule: the acceleration limiter trims fuel so the rotor gains StartAcceleration %/s,
                // never above the start TIT (and the start-limiting datum below).
                double rate = dt > 0 && !double.IsNaN(_lastRpmPct) ? (rpmPct - _lastRpmPct) / dt : 0;
                _startTit = Math.Clamp(_startTit + _def.StartAccelerationGain * (_def.StartAcceleration - rate) * dt,
                    air.Temperature + 100, _def.StartTit + CelsiusOffset);
                command = _startTit;
            }
            else
            {
                double error = setPct - rpmPct;        // underspeed positive
                if (!hold)
                    _governorIntegral = Math.Clamp(_governorIntegral + error * dt, -10, 10);
                double governor = _titSchedule.Evaluate(_def.FlightIdleCoordinator) + CelsiusOffset
                                  + _def.FuelGovernorGain * error + _def.FuelGovernorIntegral * _governorIntegral;
                double scheduled = _titSchedule.Evaluate(Math.Max(_pla, _def.FlightIdleCoordinator)) + CelsiusOffset;
                if (flightRange)
                    command = rpmPct < _def.MinimumGoverningRpm ? Math.Max(scheduled, governor) : scheduled;
                else
                    command = governor;
                if (rpmPct > _def.ToppingRpm)
                    command -= 20 * _def.FuelGovernorGain * (rpmPct - _def.ToppingRpm);
            }
            command = Math.Min(command, titLimit);
            double floor = air.Temperature + 50;
            command = Math.Max(command, floor);
            _tit = hold ? command : command > _tit
                ? Math.Min(command, _tit + _def.TitRiseRate * dt)
                : Math.Max(command, _tit - _def.TitFallRate * dt);
        }

        // Cycle at this speed and TIT.
        double tas = env.TrueAirspeed;
        double mach = env.AirData.Mach;
        Cycle(rpmPct / 100, air, mach, tas, IsLit ? _tit : double.NaN, out double enginePower, out double fuel, out double jet, out double t3);
        if (!IsLit)
            _tit = t3;
        _fuelFlow = IsLit ? fuel : 0;
        _jetThrust = jet;

        // Engine shaft torque (plus the starter) through the reduction gear to the propeller shaft.
        double omegaEngine = Math.Max(rpmPct / 100 * _ratedOmega, 0.02 * _ratedOmega);
        // Partial power loss: the fraction of the shaft power the damaged engine no longer delivers.
        if (enginePower > 0)
            enginePower *= 1 - _failures.ThrustLoss;
        double net = enginePower - GearboxLoss(enginePower, rpmPct / 100);
        double starterTorque = _starter ? _def.StarterTorque * Math.Max(0, 1 - rpmPct / _def.StarterFreeRpm) : 0;
        double engineTorque = net / omegaEngine + starterTorque;
        _shaftTorque = _decoupled ? 0 : engineTorque * _def.GearRatio;
        _shaftPower = _decoupled ? 0 : net;
        _bus[_shaft.Torque] = _shaftTorque;
        _bus[_shaft.Inertia] = _decoupled ? 0 : _def.RotorInertia * _def.GearRatio * _def.GearRatio;

        UpdateProtection(onGround, rpmPct, net);

        // Propeller commands: governing in the flight range, beta in the ground range, feather when asked.
        bool feather = condition == 0 || _autofeathered || _nts;
        _feathering = condition == 0 || _autofeathered;
        PropellerMode mode = feather ? PropellerMode.Feather : flightRange || condition == 3 ? PropellerMode.Governing : PropellerMode.Beta;
        _bus[_shaft.Mode] = (double)mode;
        _bus[_shaft.RpmCommand] = setPct / 100 * _propRatedRpm;
        _bus[_shaft.BetaCommand] = _betaSchedule.Evaluate(Math.Min(_pla, _def.FlightIdleCoordinator));

        // Thermocouple lag; time at the higher ratings.
        double fireRise = _failures.Fire && IsLit ? _def.FireTitRise : 0;
        _titIndicated = hold ? _tit - CelsiusOffset + fireRise : MathUtil.FirstOrderLag(_titIndicated, _tit - CelsiusOffset + fireRise, _def.IndicatedTitTau, dt);
        if (!IsLit && _titIndicated < oat)
            _titIndicated = oat;
        _bus[_outFf] = _fuelFlow * 3600;
        _lastRpmPct = rpmPct;
    }

    private double GearboxLoss(double power, double n) =>
        n <= 0 ? 0 : _def.GearboxLossHp * Units.HorsepowerToWatts * n + _def.GearboxLossFraction * Math.Abs(power);

    /// <summary>Start logic and combustion state transitions.</summary>
    private void UpdateStartAndState(int condition, bool fuelLever, bool fed, bool onGround, double altitude, double rpmPct, double dt)
    {
        // Start button: held in by its solenoid until starter cut-out.
        bool button = _start.IsValid && _bus[_start] >= 0.5;
        if (button && (rpmPct >= _def.StarterCutoutRpm || _state == TurboshaftState.Running))
        {
            _bus[_start] = 0;
            button = false;
        }
        _starter = button && !_decoupled;
        bool airStart = condition == 3;
        _ignition = (_starter || airStart || _state is TurboshaftState.Starting or TurboshaftState.Relight)
                    && rpmPct >= _def.IgnitionRpm && rpmPct < _def.IgnitionOffRpm && fuelLever;

        switch (_state)
        {
            case TurboshaftState.Running:
            case TurboshaftState.Starting:
            case TurboshaftState.Relight:
                if (!fuelLever || _autofeathered)
                    _state = TurboshaftState.Shutdown;
                else if (!fed)
                    _state = TurboshaftState.FlameOut;
                else if (_state != TurboshaftState.Running && rpmPct >= _def.RunningRpm)
                    _state = TurboshaftState.Running;
                else if (rpmPct < 0.5 * _def.IgnitionRpm)
                    _state = TurboshaftState.FlameOut;   // rotor stalled below self-sustaining speed
                return;
        }

        bool envelope = onGround || altitude <= _def.AirStartMaxAltitude;
        if (fuelLever && fed && _ignition && envelope && !_decoupled)
        {
            _lightOffTimer += dt;
            if (_lightOffTimer >= _def.LightOffDelay)
            {
                _state = onGround ? TurboshaftState.Starting : TurboshaftState.Relight;
                _lightOffTimer = 0;
                return;
            }
        }
        else
        {
            _lightOffTimer = 0;
        }

        if (_starter)
            _state = TurboshaftState.Cranking;
        else if (_state == TurboshaftState.FlameOut && fuelLever)
            _state = TurboshaftState.FlameOut;
        else if (!onGround && rpmPct > 5)
            _state = TurboshaftState.Windmilling;
        else if (rpmPct > 1)
            _state = TurboshaftState.Shutdown;
        else
            _state = TurboshaftState.Off;
    }

    /// <summary>Negative torque sensing, safety coupling and autofeather.</summary>
    private void UpdateProtection(bool onGround, double rpmPct, double netPower)
    {
        double hp = netPower * Units.WattsToHorsepower;
        // NTS (cammed out in the ground range on the real system; here inactive on the ground and when feathered).
        bool ntsAllowed = !onGround && rpmPct > 20 && !_decoupled;
        if (!ntsAllowed)
            _nts = false;
        else if (hp < -_def.NtsHp)
            _nts = true;
        else if (hp > -0.3 * _def.NtsHp)
            _nts = false;
        // The safety coupling releases on a sustained (not a momentary) torque reversal beyond its setting.
        _decoupleTimer = hp < -_def.DecoupleHp && rpmPct > 50 ? _decoupleTimer + _dt : 0;
        if (_decoupleTimer > DecouplePersistence)
            _decoupled = true;

        // Autofeather: the switch and a power lever above the arming angle prime it; it arms once the engine has
        // delivered power above the trigger, so advancing the levers from idle never fires it.
        bool primed = _autofeather.IsValid && _bus[_autofeather] >= 0.5 && _pla >= _def.AutofeatherCoordinator;
        if (!primed)
            _autofeatherArmed = false;
        else if (hp > 2 * _def.AutofeatherHp)
            _autofeatherArmed = true;
        if (_autofeatherArmed && _state == TurboshaftState.Running && hp < _def.AutofeatherHp && rpmPct > 50)
            _autofeathered = true;
        if (_autofeathered && _condition.IsValid && _bus[_condition] < 0.5)
            _autofeathered = false; // the crew has taken it over with the condition lever (FEATHER)
    }

    /// <summary>
    /// Brayton cycle at relative speed <paramref name="n"/>: net shaft power at the engine shaft (W, accessory
    /// load removed), fuel flow (kg/s) and net residual jet thrust (N); TIT in K or NaN when unlit.
    /// </summary>
    private void Cycle(double n, in AtmosphereSample air, double mach, double tas, double tit,
        out double power, out double fuel, out double jet, out double t3)
    {
        double t2 = air.Temperature * (1 + 0.2 * mach * mach);
        double p2 = air.Pressure * Math.Pow(1 + 0.2 * mach * mach, 3.5) * (mach > 0.01 ? _def.RamRecovery : 1);
        CycleCore(n, t2, p2, air.Pressure, tas, tit, _flowRef, _nozzleRef, out power, out fuel, out jet, out t3);
        power -= _def.AccessoryHp * Units.HorsepowerToWatts * n * n;
    }

    private void CycleCore(double n, double t2, double p2, double p0, double v0, double tit, double flowRef, double nozzleRef,
        out double power, out double fuel, out double jet, out double t3)
    {
        n = Math.Max(n, 0);
        double theta = t2 / StandardAtmosphere.SeaLevelTemperature;
        double delta = p2 / StandardAtmosphere.SeaLevelPressure;
        double nc = n / Math.Sqrt(theta);
        double flow = flowRef * delta / Math.Sqrt(theta) * Math.Pow(nc, _def.FlowSpeedExponent);
        double pr = 1 + (_def.PressureRatio - 1) * Math.Pow(nc, _def.PressureSpeedExponent);
        // Component efficiencies fall away from the design corrected speed (incidence losses).
        double offDesign = 1 - _def.OffDesignLoss * (1 - nc) * (1 - nc);
        double etaC = _def.CompressorEfficiency * offDesign, etaT = _def.TurbineEfficiency * offDesign;
        t3 = t2 * (1 + (Math.Pow(pr, KAir) - 1) / etaC);
        double workCompressor = CpAir * (t3 - t2);
        double t4 = double.IsNaN(tit) ? t3 : Math.Max(tit, t3);
        double f = double.IsNaN(tit) ? 0 : Math.Max(0, CpGas * (t4 - t3) / (_def.BurnerEfficiency * _def.FuelHeatingValue - CpGas * t4));
        double p4 = p2 * pr * (1 - _def.BurnerPressureLoss * n * n);
        double p5 = p0 * (1 + (nozzleRef - 1) * n * n);
        double expansion = p4 / p5;
        double workTurbine = expansion >= 1
            ? CpGas * etaT * t4 * (1 - Math.Pow(expansion, -KGas))
            : -CpGas * t4 * (Math.Pow(1 / expansion, KGas) - 1) / etaT; // churning below unity
        double t5 = t4 - workTurbine / CpGas;
        double vj = Math.Sqrt(Math.Max(0, 2 * CpGas * t5 * 0.95 * (1 - Math.Pow(p5 / p0, -KGas))));
        power = flow * ((1 + f) * workTurbine - workCompressor);
        fuel = f * flow;
        jet = flow * ((1 + f) * vj - v0);
    }

    /// <summary>Core flow and exhaust pressure at the rating point so the cycle meets the rated SHP and jet thrust.</summary>
    private void Calibrate()
    {
        double t2 = StandardAtmosphere.SeaLevelTemperature, p2 = StandardAtmosphere.SeaLevelPressure;
        double tit = _def.RatedTit + CelsiusOffset;
        double ratedShaft = _def.RatedShaftPower * Units.HorsepowerToWatts;
        double required = ratedShaft + _def.GearboxLossHp * Units.HorsepowerToWatts + _def.AccessoryHp * Units.HorsepowerToWatts;
        required /= 1 - _def.GearboxLossFraction;
        // The jet thrust per unit flow depends only on the exhaust pressure; shaft power per unit flow falls with it.
        double lo = 1.0, hi = 2.0;
        for (int i = 0; i < 60; i++)
        {
            double mid = 0.5 * (lo + hi);
            CycleCore(1, t2, p2, p2, 0, tit, 1, mid, out double specificPower, out _, out double specificJet, out _);
            double flow = required / specificPower;
            if (flow * specificJet < _def.RatedJetThrust) lo = mid; else hi = mid;
        }
        _nozzleRef = 0.5 * (lo + hi);
        CycleCore(1, t2, p2, p2, 0, tit, 1, _nozzleRef, out double sp, out _, out _, out _);
        if (!(sp > 0))
            throw new Packages.PackageException($"propulsion.turboshaft '{Name}': the cycle produces no power at the rating point.");
        _flowRef = required / sp;
    }

    public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage) =>
        loads.AddForceAtPoint(_direction * _jetThrust, ctx.FromCg(_position));

    public override void PostStep(StepContext env, in RigidBodyState state)
    {
        double rpmPct = _decoupled ? 0 : _bus[_shaft.PropRpm] * _def.GearRatio / _def.RatedRpm * 100;
        double tit = _titIndicated;
        _timeAboveContinuous = tit > _def.TitContinuousLimit ? _timeAboveContinuous + env.Dt : 0;
        _timeAboveMilitary = tit > _def.TitMilitaryLimit ? _timeAboveMilitary + env.Dt : 0;
        bool starting = _state is TurboshaftState.Starting or TurboshaftState.Relight or TurboshaftState.Cranking;
        double redline = starting ? _def.TitStartLimit
            : _timeAboveMilitary > 300 ? _def.TitMilitaryLimit
            : _timeAboveContinuous > 1800 ? _def.TitContinuousLimit
            : _def.TitTakeoffLimit;
        double shp = _shaftPower * Units.WattsToHorsepower;
        double ratedTorque = _def.RatedShaftPower * Units.HorsepowerToWatts / (_propRatedRpm * Units.RpmToRadPerSec);
        double propThrust = _bus[_shaft.PropThrust];
        _bus[_outState] = (double)_state;
        _bus[_outRunning] = _state == TurboshaftState.Running ? 1 : 0;
        _bus[_outRpm] = rpmPct / 100 * _def.RatedRpm;
        _bus[_outRpmPct] = rpmPct;
        _bus[_outShp] = shp;
        _bus[_outEshp] = shp + _jetThrust * Units.KgToPounds / Units.StandardGravity / 2.5;
        _bus[_outTorque] = _shaftTorque;
        _bus[_outTorquePct] = _shaftTorque / ratedTorque * 100;
        _bus[_outTit] = tit;
        _bus[_outTitRedline] = redline;
        _bus[_outTitExceed] = tit > redline ? 1 : 0;
        _bus[_outFf] = _fuelFlow * 3600;
        _bus[_outJet] = _jetThrust;
        _bus[_outThrust] = propThrust + _jetThrust;
        _bus[_outPla] = _pla;
        _bus[_outStarter] = _starter ? 1 : 0;
        _bus[_outIgnition] = _ignition ? 1 : 0;
        _bus[_outNts] = _nts ? 1 : 0;
        _bus[_outDecoupled] = _decoupled ? 1 : 0;
        _bus[_outFeatherCmd] = _feathering ? 1 : 0;
        _bus[_outStarved] = _starved ? 1 : 0;
    }
}
