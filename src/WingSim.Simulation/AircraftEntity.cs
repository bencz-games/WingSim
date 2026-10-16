using WingSim.Core.Diagnostics;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.Initialization;
using WingSim.Packages;
using WingSim.Physics.Contact;
using WingSim.Physics.RigidBody;
using WingSim.Simulation.Failures;
using WingSim.Simulation.Scenarios;

namespace WingSim.Simulation;

/// <summary>
/// A flying (or rolling) aircraft: package runtime (variables + scripts), flight model and rigid-body
/// state. One fixed step = scripts → flight model environment → RK4 integration → outputs. Initial conditions
/// (parked, trimmed in flight) are set up by <see cref="AircraftPlacement"/> behind <see cref="PlaceOnGround"/> and
/// <c>PlaceInAir</c>.
/// </summary>
public sealed class AircraftEntity : IDisposable
{
    private readonly AircraftPlacement _placement;
    private double _time;
    private bool _placing;
    // Instructor freezes (sim.freeze.*): the latched position and height they hold.
    private readonly Sdk.Variables.VarHandle _freezePosition, _freezeAltitude, _freezeFuel;
    private bool _positionHeld, _heightHeld;
    private double _heldLatitude, _heldLongitude, _heldHeight;

    private AircraftEntity(AircraftInstance instance, FlightDynamicsModel flightModel)
    {
        Instance = instance;
        FlightModel = flightModel;
        _placement = new AircraftPlacement(this);
        Failures = new FailureScheduler(instance.Variables);
        Instructor = new InstructorStation(this);
        var bus = instance.Variables;
        _freezePosition = bus.Resolve(AircraftInstance.FreezePositionVariable);
        _freezeAltitude = bus.Resolve(AircraftInstance.FreezeAltitudeVariable);
        _freezeFuel = bus.Resolve(AircraftInstance.FreezeFuelVariable);
    }

    /// <summary>
    /// The instructor station (research 14 A1 §5): the instructor's failure actions, freezes and weather, logged for
    /// "save as scenario". A placement clears its log.
    /// </summary>
    public InstructorStation Instructor { get; }

    /// <summary>
    /// The failure scheduler (instructor station, scenarios, tests): armed failures and their triggers, evaluated at the
    /// start of every step. A placement repairs every failure and clears it.
    /// </summary>
    public FailureScheduler Failures { get; }

    /// <summary>The scenario running on this aircraft, or null. It steps first in <see cref="Step"/>.</summary>
    public ScenarioRunner? Scenario { get; set; }

    /// <summary>Package runtime: variable bus and scripts.</summary>
    public AircraftInstance Instance { get; }

    /// <summary>The flight dynamics model (components, mass, weather coupling, air data).</summary>
    public FlightDynamicsModel FlightModel { get; }

    /// <summary>The loaded package.</summary>
    public AircraftPackage Package => Instance.Package;

    /// <summary>Rigid-body state after the last step.</summary>
    public RigidBodyState State { get; private set; }

    /// <summary>State before the last step (the renderer interpolates between the two).</summary>
    public RigidBodyState PreviousState { get; private set; }

    /// <summary>
    /// Simulated time of this aircraft, s (advanced by <see cref="Step"/>): the time its physics, the weather field
    /// included, is evaluated at.
    /// </summary>
    public double Time => _time;

    /// <summary>
    /// Optional observer of the integrator's RK4 stages (energy audits, research 14 A0 §3); null in the game, where it
    /// costs one null check per stage.
    /// </summary>
    public IIntegrationObserver? IntegrationObserver { get; set; }

    /// <summary>Loads the package's flight model, binds it to a new bus, compiles and starts the scripts.</summary>
    public static AircraftEntity Create(AircraftPackage package, IGroundProvider ground, AtmosphereModel atmosphere,
        WindModel wind, Action<string>? log = null)
    {
        if (package.Manifest.FlightModel is not { } fmFile)
            throw new PackageException($"{package.Id}: package.json has no flightModel.");
        FlightDynamicsModel fm;
        using (LoadProfile.Measure("flight model: read JSON and build"))
            fm = FlightDynamicsModel.Load(Path.Combine(package.Directory, fmFile));
        fm.Ground = ground;
        fm.Weather.Atmosphere = atmosphere;
        fm.Weather.Wind = wind;
        if (package.Manifest.Cameras?.CockpitEye is { Length: 3 } eye)
            fm.PilotEyePoint = new Vec3d(eye[0], eye[1], eye[2]);
        var instance = AircraftInstance.Create(package, log, fm.Bind);
        return new AircraftEntity(instance, fm);
    }

    /// <summary>
    /// One fixed simulation step: the scenario's events and the failure scheduler (not while the aircraft is being
    /// placed), the package scripts, the flight model's environment and slow dynamics, the RK4 integration, the outputs.
    /// </summary>
    public void Step(double dt)
    {
        if (!_placing)
        {
            Scenario?.Step(dt);
            Failures.Step(dt);
        }
        Instance.Simulate(dt);
        var s = State;
        var bus = Instance.Variables;
        FlightModel.FuelFrozen = bus[_freezeFuel] >= 0.5;
        FlightModel.BeginStep(s, _time, dt);
        PreviousState = s;
        State = Freeze(s, RigidBodyIntegrator.Step(s, FlightModel.Mass.Properties, FlightModel, _time, dt, IntegrationObserver));
        _time += dt;
        FlightModel.EndStep(State, dt);
    }

