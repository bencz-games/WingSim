using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;

namespace WingSim.Environment.Weather.Turbulence;

/// <summary>
/// Turbulence and vertical draft at one point from the weather state: intensity as an eddy dissipation rate
/// (EDR = ε^⅓, m^⅔/s, the ICAO reporting metric: light 0.1–0.2, moderate 0.3–0.4, severe ≥ 0.5) and the
/// mean (deterministic) vertical air motion, m/s, positive up.
/// </summary>
/// <param name="Edr">Combined eddy dissipation rate of all sources, m^⅔/s.</param>
/// <param name="Updraft">Mean vertical wind, m/s (+ up).</param>
public readonly record struct CloudTurbulenceSample(double Edr, double Updraft)
{
    /// <summary>σ (m/s, each axis) of this EDR in the von Kármán/Dryden model (<see cref="TurbulenceIntensity.SigmaFromEdr"/>).</summary>
    public double Sigma => TurbulenceIntensity.SigmaFromEdr(Edr);
}

/// <summary>
/// Cloud- and shear-generated turbulence, from the same cloud field the renderer draws (<see cref="CloudLayers"/>:
/// genus, base, top, the local coverage of the weather map and the genus' vertical density profile), so the
/// aircraft feels the clouds it flies through. Pure functions of position and time; allocation free.
/// </summary>
/// <remarks>
/// <para><b>In cloud</b> the EDR rises with the local cloud amount f = P(h)·w (profile × local coverage) to the
/// genus peak (smoothstep in f: no step entering or leaving a cloud). Peaks [est, within the ICAO/WMO
/// climatology of in-cloud turbulence: AC 00-45H §19, ICAO Doc 8896 Table 4-1, Sharman et al. 2014]:
/// Cu 0.15 (light), TCu 0.35 (moderate), Cb 0.6 (severe), Sc 0.12 (light chop), Ac 0.18 (light; castellanus
/// moderate), Ns 0.07, St 0.03 and As 0.04 (smooth), cirriform 0.02 (smooth).</para>
/// <para><b>Convective drafts</b> (Cu, TCu, Cb): the vertical wind follows the weather map's coverage anomaly,
/// w_z = W·(w − c)/(1 − c) with c the layer coverage — updrafts under and inside the cloud clusters, compensating
/// sink between them, zero on the area mean. W: Cu 2, TCu 7, Cb 15 m/s (Cb cores reach 20–30 m/s, LeMone &amp;
/// Zipser 1980; cumulus 1–5 m/s, Stull 1988 ch. 11). Below the base the draft grows from the ground through the
/// mixed layer (thermals); in the cloud it decays to the top (Cb: maximum aloft). Mixed-layer thermals under a
/// convective base add σ_w ≈ 0.6·w* (Deardorff scaling; w* ≈ 2 m/s under Cu, 3 m/s under TCu/Cb). Under Cb the
/// lowest 600 m get moderate gust-front/outflow turbulence (EDR 0.35) where the cell is.</para>
/// <para><b>Clear-air turbulence</b> from the winds aloft: the gradient Richardson number Ri = N²/(∂U/∂z)² over
/// ±300 m (N² from the potential temperature of the column). Kelvin–Helmholtz instability below Ri ≈ 0.25
/// (Miles–Howard): EDR ramps from 0 at Ri = 1 to 0.45 at Ri ≤ 0.25, only where the vertical shear exceeds
/// 3–6 m/s per km (jet-stream shear zones; the GTG's Ri/VWS indices, Sharman et al. 2006).</para>
/// </remarks>
public static class CloudTurbulence
{
    /// <summary>Thermal σ_w is converted to EDR with the same von Kármán scale as the in-cloud values.</summary>
    private static readonly double SigmaPerEdr = TurbulenceIntensity.SigmaFromEdr(1.0);

    /// <summary>In-cloud peak EDR of a genus, m^⅔/s.</summary>
    public static double PeakEdr(CloudType type) => type switch
    {
        CloudType.Cumulus => 0.15,
        CloudType.ToweringCumulus => 0.35,
        CloudType.Cumulonimbus => 0.60,
        CloudType.Stratocumulus => 0.12,
        CloudType.Altocumulus => 0.18,
        CloudType.Nimbostratus => 0.07,
        CloudType.Stratus => 0.03,
        CloudType.Altostratus => 0.04,
        _ => 0.02, // cirriform
    };

    /// <summary>Peak cluster-scale updraft of a convective genus, m/s (0 for stratiform genera).</summary>
    public static double PeakUpdraft(CloudType type) => type switch
    {
        CloudType.Cumulus => 2.0,
        CloudType.ToweringCumulus => 7.0,
        CloudType.Cumulonimbus => 15.0,
        _ => 0.0,
    };

