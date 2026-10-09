using WingSim.Aircraft.Aerodynamics;
using WingSim.Aircraft.FlightModel;
using WingSim.Core.Mathematics;
using WingSim.Physics.RigidBody;

namespace WingSim.Tests;

/// <summary>Whole-aircraft aerodynamic coefficients (thrust and gear excluded), body axes about the CG.</summary>
public readonly record struct AeroCoefficients(double Lift, double Drag, double Side, double Roll, double Pitch, double Yaw);

/// <summary>
/// Freezes a flight condition and evaluates the aerodynamic components only (surfaces and bodies) with
/// every lagged state settled onto its quasi-steady value — the numerical wind tunnel used to extract
/// stability derivatives (doc 01 §1 methodology, P0-1). It never advances time.
/// </summary>
public sealed class AeroProbe
{
    private readonly SimHarness _sim;
    private readonly AircraftFlightModel _fm;
    private readonly RigidBodyState _base;
    private readonly double _alpha, _beta, _speed;

    /// <param name="sim">Harness frozen at the flight condition.</param>
    /// <param name="heightMsl">Optionally moves the frozen state vertically (ground-effect sweeps).</param>
    public AeroProbe(SimHarness sim, double? heightMsl = null)
    {
        _sim = sim;
        _fm = sim.Aircraft.FlightModel;
        _base = sim.Aircraft.State;
        if (heightMsl is { } h)
            _base = _base with { PositionEcef = Core.Geodesy.Wgs84.GeodeticToEcef(_base.Geodetic with { Height = h }) };
        var v = _base.VelocityBody;
        _speed = v.Length;
        _alpha = Math.Atan2(v.Z, v.X);
        _beta = Math.Asin(v.Y / _speed);
    }

    public double Alpha => _alpha;
    public double Speed => _speed;
    public double S => _fm.Document.Reference.WingArea;
    public double B => _fm.Document.Reference.Span;
    public double C => _fm.Document.Reference.Chord;

    /// <summary>Optional filter: only components whose name passes contribute (component breakdowns).</summary>
    public Func<FlightComponent, bool>? Include { get; set; }

    /// <summary>When false the downwash keeps its current (lagged) value: the difference gives Cmα̇.</summary>
    public bool QuasiSteady { get; set; } = true;

    /// <summary>Evaluates at the frozen condition with increments (radians, rad/s) on α, β and body rates.</summary>
    public AeroCoefficients Evaluate(double dAlpha = 0, double dBeta = 0, double p = 0, double q = 0, double r = 0) =>
        EvaluateAt(_speed, dAlpha, dBeta, p, q, r);

    /// <summary>Evaluates at another true airspeed (Mach sweeps), same attitude and position.</summary>
    public AeroCoefficients EvaluateAt(double speed, double dAlpha = 0, double dBeta = 0, double p = 0, double q = 0, double r = 0)
    {
        double a = _alpha + dAlpha, b = _beta + dBeta;
        var vBody = new Vec3d(speed * Math.Cos(a) * Math.Cos(b), speed * Math.Sin(b), speed * Math.Sin(a) * Math.Cos(b));
        var earthRate = _base.BodyToEcef.InverseRotate(Core.Geodesy.Wgs84.EarthRotationEcef);
        var state = _base with
        {
            VelocityEcef = _base.BodyToEcef.Rotate(vBody),
            AngularVelocityBody = earthRate + new Vec3d(p, q, r),
        };

        Wrench loads = default;
        int iterations = QuasiSteady ? 4 : 1;
        for (int k = 0; k < iterations; k++)
        {
            _fm.BeginStep(state, 0, SimHarness.Dt);
            if (QuasiSteady)
            {
                foreach (var c in _fm.Components)
                    if (c is AeroSurfaceComponent s)
                        s.SettleLaggedStates();
            }
            loads = Sum(state);
        }

        double qbar = 0.5 * _fm.CurrentStep.Air.Density * speed * speed;
        var f = loads.Force;
        double lift = -f.Z * Math.Cos(a) + f.X * Math.Sin(a);
        double drag = -f.X * Math.Cos(a) - f.Z * Math.Sin(a);
        return new AeroCoefficients(
            lift / (qbar * S), drag / (qbar * S), f.Y / (qbar * S),
            loads.Moment.X / (qbar * S * B), loads.Moment.Y / (qbar * S * C), loads.Moment.Z / (qbar * S * B));
    }

