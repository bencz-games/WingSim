using System.Text.Json;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Weather;
using WingSim.FlightDynamics.Aerodynamics;
using WingSim.FlightDynamics.Atmosphere;
using WingSim.FlightDynamics.Auxiliary;
using WingSim.FlightDynamics.MassBalance;
using WingSim.Packages;
using WingSim.Physics.Contact;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Executive;

/// <summary>
/// The executive of the flight model (JSBSim <c>FGFDMExec</c> for one aircraft): assembles the components of
/// <c>flight_model.json</c> into one force model for the rigid-body integrator and runs a step in three phases.
/// <list type="number">
/// <item><see cref="BeginStep"/>: mass and CG, ground below, NED frame, atmosphere and wind
/// (<see cref="AtmosphereCoupling"/>), start-of-step <see cref="AirData"/>, then every component's slow dynamics.</item>
/// <item><see cref="ComputeLoads"/> (called by the RK4 integrator four times): air velocity = inertial velocity − wind,
/// aero body rates = ω − rotational gust, sum of every component's loads about the CG.</item>
/// <item><see cref="EndStep"/>: fuel burn, component outputs, the standard flight variables
/// (<see cref="AirDataPublisher"/>) and the weather variables.</item>
/// </list>
/// </summary>
public sealed class FlightDynamicsModel : IForceModel
{
    private readonly List<FlightComponent> _components;
    private readonly StepContext _step = new();
    private readonly AtmosphereCoupling _atmosphere;
    private readonly AirDataPublisher _airData = new();
    private Vec3d _lastSpecificForceBody;
    private readonly Sensors.SensorFrame? _sensorFrame;
    private RigidBodyState _stepStartState;
    private VariableBus? _bus;
    private int[] _ownedOutputs = [];

    /// <summary>Builds the components from a parsed document and links the ones that read each other.</summary>
    public FlightDynamicsModel(FlightModelDocument document, ComponentRegistry registry)
    {
        Document = document;
        Mass = new MassModel(document.Mass);
        _components = document.Components.Select(registry.Create).ToList();
        foreach (var surface in _components.OfType<AeroSurfaceComponent>())
            surface.ResolveDownwashSource(_components);
        foreach (var beam in _components.OfType<Structures.StructureBeamComponent>())
            beam.ResolveLoadSource(_components);
        _atmosphere = new AtmosphereCoupling(document.Reference.Span);
        if (_components.Exists(c => c is Sensors.SensorComponent))
            _step.Sensors = _sensorFrame = new Sensors.SensorFrame();
    }

