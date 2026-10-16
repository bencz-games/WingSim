using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Auxiliary;
using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.Initialization;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Propulsion;

/// <summary>Operating state of a <see cref="TurbofanComponent"/> (published as <c>engines.N.state</c>).</summary>
public enum TurbofanState
{
    /// <summary>No combustion, rotors stopped (or turning too slowly to matter).</summary>
    Off = 0,

    /// <summary>Starter engaged, no combustion yet (dry motoring / waiting for light-off).</summary>
    Cranking = 1,

    /// <summary>Ground start: lit, accelerating to ground idle.</summary>
    Starting = 2,

    /// <summary>Combustion at or above idle, FADEC governing N1.</summary>
    Running = 3,

    /// <summary>Fuel control at CUTOFF: rotors running down.</summary>
    Shutdown = 4,

    /// <summary>Combustion lost with the fuel control still at RUN (fuel starvation).</summary>
    FlameOut = 5,

    /// <summary>No combustion, rotors kept turning by the ram air.</summary>
    Windmilling = 6,

    /// <summary>In-flight start: lit, accelerating to idle (windmill or starter assisted).</summary>
    Relight = 7,

    /// <summary>Rotors seized (failure): no combustion, the fan disc locked.</summary>
    Seized = 8,
}

/// <summary>Engine start switch positions (737: GND / OFF / CONT / FLT).</summary>
public enum EngineStartSwitch
{
    Ground = 0,
    Off = 1,
    Continuous = 2,
    Flight = 3,
}

/// <summary>FADEC idle setting in use (published as <c>engines.N.idle_mode</c>).</summary>
public enum IdleMode
{
    Ground = 0,
    Flight = 1,
    Approach = 2,
}

/// <summary>
/// High-bypass turbofan at the fidelity level of an engineering simulator's propulsion "deck", with the
/// operating states a pilot sees: off, cranking (starter), light-off, start to idle, running, shutdown,
/// flame-out, windmilling and in-flight relight.
/// <para>
/// Running: the FADEC sets an N1 target between the idle schedule (ground / flight / approach idle) and
/// maximum, and N1 moves towards it under an acceleration schedule that is slow just above idle and fast at
/// high rotor speed (excess-torque shape, cf. JSBSim <c>FGTurbine</c> FGSpoolUp); N2 sits on the working
/// line. Below idle the core speed N2 is the primary state (starter, windmill, light-off acceleration) and
/// the fan follows it. Thrust lapses with density and Mach, fuel flow comes from a TSFC model, EGT is a
/// first-order response with a light-off peak, the reverser is a translating sleeve.
/// </para>
/// Sources and estimates are documented next to each value in the aircraft package and in
/// <c>docs/research/02-dados-737-max8.md</c> §3.5 / <c>06-jsbsim-referencia.md</c> §2.
/// </summary>
public sealed class TurbofanComponent : FlightComponent, ITrimmablePropulsion, IStartableEngine
{
    private const double LbPerLbfHourToKgPerNs = 0.45359237 / (4.4482216 * 3600);
    private const double CelsiusOffset = 273.15;

    private readonly TurbofanDefinition _def;
    private readonly Vec3d _position;
    private readonly Vec3d _direction;
    private readonly double _groundIdleN2;
    private VariableBus _bus = null!;
    private VarHandle _throttle, _reverseLever;
    private VarHandle _startSwitch, _fuelControl, _ignitionSelect, _starterAir, _ground, _flap, _gear, _antiIce, _feed;
    private VarHandle _outN1, _outN1Rpm, _outN2, _outN2Rpm, _outThrust, _outFf, _outEgt, _outEgtRedline, _outEgtExceed;
    private VarHandle _outReverser, _outRunning, _outState, _outStarter, _outIgnition, _outIgniters, _outStarved, _outIdleMode;
    private VarHandle _ratingMode, _assumedTemp, _derate, _outN1Limit, _outN1Max, _outN1Corrected, _outRatingMode;
    private VarHandle _fuelShutoff;
    private EngineFailures _failures;
    // Turbofan-only failures (research 14 A1 §3.3): the EEC hung on its last N1 demand, a thrust reverser unlocked.
    private VarHandle _eecHang, _reverserUnlock;
    private bool _eecHung;
    private double _eecHungTarget;
    private Vec3d _previousMomentum, _spoolReaction; // body axes: h of the last step, −dh/dt over it
    private bool _momentumValid;

    private TurbofanState _state = TurbofanState.Running;
    // The ratings' corrected N1 by pressure altitude, when the package tabulates them.
    private readonly LookupTable1D? _takeoffN1c, _continuousN1c, _climbN1c;
    private double _n1, _n2;
    private double _egt = double.NaN; // °C, initialised from the first ambient sample
    private double _reverser;          // 0..1 sleeve position
    private double _thrust;
    private double _fuelFlow;
    private double _lightOffTimer;     // s of fuel + ignition before light-off
    private double _timeSinceLightOff;
    private double _lightOffN2;
    private double _groundTimer;       // s since the last touchdown (ground idle delay)
    private bool _starter, _ignition, _starved, _inputsResolved;
    private int _igniters;
    private double _timeAboveContinuousEgt;
    private const double TakeoffEgtTime = 300; // s, take-off rating time limit (EASA TCDS E.115: 5 min)
    private IdleMode _idleMode = IdleMode.Ground;

    // EEC rating outputs of the last step (physical N1, %): full-forward thrust lever and the selected rating.
    private double _idleTarget, _n1Max, _n1Limit, _n1Corrected;
    // Airbus lever detents (LeverDetents): the N1 of the CL and FLX/MCT detents, and whether FLX is selected.
    private double _n1Climb, _n1FlexContinuous;
    private bool _flexLatched;
    private ThrustRatingMode _ratingModeNow;

    public TurbofanComponent(TurbofanDefinition def) : base(def.Name)
    {
        _def = def;
        _position = Vec(def.Position);
        _direction = Vec(def.Direction).Normalized();
        _n1 = def.IdleN1;
        _groundIdleN2 = N2FromN1(def.IdleN1);
        _n2 = _groundIdleN2;
        _groundTimer = def.GroundIdleDelay;
        _n1Max = _n1Limit = _n1Climb = _n1FlexContinuous = def.MaxN1;
        _idleTarget = def.IdleN1;
        _takeoffN1c = Table(def.Rating?.TakeoffCorrectedN1Altitude);
        _continuousN1c = Table(def.Rating?.ContinuousCorrectedN1Altitude);
        _climbN1c = Table(def.Rating?.ClimbCorrectedN1Altitude);
    }

