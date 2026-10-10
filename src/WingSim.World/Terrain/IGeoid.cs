namespace WingSim.World.Terrain;

/// <summary>
/// Geoid model: the height of the geoid (≈ mean sea level) above the WGS-84 ellipsoid. Aeronautical data
/// (OurAirports, charts) gives elevations above MSL; the physics and the terrain work with ellipsoidal
/// heights, so h_ellipsoid = h_MSL + N(φ, λ). The undulation N reaches −106 m south of India and +85 m
/// over New Guinea (EGM2008), so it matters as soon as two data sources meet (DEM and airport elevations).
/// <para>
/// Ownership: workstream W1 (global terrain) provides the real model (EGM96/EGM2008 grid). Airports only
/// depend on this interface; until W1's model is wired in, <see cref="ZeroGeoid"/> keeps MSL = ellipsoid,
/// which is self-consistent as long as every height in the world goes through the same geoid.
/// </para>
/// </summary>
public interface IGeoid
{
    /// <summary>Geoid undulation N above the WGS-84 ellipsoid at a point, m (positive: geoid above the ellipsoid).</summary>
    double Undulation(double latitudeRad, double longitudeRad);
}

/// <summary>Placeholder geoid with zero undulation everywhere (MSL heights are used as ellipsoidal heights).</summary>
public sealed class ZeroGeoid : IGeoid
{
    public static readonly ZeroGeoid Instance = new();

    public double Undulation(double latitudeRad, double longitudeRad) => 0;
}

/// <summary>Conversions between MSL and ellipsoidal heights through an <see cref="IGeoid"/>.</summary>
public static class GeoidExtensions
{
    /// <summary>Ellipsoidal height of a point <paramref name="mslHeight"/> metres above mean sea level.</summary>
    public static double MslToEllipsoid(this IGeoid geoid, double latitudeRad, double longitudeRad, double mslHeight) =>
        mslHeight + geoid.Undulation(latitudeRad, longitudeRad);

    /// <summary>Height above mean sea level of a point at ellipsoidal height <paramref name="ellipsoidHeight"/>.</summary>
    public static double EllipsoidToMsl(this IGeoid geoid, double latitudeRad, double longitudeRad, double ellipsoidHeight) =>
        ellipsoidHeight - geoid.Undulation(latitudeRad, longitudeRad);
}
