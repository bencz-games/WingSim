using WingSim.Aircraft.FlightModel;
using WingSim.Core.Mathematics;
using WingSim.Physics.Contact;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.Aircraft.Gear;

public sealed class LandingGearDefinition
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Prefix of the published variables, e.g. "gear.main.L".</summary>
    public string Variables { get; set; } = "";

    /// <summary>Tyre contact point with the strut fully extended (datum).</summary>
    public double[] Contact { get; set; } = [0, 0, 0];

    /// <summary>Strut stroke, m.</summary>
    public double Stroke { get; set; } = 0.35;

    /// <summary>Effective gas column length of the air spring, m (must exceed the stroke).</summary>
    public double GasLength { get; set; } = 0.45;

    /// <summary>Air spring force when fully extended (pre-load), N.</summary>
    public double ExtendedForce { get; set; }

    public double PolytropicExponent { get; set; } = 1.2;

    /// <summary>Orifice damping, N·s²/m² (force = c·v·|v|), compression and rebound.</summary>
    public double DampingCompression { get; set; }
    public double DampingRebound { get; set; }

    /// <summary>
    /// Linear damping, N·s/m (seal friction, metering pin bleed). Without it the quadratic orifice has no
    /// damping near rest and a parked aircraft keeps bouncing on its struts.
    /// </summary>
    public double DampingLinear { get; set; }

    /// <summary>Compression drawn in the 3D model (static), so animation offsets are relative to it.</summary>
    public double ModelCompression { get; set; }

    public double TyreRadius { get; set; } = 0.5;
    public double RollingFriction { get; set; } = 0.015;
    public double BrakeFriction { get; set; } = 0.55;
    public double PeakFriction { get; set; } = 0.8;

    /// <summary>Slip angle at which the cornering force saturates, degrees.</summary>
    public double PeakSlipAngle { get; set; } = 6;

    public string? BrakeVar { get; set; }
    public string? ParkingBrakeVar { get; set; }

    /// <summary>Steering: tiller (±TillerAngle) and pedals (±PedalAngle), degrees.</summary>
    public string? TillerVar { get; set; }
    public string? PedalVar { get; set; }
    public double TillerAngle { get; set; }
    public double PedalAngle { get; set; }
    public double SteeringRate { get; set; } = 25;

    /// <summary>Gear extension variable (0 up .. 1 down); contact only when down and locked.</summary>
    public string PositionVar { get; set; } = "gear.position";

    /// <summary>Equivalent flat-plate drag area when extended, m².</summary>
    public double DragArea { get; set; }

    /// <summary>Vertical speed at which bottoming the strut collapses the gear, m/s.</summary>
    public double CollapseSpeed { get; set; } = 4.0;
}

/// <summary>
/// Oleo-pneumatic landing gear leg with tyre friction. The air spring is polytropic,
/// F = F_ext·(L/(L−s))^n, so it is soft near extension and very stiff near the end of the stroke,
/// like the real strut; the oil orifice gives quadratic damping, stronger on rebound.
/// </summary>
public sealed class LandingGearComponent : FlightComponent
{
    private readonly LandingGearDefinition _def;
    private readonly Vec3d _contact;
    private VariableBus _bus = null!;
    private VarHandle _position, _brake, _parking, _tiller, _pedals;
    private VarHandle _outCompression, _outLoad, _outWow, _outWheelRpm, _outSteer, _outDamage;

    private double _steering;      // rad
    private double _gearDown;      // 0..1
    private double _brakeLevel;    // 0..1
    private bool _collapsed;

    // First-stage results for outputs and events.
    private double _compression, _load, _rollingSpeed;

    public LandingGearComponent(LandingGearDefinition def) : base(def.Name)
    {
        if (def.GasLength <= def.Stroke)
            throw new Packages.PackageException($"gear.strut '{def.Name}': gasLength must exceed stroke.");
        _def = def;
        _contact = Vec(def.Contact);
    }

