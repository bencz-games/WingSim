using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Per-frame camera and lighting state. The camera always sits at the origin of the GPU coordinate
/// system: world positions (double) are converted to camera-relative floats with <see cref="Relative"/>,
/// which keeps sub-millimetre precision anywhere on the planet.
/// </summary>
public sealed class RenderContext
{
    public Vec3d CameraPosition { get; set; }

    /// <summary>Rotation-only view matrix (camera at the origin).</summary>
    public Matrix View { get; set; } = Matrix.Identity;

    public Matrix Projection { get; private set; } = Matrix.Identity;
    public Matrix ViewProjection { get; private set; } = Matrix.Identity;

    public float FieldOfView { get; private set; } = MathHelper.ToRadians(55);
    public float AspectRatio { get; private set; } = 16f / 9f;
    public float NearPlane { get; private set; } = 0.1f;
    public float FarPlane { get; private set; } = 200_000f;

    /// <summary>1 / log2(far + 1), for logarithmic depth.</summary>
    public float LogDepthFactor => 1f / MathF.Log2(FarPlane + 1f);

    public Vector3 SunDirection { get; set; } = Vector3.Normalize(new Vector3(0.4f, 0.6f, -0.5f));
    public Vector3 SunColor { get; set; } = new(5.0f, 4.8f, 4.5f);
    public Vector3 SkyAmbient { get; set; } = new(0.42f, 0.55f, 0.75f);
    public Vector3 GroundAmbient { get; set; } = new(0.18f, 0.17f, 0.15f);
    public float Exposure { get; set; } = 1.0f;

    /// <summary>Sky radiance table (see <see cref="SkyLighting"/>), shared by sky and aerial perspective.</summary>
    public Texture2D? SkyLut { get; set; }

    /// <summary>Camera height above mean sea level, m (aerial perspective).</summary>
    public float CameraAltitude { get; set; }

    /// <summary>Sea-level haze extinction, 1/m (Koschmieder: 3.912 / visibility).</summary>
    public float FogDensity { get; set; } = 3.912f / 40_000f;

    /// <summary>Scale height of the haze layer, m.</summary>
    public float FogHeight { get; set; } = 1_400f;

    /// <summary>0 by day, 1 in astronomical night (stars).</summary>
    public float NightFactor { get; set; }

    public void SetProjection(float fieldOfViewRad, float aspect, float near, float far)
    {
        FieldOfView = fieldOfViewRad;
        AspectRatio = aspect;
        NearPlane = near;
        FarPlane = far;
        Projection = Matrix.CreatePerspectiveFieldOfView(fieldOfViewRad, aspect, near, far);
        ViewProjection = View * Projection;
    }

    /// <summary>Camera looking from <paramref name="position"/> along <paramref name="forward"/> (render axes).</summary>
    public void SetCamera(Vec3d position, Vector3 forward, Vector3 up)
    {
        CameraPosition = position;
        View = Matrix.CreateLookAt(Vector3.Zero, forward, up);
        ViewProjection = View * Projection;
    }

    /// <summary>World position → camera-relative GPU position.</summary>
    public Vector3 Relative(Vec3d worldPosition)
    {
        var d = worldPosition - CameraPosition; // subtract in double, then narrow
        return new Vector3((float)d.X, (float)d.Y, (float)d.Z);
    }
}
