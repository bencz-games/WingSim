namespace WingSim.Tests;

/// <summary>
/// The dry pavement's reflection of a lamp (Common.fxh AddDirectLight: GGX, Schlick–Smith visibility with k = α/2,
/// Schlick Fresnel F0 = 0.04, Lambertian (1 − F)·ρ/π) against the CIE road-surface classes (CIE 30-2 / CIE 66; road
/// lighting R-tables): the average luminance coefficient Q0 ≈ q(0,0) and the specular factor S1 = r(0,2)/r(0,0),
/// r = q·cos³γ, for an observer 1° above the road looking towards a lamp beyond the point (β = 0). Portland-cement
/// concrete is class R1 (S1 &lt; 0.42, standard 0.25, Q0 0.10), asphalt R2–R3 (S1 0.42–1.35, Q0 0.07). This is the
/// measured dry-road forward scattering the lamp pools show towards a camera that faces the lamps.
/// </summary>
public class PavementReflectionTests
{
    /// <summary>Luminance coefficient q = L/E_horizontal (sr⁻¹) of the shader's BRDF, observer at 1°, lamp at γ from the vertical, β = 0.</summary>
    private static double LuminanceCoefficient(double roughness, double albedo, double gammaDeg)
    {
        double a = roughness * roughness, g = gammaDeg * Math.PI / 180, o = Math.PI / 180;
        double[] l = [0, Math.Cos(g), Math.Sin(g)];
        double[] v = [0, Math.Sin(o), -Math.Cos(o)];
        double[] h = [l[0] + v[0], l[1] + v[1], l[2] + v[2]];
        double hn = Math.Sqrt(h[0] * h[0] + h[1] * h[1] + h[2] * h[2]);
        double nl = l[1], nv = v[1], nh = h[1] / hn, vh = (v[0] * h[0] + v[1] * h[1] + v[2] * h[2]) / hn;
        double d = a * a / (Math.PI * Math.Pow(nh * nh * (a * a - 1) + 1, 2));
        double k = a / 2, vis = 0.25 / ((nv * (1 - k) + k) * (nl * (1 - k) + k));
        double f = 0.04 + 0.96 * Math.Pow(1 - vh, 5);
        return d * vis * f + (1 - f) * albedo / Math.PI;
    }

    private static double SpecularFactor(double roughness, double albedo)
    {
        double gamma = Math.Atan(2) * 180 / Math.PI;
        return LuminanceCoefficient(roughness, albedo, gamma) * Math.Pow(Math.Cos(Math.Atan(2)), 3) / LuminanceCoefficient(roughness, albedo, 0);
    }

    [Theory]
    [InlineData(0.80)]
    [InlineData(0.90)]
    [InlineData(0.95)]
    public void DryConcreteIsCieClassR1(double roughness)
    {
        // Pavement.fx concrete: roughness lerp(0.65, 0.95, texture), albedo ≈ 0.3.
        Assert.InRange(SpecularFactor(roughness, 0.3), 0.10, 0.42);
        Assert.InRange(LuminanceCoefficient(roughness, 0.3, 0), 0.08, 0.12);
    }

    [Theory]
    [InlineData(0.60)]
    [InlineData(0.68)]
    public void DryAsphaltIsCieClassR2ToR3(double roughness)
    {
        // Pavement.fx asphalt: roughness 0.6 + 0.35·texture, albedo ≈ 0.2 (aged).
        Assert.InRange(SpecularFactor(roughness, 0.2), 0.42, 1.35);
        Assert.InRange(LuminanceCoefficient(roughness, 0.2, 0), 0.05, 0.09);
    }
}