    public bool Collapsed => _collapsed;
    public double Load => _load;
    public double Compression => _compression;

    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        _position = bus.Register(_def.PositionVar, "ratio", 1.0);
        _brake = _def.BrakeVar is null ? VarHandle.Invalid : bus.Register(_def.BrakeVar, "ratio");
        _parking = _def.ParkingBrakeVar is null ? VarHandle.Invalid : bus.Register(_def.ParkingBrakeVar, "bool");
        _tiller = _def.TillerVar is null ? VarHandle.Invalid : bus.Register(_def.TillerVar, "ratio");
        _pedals = _def.PedalVar is null ? VarHandle.Invalid : bus.Register(_def.PedalVar, "ratio");
        string p = _def.Variables + ".";
        _outCompression = bus.Register(p + "compression_m", "m", 0, Name, "Strut compression relative to the 3D model pose");
        _outLoad = bus.Register(p + "load_n", "N", 0, Name);
        _outWow = bus.Register(p + "wow", "bool", 0, Name, "Weight on wheels");
        _outWheelRpm = bus.Register(p + "wheel_rpm", "rpm", 0, Name);
        _outSteer = bus.Register(p + "steering_deg", "deg", 0, Name);
        _outDamage = bus.Register("damage." + _def.Variables, "bool", 0, Name, "Gear collapsed");
    }

    public override void PreStep(StepContext env, in RigidBodyState state)
    {
        _gearDown = _bus[_position];
        double brake = _brake.IsValid ? _bus[_brake] : 0;
        if (_parking.IsValid && _bus[_parking] >= 0.5)
            brake = 1;
        _brakeLevel = Math.Clamp(brake, 0, 1);

        double steerTarget = 0;
        if (_tiller.IsValid) steerTarget += _bus[_tiller] * _def.TillerAngle;
        if (_pedals.IsValid) steerTarget += _bus[_pedals] * _def.PedalAngle;
        double limit = Math.Max(_def.TillerAngle, _def.PedalAngle);
        steerTarget = Math.Clamp(steerTarget, -limit, limit) * MathUtil.DegToRad;
        _steering = MathUtil.MoveTowards(_steering, steerTarget, _def.SteeringRate * MathUtil.DegToRad * env.Dt);
    }

    public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage)
    {
        var env = ctx.Step;
        var rho = env.Air.Density;

        // Aerodynamic drag of the extended gear.
        if (_def.DragArea > 0 && _gearDown > 0.01)
        {
            var va = ctx.AirVelocityAt(_contact);
            loads.AddForceAtPoint(va * (-0.5 * rho * va.Length * _def.DragArea * _gearDown), ctx.FromCg(_contact));
        }

        if (isFirstStage)
        {
            _compression = 0;
            _load = 0;
        }
        if (_collapsed || _gearDown < 0.98)
            return;

        var state = ctx.State;
        var r = ctx.FromCg(_contact);
        var pointEcef = state.PointPositionEcef(r);
        var ground = env.Ground.Query(pointEcef);
        double penetration = -ground.HeightAboveGround;
        if (penetration <= 0)
            return;

        var n = ground.NormalEcef;
        var vPoint = state.PointVelocityEcef(r);
        double vNormal = Vec3d.Dot(vPoint, n); // < 0 when compressing

        // Strut: compression measured along the ground normal (struts are near-vertical).
        double s = Math.Min(penetration, _def.Stroke);
        double sRate = -vNormal;
        double ratio = _def.GasLength / (_def.GasLength - s);
        double spring = _def.ExtendedForce * Math.Pow(ratio, _def.PolytropicExponent);
        double damping = (sRate > 0 ? _def.DampingCompression : _def.DampingRebound) * sRate * Math.Abs(sRate)
                         + _def.DampingLinear * sRate;
        double bottoming = penetration > _def.Stroke ? (penetration - _def.Stroke) * 5e7 + Math.Max(0, sRate) * 2e6 : 0;
        double fn = Math.Max(0, spring + damping + bottoming);

        if (isFirstStage && penetration > _def.Stroke && sRate > _def.CollapseSpeed)
            _collapsed = true;

        // Tyre: rolling direction from the steered wheel plane projected on the ground.
        var wheelForwardBody = new Vec3d(Math.Cos(_steering), Math.Sin(_steering), 0);
        var forward = state.BodyToEcef.Rotate(wheelForwardBody).RejectFrom(n).Normalized();
        var side = Vec3d.Cross(n, forward);
        var vTangent = vPoint - n * vNormal;
        double vf = Vec3d.Dot(vTangent, forward);
        double vs = Vec3d.Dot(vTangent, side);

        double surface = SurfaceFriction(ground.Surface);
        double muLong = (RollingFor(ground.Surface) + _def.BrakeFriction * _brakeLevel) * surface;
        double fLong = -muLong * fn * Math.Tanh(vf / 0.25);
        double slipScale = Math.Max(0.25, Math.Abs(vf) * Math.Tan(_def.PeakSlipAngle * MathUtil.DegToRad));
        double fLat = -_def.PeakFriction * surface * fn * Math.Tanh(vs / slipScale);

        // Friction circle.
        double maxTangential = _def.PeakFriction * surface * fn;
        double tangential = Math.Sqrt(fLong * fLong + fLat * fLat);
        if (tangential > maxTangential && tangential > 0)
        {
            double k = maxTangential / tangential;
            fLong *= k;
            fLat *= k;
        }

        var fEcef = n * fn + forward * fLong + side * fLat;
        loads.AddForceAtPoint(state.BodyToEcef.InverseRotate(fEcef), r);

        if (isFirstStage)
        {
            _compression = s;
            _load = fn;
            _rollingSpeed = vf;
        }
    }

    public override void PostStep(StepContext env, in RigidBodyState state)
    {
        bool wow = _load > 1.0;
        _bus[_outCompression] = (_gearDown >= 0.98 && !_collapsed ? _compression : 0) - _def.ModelCompression;
        _bus[_outLoad] = _load;
        _bus[_outWow] = wow ? 1 : 0;
        if (wow)
            _bus[_outWheelRpm] = _rollingSpeed / (2 * Math.PI * _def.TyreRadius) * 60;
        else
            _bus[_outWheelRpm] *= Math.Exp(-env.Dt / 8.0); // free wheel spin-down (brakes on retraction aside)
        _bus[_outSteer] = _steering * MathUtil.RadToDeg;
        _bus[_outDamage] = _collapsed ? 1 : 0;
    }

    private static double SurfaceFriction(SurfaceType s) => s switch
    {
        SurfaceType.Asphalt or SurfaceType.Concrete => 1.0,
        SurfaceType.Grass => 0.55,
        SurfaceType.Dirt => 0.65,
        SurfaceType.Water => 0.08,
        _ => 1.0,
    };

    private double RollingFor(SurfaceType s) => s switch
    {
        SurfaceType.Grass => _def.RollingFriction * 4,
        SurfaceType.Dirt => _def.RollingFriction * 3,
        SurfaceType.Water => 0.3,
        _ => _def.RollingFriction,
    };
}
