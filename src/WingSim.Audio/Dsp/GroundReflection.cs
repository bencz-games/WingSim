using System.Numerics;

namespace WingSim.Audio.Dsp;

/// <summary>
/// The ground under an outside listener as a second, image source (research 14 E2 §3.1): the direct path r₁ and the path
/// r₂ through the specular point of a flat ground interfere, |p/p_direct|² = |1 + Q·(r₁/r₂)·e^(−ik(r₂−r₁))|². Q is the
/// <b>spherical-wave</b> reflection coefficient (Chien &amp; Soroka 1975; Embleton, Piercy &amp; Daigle 1983;
/// Attenborough, Li &amp; Horoshenkov, "Predicting Outdoor Sound", 2007, §2.3):
/// Q = R_p + (1 − R_p)·F(w), with the plane-wave coefficient R_p = (Z cos θ − 1)/(Z cos θ + 1), the boundary-loss factor
/// F(w) = 1 + i√π·w·𝑤(w) (𝑤 the Faddeeva function, <see cref="Faddeeva"/>) and the numerical distance
/// w = ½(1 + i)·√(k r₂)·(cos θ + 1/Z), θ the angle of incidence from the normal and Z the normalised impedance of the
/// Delany–Bazley model of a porous ground, Z = 1 + 9.08 (f/σ)^−0.75 − i 11.9 (f/σ)^−0.73 (σ, the effective flow
/// resistivity, in kPa·s/m²; e^(+iωt) convention; the coefficient is evaluated in the e^(−iωt) convention of the
/// references and conjugated back). Far from grazing, F → 0 and Q is the plane-wave coefficient: grass (σ ≈ 200)
/// doubles the pressure at low frequency and dips where the paths are half a wavelength apart, pavement (σ ≥ 20 000)
/// reflects almost fully: what an aircraft-noise microphone 1.2 m above grass records (ICAO Annex 16) and the "jet
/// flanging" of an aircraft overhead. At grazing incidence R_p → −1 at every frequency (the plane wave alone would
/// cancel a source on the ground seen from the ground), and the ground wave, F → 1, restores the low frequencies: the
/// measured excess attenuation of a source near the ground, a dip in the low hundreds of hertz and not a silence.
/// Where the comb is finer than the path filter resolves (<see cref="ResolutionHz"/>), the two paths add in energy.
/// </summary>
/// <param name="Direct">Direct path length r₁, m.</param>
/// <param name="Reflected">Image path length r₂, m.</param>
/// <param name="CosIncidence">cos θ of the reflected ray at the ground (from the normal).</param>
/// <param name="FlowResistivity">σ, kPa·s/m².</param>
/// <param name="ResolutionHz">Finest comb spacing c/(r₂ − r₁) still represented coherently, Hz.</param>
public readonly record struct GroundReflection(double Direct, double Reflected, double CosIncidence, double FlowResistivity,
    double ResolutionHz)
{
    private static readonly double SqrtPi = Math.Sqrt(Math.PI);

    /// <summary>Normalised ground impedance at <paramref name="frequency"/> (Delany–Bazley, e^(+iωt)).</summary>
    /// <param name="frequency">Hz.</param>
    /// <param name="flowResistivity">σ, kPa·s/m².</param>
    /// <returns>Z/(ρc).</returns>
    public static Complex Impedance(double frequency, double flowResistivity)
    {
        double x = Math.Max(frequency, 1) / Math.Max(flowResistivity, 1e-3);
        return new Complex(1 + 9.08 * Math.Pow(x, -0.75), -11.9 * Math.Pow(x, -0.73));
    }

    /// <summary>
    /// The Faddeeva function 𝑤(z) = e^(−z²)·erfc(−iz), by Humlíček's rational approximations in four regions
    /// (J. Quant. Spectrosc. Radiat. Transfer 27, 437, 1982: "W4", relative error below 10⁻⁴), extended to the lower half
    /// plane by 𝑤(z) = 2e^(−z²) − 𝑤(−z).
    /// </summary>
    /// <param name="z">Argument.</param>
    /// <returns>𝑤(z).</returns>
    public static Complex Faddeeva(Complex z)
    {
        if (z.Imaginary < 0)
            return 2 * Complex.Exp(-z * z) - Faddeeva(-z);
        double x = z.Real, y = z.Imaginary;
        var t = new Complex(y, -x);
        double s = Math.Abs(x) + y;
        if (s >= 15)
            return t * 0.5641896 / (0.5 + t * t);
        if (s >= 5.5)
        {
            var u = t * t;
            return t * (1.410474 + u * 0.5641896) / (0.75 + u * (3 + u));
        }
        if (y >= 0.195 * Math.Abs(x) - 0.176)
        {
            return (16.4955 + t * (20.20933 + t * (11.96482 + t * (3.778987 + t * 0.5642236))))
                 / (16.4955 + t * (38.82363 + t * (39.27121 + t * (21.69274 + t * (6.699398 + t)))));
        }
        var v = t * t;
        return Complex.Exp(v) - t * (36183.31 - v * (3321.9905 - v * (1540.787 - v * (219.0313 - v * (35.76683 - v * (1.320522 - v * 0.56419))))))
             / (32066.6 - v * (24322.84 - v * (9022.228 - v * (2186.181 - v * (364.2191 - v * (61.57037 - v * (1.841439 - v)))))));
    }

    /// <summary>Plane-wave reflection coefficient at <paramref name="frequency"/> (e^(+iωt)).</summary>
    /// <param name="frequency">Hz.</param>
    /// <returns>R_p.</returns>
    public Complex PlaneWaveCoefficient(double frequency)
    {
        var zc = Impedance(frequency, FlowResistivity) * Math.Clamp(CosIncidence, 1e-3, 1);
        return (zc - 1) / (zc + 1);
    }

    /// <summary>Spherical-wave reflection coefficient at <paramref name="frequency"/> (e^(+iωt)).</summary>
    /// <param name="frequency">Hz.</param>
    /// <param name="speedOfSound">m/s.</param>
    /// <returns>Q.</returns>
    public Complex Coefficient(double frequency, double speedOfSound) =>
        Spherical(Impedance(frequency, FlowResistivity), CosIncidence, 2 * Math.PI * Math.Max(frequency, 1) / speedOfSound, Reflected);

    /// <summary>Q from the ground's impedance (e^(+iωt)), cos θ, the wavenumber and the image path.</summary>
    private static Complex Spherical(Complex impedance, double cosIncidence, double k, double reflected)
    {
        var z = Complex.Conjugate(impedance); // the references' e^(−iωt)
        double cos = Math.Clamp(cosIncidence, 0, 1);
        var rp = (z * cos - 1) / (z * cos + 1);
        var w = new Complex(0.5, 0.5) * Math.Sqrt(k * Math.Max(reflected, 1e-6)) * (cos + 1 / z);
        // |F| ≈ 1/(2|w|²) far from the ground-wave regime: below 6·10⁻⁴ (|w| > 30) Q is the plane-wave coefficient.
        if (w.Real * w.Real + w.Imaginary * w.Imaginary > 900 && w.Imaginary >= 0)
            return Complex.Conjugate(rp);
        var f = 1 + Complex.ImaginaryOne * SqrtPi * w * Faddeeva(w);
        return Complex.Conjugate(rp + (1 - rp) * f);
    }

    /// <summary>The level of direct plus reflected sound relative to the direct sound alone, dB (positive = louder).</summary>
    /// <param name="frequency">Hz.</param>
    /// <param name="speedOfSound">m/s.</param>
    /// <returns>dB.</returns>
    public double GainDb(double frequency, double speedOfSound)
    {
        var q = Coefficient(frequency, speedOfSound) * (Direct / Math.Max(Reflected, 1e-6));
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
    /// <see cref="Impedance"/> at the frequencies k·<paramref name="binHz"/>, k = 0 … length − 1 (k = 0 evaluated at 1 Hz,
    /// as <see cref="GainDb"/> does): the part of <see cref="GainSpectrum"/> that depends on the ground only, kept by the
    /// caller while the ground does not change.
    /// </summary>
    /// <param name="impedance">Output, one value per bin.</param>
    /// <param name="flowResistivity">σ, kPa·s/m².</param>
    /// <param name="binHz">Bin spacing, Hz.</param>
    public static void ImpedanceSpectrum(Span<Complex> impedance, double flowResistivity, double binHz)
    {
        for (int k = 0; k < impedance.Length; k++)
            impedance[k] = Impedance(Math.Max(k * binHz, 1), flowResistivity);
    }

    /// <summary>
    /// Multiplies <paramref name="amplitude"/>[k] by the pressure ratio √(10^(<see cref="GainDb"/>/10)) at k·<paramref name="binHz"/>
    /// (k = 0 at 1 Hz): the same quantity without a power, a logarithm or a sine per bin. The impedance comes from
    /// <see cref="ImpedanceSpectrum"/> and the interference phase advances by a fixed rotation from bin to bin.
    /// </summary>
    /// <param name="amplitude">Per-bin amplitudes, multiplied in place.</param>
    /// <param name="impedance">The ground's <see cref="ImpedanceSpectrum"/> for <see cref="FlowResistivity"/>.</param>
    /// <param name="binHz">Bin spacing, Hz.</param>
    /// <param name="speedOfSound">m/s.</param>
    public void GainSpectrum(Span<double> amplitude, ReadOnlySpan<Complex> impedance, double binHz, double speedOfSound)
    {
        if (impedance.Length < amplitude.Length)
            throw new ArgumentException("One impedance per bin.", nameof(impedance));
        double spread = Direct / Math.Max(Reflected, 1e-6);
        double delta = Math.Max(Reflected - Direct, 0);
        double coherence = CoherentFraction(speedOfSound);
        double dPhase = -2 * Math.PI * binHz * delta / speedOfSound;
        double rotRe = Math.Cos(dPhase), rotIm = Math.Sin(dPhase);
        double turnRe = 1, turnIm = 0; // e^(iφ) at bin k ≥ 1; bin 0 is evaluated at 1 Hz
        for (int k = 0; k < amplitude.Length; k++)
        {
            double f = Math.Max(k * binHz, 1);
            var q = Spherical(impedance[k], CosIncidence, 2 * Math.PI * f / speedOfSound, Reflected) * spread;
            double qr = q.Real, qi = q.Imaginary;
            double incoherent = 1 + qr * qr + qi * qi;
            double power = incoherent;
            if (coherence > 0)
            {
                double er, ei;
                if (k == 0)
                {
                    double phase = -2 * Math.PI * delta / speedOfSound;
                    er = Math.Cos(phase);
                    ei = Math.Sin(phase);
                }
                else
                {
                    double re = turnRe * rotRe - turnIm * rotIm;
                    turnIm = turnRe * rotIm + turnIm * rotRe;
                    turnRe = re;
                    er = turnRe;
                    ei = turnIm;
                }
                double sr = 1 + qr * er - qi * ei, si = qr * ei + qi * er;
                power = coherence * (sr * sr + si * si) + (1 - coherence) * incoherent;
            }
            amplitude[k] *= Math.Sqrt(Math.Max(power, 1e-6));
        }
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
