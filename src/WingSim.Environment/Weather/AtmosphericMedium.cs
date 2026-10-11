using System.Runtime.CompilerServices;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;

namespace WingSim.Environment.Weather;

/// <summary>
/// A fog or mist layer on the ground. The extinction is <see cref="Extinction"/> up to the knee
/// (<see cref="KneeMsl"/>, half the depth) and falls exponentially above it with scale height
/// <see cref="ScaleHeight"/> (a quarter of the depth), so the nominal <see cref="TopMsl"/> is where σ has
/// dropped to e⁻² of the ground value: from above, a flat white top with a soft edge, as radiation fog looks.
/// </summary>
/// <param name="GroundMsl">Ground (station) elevation, m MSL.</param>
/// <param name="TopMsl">Nominal fog top, m MSL.</param>
/// <param name="Extinction">Extinction near the ground, 1/m.</param>
/// <param name="Kind">Radiation, advection or mist.</param>
/// <param name="Patchiness">0 uniform … 1 patches (the renderer modulates σ with a 2D field of this contrast).</param>
/// <param name="DriftEast">Drift of the fog field (patches, advection banks) with the surface wind, m/s east.</param>
/// <param name="DriftNorth">Drift, m/s north.</param>
public readonly record struct FogLayer(double GroundMsl, double TopMsl, double Extinction, FogKind Kind, double Patchiness,
    double DriftEast = 0, double DriftNorth = 0)
{
    /// <summary>Altitude below which σ is uniform, m MSL.</summary>
    public double KneeMsl => GroundMsl + 0.5 * (TopMsl - GroundMsl);

    /// <summary>Scale height of the exponential top, m.</summary>
    public double ScaleHeight => Math.Max(0.25 * (TopMsl - GroundMsl), 0.5);

    /// <summary>Area-mean extinction at an altitude, 1/m.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double ExtinctionAt(double altitudeMsl) =>
        altitudeMsl <= KneeMsl ? Extinction : Extinction * Math.Exp(-(altitudeMsl - KneeMsl) / ScaleHeight);

    /// <summary>Optical depth along a straight path between two altitudes, of length <paramref name="length"/> m (closed form).</summary>
    public double OpticalDepth(double fromMsl, double toMsl, double length)
    {
        double lo = Math.Min(fromMsl, toMsl), hi = Math.Max(fromMsl, toMsl);
        double dh = hi - lo;
        if (dh < 1e-6)
            return ExtinctionAt(lo) * length;
        double knee = KneeMsl, h = ScaleHeight;
        double perMetre = length / dh; // path length per metre of altitude
        double below = Math.Clamp(knee, lo, hi) - lo;
        double a = Math.Max(lo, knee), b = hi;
        double above = b > a ? h * (Math.Exp(-(a - knee) / h) - Math.Exp(-(b - knee) / h)) : 0;
        return Extinction * perMetre * (below + above);
    }
}

/// <summary>Precipitation falling below the cloud base.</summary>
/// <param name="Type">Hydrometeor type.</param>
/// <param name="RateMmPerHour">Liquid-equivalent rate at the ground, mm/h.</param>
/// <param name="Extinction">Extinction of the falling precipitation, 1/m (<see cref="Visibility.PrecipitationExtinction"/>).</param>
/// <param name="BaseMsl">Base of the precipitating cloud, m MSL (precipitation fills the air below it).</param>
/// <param name="Showers">Falls in shafts under the convective cells instead of uniformly.</param>
/// <param name="ReachesGround">False for virga: it evaporates in dry air before reaching the ground.</param>
public readonly record struct PrecipitationState(PrecipitationType Type, double RateMmPerHour, double Extinction, double BaseMsl,
    bool Showers, bool ReachesGround = true)
{
    /// <summary>Frozen hydrometeors (snow, grains, pellets, hail): slow, tumbling, white.</summary>
    public bool IsFrozen => Type is PrecipitationType.Snow or PrecipitationType.SnowGrains or PrecipitationType.IcePellets
        or PrecipitationType.Hail;

    /// <summary>
    /// Typical fall speed of the hydrometeors, m/s (rain 4–9 m/s by drop size, Gunn &amp; Kinzer 1949;
    /// snowflakes ~1 m/s; drizzle ~1.5 m/s; hail 10+ m/s).
    /// </summary>
    public double FallSpeed => Type switch
    {
        PrecipitationType.Snow or PrecipitationType.SnowGrains => 1.0,
        PrecipitationType.RainAndSnow => 2.5,
        PrecipitationType.Drizzle or PrecipitationType.FreezingDrizzle => 1.5,
        PrecipitationType.Hail => 12.0,
        PrecipitationType.IcePellets => 5.0,
        _ => 4.0 + 0.3 * Math.Min(RateMmPerHour, 15.0),
    };
}

/// <summary>
/// The participating medium of the weather other than clouds: haze (aerosol), fog or mist on the ground and
/// falling precipitation, plus the surface consequences (wetness, snow cover) and storm activity. One value
/// in the <see cref="WeatherSnapshot"/>: physics reads visibility and RVR from it, the renderer draws the
/// same extinction (fog, rain shafts, light visibility), so the two always agree.
/// </summary>
public sealed record AtmosphericMedium
{
    /// <summary>Clear standard air: 40 km haze, nothing else.</summary>
    public static AtmosphericMedium Clear { get; } = new();

