using WingSim.Core.Mathematics;
using WingSim.Core.Units;

namespace WingSim.Environment.Weather.Turbulence;

/// <summary>
/// Continuous-turbulence settings carried by the weather snapshot. Turbulence is off by default.
/// </summary>
/// <remarks>
/// Severity follows MIL-F-8785C §3.7.2: the probability-of-exceedance (POE) curve index 1–7 of Fig. 7 sets
/// σ above 2000 ft (3 = light ≈ 10⁻², 4 = moderate ≈ 10⁻³, 6 = severe ≈ 10⁻⁵); below 1000 ft the
/// intensity follows the wind at 20 ft (W20). A reported surface gust (METAR) adds mechanical turbulence
/// near the ground even when the index is 0, because gusts without turbulence are a well-known defect of
/// simulators (doc 03 §3.4).
/// </remarks>
public sealed record TurbulenceSettings
{
    /// <summary>No continuous turbulence (gust-driven turbulence still applies if a gust is reported).</summary>
    public static TurbulenceSettings Off { get; } = new();

    /// <summary>MIL-F-8785C Fig. 7 curve index: 0 = none, 1–7 (3 light, 4 moderate, 6 severe).</summary>
    public int ProbabilityOfExceedanceIndex { get; init; }

    /// <summary>
    /// Optional eddy dissipation rate ε^⅓ (m^⅔/s, the ICAO reporting metric) that overrides the POE table
    /// above 2000 ft. 0 = unused. See <see cref="TurbulenceIntensity.SigmaFromEdr"/>.
    /// </summary>
    public double EddyDissipationRate { get; init; }

    /// <summary>Multiplier on every σ (scenario tuning; 1 = per specification).</summary>
    public double IntensityScale { get; init; } = 1.0;

    /// <summary>Use the METAR gust to raise the low-altitude intensity.</summary>
    public bool UseSurfaceGust { get; init; } = true;

    /// <summary>
    /// Mechanical turbulence of the surface layer from the actual mean wind: below 1 000 ft σ_w = 0.1·W20 (the
    /// MIL-F-8785C low-altitude law, ≈ 1.25·u* over open terrain, Panofsky &amp; Dutton 1984), raised over rougher
    /// ground by ln(20 ft/0.03 m)/ln(20 ft/z0). Weather built from a scenario turns it on; bare snapshots (tests)
    /// leave it off.
    /// </summary>
    public bool Mechanical { get; init; }

    /// <summary>Generate the rotational components p_g, q_g, r_g (disable when strips sample a spatial field).</summary>
    public bool RotationalGusts { get; init; } = true;

    /// <summary>Seed of the counter-based random stream (replays are bit-identical for the same seed).</summary>
    public ulong Seed { get; init; } = 0x5EED_0F_D2_7DE7UL;

    /// <summary>Light turbulence: MIL-F-8785C high-altitude POE index 3 (10⁻²).</summary>
    public static TurbulenceSettings Light => new() { ProbabilityOfExceedanceIndex = 3 };

    /// <summary>Moderate turbulence: POE index 4 (10⁻³).</summary>
    public static TurbulenceSettings Moderate => new() { ProbabilityOfExceedanceIndex = 4 };

    /// <summary>Severe turbulence: POE index 6 (10⁻⁵).</summary>
    public static TurbulenceSettings Severe => new() { ProbabilityOfExceedanceIndex = 6 };
}

/// <summary>Dryden parameters at one point: intensities (m/s) and scale lengths (m) for u, v, w.</summary>
public readonly record struct TurbulenceParameters(double SigmaU, double SigmaV, double SigmaW, double LengthU, double LengthV, double LengthW)
{
    /// <summary>No turbulence (all intensities zero): the filters can be skipped.</summary>
    public bool IsZero => SigmaU <= 0 && SigmaV <= 0 && SigmaW <= 0;
}