    private static LookupTable1D? Table(List<double[]>? rows) => rows is { Count: >= 2 }
        ? new LookupTable1D(rows.Select(p => p[0]).ToArray(), rows.Select(p => p[1]).ToArray())
        : null;

    public TurbofanDefinition Definition => _def;
    public TurbofanState State => _state;
    public double N1 => _n1;
    public double N2 => _n2;
    public double Egt => _egt;
    public double Thrust => _thrust;
    public IdleMode IdleMode => _idleMode;

    /// <summary>True when the package wires a reverse thrust lever (<c>reverserVar</c>); without one there is no reverser.</summary>
    public bool HasReverser => _reverseLever.IsValid;

    /// <summary>EEC maximum N1 (full-forward thrust lever: full take-off rating) for the current conditions, %.</summary>
    public double N1Max => _n1Max;

    /// <summary>N1 limit of the selected rating (TO with derate / assumed temperature, CLB, CON, GA), %: the FMC N1 reference.</summary>
    public double N1Limit => _n1Limit;

    /// <summary>Corrected fan speed N1/√θ_t2 (with the moist-air gas constant), %.</summary>
    public double CorrectedN1 => _n1Corrected;

    /// <summary>
    /// Thrust lever position (0..1) that makes the EEC command <paramref name="n1"/> at the conditions of the last
    /// step — what an autothrottle does to fly the N1 reference.
    /// </summary>
    public double ThrottleForN1(double n1)
    {
        if (_def.LeverDetents is not { } d)
            return _n1Max - _idleTarget < 1e-6 ? 1 : Math.Clamp((n1 - _idleTarget) / (_n1Max - _idleTarget), 0, 1);
        // Inverse of LeverN1, segment by segment (each is linear and the N1 rises along the lever).
        if (n1 <= _n1Climb)
            return _n1Climb - _idleTarget < 1e-6 ? d.Climb : Math.Clamp(d.Climb * (n1 - _idleTarget) / (_n1Climb - _idleTarget), 0, d.Climb);
        if (n1 <= _n1FlexContinuous)
        {
            double span = _n1FlexContinuous - _n1Climb;
            return span < 1e-6 ? d.FlexContinuous : d.Climb + (d.FlexContinuous - d.Climb) * (n1 - _n1Climb) / span;
        }
        double top = _n1Max - _n1FlexContinuous;
        return top < 1e-6 ? 1 : Math.Clamp(d.FlexContinuous + (1 - d.FlexContinuous) * (n1 - _n1FlexContinuous) / top, d.FlexContinuous, 1);
    }

    /// <summary>
    /// N1 the EEC commands for a thrust lever position: idle to the full take-off rating linearly, or, with Airbus
    /// lever detents, the rating of each detent with linear interpolation between them (continuous and monotonic: the
    /// detents' mechanical capture is the input layer's, so a trim solver or an autothrottle sees no flat spots).
    /// </summary>
    private double LeverN1(double lever)
    {
        lever = Math.Clamp(lever, 0, 1);
        if (_def.LeverDetents is not { } d)
            return _idleTarget + (_n1Max - _idleTarget) * lever;
        if (lever < d.Climb)
            return _idleTarget + (_n1Climb - _idleTarget) * lever / d.Climb;
        if (lever < d.FlexContinuous)
            return _n1Climb + (_n1FlexContinuous - _n1Climb) * (lever - d.Climb) / (d.FlexContinuous - d.Climb);
        return _n1FlexContinuous + (_n1Max - _n1FlexContinuous) * (lever - d.FlexContinuous) / (1 - d.FlexContinuous);
    }
    public override double FuelFlow => _fuelFlow;

    /// <summary>Combustion is established (starting, relighting or running).</summary>
    public bool IsLit => _state is TurbofanState.Running or TurbofanState.Starting or TurbofanState.Relight;

    public override Vec3d AngularMomentumBody =>
        _direction * (_def.SpoolInertia * _n1 / 100 * _def.N1Rpm100 * Core.Units.Units.RpmToRadPerSec);

    /// <summary>
    /// Reaction of the fan spool's acceleration on the airframe over the last step, −dh/dt, body axes, N·m (doc 10 §2.4):
    /// the gyroscopic term ω × h is in the equations of motion, this one is the torque the engine mount carries while the
    /// spool speeds up, slows down or seizes.
    /// </summary>
    public Vec3d SpoolReactionTorque => _spoolReaction;

    /// <inheritdoc/>
    public bool HoldSteadyState { get; set; }

    /// <inheritdoc/>
    public VarHandle ThrottleHandle => _throttle;

    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        _throttle = bus.Register(_def.ThrottleVar, "ratio");
        // No reverser lever variable: the engine has no thrust reverser (sleeves never move).
        _reverseLever = Optional(bus, _def.ReverserVar, "ratio", 0);
        _startSwitch = Optional(bus, _def.StartSwitchVar, "enum", (double)EngineStartSwitch.Off);
        _fuelControl = Optional(bus, _def.FuelControlVar, "enum", 1);
        _ignitionSelect = Optional(bus, _def.IgnitionSelectVar, "enum", 1);
        _fuelShutoff = Optional(bus, _def.FuelShutoffVar, "bool", 0);
        _failures.Bind(bus, _def.Index, Name);
        _eecHang = bus.Register($"failures.engine.{_def.Index}.eec_hang", "bool", 0, Name,
            "Failure: the EEC holds its last N1 demand and no longer follows the thrust lever");
        // Only an engine with reversers can have one unlock.
        _reverserUnlock = _reverseLever.IsValid
            ? bus.Register($"failures.engine.{_def.Index}.reverser_unlock", "bool", 0, Name,
                "Failure: a thrust reverser unlocks and its sleeves open whatever the lever (uncommanded deployment)")
            : VarHandle.Invalid;
        // Inputs produced by other components and scripts (WOW, flaps, gear…) are resolved at the first step,
        // so registering them here cannot override their producer's initial value.
        _starterAir = _ground = _flap = _gear = _antiIce = VarHandle.Invalid;

