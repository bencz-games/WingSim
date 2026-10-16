using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Initialization;

/// <summary>
/// A propulsion component the trim can hold in steady state: with <see cref="HoldSteadyState"/> set,
/// <see cref="FlightComponent.PreStep"/> jumps straight to the steady operating point for the current
/// inputs instead of integrating spool dynamics (JSBSim's <c>tpTrim</c> phase, <c>FGTurbine.cpp</c>).
/// </summary>
public interface ITrimmablePropulsion
{
    /// <summary>Skip the spool lag: rotor speeds, thrust and EGT take their steady values each step.</summary>
    bool HoldSteadyState { get; set; }

    /// <summary>Throttle lever variable the trim adjusts.</summary>
    VarHandle ThrottleHandle { get; }
}

/// <summary>How a trim speed is specified.</summary>
public enum TrimSpeedKind
{
    /// <summary>True airspeed, m/s.</summary>
    TrueAirspeed,

    /// <summary>Calibrated (indicated, no instrument error) airspeed, knots.</summary>
    CalibratedKnots,

    /// <summary>Mach number.</summary>
    Mach,
}

/// <summary>Airspeed target for a trim.</summary>
public readonly record struct TrimSpeed(TrimSpeedKind Kind, double Value)
{
    public static TrimSpeed Tas(double metresPerSecond) => new(TrimSpeedKind.TrueAirspeed, metresPerSecond);
    public static TrimSpeed Kcas(double knots) => new(TrimSpeedKind.CalibratedKnots, knots);
    public static TrimSpeed FromMach(double mach) => new(TrimSpeedKind.Mach, mach);
}

/// <summary>Which surface balances the pitching moment.</summary>
public enum TrimPitchEffector
{
    /// <summary>Stabilizer trimmed, elevator held where it is (column neutral) — how an airliner is flown.</summary>
    Stabilizer,

    /// <summary>Stabilizer held, elevator deflected (aircraft without a trimmable stabilizer).</summary>
    Elevator,
}

/// <summary>Steady flight condition to trim for. The configuration (flaps, gear, mass) is whatever the bus holds.</summary>
/// <param name="Position">Latitude/longitude and altitude above the ellipsoid (m) of the CG.</param>
/// <param name="HeadingRad">True heading (wings level, no sideslip: equals the air track).</param>
/// <param name="Speed">Airspeed target.</param>
/// <param name="FlightPathAngleRad">Air-relative flight-path angle, positive climbing.</param>
public readonly record struct TrimCondition(GeodeticPosition Position, double HeadingRad, TrimSpeed Speed, double FlightPathAngleRad = 0);

/// <summary>Solver settings. Variable names are the standard ones of the aircraft package conventions.</summary>
public sealed class TrimOptions
{
    public TrimPitchEffector Effector { get; set; } = TrimPitchEffector.Stabilizer;
    public IReadOnlyList<string> StabilizerSurfaces { get; set; } = ["surfaces.stabilizer.deg"];
    public IReadOnlyList<string> ElevatorSurfaces { get; set; } = ["surfaces.elevator.L.deg", "surfaces.elevator.R.deg"];

    /// <summary>Search limits for the pitch effector (deg) and the angle of attack (deg).</summary>
    public double EffectorMinDeg { get; set; } = -25;
    public double EffectorMaxDeg { get; set; } = 25;
    public double AlphaMinDeg { get; set; } = -8;
    public double AlphaMaxDeg { get; set; } = 20;

    public int MaxIterations { get; set; } = 40;

    /// <summary>Optional per-iteration diagnostics.</summary>
    public Action<string>? Log { get; set; }

    /// <summary>Convergence: linear accelerations (m/s²) and pitch acceleration (rad/s²).</summary>
    public double AccelerationTolerance { get; set; } = 2e-5;
    public double PitchAccelerationTolerance { get; set; } = 2e-7;

    /// <summary>
    /// Each evaluation runs this many <see cref="FlightDynamicsModel.BeginStep"/> + first-stage load passes with a
    /// long step so lagged component states (downwash, engine) reach their steady values for the candidate.
    /// </summary>
    public int SettlePasses { get; set; } = 8;
    public double SettleDt { get; set; } = 2.0;
}

