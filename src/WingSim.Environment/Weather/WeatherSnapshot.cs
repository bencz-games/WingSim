using System.Collections.Immutable;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Surface;
using WingSim.Environment.Weather.Field;
using WingSim.Environment.Weather.Turbulence;

namespace WingSim.Environment.Weather;

/// <summary>
/// Immutable, double-precision description of the weather at one instant: the single authoritative input
/// of every physics consumer and, later, of the cloud renderer.
/// </summary>
/// <remarks>
/// <para><b>Lifecycle.</b> A builder (scenario, METAR/GRIB service on a background thread, UI) creates a new
/// snapshot — usually with a <c>with</c> expression on the current one — and hands it to
/// <see cref="WeatherSystem.Submit"/>. The <see cref="WeatherSystem"/> swaps it in at the next fixed-step
/// boundary, so all four RK4 stages of a step and all aircraft in a tick see the same weather. Snapshots are
/// never mutated; readers may keep a reference for as long as they like (render thread included).</para>
/// <para><b>Contents.</b></para>
/// <list type="bullet">
/// <item><see cref="Atmosphere"/>: T, T_d, p, ρ column (inversions, humidity, QNH ↔ station pressure).</item>
/// <item><see cref="Wind"/>: winds aloft + METAR surface wind + boundary layer (mean wind).</item>
/// <item><see cref="Features"/>: deterministic localised wind (microbursts, discrete gusts…), pure
/// functions of position and time.</item>
/// <item><see cref="Turbulence"/>: continuous-turbulence settings (each aircraft runs its own filters); the
/// clouds and the wind shear add their own (<see cref="CloudTurbulence(in WindQuery)"/>).</item>
/// <item><see cref="Runways"/> / <see cref="DefaultRunway"/>: runway condition reports (RWYCC per third).</item>
/// <item><see cref="Field"/>: the 4D weather field (GFS/ECMWF + METAR analysis), when real weather has one. Then each
/// aircraft samples the field at its own position (<see cref="FieldColumnCache"/>) and <see cref="Atmosphere"/> /
/// <see cref="Wind"/> are the field's column at the reference point (the world anchor), which the renderer and the
/// single-column consumers read.</item>
/// </list>
/// <para><b>Reading it from the renderer (clouds, workstream E).</b> The Engine can hold the snapshot published
/// by the simulation and derive textures from it without ever writing back:</para>
/// <list type="bullet">
/// <item>Cloud base estimate from the column: lifting condensation level
/// z_LCL ≈ 125 m·(T − T_d) at the surface (<see cref="AtmosphereColumn.Sample"/> → <see cref="AtmosphereSample.DewPoint"/>);
/// in-cloud check where <see cref="AtmosphereSample.RelativeHumidity"/> ≈ 1.</item>
/// <item>Cloud advection and wind streaks: <see cref="WindNed(in WindQuery)"/> at any point/altitude.</item>
/// <item>Cb cells: <see cref="Features"/> of type <c>OsegueraBowlesMicroburst</c> give position and strength
/// of convective downdrafts (rain shafts).</item>
/// <item>Cloud layers / coverage map: to be added by the cloud workstream as an immutable member of this
/// record (e.g. <c>CloudLayers</c> from <c>Weather/CloudLayers.cs</c>); physics will read the same analytic
/// layers (visibility, in-cloud, icing), never GPU data.</item>
/// </list>
/// <para><b>Replay.</b> <see cref="Version"/> and <see cref="ValidFrom"/> identify the snapshot; recording the
/// submitted snapshots (or their source parameters) reproduces the weather bit for bit.</para>
/// </remarks>
public sealed record WeatherSnapshot : IWindField
{
    /// <summary>ISA, calm, no turbulence, dry runways.</summary>
    public static WeatherSnapshot Standard { get; } = new();

    /// <summary>Monotonic version, assigned by the <see cref="WeatherSystem"/> when the snapshot is applied.</summary>
    public long Version { get; init; }

    /// <summary>Simulation time from which this snapshot is in force, s.</summary>
    public double ValidFrom { get; init; }

    /// <summary>Temperature/humidity/pressure profile.</summary>
    public AtmosphereColumn Atmosphere { get; init; } = AtmosphereColumn.Standard;

    /// <summary>Mean wind profile (layers, surface wind, boundary layer).</summary>
    public WindProfile Wind { get; init; } = WindProfile.Calm;

    /// <summary>Continuous turbulence settings.</summary>
    public TurbulenceSettings Turbulence { get; init; } = TurbulenceSettings.Off;

    /// <summary>
    /// The 4D weather field in force, or null (the scenario's single column everywhere). With a field the physics samples
    /// it per aircraft; <see cref="Atmosphere"/> and <see cref="Wind"/> are its column at the reference point.
    /// </summary>
    public WeatherFieldState? Field { get; init; }

    /// <summary>Deterministic wind features added to the mean wind (gusts, microbursts).</summary>
    public ImmutableArray<WindFeature> Features { get; init; } = [];

    /// <summary>Runway condition reports by runway designator (e.g. "SBGR 09L").</summary>
    public ImmutableDictionary<string, RunwayConditionReport> Runways { get; init; } = ImmutableDictionary<string, RunwayConditionReport>.Empty;

