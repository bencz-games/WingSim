using Microsoft.Xna.Framework;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.Engine.Globe;

/// <summary>
/// One frame of the globe camera (<see cref="GlobeCamera"/>), in double precision: where the camera is (ECEF), how it
/// looks (an ECEF → view rotation; view space is right-handed, x right, y up, the camera looking along −z) and the
/// perspective. Everything drawn on the globe — the surface, the markers, the labels, the runways — is projected through
/// this one struct, and picking inverts it, so the overlay sits exactly on the rendered surface. The GPU gets
/// <see cref="ViewProjection"/>, which takes camera-relative ECEF (float) positions: no large coordinate ever reaches a
/// float before the camera is subtracted in double.
/// </summary>
public readonly struct GlobeView
{
    /// <param name="cameraEcef">Camera position, ECEF, m.</param>
    /// <param name="right">View x axis in ECEF (unit).</param>
    /// <param name="up">View y axis in ECEF (unit).</param>
    /// <param name="back">View z axis in ECEF (unit; the camera looks along its negative).</param>
    /// <param name="fovY">Vertical field of view, rad.</param>
    /// <param name="width">Viewport width, pixels.</param>
    /// <param name="height">Viewport height, pixels.</param>
    /// <param name="near">Near plane, m.</param>
    /// <param name="far">Far plane, m.</param>
    /// <param name="shiftNdc">Horizontal shift of the optical axis in normalised device units (the axis through the free part of a screen half covered by a panel).</param>
    public GlobeView(Vec3d cameraEcef, Vec3d right, Vec3d up, Vec3d back, double fovY, int width, int height, double near, double far, double shiftNdc = 0)
    {
        ShiftNdc = shiftNdc;
        CameraEcef = cameraEcef;
        Right = right;
        Up = up;
        Back = back;
        FovY = fovY;
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Near = near;
        Far = far;
        TanHalfFovY = Math.Tan(0.5 * fovY);
        Aspect = Width / (double)Height;
    }

    /// <summary>Camera position, ECEF, m.</summary>
    public Vec3d CameraEcef { get; }

    /// <summary>View x axis (screen right) in ECEF.</summary>
    public Vec3d Right { get; }

    /// <summary>View y axis (screen up) in ECEF.</summary>
    public Vec3d Up { get; }

    /// <summary>View z axis in ECEF; the camera looks along −<see cref="Back"/>.</summary>
    public Vec3d Back { get; }

    /// <summary>Vertical field of view, rad.</summary>
    public double FovY { get; }

    /// <summary>tan(<see cref="FovY"/> / 2).</summary>
    public double TanHalfFovY { get; }

    /// <summary>Width / height.</summary>
    public double Aspect { get; }

    /// <summary>Viewport, pixels.</summary>
    public int Width { get; }

    /// <summary>Viewport, pixels.</summary>
    public int Height { get; }

    /// <summary>Near plane, m.</summary>
    public double Near { get; }

    /// <summary>Far plane, m.</summary>
    public double Far { get; }

    /// <summary>Horizontal shift of the optical axis, normalised device units (+ moves the image right).</summary>
    public double ShiftNdc { get; }

    /// <summary>The screen point the camera axis passes through, pixels.</summary>
    public Vector2 Centre => new((float)((ShiftNdc * 0.5 + 0.5) * Width), (float)(0.5 * Height));

    /// <summary>Distance from the camera to the ellipsoid centre, m.</summary>
    public double CameraRadius => CameraEcef.Length;

    /// <summary>Metres per pixel at distance <paramref name="distance"/> from the camera (at the screen centre).</summary>
    public double MetresPerPixel(double distance) => 2 * distance * TanHalfFovY / Height;

    /// <summary>A camera-relative ECEF vector in view space.</summary>
    public Vec3d ToView(Vec3d relative) => new(Vec3d.Dot(relative, Right), Vec3d.Dot(relative, Up), Vec3d.Dot(relative, Back));

    /// <summary>
    /// Projects an ECEF point to the screen (pixels, origin top left). Returns false when it is behind the camera or
    /// outside the near/far range; <paramref name="depth"/> is the view distance along the axis, m.
    /// </summary>
    public bool Project(Vec3d ecef, out Vector2 screen, out double depth)
    {
        var v = ToView(ecef - CameraEcef);
        depth = -v.Z;
        if (depth <= Near * 0.5)
        {
            screen = default;
            return false;
        }
        double sy = TanHalfFovY * depth, sx = sy * Aspect;
        double nx = v.X / sx, ny = v.Y / sy;
        screen = new Vector2((float)(((nx + ShiftNdc) * 0.5 + 0.5) * Width), (float)((0.5 - ny * 0.5) * Height));
        return depth <= Far;
    }

    /// <summary>The ECEF direction (unit) of the ray through a screen point (pixels).</summary>
    public Vec3d Ray(Vector2 screen)
    {
        double nx = screen.X / Width * 2 - 1 - ShiftNdc, ny = 1 - screen.Y / Height * 2;
        var d = Right * (nx * TanHalfFovY * Aspect) + Up * (ny * TanHalfFovY) - Back;
        return d.Normalized();
    }

    /// <summary>
    /// True when <paramref name="ecef"/> (a point on or near the ellipsoid) faces the camera: in front of the horizon plane
    /// of the sphere through it. The markers' shader applies the same test.
    /// </summary>
    public bool AboveHorizon(Vec3d ecef)
    {
        double r2 = ecef.LengthSquared;
        return Vec3d.Dot(ecef, CameraEcef) > r2;
    }

    /// <summary>
    /// The point where the ray through a screen point meets the ellipsoid raised by <paramref name="height"/> (m), or
    /// false when it misses (beyond the limb).
    /// </summary>
    public bool Pick(Vector2 screen, double height, out Vec3d ecef)
    {
        var d = Ray(screen);
        return IntersectEllipsoid(CameraEcef, d, height, out ecef);
    }

    /// <summary>The nearest intersection of a ray with the WGS-84 ellipsoid raised by <paramref name="height"/>, m.</summary>
    public static bool IntersectEllipsoid(Vec3d origin, Vec3d direction, double height, out Vec3d hit)
    {
        double a = Wgs84.SemiMajorAxis + height, b = Wgs84.SemiMinorAxis + height;
        // Scale to the unit sphere: x/a, y/a, z/b.
        var o = new Vec3d(origin.X / a, origin.Y / a, origin.Z / b);
        var d = new Vec3d(direction.X / a, direction.Y / a, direction.Z / b);
        double qa = Vec3d.Dot(d, d), qb = 2 * Vec3d.Dot(o, d), qc = Vec3d.Dot(o, o) - 1;
        double disc = qb * qb - 4 * qa * qc;
        if (disc < 0)
        {
            hit = default;
            return false;
        }
        double s = Math.Sqrt(disc);
        double t = (-qb - s) / (2 * qa);
        if (t < 0)
            t = (-qb + s) / (2 * qa);
        if (t < 0)
        {
            hit = default;
            return false;
        }
        hit = origin + direction * t;
        return true;
    }

    /// <summary>
    /// The view-projection matrix for camera-relative ECEF positions (row vectors, MonoGame convention, depth 0 … 1),
    /// with the projection of <see cref="Near"/> and <see cref="Far"/>.
    /// </summary>
    public Matrix ViewProjection
    {
        get
        {
            var view = new Matrix(
                (float)Right.X, (float)Up.X, (float)Back.X, 0,
                (float)Right.Y, (float)Up.Y, (float)Back.Y, 0,
                (float)Right.Z, (float)Up.Z, (float)Back.Z, 0,
                0, 0, 0, 1);
            var projection = Matrix.CreatePerspectiveFieldOfView((float)FovY, (float)Aspect, (float)Near, (float)Far);
            // ndc.x += shift: clip.x gains shift · clip.w, and clip.w = −z_view (row vectors: the third row's w is −1).
            projection.M31 -= (float)ShiftNdc;
            return view * projection;
        }
    }

    /// <summary>The camera's geodetic position.</summary>
    public GeodeticPosition CameraGeodetic => Wgs84.EcefToGeodetic(CameraEcef);
}
