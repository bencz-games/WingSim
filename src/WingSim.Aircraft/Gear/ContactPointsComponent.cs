using WingSim.Aircraft.FlightModel;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.Aircraft.Gear;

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
/// With a <see cref="TouchdownDefinition"/> the component also reports touchdowns (variables
/// <c>touchdown.*</c>, <c>landing.rollout_m</c>) and latches <c>damage.hard_landing</c> and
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

    /// <summary>
    /// Time all main gear must have been unloaded before a contact counts as a new touchdown, s (filters
    /// momentary unloading on rough ground; a real bounce is a new touchdown).
    /// </summary>
    private const double AirborneBeforeTouchdown = 0.2;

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

    // Touchdown monitor.
    private readonly TouchdownDefinition? _td;
    private readonly Vec3d _tdReference;
    private VarHandle[] _mainWow = [];
    private VarHandle _nz, _thrLat, _thrLon, _thrHeading, _thrSelected;
    private VarHandle _outSinkMps, _outSinkFpm, _outTdNz, _outTdDistance, _outTdCross, _outTdGs, _outTdCount, _outTdLimit;
    private VarHandle _outRollout, _outHard, _outSevere;
    private double _airTime, _lastSink, _window, _peakNz, _rollout, _limitSink;
    private bool _rolling, _hard, _severe;
    private int _touchdowns;

    public ContactPointsComponent(ContactPointsDefinition def) : base(def.Name)
    {
        _def = def;
        _points = def.Points.Select(p => Vec(p.Position)).ToArray();
        _force = new double[_points.Length];
        _impact = new double[_points.Length];
        _damaged = new bool[_points.Length];
        _slip = new Vec3d[_points.Length];
        _hadContact = new bool[_points.Length];
        _td = def.Touchdown;
        if (_td is not null && _td.ReferencePoint is { } rp)
            _tdReference = Vec(rp);
    }

    public bool Crashed => _crashed;

    public override void Repair()
    {
        Array.Clear(_damaged);
        Array.Clear(_impact);
        Array.Clear(_slip);
        Array.Clear(_hadContact);
        _worstImpact = 0;
        _crashed = _hard = _severe = false;
        // Touchdown monitor: a placement is not a landing.
        _airTime = _lastSink = _window = _peakNz = _rollout = _limitSink = 0;
        _rolling = false;
        for (int i = 0; i < _outDamage.Length; i++)
            _bus[_outDamage[i]] = 0;
        _bus[_outCrash] = 0;
        _bus[_outHard] = 0;
        _bus[_outSevere] = 0;
    }

    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        _outForce = _def.Points.Select(p => bus.Register($"contacts.{p.Name}.force_n", "N", 0, Name)).ToArray();
        _outTouch = _def.Points.Select(p => bus.Register($"contacts.{p.Name}.touch", "bool", 0, Name)).ToArray();
        _outDamage = _def.Points.Select(p => bus.Register($"damage.{p.Name}", "bool", 0, Name, $"{p.Name} strike")).ToArray();
        _outCrash = bus.Register("damage.crashed", "bool", 0, Name, "Airframe impact beyond survivable limits");
        _outImpact = bus.Register("damage.worst_impact_mps", "m/s", 0, Name);

        if (_td is null)
            return;
        _mainWow = _td.MainGear.Select(g => bus.Register(g + ".wow", "bool")).ToArray();
        _nz = bus.Register("motion.load_factor", "g", 1);
        _thrLat = bus.Register("runway.threshold_lat_deg", "deg", 0, "", "Landing runway threshold (set by the host/UI)");
        _thrLon = bus.Register("runway.threshold_lon_deg", "deg", 0, "", "Landing runway threshold");
        _thrHeading = bus.Register("runway.heading_deg", "deg", 0, "", "Landing runway true heading");
        _thrSelected = bus.Register("runway.selected", "bool", 0, "", "A landing runway is set: touchdown distances are reported");
        _outSinkMps = bus.Register("touchdown.sink_rate_mps", "m/s", 0, Name, "CG sink rate at the last touchdown");
        _outSinkFpm = bus.Register("touchdown.sink_rate_fpm", "ft/min", 0, Name);
        _outTdNz = bus.Register("touchdown.nz", "g", 0, Name, "Peak CG load factor during the last touchdown");
        _outTdDistance = bus.Register("touchdown.distance_m", "m", 0, Name, "Touchdown point beyond the runway threshold");
        _outTdCross = bus.Register("touchdown.cross_track_m", "m", 0, Name, "Touchdown point right of the centre line");
        _outTdGs = bus.Register("touchdown.groundspeed_kt", "kt", 0, Name);
        _outTdCount = bus.Register("touchdown.count", "", 0, Name);
        _outTdLimit = bus.Register("touchdown.limit_sink_rate_mps", "m/s", 0, Name, "25.473 limit sink rate at the touchdown mass");
        _outRollout = bus.Register("landing.rollout_m", "m", 0, Name, "Ground distance from touchdown to stop");
        _outHard = bus.Register("damage.hard_landing", "bool", 0, Name, "Sink rate above the 25.473 limit or high touchdown load factor");
        _outSevere = bus.Register("damage.severe_hard_landing", "bool", 0, Name, "Sink rate above the 25.723 reserve (12 ft/s at MLW)");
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

        if (_td is not null)
            MonitorTouchdown(_td, env, state);
    }

    private void MonitorTouchdown(TouchdownDefinition td, StepContext env, in RigidBodyState state)
    {
        double dt = env.Dt;
        bool onGround = false;
        for (int i = 0; i < _mainWow.Length; i++)
            onGround |= _bus[_mainWow[i]] >= 0.5;

        var vNed = env.NedToEcef.InverseRotate(state.VelocityEcef);
        double sink = vNed.Z;
        double groundSpeed = Math.Sqrt(vNed.X * vNed.X + vNed.Y * vNed.Y);
        double nz = _bus[_nz];

        if (onGround)
        {
            if (_airTime > AirborneBeforeTouchdown)
            {
                // New touchdown. The sink rate is that of the CG just before contact (the gear has already
                // begun to slow it in the first contact step).
                double sinkRate = Math.Max(_lastSink, sink);
                double mass = env.Mass;
                _limitSink = td.LimitSinkRate(mass);
                _touchdowns++;
                _window = td.LoadFactorWindow;
                _peakNz = nz;
                _rollout = 0;
                _rolling = true;
                if (sinkRate > _limitSink)
                    _hard = true;
                if (sinkRate > td.ReserveSinkRateFor(mass))
                    _severe = true;
                _bus[_outSinkMps] = sinkRate;
                _bus[_outSinkFpm] = sinkRate * Units.MpsToFeetPerMinute;
                _bus[_outTdGs] = groundSpeed * Units.MpsToKnots;
                _bus[_outTdLimit] = _limitSink;
                _bus[_outTdCount] = _touchdowns;
                ReportTouchdownPoint(env, state);
            }
            _airTime = 0;
        }
        else
        {
            _airTime += dt;
            if (_airTime > AirborneBeforeTouchdown)
                _rolling = false; // lifted off again (bounce long enough, go-around or take-off)
        }

        if (_window > 0)
        {
            _window -= dt;
            _peakNz = Math.Max(_peakNz, nz);
            _bus[_outTdNz] = _peakNz;
            if (td.HardLandingLoadFactor > 0 && _peakNz > td.HardLandingLoadFactor)
                _hard = true;
        }
        if (_rolling)
        {
            _rollout += groundSpeed * dt;
            if (groundSpeed < 0.5)
                _rolling = false;
            _bus[_outRollout] = _rollout;
        }
        _lastSink = sink;
        _bus[_outHard] = _hard ? 1 : 0;
        _bus[_outSevere] = _severe ? 1 : 0;
    }

    /// <summary>Along-track / cross-track position of the touchdown point relative to the selected runway threshold.</summary>
    private void ReportTouchdownPoint(StepContext env, in RigidBodyState state)
    {
        if (_bus[_thrSelected] < 0.5)
        {
            _bus[_outTdDistance] = 0;
            _bus[_outTdCross] = 0;
            return;
        }
        var reference = _td!.ReferencePoint is null ? Vec3d.Zero : _tdReference - env.Cg;
        var point = state.PointPositionEcef(reference);
        double lat = _bus[_thrLat] * MathUtil.DegToRad, lon = _bus[_thrLon] * MathUtil.DegToRad;
        var threshold = Wgs84.GeodeticToEcef(new GeodeticPosition(lat, lon, 0));
        var d = point - threshold;
        var east = new Vec3d(-Math.Sin(lon), Math.Cos(lon), 0);
        var north = new Vec3d(-Math.Sin(lat) * Math.Cos(lon), -Math.Sin(lat) * Math.Sin(lon), Math.Cos(lat));
        double e = Vec3d.Dot(d, east), nn = Vec3d.Dot(d, north);
        double heading = _bus[_thrHeading] * MathUtil.DegToRad;
        _bus[_outTdDistance] = nn * Math.Cos(heading) + e * Math.Sin(heading);
        _bus[_outTdCross] = -nn * Math.Sin(heading) + e * Math.Cos(heading);
    }
}
