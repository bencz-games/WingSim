using WingSim.Core.Mathematics;

namespace WingSim.Physics.Contact;

/// <summary>
/// What the ground is made of at a contact point (decides tyre friction and rolling resistance). The
/// numeric values are the surface type ids of <c>WingSim.World.Terrain.IAirportSurfaces</c>: append only.
/// </summary>
public enum SurfaceType : byte
{
    /// <summary>Asphalt pavement (runways, taxiways).</summary>
    Asphalt,

    /// <summary>Concrete pavement (runways, aprons).</summary>
    Concrete,

    /// <summary>Grass or turf: the default off-pavement surface.</summary>
    Grass,

    /// <summary>Bare earth or sand.</summary>
    Dirt,

    /// <summary>Open water (sea, lakes, rivers): no support for wheels.</summary>
    Water,

    /// <summary>Gravel or crushed rock (unpaved runways, "GRVL", "PIÇARRA").</summary>
    Gravel,
}

/// <summary>Result of a ground query below a point.</summary>
/// <param name="HeightAboveGround">Height of the queried point above the ground surface, m (negative below it).</param>
/// <param name="GroundElevation">Ellipsoidal height of the ground surface below the point, m.</param>
/// <param name="NormalEcef">Unit normal of the ground surface, ECEF axes.</param>
/// <param name="Surface">Surface type at that point.</param>
/// <param name="Rwycc">
/// Runway Condition Code reported for the surface at that point (ICAO GRF: 6 dry … 0 nil braking); 6 where nothing is
/// reported. The ground owns this, so the tyres see the condition of the pavement they actually roll on, every step.
/// </param>
/// <param name="ContaminantDepth">Reported standing water / slush depth at that point, m (0 = none).</param>
public readonly record struct GroundSample(
    double HeightAboveGround,
    double GroundElevation,
    Vec3d NormalEcef,
    SurfaceType Surface,
    int Rwycc = 6,
    double ContaminantDepth = 0);

/// <summary>
/// Abstraction of "what is below me" used by landing gear and contact points.
/// Implemented by the world (terrain + airports); physics never depends on the terrain directly.
/// </summary>
public interface IGroundProvider
{
    /// <summary>Samples the ground below a point. Called from the physics step: must be fast and allocation-free.</summary>
    /// <param name="pointEcef">Point to query, ECEF, m.</param>
    /// <returns>Height above ground, ground elevation, normal and surface type.</returns>
    GroundSample Query(Vec3d pointEcef);

    /// <summary>
    /// Geoid undulation N at a point, m: the height of mean sea level (the geoid) above the WGS-84 ellipsoid, so that
    /// the orthometric height is H = h − N. The physics state is ellipsoidal; the air (pressure, density, wind, the
    /// altimeter) is laid out above mean sea level, and the flight model converts with this once per step. It lives
    /// on the ground contract because the world owns the geoid (EGM2008, research 14 B1 §3.5) and the flight model
    /// must not reference the world; a world whose heights are already MSL-as-ellipsoid answers 0.
    /// </summary>
    /// <param name="latitude">Geodetic latitude, rad.</param>
    /// <param name="longitude">Longitude, rad.</param>
    /// <returns>N, m (EGM2008: −107 to +86 m).</returns>
    double GeoidUndulation(double latitude, double longitude);
}
