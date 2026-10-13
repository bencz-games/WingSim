using WingSim.Aircraft.FlightModel;
using WingSim.Aircraft.Packages;
using WingSim.Aircraft.Propulsion;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.Physics.Contact;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.Simulation;

/// <summary>
/// A flying (or rolling) aircraft: package runtime (variables + scripts), flight model and rigid-body
/// state. One fixed step = scripts → flight model environment → RK4 integration → outputs.
/// </summary>
public sealed class AircraftEntity : IDisposable
{
    private double _time;

    private AircraftEntity(AircraftInstance instance, AircraftFlightModel flightModel)
    {
        Instance = instance;
        FlightModel = flightModel;
    }

    /// <summary>Package runtime: variable bus and scripts.</summary>
    public AircraftInstance Instance { get; }

    /// <summary>The flight dynamics model (components, mass, weather coupling, air data).</summary>
    public AircraftFlightModel FlightModel { get; }

    /// <summary>The loaded package.</summary>
    public AircraftPackage Package => Instance.Package;

    /// <summary>Rigid-body state after the last step.</summary>
    public RigidBodyState State { get; private set; }

    /// <summary>State before the last step (the renderer interpolates between the two).</summary>
    public RigidBodyState PreviousState { get; private set; }

    /// <summary>Loads the package's flight model, binds it to a new bus, compiles and starts the scripts.</summary>
    public static AircraftEntity Create(AircraftPackage package, IGroundProvider ground, AtmosphereModel atmosphere,
        WindModel wind, Action<string>? log = null)
    {
        if (package.Manifest.FlightModel is not { } fmFile)
            throw new PackageException($"{package.Id}: package.json has no flightModel.");
        var fm = AircraftFlightModel.Load(Path.Combine(package.Directory, fmFile));
        fm.Ground = ground;
        fm.Weather.Atmosphere = atmosphere;
        fm.Weather.Wind = wind;
        if (package.Manifest.Cameras?.CockpitEye is { Length: 3 } eye)
            fm.PilotEyePoint = new Vec3d(eye[0], eye[1], eye[2]);
        var instance = AircraftInstance.Create(package, log, fm.Bind);
        return new AircraftEntity(instance, fm);
    }

    /// <summary>One fixed simulation step.</summary>
    public void Step(double dt)
    {
        Instance.Simulate(dt);
        var s = State;
        FlightModel.BeginStep(s, _time, dt);
        PreviousState = s;
        State = RigidBodyIntegrator.Step(s, FlightModel.Mass.Properties, FlightModel, _time, dt);
        _time += dt;
        FlightModel.EndStep(State, dt);
    }

    /// <summary>Per-frame (visual) script logic.</summary>
    public void Frame(double dt) => Instance.Frame(dt);

    /// <summary>Teleports the aircraft. Velocity is given in body axes relative to the ground.</summary>
    public void SetState(RigidBodyState state)
    {
        State = state;
        PreviousState = state;
    }

    /// <summary>
    /// Parks the aircraft on the ground at <paramref name="position"/> (height ignored) and lets the
    /// struts settle so the first rendered frame is already in static equilibrium. Engines are running at
    /// ground idle unless <paramref name="coldAndDark"/> is set.
    /// </summary>
    public void PlaceOnGround(GeodeticPosition position, double headingRad, double settleSeconds = 6.0, bool coldAndDark = false)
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
        var v = Instance.Variables;
        v["controls.gear.lever"] = 1;
        // The gear itself, not only the lever: placing an aircraft that last flew gear-up would otherwise drop
        // it on its belly from the extended-gear height (the reset showed up as a crash).
        if (v.TryResolve("gear.position", out var gearPosition)) v[gearPosition] = 1;
        double parking = v.TryResolve("controls.parking_brake", out var pb) ? v[pb] : 0;
        if (pb.IsValid) v[pb] = 1;

        // Start with the CG at the height that puts this package's extended gear just on the ground, pitched and
        // banked to the ground's slope there: on a sloped runway (Lukla: 12 %) a level aircraft would drop its
        // nose (uphill) or tail onto the surface with a step load that breaks the gear.
        double gearDepth = LowestGearBelowCg();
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
        SetState(RigidBodyState.FromGeodetic(start, roll, pitch, headingRad, Vec3d.Zero));

