using WingSim.Core.Mathematics;

namespace WingSim.Environment.Celestial;

/// <summary>
/// The wavelengths the clear-sky model is computed at, and how its results become linear sRGB (Bruneton 2017,
/// "A Qualitative and Quantitative Evaluation of 8 Clear Sky Models", IEEE TVCG 23(12), and his precomputed-scattering
/// demo: the scattering is computed per wavelength and the spectra converted with the CIE colour-matching functions).
/// Three "wavelengths" taken as the sRGB channels (680, 550, 440 nm, the former model) misplace the colour of light
/// that crossed a long path: through 25 air masses the sun at 2° came out (0.515, 0.411) instead of (0.489, 0.441), a
/// magenta red, and the sky light under a sunrise overcast lilac (research 14 N1 §3.7, FECHA 4.12/4.14).
/// <see cref="Wavelengths"/> samples cover 380–730 nm in equal bins, computed three at a time (<see cref="Bands"/>);
/// each band's three values map to sRGB through a 3×3 matrix (<see cref="BandToSrgb"/>): the bins' solar spectrum ×
/// CIE 1931 2° functions → XYZ → sRGB, normalised so that the sun above the atmosphere is (1, 1, 1), the white the model
/// has always used (the white balance maps the clear noon to D65 afterwards).
/// Data: the solar spectral irradiance above the atmosphere and the ozone absorption cross-section (Serdyuchenko et al.
/// 2014, 293 K) at 10 nm from 360 to 830 nm, the values of Bruneton's demo (BSD-3); the colour-matching functions by the
/// multi-lobe fit of Wyman, Sloan &amp; Shirley 2013 (JCGT 2(2)), within ~1 % of the CIE tables.
/// </summary>
public static class SpectralSampling
{
    /// <summary>Number of wavelengths the sky is computed at (a multiple of 3).</summary>
    public const int Wavelengths = 15;

    /// <summary>Groups of three wavelengths, each computed like one RGB model.</summary>
    public const int Bands = Wavelengths / 3;

    /// <summary>Shortest wavelength of the sampled range, nm.</summary>
    public const double MinWavelength = 380;

    /// <summary>Longest wavelength of the sampled range, nm.</summary>
    public const double MaxWavelength = 730;

    private const double TableStart = 360, TableStep = 10;

    // Extraterrestrial solar spectral irradiance, W m⁻² nm⁻¹, 360–830 nm every 10 nm.
    private static readonly double[] SolarIrradiance =
    [
        1.11776, 1.14259, 1.01249, 1.14716, 1.72765, 1.73054, 1.6887, 1.61253, 1.91198, 2.03474, 2.02042, 2.02212,
        1.93377, 1.95809, 1.91686, 1.8298, 1.8685, 1.8931, 1.85149, 1.8504, 1.8341, 1.8345, 1.8147, 1.78158, 1.7533,
        1.6965, 1.68194, 1.64654, 1.6048, 1.52143, 1.55622, 1.5113, 1.474, 1.4482, 1.41018, 1.36775, 1.34188, 1.31429,
        1.28303, 1.26758, 1.2367, 1.2082, 1.18737, 1.14683, 1.12362, 1.1058, 1.07124, 1.04992,
    ];

    // Ozone absorption cross-section, m² per molecule, 360–830 nm every 10 nm (the Chappuis band peaks near 600 nm).
    private static readonly double[] OzoneCrossSection =
    [
        1.18e-27, 2.182e-28, 2.818e-28, 6.636e-28, 1.527e-27, 2.763e-27, 5.52e-27, 8.451e-27, 1.582e-26, 2.316e-26,
        3.669e-26, 4.924e-26, 7.752e-26, 9.016e-26, 1.48e-25, 1.602e-25, 2.139e-25, 2.755e-25, 3.091e-25, 3.5e-25,
        4.266e-25, 4.672e-25, 4.398e-25, 4.701e-25, 5.019e-25, 4.305e-25, 3.74e-25, 3.215e-25, 2.662e-25, 2.238e-25,
        1.852e-25, 1.473e-25, 1.209e-25, 9.423e-26, 7.455e-26, 6.566e-26, 5.105e-26, 4.15e-26, 4.228e-26, 3.237e-26,
        2.451e-26, 2.801e-26, 2.534e-26, 1.624e-26, 1.465e-26, 2.078e-26, 1.383e-26, 7.105e-27,
    ];

    /// <summary>
    /// Ozone number density at the peak of the profile, 1/m³: 300 Dobson units spread over the 15 km half width of the
    /// tent profile (2.687e20 molecules/m² per DU). With the cross-sections this reproduces the former RGB values
    /// (<see cref="AtmosphericScattering.OzoneAbsorption"/> at 680, 550 and 440 nm) exactly.
    /// </summary>
    public const double OzonePeakDensity = 300 * 2.687e20 / 15_000;

