using WingSim.Audio.Document;
using WingSim.Core.Mathematics;

namespace WingSim.Audio.Model;

/// <summary>The listener (the camera) at the frame's time.</summary>
public struct ListenerState
{
    /// <summary>Position, ECEF, m.</summary>
    public Vec3d Position { readonly get; set; }

    /// <summary>Orientation: listener axes (x ahead, y right, z down) → ECEF.</summary>
    public Quatd Orientation { readonly get; set; }

    /// <summary>Velocity, ECEF, m/s.</summary>
    public Vec3d Velocity { readonly get; set; }

    /// <summary>Index of the emitter whose airframe the listener is inside (−1 = outside every airframe).</summary>
    public int InsideEmitter { readonly get; set; }

    /// <summary>The interior space the listener is in when <see cref="InsideEmitter"/> ≥ 0 (cockpit or cabin).</summary>
    public SoundSpace Space { readonly get; set; }

    /// <summary>
    /// Height of the listener above the ground, m (NaN or ≤ 0: no ground model, nothing reflects). Outside an airframe the
    /// ground reflects every exterior sound towards it (Lloyd's mirror, <see cref="Dsp.GroundReflection"/>).
    /// </summary>
    public double GroundHeight { readonly get; set; }

    /// <summary>The local vertical at the listener, ECEF unit vector (up).</summary>
    public Vec3d Up { readonly get; set; }

    /// <summary>
    /// Effective flow resistivity of the ground under the listener, kPa·s/m² (Delany–Bazley: grass ≈ 200, packed earth
    /// ≈ 1 000, asphalt and concrete ≥ 20 000, which reflects like a rigid surface).
    /// </summary>
    public double GroundFlowResistivity { readonly get; set; }

    /// <summary>A listener at the origin, outside, facing ECEF +x, with no ground.</summary>
    public static ListenerState Outside => new()
    {
        Orientation = Quatd.Identity,
        InsideEmitter = -1,
        Space = SoundSpace.Exterior,
        GroundHeight = double.NaN,
        Up = Vec3d.UnitZ,
        GroundFlowResistivity = 200,
    };
}

/// <summary>An emitter's (an aircraft's) pose at the frame's time.</summary>
public struct EmitterPose
{
    /// <summary>Position of the package datum (the model origin, the nose), ECEF, m.</summary>
    public Vec3d DatumPosition { readonly get; set; }

    /// <summary>Attitude: body → ECEF.</summary>
    public Quatd BodyToEcef { readonly get; set; }

    /// <summary>Velocity of the airframe, ECEF, m/s.</summary>
    public Vec3d Velocity { readonly get; set; }
}

/// <summary>The air the sound travels through (at the listener and along the path).</summary>
public struct PropagationAir
{
    /// <summary>Temperature, K.</summary>
    public double Temperature { readonly get; set; }

    /// <summary>Pressure, Pa.</summary>
    public double Pressure { readonly get; set; }

    /// <summary>Water-vapour partial pressure, Pa.</summary>
    public double VaporPressure { readonly get; set; }

    /// <summary>Speed of sound along the path, m/s.</summary>
    public double SpeedOfSound { readonly get; set; }

    /// <summary>Velocity of the air (the wind), ECEF, m/s.</summary>
    public Vec3d Wind { readonly get; set; }

    /// <summary>ISA sea-level air at 70 % RH, calm.</summary>
    public static PropagationAir Standard => new()
    {
        Temperature = 288.15,
        Pressure = 101_325,
        VaporPressure = 0.7 * 1705.0,
        SpeedOfSound = 340.294,
    };
}
