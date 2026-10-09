using WingSim.Aircraft.FlightModel;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.Aircraft.Propulsion;

public sealed class TurbofanDefinition
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Engine number used in variable names (engines.{index}.*).</summary>
    public int Index { get; set; } = 1;

    /// <summary>Thrust application point (datum) and direction (body axes).</summary>
    public double[] Position { get; set; } = [0, 0, 0];
    public double[] Direction { get; set; } = [1, 0, 0];

    /// <summary>Sea-level static rated takeoff thrust, N.</summary>
    public double RatedThrust { get; set; }

    public double IdleN1 { get; set; } = 22;
    public double MaxN1 { get; set; } = 101;

    /// <summary>Additional flight-idle N1 per 10 km of altitude (FADEC raises idle with altitude).</summary>
    public double IdleN1PerTenKm { get; set; } = 8;

    /// <summary>N1 rpm at 100 %.</summary>
    public double N1Rpm100 { get; set; } = 3894;

    /// <summary>Spool time constants (s) at idle and at high power.</summary>
    public double SpoolTauIdle { get; set; } = 2.8;
    public double SpoolTauHigh { get; set; } = 0.9;

    /// <summary>Thrust fraction f(n) = n^ThrustExponent + IdleThrustTerm·n·(1−n), n = N1/100.</summary>
    public double ThrustExponent { get; set; } = 3.0;

    /// <summary>Keeps idle thrust realistic (≈3 % of rated at ground idle) without inflating mid-range thrust.</summary>
    public double IdleThrustTerm { get; set; } = 0.11;

    /// <summary>Thrust lapse: T/T0 = σ^DensityExponent · (1 − MachLinear·M + MachQuadratic·M²).</summary>
    public double DensityExponent { get; set; } = 1.0;
    public double MachLinear { get; set; } = 0.75;
    public double MachQuadratic { get; set; } = 0.55;

    /// <summary>TSFC = (Base + Mach·M)·√θ, in lb/(lbf·h).</summary>
    public double TsfcBase { get; set; } = 0.35;
    public double TsfcMach { get; set; } = 0.29;

    /// <summary>Minimum (idle) fuel flow at sea level, kg/h.</summary>
    public double IdleFuelFlow { get; set; } = 320;

    public double ReverserEfficiency { get; set; } = 0.40;
    public double ReverserMaxN1 { get; set; } = 82;
    public double ReverserTransitTime { get; set; } = 2.0;

    /// <summary>Low-pressure spool polar moment of inertia, kg·m² (gyroscopic coupling).</summary>
    public double SpoolInertia { get; set; } = 30;

    /// <summary>Windmilling: N1 per unit Mach with the engine flamed out, and the drag area of a windmilling fan, m².</summary>
    public double WindmillN1PerMach { get; set; } = 32;
    public double WindmillDragArea { get; set; } = 0.6;

    public string ThrottleVar { get; set; } = "";
    public string ReverserVar { get; set; } = "";
}

/// <summary>
/// High-bypass turbofan at the fidelity level of an engineering simulator's propulsion "deck":
/// N1 follows the FADEC target with a speed-dependent time constant (slow from idle), N2 is scheduled
/// from N1, thrust lapses with density and Mach, fuel flow from a TSFC model, translating-sleeve reverser.
/// </summary>
public sealed class TurbofanComponent : FlightComponent
{
    private const double LbPerLbfHourToKgPerNs = 0.45359237 / (4.4482216 * 3600);

    private readonly TurbofanDefinition _def;
    private readonly Vec3d _position;
    private readonly Vec3d _direction;
    private VariableBus _bus = null!;
    private VarHandle _throttle, _reverseLever;
    private VarHandle _outN1, _outN1Rpm, _outN2, _outThrust, _outFf, _outEgt, _outReverser, _outRunning;
    private bool _running = true;

    private double _n1;
    private double _reverser; // 0..1 sleeve position
    private double _thrust;
    private double _fuelFlow;

    public TurbofanComponent(TurbofanDefinition def) : base(def.Name)
    {
        _def = def;
        _position = Vec(def.Position);
        _direction = Vec(def.Direction).Normalized();
        _n1 = def.IdleN1;
    }

