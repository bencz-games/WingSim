using WingSim.Core.Mathematics;
using WingSim.Environment.Celestial;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// Order-2 (9 coefficient) real spherical harmonics of an RGB radiance field, used for the diffuse part
/// of the image-based lighting. Irradiance is a low-pass signal: after convolution with the clamped
/// cosine, L2 reproduces it within a few per cent on average (Ramamoorthi &amp; Hanrahan 2001, "An
/// Efficient Representation for Irradiance Environment Maps"), so the lit shaders evaluate 9 MADs per
/// channel instead of sampling a cubemap. The projection runs on the CPU from the same sky tables the
/// GPU samples, so it needs no read-back (a <c>GetData</c> submits and waits for the frame).
/// <para>
/// Basis order and constants match <c>ShIrradiance</c> in <c>Lighting.fxh</c>; directions are any unit
/// vector in render space (x east, y up, z south).
/// </para>
/// </summary>
public sealed class ShL2
{
    public const int CoefficientCount = 9;

    // Normalisation constants of the real SH basis, bands 0..2.
    private const double K0 = 0.282094791773878;   // 1 / (2 √π)
    private const double K1 = 0.488602511902920;   // √(3 / 4π)
    private const double K2 = 1.092548430592079;   // √(15 / 4π)
    private const double K20 = 0.315391565252520;  // √(5 / 16π)
    private const double K22 = 0.546274215296040;  // √(15 / 16π)

    private readonly double[] _r = new double[CoefficientCount];
    private readonly double[] _g = new double[CoefficientCount];
    private readonly double[] _b = new double[CoefficientCount];

    /// <summary>Writes the 9 basis functions at the unit direction (x, y, z) into <paramref name="basis"/>.</summary>
    public static void Basis(double x, double y, double z, Span<double> basis)
    {
        basis[0] = K0;
        basis[1] = K1 * y;
        basis[2] = K1 * z;
        basis[3] = K1 * x;
        basis[4] = K2 * x * y;
        basis[5] = K2 * y * z;
        basis[6] = K20 * (3 * z * z - 1);
        basis[7] = K2 * x * z;
        basis[8] = K22 * (x * x - y * y);
    }

    /// <summary>Band of coefficient <paramref name="index"/> (0, 1 or 2).</summary>
    public static int Band(int index) => index == 0 ? 0 : index < 4 ? 1 : 2;

    public void Clear()
    {
        Array.Clear(_r);
        Array.Clear(_g);
        Array.Clear(_b);
    }

    /// <summary>Adds one quadrature sample: radiance <paramref name="radiance"/> along <paramref name="dir"/> with solid-angle weight <paramref name="weight"/> (sr).</summary>
    public void Add(Vec3d dir, Rgb radiance, double weight)
    {
        Span<double> y = stackalloc double[CoefficientCount];
        Basis(dir.X, dir.Y, dir.Z, y);
        for (int i = 0; i < CoefficientCount; i++)
        {
            double w = y[i] * weight;
            _r[i] += radiance.R * w;
            _g[i] += radiance.G * w;
            _b[i] += radiance.B * w;
        }
    }

    /// <summary>
    /// Convolves the projected radiance with the clamped cosine lobe: afterwards <see cref="Evaluate"/>
    /// returns irradiance E(n) (radiance × π for a uniform field). Â₀ = π, Â₁ = 2π/3, Â₂ = π/4.
    /// </summary>
    public void ConvolveWithClampedCosine()
    {
        for (int i = 0; i < CoefficientCount; i++)
        {
            double a = Band(i) switch { 0 => Math.PI, 1 => 2 * Math.PI / 3, _ => Math.PI / 4 };
            _r[i] *= a;
            _g[i] *= a;
            _b[i] *= a;
        }
    }

    public void Scale(double s)
    {
        for (int i = 0; i < CoefficientCount; i++)
        {
            _r[i] *= s;
            _g[i] *= s;
            _b[i] *= s;
        }
    }

    /// <summary>Copies <paramref name="other"/> into this instance.</summary>
    public void CopyFrom(ShL2 other)
    {
        ArgumentNullException.ThrowIfNull(other);
        other._r.CopyTo(_r, 0);
        other._g.CopyTo(_g, 0);
        other._b.CopyTo(_b, 0);
    }

    /// <summary>Reconstructs the stored function along the unit direction <paramref name="dir"/>.</summary>
    public Rgb Evaluate(Vec3d dir)
    {
        Span<double> y = stackalloc double[CoefficientCount];
        Basis(dir.X, dir.Y, dir.Z, y);
        double r = 0, g = 0, b = 0;
        for (int i = 0; i < CoefficientCount; i++)
        {
            r += _r[i] * y[i];
            g += _g[i] * y[i];
            b += _b[i] * y[i];
        }
        return new Rgb(r, g, b);
    }

    public Rgb this[int index] => new(_r[index], _g[index], _b[index]);

    /// <summary>
    /// Projects <paramref name="radiance"/> over the whole sphere with an equal-area grid of
    /// <paramref name="bands"/> × 2·<paramref name="bands"/> cells (uniform in cos θ and φ, so every
    /// sample carries the same solid angle). Replaces the current content.
    /// </summary>
    public void Project(IRadianceField radiance, int bands)
    {
        ArgumentNullException.ThrowIfNull(radiance);
        Clear();
        int azimuths = 2 * bands;
        double weight = 4 * Math.PI / (bands * azimuths);
        for (int i = 0; i < bands; i++)
        {
            double y = 1 - 2 * (i + 0.5) / bands;       // render space: y is up
            double s = Math.Sqrt(Math.Max(0, 1 - y * y));
            for (int j = 0; j < azimuths; j++)
            {
                double phi = 2 * Math.PI * (j + 0.5) / azimuths;
                var dir = new Vec3d(s * Math.Cos(phi), y, s * Math.Sin(phi));
                Add(dir, radiance.Radiance(dir), weight);
            }
        }
    }
}

/// <summary>A radiance distribution over directions (render space), for <see cref="ShL2.Project"/>.</summary>
public interface IRadianceField
{
    Rgb Radiance(Vec3d direction);
}
