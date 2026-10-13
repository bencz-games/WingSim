using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.GroundReactions;

public sealed class ContactPointsDefinition
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "contacts";
    public List<ContactPointDefinition> Points { get; set; } = [];

    /// <summary>Touchdown report and hard-landing damage; null = none.</summary>
    public TouchdownDefinition? Touchdown { get; set; }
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
/// Touchdown report (sink rate, load factor, distance from the threshold, rollout) and the hard-landing
/// damage criteria of 14 CFR 25.473 / 25.723:
/// <list type="bullet">
/// <item>limit descent velocity 10 ft/s at the design landing weight and 6 ft/s at the design take-off
/// weight (25.473(a)(2)); between the two weights the limit is interpolated linearly in mass;</item>
/// <item>reserve energy: 12 ft/s at the design landing weight without failure (25.723(b)); scaled with
/// the same ratio (1.2 × limit) at other weights;</item>
/// <item>a peak CG load factor above <see cref="HardLandingLoadFactor"/> during the touchdown is also a hard
/// landing (operators' AMM 05-51 inspection trigger, ≈ 1.8–2.2 g [verificar]).</item>
/// </list>
/// </summary>
public sealed class TouchdownDefinition
{
    /// <summary>Variable prefixes of the main gear legs whose weight-on-wheels defines touchdown.</summary>
    public List<string> MainGear { get; set; } = [];

    /// <summary>Point whose position is reported as the touchdown point (main gear), datum coordinates; null = CG.</summary>
    public double[]? ReferencePoint { get; set; }

    /// <summary>Design landing and take-off masses, kg (MLW, MTOW).</summary>
    public double DesignLandingMass { get; set; }
    public double DesignTakeoffMass { get; set; }

    /// <summary>Limit sink rates, m/s: 10 ft/s at the design landing mass, 6 ft/s at the design take-off mass.</summary>
    public double LimitSinkRateLanding { get; set; } = 10 * Units.FeetToMeters;
    public double LimitSinkRateTakeoff { get; set; } = 6 * Units.FeetToMeters;

    /// <summary>Reserve-energy sink rate at the design landing mass, m/s (12 ft/s).</summary>
    public double ReserveSinkRate { get; set; } = 12 * Units.FeetToMeters;

    /// <summary>Peak CG load factor that flags a hard landing (0 = not used).</summary>
    public double HardLandingLoadFactor { get; set; } = 2.0;

    /// <summary>Time after touchdown over which the peak load factor is captured, s.</summary>
    public double LoadFactorWindow { get; set; } = 1.0;

    /// <summary>Limit sink rate for a mass (25.473): 10 ft/s up to MLW, 6 ft/s at MTOW, linear in between.</summary>
    public double LimitSinkRate(double mass)
    {
        if (DesignTakeoffMass <= DesignLandingMass || mass <= DesignLandingMass)
            return LimitSinkRateLanding;
        double t = Math.Min(1, (mass - DesignLandingMass) / (DesignTakeoffMass - DesignLandingMass));
        return LimitSinkRateLanding + (LimitSinkRateTakeoff - LimitSinkRateLanding) * t;
    }

    /// <summary>Sink rate beyond which the structural reserve is exceeded (25.723(b)) for a mass.</summary>
    public double ReserveSinkRateFor(double mass) => LimitSinkRate(mass) * ReserveSinkRate / LimitSinkRateLanding;
}

/// <summary>
/// Airframe collision points (tail skid, nacelles, wing tips, belly, nose…). Each is a stiff
/// spring-damper against the ground with sliding friction; impacts are latched as damage events
/// (tail strike, nacelle strike, wing-tip strike) and a crash flag. Mesh-accurate collision against
/// buildings and objects will use the same event variables.
/// <para>
/// Friction is a bristle (elastic stiction) per point instead of a regularised μ·N·tanh(v/v₀): the
/// contact holds a tangential displacement state, so an airframe resting on the ground is held by a spring
/// (no creep) and slides at exactly μ·N once the displacement reaches its limit. The displacement is
/// integrated once per step (symplectic ordering: it uses the velocity at the end of the previous step) and
/// held over the RK stages.
/// </para>
/// <para>
/// With a <see cref="TouchdownDefinition"/> the component also owns a <see cref="TouchdownMonitor"/>, which reports
/// touchdowns (variables <c>touchdown.*</c>, <c>landing.rollout_m</c>) and latches <c>damage.hard_landing</c> and
/// <c>damage.severe_hard_landing</c>.
/// </para>
/// </summary>
public sealed class ContactPointsComponent : FlightComponent
{
    /// <summary>Tangential displacement at which an airframe contact starts sliding, m [est].</summary>
    private const double StictionDisplacement = 0.02;

