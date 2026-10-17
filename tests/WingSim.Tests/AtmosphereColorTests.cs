using WingSim.Core.Mathematics;
using WingSim.Environment.Celestial;

namespace WingSim.Tests;

/// <summary>
/// The clear-sky model against published references: CIE standard clear sky (CIE S 011/E:2003 type 12,
/// "clear, low illuminance turbidity") for the luminance distribution, the IES/Krochmann–Seidl clear-sky
/// illuminance formulas for its scale, measured skylight chromaticities, Koschmieder for the visibility and
/// the aerial perspective, and the aerosol phase function.
/// </summary>
public class AtmosphereColorTests
{
    private const double Deg = Math.PI / 180;
    private static readonly AtmosphericScattering Clear = new();

    private static Vec3d Sun(double elevationDeg) => new(Math.Cos(elevationDeg * Deg), 0, Math.Sin(elevationDeg * Deg));

    /// <summary>CIE standard general sky, relative luminance L(Z, χ)/L_zenith for type 12 (a, b, c, d, e) = (−1, −0.32, 10, −3, 0.45).</summary>
    private static double CieClear(double zenith, double scattering, double sunZenith)
    {
        const double A = -1, B = -0.32, C = 10, D = -3, E = 0.45;
        double Phi(double z) => 1 + A * Math.Exp(B / Math.Max(Math.Cos(z), 1e-6));
        double F(double x) => 1 + C * (Math.Exp(D * x) - Math.Exp(D * Math.PI / 2)) + E * Math.Cos(x) * Math.Cos(x);
        return F(scattering) * Phi(zenith) / (F(sunZenith) * Phi(0));
    }

    /// <summary>Diffuse horizontal illuminance of the CIE clear sky per unit zenith luminance, E_d / L_z (sr).</summary>
    private static double CieClearIrradianceFactor(double sunZenith)
    {
        const int N = 200;
        double sum = 0;
        for (int i = 0; i < N; i++)
        {
            double z = (i + 0.5) / N * Math.PI / 2;
            for (int j = 0; j < 2 * N; j++)
            {
                double az = (j + 0.5) / (2 * N) * 2 * Math.PI;
                double chi = Math.Acos(Math.Clamp(Math.Cos(z) * Math.Cos(sunZenith) + Math.Sin(z) * Math.Sin(sunZenith) * Math.Cos(az), -1, 1));
                sum += CieClear(z, chi, sunZenith) * Math.Cos(z) * Math.Sin(z);
            }
        }
        return sum * (Math.PI / 2 / N) * (2 * Math.PI / (2 * N));
    }

    [Theory]
    [InlineData(60)]
    [InlineData(30)]
    public void ZenithLuminanceMatchesTheCieClearSkyScaledByMeasuredDiffuseLight(double elevation)
    {
        // Reference zenith luminance = E_d (IES Lighting Handbook clear sky, Krochmann & Seidl 1974:
        // E_d = 0.8 + 15.5 sin^0.5 γ klux) / (E_d / L_z of the CIE type-12 distribution): 4.8 kcd/m² at 60°,
        // 1.8 kcd/m² at 30°. Measured clear zeniths span roughly ±30 % around such values with turbidity.
        double ed = (0.8 + 15.5 * Math.Sqrt(Math.Sin(elevation * Deg))) * 1000;
        double reference = ed / CieClearIrradianceFactor((90 - elevation) * Deg);
        double zenith = Clear.SkyRadiance(0, Vec3d.UnitZ, Sun(elevation)).Luminance;
        Assert.InRange(zenith / reference, 0.75, 1.25);
    }

