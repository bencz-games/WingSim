using WingSim.Core.Mathematics;

namespace WingSim.Environment.Celestial;

/// <summary>Linear RGB triple (radiance, transmittance…).</summary>
public readonly record struct Rgb(double R, double G, double B)
{
    public static Rgb operator +(Rgb a, Rgb b) => new(a.R + b.R, a.G + b.G, a.B + b.B);
    public static Rgb operator *(Rgb a, Rgb b) => new(a.R * b.R, a.G * b.G, a.B * b.B);
    public static Rgb operator *(Rgb a, double s) => new(a.R * s, a.G * s, a.B * s);
    public static Rgb Exp(Rgb a) => new(Math.Exp(a.R), Math.Exp(a.G), Math.Exp(a.B));
    public double Luminance => 0.2126 * R + 0.7152 * G + 0.0722 * B;
}

/// <summary>
/// Single-scattering model of the Earth's atmosphere (Rayleigh + Mie + ozone absorption), integrated
/// numerically along view and light rays. Evaluated on the CPU for a small set of directions; the GPU
/// interpolates. Sunsets, twilight and the deep blue zenith all come from the same physics.
/// Directions use a local frame with +Z up (x, y horizontal).
/// </summary>
public sealed class AtmosphericScattering
{
    private const double PlanetRadius = 6_360_000;
    private const double AtmosphereRadius = 6_460_000;
    private const double RayleighHeight = 8_000;
    private const double MieHeight = 1_200;
    private const double MieG = 0.76;
    private const int ViewSteps = 24;
    private const int LightSteps = 8;

    private static readonly Rgb RayleighScattering = new(5.802e-6, 13.558e-6, 33.1e-6);
    private static readonly Rgb OzoneAbsorption = new(0.650e-6, 1.881e-6, 0.085e-6);

    /// <summary>Solar irradiance at the top of the atmosphere in renderer units.</summary>
    public double SunIntensity { get; set; } = 6.0;

    /// <summary>Mie (aerosol/haze) scattering at sea level, 1/m. Raised for hazy or polluted days.</summary>
    public double MieScattering { get; set; } = 4.0e-6;

    /// <summary>Crude multiple-scattering compensation (single scattering alone is too dark at twilight).</summary>
    public double MultipleScatteringBoost { get; set; } = 1.25;

    private Rgb MieExtinction => new(MieScattering * 1.11, MieScattering * 1.11, MieScattering * 1.11);

    /// <summary>Fraction of sunlight reaching an observer at <paramref name="altitude"/> (direct beam).</summary>
    public Rgb SunTransmittance(double altitude, Vec3d sunDirectionUp)
    {
        var origin = new Vec3d(0, 0, PlanetRadius + Math.Max(altitude, 1));
        return Transmittance(origin, sunDirectionUp.Normalized());
    }

    /// <summary>Sky radiance seen from <paramref name="altitude"/> in direction <paramref name="view"/>.</summary>
    public Rgb SkyRadiance(double altitude, Vec3d view, Vec3d sunDirectionUp)
    {
        var origin = new Vec3d(0, 0, PlanetRadius + Math.Max(altitude, 1));
        view = view.Normalized();
        var sun = sunDirectionUp.Normalized();
        double length = RayLength(origin, view, out _);
        if (length <= 0)
            return default;

        double ds = length / ViewSteps;
        double mu = Vec3d.Dot(view, sun);
        double phaseR = 3.0 / (16 * Math.PI) * (1 + mu * mu);
        double g2 = MieG * MieG;
        double phaseM = 3.0 / (8 * Math.PI) * (1 - g2) * (1 + mu * mu) / ((2 + g2) * Math.Pow(1 + g2 - 2 * MieG * mu, 1.5));

        var sumR = default(Rgb);
        var sumM = default(Rgb);
        var opticalView = default(Rgb);
        for (int i = 0; i < ViewSteps; i++)
        {
            var p = origin + view * ((i + 0.5) * ds);
            double h = p.Length - PlanetRadius;
            var (dr, dm, dO) = Densities(h);
            opticalView += (RayleighScattering * dr + MieExtinction * dm + OzoneAbsorption * dO) * ds;

            // Shadowed by the planet?
            if (RayLength(p, sun, out bool sunBlocked) <= 0 || sunBlocked)
                continue;
            var tSun = Transmittance(p, sun);
            var attenuation = Rgb.Exp(opticalView * -1.0) * tSun;
            sumR += attenuation * (dr * ds);
            sumM += attenuation * (dm * ds);
        }
        var radiance = (sumR * RayleighScattering * phaseR + sumM * (MieScattering * phaseM)) * SunIntensity;
        return radiance * MultipleScatteringBoost;
    }

    private Rgb Transmittance(Vec3d origin, Vec3d direction)
    {
        double length = RayLength(origin, direction, out bool hitsGround);
        if (hitsGround)
            return default;
        double ds = length / LightSteps;
        var optical = default(Rgb);
        for (int i = 0; i < LightSteps; i++)
        {
            double h = (origin + direction * ((i + 0.5) * ds)).Length - PlanetRadius;
            var (dr, dm, dO) = Densities(h);
            optical += (RayleighScattering * dr + MieExtinction * dm + OzoneAbsorption * dO) * ds;
        }
        return Rgb.Exp(optical * -1.0);
    }

    private static (double Rayleigh, double Mie, double Ozone) Densities(double h)
    {
        h = Math.Max(h, 0);
        double ozone = Math.Max(0, 1 - Math.Abs(h - 25_000) / 15_000);
        return (Math.Exp(-h / RayleighHeight), Math.Exp(-h / MieHeight), ozone);
    }

    /// <summary>Distance to the top of the atmosphere, or to the ground if the ray hits the planet first.</summary>
    private static double RayLength(Vec3d origin, Vec3d direction, out bool hitsGround)
    {
        hitsGround = false;
        double b = Vec3d.Dot(origin, direction);
        double c = origin.LengthSquared - AtmosphereRadius * AtmosphereRadius;
        double disc = b * b - c;
        if (disc < 0)
            return 0;
        double far = -b + Math.Sqrt(disc);
        double cg = origin.LengthSquared - PlanetRadius * PlanetRadius;
        double discG = b * b - cg;
        if (discG >= 0)
        {
            double tg = -b - Math.Sqrt(discG);
            if (tg > 0)
            {
                hitsGround = true;
                return tg;
            }
        }
        return Math.Max(far, 0);
    }
}
