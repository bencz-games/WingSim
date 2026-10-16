namespace WingSim.Audio.Dsp;

/// <summary>
/// Sound transmission loss of an airframe's wall, heard from inside (research 14 E2 §3.3): the field-incidence mass
/// law TL = 20·log₁₀(f·m_s) − 47 dB (Beranek &amp; Vér, <i>Noise and Vibration Control Engineering</i>, eq. 9.38), which is
/// exactly a first-order low-pass of corner f₀ = 10^(47/20)/m_s, combined in energy with the leakage of the apertures
/// (door and window seals, outflow valve, panel joints): a fraction a of the incident power gets through unattenuated,
/// so TL_eff = −10·log₁₀(10^(−TL/10) + a). The coincidence dip of the skin (≈ 8 kHz for 1.6 mm aluminium) and the
/// trim panels' double-wall resonance are not modelled (backlog 08).
/// </summary>
/// <param name="SurfaceMassKgM2">Surface mass of the wall (skin, frames, insulation, trim), kg/m².</param>
/// <param name="ApertureFraction">Fraction of the incident power that leaks through unsealed paths, 0–1.</param>
public readonly record struct FuselageTransmission(double SurfaceMassKgM2, double ApertureFraction)
{
    /// <summary>Corner of the mass law, Hz: below it the wall moves with the air and stops nothing.</summary>
    public double CornerHz => Math.Pow(10, 47.0 / 20.0) / Math.Max(SurfaceMassKgM2, 1e-3);

    /// <summary>Transmission loss at <paramref name="frequency"/>, dB (positive = quieter inside).</summary>
    /// <param name="frequency">Hz.</param>
    /// <returns>dB.</returns>
    public double LossDb(double frequency)
    {
        double x = frequency / CornerHz;
        double massLaw = 1.0 / (1.0 + x * x);
        return -10.0 * Math.Log10(massLaw + Math.Clamp(ApertureFraction, 0, 1));
    }
}