    /// <summary>Loads <c>flight_model.json</c> (JSON with comments) with the default or a given component registry.</summary>
    public static FlightDynamicsModel Load(string path, ComponentRegistry? registry = null)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var doc = JsonSerializer.Deserialize(stream, FlightModelJsonContext.Default.FlightModelDocument)
                      ?? throw new PackageException($"{path}: empty document.");
            return new FlightDynamicsModel(doc, registry ?? ComponentRegistry.CreateDefault());
        }
        catch (JsonException ex)
        {
            throw new PackageException($"{path}: {ex.Message}", ex);
        }
    }

    /// <summary>The parsed <c>flight_model.json</c>.</summary>
    public FlightModelDocument Document { get; }

    /// <summary>Mass, CG, inertia and fuel system.</summary>
    public MassModel Mass { get; }

    /// <summary>The force-producing components, in document order.</summary>
    public IReadOnlyList<FlightComponent> Components => _components;

    /// <summary>Clears every component's latched damage (new flight).</summary>
    public void Repair()
    {
        foreach (var component in _components)
            component.Repair();
        Mass.Repair();
    }

    /// <summary>
    /// A new flight (JSBSim <c>FGFDMExec::ResetToInitialConditions</c>): every component's dynamic state, the mass model's
    /// rebuild point, the wind coupling's filters and the air data history back to a just-created flight model, so a
    /// placed aircraft flies bit for bit as a new one (research 14 A0 §5.2, FECHA 1.6).
    /// </summary>
    public void Reset()
    {
        // The outputs first: a new model's components read each other's outputs (weight on wheels, flaps, gear) at its
        // first step as they were registered, before anyone has published.
        if (_bus is not null)
        {
            foreach (int index in _ownedOutputs)
                _bus[new VarHandle(index)] = _bus.Variables[index].Initial;
        }
        foreach (var component in _components)
            component.Reset();
        Mass.ResetDynamics();
        _atmosphere.Reset();
        _airData.Reset();
        _sensorFrame?.Reset();
        _lastSpecificForceBody = Vec3d.Zero;
        _stepStartState = default;
    }

    /// <summary>Source of the immutable weather snapshot read at each step boundary (may be shared).</summary>
    public WeatherSystem Weather
    {
        get => _atmosphere.Weather;
        set => _atmosphere.Weather = value;
    }

    /// <summary>The atmosphere and wind coupling of this aircraft.</summary>
    public AtmosphereCoupling AtmosphereCoupling => _atmosphere;

    /// <summary>This aircraft's turbulence filters and wind-shear estimator.</summary>
    public AircraftWindCoupling WindCoupling => _atmosphere.WindCoupling;

    /// <summary>What is below the aircraft (terrain, airports, water).</summary>
    public IGroundProvider Ground { get; set; } = null!;

    /// <summary>
    /// Date of the flight as a decimal year, for the sensors that measure the Earth's magnetic field (WMM2025 secular
    /// variation). No effect on an aircraft without sensors.
    /// </summary>
    public double DecimalYear
    {
        get => _sensorFrame?.DecimalYear ?? 2026.5;
        set
        {
            if (_sensorFrame is not null)
                _sensorFrame.DecimalYear = value;
        }
    }

    /// <summary>
    /// The radio navigation environment the receivers (<c>sensor.nav_receiver</c>) tune into: navaids and the line of
    /// sight over the terrain (implemented by the world). Null: no station is ever received.
    /// </summary>
    public Core.Navigation.IRadioEnvironment? RadioEnvironment
    {
        get => _step.Radio;
        set => _step.Radio = value;
    }

    /// <summary>
    /// Pilot's eye point in datum coordinates (the package's <c>cameras.cockpitEye</c>), or null: where
    /// <c>motion.pilot.*</c> accelerations are measured (what a seat, a motion platform or the cockpit camera feels).
    /// </summary>
    public Vec3d? PilotEyePoint { get; set; }

    /// <summary>The environment of the current step (also used by the trim solver and probes).</summary>
    public StepContext CurrentStep => _step;

    /// <summary>The component of type <typeparamref name="T"/> named <paramref name="name"/>; throws if absent. Not for hot paths.</summary>
    public T Component<T>(string name) where T : FlightComponent =>
        _components.OfType<T>().FirstOrDefault(c => c.Name == name)
        ?? throw new KeyNotFoundException($"No {typeof(T).Name} named '{name}'.");

    /// <summary>Registers every output and resolves every input on the aircraft's bus (before it is frozen).</summary>
    public void Bind(VariableBus bus)
    {
        _bus = bus;
        Mass.Bind(bus);
        foreach (var c in _components)
            c.Bind(bus);
        _airData.Bind(bus);
        _atmosphere.Bind(bus);
        // The variables the components, the air data and the weather coupling own (their outputs and the failures they
        // register). The mass model's are the load the host sets before a placement, and stay.
        var owners = new HashSet<string>(_components.Select(c => c.Name), StringComparer.Ordinal) { "airdata" };
        _ownedOutputs = [.. bus.Variables.Select((v, i) => (v, i)).Where(p => owners.Contains(p.v.Owner)).Select(p => p.i)];
    }

    /// <summary>
    /// Mean wind only: the smooth wind (layers, boundary layer, deterministic features) without the stochastic
    /// Dryden turbulence and rotational gust. Set by the trim solver, which needs repeatable loads to converge.
    /// </summary>
    public bool MeanWindOnly
    {
        get => _atmosphere.MeanWindOnly;
        set => _atmosphere.MeanWindOnly = value;
    }

    /// <summary>Prepares the environment and slow component dynamics for the coming step.</summary>
    public void BeginStep(in RigidBodyState state, double time, double dt)
    {
        Mass.SyncFromBus();
        var geo = state.Geodetic;
        var groundBelow = Ground.Query(state.PositionEcef);
        _step.Dt = dt;
        _step.Time = time;
        // The state is ellipsoidal; the air is laid out above mean sea level (H = h − N, EGM2008 through the world).
        _step.GeoidUndulation = Ground.GeoidUndulation(geo.Latitude, geo.Longitude);
        _step.AltitudeMsl = geo.Height - _step.GeoidUndulation;
        _step.HeightAboveGround = groundBelow.HeightAboveGround;
        _step.NedToEcef = Wgs84.NedToEcef(geo.Latitude, geo.Longitude);
        _atmosphere.Sample(_step, state, geo.Latitude, geo.Longitude, _step.AltitudeMsl, groundBelow.HeightAboveGround, time, dt);
        _step.Cg = Mass.Cg;
        _step.Mass = Mass.Properties.Mass;
        _step.InverseInertia = Mass.Properties.InverseInertia;
        var airVelocityEcef = state.VelocityEcef - _step.NedToEcef.Rotate(_step.WindNed);
        _step.TrueAirspeed = airVelocityEcef.Length;
        _step.AirData = AirData.Compute(_step.Air, state.BodyToEcef.InverseRotate(airVelocityEcef), _step.TrueAirspeed);
        _step.Ground = Ground;
        _airData.BeginStep(state);
        _stepStartState = state;
        foreach (var c in _components)
            c.PreStep(_step, state);
    }

    /// <summary>
    /// Loads about the CG in body axes for one RK stage. <b>This is where the wind is applied</b>: the components see
    /// the velocity relative to the air mass and the body rates relative to the rotating air (ω − ω_gust).
    /// </summary>
    public Wrench ComputeLoads(in RigidBodyState state, double time, bool isFirstStage)
    {
        var windEcef = _step.NedToEcef.Rotate(_step.WindNed);
        var airVelocityBody = state.BodyToEcef.InverseRotate(state.VelocityEcef - windEcef);
        // Rotational gust: the airframe sees the air rotating at ω_air = ω − ω_g (JSBSim FGAuxiliary vAeroPQR).
        var ctx = new LoadContext(state, _step, airVelocityBody, state.AngularVelocityRelativeToEarthBody - _atmosphere.GustRateBody);
        var loads = new Wrench();
        foreach (var c in _components)
            c.AddLoads(ctx, ref loads, isFirstStage);
        if (isFirstStage)
            _lastSpecificForceBody = loads.Force / Mass.Properties.Mass;
        return loads;
    }

    /// <summary>Angular momentum of the spinning parts (fans, propellers) in body axes, for gyroscopic coupling.</summary>
    public Vec3d InternalAngularMomentumBody
    {
        get
        {
            var h = Vec3d.Zero;
            foreach (var c in _components)
                h += c.AngularMomentumBody;
            return h;
        }
    }

    /// <summary>
    /// The instructor's fuel freeze: the engines run and publish their fuel flow, but no fuel leaves the tanks (burn and
    /// leaks). Set by the host every step.
    /// </summary>
    public bool FuelFrozen { get; set; }

    /// <summary>Fuel burn, component outputs and air data after the step.</summary>
    public void EndStep(in RigidBodyState state, double dt)
    {
        double fuelFlow = 0;
        foreach (var c in _components)
            fuelFlow += c.FuelFlow;
        if (!FuelFrozen)
        {
            Mass.Burn(fuelFlow * dt);
            Mass.Leak(dt);
        }
        _step.FuelAvailable = Mass.TotalFuel > 0.01;

        _sensorFrame?.Update(_stepStartState, state, _step, _lastSpecificForceBody, _step.Time + dt, dt);
        foreach (var c in _components)
            c.PostStep(_step, state);
        Mass.Publish();
        var airData = _airData.Publish(state, _step, _lastSpecificForceBody, Mass.Cg, PilotEyePoint, dt);
        _atmosphere.Publish(_step.Air, airData.Mach);
    }
}