    [Fact]
    public void DirectAndDiffuseIlluminanceMatchTheIesClearSky()
    {
        // IES clear sky at 60°: direct normal 127.5 klux · exp(−0.21 m), m = 1/sin γ → 86.7 klux horizontal;
        // diffuse 15.2 klux. Diffuse fraction of global light on a clear day: 0.1–0.2.
        var (direct, diffuse) = Clear.HorizontalIlluminance(0, 60 * Deg);
        double iesDirect = 127_500 * Math.Exp(-0.21 / Math.Sin(60 * Deg)) * Math.Sin(60 * Deg);
        Assert.InRange(direct / iesDirect, 0.85, 1.2);
        Assert.InRange(diffuse / 15_200, 0.7, 1.3);
        Assert.InRange(diffuse / (direct + diffuse), 0.1, 0.2);
    }

    [Fact]
    public void ClearSkyIsBlueNotGrey()
    {
        // Measured clear-sky zenith chromaticity with a high sun lies at x ≈ 0.24–0.29, y ≈ 0.25–0.30 (CCT
        // 9 000–25 000 K; Hernández-Andrés, Romero & Lee 2001, JOSA A 18(2); Preetham et al. 1999), well away
        // from the D65 white (0.313, 0.329).
        foreach (double elevation in new[] { 60.0, 30.0 })
        {
            var z = Clear.SkyRadiance(0, Vec3d.UnitZ, Sun(elevation));
            var (x, y) = Colorimetry.Chromaticity(z);
            Assert.InRange(x, 0.23, 0.29);
            Assert.InRange(y, 0.24, 0.30);
            // Saturation: the zenith displayed at its own luminance has a clear blue chroma.
            var lab = CieLab.FromLinearSrgb(z * (0.15 / z.Luminance));
            Assert.True(lab.Chroma > 15, $"zenith chroma {lab.Chroma:0.0}");
            Assert.InRange(lab.Hue, 250, 290);
        }
        // The horizon is brighter and whiter than the zenith.
        var zen = Clear.SkyRadiance(0, Vec3d.UnitZ, Sun(60));
        var hor = Clear.SkyRadiance(0, new Vec3d(0, 1, 0.03).Normalized(), Sun(60));
        Assert.InRange(hor.Luminance / zen.Luminance, 1.1, 3.5);
        Assert.True(Colorimetry.Chromaticity(hor).X > Colorimetry.Chromaticity(zen).X);
    }

    [Fact]
    public void SunsetLightIsWarm()
    {
        // Direct sun at 2°: air mass ~26, the beam turns orange (x > 0.45); the sky towards the sun at the
        // horizon is warmer than the sky opposite.
        var (x, _) = Colorimetry.Chromaticity(Clear.SunTransmittance(0, Sun(2)));
        Assert.True(x > 0.45, $"sunset beam x = {x:0.000}");
        var towards = Clear.SkyRadiance(0, new Vec3d(1, 0, 0.02).Normalized(), Sun(2));
        var away = Clear.SkyRadiance(0, new Vec3d(-1, 0, 0.02).Normalized(), Sun(2));
        Assert.True(Colorimetry.Chromaticity(towards).X > Colorimetry.Chromaticity(away).X + 0.03);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(20)]
    [InlineData(8)]
    [InlineData(4)]
    [InlineData(2.2)]
    public void DaylightStaysOnTheDaylightLocusDownToTheHorizon(double elevation)
    {
        // Measured global daylight (sun + sky on a horizontal plane) lies on the CIE daylight locus
        // y = −3x² + 2.87x − 0.275 within about ±0.01 at every solar elevation (Hernández-Andrés, Romero, Nieves &
        // Lee 2001, JOSA A 18(6) 1325; Judd, MacAdam & Wyszecki 1964). Three wavelengths taken for the sRGB primaries put
        // the low sun's light 0.02 below it, magenta: the sky is computed spectrally (SpectralSampling).
        var sun = Sun(elevation);
        var global = Clear.SunTransmittance(0, sun) * (Clear.SunIlluminance * Math.Sin(elevation * Deg)) + Clear.SkyIrradiance(0, sun);
        var (x, y) = Colorimetry.Chromaticity(global);
        Assert.InRange(x, 0.25, 0.38);
        Assert.InRange(y - (-3 * x * x + 2.87 * x - 0.275), -0.008, 0.008);
    }