        string p = $"engines.{_def.Index}.";
        // Fuel feed pressure is produced by the mass/fuel model; if no fuel system publishes it the engine is always fed.
        _feed = bus.Register(p + "fuel_feed", "bool", 1);
        _outN1 = bus.Register(p + "n1_pct", "%", _n1, Name);
        _outN1Rpm = bus.Register(p + "n1_rpm", "rpm", _n1 / 100 * _def.N1Rpm100, Name);
        _outN2 = bus.Register(p + "n2_pct", "%", _n2, Name);
        _outN2Rpm = bus.Register(p + "n2_rpm", "rpm", _n2 / 100 * _def.N2Rpm100, Name);
        _outThrust = bus.Register(p + "thrust_n", "N", 0, Name);
        _outFf = bus.Register(p + "ff_kgph", "kg/h", 0, Name);
        _outEgt = bus.Register(p + "egt_c", "°C", 0, Name);
        _outEgtRedline = bus.Register(p + "egt_redline_c", "°C", _def.EgtTakeoffLimit, Name, "Applicable EGT limit (start limit while starting)");
        _outEgtExceed = bus.Register(p + "egt_exceedance", "bool", 0, Name, "EGT above the applicable limit");
        _outReverser = bus.Register(p + "reverser_pct", "%", 0, Name);
        _outRunning = bus.Register(p + "running", "bool", 1, Name, "Combustion at or above idle");
        _outState = bus.Register(p + "state", "enum", (double)_state, Name,
            "0 off, 1 cranking, 2 starting, 3 running, 4 shutdown, 5 flame-out, 6 windmilling, 7 relight, 8 seized");
        _outStarter = bus.Register(p + "starter", "bool", 0, Name, "Start valve open, starter driving N2");
        _outIgnition = bus.Register(p + "ignition", "bool", 0, Name, "Igniters firing");
        _outIgniters = bus.Register(p + "igniters", "count", 0, Name, "Number of igniters firing (0..2)");
        _outStarved = bus.Register(p + "starved", "bool", 0, Name, "Fuel control at RUN but no fuel reaching the engine");
        _outIdleMode = bus.Register(p + "idle_mode", "enum", 0, Name, "FADEC idle: 0 ground, 1 flight, 2 approach");
        _ratingMode = Optional(bus, _def.RatingModeVar, "enum", -1);
        _assumedTemp = Optional(bus, _def.AssumedTemperatureVar, "°C", -99);
        _derate = Optional(bus, _def.DerateVar, "ratio", 0);
        _outN1Limit = bus.Register(p + "n1_limit_pct", "%", _def.MaxN1, Name, "N1 limit of the selected thrust rating (FMC N1 reference)");
        _outN1Max = bus.Register(p + "n1_max_pct", "%", _def.MaxN1, Name, "EEC N1 at full-forward thrust lever (full take-off rating)");
        _outN1Corrected = bus.Register(p + "n1_corrected_pct", "%", _n1, Name, "Corrected fan speed N1/sqrt(theta_t2)");
        _outRatingMode = bus.Register(p + "rating_mode", "enum", 0, Name, "Thrust rating of the N1 limit: 0 TO, 1 CLB, 2 CON, 3 GA");
    }

    private static VarHandle Optional(VariableBus bus, string name, string unit, double initial) =>
        string.IsNullOrEmpty(name) ? VarHandle.Invalid : bus.Register(name, unit, initial);

    private void ResolveInputs()
    {
        _starterAir = Lookup(_def.StarterAirVar);
        _ground = Lookup(_def.GroundVar);
        _flap = Lookup(_def.FlapVar);
        _gear = Lookup(_def.GearVar);
        _antiIce = Lookup(_def.AntiIceVar);
        _inputsResolved = true;
    }

    private VarHandle Lookup(string name)
    {
        if (string.IsNullOrEmpty(name))
            return VarHandle.Invalid;
        return _bus.TryResolve(name, out var h)
            ? h
            : throw new Packages.PackageException($"{Name}: engine input variable '{name}' does not exist.");
    }

    // ------------------------------------------------------------------ initial-condition API

    /// <summary>Instantly sets N1 (initial conditions: engine already running at a power setting).</summary>
    public void SetN1(double n1)
    {
        StartRunning();
        _n1 = Math.Clamp(n1, _def.IdleN1, _def.MaxN1);
        _n2 = N2FromN1(_n1);
        _egt = double.NaN; // re-initialised to the running value at the next step
        _momentumValid = false; // placed at this speed: no reaction torque from the jump
    }

    /// <summary>Puts the engine in the running state at its current idle (default start condition).</summary>
    public void StartRunning()
    {
        // At its idle, as the interface says, also when it was already running (a re-placement after a flight starts
        // the spool where a new aircraft does: research 14 A0 §5.2, the reset must reproduce a fresh flight).
        _state = TurbofanState.Running;
        _n1 = _def.IdleN1;
        _n2 = N2FromN1(_n1);
        _egt = double.NaN;
        _groundTimer = _def.GroundIdleDelay;
        _idleMode = IdleMode.Ground;
        _idleTarget = _def.IdleN1;
        _timeSinceLightOff = 0;
        _timeAboveContinuousEgt = 0;
        _lightOffTimer = 0;
        _starved = false;
        _momentumValid = false;
        _spoolReaction = Vec3d.Zero;
        if (_bus is not null && _fuelControl.IsValid)
            _bus[_fuelControl] = 1;
    }

    /// <summary>Cold and dark: rotors stopped, cockpit controls at CUTOFF / OFF, EGT at ambient.</summary>
    public void SetColdAndDark()
    {
        _state = TurbofanState.Off;
        _n1 = _n2 = 0;
        _thrust = _fuelFlow = 0;
        _egt = double.NaN;
        _lightOffTimer = 0;
        _starter = _ignition = _starved = false;
        _momentumValid = false;
        _spoolReaction = Vec3d.Zero;
        if (_bus is null)
            return;
        if (_fuelControl.IsValid) _bus[_fuelControl] = 0;
        if (_startSwitch.IsValid) _bus[_startSwitch] = (double)EngineStartSwitch.Off;
        if (_throttle.IsValid) _bus[_throttle] = 0;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        _state = TurbofanState.Running;
        _n1 = _def.IdleN1;
        _n2 = _groundIdleN2;
        _egt = double.NaN;
        _reverser = _thrust = _fuelFlow = 0;
        _lightOffTimer = _timeSinceLightOff = _lightOffN2 = 0;
        _groundTimer = _def.GroundIdleDelay;
        _starter = _ignition = _starved = false;
        _igniters = 0;
        _timeAboveContinuousEgt = 0;
        _idleMode = IdleMode.Ground;
        _idleTarget = _def.IdleN1;
        _n1Max = _n1Limit = _n1Climb = _n1FlexContinuous = _def.MaxN1;
        _n1Corrected = 0;
        _flexLatched = false;
        _eecHung = false;
        _eecHungTarget = 0;
        _ratingModeNow = default;
        _previousMomentum = _spoolReaction = Vec3d.Zero;
        _momentumValid = false;
    }

    /// <summary>Clears the engine's failures (a serviceable engine for a new flight).</summary>
    public override void Repair()
    {
        _failures.Repair();
        _bus[_eecHang] = 0;
        if (_reverserUnlock.IsValid)
            _bus[_reverserUnlock] = 0;
        _eecHung = false;
        if (_state == TurbofanState.Seized)
            _state = TurbofanState.Off;
    }

    // ------------------------------------------------------------------ simulation

    public override void PreStep(StepContext env, in RigidBodyState state)
    {
        if (!_inputsResolved)
            ResolveInputs();
        double dt = env.Dt;
        var air = env.Air;
        double oat = air.Temperature - CelsiusOffset;
        if (double.IsNaN(_egt))
            _egt = IsLit ? oat + _def.EgtBase + _def.EgtPerN1 * _n1 : oat;
        double mach = env.AirData.Mach;
        double qbar = env.AirData.DynamicPressure;

        // Cockpit controls (absent controls mean "fuel on, switch OFF": an engine without a start panel). The fuel
        // shutoff valve (fire switch) closes the fuel whatever the start lever says.
        bool fuelOn = (!_fuelControl.IsValid || _bus[_fuelControl] >= 0.5) && !(_fuelShutoff.IsValid && _bus[_fuelShutoff] >= 0.5);
        var startSwitch = _startSwitch.IsValid ? (EngineStartSwitch)(int)Math.Round(Math.Clamp(_bus[_startSwitch], 0, 3)) : EngineStartSwitch.Off;
        bool fed = env.FuelAvailable && _bus[_feed] >= 0.5;
        bool onGround = !_ground.IsValid || _bus[_ground] >= 0.5;
        _starved = fuelOn && !fed;

        // Starter: the GND position opens the start valve; the switch is held by a solenoid until starter cut-out.
        bool starterAir = !_starterAir.IsValid || _bus[_starterAir] >= 0.5;
        if (startSwitch == EngineStartSwitch.Ground && (_n2 >= _def.StarterCutoutN2 || _state == TurbofanState.Running))
        {
            startSwitch = EngineStartSwitch.Off;
            _bus[_startSwitch] = (double)EngineStartSwitch.Off;
        }
        _starter = startSwitch == EngineStartSwitch.Ground && starterAir;

        // Igniters: GND fires the selected igniter(s) during the start, CONT continuously, FLT both;
        // the FADEC switches them on by itself after a flame-out (auto-relight).
        int selected = !_ignitionSelect.IsValid || Math.Abs(_bus[_ignitionSelect] - 1) < 0.5 ? 2 : 1;
        _igniters = startSwitch switch
        {
            EngineStartSwitch.Ground => _starter ? selected : 0,
            EngineStartSwitch.Continuous => selected,
            EngineStartSwitch.Flight => 2,
            _ => 0,
        };
        if (_igniters == 0 && _def.AutoRelight && _state == TurbofanState.FlameOut && fuelOn)
            _igniters = 2;
        _ignition = _igniters > 0;

        UpdateIdleMode(onGround, dt);
        double windmillN1 = _def.WindmillN1PerMach * mach;
        double windmillN2 = _def.WindmillN2PerMach * mach;

        // A flame-out failure starves the combustion of what it needs (the fuel still flows to the nozzles).
        bool seized = _failures.Seized;
        bool combustible = fed && !_failures.Flameout && !seized;
        UpdateState(fuelOn, combustible, onGround, env.AltitudeMsl, windmillN2, dt);
        if (seized)
            _state = TurbofanState.Seized;

        if (_state == TurbofanState.Seized)
            RunSeized(dt, qbar);
        else if (_state == TurbofanState.Running)
            RunGoverned(env, dt, mach);
        else if (IsLit)
            RunStart(env, dt, mach, windmillN1, qbar);
        else
            RunUnlit(env, dt, fuelOn && fed, windmillN1, windmillN2, qbar);

        UpdateEgt(oat, dt);

        // Reaction of the spool's acceleration on the mount: −dh/dt over this step, applied through the RK stages.
        var momentum = AngularMomentumBody;
        _spoolReaction = _momentumValid && !HoldSteadyState && dt > 0 ? (_previousMomentum - momentum) / dt : Vec3d.Zero;
        _previousMomentum = momentum;
        _momentumValid = true;

        // Fuel demand is published now so the fuel system can split this step's burn between the engines.
        _bus[_outFf] = _fuelFlow * 3600;
    }

    private void UpdateIdleMode(bool onGround, double dt)
    {
        _groundTimer = onGround ? _groundTimer + dt : 0;
        bool approachConfig = (_flap.IsValid && _bus[_flap] >= _def.ApproachIdleFlapDeg - 0.5)
                              || (_gear.IsValid && _bus[_gear] >= 0.99)
                              || (_antiIce.IsValid && _bus[_antiIce] >= 0.5);
        if (!_ground.IsValid)
            _idleMode = IdleMode.Ground;
        else if (onGround)
            _idleMode = _groundTimer >= _def.GroundIdleDelay ? IdleMode.Ground : _idleMode;
        else
            _idleMode = approachConfig ? IdleMode.Approach : IdleMode.Flight;
    }

    /// <summary>FADEC idle N1 for the current idle mode and altitude.</summary>
    private double IdleN1(double altitudeMsl)
    {
        double sl = _idleMode switch
        {
            IdleMode.Approach => _def.ApproachIdleN1,
            IdleMode.Flight => _def.FlightIdleN1,
            _ => _def.IdleN1,
        };
        return sl + _def.IdleN1PerTenKm * Math.Clamp(altitudeMsl / 10_000, 0, 1.3);
    }

    /// <summary>State transitions (combustion logic). Dynamics are integrated afterwards.</summary>
    private void UpdateState(bool fuelOn, bool fed, bool onGround, double altitudeMsl, double windmillN2, double dt)
    {
        switch (_state)
        {
            case TurbofanState.Running:
            case TurbofanState.Starting:
            case TurbofanState.Relight:
                if (!fuelOn)
                    _state = TurbofanState.Shutdown;
                else if (!fed)
                    _state = TurbofanState.FlameOut;
                else if (_state != TurbofanState.Running && _n2 >= _groundIdleN2 - 0.3)
                    _state = TurbofanState.Running;
                return;
        }

        // Not lit: light-off needs fuel, ignition, enough core speed and (in flight) the start envelope.
        bool envelope = onGround || altitudeMsl <= _def.RelightMaxAltitude;
        double minN2 = onGround ? _def.LightOffMinN2 : _def.WindmillRelightMinN2;
        if (fuelOn && fed && _ignition && envelope && _n2 >= minN2)
        {
            _lightOffTimer += dt;
            if (_lightOffTimer >= _def.LightOffDelay)
            {
                _state = onGround ? TurbofanState.Starting : TurbofanState.Relight;
                _lightOffN2 = _n2;
                _timeSinceLightOff = 0;
                _lightOffTimer = 0;
                return;
            }
        }
        else
        {
            _lightOffTimer = 0;
        }

        if (_starter)
            _state = TurbofanState.Cranking;
        else if (_state == TurbofanState.FlameOut && fuelOn)
            _state = TurbofanState.FlameOut;          // stays annunciated until relit or the fuel control is cut off
        else if (_n2 > windmillN2 + 1.0)
            _state = TurbofanState.Shutdown;          // rotors still running down
        else if (!onGround && _n2 > 1.0)
            _state = TurbofanState.Windmilling;
        else
            _state = TurbofanState.Off;
    }

    /// <summary>Running: FADEC N1 governing with the acceleration/deceleration schedule.</summary>
    private void RunGoverned(StepContext env, double dt, double mach)
    {
        var air = env.Air;
        double idle = IdleN1(env.AltitudeMsl);
        UpdateRating(air, mach, idle);

        // Reverser sleeves: commanded by the reverse thrust lever. An unlocked reverser opens whatever the lever says:
        // with its locks gone the actuators or, in flight, the fan stream push the sleeves aft, and the fan flow goes
        // through the cascades at whatever N1 the lever holds (Lauda Air 004, 1991: deployed at climb thrust).
        double reverseCmd = _reverseLever.IsValid ? _bus[_reverseLever] : 0;
        bool unlocked = _reverserUnlock.IsValid && _bus[_reverserUnlock] >= 0.5;
        double sleeveTarget = reverseCmd > 0.05 || unlocked ? 1 : 0;
        _reverser = HoldSteadyState ? sleeveTarget : MathUtil.MoveTowards(_reverser, sleeveTarget, dt / _def.ReverserTransitTime);

        double target = reverseCmd > 0.05
            ? idle + (_def.ReverserMaxN1 - idle) * Math.Clamp((reverseCmd - 0.05) / 0.95, 0, 1) * _reverser
            : LeverN1(_bus[_throttle]);
        // EEC hung: it keeps governing the N1 it was asked for when it hung; levers and ratings no longer reach it.
        if (_bus[_eecHang] >= 0.5)
        {
            if (!_eecHung)
            {
                _eecHung = true;
                _eecHungTarget = target;
            }
            target = _eecHungTarget;
        }
        else
        {
            _eecHung = false;
        }
        // Partial power loss: the EEC can no longer reach the top of the range.
        double loss = _failures.ThrustLoss;
        if (loss > 0)
            target = Math.Min(target, idle + (1 - loss) * (Math.Max(_n1Max, _def.ReverserMaxN1) - idle));

        if (HoldSteadyState)
        {
            _n1 = target;
        }
        else
        {
            double error = target - _n1;
            double rate;
            if (error >= 0)
            {
                double low = Math.Pow(Math.Max(0, 1 - _n1 / 100), _def.SpoolAccelExponent);
                double accel = _def.SpoolAccelMax / (1 + _def.SpoolAccelLowSpeed * low + _def.SpoolAccelAltitude * (1 - Math.Min(1, air.DensityRatio)));
                rate = Math.Min(accel, error / _def.SpoolGovernorTau);
            }
            else
            {
                rate = Math.Max(-_def.SpoolDecelMax, error / _def.SpoolDecelTau);
            }
            // Never overshoot the target within a step.
            double step = rate * dt;
            _n1 = Math.Abs(step) >= Math.Abs(error) ? target : _n1 + step;
        }
        _n2 = N2FromN1(_n1);

        // Thrust at this flight condition (Mach from the true airspeed, not the ground speed).
        double gross = GrossThrust(air, mach, _n1);
        double reverseFactor = 1 - (1 + _def.ReverserEfficiency) * _reverser; // +1 sleeves stowed .. −eff deployed
        _thrust = gross * reverseFactor;

        double theta = air.Temperature / StandardAtmosphere.SeaLevelTemperature;
        double delta = air.Pressure / StandardAtmosphere.SeaLevelPressure;
        double partPower = 1 + _def.TsfcThrustSlope * (Math.Clamp(gross / (delta * _def.RatedThrust), 0, 1.2) - 1);
        double tsfc = (_def.TsfcBase + _def.TsfcMach * mach) * Math.Sqrt(theta) * partPower * LbPerLbfHourToKgPerNs;
        _fuelFlow = Math.Max(tsfc * gross, _def.IdleFuelFlow / 3600 * delta);
    }

    /// <summary>Lit below idle (ground start or relight): the core accelerates at the start schedule.</summary>
    private void RunStart(StepContext env, double dt, double mach, double windmillN1, double qbar)
    {
        _timeSinceLightOff += dt;
        double rate = _starter ? _def.StartAccelRate : _def.StartAccelRateWindmill;
        _n2 = Math.Min(_groundIdleN2, _n2 + rate * dt);
        double n1Target = Math.Max(N1FromSubIdleN2(_n2), windmillN1);
        _n1 = MathUtil.FirstOrderLag(_n1, n1Target, 1.5, dt);

        double progress = Math.Clamp((_n2 - _lightOffN2) / Math.Max(1, _groundIdleN2 - _lightOffN2), 0, 1);
        _thrust = GrossThrust(env.Air, mach, _n1) - qbar * _def.WindmillDragArea * (1 - progress);
        double delta = env.Air.Pressure / StandardAtmosphere.SeaLevelPressure;
        _fuelFlow = _def.IdleFuelFlow / 3600 * delta * Math.Clamp(_n2 / _groundIdleN2, 0.3, 1);
        _reverser = MathUtil.MoveTowards(_reverser, 0, dt / _def.ReverserTransitTime);
    }

    /// <summary>No combustion: starter motoring, windmilling or running down. Fuel flows only while igniting.</summary>
    private void RunUnlit(StepContext env, double dt, bool fuelReaching, double windmillN1, double windmillN2, double qbar)
    {
        double n2Target = Math.Max(windmillN2, _starter ? _def.StarterMaxN2 : 0);
        double n1Target = Math.Max(N1FromSubIdleN2(n2Target), windmillN1);
        if (HoldSteadyState)
        {
            _n2 = n2Target;
            _n1 = n1Target;
        }
        else
        {
            double n2Tau = n2Target > _n2 ? (_starter ? _def.StarterTau : 4.0) : _def.CoreRundownTau;
            _n2 = MathUtil.FirstOrderLag(_n2, n2Target, n2Tau, dt);
            double n1Goal = Math.Max(N1FromSubIdleN2(_n2), windmillN1);
            _n1 = MathUtil.FirstOrderLag(_n1, n1Goal, n1Goal > _n1 ? 1.5 : _def.FanRundownTau, dt);
            if (n2Target < 0.05 && _n2 < 0.05)
                _n2 = 0;
            if (n1Target < 0.05 && _n1 < 0.05)
                _n1 = 0;
        }

        // A windmilling fan disc is drag; on the ground at rest there is none.
        _thrust = -qbar * _def.WindmillDragArea;
        double delta = env.Air.Pressure / StandardAtmosphere.SeaLevelPressure;
        _fuelFlow = fuelReaching && _lightOffTimer > 0 ? _def.IdleFuelFlow / 3600 * delta * Math.Clamp(_n2 / _groundIdleN2, 0.2, 1) : 0;
        _reverser = MathUtil.MoveTowards(_reverser, 0, dt / _def.ReverserTransitTime);
    }

    /// <summary>Seized rotors: both spools stop within seconds, the locked fan is drag, nothing burns.</summary>
    private void RunSeized(double dt, double qbar)
    {
        if (HoldSteadyState)
        {
            _n1 = _n2 = 0;
        }
        else
        {
            _n1 = MathUtil.FirstOrderLag(_n1, 0, _def.SeizeTau, dt);
            _n2 = MathUtil.FirstOrderLag(_n2, 0, _def.SeizeTau, dt);
            if (_n1 < 0.05)
                _n1 = 0;
            if (_n2 < 0.05)
                _n2 = 0;
        }
        _thrust = -qbar * _def.WindmillDragArea * _def.SeizedDragFactor;
        _fuelFlow = 0;
        _lightOffTimer = 0;
        _reverser = MathUtil.MoveTowards(_reverser, 0, dt / _def.ReverserTransitTime);
    }

    private void UpdateEgt(double oat, double dt)
    {
        double target, tau;
        if (_state == TurbofanState.Running)
        {
            // A degraded core runs hotter for the same fan speed; a nacelle fire heats the exhaust thermocouples.
            target = oat + _def.EgtBase + _def.EgtPerN1 * _n1 + _def.DegradedEgtRise * _failures.ThrustLoss
                     + (_failures.Fire ? _def.FireEgtRise : 0);
            tau = _def.EgtTau;
        }
        else if (IsLit)
        {
            // Light-off: EGT climbs within a few seconds, peaks around mid-start, then settles at idle EGT.
            // Lighting off at a low N2 (less airflow) makes a hotter start.
            double progress = Math.Clamp((_n2 - _lightOffN2) / Math.Max(1, _groundIdleN2 - _lightOffN2), 0, 1);
            double ramp = Math.Min(1, _timeSinceLightOff / 3.0);
            double hot = (_def.LightOffMinN2 + 5) / Math.Max(10, _lightOffN2);
            target = oat + ramp * (_def.EgtBase + _def.EgtPerN1 * _n1 + _def.EgtStartPeak * hot * Math.Sin(Math.PI * progress));
            tau = 1.5;
        }
        else
        {
            target = oat;
            tau = _def.EgtCoolTau;
        }
        _egt = HoldSteadyState ? target : MathUtil.FirstOrderLag(_egt, target, tau, dt);
    }

    private double GrossThrust(in AtmosphereSample air, double mach, double n1)
    {
        double ram = Math.Max(0.1, 1 - _def.MachLinear * mach + _def.MachQuadratic * mach * mach - _def.MachCubic * mach * mach * mach);
        if (_def.Rating is null)
        {
            _n1Corrected = n1;
            return _def.RatedThrust * Math.Pow(air.DensityRatio, _def.DensityExponent) * ram * ThrustFraction(n1 / 100, mach);
        }

        // Corrected parameters: F/δ = f(N1/√θ_t2, M). The fan sees γ·R·T of the real (moist) air, so humidity
        // lowers the corrected speed of a given N1 through the virtual temperature (the EEC's T_t2 sensor does not
        // know about water vapour, so the rated N1 does not compensate it).
        double thetaT2 = air.VirtualTemperature * (1 + 0.2 * mach * mach) / StandardAtmosphere.SeaLevelTemperature;
        _n1Corrected = n1 / Math.Sqrt(thetaT2);
        double delta = air.Pressure / StandardAtmosphere.SeaLevelPressure;
        return _def.RatedThrust * delta * ram * ThrustFraction(_n1Corrected / _def.ThrustCorrectedN1, mach);
    }

    /// <summary>
    /// Static (brake-release) thrust of the full take-off rating, N, in dry air at a pressure altitude and outside
    /// air temperature: the EEC's full-forward N1 (flat rated to the corner point, lapsed above it, limited by the
    /// red line) through the corrected-parameter thrust law the engine flies with. With an assumed temperature
    /// above the OAT the reduced-thrust N1 of the assumed-temperature method is used (at most the rating's
    /// <see cref="TurbofanRatingDefinition.MaxAssumedTemperatureReduction"/> below full thrust, AC 25-13).
    /// Pure: the performance calculator's thrust, consistent with the simulation by construction.
    /// </summary>
    public double StaticTakeoffThrust(double pressureAltitudeFt, double oatK, double assumedTemperatureK = double.NaN)
    {
        double delta = StandardAtmosphere.Pressure(pressureAltitudeFt * Core.Units.Units.FeetToMeters) / StandardAtmosphere.SeaLevelPressure;
        if (_def.Rating is not { } r)
        {
            double sigma = delta * StandardAtmosphere.Temperature(0) / oatK;
            return _def.RatedThrust * Math.Pow(sigma, _def.DensityExponent) * ThrustFraction(_def.MaxN1 / 100, 0);
        }
        double corner = StandardAtmosphere.Temperature(pressureAltitudeFt * Core.Units.Units.FeetToMeters) + r.FlatRatedIsaDeviation;
        double factor = 1;
        if (assumedTemperatureK > oatK && r.HotDayThrustLapse > 0)
        {
            double actualHot = Math.Max(0.3, 1 - r.HotDayThrustLapse * Math.Max(0, oatK - corner));
            double assumedHot = Math.Max(1 - r.MaxAssumedTemperatureReduction, 1 - r.HotDayThrustLapse * Math.Max(0, assumedTemperatureK - corner));
            if (assumedHot < actualHot)
                factor = assumedHot / actualHot;
        }
        double n1 = RatedN1(r, RatingN1c(r.TakeoffCorrectedN1, _takeoffN1c, pressureAltitudeFt), oatK, corner, 1.0, factor);
        double n1c = n1 / Math.Sqrt(oatK / StandardAtmosphere.SeaLevelTemperature);
        return _def.RatedThrust * delta * ThrustFraction(n1c / _def.ThrustCorrectedN1, 0);
    }

    /// <summary>
    /// f(n) = n^k + c·n·(1 − n), k = ThrustExponent + ThrustExponentMach·M²: thrust (or corrected thrust) fraction of the
    /// fan speed n (N1/100, or the corrected N1 over <see cref="TurbofanDefinition.ThrustCorrectedN1"/>).
    /// </summary>
    private double ThrustFraction(double n, double mach) =>
        Math.Pow(n, _def.ThrustExponent + _def.ThrustExponentMach * mach * mach) + _def.IdleThrustTerm * n * (1 - n);

    /// <summary>A rating's corrected N1 at a pressure altitude: its table, or the sea-level value plus the linear rise, capped.</summary>
    private double RatingN1c(double seaLevelN1c, LookupTable1D? table, double pressureAltitudeFt)
    {
        var r = _def.Rating!;
        double n1c = table is not null ? table.Evaluate(pressureAltitudeFt) : seaLevelN1c + r.CorrectedN1PerKft * pressureAltitudeFt / 1000;
        return Math.Min(n1c, r.MaxCorrectedN1);
    }

    // ------------------------------------------------------------------ EEC thrust rating

    /// <summary>Thrust rating references (FMC thrust mode select).</summary>
    private enum ThrustRatingMode
    {
        Takeoff = 0,
        Climb = 1,
        Continuous = 2,
        GoAround = 3,
    }

    /// <summary>
    /// EEC/FMC rating computation for this step: full-forward N1 (full take-off rating) and the N1 limit of the
    /// selected rating, from the pressure altitude, the static and total temperatures (sensor, dry) and the Mach
    /// number. Below the corner point the corrected N1 of a rating is constant (flat-rated thrust); above it the
    /// thrust falls by <see cref="TurbofanRatingDefinition.HotDayThrustLapse"/> per kelvin.
    /// </summary>
    private void UpdateRating(in AtmosphereSample air, double mach, double idle)
    {
        _idleTarget = idle;
        bool onGround = !_ground.IsValid || _bus[_ground] >= 0.5;
        int selected = _ratingMode.IsValid ? (int)Math.Round(_bus[_ratingMode]) : -1;
        _ratingModeNow = selected is >= 0 and <= 3 ? (ThrustRatingMode)selected : onGround ? ThrustRatingMode.Takeoff : ThrustRatingMode.Climb;
        if (_def.Rating is not { } r)
        {
            _n1Max = _n1Limit = _n1Climb = _n1FlexContinuous = _def.MaxN1;
            return;
        }

        double pressureAltitudeFt = StandardAtmosphere.PressureAltitude(air.Pressure) * Core.Units.Units.MetersToFeet;
        double cornerTemperature = StandardAtmosphere.Temperature(pressureAltitudeFt * Core.Units.Units.FeetToMeters) + r.FlatRatedIsaDeviation;
        double ram = 1 + 0.2 * mach * mach;
        double oat = air.Temperature;
        _n1Max = RatedN1(r, RatingN1c(r.TakeoffCorrectedN1, _takeoffN1c, pressureAltitudeFt), oat, cornerTemperature, ram, 1.0);

        double limit;
        switch (_ratingModeNow)
        {
            case ThrustRatingMode.Climb:
                limit = RatedN1(r, RatingN1c(r.ClimbCorrectedN1, _climbN1c, pressureAltitudeFt), oat, cornerTemperature, ram, 1.0);
                break;
            case ThrustRatingMode.Continuous:
                limit = RatedN1(r, RatingN1c(r.ContinuousCorrectedN1, _continuousN1c, pressureAltitudeFt), oat, cornerTemperature, ram, 1.0);
                break;
            case ThrustRatingMode.GoAround:
                limit = _n1Max;
                break;
            default:
            {
                double derate = _derate.IsValid ? Math.Clamp(_bus[_derate], 0, 0.5) : 0;
                double assumed = _assumedTemp.IsValid ? _bus[_assumedTemp] + CelsiusOffset : 0;
                double factor = 1 - derate;
                if (assumed > oat && r.HotDayThrustLapse > 0)
                {
                    // Assumed-temperature method (ATM / FLEX): the thrust the engine would give on the assumed day,
                    // set at the real one (the FMC N1 adjustment for assumed − OAT), at most 25 % below the rating
                    // (AC 25-13). The margin of the method lies in the performance computed for the hotter day
                    // (higher TAS), not in extra thrust.
                    double actualHot = Math.Max(0.3, 1 - r.HotDayThrustLapse * Math.Max(0, oat - cornerTemperature));
                    double assumedHot = Math.Max(1 - r.MaxAssumedTemperatureReduction,
                        1 - r.HotDayThrustLapse * Math.Max(0, assumed - cornerTemperature));
                    if (assumedHot < actualHot)
                        factor *= assumedHot / actualHot;
                }
                limit = RatedN1(r, RatingN1c(r.TakeoffCorrectedN1, _takeoffN1c, pressureAltitudeFt), oat, cornerTemperature, ram, factor);
                break;
            }
        }
        _n1Limit = Math.Min(limit, _n1Max);
        if (_def.LeverDetents is { } detents)
            UpdateLeverRatings(r, detents, onGround, pressureAltitudeFt, oat, cornerTemperature, ram);
    }

    /// <summary>
    /// Airbus FADEC: the N1 of the CL and FLX/MCT detents and the thrust limit of the lever's range (A320 FCOM DSC-70:
    /// the A/THR limit and the manual-thrust rating is that of the detent at or above the lever). FLX is selected when an
    /// assumed temperature above the OAT is set and the lever enters the FLX/MCT detent on the ground; it stays selected
    /// (also after lift-off) until the lever leaves the detent for CL or TOGA, then the detent means MCT.
    /// </summary>
    private void UpdateLeverRatings(TurbofanRatingDefinition r, TurbofanLeverDetentsDefinition d, bool onGround,
        double pressureAltitudeFt, double oat, double cornerTemperature, double ram)
    {
        _n1Climb = Math.Min(RatedN1(r, RatingN1c(r.ClimbCorrectedN1, _climbN1c, pressureAltitudeFt), oat, cornerTemperature, ram, 1.0), _n1Max);
        double mct = Math.Min(RatedN1(r, RatingN1c(r.ContinuousCorrectedN1, _continuousN1c, pressureAltitudeFt), oat, cornerTemperature, ram, 1.0), _n1Max);
        double lever = _throttle.IsValid ? _bus[_throttle] : 0;
        bool inDetent = Math.Abs(lever - d.FlexContinuous) <= d.Capture;
        double assumed = _assumedTemp.IsValid ? _bus[_assumedTemp] + CelsiusOffset : 0;
        bool flexSet = assumed > oat && r.HotDayThrustLapse > 0;
        if (!inDetent && (lever <= d.Climb + d.Capture || lever >= 1 - d.Capture))
            _flexLatched = false;
        else if (inDetent && onGround && flexSet)
            _flexLatched = true;
        double flex = mct;
        if (_flexLatched && flexSet)
        {
            double actualHot = Math.Max(0.3, 1 - r.HotDayThrustLapse * Math.Max(0, oat - cornerTemperature));
            double assumedHot = Math.Max(1 - r.MaxAssumedTemperatureReduction, 1 - r.HotDayThrustLapse * Math.Max(0, assumed - cornerTemperature));
            double factor = assumedHot < actualHot ? assumedHot / actualHot : 1;
            flex = Math.Min(RatedN1(r, RatingN1c(r.TakeoffCorrectedN1, _takeoffN1c, pressureAltitudeFt), oat, cornerTemperature, ram, factor), _n1Max);
        }
        _n1FlexContinuous = Math.Max(flex, _n1Climb);
        if (lever > d.FlexContinuous + d.Capture)
        {
            _n1Limit = _n1Max;
            _ratingModeNow = onGround ? ThrustRatingMode.Takeoff : ThrustRatingMode.GoAround;
        }
        else if (lever > d.Climb + d.Capture)
        {
            _n1Limit = _n1FlexContinuous;
            _ratingModeNow = _flexLatched && flexSet ? ThrustRatingMode.Takeoff : ThrustRatingMode.Continuous;
        }
        else
        {
            _n1Limit = _n1Climb;
            _ratingModeNow = ThrustRatingMode.Climb;
        }
    }

    /// <summary>
    /// Physical N1 (%) of a rating whose corrected N1 at this pressure altitude is <paramref name="n1c"/>, at static
    /// temperature <paramref name="temperature"/>: above the corner point the thrust falls by the hot-day lapse.
    /// </summary>
    private double RatedN1(TurbofanRatingDefinition r, double n1c, double temperature, double cornerTemperature, double ram, double thrustFactor)
    {
        double factor = thrustFactor;
        double above = temperature - cornerTemperature;
        if (above > 0)
            factor *= Math.Max(0.3, 1 - r.HotDayThrustLapse * above);
        if (factor < 1)
            n1c = CorrectedN1ForThrust(n1c, factor);
        double n1 = n1c * Math.Sqrt(temperature * ram / StandardAtmosphere.SeaLevelTemperature);
        return Math.Min(n1, _def.MaxN1);
    }

    /// <summary>Corrected N1 giving <paramref name="factor"/> times the corrected thrust of <paramref name="n1c"/> (Newton on f(n)).</summary>
    private double CorrectedN1ForThrust(double n1c, double factor)
    {
        // The rating's thrust factors are static (sea-level, M = 0) thrust ratios.
        double k = _def.ThrustExponent, c = _def.IdleThrustTerm, reference = _def.ThrustCorrectedN1;
        double target = factor * ThrustFraction(n1c / reference, 0);
        double n = n1c / reference * Math.Pow(factor, 1 / k);
        for (int i = 0; i < 6; i++)
        {
            double f = ThrustFraction(n, 0) - target;
            double df = k * Math.Pow(n, k - 1) + c * (1 - 2 * n);
            n -= f / df;
        }
        return n * reference;
    }

    public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage)
    {
        loads.AddForceAtPoint(_direction * _thrust, ctx.FromCg(_position));
        loads.Moment += _spoolReaction;
    }

    public override void PostStep(StepContext env, in RigidBodyState state)
    {
        // Take-off EGT limit for up to 5 min above the maximum continuous limit, then the continuous one.
        _timeAboveContinuousEgt = _egt > _def.EgtContinuousLimit ? _timeAboveContinuousEgt + env.Dt : 0;
        bool starting = _state is TurbofanState.Starting or TurbofanState.Relight or TurbofanState.Cranking;
        double redline = starting ? _def.EgtStartLimit
            : _timeAboveContinuousEgt > TakeoffEgtTime ? _def.EgtContinuousLimit : _def.EgtTakeoffLimit;
        _bus[_outN1] = _n1;
        _bus[_outN1Rpm] = _n1 / 100 * _def.N1Rpm100;
        _bus[_outN2] = _n2;
        _bus[_outN2Rpm] = _n2 / 100 * _def.N2Rpm100;
        _bus[_outThrust] = _thrust;
        _bus[_outFf] = _fuelFlow * 3600;
        _bus[_outEgt] = _egt;
        _bus[_outEgtRedline] = redline;
        _bus[_outEgtExceed] = _egt > redline ? 1 : 0;
        _bus[_outReverser] = _reverser * 100;
        _bus[_outRunning] = _state == TurbofanState.Running ? 1 : 0;
        _bus[_outState] = (double)_state;
        _bus[_outStarter] = _starter ? 1 : 0;
        _bus[_outIgnition] = _ignition ? 1 : 0;
        _bus[_outIgniters] = _igniters;
        _bus[_outStarved] = _starved ? 1 : 0;
        _bus[_outIdleMode] = (double)_idleMode;
        _bus[_outN1Limit] = _n1Limit;
        _bus[_outN1Max] = _n1Max;
        _bus[_outN1Corrected] = _n1Corrected;
        _bus[_outRatingMode] = (double)_ratingModeNow;
    }

    /// <summary>Core speed on the running working line: ~61 % N2 at ground idle, ~98 % at take-off.</summary>
    private double N2FromN1(double n1) => _def.N2Offset + _def.N2PerN1 * n1;

    /// <summary>
    /// Sub-idle fan speed for a core speed (estimate): the fan barely turns at light-off (~4 % N1 at 25 % N2,
    /// cf. JSBSim's 5 % / 25 % ignition point) and reaches ground idle N1 together with ground idle N2.
    /// </summary>
    private double N1FromSubIdleN2(double n2) =>
        n2 <= 0 ? 0 : _def.IdleN1 * Math.Pow(Math.Min(n2, _groundIdleN2) / _groundIdleN2, 1.8);
}
