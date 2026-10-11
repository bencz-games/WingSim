using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Post;
using WingSim.Environment.Celestial;

namespace WingSim.Tests;

/// <summary>
/// Colorimetric validation of the display pipeline (CPU reference <see cref="DisplayTransform"/>, which the
/// <c>--scene colorchecker</c> capture checks against the GPU to ~1 code): the X-Rite ColorChecker
/// Classic under the model's sun and sky at 60°, exposed by an incident meter, compared with its published
/// sRGB values in CIEDE2000; tone-scale anchors (middle grey, diffuse white, Sunny 16); hue preservation
/// and saturation monotonicity; the white-balance policy.
/// </summary>
public class ColorPipelineTests
{
    private const double Deg = Math.PI / 180;

    // ---- Colour difference --------------------------------------------------------------------------

    [Theory]
    // Sharma, Wu & Dalal 2005, Table 1 (pairs 1–4, 7, 21, 25, 34).
    [InlineData(50.0, 2.6772, -79.7751, 50.0, 0.0, -82.7485, 2.0425)]
    [InlineData(50.0, 3.1571, -77.2803, 50.0, 0.0, -82.7485, 2.8615)]
    [InlineData(50.0, 2.8361, -74.0200, 50.0, 0.0, -82.7485, 3.4412)]
    [InlineData(50.0, -1.3802, -84.2814, 50.0, 0.0, -82.7485, 1.0000)]
    [InlineData(50.0, 0.0, 0.0, 50.0, -1.0, 2.0, 2.3669)]
    [InlineData(50.0, 2.5, 0.0, 73.0, 25.0, -18.0, 27.1492)]
    [InlineData(60.2574, -34.0099, 36.2677, 60.4626, -34.1751, 39.4387, 1.2644)]
    [InlineData(2.0776, 0.0795, -1.1350, 0.9033, -0.0636, -0.5514, 0.9082)]
    public void DeltaE2000MatchesSharmaTestData(double l1, double a1, double b1, double l2, double a2, double b2, double expected)
    {
        Assert.Equal(expected, CieLab.DeltaE2000(new Lab(l1, a1, b1), new Lab(l2, a2, b2)), 4);
        Assert.Equal(expected, CieLab.DeltaE2000(new Lab(l2, a2, b2), new Lab(l1, a1, b1)), 4);
    }

    [Fact]
    public void LabOfTheSrgbWhiteIsNeutral()
    {
        var white = CieLab.FromLinearSrgb(new Rgb(1, 1, 1));
        Assert.Equal(100, white.L, 6);
        Assert.Equal(0, white.Chroma, 6);
        // ColorChecker neutral 5 (122,122,121): L* ≈ 51 (BabelColor D65).
        Assert.InRange(ColorChecker.Classic[21].Lab.L, 50, 52);
    }

    // ---- The chart under the model's daylight ---------------------------------------------------------

    /// <summary>
    /// Scene-referred value of every patch: lit by the sun at 60° and the clear sky (the model's
    /// illuminant colour), at the incident exposure (white diffuser = 1), white-balanced by
    /// <paramref name="mode"/>. RGB rendering (patch × illuminant), as the renderer does.
    /// </summary>
    private static Rgb[] ChartUnderDaylight(WhiteBalanceMode mode)
    {
        var atmosphere = new AtmosphericScattering();
        var sun = new Vec3d(Math.Cos(60 * Deg), 0, Math.Sin(60 * Deg));
        var global = atmosphere.SunTransmittance(0, sun) * (atmosphere.SunIlluminance * Math.Sin(60 * Deg)) + atmosphere.SkyIrradiance(0, sun);
        var illuminant = global * (1 / global.Luminance);
        var daylight = Graphics.SkyLightingChromaticity(atmosphere);
        var wb = mode == WhiteBalanceMode.Illuminant
            ? Colorimetry.WhiteBalance(Colorimetry.Chromaticity(global), 1)
            : Colorimetry.WhiteBalance(daylight, 1);
        return ColorChecker.Classic.Select(p =>
        {
            var lit = p.Linear * illuminant;
            var v = wb * new Vec3d(lit.R, lit.G, lit.B);
            return new Rgb(v.X, v.Y, v.Z);
        }).ToArray();
    }

