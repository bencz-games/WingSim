using Microsoft.Xna.Framework;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;

namespace WingSim.Engine.Cameras;

/// <summary>Camera orbiting a target point (external views, model inspection). Angles in radians.</summary>
public sealed class OrbitCamera
{
    public Vec3d Target { get; set; }

    /// <summary>Azimuth around the target, measured in the render XZ plane (0 = looking towards −Z / north).</summary>
    public float Yaw { get; set; }

    /// <summary>Elevation of the camera above the target's horizon.</summary>
    public float Pitch { get; set; } = 0.25f;

    public float Distance { get; set; } = 60f;
    public float MinDistance { get; set; } = 3f;
    public float MaxDistance { get; set; } = 5_000f;

    public void Orbit(float deltaYaw, float deltaPitch)
    {
        Yaw = MathHelper.WrapAngle(Yaw + deltaYaw);
        Pitch = Math.Clamp(Pitch + deltaPitch, -1.45f, 1.45f);
    }

    public void Zoom(float factor) => Distance = Math.Clamp(Distance * factor, MinDistance, MaxDistance);

    public void Apply(RenderContext ctx)
    {
        // Camera sits "behind" the target along -forward; forward(yaw=0) = -Z.
        var forward = new Vector3(
            MathF.Sin(Yaw) * MathF.Cos(Pitch),
            -MathF.Sin(Pitch),
            -MathF.Cos(Yaw) * MathF.Cos(Pitch));
        var position = Target - new Vec3d(forward.X, forward.Y, forward.Z) * Distance;
        ctx.SetCamera(position, forward, Vector3.Up);
    }
}