/// <summary>Result of <see cref="TrimSolver.Solve"/>.</summary>
public sealed class TrimResult
{
    public bool Converged { get; init; }
    public int Iterations { get; init; }

    /// <summary>Trimmed rigid-body state (wings level, velocity and attitude fixed in the local NED frame).</summary>
    public RigidBodyState State { get; init; }

    public double AlphaRad { get; init; }
    public double PitchRad { get; init; }
    public double TrueAirspeed { get; init; }
    public double Mach { get; init; }

    /// <summary>Surface positions written to the bus (deg).</summary>
    public double StabilizerDeg { get; init; }
    public double ElevatorDeg { get; init; }

    /// <summary>Throttle lever position (0..1) and the resulting N1 of the first engine (%), when it has one.</summary>
    public double Throttle { get; init; }
    public double N1 { get; init; }

    /// <summary>Residual along-path and path-normal accelerations (m/s²) and pitch acceleration (rad/s²).</summary>
    public double AlongPathResidual { get; init; }
    public double NormalResidual { get; init; }
    public double PitchAccelerationResidual { get; init; }

    public string Message { get; init; } = "";

    public override string ToString() =>
        FormattableString.Invariant($"{(Converged ? "trimmed" : "NOT trimmed")} in {Iterations} it: alpha {AlphaRad * MathUtil.RadToDeg:0.000}° pitch {PitchRad * MathUtil.RadToDeg:0.000}° ") +
        FormattableString.Invariant($"stab {StabilizerDeg:0.000}° elev {ElevatorDeg:0.000}° throttle {Throttle:0.0000} N1 {N1:0.0}% TAS {TrueAirspeed:0.00} m/s M{Mach:0.000} ") +
        FormattableString.Invariant($"residual {AlongPathResidual:0.0e0}/{NormalResidual:0.0e0} m/s² {PitchAccelerationResidual:0.0e0} rad/s² {Message}");
}

/// <summary>
/// Longitudinal trim on the complete flight model, in the spirit of JSBSim's <c>FGTrim</c> (u̇→throttle,
/// ẇ→α, q̇→pitch control; <c>FGTrim.cpp</c>) but solved simultaneously by Newton's method with a
/// finite-difference Jacobian.
/// <para>
/// Unknowns: angle of attack, pitch effector (stabilizer or elevator, written directly to the surface
/// variables) and throttle. Residuals: the along-path and path-normal accelerations relative to the local
/// level frame and the pitch acceleration, computed with exactly the equations of motion the integrator uses
/// (rotating ECEF, Coriolis, centrifugal, J2 gravity, gyroscopic coupling). "Steady" means the NED velocity
/// and the attitude relative to NED are constant, so the trimmed aircraft follows the curvature of the
/// Earth at constant altitude instead of flying a straight line into space (≈15 m of climb per minute at
/// cruise speed if that were ignored).
/// </para>
/// No time is integrated. Each evaluation runs <see cref="FlightDynamicsModel.BeginStep"/> and the
/// first-stage loads a few times on the candidate state so lagged component states settle; the final
/// evaluation is at the solution, so the components are left initialised for it.
/// </summary>
public sealed class TrimSolver
{
    private const double PitchResidualScale = 100; // m: makes q̇ commensurate with linear accelerations

    private readonly FlightDynamicsModel _model;
    private readonly Aerodynamics.AeroSurfaceComponent[] _surfaces;
    private readonly VariableBus _bus;
    private readonly TrimOptions _options;
    private readonly VarHandle[] _effector;
    private readonly VarHandle[] _held;
    private readonly ITrimmablePropulsion[] _engines;