    /// <summary>Condition used for any runway without an explicit report.</summary>
    public RunwayConditionReport DefaultRunway { get; init; } = RunwayConditionReport.Dry;

    /// <summary>
    /// Cloud layers shared with the renderer (null = clear sky). Horizontal positions are east/north metres
    /// in <see cref="CloudFrame"/>; the time argument of its queries is the simulation time.
    /// </summary>
    public CloudLayers? Clouds { get; init; }

    /// <summary>Local tangent plane the cloud field (and the fog patches) are laid out in; null = no clouds.</summary>
    public LocalTangentFrame? CloudFrame { get; init; }

    /// <summary>Haze, fog, precipitation and surface state (visibility, RVR, wet runway, snow cover).</summary>
    public AtmosphericMedium Medium { get; init; } = AtmosphericMedium.Clear;

    /// <summary>The scenario this snapshot was built from (null when built directly from models).</summary>
    public WeatherScenario? Scenario { get; init; }

    /// <summary>
    /// Turbulence (EDR) and mean vertical draft at a point from the cloud field and the winds aloft
    /// (<see cref="Weather.Turbulence.CloudTurbulence"/>): in-cloud turbulence by genus, convective updrafts and
    /// sink, mixed-layer thermals under convective bases, Cb outflow, and clear-air turbulence in shear zones
    /// (Richardson number). Allocation free.
    /// </summary>
    public CloudTurbulenceSample CloudTurbulence(in WindQuery query) => CloudTurbulence(query, Wind, Atmosphere);

    /// <summary>
    /// <see cref="CloudTurbulence(in WindQuery)"/> with the clear-air turbulence computed from a given column (the weather
    /// field's column at an aircraft) instead of the reference column.
    /// </summary>
    public CloudTurbulenceSample CloudTurbulence(in WindQuery query, WindProfile wind, AtmosphereColumn atmosphere)
    {
        double cat = Weather.Turbulence.CloudTurbulence.ClearAirEdr(wind, atmosphere, query.AltitudeMsl, query.HeightAboveGround);
        if (Clouds is not { } clouds || CloudFrame is not { } frame)
            return new CloudTurbulenceSample(cat, 0);
        var local = frame.EcefToLocal(query.PositionEcef);
        var c = Weather.Turbulence.CloudTurbulence.Evaluate(clouds, local.X, local.Y, query.AltitudeMsl, query.HeightAboveGround, query.Time);
        return c with { Edr = Math.Sqrt(c.Edr * c.Edr + cat * cat) };
    }

    /// <summary>σ (m/s) of the cloud and clear-air turbulence at a point (<see cref="CloudTurbulence(in WindQuery)"/>).</summary>
    public double ConvectiveSigma(in WindQuery query, double time) => CloudTurbulence(query with { Time = time }).Sigma;

    /// <summary>
    /// Meteorological visibility at a point, m: haze, fog and precipitation of <see cref="Medium"/> plus the
    /// area-mean cloud extinction (inside a cloud layer, Koschmieder on its liquid water).
    /// </summary>
    public double VisibilityAt(Vec3d positionEcef, double altitudeMsl, double time = 0)
    {
        double sigma = Medium.ExtinctionAt(altitudeMsl);
        if (Clouds is { } clouds && CloudFrame is { } frame)
        {
            var local = frame.EcefToLocal(positionEcef);
            sigma += clouds.Extinction(local.X, local.Y, altitudeMsl, time);
        }
        return WingSim.Environment.Atmosphere.Visibility.VisibilityFromExtinction(sigma);
    }

    /// <summary>Report for a runway, or <see cref="DefaultRunway"/>.</summary>
    public RunwayConditionReport RunwayReport(string runway) =>
        Runways.TryGetValue(runway, out var r) ? r : DefaultRunway;

    /// <summary>
    /// Smooth (deterministic) wind at a point: mean profile plus every feature, NED of the query, m/s.
    /// Allocation free. Stochastic turbulence is added per aircraft on top of this.
    /// </summary>
    public Vec3d WindNed(in WindQuery query) => WindNed(query, Wind.VelocityNed(query.AltitudeMsl, query.HeightAboveGround));

    /// <summary>
    /// A given mean wind (the weather field's at an aircraft) plus every <see cref="WindFeature"/> and the convective
    /// updrafts and sink of the cloud field, NED, m/s. Allocation free.
    /// </summary>
    public Vec3d WindNed(in WindQuery query, Vec3d meanWindNed)
    {
        var w = meanWindNed;
        foreach (var f in Features)
            w += f.VelocityNed(query);
        // Convective updrafts and sink of the cloud field (NED: + down).
        if (Clouds is { } clouds && CloudFrame is { } frame)
        {
            var local = frame.EcefToLocal(query.PositionEcef);
            w += new Vec3d(0, 0, -Weather.Turbulence.CloudTurbulence.Evaluate(clouds, local.X, local.Y, query.AltitudeMsl, query.HeightAboveGround, query.Time).Updraft);
        }
        return w;
    }

    /// <inheritdoc/>
    public void SampleBatch(ReadOnlySpan<WindQuery> queries, Span<Vec3d> windNed)
    {
        if (windNed.Length < queries.Length)
            throw new ArgumentException("Destination too small.", nameof(windNed));
        for (int i = 0; i < queries.Length; i++)
            windNed[i] = WindNed(queries[i]);
    }
}