    /// <summary>
    /// Cloud turbulence and draft at a point of the cloud field (east/north m in the cloud frame, altitude MSL,
    /// height above ground, simulation time).
    /// </summary>
    public static CloudTurbulenceSample Evaluate(CloudLayers clouds, double east, double north, double altitudeMsl, double heightAboveGround, double time)
    {
        ArgumentNullException.ThrowIfNull(clouds);
        double edr2 = 0, updraft = 0;
        var layers = clouds.Volumetric;
        double groundMsl = altitudeMsl - heightAboveGround;
        for (int i = 0; i < layers.Length; i++)
        {
            var l = layers[i];
            if (altitudeMsl > l.TopMsl || l.Thickness <= 0)
                continue;
            var profile = CloudLayers.Profile(l.Type);
            double w = clouds.LocalCoverage(i, east, north, time);
            bool convective = CloudLayers.IsConvective(l.Type);
            if (altitudeMsl >= l.BaseMsl)
            {
                double h = (altitudeMsl - l.BaseMsl) / l.Thickness;
                double local = w;
                if (profile.Anvil > 0)
                    local = Math.Pow(w, 1.0 - profile.Anvil * 0.7 * MathUtil.SmoothStep(0.6, 0.95, h));
                double amount = MathUtil.SmoothStep(0.0, 0.5, profile.Height(h) * local);
                double edr = PeakEdr(l.Type) * amount;
                edr2 += edr * edr;
                if (convective)
                {
                    // The thermals carry on into the cloud base and hand over to the in-cloud turbulence.
                    double thermal = ThermalEdr(l, 1.0, w) * (1 - MathUtil.SmoothStep(0.0, 0.15, h));
                    edr2 += thermal * thermal;
                    double shape = l.Type == CloudType.Cumulonimbus
                        ? (1 + 0.5 * Math.Sin(Math.PI * h)) * (1 - MathUtil.SmoothStep(0.85, 1.0, h))
                        : 1 - MathUtil.SmoothStep(0.5, 1.0, h);
                    updraft += PeakUpdraft(l.Type) * Anomaly(w, l.Coverage) * shape;
                }
            }
            else if (convective)
            {
                // Mixed layer below the base: thermals from the surface up, the draft pattern of the clusters above.
                double zi = Math.Max(l.BaseMsl - groundMsl, 1);
                double z = MathUtil.Clamp01(heightAboveGround / zi);
                double edr = ThermalEdr(l, z, w);
                edr2 += edr * edr;
                updraft += PeakUpdraft(l.Type) * Anomaly(w, l.Coverage) * MathUtil.SmoothStep(0.0, 0.4, z);
                if (l.Type == CloudType.Cumulonimbus)
                {
                    // Gust front / outflow under the cell: moderate turbulence in the lowest ~600 m.
                    double outflow = 0.35 * MathUtil.SmoothStep(0.3, 0.8, w) * (1 - MathUtil.SmoothStep(300, 600, heightAboveGround));
                    edr2 += outflow * outflow;
                }
            }
        }
        if (clouds.Cirrus is { } ci && altitudeMsl >= ci.BaseMsl && altitudeMsl <= ci.TopMsl && ci.Thickness > 0)
        {
            double edr = PeakEdr(ci.Type) * ci.Coverage * CloudLayers.Profile(ci.Type).Height((altitudeMsl - ci.BaseMsl) / ci.Thickness);
            edr2 += edr * edr;
        }
        return new CloudTurbulenceSample(Math.Sqrt(edr2), updraft);
    }

    /// <summary>
    /// Clear-air turbulence EDR from the vertical wind shear and the static stability (Richardson number) of the
    /// mean wind and the atmosphere column at an altitude; zero in the boundary layer (the low-altitude model).
    /// </summary>
    public static double ClearAirEdr(WindProfile wind, AtmosphereColumn atmosphere, double altitudeMsl, double heightAboveGround)
    {
        ArgumentNullException.ThrowIfNull(wind);
        ArgumentNullException.ThrowIfNull(atmosphere);
        const double half = 300;
        if (heightAboveGround < 1500 || wind.Layers.Count < 2)
            return 0;
        var upper = wind.VelocityNed(altitudeMsl + half, heightAboveGround + half);
        var lower = wind.VelocityNed(altitudeMsl - half, heightAboveGround - half);
        double shear = (upper - lower).Length / (2 * half);
        if (shear < 0.003)
            return 0;
        double thetaUp = PotentialTemperature(atmosphere, altitudeMsl + half);
        double thetaDown = PotentialTemperature(atmosphere, altitudeMsl - half);
        double n2 = 9.80665 / (0.5 * (thetaUp + thetaDown)) * (thetaUp - thetaDown) / (2 * half);
        double ri = n2 / (shear * shear);
        return 0.45 * MathUtil.SmoothStep(1.0, 0.25, ri) * MathUtil.SmoothStep(0.003, 0.006, shear);
    }

    private static double PotentialTemperature(AtmosphereColumn atmosphere, double altitudeMsl) =>
        atmosphere.Temperature(altitudeMsl) * Math.Pow(StandardAtmosphere.SeaLevelPressure / atmosphere.Pressure(altitudeMsl), 0.2857);

    /// <summary>Mixed-layer thermals at a normalised height z = h/z_i below a convective base: σ_w ≈ 0.6·w*, as EDR.</summary>
    private static double ThermalEdr(in CloudLayer layer, double z, double localCoverage)
    {
        double wStar = layer.Type == CloudType.Cumulus ? 2.0 : 3.0;
        double sigma = 0.6 * wStar * MathUtil.SmoothStep(0.0, 0.1, z) * (1 - 0.3 * z) * Math.Sqrt(Math.Max(localCoverage, layer.Coverage));
        return sigma / SigmaPerEdr;
    }

    /// <summary>Draft pattern of a convective layer: +1 under/in full cloud, −c/(1−c) in clear air, zero on the area mean.</summary>
    private static double Anomaly(double localCoverage, double layerCoverage) =>
        (localCoverage - layerCoverage) / Math.Max(0.25, 1 - layerCoverage);
}