    /// <summary>
    /// The instructor's position and altitude freezes: the aircraft flies on (attitude, velocity, the whole flight model)
    /// but its latitude and longitude, or its height, stay where they were when the freeze was set. Latched from the
    /// state before the step in which the freeze comes on.
    /// </summary>
    private RigidBodyState Freeze(in RigidBodyState before, in RigidBodyState after)
    {
        var bus = Instance.Variables;
        bool position = bus[_freezePosition] >= 0.5, height = bus[_freezeAltitude] >= 0.5;
        if (!position && !height)
        {
            _positionHeld = _heightHeld = false;
            return after;
        }
        if (position && !_positionHeld || height && !_heightHeld)
        {
            var g = before.Geodetic;
            if (position && !_positionHeld)
                (_heldLatitude, _heldLongitude) = (g.Latitude, g.Longitude);
            if (height && !_heightHeld)
                _heldHeight = g.Height;
        }
        _positionHeld = position;
        _heightHeld = height;
        var now = after.Geodetic;
        var held = new GeodeticPosition(position ? _heldLatitude : now.Latitude, position ? _heldLongitude : now.Longitude, height ? _heldHeight : now.Height);
        return after with { PositionEcef = Wgs84.GeodeticToEcef(held) };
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
        BeginPlacement();
        try
        {
            _placement.OnGround(position, headingRad, settleSeconds, coldAndDark);
            Instance.Placed();
        }
        finally
        {
            _placing = false;
        }
    }

    /// <summary>
    /// A placement starts a new flight: every failure repaired and nothing armed (<see cref="FailureScheduler.Reset"/>),
    /// the package scripts' internal states reset (<c>OnReset</c>); the scenario and the scheduler hold still while the
    /// placement settles the aircraft. A placement that completes tells the scripts (<c>OnPlaced</c>) once its start state
    /// is published, so what follows the measurements starts from it.
    /// </summary>
    private void BeginPlacement()
    {
        _placing = true;
        Failures.Reset();
        Instructor.Reset();
        var bus = Instance.Variables;
        bus[_freezePosition] = bus[_freezeAltitude] = bus[_freezeFuel] = 0;
        _positionHeld = _heightHeld = false;
        // The flight model first: the systems graph's initial-condition pass and the scripts' resets read the components'
        // outputs, which must be a new aircraft's (FECHA 1.6).
        FlightModel.Reset();
        Instance.Reset();
    }

    /// <summary>
    /// Starts in level flight at <paramref name="trueAirspeed"/>, wings level, gear up, trimmed with the
    /// <see cref="TrimSolver"/> for the configuration on the bus (flaps lever, mass). <paramref name="pitchRad"/>
    /// and <paramref name="n1"/> are the initial guesses, and the placement used as is when no trim exists for
    /// the condition (e.g. below the stall speed).
    /// </summary>
    public void PlaceInAir(GeodeticPosition position, double headingRad, double trueAirspeed, double pitchRad, double n1)
    {
        BeginPlacement();
        try
        {
            _placement.InAirLegacy(position, headingRad, trueAirspeed, pitchRad, n1);
            Instance.Placed();
        }
        finally
        {
            _placing = false;
        }
    }

    /// <summary>
    /// Starts in steady, wings-level flight trimmed on the full flight model: the cockpit controls (stabilizer
    /// trim, column, throttles) are set to the trimmed values through the package systems, the engines run at
    /// their steady N1 and the lagged component states are initialised, so the aircraft holds the condition
    /// hands-off. The flaps follow the flaps lever already on the bus and are settled before trimming. When no steady
    /// flight exists there (above the ceiling, below the stall speed) the aircraft is placed untrimmed at the nearest
    /// condition the solver reached (requested speed, its best α, pitch trim and throttle, wings level) and the result
    /// says why (<see cref="TrimResult.Message"/>); nothing non-finite reaches the bus.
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
    /// <returns>The trim result (converged or the reason it did not).</returns>
    public TrimResult PlaceInAir(GeodeticPosition position, double headingRad, TrimSpeed speed, double flightPathAngleRad = 0,
        bool gearDown = false, double? grossMassKg = null, double alphaGuessRad = 0.04, double throttleGuess = 0.6,
        TrimOptions? options = null)
    {
        BeginPlacement();
        try
        {
            var result = _placement.InAir(position, headingRad, speed, flightPathAngleRad, gearDown, grossMassKg, alphaGuessRad, throttleGuess, options);
            Instance.Placed();
            return result;
        }
        finally
        {
            _placing = false;
        }
    }

    /// <summary>
    /// Cold and dark: every engine stopped with its fuel control at CUTOFF and its start switch OFF (the
    /// default start is engines running). Meant to be called after <see cref="PlaceOnGround"/>.
    /// </summary>
    public void SetColdAndDark() => _placement.SetColdAndDark();

    /// <summary>
    /// Wheelbase (nose gear to main gear, m) and how far the nose gear's contact lies ahead of the CG (m), from this
    /// package's <c>gear.strut</c> components (the foremost strut is the nose gear, the aftmost the main gear); null
    /// for an aircraft without struts. The line-up position on a runway is computed from these.
    /// </summary>
    public (double Wheelbase, double NoseGearAheadOfCg)? GearBase() => AircraftPlacement.GearBase(FlightModel);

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

    /// <summary>Unloads the package scripts.</summary>
    public void Dispose() => Instance.Dispose();
}