    public double N1 => _n1;
    public double Thrust => _thrust;
    public override double FuelFlow => _fuelFlow;
    public override Vec3d AngularMomentumBody =>
        _direction * (_def.SpoolInertia * _n1 / 100 * _def.N1Rpm100 * Core.Units.Units.RpmToRadPerSec);

    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        _throttle = bus.Register(_def.ThrottleVar, "ratio");
        _reverseLever = bus.Register(_def.ReverserVar, "ratio");
        string p = $"engines.{_def.Index}.";
        _outN1 = bus.Register(p + "n1_pct", "%", _def.IdleN1, Name);
        _outN1Rpm = bus.Register(p + "n1_rpm", "rpm", _def.IdleN1 / 100 * _def.N1Rpm100, Name);
        _outN2 = bus.Register(p + "n2_pct", "%", N2From(_def.IdleN1), Name);
        _outThrust = bus.Register(p + "thrust_n", "N", 0, Name);
        _outFf = bus.Register(p + "ff_kgph", "kg/h", 0, Name);
        _outEgt = bus.Register(p + "egt_c", "°C", 0, Name);
        _outReverser = bus.Register(p + "reverser_pct", "%", 0, Name);
        _outRunning = bus.Register(p + "running", "bool", 1, Name, "Combustion running (false after flame-out)");
    }

    /// <summary>Instantly sets N1 (initial conditions: engines already running at a power setting).</summary>
    public void SetN1(double n1) => _n1 = Math.Clamp(n1, _def.IdleN1, _def.MaxN1);

    public override void PreStep(StepContext env, in RigidBodyState state)
    {
        double dt = env.Dt;
        var air = env.Air;
        double mach = env.TrueAirspeed / air.SpeedOfSound;
        if (!env.FuelAvailable)
            _running = false; // fuel starvation → flame-out (restart logic comes with the engine state machine)

        if (!_running)
        {
            // Windmilling: the ram air keeps the fan turning slowly and the fan disc produces drag.
            double windmill = _def.WindmillN1PerMach * mach;
            _n1 = MathUtil.FirstOrderLag(_n1, windmill, 4.0, dt);
            _thrust = -0.5 * air.Density * env.TrueAirspeed * env.TrueAirspeed * _def.WindmillDragArea;
            _fuelFlow = 0;
            return;
        }

        double idle = _def.IdleN1 + _def.IdleN1PerTenKm * Math.Clamp(env.AltitudeMsl / 10_000, 0, 1.3);

        // Reverser sleeves: commanded by the reverse thrust lever.
        double reverseCmd = _bus[_reverseLever];
        double sleeveTarget = reverseCmd > 0.05 ? 1 : 0;
        _reverser = MathUtil.MoveTowards(_reverser, sleeveTarget, dt / _def.ReverserTransitTime);

        double target = reverseCmd > 0.05
            ? idle + (_def.ReverserMaxN1 - idle) * Math.Clamp((reverseCmd - 0.05) / 0.95, 0, 1) * _reverser
            : idle + (_def.MaxN1 - idle) * Math.Clamp(_bus[_throttle], 0, 1);

        double tau = MathUtil.Lerp(_def.SpoolTauIdle, _def.SpoolTauHigh, Math.Clamp((_n1 - idle) / (_def.MaxN1 - idle), 0, 1));
        if (target < _n1)
            tau *= 0.8; // deceleration is a little quicker
        _n1 = MathUtil.FirstOrderLag(_n1, target, tau, dt);
        _n1 = Math.Max(_n1, idle * 0.98);

        // Thrust at this flight condition (Mach from the true airspeed, not the ground speed).
        double sigma = air.DensityRatio;
        double lapse = Math.Pow(sigma, _def.DensityExponent) * Math.Max(0.1, 1 - _def.MachLinear * mach + _def.MachQuadratic * mach * mach);
        double n = _n1 / 100;
        double gross = _def.RatedThrust * lapse * (Math.Pow(n, _def.ThrustExponent) + _def.IdleThrustTerm * n * (1 - n));
        double reverseFactor = 1 - (1 + _def.ReverserEfficiency) * _reverser; // +1 sleeves stowed .. −eff deployed
        _thrust = gross * reverseFactor;

        double theta = air.Temperature / StandardAtmosphere.SeaLevelTemperature;
        double tsfc = (_def.TsfcBase + _def.TsfcMach * mach) * Math.Sqrt(theta) * LbPerLbfHourToKgPerNs;
        double delta = air.Pressure / StandardAtmosphere.SeaLevelPressure;
        _fuelFlow = Math.Max(tsfc * gross, _def.IdleFuelFlow / 3600 * delta);
    }

    public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage) =>
        loads.AddForceAtPoint(_direction * _thrust, ctx.FromCg(_position));

    public override void PostStep(StepContext env, in RigidBodyState state)
    {
        _bus[_outN1] = _n1;
        _bus[_outN1Rpm] = _n1 / 100 * _def.N1Rpm100;
        _bus[_outN2] = N2From(_n1);
        _bus[_outThrust] = _thrust;
        _bus[_outFf] = _fuelFlow * 3600;
        _bus[_outEgt] = env.Air.Temperature - 273.15 + 300 + 5.2 * _n1;
        _bus[_outReverser] = _reverser * 100;
        _bus[_outRunning] = _running ? 1 : 0;
    }

    /// <summary>Core speed follows the fan: ~60 % N2 at ground idle, ~98 % at takeoff.</summary>
    private static double N2From(double n1) => 51 + 0.47 * n1;
}
