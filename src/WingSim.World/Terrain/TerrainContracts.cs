namespace WingSim.World.Terrain;

/// <summary>Flattens terrain under airports (and other man-made areas): returns the replacement height.</summary>
public interface ITerrainFlattening
{
    /// <summary>Height (m, WGS-84 ellipsoid) the terrain must take at this point, blended with <paramref name="terrainHeight"/>; false when the point is not affected.</summary>
    bool TryFlatten(double latitudeRad, double longitudeRad, double terrainHeight, out double height);
}

/// <summary>Paved and man-made surfaces drawn and simulated on top of the terrain (runways, taxiways, aprons).</summary>
public interface IAirportSurfaces
{
    /// <summary>Surface at a point, if any: height (m, WGS-84 ellipsoid), surface type id (see WingSim.World surface types) and pavement normal.</summary>
    bool TryGetSurface(double latitudeRad, double longitudeRad, out double height, out int surfaceType);

    /// <summary>
    /// As <see cref="TryGetSurface(double, double, out double, out int)"/>, plus the runway condition the airport reports
    /// for that surface (RWYCC 6 and no contaminant when none is reported): what the physics' ground sample carries.
    /// </summary>
    bool TryGetSurface(double latitudeRad, double longitudeRad, out double height, out int surfaceType, out int rwycc,
        out double contaminantDepth)
    {
        rwycc = 6;
        contaminantDepth = 0;
        return TryGetSurface(latitudeRad, longitudeRad, out height, out surfaceType);
    }
}
