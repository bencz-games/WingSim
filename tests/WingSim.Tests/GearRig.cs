using System.Text.Json;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.GroundReactions;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;
using WingSim.World;

namespace WingSim.Tests;

/// <summary>
/// Virtual landing-gear drop rig (14 CFR 25.723 style): one <c>gear.strut</c> leg of the 737 package under a
/// free rigid body of the given mass whose CG sits directly above the leg, with a "lift" component that
/// cancels the weight (25.473: wing lift = weight at touchdown). The rig is very stiff in rotation so it
/// stays level.
/// </summary>
public sealed class GearRig
{
    public const double Dt = 1.0 / 240.0;
    private static readonly string FlightModelPath = Path.Combine(AppContext.BaseDirectory, "data", "aircraft", "b737-max8", "flight_model.json");
    private readonly FlightDynamicsModel _model;
    private double _time;

    public GearRig(string legName, double mass, double sinkRate, double forwardSpeed = 0)
    {
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        using var file = JsonDocument.Parse(File.ReadAllText(FlightModelPath), options);
        var leg = file.RootElement.GetProperty("components").EnumerateArray()
            .First(c => c.TryGetProperty("name", out var n) && n.GetString() == legName).Clone();
        var contact = leg.GetProperty("contact");
        var datum = new Vec3d(contact[0].GetDouble(), contact[1].GetDouble(), contact[2].GetDouble());

        using var lift = JsonDocument.Parse("""{ "type": "test.lift", "name": "lift" }""");
        var document = new FlightModelDocument
        {
            Mass = new MassDefinition
            {
                EmptyMass = mass,
                EmptyCg = [datum.X, datum.Y, datum.Z - 2.0],
                EmptyInertia = [1e10, 1e10, 1e10, 0],
            },
            Components = [leg, lift.RootElement.Clone()],
        };
        var registry = ComponentRegistry.CreateDefault();
        registry.Register("test.lift", _ => new LiftEqualsWeight());
        World = new FlatAirportWorld(SimHarness.Airport, 0);
        World.AddRunway(new Runway("09", SimHarness.Airport, Math.PI / 2, 3000, 45));
        _model = new FlightDynamicsModel(document, registry) { Ground = World };
        Bus = new VariableBus();
        _model.Bind(Bus);
        Leg = _model.Component<LandingGearComponent>(legName);

        // Tyre bottom exactly on the ground, descending at the sink rate (body Z is down).
        var start = SimHarness.Airport with { Height = 2.0 };
        State = RigidBodyState.FromGeodetic(start, 0, 0, Math.PI / 2, new Vec3d(forwardSpeed, 0, sinkRate));
    }

    public FlatAirportWorld World { get; }
    public VariableBus Bus { get; }
    public LandingGearComponent Leg { get; }
    public RigidBodyState State { get; private set; }
    public double Mass => _model.Mass.Properties.Mass;

    public void Step()
    {
        _model.BeginStep(State, _time, Dt);
        State = RigidBodyIntegrator.Step(State, _model.Mass.Properties, _model, _time, Dt);
        _time += Dt;
        _model.EndStep(State, Dt);
    }

    /// <summary>Applies an upward force equal to the weight (gravitation + centrifugal) of the whole rig.</summary>
    private sealed class LiftEqualsWeight() : FlightComponent("lift")
    {
        public override void Bind(VariableBus bus)
        {
        }

        public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage)
        {
            var p = ctx.State.PositionEcef;
            var omega = Wgs84.EarthRotationEcef;
            var g = Wgs84.GravitationEcef(p) - Vec3d.Cross(omega, Vec3d.Cross(omega, p));
            loads.Force += ctx.State.BodyToEcef.InverseRotate(g * -ctx.Step.Mass);
        }
    }
}
