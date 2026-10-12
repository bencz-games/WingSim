using WingSim.Engine.Graphics.Lights;
using WingSim.Environment.Celestial;

namespace WingSim.Tests;

/// <summary>
/// The point-spread function of the lamp sprites (LightSpriteMath, Lights.fx): the CIE 146:2002 disability glare
/// equation against its published form and the Stiles–Holladay law, energy conservation of the drawn sprite, and
/// the measured size of what is seen against intensity and distance (the owner's "flare ball" complaint).
/// </summary>
public class LightGlareTests
{
    // 1600 × 900 at the default 66° vertical field of view (RenderContext.PixelAngle).
    private const double PixelAngle = 1.29e-3;

    /// <summary>Display-referred illuminance (display white = 1 per lux·sr) of a lamp at the eye under adapted EV100.</summary>
    private static double DisplayIlluminance(double candela, double distance, double ev100) =>
        candela / (distance * distance) * Math.Pow(2, Photometry.ExposureCompensation(ev100)) * Photometry.DisplayKey / Math.Pow(2, ev100);

    private static SpriteFootprint Footprint(double candela, double distance, double radius) =>
        LightSpriteMath.Footprint((float)distance, (float)radius, (float)(candela / (distance * distance)), (float)PixelAngle);

    /// <summary>Radius (px) within which the sprite is at or above display white.</summary>
    private static double SaturatedRadius(double candela, double distance, double radius, double ev100, LightGlare observer)
    {
        double e = DisplayIlluminance(candela, distance, ev100);
        var f = Footprint(candela, distance, radius);
        double r = 0;
        while (r < 2000 && LightSpriteMath.SpriteRadiance(r, e, f, PixelAngle, observer) >= 1)
            r += 0.05;
        return r;
    }

    [Fact]
    public void PsfIsTheCie146GlareEquation()
    {
        // L_veil/E = 10/θ³ + (5/θ² + 0.1 p/θ)(1 + (A/62.5)⁴), A = 40, p = 0.5, beyond the regularised core.
        foreach (double theta in new[] { 1.0, 3.0, 10.0, 30.0 })
        {
            double cie = 10 / Math.Pow(theta, 3) + (5 / (theta * theta) + 0.05 / theta) * (1 + Math.Pow(40 / 62.5, 4));
            Assert.Equal(cie, LightSpriteMath.GlarePsf(theta), cie * 0.03);
        }
        // Stiles–Holladay 10/θ² (1°–30°), which the CIE equation refines: within 30 % from 2° out.
        foreach (double theta in new[] { 2.0, 5.0, 10.0, 20.0 })
            Assert.InRange(LightSpriteMath.GlarePsf(theta) / (10 / (theta * theta)), 0.55, 1.3);
        // About a quarter of the light scattered beyond 0.1° (the eye's stray light; Vos 2003).
        Assert.InRange(LightSpriteMath.GlareShare, 0.26, 0.30);
    }

    [Theory]
    [InlineData(LightGlare.Camera)]
    [InlineData(LightGlare.Eye)]
    public void SpriteDeliversTheLampsIlluminance(LightGlare observer)
    {
        // Σ radiance · Ω_px over the sprite = illuminance at the eye (the halo fades out where it is invisible).
        foreach (var (candela, distance) in new[] { (40.0, 50.0), (1000.0, 56.0), (3000.0, 30.0) })
        {
            double e = DisplayIlluminance(candela, distance, -1.5);
            var f = Footprint(candela, distance, 0.03);
            double sum = 0;
            int reach = 700;
            for (int y = -reach; y <= reach; y++)
            {
                for (int x = -reach; x <= reach; x++)
                    sum += LightSpriteMath.SpriteRadiance(Math.Sqrt(x * x + y * y), e, f, PixelAngle, observer);
            }
            sum *= PixelAngle * PixelAngle;
            double cut = observer == LightGlare.Eye ? 0.12 : 0.02;
            Assert.InRange(sum / e, 1 - cut, 1.01);
        }
    }

    [Fact]
    public void ANavLightAtFiftyMetresIsASmallBrightPoint()
    {
        // Night adaptation at an airport (metered EV100 −1.5: display white ≈ 1.2 cd/m²). FAR 25.1391 minimum 40 cd.
        double camera = SaturatedRadius(40, 50, 0.03, -1.5, LightGlare.Camera);
        double eye = SaturatedRadius(40, 50, 0.03, -1.5, LightGlare.Eye);
        Assert.InRange(camera, 1, 3.5);    // a few pixels: a point, not a ball
        Assert.InRange(eye, camera, 10);   // the eye's dazzle is wider, still under 1°
        // What is seen grows with intensity and shrinks with distance.
        Assert.True(SaturatedRadius(400, 50, 0.03, -1.5, LightGlare.Camera) > camera);
        Assert.True(SaturatedRadius(40, 200, 0.03, -1.5, LightGlare.Camera) < camera);
        // A landing light in the face (400 kcd at 300 m) veils degrees around it, for the eye far more.
        double landingEye = SaturatedRadius(400_000, 300, 0.11, -1.5, LightGlare.Eye);
        Assert.True(landingEye * PixelAngle * 180 / Math.PI > 2);
        Assert.True(SaturatedRadius(400_000, 300, 0.11, -1.5, LightGlare.Camera) < landingEye);
    }
}
