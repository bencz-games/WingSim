using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.GroundReactions;
using WingSim.FlightDynamics.Initialization;
using WingSim.FlightDynamics.Propulsion;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.Simulation;

/// <summary>
/// Initial conditions of an aircraft (JSBSim <c>FGInitialCondition</c> + the driver around <c>FGTrim</c>): parking on
/// the ground with the struts settled on a sloped surface, and steady flight trimmed on the full flight model with the
/// cockpit controls set through the package's own systems. It lives in the simulation layer, not in the flight model,
/// because it runs the package scripts (flap and trim actuators settle before trimming, and the control law is
/// inverted to find the trim-wheel setting), which the flight model does not host.
/// </summary>
internal sealed class AircraftPlacement(AircraftEntity aircraft)
{
    private const double Dt = 1.0 / 240.0;
    private const string StabTrimControl = "controls.stab_trim";
    private const string ColumnControl = "controls.pitch";
    private static readonly string[] NeutralControls = ["controls.pitch", "controls.roll", "controls.yaw", "controls.speedbrake.lever"];

    private FlightDynamicsModel FlightModel => aircraft.FlightModel;
    private VariableBus Bus => aircraft.Instance.Variables;

    /// <summary>See <see cref="AircraftEntity.PlaceOnGround"/>.</summary>
    public void OnGround(GeodeticPosition position, double headingRad, double settleSeconds, bool coldAndDark)
    {
        FlightModel.Repair();
        if (coldAndDark)
        {
            SetColdAndDark();
        }
        else
        {
            foreach (var engine in FlightModel.Components.OfType<IStartableEngine>())
                engine.StartRunning();
        }
        var v = Bus;
        v["controls.gear.lever"] = 1;
        // The gear itself, not only the lever: placing an aircraft that last flew gear-up would otherwise drop
        // it on its belly from the extended-gear height (the reset showed up as a crash).
        if (v.TryResolve("gear.position", out var gearPosition)) v[gearPosition] = 1;
        double parking = v.TryResolve("controls.parking_brake", out var pb) ? v[pb] : 0;
        if (pb.IsValid) v[pb] = 1;

        // Start with the CG at the height that puts this package's extended gear just on the ground, pitched and
        // banked to the ground's slope there: on a sloped runway (Lukla: 12 %) a level aircraft would drop its
        // nose (uphill) or tail onto the surface with a step load that breaks the gear.
        double gearDepth = LowestGearBelowCg(FlightModel);
        var ground = FlightModel.Ground.Query(Wgs84.GeodeticToEcef(position with { Height = 0 }));
        var frame = new LocalTangentFrame(position with { Height = 0 });
        double Slope(double bearing)
        {
            const double half = 10; // m either side of the CG
            var d = new Vec3d(Math.Sin(bearing) * half, Math.Cos(bearing) * half, 0);
            double ahead = FlightModel.Ground.Query(frame.LocalToEcef(d)).GroundElevation;
            double behind = FlightModel.Ground.Query(frame.LocalToEcef(-d)).GroundElevation;
            return Math.Atan2(ahead - behind, 2 * half);
        }
        double pitch = Slope(headingRad);
        double roll = -Slope(headingRad + Math.PI / 2); // ground rising to the right: right wing up (negative roll)
        var start = position with { Height = ground.GroundElevation + gearDepth / (Math.Cos(pitch) * Math.Cos(roll)) + 0.05 };
        aircraft.SetState(RigidBodyState.FromGeodetic(start, roll, pitch, headingRad, Vec3d.Zero));

        // Quasi-static settle: the struts start fully extended, so releasing the full weight at once is a step
        // load whose dynamic overshoot (≈2× static) collapsed the main gear above ~75 t. During the first two
        // thirds the motion is bled off every step (an overdamped lowering, as onto jacks); the last third runs
        // free so the aircraft ends in true equilibrium.
        const double bleed = 0.95; // per step: ≈12 1/s of extra damping, ζ ≈ 0.6 on the gear's ~1.5 Hz mode
        int steps = (int)(settleSeconds / Dt);
        for (int i = 0; i < steps; i++)
        {
            aircraft.Step(Dt);
            if (i < steps * 2 / 3)
            {
                var s = aircraft.State;
                var earthRate = s.BodyToEcef.InverseRotate(Wgs84.EarthRotationEcef);
                aircraft.SetState(s with
                {
                    VelocityEcef = s.VelocityEcef * bleed,
                    AngularVelocityBody = earthRate + (s.AngularVelocityBody - earthRate) * bleed,
                });
            }
        }
        var settled = aircraft.State;
        aircraft.SetState(settled with { VelocityEcef = Vec3d.Zero, AngularVelocityBody = settled.BodyToEcef.InverseRotate(Wgs84.EarthRotationEcef) });
        if (pb.IsValid) v[pb] = parking;
    }

