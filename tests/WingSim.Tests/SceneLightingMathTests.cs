using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Lighting;
using WingSim.Environment.Celestial;

namespace WingSim.Tests;

/// <summary>
/// CPU side of the scene lighting (workstream R2): spherical-harmonic irradiance against closed-form
/// integrals, the split-sum DFG table against published values, cascade split / sphere-fit / texel
/// snapping geometry, and the octahedral environment mapping. Pure math: no GPU.
/// </summary>
public class SceneLightingMathTests
{
    private sealed class Constant(Rgb value) : IRadianceField
    {
        public Rgb Radiance(Vec3d direction) => value;
    }

    /// <summary>Uniform radiance L above the horizon, black below (an overcast sky over a black ground).</summary>
    private sealed class UpperHemisphere(double value) : IRadianceField
    {
        public Rgb Radiance(Vec3d direction) => direction.Y > 0 ? new Rgb(value, value, value) : default;
    }

    private sealed class Lobe : IRadianceField
    {
        public Rgb Radiance(Vec3d direction) => new(Math.Max(direction.Y, 0), 0, 0);
    }

    [Fact]
    public void UniformRadianceGivesPiTimesRadianceEverywhere()
    {
        var sh = new ShL2();
        sh.Project(new Constant(new Rgb(2, 3, 5)), 32);
        sh.ConvolveWithClampedCosine();
        foreach (var n in new[] { Vec3d.UnitY, -Vec3d.UnitY, Vec3d.UnitX, new Vec3d(0.3, -0.5, 0.8).Normalized() })
        {
            var e = sh.Evaluate(n);
            Assert.InRange(e.R / (2 * Math.PI), 0.998, 1.002);
            Assert.InRange(e.G / (3 * Math.PI), 0.998, 1.002);
            Assert.InRange(e.B / (5 * Math.PI), 0.998, 1.002);
        }
    }

    [Theory]
    // Irradiance from a uniform upper hemisphere of radiance 1 on a plane tilted by θ from the zenith:
    // E = π (1 + cos θ) / 2 exactly. L2 SH reproduces it within a few per cent of π (Ramamoorthi & Hanrahan 2001).
    [InlineData(0)]
    [InlineData(45)]
    [InlineData(90)]
    [InlineData(135)]
    [InlineData(180)]
    public void HemisphericSkyIrradianceMatchesTheClosedForm(double tiltDeg)
    {
        var sh = new ShL2();
        sh.Project(new UpperHemisphere(1), 48);
        sh.ConvolveWithClampedCosine();
        double t = tiltDeg * Math.PI / 180;
        var n = new Vec3d(Math.Sin(t), Math.Cos(t), 0);
        double expected = Math.PI * (1 + Math.Cos(t)) / 2;
        Assert.InRange(sh.Evaluate(n).R, expected - 0.1, expected + 0.1);
    }