    [Fact]
    public void SpectralSamplingReproducesTheReferenceCoefficientsAndAWhiteSun()
    {
        // Ozone (Serdyuchenko et al. 2014 cross-sections × 300 DU) and Rayleigh (λ⁻⁴) at the three wavelengths the former
        // model used (Bruneton 2017's 680, 550, 440 nm values).
        Assert.Equal(1, SpectralSampling.OzoneAbsorption(680) / AtmosphericScattering.OzoneAbsorption.R, 2);
        Assert.Equal(1, SpectralSampling.OzoneAbsorption(550) / AtmosphericScattering.OzoneAbsorption.G, 2);
        Assert.Equal(1, SpectralSampling.OzoneAbsorption(440) / AtmosphericScattering.OzoneAbsorption.B, 2);
        Assert.Equal(1, SpectralSampling.RayleighScattering(680) / AtmosphericScattering.RayleighScattering.R, 2);
        Assert.Equal(1, SpectralSampling.RayleighScattering(440) / AtmosphericScattering.RayleighScattering.B, 2);
        // The colour-matching fit: ∫ȳ dλ = 106.86 over 380–780 nm in the CIE 1931 tables.
        double integral = 0;
        for (double l = 380.5; l < 780; l++)
            integral += SpectralSampling.ColorMatching(l).Y;
        Assert.InRange(integral, 105, 109);
        // The sun above the atmosphere (every band's three values 1) is white, (1, 1, 1).
        var white = Vec3d.Zero;
        for (int k = 0; k < SpectralSampling.Bands; k++)
            white += SpectralSampling.BandToSrgb(k) * new Vec3d(1, 1, 1);
        Assert.Equal(1, white.X, 9);
        Assert.Equal(1, white.Y, 9);
        Assert.Equal(1, white.Z, 9);
    }

    [Theory]
    [InlineData(10_000)]
    [InlineData(20_000)]
    [InlineData(50_000)]
    [InlineData(100_000)]
    public void VisibilityFollowsKoschmieder(double visibility)
    {
        var atmosphere = new AtmosphericScattering(AtmosphericScattering.MieScatteringForVisibility(visibility));
        Assert.Equal(1, atmosphere.Visibility(0) / visibility, 6);
        // A black object at the visibility distance keeps 2 % contrast against the horizon sky (green channel).
        var t = atmosphere.AerialTransmittance(0, 0, visibility);
        Assert.Equal(0.02, t.G, 3);
    }

    [Fact]
    public void AerialPerspectiveTurnsDistanceBlueBeforeItFades()
    {
        // Rayleigh extinction is ~5.7× stronger in blue than red: the transmitted image of distant terrain
        // loses blue first, so the in-scattered share (1 − T) is bluest at moderate distances.
        var t = Clear.AerialTransmittance(600, 0, 10_000);
        Assert.True(t.B < t.G && t.G < t.R);
        double blueShare = (1 - t.B) / (1 - t.R);
        Assert.InRange(blueShare, 1.15, 2.0);
        // Default clear day: half the contrast is gone at ~15 km from the field elevation.
        double d = 0;
        while (Clear.AerialTransmittance(600, 0, d).G > 0.5)
            d += 100;
        Assert.InRange(d, 10_000, 25_000);
    }

    [Fact]
    public void AerosolPhaseFunctionIsForwardPeakedAndNormalised()
    {
        Assert.InRange(AtmosphericScattering.MieAsymmetry, 0.76, 0.8);
        const int N = 20_000;
        double integral = 0;
        for (int i = 0; i < N; i++)
        {
            double mu = -1 + 2 * (i + 0.5) / N;
            integral += AtmosphericScattering.MiePhase(mu) * 2 * Math.PI * (2.0 / N);
        }
        Assert.Equal(1, integral, 2);
        Assert.True(AtmosphericScattering.MiePhase(1) / AtmosphericScattering.MiePhase(-1) > 100);
    }
}
