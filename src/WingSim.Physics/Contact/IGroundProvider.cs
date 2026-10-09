using WingSim.Core.Mathematics;

namespace WingSim.Physics.Contact;

public enum SurfaceType : byte
{
    Asphalt,
    Concrete,
    Grass,
    Dirt,
    Water,
}

/// <summary>Result of a ground query below a point.</summary>
public readonly record struct GroundSample(
    double HeightAboveGround,
    double GroundElevation,
    Vec3d NormalEcef,
    SurfaceType Surface);

/// <summary>
/// Abstraction of "what is below me" used by landing gear and contact points.
/// Implemented by the world (terrain + airports); physics never depends on the terrain directly.
/// </summary>
public interface IGroundProvider
{
    GroundSample Query(Vec3d pointEcef);
}