    /// <summary>Elevation of the reference station, m MSL.</summary>
    public double StationElevation { get; init; }

    /// <summary>Haze (aerosol) extinction at the station, 1/m (MOR: <see cref="Visibility.MorOpticalDepth"/>/σ).</summary>
    public double HazeExtinction { get; init; } = Atmosphere.Visibility.ExtinctionFromVisibility(40_000);

    /// <summary>Scale height of the haze above the station, m (the boundary-layer aerosol).</summary>
    public double HazeScaleHeight { get; init; } = 1_400;

    /// <summary>Fog or mist on the ground, or null.</summary>
    public FogLayer? Fog { get; init; }

    /// <summary>Precipitation, or null.</summary>
    public PrecipitationState? Precipitation { get; init; }

    /// <summary>Wetness of exposed surfaces 0 dry … 1 flooded (rain, melting snow, dew in fog).</summary>
    public double SurfaceWetness { get; init; }

    /// <summary>Snow cover of the ground 0 … 1.</summary>
    public double SnowCover { get; init; }

    /// <summary>Lightning flashes per minute visible from the station (0 = no thunderstorm).</summary>
    public double LightningRate { get; init; }

    /// <summary>Haze extinction at an altitude, 1/m.</summary>
    public double HazeExtinctionAt(double altitudeMsl) =>
        HazeExtinction * Math.Exp(-(altitudeMsl - StationElevation) / HazeScaleHeight);

    /// <summary>Precipitation extinction at an altitude (area mean, below the cloud base), 1/m.</summary>
    public double PrecipitationExtinctionAt(double altitudeMsl)
    {
        if (Precipitation is not { } p || altitudeMsl > p.BaseMsl)
            return 0;
        if (!p.ReachesGround)
        {
            // Virga: evaporates over the lower part of the fall.
            double fraction = MathUtil.SmoothStep(StationElevation, p.BaseMsl, altitudeMsl);
            return p.Extinction * fraction;
        }
        return p.Extinction;
    }

    /// <summary>Total area-mean extinction (haze + fog + precipitation) at an altitude, 1/m. Clouds are separate (<see cref="CloudLayers"/>).</summary>
    public double ExtinctionAt(double altitudeMsl) =>
        HazeExtinctionAt(altitudeMsl) + (Fog?.ExtinctionAt(altitudeMsl) ?? 0) + PrecipitationExtinctionAt(altitudeMsl);

    /// <summary>Horizontal meteorological optical range at an altitude, m.</summary>
    public double VisibilityAt(double altitudeMsl) => Atmosphere.Visibility.VisibilityFromExtinction(ExtinctionAt(altitudeMsl));

    /// <summary>
    /// Optical depth along a straight path between two altitudes, <paramref name="length"/> m long: haze
    /// (exponential), fog (closed form) and precipitation (uniform below the base), each integrated exactly.
    /// </summary>
    public double OpticalDepth(double fromMsl, double toMsl, double length)
    {
        double dh = toMsl - fromMsl;
        double haze;
        double x = dh / HazeScaleHeight;
        double start = HazeExtinctionAt(fromMsl);
        haze = Math.Abs(x) > 1e-6 ? start * length * (1 - Math.Exp(-x)) / x : start * length;
        double fog = Fog?.OpticalDepth(fromMsl, toMsl, length) ?? 0;
        double precip = 0;
        if (Precipitation is { } p)
        {
            double lo = Math.Min(fromMsl, toMsl), hi = Math.Max(fromMsl, toMsl);
            double fraction = hi - lo < 1e-6 ? (lo <= p.BaseMsl ? 1 : 0) : Math.Clamp((p.BaseMsl - lo) / (hi - lo), 0, 1);
            precip = (p.ReachesGround ? p.Extinction : 0.5 * p.Extinction) * length * fraction;
        }
        return haze + fog + precip;
    }

    /// <summary>
    /// Optical depth of the fog and precipitation alone (no haze, which the renderer's aerial perspective
    /// already applies) along a straight path: what the weather adds to a light's extinction.
    /// </summary>
    public double WeatherOpticalDepth(double fromMsl, double toMsl, double length)
    {
        double fog = Fog?.OpticalDepth(fromMsl, toMsl, length) ?? 0;
        if (Precipitation is not { } p || p.Showers)
            return fog;
        double lo = Math.Min(fromMsl, toMsl), hi = Math.Max(fromMsl, toMsl);
        double fraction = hi - lo < 1e-6 ? (lo <= p.BaseMsl ? 1 : 0) : Math.Clamp((p.BaseMsl - lo) / (hi - lo), 0, 1);
        return fog + p.Extinction * length * fraction;
    }

    /// <summary>
    /// Runway visual range (m) at the touchdown zone for a background luminance (cd/m²): Allard's law for the
    /// runway lights and the MOR, from the extinction 2.5 m above the ground (ICAO observer height).
    /// </summary>
    public double RunwayVisualRange(double backgroundLuminance) =>
        Atmosphere.Visibility.RunwayVisualRange(ExtinctionAt(StationElevation + 2.5), backgroundLuminance);
}