    private sealed record ChartScore(double MeanDeltaE, double MaxDeltaE, double MeanChromaRatio, double MinChromaRatio, double MeanHueShift, double MaxHueShift);

    private static ChartScore Score(Rgb[] sceneValues, Func<Rgb, Rgb> transform)
    {
        double sum = 0, max = 0, chroma = 0, minChroma = double.MaxValue, hue = 0, maxHue = 0;
        int chromatic = 0;
        for (int i = 0; i < sceneValues.Length; i++)
        {
            var (r, g, b) = CieLab.ToSrgb8(transform(sceneValues[i]));
            var lab = CieLab.FromLinearSrgb(CieLab.FromSrgb8(r, g, b));
            var reference = ColorChecker.Classic[i].Lab;
            double de = CieLab.DeltaE2000(reference, lab);
            sum += de;
            max = Math.Max(max, de);
            if (reference.Chroma > 15)
            {
                double ratio = lab.Chroma / reference.Chroma;
                double dh = Math.Abs(CieLab.HueDifference(reference, lab));
                chroma += ratio;
                minChroma = Math.Min(minChroma, ratio);
                hue += dh;
                maxHue = Math.Max(maxHue, dh);
                chromatic++;
            }
        }
        return new ChartScore(sum / sceneValues.Length, max, chroma / chromatic, minChroma, hue / chromatic, maxHue);
    }

    [Fact]
    public void MeasurementViewReproducesTheColorChecker()
    {
        // Linear display, white balance on the illuminant (grey card), incident exposure: the published values
        // come back up to the RGB-rendering and 8-bit errors. GPU capture: mean ΔE00 2.9 (adds the paint's
        // specular sheen, bloom and TAA); acceptance < 4.
        var score = Score(ChartUnderDaylight(WhiteBalanceMode.Illuminant), c => DisplayTransform.Apply(c, Tonemapper.Measurement, PhotographicLook.Natural));
        Assert.True(score.MeanDeltaE < 1.0, $"mean ΔE00 {score.MeanDeltaE:0.00}");
        Assert.True(score.MaxDeltaE < 2.5, $"max ΔE00 {score.MaxDeltaE:0.00}");
    }

    [Fact]
    public void DefaultLookIsAccurateVividAndHuePreserving()
    {
        // The default (photographic, natural look, daylight balance): close to the chart (mean ΔE00 < 4) while
        // adding colourfulness, never removing it, and keeping hues.
        var score = Score(ChartUnderDaylight(WhiteBalanceMode.Daylight), c => DisplayTransform.Apply(c, Tonemapper.Photographic, PhotographicLook.Natural));
        Assert.True(score.MeanDeltaE < 4, $"mean ΔE00 {score.MeanDeltaE:0.00}");
        Assert.True(score.MaxDeltaE < 7, $"max ΔE00 {score.MaxDeltaE:0.00}");
        Assert.InRange(score.MeanChromaRatio, 1.05, 1.3);
        Assert.True(score.MinChromaRatio >= 0.9, $"a patch lost chroma: {score.MinChromaRatio:0.00}");
        Assert.True(score.MeanHueShift < 2.5, $"mean |Δh| {score.MeanHueShift:0.0}°");
        Assert.True(score.MaxHueShift < 6, $"max |Δh| {score.MaxHueShift:0.0}°");
    }

    [Fact]
    public void AgxBaseDesaturatesTheChart()
    {
        // Why AgX base is no longer the default: at the same exposure the chart loses ~20 % of its chroma and
        // diffuse white lands at sRGB ~200 (grey).
        var score = Score(ChartUnderDaylight(WhiteBalanceMode.Daylight), c => DisplayTransform.Apply(c, Tonemapper.AgX, PhotographicLook.Natural));
        Assert.True(score.MeanChromaRatio < 0.9, $"AgX chroma ratio {score.MeanChromaRatio:0.00}");
        var (white, _, _) = CieLab.ToSrgb8(DisplayTransform.Agx(new Rgb(0.9, 0.9, 0.9)));
        Assert.InRange(white, 190, 210);
    }

    // ---- Tone scale anchors ----------------------------------------------------------------------------