    public TrimSolver(FlightDynamicsModel model, VariableBus bus, TrimOptions? options = null)
    {
        _model = model;
        _bus = bus;
        _options = options ?? new TrimOptions();
        var stab = Resolve(_options.StabilizerSurfaces);
        var elevator = Resolve(_options.ElevatorSurfaces);
        (_effector, _held) = _options.Effector == TrimPitchEffector.Stabilizer ? (stab, elevator) : (elevator, stab);
        if (_effector.Length == 0)
            throw new InvalidOperationException($"Trim: none of the {_options.Effector} surface variables exist on the bus.");
        _engines = model.Components.OfType<ITrimmablePropulsion>().Where(e => e.ThrottleHandle.IsValid).ToArray();
        _surfaces = model.Components.OfType<Aerodynamics.AeroSurfaceComponent>().ToArray();
    }

    private VarHandle[] Resolve(IReadOnlyList<string> names)
    {
        var list = new List<VarHandle>();
        foreach (string n in names)
        {
            if (_bus.TryResolve(n, out var h))
                list.Add(h);
        }
        return [.. list];
    }

    /// <summary>Solves for steady wings-level flight. The bus is left holding the trimmed surfaces and throttles.</summary>
    /// <param name="condition">Flight condition.</param>
    /// <param name="alphaGuessRad">Initial angle of attack.</param>
    /// <param name="throttleGuess">Initial throttle (0..1).</param>
    /// <param name="time">Simulation time passed to the flight model.</param>
    public TrimResult Solve(in TrimCondition condition, double alphaGuessRad = 0.04, double throttleGuess = 0.6, double time = 0)
    {
        foreach (var e in _engines)
            e.HoldSteadyState = true;
        bool meanWind = _model.MeanWindOnly;
        _model.MeanWindOnly = true;
        try
        {
            return SolveCore(condition, alphaGuessRad, throttleGuess, time);
        }
        finally
        {
            _model.MeanWindOnly = meanWind;
            foreach (var e in _engines)
                e.HoldSteadyState = false;
        }
    }

