namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// The split-sum environment BRDF table (Karis, "Real Shading in Unreal Engine 4", SIGGRAPH 2013):
/// for each (n·v, perceptual roughness) the GGX/Smith specular albedo factors A and B such that the
/// directional albedo is F0·A + B. A + B is also the single-scattering energy E_ss used by the
/// multiple-scattering compensation (Fdez-Agüera, "A Multiple-Scattering Microfacet Model for
/// Real-Time Image-based Lighting", JCGT 2019). Integrated once on the CPU with a Hammersley set and uploaded as a
/// small RG16F texture: the same table the unit tests check, built once at start-up (≈1 M samples).
/// </summary>
public static class EnvironmentBrdf
{
    /// <summary>Table resolution (n·v along x, roughness along y).</summary>
    public const int Size = 32;

    /// <summary>Fills <paramref name="a"/>/<paramref name="b"/> (Size² entries, row = roughness) by importance sampling GGX.</summary>
    public static void Build(Span<float> a, Span<float> b, int samples = 1024)
    {
        if (a.Length < Size * Size || b.Length < Size * Size)
            throw new ArgumentException("Tables need Size² entries.");
        for (int row = 0; row < Size; row++)
        {
            double roughness = (row + 0.5) / Size;
            for (int col = 0; col < Size; col++)
            {
                double nv = (col + 0.5) / Size;
                var (sa, sb) = Integrate(nv, roughness, samples);
                a[row * Size + col] = (float)sa;
                b[row * Size + col] = (float)sb;
            }
        }
    }

    /// <summary>
    /// Integrates ∫ f_spec(l, v) cos θ_l dl / F into the scale A and bias B of F0, for perceptual
    /// <paramref name="roughness"/> (α = r²) and the view cosine <paramref name="nv"/>. Uses the
    /// height-correlated-free Smith G with k = α/2 (as the lit shaders), and Schlick's Fresnel.
    /// </summary>
    public static (double A, double B) Integrate(double nv, double roughness, int samples)
    {
        nv = Math.Clamp(nv, 1e-4, 1);
        double alpha = Math.Max(roughness * roughness, 1e-4);
        double vx = Math.Sqrt(1 - nv * nv), vz = nv; // view in the x-z plane, normal = +z
        double sumA = 0, sumB = 0;
        for (int i = 0; i < samples; i++)
        {
            double u1 = (i + 0.5) / samples;
            double u2 = RadicalInverse(unchecked((uint)i));
            // GGX half vector (Walter et al. 2007).
            double cosTheta = Math.Sqrt((1 - u1) / (1 + (alpha * alpha - 1) * u1));
            double sinTheta = Math.Sqrt(1 - cosTheta * cosTheta);
            double phi = 2 * Math.PI * u2;
            double hx = sinTheta * Math.Cos(phi), hy = sinTheta * Math.Sin(phi), hz = cosTheta;
            double vh = vx * hx + vz * hz;
            double lz = 2 * vh * hz - vz;                // l = reflect(−v, h), z component = n·l
            if (lz <= 0 || vh <= 0)
                continue;
            double nl = lz, nh = hz;
            double g = SmithG(nv, nl, alpha);
            // pdf(l) = D·n·h / (4 v·h): f·cos/pdf = G·v·h / (n·v·n·h).
            double gVis = g * vh / (nh * nv);
            double fc = Math.Pow(1 - vh, 5);
            sumA += (1 - fc) * gVis;
            sumB += fc * gVis;
        }
        return (sumA / samples, sumB / samples);
    }

    /// <summary>Smith-Schlick G with k = α/2 (matches <c>V_SmithGGX</c> × 4 n·l n·v in Common.fxh).</summary>
    public static double SmithG(double nv, double nl, double alpha)
    {
        double k = alpha * 0.5;
        return nv / (nv * (1 - k) + k) * (nl / (nl * (1 - k) + k));
    }

    /// <summary>Van der Corput radical inverse in base 2 (the second Hammersley coordinate).</summary>
    public static double RadicalInverse(uint bits)
    {
        bits = (bits << 16) | (bits >> 16);
        bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
        bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
        bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
        bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
        return bits * 2.3283064365386963e-10;
    }
}
