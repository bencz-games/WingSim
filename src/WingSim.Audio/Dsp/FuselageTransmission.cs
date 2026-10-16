namespace WingSim.Audio.Dsp;

/// <summary>
/// Sound transmission loss of an airframe's wall, heard from inside (research 14 E2 §3.3). A single panel follows the
/// field-incidence mass law TL = 20·log₁₀(f·m) − 47 dB (Beranek &amp; Vér, <i>Noise and Vibration Control
/// Engineering</i>, eq. 9.38), written as 10·log₁₀(1 + (f/f₀)²) so it stops nothing below f₀ = 10^(47/20)/m. An airliner's
/// wall is a double wall: skin and frames (m₁), an insulated cavity of depth d, the trim lining (m₂). As a mass–spring–mass
/// system it follows the mass law of m₁ + m₂ up to the mass–air–mass resonance f_r = (1/2π)·√(ρc²(m₁+m₂)/(d·m₁·m₂)) and
/// gains 12 dB per octave above it (the two masses decouple; the absorptive blanket damps the resonance: a second-order
/// response with Q = 0.5, no dip). Where the cavity is no longer thin (above f_d = c/(2πd)) the panels add as
/// TL₁ + TL₂ + 6 dB (Sharp 1978; Fahy &amp; Gardonio, <i>Sound and Structural Vibration</i>, §6.10); the two regimes add in
/// transmitted power, so the curve has no corner. A fuselage is quiet at mid and high frequency for this reason. The
/// leakage of the apertures (door and window seals, an open window) adds in energy: a fraction a of the incident power
/// gets through, TL_eff = −10·log₁₀(10^(−TL/10) + a). The coincidence dip of the skin (≈ 8 kHz for 1.6 mm aluminium)
/// and the frame resonances are not modelled (backlog 08).
/// </summary>
/// <param name="SurfaceMassKgM2">Surface mass of the outer wall (skin, stringers and frames smeared; the whole wall when single), kg/m².</param>
/// <param name="ApertureFraction">Fraction of the incident power that leaks through unsealed paths, 0–1.</param>
/// <param name="LiningMassKgM2">Surface mass of the inner lining, kg/m² (0: a single wall).</param>
/// <param name="CavityDepthM">Depth of the insulated cavity between the two, m.</param>
public readonly record struct FuselageTransmission(double SurfaceMassKgM2, double ApertureFraction, double LiningMassKgM2 = 0, double CavityDepthM = 0)
{
    /// <summary>Quality factor of the damped mass–air–mass resonance.</summary>
    public const double ResonanceQ = 0.5;

    private const double RhoC2 = 1.21 * 343.0 * 343.0;

    /// <summary>Whether the wall is double (a lining over a cavity).</summary>
    public bool IsDouble => LiningMassKgM2 > 0 && CavityDepthM > 0;

    /// <summary>Total surface mass, kg/m².</summary>
    public double TotalMassKgM2 => SurfaceMassKgM2 + (IsDouble ? LiningMassKgM2 : 0);

    /// <summary>Corner of the mass law of the whole wall, Hz: below it the wall moves with the air and stops nothing.</summary>
    public double CornerHz => Math.Pow(10, 47.0 / 20.0) / Math.Max(TotalMassKgM2, 1e-3);

    /// <summary>Mass–air–mass resonance of a double wall, Hz (NaN for a single wall).</summary>
    public double ResonanceHz => IsDouble
        ? Math.Sqrt(RhoC2 * (SurfaceMassKgM2 + LiningMassKgM2) / (CavityDepthM * SurfaceMassKgM2 * LiningMassKgM2)) / (2 * Math.PI)
        : double.NaN;

    /// <summary>Transmission loss at <paramref name="frequency"/>, dB (positive = quieter inside).</summary>
    /// <param name="frequency">Hz.</param>
    /// <returns>dB.</returns>
    public double LossDb(double frequency)
    {
        double tau = Math.Pow(10, -MassLaw(frequency, TotalMassKgM2) / 10);
        if (IsDouble)
        {
            double x = frequency / ResonanceHz;
            double decoupling = 10 * Math.Log10((1 - x * x) * (1 - x * x) + (x / ResonanceQ) * (x / ResonanceQ));
            double coupled = MassLaw(frequency, TotalMassKgM2) + decoupling;
            double split = MassLaw(frequency, SurfaceMassKgM2) + MassLaw(frequency, LiningMassKgM2) + 6;
            tau = Math.Pow(10, -coupled / 10) + Math.Pow(10, -split / 10);
        }
        return -10.0 * Math.Log10(tau + Math.Clamp(ApertureFraction, 0, 1));
    }

    /// <summary>Field-incidence mass law of one panel, dB.</summary>
    private static double MassLaw(double frequency, double mass)
    {
        double ratio = frequency / (Math.Pow(10, 47.0 / 20.0) / Math.Max(mass, 1e-3));
        return 10.0 * Math.Log10(1.0 + ratio * ratio);
    }
}