        // Quasi-static settle: the struts start fully extended, so releasing the full weight at once is a step
        // load whose dynamic overshoot (≈2× static) collapsed the main gear above ~75 t. During the first two
        // thirds the motion is bled off every step (an overdamped lowering, as onto jacks); the last third runs
        // free so the aircraft ends in true equilibrium.
        const double dt = 1.0 / 240.0;
        const double bleed = 0.95; // per step: ≈12 1/s of extra damping, ζ ≈ 0.6 on the gear's ~1.5 Hz mode
        int steps = (int)(settleSeconds / dt);
        for (int i = 0; i < steps; i++)
        {
            Step(dt);
            if (i < steps * 2 / 3)
            {
                var s = State;
                var earthRate = s.BodyToEcef.InverseRotate(Wgs84.EarthRotationEcef);
                SetState(s with
                {
                    VelocityEcef = s.VelocityEcef * bleed,
                    AngularVelocityBody = earthRate + (s.AngularVelocityBody - earthRate) * bleed,
                });
            }
        }
        var settled = State;
        SetState(settled with { VelocityEcef = Vec3d.Zero, AngularVelocityBody = settled.BodyToEcef.InverseRotate(Wgs84.EarthRotationEcef) });
        if (pb.IsValid) v[pb] = parking;
    }

    /// <summary>
    /// Starts in level flight at <paramref name="trueAirspeed"/>, wings level, gear up, trimmed with the
    /// <see cref="TrimSolver"/> for the configuration on the bus (flaps lever, mass). <paramref name="pitchRad"/>
    /// and <paramref name="n1"/> are the initial guesses, and the placement used as is when no trim exists for
    /// the condition (e.g. below the stall speed).
    /// </summary>
    public void PlaceInAir(GeodeticPosition position, double headingRad, double trueAirspeed, double pitchRad, double n1)
    {
        double throttleGuess = Math.Clamp((n1 - 25) / (101 - 25), 0, 1);
        var result = PlaceInAir(position, headingRad, TrimSpeed.Tas(trueAirspeed), 0, gearDown: false,
            alphaGuessRad: pitchRad, throttleGuess: throttleGuess);
        if (result.Converged)
            return;

        // No steady solution: keep the caller's attitude and power (legacy placement).
        foreach (var engine in FlightModel.Components.OfType<TurbofanComponent>())
            engine.SetN1(n1);
        double alpha = pitchRad;
        var velocityBody = new Vec3d(trueAirspeed * Math.Cos(alpha), 0, trueAirspeed * Math.Sin(alpha));
        SetState(RigidBodyState.FromGeodetic(position, 0, pitchRad, headingRad, velocityBody));
    }

    /// <summary>
    /// Starts in steady, wings-level flight trimmed on the full flight model: the cockpit controls (stabilizer
    /// trim, column, throttles) are set to the trimmed values through the package systems, the engines run at
    /// their steady N1 and the lagged component states are initialised, so the aircraft holds the condition
    /// hands-off. The flaps follow the flaps lever already on the bus and are settled before trimming.
    /// </summary>
    /// <param name="position">Latitude/longitude and altitude (m above the ellipsoid).</param>
    /// <param name="headingRad">True heading.</param>
    /// <param name="speed">Airspeed (TAS, CAS or Mach).</param>
    /// <param name="flightPathAngleRad">Air-relative flight-path angle (positive climbing).</param>
    /// <param name="gearDown">Landing gear down and locked instead of up.</param>
    /// <param name="grossMassKg">Optional gross mass, reached by adjusting the fuel load.</param>
    /// <param name="alphaGuessRad">Initial angle-of-attack guess.</param>
    /// <param name="throttleGuess">Initial throttle guess.</param>
    /// <param name="options">Solver options (pitch effector, limits, tolerances).</param>
    public TrimResult PlaceInAir(GeodeticPosition position, double headingRad, TrimSpeed speed, double flightPathAngleRad = 0,
        bool gearDown = false, double? grossMassKg = null, double alphaGuessRad = 0.04, double throttleGuess = 0.6,
        TrimOptions? options = null)
    {
        FlightModel.Repair();
        var v = Instance.Variables;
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
        SetState(RigidBodyState.FromGeodetic(position, 0, alphaGuessRad, headingRad, new Vec3d(100, 0, 0)));
        SettleSystems(90);

        var opts = options ?? DefaultTrimOptions();
        var solver = new TrimSolver(FlightModel, v, opts);
        var condition = new TrimCondition(position, headingRad, speed, flightPathAngleRad);
        var result = solver.Solve(condition, alphaGuessRad, throttleGuess, _time);
        if (!result.Converged)
            return result;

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
                result = solver.Solve(condition, result.AlphaRad, result.Throttle, _time);
                if (!result.Converged)
                    return result;
            }
        }

        // Publish the trimmed condition (air data, engine outputs) without advancing time.
        var engines = FlightModel.Components.OfType<ITrimmablePropulsion>().ToArray();
        foreach (var e in engines)
            e.HoldSteadyState = true;
        FlightModel.BeginStep(result.State, _time, 1.0);
        FlightModel.ComputeLoads(result.State, _time, true);
        FlightModel.EndStep(result.State, 0);
        foreach (var e in engines)
            e.HoldSteadyState = false;
        SetState(result.State);
        return result;
    }

    /// <summary>
    /// Cold and dark: every engine stopped with its fuel control at CUTOFF and its start switch OFF (the
    /// default start is engines running). Meant to be called after <see cref="PlaceOnGround"/>.
    /// </summary>
    public void SetColdAndDark()
    {
        foreach (var engine in FlightModel.Components.OfType<IStartableEngine>())
            engine.SetColdAndDark();
    }

    private const string StabTrimControl = "controls.stab_trim";
    private const string ColumnControl = "controls.pitch";
    private static readonly string[] NeutralControls = ["controls.pitch", "controls.roll", "controls.yaw", "controls.speedbrake.lever"];

    /// <summary>
    /// Runs the package systems (scripts) without the flight model until the bus stops changing, so actuators
    /// (flaps, slats, gear, trim) reach their commanded positions. The aircraft state and time do not change.
    /// </summary>
    private void SettleSystems(double maxSeconds)
    {
        const double dt = 1.0 / 240.0;
        var bus = Instance.Variables;
        var previous = new double[bus.Count];
        bus.CopyTo(previous);
        for (int second = 0; second < maxSeconds; second++)
        {
            for (int i = 0; i < 240; i++)
                Instance.Simulate(dt);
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
        var bus = Instance.Variables;
        double u0 = bus[control], s0 = SettleSurface(control, surface, u0);
        if (Math.Abs(s0 - target) < 1e-9)
            return true;
        double u1 = u0 + 0.5, s1 = SettleSurface(control, surface, u1);
        for (int k = 0; k < 10; k++)
        {
            if (Math.Abs(s1 - s0) < 1e-12)
                return false; // the control is saturated
            double u2 = u1 + (target - s1) * (u1 - u0) / (s1 - s0);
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
        var bus = Instance.Variables;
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
        const double dt = 1.0 / 240.0;
        var bus = Instance.Variables;
        bus[control] = value;
        double last = double.NaN;
        for (int i = 0; i < 240 * 200; i++)
        {
            Instance.Simulate(dt);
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
            hasStabilizer |= Instance.Variables.TryResolve(name, out _);
        if (!hasStabilizer)
            options.Effector = TrimPitchEffector.Elevator;
        return options;
    }

    /// <summary>
    /// Wheelbase (nose gear to main gear, m) and how far the nose gear's contact lies ahead of the CG (m), from this
    /// package's <c>gear.strut</c> components (the foremost strut is the nose gear, the aftmost the main gear); null
    /// for an aircraft without struts. The line-up position on a runway is computed from these.
    /// </summary>
    public (double Wheelbase, double NoseGearAheadOfCg)? GearBase()
    {
        double nose = double.MinValue, main = double.MaxValue;
        foreach (var e in FlightModel.Document.Components)
        {
            if (e.TryGetProperty("type", out var t) && t.GetString() == "gear.strut" && e.TryGetProperty("contact", out var c))
            {
                double x = c[0].GetDouble();
                nose = Math.Max(nose, x);
                main = Math.Min(main, x);
            }
        }
        return nose > main ? (nose - main, nose - FlightModel.Mass.Cg.X) : null;
    }

    /// <summary>
    /// Where to put this aircraft's CG so that its nose gear stands on a stand's stop point, parked on
    /// <paramref name="heading"/> (true, rad): the stop line marks where the nose wheel stops (ICAO Aerodrome Design
    /// Manual Part 4, stand markings). Without gear struts, 4 m behind the nose (the datum).
    /// </summary>
    public GeodeticPosition CgForNoseGearAt(GeodeticPosition stop, double heading)
    {
        double behind = GearBase()?.NoseGearAheadOfCg ?? -FlightModel.Mass.Cg.X - 4;
        var frame = new LocalTangentFrame(stop);
        var enu = new Vec3d(-Math.Sin(heading) * behind, -Math.Cos(heading) * behind, 0);
        return Wgs84.EcefToGeodetic(frame.LocalToEcef(enu)) with { Height = stop.Height };
    }

    /// <summary>
    /// Depth of the lowest wheel contact (extended gear) below the CG, from this package's <c>gear.strut</c>
    /// components; an aircraft without struts (skids) rests on its <c>contact.points</c>.
    /// </summary>
    private double LowestGearBelowCg()
    {
        double cgZ = FlightModel.Mass.Cg.Z;
        double? deepest = null;
        foreach (var e in FlightModel.Document.Components)
        {
            if (e.TryGetProperty("type", out var t) && t.GetString() == "gear.strut" && e.TryGetProperty("contact", out var c))
                deepest = Math.Max(deepest ?? double.MinValue, c[2].GetDouble() - cgZ);
        }
        if (deepest is { } gear)
            return gear;
        foreach (var e in FlightModel.Document.Components)
        {
            if (!e.TryGetProperty("type", out var t) || t.GetString() != "contact.points" || !e.TryGetProperty("points", out var points))
                continue;
            foreach (var p in points.EnumerateArray())
            {
                if (p.TryGetProperty("position", out var position))
                    deepest = Math.Max(deepest ?? double.MinValue, position[2].GetDouble() - cgZ);
            }
        }
        return deepest ?? 0;
    }

    /// <summary>Unloads the package scripts.</summary>
    public void Dispose() => Instance.Dispose();
}