    [Fact]
    public void CosineLobeIsRepresentedExactlyUpToBandTwo()
    {
        // L = max(cos θ, 0) projects mostly onto bands 0–2; its irradiance at the zenith is 2π/3.
        var sh = new ShL2();
        sh.Project(new Lobe(), 64);
        sh.ConvolveWithClampedCosine();
        Assert.Equal(2 * Math.PI / 3, sh.Evaluate(Vec3d.UnitY).R, 1);
        // A field symmetric about y keeps only its zonal terms (y: index 1; 3y² − 1 spans indices 6 and 8):
        // the x/z-odd coefficients vanish.
        foreach (int i in new[] { 2, 3, 4, 5, 7 })
            Assert.Equal(0, sh[i].R, 6);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.7)]
    [InlineData(0.3)]
    [InlineData(0.1)]
    public void SmoothSurfacesReflectLikeAMirrorWithSchlickFresnel(double nv)
    {
        // r → 0: the lobe is a delta, G → 1, so A = 1 − (1 − n·v)⁵ and B = (1 − n·v)⁵.
        var (a, b) = EnvironmentBrdf.Integrate(nv, 0.02, 1024);
        double fc = Math.Pow(1 - nv, 5);
        Assert.Equal(1 - fc, a, 2);
        Assert.Equal(fc, b, 2);
    }

    [Fact]
    public void RoughNormalIncidenceMatchesAnIndependentQuadrature()
    {
        // r = 1 (α = 1): D = 1/π, so θ_h has density 2 sin θ cos θ; at n·v = 1, v·h = n·h and
        // f·cos/pdf = G = 2 n·l / (n·l + 1) with n·l = cos 2θ_h (zero beyond 45°).
        double a = 0, b = 0;
        const int steps = 200_000;
        double dt = Math.PI / 4 / steps;
        for (int i = 0; i < steps; i++)
        {
            double t = (i + 0.5) * dt;
            double nl = Math.Cos(2 * t);
            double g = 2 * nl / (nl + 1);
            double fc = Math.Pow(1 - Math.Cos(t), 5);
            double w = 2 * Math.Sin(t) * Math.Cos(t) * dt;
            a += (1 - fc) * g * w;
            b += fc * g * w;
        }
        var (sa, sb) = EnvironmentBrdf.Integrate(1, 1, 8192);
        Assert.Equal(a, sa, 2);
        Assert.Equal(b, sb, 3);
    }

    [Fact]
    public void DirectionalAlbedoNeverExceedsOneAndDropsWithRoughness()
    {
        double previous = 2;
        foreach (double r in new[] { 0.05, 0.25, 0.5, 0.75, 1.0 })
        {
            var (a, b) = EnvironmentBrdf.Integrate(0.7, r, 2048);
            double ess = a + b; // F0 = 1: single-scattering energy
            Assert.InRange(ess, 0.3, 1.0001);
            Assert.True(ess <= previous + 1e-3, $"E_ss rose at roughness {r}");
            previous = ess;
        }
    }

    [Fact]
    public void RadicalInverseIsTheVanDerCorputSequence()
    {
        Assert.Equal(0.0, EnvironmentBrdf.RadicalInverse(0));
        Assert.Equal(0.5, EnvironmentBrdf.RadicalInverse(1));
        Assert.Equal(0.25, EnvironmentBrdf.RadicalInverse(2));
        Assert.Equal(0.75, EnvironmentBrdf.RadicalInverse(3));
        Assert.Equal(0.125, EnvironmentBrdf.RadicalInverse(4));
    }

    [Fact]
    public void PracticalSplitsBlendLogarithmicAndUniform()
    {
        Span<double> s = stackalloc double[5];
        ShadowMath.PracticalSplits(1, 1000, 4, 1, s);
        Assert.Equal(new[] { 1, 1000 / Math.Pow(1000, 0.75), Math.Sqrt(1000), Math.Pow(1000, 0.75), 1000 }, s.ToArray(), new Tolerance(1e-9));
        ShadowMath.PracticalSplits(1, 1000, 4, 0, s);
        Assert.Equal(new[] { 1, 250.75, 500.5, 750.25, 1000 }, s.ToArray(), new Tolerance(1e-9));
        ShadowMath.PracticalSplits(0.1, 1500, 3, 0.8, s);
        for (int i = 0; i < 3; i++)
            Assert.True(s[i + 1] > s[i]);
        Assert.Equal(0.1, s[0]);
        Assert.Equal(1500, s[3]);
    }

    [Fact]
    public void SliceSphereEnclosesTheFrustumCorners()
    {
        double tanX = 0.92, tanY = 0.52;
        foreach (var (near, far) in new[] { (0.1, 5.0), (5.0, 60.0), (60.0, 1500.0), (100.0, 110.0) })
        {
            var (c, r) = ShadowMath.FrustumSliceSphere(tanX, tanY, near, far);
            foreach (double z in new[] { near, far })
            {
                double cornerDistance = Math.Sqrt(z * tanX * z * tanX + z * tanY * z * tanY + (z - c) * (z - c));
                Assert.True(cornerDistance <= r * (1 + 1e-9), $"corner at {z} outside the sphere of [{near}, {far}]");
            }
            // Tight: a far corner lies on the sphere.
            double far2 = Math.Sqrt(far * far * (tanX * tanX + tanY * tanY) + (far - c) * (far - c));
            Assert.Equal(r, far2, 6);
        }
    }

    [Fact]
    public void TexelSnappingIsStableUnderCameraMotion()
    {
        var sun = new Vec3d(0.3, 0.8, -0.52).Normalized();
        var (right, up) = ShadowMath.LightBasis(sun);
        Assert.Equal(0, Vec3d.Dot(right, sun), 12);
        Assert.Equal(0, Vec3d.Dot(up, sun), 12);
        Assert.Equal(0, Vec3d.Dot(right, up), 12);
        Assert.Equal(1, right.Length, 12);

        const double texel = 0.37;
        var a = new Vec3d(1234.567, 600.2, -987.654);
        var snapped = ShadowMath.SnapToTexel(a, right, up, texel);
        // Lands on the texel grid, moves less than a texel, keeps the depth along the light.
        Assert.Equal(0, Remainder(Vec3d.Dot(snapped, right), texel), 6);
        Assert.Equal(0, Remainder(Vec3d.Dot(snapped, up), texel), 6);
        Assert.True((snapped - a).Length <= texel * Math.Sqrt(0.5) + 1e-9);
        Assert.Equal(Vec3d.Dot(a, sun), Vec3d.Dot(snapped, sun), 9);
        // A sub-texel camera move gives either the same centre or one whole texel away: never a fraction.
        var moved = ShadowMath.SnapToTexel(a + right * 0.1 + up * 0.05, right, up, texel);
        double shift = Vec3d.Dot(moved - snapped, right) / texel;
        Assert.Equal(Math.Round(shift), shift, 6);
    }

    [Fact]
    public void LightRowsMapTheCascadeBoxToTheUnitCube()
    {
        var light = new Vec3d(-0.4, 0.7, 0.3).Normalized();
        var (right, up) = ShadowMath.LightBasis(light);
        var c = new Vec3d(12, 3, -40);
        const double radius = 21, back = 22, range = 400;
        var rows = ShadowMath.LightRows(c, radius, back, range, light, right, up);
        var (u, v, d) = rows.Map(c);
        Assert.Equal(0.5, u, 12);
        Assert.Equal(0.5, v, 12);
        Assert.Equal(back / range, d, 12);
        // Right edge → u = 1; "up" in light space is the top of the texture (v = 0).
        Assert.Equal(1, rows.Map(c + right * radius).U, 12);
        Assert.Equal(0, rows.Map(c + up * radius).V, 12);
        // Depth: 0 at the near plane (towards the light), 1 at the far plane, linear in between.
        Assert.Equal(0, rows.Map(c + light * back).Depth, 12);
        Assert.Equal(1, rows.Map(c + light * (back - range)).Depth, 12);
        // A receiver further from the light along the same ray keeps (u, v) and gets a larger depth:
        // what makes the focus cascade cover the aircraft's whole shadow on the ground.
        var p = c + right * 3 + up * -5;
        var q = p - light * 150;
        Assert.Equal(rows.Map(p).U, rows.Map(q).U, 12);
        Assert.Equal(rows.Map(p).V, rows.Map(q).V, 12);
        Assert.True(rows.Map(q).Depth > rows.Map(p).Depth);
    }

    [Theory]
    [InlineData(10.0, 0.004653, 0.0931)]  // wing 10 m above the runway: ~9 cm penumbra
    [InlineData(150.0, 0.004653, 1.396)]  // tail shadow far behind at sunset
    public void PenumbraFollowsTheSunsAngularSize(double distance, double radius, double expected) =>
        Assert.Equal(expected, ShadowMath.PenumbraWidth(distance, radius), 3);

    [Fact]
    public void OctahedralMappingRoundTrips()
    {
        var random = new Random(7);
        for (int i = 0; i < 2000; i++)
        {
            var d = new Vec3d(random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1);
            if (d.LengthSquared < 1e-6)
                continue;
            d = d.Normalized();
            var (u, v) = Octahedral.Encode(d);
            Assert.InRange(u, 0, 1);
            Assert.InRange(v, 0, 1);
            var back = Octahedral.Decode(u, v);
            Assert.True((back - d).Length < 1e-9, $"{d} → ({u}, {v}) → {back}");
        }
        // The sky (y > 0) maps to the inner diamond, the zenith to the centre.
        var (cu, cv) = Octahedral.Encode(Vec3d.UnitY);
        Assert.Equal(0.5, cu, 12);
        Assert.Equal(0.5, cv, 12);
    }

    [Fact]
    public void SkyFieldSeparatesSkyFromGround()
    {
        var field = new SkyRadianceField { NightSky = new Rgb(1, 1, 1), Ground = new Rgb(10, 10, 10), HeightAboveGround = 3 };
        Assert.Equal(1, field.Radiance(Vec3d.UnitY).R, 9);       // no tables: night sky only
        field.Select = SkyRadianceField.Part.Ground;
        Assert.Equal(0, field.Radiance(Vec3d.UnitY).R, 9);
        // Straight down from 3 m: essentially no haze.
        Assert.Equal(10, field.Radiance(-Vec3d.UnitY).R, 2);
        // Grazing: the ground fades into the haze.
        Assert.True(field.Radiance(new Vec3d(1, -1e-4, 0).Normalized()).R < 1);
    }

    private static double Remainder(double x, double step)
    {
        double r = x / step - Math.Round(x / step);
        return r * step;
    }

    private sealed class Tolerance(double epsilon) : IEqualityComparer<double>
    {
        public bool Equals(double x, double y) => Math.Abs(x - y) <= epsilon * Math.Max(1, Math.Abs(x));
        public int GetHashCode(double obj) => 0;
    }
}
