using System.Numerics;

namespace WingSim.Audio.Dsp;

/// <summary>
/// The ground under an outside listener as a second, image source (Lloyd's mirror; research 14 E2 §3.1): the direct path
/// r₁ and the path r₂ through the specular point of a flat ground interfere,
/// |p/p_direct|² = |1 + Q·(r₁/r₂)·e^(−ik(r₂−r₁))|², with Q the plane-wave reflection coefficient of the ground,
/// Q = (Z cos θ − 1)/(Z cos θ + 1), θ the angle of incidence from the normal and Z the normalised impedance of the
/// Delany–Bazley model of a porous ground, Z = 1 + 9.08 (f/σ)^−0.75 − i 11.9 (f/σ)^−0.73 (σ, the effective flow
/// resistivity, in kPa·s/m²; Embleton, Piercy &amp; Daigle 1983; e^(+iωt) convention). Grass (σ ≈ 200) doubles the
/// pressure at low frequency and dips where the paths are half a wavelength apart; pavement (σ ≥ 20 000) reflects
/// almost fully. This is what an aircraft-noise microphone 1.2 m above grass records (ICAO Annex 16), and the "jet
/// flanging" of an aircraft passing overhead. Where the comb is finer than the path filter resolves
/// (<see cref="ResolutionHz"/>), the two paths add in energy instead. The spherical-wave (ground-wave) term
/// matters only at grazing incidence and is left out (backlog 08).
/// </summary>
/// <param name="Direct">Direct path length r₁, m.</param>
/// <param name="Reflected">Image path length r₂, m.</param>
/// <param name="CosIncidence">cos θ of the reflected ray at the ground (from the normal).</param>
/// <param name="FlowResistivity">σ, kPa·s/m².</param>
/// <param name="ResolutionHz">Finest comb spacing c/(r₂ − r₁) still represented coherently, Hz.</param>
public readonly record struct GroundReflection(double Direct, double Reflected, double CosIncidence, double FlowResistivity,
    double ResolutionHz)
{
    /// <summary>Normalised ground impedance at <paramref name="frequency"/> (Delany–Bazley).</summary>
    /// <param name="frequency">Hz.</param>
    /// <param name="flowResistivity">σ, kPa·s/m².</param>
    /// <returns>Z/(ρc).</returns>
    public static Complex Impedance(double frequency, double flowResistivity)
    {
        double x = Math.Max(frequency, 1) / Math.Max(flowResistivity, 1e-3);
        return new Complex(1 + 9.08 * Math.Pow(x, -0.75), -11.9 * Math.Pow(x, -0.73));
    }

    /// <summary>Plane-wave reflection coefficient at <paramref name="frequency"/>.</summary>
    /// <param name="frequency">Hz.</param>
    /// <returns>Q.</returns>
    public Complex Coefficient(double frequency)
    {
        var zc = Impedance(frequency, FlowResistivity) * Math.Clamp(CosIncidence, 1e-3, 1);
        return (zc - 1) / (zc + 1);
    }

    /// <summary>The level of direct plus reflected sound relative to the direct sound alone, dB (positive = louder).</summary>
    /// <param name="frequency">Hz.</param>
    /// <param name="speedOfSound">m/s.</param>
    /// <returns>dB.</returns>
    public double GainDb(double frequency, double speedOfSound)
    {
        var q = Coefficient(frequency) * (Direct / Math.Max(Reflected, 1e-6));
        double delta = Math.Max(Reflected - Direct, 0);
        double coherence = CoherentFraction(speedOfSound);
        double incoherent = 1 + q.Magnitude * q.Magnitude;
        double coherent = incoherent;
        if (coherence > 0)
        {
            double phase = -2 * Math.PI * frequency * delta / speedOfSound;
            var sum = 1 + q * new Complex(Math.Cos(phase), Math.Sin(phase));
            coherent = sum.Magnitude * sum.Magnitude;
        }
        double power = coherence * coherent + (1 - coherence) * incoherent;
        return 10 * Math.Log10(Math.Max(power, 1e-6));
    }

    /// <summary>
    /// Share of the interference kept: 1 while the comb spacing c/Δr is at least twice the resolution, 0 below the
    /// resolution, linear between.
    /// </summary>
    /// <param name="speedOfSound">m/s.</param>
    /// <returns>0–1.</returns>
    public double CoherentFraction(double speedOfSound)
    {
        double delta = Reflected - Direct;
        if (delta <= 1e-9)
            return 1;
        double spacing = speedOfSound / delta;
        return Math.Clamp((spacing - ResolutionHz) / ResolutionHz, 0, 1);
    }
}