    /// <summary>See <c>AircraftEntity.PlaceInAir</c> (legacy overload).</summary>
    public void InAirLegacy(GeodeticPosition position, double headingRad, double trueAirspeed, double pitchRad, double n1)
    {
        double throttleGuess = Math.Clamp((n1 - 25) / (101 - 25), 0, 1);
        var result = InAir(position, headingRad, TrimSpeed.Tas(trueAirspeed), 0, gearDown: false, grossMassKg: null,
            alphaGuessRad: pitchRad, throttleGuess: throttleGuess, options: null);
        if (result.Converged)
            return;

        // No steady solution: keep the caller's attitude and power (legacy placement).
        foreach (var engine in FlightModel.Components.OfType<TurbofanComponent>())
            engine.SetN1(n1);
        double alpha = pitchRad;
        var velocityBody = new Vec3d(trueAirspeed * Math.Cos(alpha), 0, trueAirspeed * Math.Sin(alpha));
        aircraft.SetState(RigidBodyState.FromGeodetic(position, 0, pitchRad, headingRad, velocityBody));
    }

    /// <summary>See <c>AircraftEntity.PlaceInAir</c> (trimmed overload).</summary>
    public TrimResult InAir(GeodeticPosition position, double headingRad, TrimSpeed speed, double flightPathAngleRad,
        bool gearDown, double? grossMassKg, double alphaGuessRad, double throttleGuess, TrimOptions? options)
    {
        FlightModel.Repair();
        var v = Bus;
        if (v.TryResolve("controls.gear.lever", out var lever)) v[lever] = gearDown ? 1 : 0;
        if (v.TryResolve("gear.position", out var gp)) v[gp] = gearDown ? 1 : 0;
        foreach (string axis in NeutralControls)
        {
            if (v.TryResolve(axis, out var h))
                v[h] = 0;
        }
        if (grossMassKg is { } m)
            FlightModel.Mass.SetGrossMass(m);
        foreach (var engine in FlightModel.Components.OfType<IStartableEngine>())
            engine.StartRunning();

        // A provisional state so every component has a sensible input while the systems settle.
        aircraft.SetState(RigidBodyState.FromGeodetic(position, 0, alphaGuessRad, headingRad, new Vec3d(100, 0, 0)));
        SettleSystems(90);

        var opts = options ?? DefaultTrimOptions();
        var solver = new TrimSolver(FlightModel, v, opts);
        var condition = new TrimCondition(position, headingRad, speed, flightPathAngleRad);
        double time = aircraft.Time;
        var result = solver.Solve(condition, alphaGuessRad, throttleGuess, time);
        if (!result.Converged)
            return PlaceUntrimmed(result, opts, time);

        // The solver moves the surface directly; find the cockpit control that holds it there through the
        // package's own control law (e.g. stabilizer trim units → stabilizer angle), then re-solve α and throttle
        // around the exact surface position the systems produce.
        bool stab = opts.Effector == TrimPitchEffector.Stabilizer;
        string surface = stab ? opts.StabilizerSurfaces[0] : opts.ElevatorSurfaces[0];
        // Without a trimmable stabilizer the elevator is held by the package's own pitch trim (trim tabs) when
        // controls.stab_trim moves it — hands off, like the stabilizer — and by the column otherwise.
        string control = stab || TrimMovesSurface(surface) ? StabTrimControl : ColumnControl;
        if (v.TryResolve(control, out var controlHandle) && v.TryResolve(surface, out var surfaceHandle))
        {
            for (int pass = 0; pass < 2; pass++)
            {
                double target = stab ? result.StabilizerDeg : result.ElevatorDeg;
                if (!InvertControl(controlHandle, surfaceHandle, target))
                {
                    return new TrimResult
                    {
                        Converged = false,
                        Message = FormattableString.Invariant($"{control} cannot hold {surface} at {target:0.00}°"),
                    };
                }
                result = solver.Solve(condition, result.AlphaRad, result.Throttle, time);
                if (!result.Converged)
                    return PlaceUntrimmed(result, opts, time);
            }
        }

        Publish(result.State, time);
        return result;
    }

