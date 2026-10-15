namespace WingSim.Environment.Atmosphere;

/// <summary>
/// Geopotential height H = Φ/g₀ of a geometric height on the real (latitude-dependent) Earth, and its inverse.
/// Weather models (GFS, ECMWF) and radiosondes give heights in geopotential metres; the aircraft flies at a geometric
/// height above the geoid. <see cref="StandardAtmosphere"/> and <see cref="AtmosphereColumn"/> use the US-1976 relation
/// H = r₀h/(r₀ + h) with one radius r₀ = 6 356 766 m (the 45° value), which places a model level up to ~27 m wrong at
/// 10 km near the equator or the poles (0.3 %, ≈ 1 hPa at cruise). The weather field therefore keeps the model's own
/// geopotential and converts the aircraft's geometric height with this formula before sampling.
/// </summary>
/// <remarks>
/// Normal gravity on the WGS-84 ellipsoid by Somigliana's formula, γ(φ) = γₑ(1 + k sin²φ)/√(1 − e² sin²φ)
/// (NIMA TR8350.2, eq. 4-1), and the effective radius R(φ) = a/(1 + f + m − 2f sin²φ) that makes the free-air gradient
/// of the inverse-square law match the ellipsoid's (Mahoney 2001, "A Discussion of Various Measures of Altitude"; the
/// same pair MetPy and the WRF post-processor use): H = (γ(φ)/g₀)·R h/(R + h). Error against the full normal-gravity
/// integral below 1 m up to 20 km.
/// </remarks>
public static class Geopotential
{
    private const double EquatorialGravity = 9.7803253359;     // γₑ, m/s² (WGS 84)
    private const double SomiglianaK = 0.00193185265241;       // k
    private const double EccentricitySquared = 0.00669437999013;
    private const double SemiMajorAxis = 6378137.0;
    private const double Flattening = 1.0 / 298.257223563;
    private const double GravityRatio = 0.00344978600308;      // m = ω²a²b/GM

    /// <summary>Normal gravity on the ellipsoid at a geodetic latitude (rad), m/s².</summary>
    public static double SurfaceGravity(double latitude)
    {
        double s2 = Math.Sin(latitude);
        s2 *= s2;
        return EquatorialGravity * (1 + SomiglianaK * s2) / Math.Sqrt(1 - EccentricitySquared * s2);
    }

    /// <summary>Effective Earth radius of the free-air gravity gradient at a latitude (rad), m.</summary>
    public static double EffectiveRadius(double latitude)
    {
        double s = Math.Sin(latitude);
        return SemiMajorAxis / (1 + Flattening + GravityRatio - 2 * Flattening * s * s);
    }

    /// <summary>Geopotential height (gpm) of a geometric height above MSL (m) at a latitude (rad).</summary>
    public static double GeopotentialHeight(double geometricHeight, double latitude)
    {
        double r = EffectiveRadius(latitude);
        return SurfaceGravity(latitude) / StandardAtmosphere.G0 * r * geometricHeight / (r + geometricHeight);
    }

    /// <summary>Geometric height above MSL (m) of a geopotential height (gpm) at a latitude (rad).</summary>
    public static double GeometricHeight(double geopotentialHeight, double latitude)
    {
        double r = EffectiveRadius(latitude);
        double h = geopotentialHeight * StandardAtmosphere.G0 / SurfaceGravity(latitude);
        return r * h / (r - h);
    }

    /// <summary>
    /// The "US-1976 geometric" height that has the same geopotential as the true geometric height
    /// <paramref name="geometricHeight"/> at <paramref name="latitude"/>: the coordinate in which a column built from
    /// geopotential levels (<see cref="StandardAtmosphere.GeopotentialToGeometric"/>) must be sampled.
    /// </summary>
    public static double ToStandardGeometric(double geometricHeight, double latitude) =>
        StandardAtmosphere.GeopotentialToGeometric(GeopotentialHeight(geometricHeight, latitude));

    /// <summary>Inverse of <see cref="ToStandardGeometric"/>.</summary>
    public static double FromStandardGeometric(double standardGeometricHeight, double latitude) =>
        GeometricHeight(StandardAtmosphere.GeometricToGeopotential(standardGeometricHeight), latitude);

    /// <summary>
    /// Constants of <see cref="ToStandardGeometric"/> at one latitude, for repeated conversions without trigonometry
    /// (the per-step path of the field cache).
    /// </summary>
    /// <param name="latitude">Geodetic latitude, rad.</param>
    public static StandardGeometricConversion ConversionAt(double latitude) =>
        new(SurfaceGravity(latitude) / StandardAtmosphere.G0, EffectiveRadius(latitude));
}

/// <summary>Precomputed constants of <see cref="Geopotential.ToStandardGeometric"/> at one latitude.</summary>
/// <param name="GravityRatio">γ(φ)/g₀.</param>
/// <param name="Radius">Effective radius R(φ), m.</param>
public readonly record struct StandardGeometricConversion(double GravityRatio, double Radius)
{
    /// <summary>US-1976 geometric height with the geopotential of the true geometric height <paramref name="h"/>, m.</summary>
    public double ToStandard(double h) =>
        StandardAtmosphere.GeopotentialToGeometric(GravityRatio * Radius * h / (Radius + h));
}