    private static readonly double[] Centres = new double[Wavelengths];
    private static readonly Mat3d[] Matrices = new Mat3d[Bands];

    static SpectralSampling()
    {
        double width = (MaxWavelength - MinWavelength) / Wavelengths;
        var xyz = new Vec3d[Wavelengths];
        var top = Vec3d.Zero;
        for (int i = 0; i < Wavelengths; i++)
        {
            double a = MinWavelength + i * width;
            Centres[i] = a + 0.5 * width;
            // The bin's solar spectrum seen through the colour-matching functions, integrated at 1 nm.
            var sum = Vec3d.Zero;
            int steps = (int)Math.Round(width);
            for (int s = 0; s < steps; s++)
            {
                double lambda = a + (s + 0.5) * width / steps;
                sum += ColorMatching(lambda) * (Interpolate(SolarIrradiance, lambda) * width / steps);
            }
            xyz[i] = sum;
            top += sum;
        }
        var topRgb = Colorimetry.XyzToSrgb * top;
        for (int k = 0; k < Bands; k++)
        {
            var c0 = Normalise(Colorimetry.XyzToSrgb * xyz[3 * k], topRgb);
            var c1 = Normalise(Colorimetry.XyzToSrgb * xyz[3 * k + 1], topRgb);
            var c2 = Normalise(Colorimetry.XyzToSrgb * xyz[3 * k + 2], topRgb);
            Matrices[k] = new Mat3d(c0.X, c1.X, c2.X, c0.Y, c1.Y, c2.Y, c0.Z, c1.Z, c2.Z);
        }
    }

    private static Vec3d Normalise(Vec3d v, Vec3d top) => new(v.X / top.X, v.Y / top.Y, v.Z / top.Z);

    /// <summary>Centre of sample <paramref name="index"/>, nm.</summary>
    public static double Wavelength(int index) => Centres[index];

    /// <summary>The three wavelengths of band <paramref name="band"/>, nm.</summary>
    public static (double A, double B, double C) BandWavelengths(int band) => (Centres[3 * band], Centres[3 * band + 1], Centres[3 * band + 2]);

    /// <summary>
    /// The matrix taking band <paramref name="band"/>'s three values (radiance or transmittance per unit of the sun's
    /// spectral irradiance above the atmosphere, at its three wavelengths) to linear sRGB, with the sun above the
    /// atmosphere at (1, 1, 1) once all bands are summed.
    /// </summary>
    public static Mat3d BandToSrgb(int band) => Matrices[band];

    /// <summary>Rayleigh scattering of air at sea level, 1/m: λ⁻⁴ through 13.558e-6 at 550 nm (Bruneton 2017).</summary>
    public static double RayleighScattering(double wavelength) => 13.558e-6 * Math.Pow(550 / wavelength, 4);

    /// <summary>Ozone absorption at the peak of the profile, 1/m.</summary>
    public static double OzoneAbsorption(double wavelength) => Interpolate(OzoneCrossSection, wavelength) * OzonePeakDensity;

    /// <summary>
    /// CIE 1931 2° colour-matching functions (x̄, ȳ, z̄) at <paramref name="wavelength"/> nm: the multi-lobe Gaussian
    /// fit of Wyman, Sloan &amp; Shirley 2013, eq. 2.
    /// </summary>
    public static Vec3d ColorMatching(double wavelength)
    {
        static double G(double l, double mu, double below, double above)
        {
            double t = (l - mu) / (l < mu ? below : above);
            return Math.Exp(-0.5 * t * t);
        }
        double x = 1.056 * G(wavelength, 599.8, 37.9, 31.0) + 0.362 * G(wavelength, 442.0, 16.0, 26.7) - 0.065 * G(wavelength, 501.1, 20.4, 26.2);
        double y = 0.821 * G(wavelength, 568.8, 46.9, 40.5) + 0.286 * G(wavelength, 530.9, 16.3, 31.1);
        double z = 1.217 * G(wavelength, 437.0, 11.8, 36.0) + 0.681 * G(wavelength, 459.0, 26.0, 13.8);
        return new Vec3d(x, y, z);
    }

    private static double Interpolate(double[] table, double wavelength)
    {
        double x = Math.Clamp((wavelength - TableStart) / TableStep, 0, table.Length - 1);
        int i = Math.Min((int)x, table.Length - 2);
        double f = x - i;
        return table[i] * (1 - f) + table[i + 1] * f;
    }
}