    /// <summary>Low-speed contact damping, (F/F_n) per m/s, fading out by <see cref="StictionDampingSpeed"/>.</summary>
    private const double StictionDamping = 1.6;
    private const double StictionDampingSpeed = 0.5;

    private readonly ContactPointsDefinition _def;
    private readonly Vec3d[] _points;
    private readonly double[] _force;
    private readonly double[] _impact;
    private readonly bool[] _damaged;
    private readonly Vec3d[] _slip;          // tangential displacement from the stick point, ECEF
    private readonly bool[] _hadContact;
    private VariableBus _bus = null!;
    private VarHandle[] _outForce = [], _outTouch = [], _outDamage = [];
    private VarHandle _outCrash, _outImpact;
    private bool _crashed;
    private double _worstImpact;

    /// <summary>Landing report, when the definition has a <c>touchdown</c> block.</summary>
    private readonly TouchdownMonitor? _touchdown;

    public ContactPointsComponent(ContactPointsDefinition def) : base(def.Name)
    {
        _def = def;
        _points = def.Points.Select(p => Vec(p.Position)).ToArray();
        _force = new double[_points.Length];
        _impact = new double[_points.Length];
        _damaged = new bool[_points.Length];
        _slip = new Vec3d[_points.Length];
        _hadContact = new bool[_points.Length];
        if (def.Touchdown is { } td)
            _touchdown = new TouchdownMonitor(td);
    }

    public bool Crashed => _crashed;

    /// <summary>The <c>contact.points</c> definition (positions, stiffness, damage speeds).</summary>
    public ContactPointsDefinition Definition => _def;

    public override void Repair()
    {
        Array.Clear(_damaged);
        Array.Clear(_impact);
        Array.Clear(_slip);
        Array.Clear(_hadContact);
        _worstImpact = 0;
        _crashed = false;
        for (int i = 0; i < _outDamage.Length; i++)
            _bus[_outDamage[i]] = 0;
        _bus[_outCrash] = 0;
        _touchdown?.Repair();
    }

    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        _outForce = _def.Points.Select(p => bus.Register($"contacts.{p.Name}.force_n", "N", 0, Name)).ToArray();
        _outTouch = _def.Points.Select(p => bus.Register($"contacts.{p.Name}.touch", "bool", 0, Name)).ToArray();
        _outDamage = _def.Points.Select(p => bus.Register($"damage.{p.Name}", "bool", 0, Name, $"{p.Name} strike")).ToArray();
        _outCrash = bus.Register("damage.crashed", "bool", 0, Name, "Airframe impact beyond survivable limits");
        _outImpact = bus.Register("damage.worst_impact_mps", "m/s", 0, Name);

        _touchdown?.Bind(bus, Name);
    }

    public override void PreStep(StepContext env, in RigidBodyState state)
    {
        double dt = env.Dt;
        for (int i = 0; i < _points.Length; i++)
        {
            var r = _points[i] - env.Cg;
            var ground = env.Ground.Query(state.PointPositionEcef(r));
            if (ground.HeightAboveGround >= 0)
            {
                _hadContact[i] = false;
                _slip[i] = Vec3d.Zero;
                continue;
            }
            var n = ground.NormalEcef;
            if (_hadContact[i])
            {
                // Symplectic ordering: the displacement accumulated over the step that just ended uses the
                // velocity at its end; the resulting spring force is held over the coming step.
                var v = state.PointVelocityEcef(r);
                var slip = (_slip[i] + v.RejectFrom(n) * dt).RejectFrom(n);
                double length = slip.Length;
                _slip[i] = length > StictionDisplacement ? slip * (StictionDisplacement / length) : slip;
            }
            else
            {
                _slip[i] = Vec3d.Zero;
                _hadContact[i] = true;
            }
        }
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

            // Bristle friction: spring back towards the stick point, low-speed damping, capped at μ·N.
            double fade = Math.Max(0, 1 - vt.Length / StictionDampingSpeed);
            var friction = (_slip[i] * (-def.Friction / StictionDisplacement) - vt * (StictionDamping * fade)) * fn;
            double limit = def.Friction * fn;
            double magnitude = friction.Length;
            if (magnitude > limit && magnitude > 0)
                friction *= limit / magnitude;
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

        _touchdown?.Update(env, state);
    }
}
