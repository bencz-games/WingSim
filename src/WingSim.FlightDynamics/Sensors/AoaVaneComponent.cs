using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Executive;
using WingSim.Sdk.Control;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Sensors;

/// <summary>
/// An angle-of-attack vane (<c>"type": "sensor.aoa_vane"</c>, research 14 A4 §3): a weathervane on the side of the nose
/// that aligns with the <b>local</b> flow, not with the freestream.
/// <list type="bullet">
/// <item>Local flow at the pivot: the air velocity of the point (pitch rate adds q·x/V), its angle in the vertical plane
/// α_l = atan2(w, u) amplified by the fuselage upwash k_up; plus the crossflow of sideslip, side·k_β·β, so the left and
/// right vanes split in a sideslip; plus the installation offset.</item>
/// <item>Vane dynamics: a second-order system whose aerodynamic stiffness grows with the dynamic pressure,
/// ω_n = ω_ref·√(q̄/q̄_ref), with damping ζ; below a minimum speed the friction holds the vane where it is.</item>
/// <item>The resolver through a <see cref="Sensor"/> stage with the A1 failure modes on <c>failures.aoa.N</c>: frozen
/// (ice or water in the bearing: XL888T, BEA D-AXLA 2010), bias (a bent vane), railed.</item>
/// </list>
/// Output <c>aoa.N.angle_deg</c> (the vane angle, what the ADR reads before its own correction to the aircraft α).
/// </summary>
public sealed class AoaVaneComponent : SensorComponent
{
    private readonly AoaVaneDefinition _def;
    private readonly Vec3d _position;
    private Sensor _resolver = null!;
    private VariableBus _bus = null!;
    private VarHandle _out;
    private double _angle, _rate;
    private bool _initialised;

    /// <summary>Builds the vane.</summary>
    /// <param name="definition">The <c>sensor.aoa_vane</c> entry.</param>
    public AoaVaneComponent(AoaVaneDefinition definition) : base(definition.Name)
    {
        _def = definition;
        _position = Vec(definition.Position);
    }

    /// <summary>Vane angle before the resolver (the mechanical position), rad.</summary>
    public double VaneAngle => _angle;

    /// <inheritdoc />
    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        int n = _def.Index;
        _out = bus.Register($"aoa.{n}.angle_deg", "deg", 0, Name, "AoA vane angle (local flow, before the ADR's correction)");
        _resolver = CreateSensorStage(bus, $"failures.aoa.{n}", Seed(Name, (ulong)n),
            $"AoA vane {n}: 1 frozen, 2 bias, 5 railed (SensorFailure)");
        _resolver.Quantum = _def.QuantumDeg;
        _resolver.Minimum = _def.RangeDeg[0];
        _resolver.Maximum = _def.RangeDeg[1];
        _resolver.FailureBias = _def.FailureBiasDeg;
    }

    /// <inheritdoc />
    public override void Repair() => _initialised = false;

    /// <summary>The angle the local flow would hold the vane at, rad.</summary>
    /// <param name="frame">The true state.</param>
    /// <returns>Equilibrium vane angle, rad.</returns>
    public double EquilibriumAngle(SensorFrame frame)
    {
        var v = frame.AirVelocityAt(_position);
        double local = v.X * v.X + v.Z * v.Z > 1 ? Math.Atan2(v.Z, v.X) : 0;
        return _def.Upwash * local + _def.OffsetDeg * MathUtil.DegToRad + _def.Side * _def.SideslipGain * frame.Beta;
    }

    /// <inheritdoc />
    protected override void Measure(StepContext env, SensorFrame frame)
    {
        double target = EquilibriumAngle(frame);
        double eas = Math.Sqrt(2 * frame.DynamicPressure / Environment.Atmosphere.StandardAtmosphere.SeaLevelDensity) * Units.MpsToKnots;
        double dt = frame.Dt;
        if (!_initialised || dt <= 0)
        {
            bool first = !_initialised;
            if (eas >= _def.MinimumSpeedKt || first)
                _angle = target;
            _rate = 0;
            _initialised = true;
            if (first)
                _resolver.Reset(Math.Clamp(_angle * MathUtil.RadToDeg, _def.RangeDeg[0], _def.RangeDeg[1]));
        }
        else if (eas >= _def.MinimumSpeedKt)
        {
            double wn = 2 * Math.PI * _def.NaturalFrequencyHz * eas / _def.ReferenceSpeedKt;
            // Exact discretisation of the damped oscillator over the step (stable for any ω_n·dt).
            Advance(ref _angle, ref _rate, target, wn, _def.Damping, dt);
        }
        else
        {
            _rate = 0; // friction holds the vane
        }
        double min = _def.RangeDeg[0] * MathUtil.DegToRad, max = _def.RangeDeg[1] * MathUtil.DegToRad;
        if (_angle < min || _angle > max)
        {
            _angle = Math.Clamp(_angle, min, max);
            _rate = 0;
        }
        _bus[_out] = _resolver.Update(_angle * MathUtil.RadToDeg, dt);
    }

    /// <summary>
    /// Advances x'' = ω²(x_eq − x) − 2ζω·x' by <paramref name="dt"/> with the x_eq held: the closed-form solution of the
    /// underdamped (or critically damped) oscillator, so the step never destabilises a stiff vane.
    /// </summary>
    /// <param name="x">Position, advanced in place.</param>
    /// <param name="v">Rate, advanced in place.</param>
    /// <param name="target">Equilibrium position.</param>
    /// <param name="wn">Natural frequency, rad/s.</param>
    /// <param name="zeta">Damping ratio (0 &lt; ζ ≤ 1).</param>
    /// <param name="dt">Step, s.</param>
    internal static void Advance(ref double x, ref double v, double target, double wn, double zeta, double dt)
    {
        double e = x - target;
        zeta = Math.Clamp(zeta, 0.01, 0.999);
        double wd = wn * Math.Sqrt(1 - zeta * zeta);
        double decay = Math.Exp(-zeta * wn * dt);
        double c = Math.Cos(wd * dt), s = Math.Sin(wd * dt);
        double b = (v + zeta * wn * e) / wd;
        double eNew = decay * (e * c + b * s);
        double vNew = decay * ((-zeta * wn) * (e * c + b * s) + (-e * wd * s + b * wd * c));
        x = target + eNew;
        v = vNew;
    }
}