    private static int Grey8(double sceneValue, PhotographicLook look) =>
        CieLab.ToSrgb8(DisplayTransform.Photographic(new Rgb(sceneValue, sceneValue, sceneValue), look)).G;

    [Fact]
    public void MiddleGreyAndDiffuseWhiteLandWhereAPhotographPutsThem()
    {
        var look = PhotographicLook.Natural;
        Assert.InRange(Grey8(0.18, look), 115, 121);   // middle grey → sRGB ~118 (L* 50)
        Assert.InRange(Grey8(0.90, look), 230, 242);   // ColorChecker white → bright, not grey
        Assert.InRange(Grey8(0.65, look), 205, 225);   // runway paint
        Assert.InRange(Grey8(0.05, look), 55, 70);     // fresh asphalt: dark but not crushed
        Assert.Equal(255, Grey8(1e4, look));           // the solar disc
        // System gamma (log-log slope at middle grey) for a dim-surround display: 1.1–1.2.
        double y0 = DisplayTransform.Photographic(new Rgb(0.18 / 1.01, 0.18 / 1.01, 0.18 / 1.01), look).G;
        double y1 = DisplayTransform.Photographic(new Rgb(0.18 * 1.01, 0.18 * 1.01, 0.18 * 1.01), look).G;
        Assert.InRange(Math.Log(y1 / y0) / Math.Log(1.01 * 1.01), 1.1, 1.2);
    }

    [Fact]
    public void SunnySixteenPutsASunlitGreyCardOnMiddleGrey()
    {
        // Sunny 16: f/16, 1/125 s at ISO 100 (EV100 14.97) for a subject in full sun. The model's sun at 60° plus
        // sky; an 18 % card must land within half a stop of middle grey, and the incident meter must read
        // EV100 within half a stop of 15.
        var atmosphere = new AtmosphericScattering();
        var (direct, diffuse) = atmosphere.HorizontalIlluminance(0, 60 * Deg);
        double e = direct + diffuse;
        double card = 0.18 * e / Math.PI * Photometry.DisplayExposure(Math.Log2(16 * 16 * 125.0));
        Assert.InRange(Math.Log2(card / 0.18), -0.5, 0.5);
        Assert.InRange(Photometry.Ev100FromIlluminance(e), 14.5, 15.5);
        // The incident reading maps the card to exactly 0.18 (and any albedo to itself).
        Assert.Equal(0.18, 0.18 * e / Math.PI * Photometry.DisplayExposure(Photometry.Ev100FromIlluminance(e)), 9);
        // A reflected reading of a uniform field puts it at πK/C = 0.157 (≈ 12–18 % standard placement).
        double field = 5000;
        Assert.Equal(Math.PI * 12.5 / 250, field * Photometry.DisplayExposure(Photometry.Ev100FromAverageLuminance(field)), 9);
    }

    // ---- Hue preservation, saturation monotonicity, path to white -----------------------------------------

    public static TheoryData<double, double, double> SaturatedColours => new()
    {
        { 1.0, 0.35, 0.08 },   // sunset orange
        { 0.12, 0.25, 0.65 },  // clear-sky blue
        { 0.085, 0.135, 0.045 }, // grass
        { 0.6, 0.05, 0.05 },   // red
        { 0.05, 0.4, 0.1 },    // green
    };

    [Theory]
    [MemberData(nameof(SaturatedColours))]
    public void ExposureRampKeepsHueAndLightnessMonotonic(double r, double g, double b)
    {
        var look = PhotographicLook.Natural;
        var baseLab = CieLab.FromLinearSrgb(DisplayTransform.Photographic(new Rgb(r, g, b), look));
        double previousL = -1;
        for (double ev = -5; ev <= 8; ev += 0.25)
        {
            double k = Math.Pow(2, ev);
            var lab = CieLab.FromLinearSrgb(DisplayTransform.Photographic(new Rgb(r * k, g * k, b * k), look));
            Assert.True(lab.L >= previousL - 1e-9, $"lightness not monotonic at {ev} EV");
            previousL = lab.L;
            // Hue is kept while the colour is still a colour (< 12°: in the shoulder the mix towards white in
            // linear light follows a constant dominant wavelength, which CIELAB bends by a few degrees for reds;
            // PBR Neutral drifts 15° there); below L* 15 the linear toe of CIELAB itself bends scaled colours.
            if (lab.Chroma > 20 && baseLab.Chroma > 20 && lab.L > 15)
                Assert.True(Math.Abs(CieLab.HueDifference(baseLab, lab)) < 12, $"hue drift {CieLab.HueDifference(baseLab, lab):0.0}° at {ev} EV");
        }
        // Far above white the colour goes to white (no saturated sun or glint).
        var top = DisplayTransform.Photographic(new Rgb(r * 1e4, g * 1e4, b * 1e4), look);
        Assert.True(top.Max - Math.Min(top.R, Math.Min(top.G, top.B)) < 0.02, "no path to white");
    }

