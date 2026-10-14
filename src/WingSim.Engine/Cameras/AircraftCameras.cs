using Microsoft.Xna.Framework;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;

namespace WingSim.Engine.Cameras;

/// <summary>A view that follows an aircraft. Look offsets come from the mouse (radians).</summary>
public interface IAircraftCamera
{
    string Name { get; }
    void Update(in AircraftPose aircraft, double dt);
    void Look(float deltaYaw, float deltaPitch);
    void Zoom(float factor);
    void Apply(RenderContext ctx);
}

/// <summary>
/// External chase view: behind and above, lagging the aircraft's heading like a camera ship. Distance and
/// zoom limits scale with the aircraft (<see cref="AircraftViewGeometry"/>).
/// </summary>
public sealed class ChaseCamera(AircraftViewGeometry geometry) : IAircraftCamera
{
    private Vec3d _target;
    private Vector3 _smoothedForward = -Vector3.UnitZ;
    private float _yaw, _pitch = 0.18f, _distance = geometry.ChaseDistance;
    private readonly float _minDistance = 0.44f * geometry.Radius; // 12 m for a 737
    private bool _initialised;

    public string Name => "Chase";

    public void Update(in AircraftPose aircraft, double dt)
    {
        var forward = aircraft.Forward;
        var flat = new Vector3(forward.X, 0, forward.Z);
        if (flat.LengthSquared() > 1e-4)
            flat.Normalize();
        float k = _initialised ? 1f - MathF.Exp(-(float)dt * 2.5f) : 1f;
        _smoothedForward = Vector3.Normalize(Vector3.Lerp(_smoothedForward, flat, k));
        _target = aircraft.CgRender;
        _initialised = true;
    }

    public void Look(float deltaYaw, float deltaPitch)
    {
        _yaw = MathHelper.WrapAngle(_yaw + deltaYaw);
        _pitch = Math.Clamp(_pitch + deltaPitch, -1.2f, 1.4f);
    }

    public void Zoom(float factor) => _distance = Math.Clamp(_distance * factor, _minDistance, 2000f);

    public void Apply(RenderContext ctx)
    {
        var heading = Matrix.CreateRotationY(-_yaw);
        var back = Vector3.TransformNormal(-_smoothedForward, heading);
        var offset = Vector3.Normalize(back * MathF.Cos(_pitch) + Vector3.Up * MathF.Sin(_pitch)) * _distance;
        var position = _target + new Vec3d(offset.X, offset.Y, offset.Z);
        ctx.SetCamera(position, Vector3.Normalize(-offset), Vector3.Up);
    }
}

/// <summary>
/// Locked external view from behind the tail: rigidly attached to the airframe, so it banks and pitches
/// with the aircraft (the "locked spot" view). The mouse swings it around, the wheel changes distance.
/// </summary>
public sealed class TailCamera(AircraftViewGeometry geometry) : IAircraftCamera
{
    private AircraftPose _pose;
    private float _yaw, _pitch = 0.12f, _distance = geometry.TailDistance;
    private readonly float _minDistance = 0.55f * geometry.Radius; // 15 m for a 737

    public string Name => "Tail";

    public void Update(in AircraftPose aircraft, double dt) => _pose = aircraft;

    public void Look(float deltaYaw, float deltaPitch)
    {
        _yaw = MathHelper.WrapAngle(_yaw + deltaYaw);
        _pitch = Math.Clamp(_pitch + deltaPitch, -1.2f, 1.4f);
    }

    public void Zoom(float factor) => _distance = Math.Clamp(_distance * factor, _minDistance, 600f);

    public void Apply(RenderContext ctx)
    {
        // Offset in body axes (X fwd, Y right, Z down): behind the CG, swung by yaw/pitch, above by pitch.
        var offsetBody = new Vector3(
            -MathF.Cos(_pitch) * MathF.Cos(_yaw),
            -MathF.Cos(_pitch) * MathF.Sin(_yaw),
            -MathF.Sin(_pitch)) * _distance;
        var offset = Vector3.TransformNormal(offsetBody, _pose.BodyToRender);
        var position = _pose.CgRender + new Vec3d(offset.X, offset.Y, offset.Z);
        ctx.SetCamera(position, Vector3.Normalize(-offset), _pose.Up);
    }
}

