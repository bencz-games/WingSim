using WingSim.Aircraft.FlightModel;
using WingSim.Core.Mathematics;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.Aircraft.Gear;

public sealed class ContactPointsDefinition
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "contacts";
    public List<ContactPointDefinition> Points { get; set; } = [];
}

public sealed class ContactPointDefinition
{
    public string Name { get; set; } = "";
    public double[] Position { get; set; } = [0, 0, 0];

    /// <summary>Structural contact stiffness (N/m) and damping (N·s/m).</summary>
    public double Stiffness { get; set; } = 2e6;
    public double Damping { get; set; } = 3e5;

    /// <summary>Sliding friction of the airframe on the ground (metal on asphalt ≈ 0.4–0.6).</summary>
    public double Friction { get; set; } = 0.5;

    /// <summary>Impact (closing) speed above which the contact is recorded as damage, m/s.</summary>
    public double DamageSpeed { get; set; } = 1.5;

    /// <summary>Impact speed above which the aircraft is considered crashed, m/s.</summary>
    public double CrashSpeed { get; set; } = 6.0;
}

/// <summary>
/// Airframe collision points (tail skid, nacelles, wing tips, belly, nose…). Each is a stiff
/// spring-damper against the ground with sliding friction; impacts are latched as damage events
/// (tail strike, nacelle strike, wing-tip strike) and a crash flag. Mesh-accurate collision against
/// buildings and objects will use the same event variables.
/// </summary>
public sealed class ContactPointsComponent : FlightComponent
{
    private readonly ContactPointsDefinition _def;
    private readonly Vec3d[] _points;
    private readonly double[] _force;
    private readonly double[] _impact;
    private readonly bool[] _damaged;
    private VariableBus _bus = null!;
    private VarHandle[] _outForce = [], _outTouch = [], _outDamage = [];
    private VarHandle _outCrash, _outImpact;
    private bool _crashed;
    private double _worstImpact;

    public ContactPointsComponent(ContactPointsDefinition def) : base(def.Name)
    {
        _def = def;
        _points = def.Points.Select(p => Vec(p.Position)).ToArray();
        _force = new double[_points.Length];
        _impact = new double[_points.Length];
        _damaged = new bool[_points.Length];
    }

    public bool Crashed => _crashed;

    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        _outForce = _def.Points.Select(p => bus.Register($"contacts.{p.Name}.force_n", "N", 0, Name)).ToArray();
        _outTouch = _def.Points.Select(p => bus.Register($"contacts.{p.Name}.touch", "bool", 0, Name)).ToArray();
        _outDamage = _def.Points.Select(p => bus.Register($"damage.{p.Name}", "bool", 0, Name, $"{p.Name} strike")).ToArray();
        _outCrash = bus.Register("damage.crashed", "bool", 0, Name, "Airframe impact beyond survivable limits");
        _outImpact = bus.Register("damage.worst_impact_mps", "m/s", 0, Name);
    }

    public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage)
    {
        var state = ctx.State;
        for (int i = 0; i < _points.Length; i++)
        {
            if (isFirstStage)
                _force[i] = 0;
            var def = _def.Points[i];
            var r = ctx.FromCg(_points[i]);
            var ground = ctx.Step.Ground.Query(state.PointPositionEcef(r));
            double penetration = -ground.HeightAboveGround;
            if (penetration <= 0)
                continue;

            var n = ground.NormalEcef;
            var v = state.PointVelocityEcef(r);
            double vn = Vec3d.Dot(v, n);
            double fn = Math.Max(0, def.Stiffness * penetration - def.Damping * vn);
            var vt = v - n * vn;
            double vtLen = vt.Length;
            var friction = vtLen > 1e-6 ? vt * (-def.Friction * fn * Math.Tanh(vtLen / 0.2) / vtLen) : Vec3d.Zero;
            loads.AddForceAtPoint(state.BodyToEcef.InverseRotate(n * fn + friction), r);

            if (isFirstStage)
            {
                _force[i] = fn;
                _impact[i] = Math.Max(_impact[i], -vn);
            }
        }
    }

    public override void PostStep(StepContext env, in RigidBodyState state)
    {
        for (int i = 0; i < _points.Length; i++)
        {
            var def = _def.Points[i];
            bool touching = _force[i] > 0;
            if (touching && _impact[i] > def.DamageSpeed)
                _damaged[i] = true;
            if (touching && _impact[i] > def.CrashSpeed)
                _crashed = true;
            if (touching)
                _worstImpact = Math.Max(_worstImpact, _impact[i]);
            if (!touching)
                _impact[i] = 0; // a new touch measures a new impact
            _bus[_outForce[i]] = _force[i];
            _bus[_outTouch[i]] = touching ? 1 : 0;
            _bus[_outDamage[i]] = _damaged[i] ? 1 : 0;
        }
        _bus[_outCrash] = _crashed ? 1 : 0;
        _bus[_outImpact] = _worstImpact;
    }
}
