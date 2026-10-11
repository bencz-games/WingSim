using WingSim.Core.Mathematics;

namespace WingSim.Physics.Contact;

/// <summary>
/// What the ground is made of at a contact point (decides tyre friction and rolling resistance). The
/// numeric values are the surface type ids of <c>WingSim.World.Terrain.IAirportSurfaces</c>: append only.
/// </summary>
public enum SurfaceType : byte
{
    Asphalt,
    Concrete,
    Grass,
    Dirt,
    Water,
    /// <summary>Gravel or crushed rock (unpaved runways, "GRVL", "PIÇARRA").</summary>
    Gravel,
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