/// <summary>
/// Pilot's eye view, rigidly attached to the airframe; the mouse turns the head. The eye point (body axes from
/// the nose datum) comes from the package (<see cref="AircraftViewGeometry.CockpitEye"/>).
/// </summary>
public sealed class CockpitCamera(Vec3d eyeDatum) : IAircraftCamera
{
    private AircraftPose _pose;
    private float _headYaw, _headPitch = -0.08f; // positive = looking up
    private float _fovScale = 1f;
    private double _time;

    public string Name => "Cockpit";
    public float FieldOfViewScale => _fovScale;

    /// <summary>
    /// Airframe buffet felt at the pilot's seat, 0..1 (stall, speedbrake wake): shakes the eye point at the 737's
    /// ~9–13 Hz buffet frequencies, up to ≈ 1.5 cm and 0.2° [est].
    /// </summary>
    public float Buffet { get; set; }

    public void Update(in AircraftPose aircraft, double dt)
    {
        _pose = aircraft;
        _time += dt;
    }

    public void Look(float deltaYaw, float deltaPitch)
    {
        _headYaw = Math.Clamp(_headYaw + deltaYaw, -2.6f, 2.6f);
        _headPitch = Math.Clamp(_headPitch - deltaPitch, -1.2f, 1.2f);
    }

    public void Zoom(float factor) => _fovScale = Math.Clamp(_fovScale * factor, 0.35f, 1.4f);

    /// <summary>Sets the head pose: yaw and pitch (radians, positive pitch looks up) and the field-of-view scale.</summary>
    public void SetHead(float yaw, float pitch, float fovScale)
    {
        _headYaw = Math.Clamp(yaw, -2.6f, 2.6f);
        _headPitch = Math.Clamp(pitch, -1.2f, 1.2f);
        _fovScale = Math.Clamp(fovScale, 0.35f, 1.4f);
    }

    public void Apply(RenderContext ctx)
    {
        // Head rotation in body axes (yaw about body Z, pitch about body Y), then into render space.
        double shake = Buffet > 0 ? Buffet * (Math.Sin(2 * Math.PI * 9.3 * _time) + 0.6 * Math.Sin(2 * Math.PI * 13.1 * _time + 1.0)) / 1.6 : 0;
        var head = Matrix.CreateRotationY(_headPitch + (float)(shake * 0.0035)) * Matrix.CreateRotationZ(_headYaw);
        var lookBody = Vector3.TransformNormal(Vector3.UnitX, head);
        var upBody = Vector3.TransformNormal(-Vector3.UnitZ, head);
        var forward = Vector3.TransformNormal(lookBody, _pose.BodyToRender);
        var up = Vector3.TransformNormal(upBody, _pose.BodyToRender);
        ctx.SetCamera(_pose.PointRender(eyeDatum + new Vec3d(0, 0, 0.015 * shake)), forward, up);
    }
}

/// <summary>Free orbit around the aircraft (inspection, screenshots), starting at the aircraft's orbit distance.</summary>
public sealed class AircraftOrbitCamera(AircraftViewGeometry geometry) : IAircraftCamera
{
    private readonly OrbitCamera _orbit = new() { Distance = geometry.OrbitDistance, Pitch = 0.25f };

    public string Name => "Orbit";
    public OrbitCamera Orbit => _orbit;

    /// <summary>Offset of the orbit centre from the aircraft CG, render axes (east, up, south), m: frames what lies beyond the aircraft.</summary>
    public Vec3d TargetOffset { get; set; }

    public void Update(in AircraftPose aircraft, double dt) => _orbit.Target = aircraft.CgRender + TargetOffset;
    public void Look(float deltaYaw, float deltaPitch) => _orbit.Orbit(deltaYaw, deltaPitch);
    public void Zoom(float factor) => _orbit.Zoom(factor);
    public void Apply(RenderContext ctx) => _orbit.Apply(ctx);
}
