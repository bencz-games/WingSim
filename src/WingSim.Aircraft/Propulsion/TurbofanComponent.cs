using WingSim.Aircraft.FlightModel;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.Aircraft.Propulsion;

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

    private TurbofanState _state = TurbofanState.Running;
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

    public TurbofanComponent(TurbofanDefinition def) : base(def.Name)
    {
        _def = def;
        _position = Vec(def.Position);
        _direction = Vec(def.Direction).Normalized();
        _n1 = def.IdleN1;
        _groundIdleN2 = N2FromN1(def.IdleN1);
        _n2 = _groundIdleN2;
        _groundTimer = def.GroundIdleDelay;
    }

    public TurbofanDefinition Definition => _def;
    public TurbofanState State => _state;
    public double N1 => _n1;
    public double N2 => _n2;
    public double Egt => _egt;
    public double Thrust => _thrust;
    public IdleMode IdleMode => _idleMode;
    public override double FuelFlow => _fuelFlow;

    /// <summary>Combustion is established (starting, relighting or running).</summary>
    public bool IsLit => _state is TurbofanState.Running or TurbofanState.Starting or TurbofanState.Relight;

    public override Vec3d AngularMomentumBody =>
        _direction * (_def.SpoolInertia * _n1 / 100 * _def.N1Rpm100 * Core.Units.Units.RpmToRadPerSec);

    /// <inheritdoc/>
    public bool HoldSteadyState { get; set; }

    /// <inheritdoc/>
    public VarHandle ThrottleHandle => _throttle;

    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        _throttle = bus.Register(_def.ThrottleVar, "ratio");
        _reverseLever = bus.Register(_def.ReverserVar, "ratio");
        _startSwitch = Optional(bus, _def.StartSwitchVar, "enum", (double)EngineStartSwitch.Off);
        _fuelControl = Optional(bus, _def.FuelControlVar, "enum", 1);
        _ignitionSelect = Optional(bus, _def.IgnitionSelectVar, "enum", 1);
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
            "0 off, 1 cranking, 2 starting, 3 running, 4 shutdown, 5 flame-out, 6 windmilling, 7 relight");
        _outStarter = bus.Register(p + "starter", "bool", 0, Name, "Start valve open, starter driving N2");
        _outIgnition = bus.Register(p + "ignition", "bool", 0, Name, "Igniters firing");
        _outIgniters = bus.Register(p + "igniters", "count", 0, Name, "Number of igniters firing (0..2)");
        _outStarved = bus.Register(p + "starved", "bool", 0, Name, "Fuel control at RUN but no fuel reaching the engine");
        _outIdleMode = bus.Register(p + "idle_mode", "enum", 0, Name, "FADEC idle: 0 ground, 1 flight, 2 approach");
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
    }

    /// <summary>Puts the engine in the running state at its current idle (default start condition).</summary>
    public void StartRunning()
    {
        if (_state != TurbofanState.Running)
        {
            _state = TurbofanState.Running;
            _n1 = Math.Max(_n1, _def.IdleN1);
            _n2 = N2FromN1(_n1);
            _egt = double.NaN;
        }
        _lightOffTimer = 0;
        _starved = false;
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
        if (_bus is null)
            return;
        if (_fuelControl.IsValid) _bus[_fuelControl] = 0;
        if (_startSwitch.IsValid) _bus[_startSwitch] = (double)EngineStartSwitch.Off;
        if (_throttle.IsValid) _bus[_throttle] = 0;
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
        double tas = env.TrueAirspeed;
        double mach = tas / air.SpeedOfSound;
        double qbar = 0.5 * air.Density * tas * tas;

        // Cockpit controls (absent controls mean "fuel on, switch OFF": an engine without a start panel).
        bool fuelOn = !_fuelControl.IsValid || _bus[_fuelControl] >= 0.5;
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

        UpdateState(fuelOn, fed, onGround, env.AltitudeMsl, windmillN2, dt);

        if (_state == TurbofanState.Running)
            RunGoverned(env, dt, mach);
        else if (IsLit)
            RunStart(env, dt, mach, windmillN1, qbar);
        else
            RunUnlit(env, dt, fuelOn && fed, windmillN1, windmillN2, qbar);

        UpdateEgt(oat, dt);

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

        // Reverser sleeves: commanded by the reverse thrust lever.
        double reverseCmd = _bus[_reverseLever];
        double sleeveTarget = reverseCmd > 0.05 ? 1 : 0;
        _reverser = HoldSteadyState ? sleeveTarget : MathUtil.MoveTowards(_reverser, sleeveTarget, dt / _def.ReverserTransitTime);

        double target = reverseCmd > 0.05
            ? idle + (_def.ReverserMaxN1 - idle) * Math.Clamp((reverseCmd - 0.05) / 0.95, 0, 1) * _reverser
            : idle + (_def.MaxN1 - idle) * Math.Clamp(_bus[_throttle], 0, 1);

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
        double tsfc = (_def.TsfcBase + _def.TsfcMach * mach) * Math.Sqrt(theta) * LbPerLbfHourToKgPerNs;
        double delta = air.Pressure / StandardAtmosphere.SeaLevelPressure;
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

    private void UpdateEgt(double oat, double dt)
    {
        double target, tau;
        if (_state == TurbofanState.Running)
        {
            target = oat + _def.EgtBase + _def.EgtPerN1 * _n1;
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
        double lapse = Math.Pow(air.DensityRatio, _def.DensityExponent) * Math.Max(0.1, 1 - _def.MachLinear * mach + _def.MachQuadratic * mach * mach);
        double n = n1 / 100;
        return _def.RatedThrust * lapse * (Math.Pow(n, _def.ThrustExponent) + _def.IdleThrustTerm * n * (1 - n));
    }

    public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage) =>
        loads.AddForceAtPoint(_direction * _thrust, ctx.FromCg(_position));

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
