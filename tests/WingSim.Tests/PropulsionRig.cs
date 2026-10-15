using System.Text.Json;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.Initialization;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;
using WingSim.World;

namespace WingSim.Tests;

/// <summary>
/// Engine test stand / wind tunnel: the propulsion components of an aircraft package (engines and propellers,
/// in package order) on an airframe held at a fixed condition. Each step runs the full component lifecycle
/// (BeginStep → loads → EndStep) without moving the airframe, so engine and propeller dynamics, governors and
/// the loads they put on the airframe can be checked against published engine data.
/// </summary>
public sealed class PropulsionRig
{
    public const double Dt = 1.0 / 240.0;
    private readonly FlightDynamicsModel _model;
    private readonly List<string> _standIns = [];
    private double _time;

    /// <param name="package">Aircraft package folder name under data/aircraft.</param>
    /// <param name="engines">Engine indices to mount (their <c>index</c> in the flight model); null = all.</param>
    /// <param name="onGround">Weight on wheels (<c>gear.main.L.wow</c>, <c>gear.main.R.wow</c>, published by a stand-in).</param>
    public PropulsionRig(string package, int[]? engines = null, bool onGround = false)
        : this(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "aircraft", package, "flight_model.json")), engines, onGround, true)
    {
    }

    /// <summary>A rig from flight-model JSON text (an object with a <c>components</c> array).</summary>
    public static PropulsionRig FromJson(string flightModelJson, bool onGround = false) => new(flightModelJson, null, onGround, true);

    /// <summary>
    /// A rig from a propulsion fixture, <c>Fixtures/Propulsion/&lt;name&gt;.flight_model.json</c>: engines whose aircraft
    /// package is no longer in the repository (the T56 of the archived P-3C) stay validated on the stand.
    /// </summary>
    public static PropulsionRig FromFixture(string name, bool onGround = false) =>
        FromJson(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Propulsion", name + ".flight_model.json")), onGround);

    private PropulsionRig(string json, int[]? engines, bool onGround, bool _)
    {
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        using var file = JsonDocument.Parse(json, options);
        var components = new List<JsonElement>();
        foreach (var c in file.RootElement.GetProperty("components").EnumerateArray())
        {
            string type = c.GetProperty("type").GetString() ?? "";
            if (!type.StartsWith("propulsion.", StringComparison.Ordinal))
                continue;
            int index = c.TryGetProperty("index", out var i) ? i.GetInt32() : 1;
            if (engines is null || engines.Contains(index))
            {
                components.Add(c.Clone());
                // Inputs other aircraft systems produce (flaps, slats, gear, anti-ice…): stand-ins at 0 on the rig.
                foreach (var p in c.EnumerateObject())
                {
                    if (p.Name.EndsWith("Var", StringComparison.Ordinal) && p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } v)
                        _standIns.Add(v);
                }
            }
        }
        using (var wow = JsonDocument.Parse("{ \"type\": \"test.ground\", \"name\": \"wow\" }"))
            components.Add(wow.RootElement.Clone());
        var document = new FlightModelDocument
        {
            Mass = new MassDefinition
            {
                EmptyMass = 50000, EmptyCg = [-14, 0, 0.5], EmptyInertia = [1e6, 1e6, 1e6, 0],
                Tanks = [new TankDefinition { Name = "rig", Capacity = 1e6, Initial = 1e6, Position = [-14, 0, 0.5] }],
            },
            Components = components,
        };
        var registry = ComponentRegistry.CreateDefault();
        registry.Register("test.ground", _ => new GroundSwitch(onGround, _standIns));
        World = new FlatAirportWorld(SimHarness.Airport, 0);
        _model = new FlightDynamicsModel(document, registry) { Ground = World };
        Bus = new VariableBus();
        _model.Bind(Bus);
        SetCondition(0, 0);
    }

    public FlatAirportWorld World { get; }
    public VariableBus Bus { get; }
    public FlightDynamicsModel Model => _model;
    public RigidBodyState State { get; private set; }

    /// <summary>Loads (body axes, about the CG) of the last step's first stage.</summary>
    public Wrench Loads { get; private set; }

    public double this[string variable] { get => Bus[variable]; set => Bus[variable] = value; }

    public T Component<T>(string name) where T : FlightComponent => _model.Component<T>(name);

    /// <summary>Holds the airframe level at <paramref name="altitude"/> (m) and true airspeed (m/s), at angle of attack/sideslip.</summary>
    public void SetCondition(double altitude, double tas, double alphaDeg = 0, double betaDeg = 0)
    {
        double a = alphaDeg * MathUtil.DegToRad, b = betaDeg * MathUtil.DegToRad;
        var v = new Vec3d(tas * Math.Cos(a) * Math.Cos(b), tas * Math.Sin(b), tas * Math.Sin(a) * Math.Cos(b));
        State = RigidBodyState.FromGeodetic(SimHarness.Airport with { Height = altitude }, 0, a, Math.PI / 2, v);
    }

    /// <summary>Puts every engine and propeller at its steady operating point for the current levers (as the trim does).</summary>
    public void Settle()
    {
        var engines = _model.Components.OfType<ITrimmablePropulsion>().ToArray();
        foreach (var e in engines)
            e.HoldSteadyState = true;
        for (int i = 0; i < 6; i++)
            Step();
        foreach (var e in engines)
            e.HoldSteadyState = false;
    }

    public void Run(double seconds, Action? perStep = null)
    {
        for (int i = 0; i < (int)Math.Round(seconds / Dt); i++)
        {
            perStep?.Invoke();
            Step();
        }
    }

    public void Step()
    {
        _model.BeginStep(State, _time, Dt);
        Loads = _model.ComputeLoads(State, _time, true);
        _time += Dt;
        _model.EndStep(State, Dt);
    }

    /// <summary>A stand-in for the landing gear's weight-on-wheels output.</summary>
    private sealed class GroundSwitch(bool onGround, List<string> standIns) : FlightComponent("ground")
    {
        public override void Bind(VariableBus bus)
        {
            bus.Register("gear.main.L.wow", "bool", onGround ? 1 : 0, "ground");
            bus.Register("gear.main.R.wow", "bool", onGround ? 1 : 0, "ground");
            // Registered after the engines: a name an engine registered keeps its value; only the missing ones appear.
            foreach (string name in standIns)
                bus.Register(name);
        }

        public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage)
        {
        }
    }
}
