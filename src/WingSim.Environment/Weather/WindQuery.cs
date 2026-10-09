using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.Environment.Weather;

/// <summary>
/// Where and when a wind sample is wanted. The caller supplies both the ECEF position (for localised
/// features such as microbursts and gust fronts) and the heights it already knows (MSL from the geodetic
/// conversion, AGL from the ground provider), so the weather code never queries terrain itself.
/// </summary>
/// <param name="PositionEcef">Point in ECEF, m.</param>
/// <param name="AltitudeMsl">Geometric altitude above mean sea level, m.</param>
/// <param name="HeightAboveGround">Height above the terrain below the point, m.</param>
/// <param name="Time">Simulation time, s.</param>
/// <param name="NedToEcef">Local NED frame at the point; results are expressed in it.</param>
public readonly record struct WindQuery(Vec3d PositionEcef, double AltitudeMsl, double HeightAboveGround, double Time, Quatd NedToEcef)
{
    /// <summary>Builds a query at a geodetic position (convenience for tests and tools; not for hot paths).</summary>
    public static WindQuery At(GeodeticPosition position, double heightAboveGround, double time) =>
        new(Wgs84.GeodeticToEcef(position), position.Height, heightAboveGround, time,
            Wgs84.NedToEcef(position.Latitude, position.Longitude));
}

/// <summary>
/// A deterministic, localised contribution to the wind field (microburst, discrete gust, later thermals,
/// mountain waves, wake vortices). Features are immutable; their wind is a pure function of
/// <see cref="WindQuery"/>, so they can be sampled at the CG today and per aerodynamic strip later.
/// </summary>
public abstract class WindFeature
{
    /// <summary>Wind (air velocity) contributed at the query point, m/s, in the query's NED frame.</summary>
    public abstract Vec3d VelocityNed(in WindQuery query);
}

/// <summary>
/// Contract between the weather and the flight model for sampling the deterministic ("smooth") wind
/// field: mean wind profile plus every <see cref="WindFeature"/>. Stochastic turbulence is per aircraft and
/// not part of this field (see <see cref="Turbulence.DrydenTurbulence"/>).
/// </summary>
/// <remarks>
/// Per-strip sampling (doc 03 §9.2, a later step): an aerodynamic surface transforms its strip positions to
/// ECEF once per step, builds one <see cref="WindQuery"/> per strip (MSL and AGL from the CG values plus the
/// strip's vertical NED offset) and calls <see cref="SampleBatch"/>; it keeps <c>W(strip) − W(CG)</c> in body
/// axes and subtracts it from the strip's air velocity. When that is active the Dryden rotational gusts
/// (p_g, q_g, r_g) must be switched off, because the spatial field already contains them.
/// </remarks>
public interface IWindField
{
    /// <summary>Smooth wind at one point, NED of the query, m/s.</summary>
    Vec3d WindNed(in WindQuery query);

    /// <summary>Smooth wind at many points (no allocation).</summary>
    void SampleBatch(ReadOnlySpan<WindQuery> queries, Span<Vec3d> windNed);
}
