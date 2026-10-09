using WingSim.Aircraft.FlightModel;
using WingSim.Core.Mathematics;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.Aircraft.Aerodynamics;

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
    private readonly Vec3d _axis;
    private readonly double _frontalArea, _planformArea, _volume;

    public AeroBodyComponent(AeroBodyDefinition def) : base(def.Name)
    {
        _def = def;
        _axis = Vec(def.Axis).Normalized();
        var nose = Vec(def.Nose);
        var centroid = nose - _axis * (def.Length * 0.5);
        _centroids = def.Mirror ? [centroid, new Vec3d(centroid.X, -centroid.Y, centroid.Z)] : [centroid];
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
        foreach (var c in _centroids)
        {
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
        }
    }
}
