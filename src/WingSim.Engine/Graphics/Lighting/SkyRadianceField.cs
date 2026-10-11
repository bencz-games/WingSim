using WingSim.Core.Mathematics;
using WingSim.Environment.Celestial;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// CPU twin of the shader's environment radiance (<c>SkySample</c> in Common.fxh and <c>EnvRadiance</c>
/// in Ibl.fx): the sky-view tables for the upper hemisphere and, below the horizon, the lit ground seen
/// through the haze of <c>ApplyAtmosphere</c>. Used to project the diffuse spherical harmonics without
/// any GPU read-back. All values are pre-exposed cd/m², like the GPU's.
/// </summary>
public sealed class SkyRadianceField : IRadianceField
{
    /// <summary>Which part of the field <see cref="Radiance"/> returns.</summary>
    public enum Part
    {
        /// <summary>Sky above the horizon plus the haze in-scatter below it.</summary>
        SkyAndHaze,

        /// <summary>Only the ground reflection attenuated by the haze (zero above the horizon).</summary>
        Ground,
    }

    private float[] _rayleigh = [], _mie = [];
    private int _width, _height;

    /// <summary>
    /// Copies the normalised sky-view tables (RGB interleaved, row-major, <paramref name="width"/> ×
    /// <paramref name="height"/>): Rayleigh + multiple scattering, and Mie without its phase function.
    /// </summary>
    public void SetTables(ReadOnlySpan<float> rayleigh, ReadOnlySpan<float> mie, int width, int height)
    {
        int n = width * height * 3;
        if (width < 2 || height < 2 || rayleigh.Length < n || mie.Length < n)
            throw new ArgumentException("Tables must hold width × height RGB texels (at least 2 × 2).");
        if (_rayleigh.Length != n)
        {
            _rayleigh = new float[n];
            _mie = new float[n];
        }
        rayleigh[..n].CopyTo(_rayleigh);
        mie[..n].CopyTo(_mie);
        _width = width;
        _height = height;
    }

    /// <summary>Scales that turn the normalised tables into radiance (cd/m², pre-exposed).</summary>
    public double RayleighScale { get; set; }
    public double MieScale { get; set; }

    /// <summary>Zenith angle of the geometric horizon, rad (the table's non-linear v mapping).</summary>
    public double HorizonZenith { get; set; } = Math.PI / 2;

    /// <summary>Unit direction towards the sun (render space).</summary>
    public Vec3d Sun { get; set; } = Vec3d.UnitY;

    /// <summary>Airglow and unresolved starlight at the zenith; brightened towards the horizon by <see cref="Photometry.NightSkyGradient"/>.</summary>
    public Rgb NightSky { get; set; }

    /// <summary>Radiance of the lit ground seen from above (no haze).</summary>
    public Rgb Ground { get; set; }

    /// <summary>Height of the probe above the ground, m.</summary>
    public double HeightAboveGround { get; set; } = 2;

    /// <summary>Haze model of <c>ApplyAtmosphere</c>: camera altitude (m MSL), sea-level extinction (1/m) and scale height (m).</summary>
    public double CameraAltitude { get; set; }
    public double FogDensity { get; set; } = 3.912 / 40_000;
    public double FogHeight { get; set; } = 1_400;

    public Part Select { get; set; }

    /// <summary>Overcast zenith radiance (pre-exposed) and the share of the sky it covers (<see cref="RenderContext.Overcast"/>).</summary>
    public Rgb OvercastZenith { get; set; }
    public double Overcast { get; set; }

    public Rgb Radiance(Vec3d direction)
    {
        if (direction.Y >= 0)
            return Select == Part.SkyAndHaze ? Sky(direction) : default;

        double t = GroundTransmittance(direction);
        if (Select == Part.Ground)
            return Ground * t;
        var flat = new Vec3d(direction.X, Math.Max(direction.Y, -0.02), direction.Z).Normalized();
        return Sky(flat) * (1 - t);
    }

    /// <summary>Haze transmittance from the probe to the ground along a downward unit direction.</summary>
    public double GroundTransmittance(Vec3d direction)
    {
        double dist = Math.Min(Math.Max(HeightAboveGround, 0.5) / Math.Max(-direction.Y, 1e-4), 1e6);
        double k = FogDensity * Math.Exp(-Math.Max(CameraAltitude, 0) / FogHeight);
        double dy = direction.Y * dist / FogHeight;
        double opticalDepth = Math.Abs(dy) > 1e-4 ? k * dist * (1 - Math.Exp(-dy)) / dy : k * dist;
        return Math.Exp(-opticalDepth);
    }

    /// <summary>Same lookup as <c>SkySample</c> (bilinear, clamped), without the solar disc.</summary>
    public Rgb Sky(Vec3d dir)
    {
        var night = NightSky * Photometry.NightSkyGradient(dir.Y);
        if (_width == 0)
            return night;
        double theta = Math.Acos(Math.Clamp(dir.Y, -1, 1));
        double v = theta < HorizonZenith
            ? 0.5 * (1 - Math.Sqrt(Math.Clamp(1 - theta / HorizonZenith, 0, 1)))
            : 0.5 + 0.5 * Math.Sqrt(Math.Clamp((theta - HorizonZenith) / (Math.PI - HorizonZenith), 0, 1));
        var sun = Sun;
        double flatDot = dir.X * sun.X + dir.Z * sun.Z;
        double flatLen = (dir.X * dir.X + dir.Z * dir.Z) * (sun.X * sun.X + sun.Z * sun.Z);
        double cosPhi = flatDot / Math.Sqrt(Math.Max(flatLen, 1e-12));
        double u = Math.Acos(Math.Clamp(cosPhi, -1, 1)) / Math.PI;
        var r = Bilinear(_rayleigh, u, v);
        var m = Bilinear(_mie, u, v);
        double phase = AtmosphericScattering.MiePhase(Vec3d.Dot(dir, sun));
        var clear = r * RayleighScale + m * (MieScale * phase) + night;
        if (Overcast <= 0)
            return clear;
        var overcast = OvercastZenith * ((1 + 2 * Math.Clamp(dir.Y, 0, 1)) / 3);
        return clear * (1 - Overcast) + overcast * Overcast;
    }

    private Rgb Bilinear(float[] table, double u, double v)
    {
        double x = Math.Clamp(u, 0, 1) * (_width - 1);
        double y = Math.Clamp(v, 0, 1) * (_height - 1);
        int x0 = Math.Min((int)x, _width - 2), y0 = Math.Min((int)y, _height - 2);
        double fx = x - x0, fy = y - y0;
        var a = Texel(table, x0, y0) * (1 - fx) + Texel(table, x0 + 1, y0) * fx;
        var b = Texel(table, x0, y0 + 1) * (1 - fx) + Texel(table, x0 + 1, y0 + 1) * fx;
        return a * (1 - fy) + b * fy;
    }

    private Rgb Texel(float[] table, int x, int y)
    {
        int i = (y * _width + x) * 3;
        return new Rgb(table[i], table[i + 1], table[i + 2]);
    }
}
