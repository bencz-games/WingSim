using System.Text.Json;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.Contact;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.Tests.Sensors;

/// <summary>
/// A flight model holding only sensor components, driven along a prescribed (kinematic) trajectory: each step is
/// <c>BeginStep(s0) → ComputeLoads (the specific force) → EndStep(s1)</c>, so a sensor sees exactly the truth the test
/// sets, independent of any aerodynamics. The specific force is prescribed through a test component.
/// </summary>
internal sealed class SensorRig
{
    public const double Dt = 1.0 / 240.0;
    private const double Mass = 60_000;
    private readonly PrescribedForce _force = new();
    private double _time;

    public SensorRig(IGroundProvider ground, AtmosphereModel? atmosphere = null, params string[] componentsJson)
    {
        var registry = ComponentRegistry.CreateDefault();
        registry.Register("test.prescribed_force", _ => _force);
        var components = componentsJson.Select(j => JsonDocument.Parse(j).RootElement.Clone()).ToList();
        components.Add(JsonDocument.Parse("""{ "type": "test.prescribed_force" }""").RootElement.Clone());
        var doc = new FlightModelDocument
        {
            Reference = new ReferenceGeometry { WingArea = 122.6, Span = 34, Chord = 4 },
            Mass = new MassDefinition { EmptyMass = Mass, EmptyCg = [-16, 0, 0], EmptyInertia = [1e6, 2e6, 3e6, 0] },
            Components = components,
        };
        Model = new FlightDynamicsModel(doc, registry) { Ground = ground };
        Model.Weather.Atmosphere = atmosphere ?? new AtmosphereModel();
        Model.Weather.Wind = new WindModel();
        Bus = new VariableBus();
        Model.Bind(Bus);
        Bus.Freeze();
    }

    public FlightDynamicsModel Model { get; }
    public VariableBus Bus { get; }
    public double Time => _time;
    public double this[string name] { get => Bus[name]; set => Bus[name] = value; }

    /// <summary>The specific force the airframe feels next steps, body axes, m/s² (level unaccelerated flight: (0, 0, −g)).</summary>
    public Vec3d SpecificForce { get => _force.SpecificForce; set => _force.SpecificForce = value; }

    /// <summary>One step from <paramref name="s0"/> to <paramref name="s1"/>.</summary>
    public void Step(in RigidBodyState s0, in RigidBodyState s1, double dt = Dt)
    {
        Model.BeginStep(s0, _time, dt);
        Model.ComputeLoads(s0, _time, true);
        _time += dt;
        Model.EndStep(s1, dt);
    }

    /// <summary>Runs a trajectory given as a function of time for <paramref name="seconds"/>.</summary>
    public void Run(Func<double, RigidBodyState> truth, double seconds, Action<double>? perStep = null, double dt = Dt)
    {
        int n = (int)Math.Round(seconds / dt);
        double t0 = _time;
        for (int i = 0; i < n; i++)
        {
            double t = t0 + i * dt;
            Step(truth(t), truth(t + dt), dt);
            perStep?.Invoke(t + dt);
        }
    }

    /// <summary>Level flight on a constant true heading at constant TAS and height (body x along the velocity, α = 0).</summary>
    public static RigidBodyState Level(GeodeticPosition start, double headingRad, double speed, double t, double pitchRad = 0)
    {
        var frame = new LocalTangentFrame(start);
        double d = speed * t;
        var enu = new Vec3d(Math.Sin(headingRad) * d, Math.Cos(headingRad) * d, 0);
        var p = Wgs84.EcefToGeodetic(frame.LocalToEcef(enu)) with { Height = start.Height };
        // Body velocity with the nose pitched up by α: the air comes from below the nose.
        var vb = new Vec3d(speed * Math.Cos(pitchRad), 0, speed * Math.Sin(pitchRad));
        return RigidBodyState.FromGeodetic(p, 0, pitchRad, headingRad, vb);
    }

    private sealed class PrescribedForce : FlightComponent
    {
        public PrescribedForce() : base("prescribed_force")
        {
        }

        public Vec3d SpecificForce { get; set; } = new(0, 0, -9.80665);

        public override void Bind(VariableBus bus)
        {
        }

        public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage) =>
            loads.Force += SpecificForce * ctx.Step.Mass;
    }
}

/// <summary>A ground of elevation h(east, north) around an origin (ENU), for terrain shadowing and radio altimeter tests.</summary>
internal sealed class FunctionGround(GeodeticPosition origin, Func<double, double, double> elevation, Func<double, double, SurfaceType>? surface = null)
    : IGroundProvider
{
    private readonly LocalTangentFrame _frame = new(origin);

    public LocalTangentFrame Frame => _frame;

    public GroundSample Query(Vec3d pointEcef)
    {
        var enu = _frame.EcefToLocal(pointEcef);
        var geo = Wgs84.EcefToGeodetic(pointEcef);
        // The terrain follows the ellipsoid: its ellipsoidal height is the origin's plus the elevation at the point's
        // east/north coordinates (the tangent-plane coordinates are adequate over tens of km).
        double groundHeight = origin.Height + elevation(enu.X, enu.Y);
        const double e = 1.0;
        double dx = (elevation(enu.X + e, enu.Y) - elevation(enu.X - e, enu.Y)) / (2 * e);
        double dy = (elevation(enu.X, enu.Y + e) - elevation(enu.X, enu.Y - e)) / (2 * e);
        var normal = (_frame.EnuToEcef * new Vec3d(-dx, -dy, 1)).Normalized();
        return new GroundSample(geo.Height - groundHeight, groundHeight, normal, surface?.Invoke(enu.X, enu.Y) ?? SurfaceType.Grass);
    }

    public double GeoidUndulation(double latitude, double longitude) => 0;
}