    private TrimResult SolveCore(in TrimCondition c, double alphaGuess, double throttleGuess, double time)
    {
        // Air data at the trim point (atmosphere and wind come from the flight model's own environment).
        var probe = RigidBodyState.FromGeodetic(c.Position, 0, 0, c.HeadingRad, new Vec3d(100, 0, 0));
        _model.BeginStep(probe, time, 0);
        var air = _model.CurrentStep.Air;
        var wind = _model.CurrentStep.WindNed;
        double tas = c.Speed.Kind switch
        {
            TrimSpeedKind.TrueAirspeed => c.Speed.Value,
            TrimSpeedKind.Mach => c.Speed.Value * air.SpeedOfSound,
            _ => TasFromCas(c.Speed.Value * Core.Units.Units.KnotsToMps, air.Pressure, air.SpeedOfSound),
        };

        double effectorGuess = double.IsFinite(_bus[_effector[0]]) ? _bus[_effector[0]] : 0;
        var x = new Vec3d(Math.Clamp(double.IsFinite(alphaGuess) ? alphaGuess : 0, Rad(_options.AlphaMinDeg), Rad(_options.AlphaMaxDeg)),
            Math.Clamp(effectorGuess, _options.EffectorMinDeg, _options.EffectorMaxDeg), Math.Clamp(double.IsFinite(throttleGuess) ? throttleGuess : 0.6, 0, 1));
        if (!(double.IsFinite(tas) && tas > 0 && double.IsFinite(air.SpeedOfSound) && air.Density > 0))
        {
            // No usable air here (the atmosphere model answered with something non-physical): nothing to trim, and
            // nothing may be written to the bus from it.
            return new TrimResult
            {
                Converged = false,
                State = probe,
                AlphaRad = x.X,
                PitchRad = x.X + c.FlightPathAngleRad,
                StabilizerDeg = _options.Effector == TrimPitchEffector.Stabilizer ? x.Y : 0,
                ElevatorDeg = _options.Effector == TrimPitchEffector.Elevator ? x.Y : 0,
                Throttle = x.Z,
                AlongPathResidual = double.NaN,
                NormalResidual = double.NaN,
                PitchAccelerationResidual = double.NaN,
                Message = FormattableString.Invariant($"no air data at {c.Position.Height:0} m (density {air.Density}, speed of sound {air.SpeedOfSound})"),
            };
        }
        var lower = new Vec3d(Rad(_options.AlphaMinDeg), _options.EffectorMinDeg, 0);
        var upper = new Vec3d(Rad(_options.AlphaMaxDeg), _options.EffectorMaxDeg, 1);
        var step = new Vec3d(1e-4, 1e-3, 1e-4);         // finite-difference increments
        var maxMove = new Vec3d(Rad(2), 2, 0.25);         // Newton step limits (keep the model in its smooth region)

        var r = Evaluate(c, tas, wind, x, time, out _);
        double norm = Norm(r);
        int iteration = 0;
        int scans = 0;
        bool converged = IsConverged(r);
        string message = double.IsFinite(norm) ? "" : "the flight model gives no finite loads at this condition";
        while (!converged && iteration < _options.MaxIterations && double.IsFinite(norm))
        {
            iteration++;
            // Forward-difference Jacobian, column by column.
            var j0 = (Evaluate(c, tas, wind, x + new Vec3d(step.X, 0, 0), time, out _) - r) / step.X;
            var j1 = (Evaluate(c, tas, wind, x + new Vec3d(0, step.Y, 0), time, out _) - r) / step.Y;
            var j2 = (Evaluate(c, tas, wind, x + new Vec3d(0, 0, step.Z), time, out _) - r) / step.Z;
            var jacobian = Mat3d.FromColumns(j0, j1, j2);
            double determinant = Determinant(jacobian);
            // A control with no grip at all here (its column is zero: thrust held at a rating limit above a lever
            // detent, a surface in a dead band) is moved across its range before the system is declared singular: the
            // A320's levers at the solver's default 0.6 sit above CL, where the FADEC already holds the CLB limit at
            // FL350, and the solution lies below the detent.
            if (!(Math.Abs(determinant) >= 1e-14) && TryRegainGrip(ref x, j0, j1, j2, lower, upper, ref scans))
            {
                r = Evaluate(c, tas, wind, x, time, out _);
                norm = Norm(r);
                converged = IsConverged(r);
                continue;
            }
            if (!(Math.Abs(determinant) >= 1e-14))
            {
                // Also a NaN determinant: the controls have no grip on the residuals here (no air to act on).
                message = "singular Jacobian (the controls cannot balance the forces at this condition)";
                break;
            }
            var dx = -(jacobian.Inverted() * r);
            if (!(double.IsFinite(dx.X) && double.IsFinite(dx.Y) && double.IsFinite(dx.Z)))
            {
                message = "non-finite Newton step";
                break;
            }
            double limit = Math.Max(Math.Max(Math.Abs(dx.X) / maxMove.X, Math.Abs(dx.Y) / maxMove.Y), Math.Abs(dx.Z) / maxMove.Z);
            if (limit > 1)
                dx /= limit;
            _options.Log?.Invoke(FormattableString.Invariant(
                $"trim it {iteration}: at alpha {x.X * MathUtil.RadToDeg:0.0000}° effector {x.Y:0.0000}° throttle {x.Z:0.00000} residual {r.X:0.0e0} {r.Y:0.0e0} {r.Z:0.0e0}; step {dx.X * MathUtil.RadToDeg:0.0000}° {dx.Y:0.0000}° {dx.Z:0.00000}"));

            // Backtracking line search on the residual norm.
            double lambda = 1;
            Vec3d candidate = x, rc = r;
            double nc = double.MaxValue;
            for (int k = 0; k < 8; k++, lambda *= 0.5)
            {
                candidate = Clamp(x + dx * lambda, lower, upper);
                rc = Evaluate(c, tas, wind, candidate, time, out _);
                nc = Norm(rc);
                if (nc < norm)
                    break;
            }
            if (!(nc < norm) && !IsConverged(rc))
            {
                message = AtLimit(candidate, lower, upper) ? "control at its limit" : "no further progress";
                if (double.IsFinite(nc))
                {
                    x = candidate;
                    r = rc;
                }
                break;
            }
            x = candidate;
            r = rc;
            norm = nc;
            converged = IsConverged(r);
            _options.Log?.Invoke(FormattableString.Invariant(
                $"trim it {iteration}: alpha {x.X * MathUtil.RadToDeg:0.0000}° effector {x.Y:0.0000}° throttle {x.Z:0.00000} residual {r.X:0.0e0} {r.Y:0.0e0} {r.Z:0.0e0} (λ {lambda:0.###})"));
        }

        // Final evaluation at the solution: leaves the bus and the components in the trimmed condition.
        r = Evaluate(c, tas, wind, x, time, out var state);
        converged = IsConverged(r);
        double n1 = 0;
        foreach (var e in _engines)
        {
            if (e is Propulsion.TurbofanComponent t)
            {
                n1 = t.N1;
                break;
            }
        }
        double heldValue = _held.Length > 0 ? _bus[_held[0]] : 0;
        return new TrimResult
        {
            Converged = converged,
            Iterations = iteration,
            State = state,
            AlphaRad = x.X,
            PitchRad = x.X + c.FlightPathAngleRad,
            TrueAirspeed = tas,
            Mach = tas / air.SpeedOfSound,
            StabilizerDeg = _options.Effector == TrimPitchEffector.Stabilizer ? x.Y : heldValue,
            ElevatorDeg = _options.Effector == TrimPitchEffector.Elevator ? x.Y : heldValue,
            Throttle = x.Z,
            N1 = n1,
            AlongPathResidual = r.X,
            NormalResidual = r.Y,
            PitchAccelerationResidual = r.Z / PitchResidualScale,
            Message = converged ? "" : message.Length > 0 ? message : "iteration limit",
        };
    }

