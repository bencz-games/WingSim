using Microsoft.Xna.Framework;
using WingSim.Aircraft.Packages;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;

namespace WingSim.Engine.Cameras;

/// <summary>
/// Where the views of one aircraft sit: the external camera distances and the pilot's eye. An E-2D is 17.6 m
/// long and a KC-10A 55 m, so one fixed distance would either fill the screen with one or lose the other. But
/// distances proportional to the size frame every aircraft at the same screen size, and then a KC-135 (span
/// 39.9 m) next to a 737 (35.9 m, with a fatter fuselage and bigger engines) reads as the smaller of the two:
/// size has to stay visible. So the distances follow a framing radius (<see cref="FramingRadius"/>): from a
/// 737-class airliner up, a fixed distance (true relative size: a bigger aircraft fills more of the screen),
/// only widened when a very large one would no longer fit; below it, the distance shrinks with the square root
/// of the size, so a light aircraft comes closer but still looks smaller than an airliner. A package may still
/// state its own distances (<c>cameras</c> in <c>package.json</c>); the bundled packages leave them to this law.
/// </summary>
/// <param name="Radius">Bounding radius of the rest-pose model, m.</param>
/// <param name="ChaseDistance">Chase camera distance from the CG, m.</param>
/// <param name="TailDistance">Locked tail camera distance from the CG, m.</param>
/// <param name="OrbitDistance">Orbit camera distance from the CG, m.</param>
/// <param name="CockpitEye">Pilot eye, body axes (X fwd, Y right, Z down) from the nose datum, m.</param>
public readonly record struct AircraftViewGeometry(float Radius, float ChaseDistance, float TailDistance, float OrbitDistance, Vec3d CockpitEye)
{
    /// <summary>Default distances in framing radii: a 737 (framing radius 27 m) gets 54 / 47 / 59 m.</summary>
    public const float ChaseRadii = 2.0f, TailRadii = 1.75f, OrbitRadii = 2.2f;

    /// <summary>Bounding radius of the reference airliner (737 MAX 8: 39.5 × 35.9 × 12.4 m → 27.4 m), m.</summary>
    public const float ReferenceRadius = 27f;

    /// <summary>
    /// Smallest framing radius per metre of bounding radius: two framing radii away (the chase view) the bounding
    /// sphere stays within ±42° of the view axis, inside the 55° × 16:9 field of view.
    /// </summary>
    public const float FitFraction = 0.75f;

    /// <summary>
    /// The radius the view distances are proportional to: <see cref="ReferenceRadius"/> from the reference airliner
    /// up (widened to <see cref="FitFraction"/> of the bounding radius for very large aircraft), √(R·R_ref) below it.
    /// The on-screen size, R / framing radius, never decreases with R: a bigger aircraft never looks smaller.
    /// </summary>
    public static float FramingRadius(float radius) =>
        radius >= ReferenceRadius ? MathF.Max(ReferenceRadius, FitFraction * radius) : MathF.Sqrt(radius * ReferenceRadius);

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
        float framing = FramingRadius(radius);
        return new AircraftViewGeometry(radius,
            (float)(section?.ChaseDistance ?? ChaseRadii * framing),
            (float)(section?.TailDistance ?? TailRadii * framing),
            (float)(section?.OrbitDistance ?? OrbitRadii * framing),
            eye);
    }
}