/// <summary>
/// MIL-F-8785C scale lengths and intensities as functions of height and severity (Dryden form).
/// </summary>
/// <remarks>
/// <para>Convention: MIL-F-8785C (L_w = h at low altitude, L_u = L_v), the same as JSBSim's <c>ttTustin</c>.
/// MIL-HDBK-1797 writes 2L_w = h, 2L_u = 2L_v with the filters in 2L — the spectra are identical.</para>
/// <list type="bullet">
/// <item>h &lt; 1000 ft AGL (MIL-F-8785C §3.7.2.3, Figs. 10–11): L_w = h, L_u = L_v = h/(0.177 + 0.000823h)^1.2,
/// σ_w = 0.1·W20, σ_u = σ_v = σ_w/(0.177 + 0.000823h)^0.4 (h, L in ft); h is clipped at 10 ft.</item>
/// <item>h &gt; 2000 ft: L_u = L_v = L_w = 1750 ft, σ_u = σ_v = σ_w from the POE table (Fig. 7).</item>
/// <item>1000–2000 ft: linear interpolation between the two models.</item>
/// </list>
/// <para>Low altitude uses the height above ground; the POE table is entered with altitude above MSL
/// (it is an atmospheric climatology, not a surface-layer law).</para>
/// </remarks>
public static class TurbulenceIntensity
{
    private const double Ft = Units.FeetToMeters;

    // MIL-F-8785C Fig. 7 (p. 49), σ (ft/s) by POE curve index (rows 1–7) and altitude (ft). Public-domain
    // data of the military specification; this is the digitisation also used by JSBSim's FGWinds.
    private static readonly double[] PoeAltitudesFt = [500, 1750, 3750, 7500, 15000, 25000, 35000, 45000, 55000, 65000, 75000, 80000];
    private static readonly double[][] PoeSigmaFtps =
    [
        [3.2, 2.2, 1.5, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0],
        [4.2, 3.6, 3.3, 1.6, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0],
        [6.6, 6.9, 7.4, 6.7, 4.6, 2.7, 0.4, 0.0, 0.0, 0.0, 0.0, 0.0],
        [8.6, 9.6, 10.6, 10.1, 8.0, 6.6, 5.0, 4.2, 2.7, 0.0, 0.0, 0.0],
        [11.8, 13.0, 16.0, 15.1, 11.6, 9.7, 8.1, 8.2, 7.9, 4.9, 3.2, 2.1],
        [15.6, 17.6, 23.0, 23.6, 22.1, 20.0, 16.0, 15.1, 12.1, 7.9, 6.2, 5.1],
        [18.7, 21.5, 28.4, 30.2, 30.7, 31.0, 25.2, 23.1, 17.5, 10.7, 8.4, 7.2],
    ];

    /// <summary>
    /// W20 for the low-altitude model by severity: light 15 kt, moderate 30 kt, severe 45 kt
    /// (MIL-F-8785C §3.7.2.3). Other indices are interpolated/extrapolated linearly — an estimate.
    /// </summary>
    public static double NominalW20(int poeIndex) => poeIndex switch
    {
        <= 0 => 0.0,
        <= 3 => 15.0 * poeIndex / 3.0 * Units.KnotsToMps,
        4 => 30.0 * Units.KnotsToMps,
        _ => (30.0 + 7.5 * (poeIndex - 4)) * Units.KnotsToMps,
    };

    /// <summary>σ (m/s) of the MIL-F-8785C Fig. 7 curve at an altitude (m), linear in altitude.</summary>
    public static double ProbabilityOfExceedanceSigma(int poeIndex, double altitudeMsl)
    {
        if (poeIndex <= 0)
            return 0.0;
        var row = PoeSigmaFtps[Math.Min(poeIndex, 7) - 1];
        double hFt = altitudeMsl / Ft;
        if (hFt <= PoeAltitudesFt[0])
            return row[0] * Ft;
        int last = PoeAltitudesFt.Length - 1;
        if (hFt >= PoeAltitudesFt[last])
            return row[last] * Ft;
        int i = 0;
        while (hFt > PoeAltitudesFt[i + 1])
            i++;
        double t = (hFt - PoeAltitudesFt[i]) / (PoeAltitudesFt[i + 1] - PoeAltitudesFt[i]);
        return MathUtil.Lerp(row[i], row[i + 1], t) * Ft;
    }