    private Wrench Sum(in RigidBodyState state)
    {
        var windEcef = _fm.CurrentStep.NedToEcef.Rotate(_fm.CurrentStep.WindNed);
        var air = state.BodyToEcef.InverseRotate(state.VelocityEcef - windEcef);
        var ctx = new LoadContext(state, _fm.CurrentStep, air, state.AngularVelocityRelativeToEarthBody);
        // Every aerodynamic component is evaluated (the wing's lift drives the tail downwash) but only the
        // included ones are summed.
        var loads = new Wrench();
        var ignored = new Wrench();
        foreach (var c in _fm.Components)
        {
            if (c is not (AeroSurfaceComponent or AeroBodyComponent))
                continue;
            if (Include is { } inc && !inc(c))
                c.AddLoads(ctx, ref ignored, true);
            else
                c.AddLoads(ctx, ref loads, true);
        }
        return loads;
    }

    /// <summary>Central difference of a coefficient with respect to one input.</summary>
    public static double Derivative(Func<AeroCoefficients, double> coefficient, Func<double, AeroCoefficients> at, double h)
        => (coefficient(at(h)) - coefficient(at(-h))) / (2 * h);

    public double CLalpha() => Derivative(c => c.Lift, d => Evaluate(dAlpha: d), 1 * MathUtil.DegToRad);
    public double CmAlpha() => Derivative(c => c.Pitch, d => Evaluate(dAlpha: d), 1 * MathUtil.DegToRad);
    public double CYbeta() => Derivative(c => c.Side, d => Evaluate(dBeta: d), 1 * MathUtil.DegToRad);
    public double ClBeta() => Derivative(c => c.Roll, d => Evaluate(dBeta: d), 1 * MathUtil.DegToRad);
    public double CnBeta() => Derivative(c => c.Yaw, d => Evaluate(dBeta: d), 1 * MathUtil.DegToRad);

    /// <summary>Roll damping per unit pb/2V.</summary>
    public double ClP() => Derivative(c => c.Roll, d => Evaluate(p: d), 0.02) * 2 * _speed / B;
    public double CnP() => Derivative(c => c.Yaw, d => Evaluate(p: d), 0.02) * 2 * _speed / B;
    public double CnR() => Derivative(c => c.Yaw, d => Evaluate(r: d), 0.02) * 2 * _speed / B;
    public double ClR() => Derivative(c => c.Roll, d => Evaluate(r: d), 0.02) * 2 * _speed / B;

    /// <summary>Pitch damping per unit qc̄/2V.</summary>
    public double CmQ() => Derivative(c => c.Pitch, d => Evaluate(q: d), 0.02) * 2 * _speed / C;

    /// <summary>Evaluates with surface variables temporarily overridden (restored afterwards).</summary>
    public AeroCoefficients WithSurfaces(params (string Var, double Value)[] settings) => WithSurfacesAt(0, settings);

    /// <summary>Same as <see cref="WithSurfaces"/> at an α increment (rad).</summary>
    public AeroCoefficients WithSurfacesAt(double dAlpha, params (string Var, double Value)[] settings)
    {
        var saved = new double[settings.Length];
        for (int i = 0; i < settings.Length; i++)
        {
            saved[i] = _sim[settings[i].Var];
            _sim[settings[i].Var] = settings[i].Value;
        }
        var result = Evaluate(dAlpha);
        for (int i = 0; i < settings.Length; i++)
            _sim[settings[i].Var] = saved[i];
        return result;
    }
}
