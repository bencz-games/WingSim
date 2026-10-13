using WingSim.Core.Mathematics;

namespace WingSim.Core.Geodesy;

/// <summary>
/// East-North-Up tangent frame anchored at a geodetic origin. Used for local "flat" coordinates
/// (terrain generation, airports) and as the anchor of the render space.
/// </summary>
public sealed class LocalTangentFrame
{
    /// <summary>Geodetic origin of the frame.</summary>
    public GeodeticPosition Origin { get; }

    /// <summary>The origin in ECEF, m.</summary>
    public Vec3d OriginEcef { get; }

    /// <summary>Rotation from ECEF into ENU axes.</summary>
    public Mat3d EcefToEnu { get; }

    /// <summary>Rotation from ENU axes into ECEF.</summary>
    public Mat3d EnuToEcef { get; }

    /// <summary>Creates the ENU frame tangent to the ellipsoid at <paramref name="origin"/>.</summary>
    public LocalTangentFrame(GeodeticPosition origin)
    {
        Origin = origin;
        OriginEcef = Wgs84.GeodeticToEcef(origin);
        double sLat = Math.Sin(origin.Latitude), cLat = Math.Cos(origin.Latitude);
        double sLon = Math.Sin(origin.Longitude), cLon = Math.Cos(origin.Longitude);
        var east = new Vec3d(-sLon, cLon, 0);
        var north = new Vec3d(-sLat * cLon, -sLat * sLon, cLat);
        var up = new Vec3d(cLat * cLon, cLat * sLon, sLat);
        EcefToEnu = Mat3d.FromRows(east, north, up);
        EnuToEcef = EcefToEnu.Transposed();
    }

    /// <summary>ECEF point → local east/north/up coordinates, m.</summary>
    public Vec3d EcefToLocal(Vec3d ecef) => EcefToEnu * (ecef - OriginEcef);

    /// <summary>Local east/north/up point → ECEF, m.</summary>
    public Vec3d LocalToEcef(Vec3d enu) => OriginEcef + EnuToEcef * enu;
}