    /// <summary>
    /// σ (m/s) from the eddy dissipation rate EDR = ε^⅓ by matching the inertial subrange of the von Kármán
    /// spectrum to Kolmogorov's (C₁ ≈ 0.49): σ² = 0.49·(π/2)·1.339^(5/3)·(ε·L)^(2/3) ⇒ σ ≈ 1.12·EDR·L^⅓.
    /// Derived in doc 03 §4.2 and re-derived here; still to be validated against in-situ EDR data. L is the
    /// von Kármán scale (2500 ft = 762 m above 2000 ft, MIL-HDBK-1797).
    /// </summary>
    public static double SigmaFromEdr(double edr, double vonKarmanScale = 762.0) => 1.119 * edr * Math.Cbrt(vonKarmanScale);

    /// <summary>
    /// Dryden parameters at a point.
    /// </summary>
    /// <param name="settings">Severity and options.</param>
    /// <param name="heightAboveGround">m.</param>
    /// <param name="altitudeMsl">m.</param>
    /// <param name="windAt20Ft">Mean wind speed at 20 ft AGL from the wind profile, m/s.</param>
    /// <param name="gustSigmaU">σ_u implied by a reported surface gust at <paramref name="gustReferenceHeight"/>, m/s.</param>
    /// <param name="gustReferenceHeight">Anemometer height of the gust report, m.</param>
    /// <param name="roughnessLength">Aerodynamic roughness z0 of the ground, m (mechanical turbulence).</param>
    public static TurbulenceParameters Compute(TurbulenceSettings settings, double heightAboveGround, double altitudeMsl,
        double windAt20Ft, double gustSigmaU = 0, double gustReferenceHeight = 10, double roughnessLength = 0.03)
    {
        ArgumentNullException.ThrowIfNull(settings);
        int poe = settings.ProbabilityOfExceedanceIndex;

        // Low-altitude intensity: σ_w = 0.1·W20, W20 at least the nominal value of the severity.
        double sigmaWLow = poe > 0 ? 0.1 * Math.Max(windAt20Ft, NominalW20(poe)) : 0.0;
        if (settings.Mechanical)
        {
            const double z20 = 20 * Ft;
            double rough = Math.Log(z20 / 0.03) / Math.Log(z20 / Math.Clamp(roughnessLength, 1e-4, 1.0));
            sigmaWLow = Math.Max(sigmaWLow, 0.1 * windAt20Ft * rough);
        }
        if (settings.UseSurfaceGust && gustSigmaU > 0)
        {
            // Invert σ_u/σ_w = (0.177 + 0.000823h)^−0.4 at the anemometer height.
            double hRefFt = Math.Max(gustReferenceHeight / Ft, 10);
            sigmaWLow = Math.Max(sigmaWLow, gustSigmaU * Math.Pow(0.177 + 0.000823 * hRefFt, 0.4));
        }

        double sigmaHigh = settings.EddyDissipationRate > 0
            ? SigmaFromEdr(settings.EddyDissipationRate)
            : ProbabilityOfExceedanceSigma(poe, altitudeMsl);

        double hFt = Math.Max(heightAboveGround / Ft, 10.0);
        double lu, lw, su, sw;
        if (hFt <= 1000)
        {
            double k = 0.177 + 0.000823 * hFt;
            lw = hFt;
            lu = hFt / Math.Pow(k, 1.2);
            sw = sigmaWLow;
            su = sigmaWLow / Math.Pow(k, 0.4);
        }
        else if (hFt <= 2000)
        {
            double t = (hFt - 1000) / 1000;
            lu = lw = MathUtil.Lerp(1000, 1750, t);
            su = sw = MathUtil.Lerp(sigmaWLow, sigmaHigh, t);
        }
        else
        {
            lu = lw = 1750;
            su = sw = sigmaHigh;
        }

        double scale = settings.IntensityScale;
        return new TurbulenceParameters(su * scale, su * scale, sw * scale, lu * Ft, lu * Ft, lw * Ft);
    }
}
