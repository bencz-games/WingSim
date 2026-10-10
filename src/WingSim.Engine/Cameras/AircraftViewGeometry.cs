using Microsoft.Xna.Framework;
using WingSim.Aircraft.Packages;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;

namespace WingSim.Engine.Cameras;

/// <summary>
/// Where the views of one aircraft sit: the external camera distances and the pilot's eye. An E-2D is 17.6 m
/// long and a KC-10A 55 m, so fixed distances would either fill the screen with one or lose the other; the
/// package states them (<c>cameras</c> in <c>package.json</c>) and anything it leaves out scales with the
/// model's bounding radius.
/// </summary>
/// <param name="Radius">Bounding radius of the rest-pose model, m.</param>
/// <param name="ChaseDistance">Chase camera distance from the CG, m.</param>
/// <param name="TailDistance">Locked tail camera distance from the CG, m.</param>
/// <param name="OrbitDistance">Orbit camera distance from the CG, m.</param>
/// <param name="CockpitEye">Pilot eye, body axes (X fwd, Y right, Z down) from the nose datum, m.</param>
public readonly record struct AircraftViewGeometry(float Radius, float ChaseDistance, float TailDistance, float OrbitDistance, Vec3d CockpitEye)
{
    /// <summary>Default distances in bounding radii: a 737 (radius ≈ 27 m) gets the classic 55 / 48 / 60 m.</summary>
    public const float ChaseRadii = 2.0f, TailRadii = 1.75f, OrbitRadii = 2.2f;

    /// <summary>
    /// Default eye as fractions of the fuselage length (behind the nose, left of and above the centre line):
    /// a typical flight deck sits ~8 % of the length aft of the nose. Only a fallback; packages should state it.
    /// </summary>
    private const double EyeAft = 0.084, EyeLeft = 0.014, EyeUp = 0.015;

    /// <summary>Distances and eye from the package section, the rest from the model bounds (glTF model space).</summary>
    public static AircraftViewGeometry From(CameraSection? section, BoundingBox modelBounds)
    {
        // Body-axis extent of the model: the 8 corners of the model-space box mapped to body axes.
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var corner in modelBounds.GetCorners())
        {
            var body = Vector3.Transform(corner, Frames.ModelToBody);
            min = Vector3.Min(min, body);
            max = Vector3.Max(max, body);
        }
        float radius = MathF.Max((max - min).Length() * 0.5f, 1f);
        double length = Math.Max(max.X - min.X, 1.0);
        var eye = section?.CockpitEye is [var x, var y, var z]
            ? new Vec3d(x, y, z)
            : new Vec3d(max.X - EyeAft * length, -EyeLeft * length, -EyeUp * length);
        return new AircraftViewGeometry(radius,
            (float)(section?.ChaseDistance ?? ChaseRadii * radius),
            (float)(section?.TailDistance ?? TailRadii * radius),
            (float)(section?.OrbitDistance ?? OrbitRadii * radius),
            eye);
    }
}