    private bool IsConverged(Vec3d r) =>
        Math.Abs(r.X) < _options.AccelerationTolerance && Math.Abs(r.Y) < _options.AccelerationTolerance &&
        Math.Abs(r.Z) < _options.PitchAccelerationTolerance * PitchResidualScale;

    /// <summary>
    /// Residuals for x = (α, effector deg, throttle): along-path and path-normal acceleration relative to
    /// the local level frame, and pitch acceleration (scaled).
    /// </summary>
    private Vec3d Evaluate(in TrimCondition c, double tas, Vec3d windNed, Vec3d x, double time, out RigidBodyState state)
    {
        double alpha = x.X;
        double theta = alpha + c.FlightPathAngleRad;
        var bodyToNed = Quatd.FromEuler(0, theta, c.HeadingRad);
        var airBody = new Vec3d(tas * Math.Cos(alpha), 0, tas * Math.Sin(alpha));
        var airNed = bodyToNed.Rotate(airBody);
        var velocityNed = airNed + windNed;

        // Transport rate: angular velocity of the local NED frame relative to the Earth (NED axes).
        var geo = c.Position;
        double sinLat = Math.Sin(geo.Latitude);
        double w = 1 - Wgs84.EccentricitySquared * sinLat * sinLat;
        double rN = Wgs84.SemiMajorAxis / Math.Sqrt(w);                                  // prime vertical
        double rM = Wgs84.SemiMajorAxis * (1 - Wgs84.EccentricitySquared) / (w * Math.Sqrt(w)); // meridian
        var transport = new Vec3d(
            velocityNed.Y / (rN + geo.Height),
            -velocityNed.X / (rM + geo.Height),
            -velocityNed.Y * Math.Tan(geo.Latitude) / (rN + geo.Height));

        state = RigidBodyState.FromGeodetic(geo, 0, theta, c.HeadingRad, bodyToNed.InverseRotate(velocityNed), bodyToNed.InverseRotate(transport));

        foreach (var h in _effector)
            _bus[h] = x.Y;
        foreach (var e in _engines)
            _bus[e.ThrottleHandle] = x.Z;

        for (int pass = 0; pass < _options.SettlePasses; pass++)
        {
            _model.BeginStep(state, time, _options.SettleDt);
            _model.ComputeLoads(state, time, true);
            // Downwash, device and separation lags jump to their steady values (a trim has no history).
            foreach (var surface in _surfaces)
                surface.SettleLaggedStates();
        }
        var loads = _model.ComputeLoads(state, time, false);
        var mass = _model.Mass.Properties;

        // Equations of motion of RigidBodyIntegrator (rotating ECEF frame).
        var omegaEarth = Wgs84.EarthRotationEcef;
        var accelEcef = state.BodyToEcef.Rotate(loads.Force) / mass.Mass
                        + Wgs84.GravitationEcef(state.PositionEcef)
                        - 2.0 * Vec3d.Cross(omegaEarth, state.VelocityEcef)
                        - Vec3d.Cross(omegaEarth, Vec3d.Cross(omegaEarth, state.PositionEcef));
        var omega = state.AngularVelocityBody;
        var angularMomentum = mass.Inertia * omega + _model.InternalAngularMomentumBody;
        var angularAccel = mass.InverseInertia * (loads.Moment - Vec3d.Cross(omega, angularMomentum));

        // Constant NED velocity: d(C·v_ned)/dt = C·(ω_t × v_ned).
        var nedToEcef = Wgs84.NedToEcef(geo.Latitude, geo.Longitude);
        var residual = nedToEcef.InverseRotate(accelEcef) - Vec3d.Cross(transport, velocityNed);
        var along = airNed / tas;
        var down = new Vec3d(0, 0, 1);
        var normal = (down - along * Vec3d.Dot(down, along)).Normalized();
        return new Vec3d(Vec3d.Dot(residual, along), Vec3d.Dot(residual, normal), angularAccel.Y * PitchResidualScale);
    }