    [Fact]
    public void MoreSceneChromaGivesMoreDisplayChroma()
    {
        // Mix a fixed-luminance grey with a saturated hue: output chroma must grow monotonically with input chroma.
        foreach (var hue in new[] { new Rgb(0.6, 0.05, 0.05), new Rgb(0.05, 0.3, 0.05), new Rgb(0.05, 0.08, 0.6), new Rgb(0.5, 0.4, 0.02) })
        {
            var grey = new Rgb(hue.Luminance, hue.Luminance, hue.Luminance);
            double previous = -1;
            for (double t = 0; t <= 1.0001; t += 0.05)
            {
                var c = grey * (1 - t) + hue * t;
                double chroma = CieLab.FromLinearSrgb(DisplayTransform.Photographic(c, PhotographicLook.Natural)).Chroma;
                Assert.True(chroma >= previous - 1e-6, $"chroma not monotonic at t = {t:0.00}");
                previous = chroma;
            }
        }
    }

    // ---- White balance ----------------------------------------------------------------------------------

    [Fact]
    public void DaylightBalanceIsNeutralAtNoonAndWarmAtSunset()
    {
        var atmosphere = new AtmosphericScattering();
        var daylight = Graphics.SkyLightingChromaticity(atmosphere);
        var wb = Colorimetry.WhiteBalance(daylight, 1);

        Rgb WhiteCard(double elevationDeg)
        {
            var sun = new Vec3d(Math.Cos(elevationDeg * Deg), 0, Math.Sin(elevationDeg * Deg));
            var global = atmosphere.SunTransmittance(0, sun) * (atmosphere.SunIlluminance * Math.Sin(elevationDeg * Deg)) + atmosphere.SkyIrradiance(0, sun);
            var v = wb * new Vec3d(global.R, global.G, global.B);
            return new Rgb(v.X, v.Y, v.Z);
        }

        // Noon: a white card is neutral (camera on "daylight").
        var noon = CieLab.FromLinearSrgb(WhiteCard(60) * (1 / WhiteCard(60).Luminance));
        Assert.True(noon.Chroma < 1, $"noon white card chroma {noon.Chroma:0.00}");
        // Low sun, direct light only: warm (b* > 0, hue in the orange-yellow), not neutralised.
        var sunLow = atmosphere.SunTransmittance(0, new Vec3d(Math.Cos(3 * Deg), 0, Math.Sin(3 * Deg)));
        var v = wb * new Vec3d(sunLow.R, sunLow.G, sunLow.B);
        var sunset = CieLab.FromLinearSrgb(new Rgb(v.X, v.Y, v.Z) * (1 / new Rgb(v.X, v.Y, v.Z).Luminance));
        Assert.True(sunset.B > 15, $"sunset light b* {sunset.B:0.0}");
        Assert.InRange(sunset.Hue, 40, 90);
        // Daylight white is near D65 but warmer (the model's sun is D65 outside the atmosphere).
        Assert.InRange(daylight.X, 0.312, 0.325);
        Assert.InRange(daylight.Y, 0.325, 0.340);
    }

    /// <summary>Indirection to the engine's daylight chromaticity (keeps the tests' using list short).</summary>
    private static class Graphics
    {
        public static (double X, double Y) SkyLightingChromaticity(AtmosphericScattering atmosphere) =>
            WingSim.Engine.Graphics.SkyLighting.DaylightChromaticity(atmosphere);
    }
}
