using System.Collections.Immutable;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Surface;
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
/// <item><see cref="Turbulence"/>: continuous-turbulence settings (each aircraft runs its own filters).</item>
/// <item><see cref="Runways"/> / <see cref="DefaultRunway"/>: runway condition reports (RWYCC per third).</item>
/// </list>
/// <para><b>Reading it from the renderer (clouds, workstream E).</b> The Engine can hold the snapshot published
/// by the simulation and derive textures from it without ever writing back:</para>
/// <list type="bullet">
/// <item>Cloud base estimate from the column: lifting condensation level
/// z_LCL ≈ 125 m·(T − T_d) at the surface (<see cref="AtmosphereColumn.Sample"/> → <see cref="AtmosphereSample.DewPoint"/>);
/// in-cloud check where <see cref="AtmosphereSample.RelativeHumidity"/> ≈ 1.</item>
/// <item>Cloud advection and wind streaks: <see cref="WindNed"/> at any point/altitude.</item>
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

    public AtmosphereColumn Atmosphere { get; init; } = AtmosphereColumn.Standard;
    public WindProfile Wind { get; init; } = WindProfile.Calm;
    public TurbulenceSettings Turbulence { get; init; } = TurbulenceSettings.Off;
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
    /// Standard deviation of the convective vertical gusts at a point, m/s: inside cumuliform cloud σ_w grows
    /// with the genus (Cu ≈ 1.5, TCu ≈ 3, Cb ≈ 6 m/s; doc 03 §4.7) and the local cloud fraction; below a
    /// convective base the thermals of the mixed layer give σ_w ≈ 0.6·w* down to a tenth of the base height.
    /// Zero without clouds or away from convection. Allocation free.
    /// </summary>
    public double ConvectiveSigma(in WindQuery query, double time)
    {
        if (Clouds is not { } clouds || CloudFrame is not { } frame)
            return 0;
        var local = frame.EcefToLocal(query.PositionEcef);
        double sigma = 0;
        var layers = clouds.Volumetric;
        for (int i = 0; i < layers.Length; i++)
        {
            var l = layers[i];
            double peak = l.Type switch
            {
                CloudType.Cumulus => 1.5,
                CloudType.ToweringCumulus => 3.0,
                CloudType.Cumulonimbus => 6.0,
                CloudType.Stratocumulus => 0.6,
                CloudType.Nimbostratus => 0.8,
                _ => 0,
            };
            if (peak <= 0)
                continue;
            double alt = query.AltitudeMsl;
            if (alt > l.TopMsl)
                continue;
            double w = clouds.LocalCoverage(i, local.X, local.Y, time);
            if (alt >= l.BaseMsl)
            {
                double hn = (alt - l.BaseMsl) / l.Thickness;
                sigma = Math.Max(sigma, peak * Math.Sqrt(w) * CloudLayers.Profile(l.Type).Height(hn));
            }
            else if (CloudLayers.IsConvective(l.Type))
            {
                // Mixed-layer thermals below the base: w* ≈ 2 m/s (Cu) … 3 m/s (Cb), σ_w ≈ 0.6·w*.
                double groundMsl = alt - query.HeightAboveGround;
                double zi = Math.Max(l.BaseMsl - groundMsl, 1);
                double z = query.HeightAboveGround / zi;
                double wStar = l.Type == CloudType.Cumulus ? 2.0 : 3.0;
                double shape = MathUtil.SmoothStep(0.0, 0.1, z) * (1 - 0.3 * MathUtil.Clamp01(z));
                sigma = Math.Max(sigma, 0.6 * wStar * shape * Math.Sqrt(Math.Max(w, l.Coverage)));
            }
        }
        return sigma;
    }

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
    public Vec3d WindNed(in WindQuery query)
    {
        var w = Wind.VelocityNed(query.AltitudeMsl, query.HeightAboveGround);
        foreach (var f in Features)
            w += f.VelocityNed(query);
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