    /// <summary>True airspeed for a calibrated airspeed (subsonic isentropic flow, as the air-data computer).</summary>
    public static double TasFromCas(double cas, double staticPressure, double speedOfSound) =>
        AirDataRelations.MachFromCalibratedAirspeed(cas, staticPressure) * speedOfSound;

    private static double Rad(double deg) => deg * MathUtil.DegToRad;
    private static double Norm(Vec3d v) => v.Length;

    // Where a control without grip is tried next, as fractions of its range: the middle first, then the quarters and
    // eighths (the dead zone of a lever above a detent, or below an idle stop, is left on either side).
    private static readonly double[] ScanFractions = [0.5, 0.25, 0.75, 0.375, 0.125, 0.625, 0.875];

    /// <summary>
    /// Moves every control whose Jacobian column is zero (it changes no residual at all) to the next point of
    /// <see cref="ScanFractions"/> of its range; false once the scan is exhausted or when no column is dead (a genuinely
    /// singular system: the controls act but cannot balance).
    /// </summary>
    private static bool TryRegainGrip(ref Vec3d x, Vec3d j0, Vec3d j1, Vec3d j2, Vec3d lower, Vec3d upper, ref int scans)
    {
        if (scans >= ScanFractions.Length)
            return false;
        bool dead0 = j0.LengthSquared == 0, dead1 = j1.LengthSquared == 0, dead2 = j2.LengthSquared == 0;
        if (!dead0 && !dead1 && !dead2)
            return false;
        double f = ScanFractions[scans++];
        x = new Vec3d(
            dead0 ? lower.X + f * (upper.X - lower.X) : x.X,
            dead1 ? lower.Y + f * (upper.Y - lower.Y) : x.Y,
            dead2 ? lower.Z + f * (upper.Z - lower.Z) : x.Z);
        return true;
    }

    private static Vec3d Clamp(Vec3d v, Vec3d lo, Vec3d hi) =>
        new(Math.Clamp(v.X, lo.X, hi.X), Math.Clamp(v.Y, lo.Y, hi.Y), Math.Clamp(v.Z, lo.Z, hi.Z));

    private static bool AtLimit(Vec3d v, Vec3d lo, Vec3d hi) =>
        v.X <= lo.X || v.X >= hi.X || v.Y <= lo.Y || v.Y >= hi.Y || v.Z <= lo.Z || v.Z >= hi.Z;

    private static double Determinant(in Mat3d m) =>
        m.M11 * (m.M22 * m.M33 - m.M23 * m.M32) - m.M12 * (m.M21 * m.M33 - m.M23 * m.M31) + m.M13 * (m.M21 * m.M32 - m.M22 * m.M31);
}
