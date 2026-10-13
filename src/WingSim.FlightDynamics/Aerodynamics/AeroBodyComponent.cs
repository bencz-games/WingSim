using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Aerodynamics;

public sealed class AeroBodyDefinition
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Nose point (datum) and unit axis pointing forward along the body.</summary>
    public double[] Nose { get; set; } = [0, 0, 0];
    public double[] Axis { get; set; } = [1, 0, 0];

    public double Length { get; set; }
    public double Diameter { get; set; }

    /// <summary>Axial drag coefficient on the frontal area (skin friction + pressure drag).</summary>
    public double AxialDrag { get; set; } = 0.08;

    /// <summary>Cross-flow drag coefficient on the planform (length × diameter).</summary>
    public double CrossflowDrag { get; set; } = 1.1;

    /// <summary>Munk moment factor (k2 − k1), reduced from slender-body theory by wing/tail interference.</summary>
    public double MunkFactor { get; set; } = 0.6;

    /// <summary>Volume fill ratio relative to a cylinder (nose and tail cone taper).</summary>
    public double VolumeRatio { get; set; } = 0.8;

    /// <summary>
    /// Linear normal-force slope per radian on the frontal area, applied at <see cref="NormalForceStation"/>.
    /// Large turbofan nacelles act as ring wings: C_Nα ≈ 2 near the inlet lip, more with inlet flow
    /// (doc 01 §2.3.1 item 4) — the forward, destabilising lift behind the 737 MAX pitch-up.
    /// </summary>
    public double NormalForceSlope { get; set; }

    /// <summary>Where the linear normal force acts, as a fraction of the length aft of the nose.</summary>
    public double NormalForceStation { get; set; }

    /// <summary>
    /// Fraction of the nacelle normal force that the wing behind it loses (pylon/wing interference),
    /// applied at the aft end of the body. Torenbeek treats wing-mounted nacelles as a pure forward shift
    /// of the aerodynamic centre with no net lift (Synthesis of Subsonic Airplane Design, App. E), i.e. 1.
    /// </summary>
    public double NormalForceCarryOver { get; set; }

    public bool Mirror { get; set; }
}

/// <summary>
/// Slender body (fuselage, nacelle): axial drag, Allen–Perkins cross-flow drag and the destabilising
/// Munk moment. The Munk moment is what makes a real fuselage reduce static margin and directional
/// stability — without it the tail would look too effective.
/// </summary>
public sealed class AeroBodyComponent : FlightComponent
{
    private readonly AeroBodyDefinition _def;
    private readonly Vec3d[] _centroids;
    private readonly Vec3d[] _normalForcePoints, _carryOverPoints;
    private readonly Vec3d _axis;
    private readonly double _frontalArea, _planformArea, _volume;

    public AeroBodyComponent(AeroBodyDefinition def) : base(def.Name)
    {
        _def = def;
        _axis = Vec(def.Axis).Normalized();
        var nose = Vec(def.Nose);
        var centroid = nose - _axis * (def.Length * 0.5);
        _centroids = def.Mirror ? [centroid, new Vec3d(centroid.X, -centroid.Y, centroid.Z)] : [centroid];
        var station = nose - _axis * (def.Length * def.NormalForceStation);
        _normalForcePoints = def.Mirror ? [station, new Vec3d(station.X, -station.Y, station.Z)] : [station];
        var tail = nose - _axis * def.Length;
        _carryOverPoints = def.Mirror ? [tail, new Vec3d(tail.X, -tail.Y, tail.Z)] : [tail];
        _frontalArea = Math.PI * def.Diameter * def.Diameter / 4;
        _planformArea = def.Length * def.Diameter;
        _volume = _frontalArea * def.Length * def.VolumeRatio;
    }

    public override void Bind(VariableBus bus)
    {
    }

    public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage)
    {
        double rho = ctx.Step.Air.Density;
        for (int k = 0; k < _centroids.Length; k++)
        {
            var c = _centroids[k];
            var axis = c.Y < 0 && _def.Mirror ? new Vec3d(_axis.X, -_axis.Y, _axis.Z) : _axis;
            var v = ctx.AirVelocityAt(c);
            double vAxial = Vec3d.Dot(v, axis);
            var vCross = v - axis * vAxial;
            double crossSpeed = vCross.Length;

            var f = axis * (-0.5 * rho * Math.Abs(vAxial) * vAxial * _def.AxialDrag * _frontalArea)
                    - vCross * (0.5 * rho * crossSpeed * _def.CrossflowDrag * _planformArea);
            // Munk: M = ρ·Vol·(k2−k1)·(V·a)·(V × a) — turns the body broadside to the flow.
            var munk = Vec3d.Cross(v, axis) * (rho * _volume * _def.MunkFactor * vAxial);

            loads.AddForceAtPoint(f, ctx.FromCg(c));
            loads.Moment += munk;

            if (_def.NormalForceSlope != 0)
            {
                // Ring-wing normal force N = q·S_f·C_Nα·sin α_local, opposing the local cross-flow.
                var p = _normalForcePoints[k];
                var vn = ctx.AirVelocityAt(p);
                double vnAxial = Vec3d.Dot(vn, axis);
                var vnCross = vn - axis * vnAxial;
                var normal = vnCross * (-0.5 * rho * vn.Length * _def.NormalForceSlope * _frontalArea);
                loads.AddForceAtPoint(normal, ctx.FromCg(p));
                // The wing carries over only the lift (body z) part; side force stays on the nacelle.
                if (_def.NormalForceCarryOver != 0)
                    loads.AddForceAtPoint(new Vec3d(0, 0, -normal.Z * _def.NormalForceCarryOver), ctx.FromCg(_carryOverPoints[k]));
            }
        }
    }
}