    /// <summary>
    /// No steady flight exists for the requested condition (above the ceiling, below the stall speed, no air): the
    /// aircraft is placed at the nearest condition the solver reached (the requested speed and attitude, its best
    /// angle of attack, pitch effector and throttle), wings level and untrimmed, with the cockpit pitch trim set to
    /// hold that effector where the package's trim travel allows. Nothing non-finite is written: a value the solver
    /// could not give keeps what the bus held. The result says why, for the host to show.
    /// </summary>
    private TrimResult PlaceUntrimmed(TrimResult result, TrimOptions options, double time)
    {
        var bus = Bus;
        var s = result.State;
        static bool Finite(Vec3d v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
        var q = s.BodyToEcef;
        bool finiteState = Finite(s.PositionEcef) && Finite(s.VelocityEcef) && Finite(s.AngularVelocityBody) &&
                           double.IsFinite(q.W) && double.IsFinite(q.X) && double.IsFinite(q.Y) && double.IsFinite(q.Z) &&
                           s.VelocityEcef.Length > 0;
        bool stab = options.Effector == TrimPitchEffector.Stabilizer;
        double effector = stab ? result.StabilizerDeg : result.ElevatorDeg;
        string surface = stab ? options.StabilizerSurfaces[0] : options.ElevatorSurfaces[0];
        if (double.IsFinite(effector) && bus.TryResolve(StabTrimControl, out var trim) && bus.TryResolve(surface, out var surfaceHandle)
            && (stab || TrimMovesSurface(surface)))
        {
            // Best effort: the trim wheel that holds the solver's effector, or the end of its travel.
            double before = bus[trim];
            if (!InvertControl(trim, surfaceHandle, effector) && !double.IsFinite(bus[trim]))
                bus[trim] = before;
            if (aircraft.Package.Manifest.Cockpit?.TrimRange is [var lo, var hi])
                bus[trim] = Math.Clamp(bus[trim], lo, hi);
            SettleSurface(trim, surfaceHandle, bus[trim]);
        }
        foreach (var engine in FlightModel.Components.OfType<ITrimmablePropulsion>())
        {
            if (engine.ThrottleHandle.IsValid && double.IsFinite(result.Throttle))
                bus[engine.ThrottleHandle] = Math.Clamp(result.Throttle, 0, 1);
        }
        SanitiseSurfaces(options);
        if (finiteState)
            Publish(s, time);
        return new TrimResult
        {
            Converged = false,
            Iterations = result.Iterations,
            State = finiteState ? s : aircraft.State,
            AlphaRad = result.AlphaRad,
            PitchRad = result.PitchRad,
            TrueAirspeed = result.TrueAirspeed,
            Mach = result.Mach,
            StabilizerDeg = result.StabilizerDeg,
            ElevatorDeg = result.ElevatorDeg,
            Throttle = result.Throttle,
            N1 = result.N1,
            AlongPathResidual = result.AlongPathResidual,
            NormalResidual = result.NormalResidual,
            PitchAccelerationResidual = result.PitchAccelerationResidual,
            Message = "placed untrimmed: no steady flight here (" + result.Message + ")",
        };
    }

    /// <summary>The pitch surfaces the solver wrote: a non-finite value (no air to solve in) goes back to neutral.</summary>
    private void SanitiseSurfaces(TrimOptions options)
    {
        var bus = Bus;
        foreach (var list in (IReadOnlyList<string>[])[options.StabilizerSurfaces, options.ElevatorSurfaces])
        {
            foreach (string name in list)
            {
                if (bus.TryResolve(name, out var h) && !double.IsFinite(bus[h]))
                    bus[h] = 0;
            }
        }
    }

    /// <summary>Publishes a condition (air data, engine outputs) without advancing time and makes it the aircraft's state.</summary>
    private void Publish(RigidBodyState state, double time)
    {
        var engines = FlightModel.Components.OfType<ITrimmablePropulsion>().ToArray();
        foreach (var e in engines)
            e.HoldSteadyState = true;
        FlightModel.BeginStep(state, time, 1.0);
        FlightModel.ComputeLoads(state, time, true);
        FlightModel.EndStep(state, 0);
        foreach (var e in engines)
            e.HoldSteadyState = false;
        aircraft.SetState(state);
    }

    /// <summary>See <see cref="AircraftEntity.SetColdAndDark"/>.</summary>
    public void SetColdAndDark()
    {
        foreach (var engine in FlightModel.Components.OfType<IStartableEngine>())
            engine.SetColdAndDark();
    }

    /// <summary>
    /// Runs the package systems (scripts) without the flight model until the bus stops changing, so actuators
    /// (flaps, slats, gear, trim) reach their commanded positions. The aircraft state and time do not change.
    /// </summary>
    private void SettleSystems(double maxSeconds)
    {
        var bus = Bus;
        var previous = new double[bus.Count];
        bus.CopyTo(previous);
        for (int second = 0; second < maxSeconds; second++)
        {
            for (int i = 0; i < 240; i++)
                aircraft.Instance.Simulate(Dt);
            var now = bus.Values;
            double change = 0;
            for (int i = 0; i < now.Length; i++)
                change = Math.Max(change, Math.Abs(now[i] - previous[i]));
            now.CopyTo(previous);
            if (change < 1e-6)
                return;
        }
    }

    /// <summary>
    /// Finds the control value whose settled surface position equals <paramref name="target"/> (secant method on
    /// the package's control law), leaving the control and the surface there. False if it cannot be reached.
    /// </summary>
    private bool InvertControl(VarHandle control, VarHandle surface, double target)
    {
        var bus = Bus;
        double u0 = bus[control], s0 = SettleSurface(control, surface, u0);
        if (Math.Abs(s0 - target) < 1e-9)
            return true;
        double u1 = u0 + 0.5, s1 = SettleSurface(control, surface, u1);
        for (int k = 0; k < 10; k++)
        {
            if (Math.Abs(s1 - s0) < 1e-12)
                return false; // the control is saturated
            double u2 = u1 + (target - s1) * (u1 - u0) / (s1 - s0);
            if (!double.IsFinite(u2))
                return false; // a nearly flat control law (saturated): never write an infinite or NaN control
            (u0, s0) = (u1, s1);
            u1 = u2;
            s1 = SettleSurface(control, surface, u1);
            if (Math.Abs(s1 - target) < 1e-9)
                return true;
        }
        return Math.Abs(s1 - target) < 1e-6;
    }

    /// <summary>Whether <c>controls.stab_trim</c> exists and moves <paramref name="surface"/> through the package systems.</summary>
    private bool TrimMovesSurface(string surface)
    {
        var bus = Bus;
        if (!bus.TryResolve(StabTrimControl, out var trim) || !bus.TryResolve(surface, out var s))
            return false;
        double u = bus[trim];
        double s0 = SettleSurface(trim, s, u);
        double s1 = SettleSurface(trim, s, u + 0.5);
        SettleSurface(trim, s, u);
        return Math.Abs(s1 - s0) > 1e-6;
    }

    private double SettleSurface(VarHandle control, VarHandle surface, double value)
    {
        var bus = Bus;
        bus[control] = value;
        double last = double.NaN;
        for (int i = 0; i < 240 * 200; i++)
        {
            aircraft.Instance.Simulate(Dt);
            double now = bus[surface];
            if (now == last)
                break;
            last = now;
        }
        return bus[surface];
    }

    /// <summary>
    /// Trim on the stabilizer when the package has one (how an airliner is flown), otherwise on the elevator:
    /// the solver needs a pitch effector that exists on this aircraft.
    /// </summary>
    private TrimOptions DefaultTrimOptions()
    {
        var options = new TrimOptions();
        bool hasStabilizer = false;
        foreach (string name in options.StabilizerSurfaces)
            hasStabilizer |= Bus.TryResolve(name, out _);
        if (!hasStabilizer)
            options.Effector = TrimPitchEffector.Elevator;
        return options;
    }

    /// <summary>
    /// Wheelbase and nose-gear position ahead of the CG from the <c>gear.strut</c> components (the foremost strut is
    /// the nose gear, the aftmost the main gear); null without struts.
    /// </summary>
    public static (double Wheelbase, double NoseGearAheadOfCg)? GearBase(FlightDynamicsModel flightModel)
    {
        double nose = double.MinValue, main = double.MaxValue;
        foreach (var c in flightModel.Components)
        {
            if (c is LandingGearComponent gear)
            {
                double x = gear.Definition.Contact[0];
                nose = Math.Max(nose, x);
                main = Math.Min(main, x);
            }
        }
        return nose > main ? (nose - main, nose - flightModel.Mass.Cg.X) : null;
    }

    /// <summary>
    /// Depth of the lowest wheel contact (extended gear) below the CG from the <c>gear.strut</c> components; an
    /// aircraft without struts (skids) rests on its <c>contact.points</c>.
    /// </summary>
    private static double LowestGearBelowCg(FlightDynamicsModel flightModel)
    {
        double cgZ = flightModel.Mass.Cg.Z;
        double? deepest = null;
        foreach (var c in flightModel.Components)
        {
            if (c is LandingGearComponent gear)
                deepest = Math.Max(deepest ?? double.MinValue, gear.Definition.Contact[2] - cgZ);
        }
        if (deepest is { } wheels)
            return wheels;
        foreach (var c in flightModel.Components)
        {
            if (c is not ContactPointsComponent contacts)
                continue;
            foreach (var p in contacts.Definition.Points)
                deepest = Math.Max(deepest ?? double.MinValue, p.Position[2] - cgZ);
        }
        return deepest ?? 0;
    }
}
