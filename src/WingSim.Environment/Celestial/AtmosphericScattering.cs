using WingSim.Core.Mathematics;

namespace WingSim.Environment.Celestial;

/// <summary>Linear RGB triple (radiance, transmittance…).</summary>
public readonly record struct Rgb(double R, double G, double B)
{
    /// <summary>Channel-wise sum.</summary>
    public static Rgb operator +(Rgb a, Rgb b) => new(a.R + b.R, a.G + b.G, a.B + b.B);

    /// <summary>Channel-wise difference.</summary>
    public static Rgb operator -(Rgb a, Rgb b) => new(a.R - b.R, a.G - b.G, a.B - b.B);

    /// <summary>Channel-wise product (filtering by a transmittance).</summary>
    public static Rgb operator *(Rgb a, Rgb b) => new(a.R * b.R, a.G * b.G, a.B * b.B);

    /// <summary>Scales every channel.</summary>
    public static Rgb operator *(Rgb a, double s) => new(a.R * s, a.G * s, a.B * s);

    /// <summary>Channel-wise exponential (optical depth → transmittance with a negative argument).</summary>
    public static Rgb Exp(Rgb a) => new(Math.Exp(a.R), Math.Exp(a.G), Math.Exp(a.B));

    /// <summary>Relative luminance Y of linear Rec. 709 primaries.</summary>
    public double Luminance => 0.2126 * R + 0.7152 * G + 0.0722 * B;

    /// <summary>Largest channel.</summary>
    public double Max => Math.Max(R, Math.Max(G, B));
}

/// <summary>
/// Physically based model of the clear atmosphere (Rayleigh + Mie + ozone) after Hillaire 2020, "A
/// Scalable and Production Ready Sky and Atmosphere Rendering Technique" (EGSR,
/// https://sebh.github.io/publications/egsr2020.pdf): a transmittance table (Bruneton 2017
/// parametrisation), a multiple-scattering table Ψ_ms (isotropic 2nd order + geometric series) and a
/// ray-marched single-scattering integral with energy-conserving steps. Computed spectrally, at the
/// <see cref="SpectralSampling.Wavelengths"/> wavelengths of <see cref="SpectralSampling"/> in groups of three, and
/// converted to linear sRGB through the CIE colour-matching functions: the colour of light that crossed a long path
/// (the low sun, the sky at sunrise) is the spectrum's, not three wavelengths taken for the primaries. Evaluated on the
/// CPU (tables built once, ~0.5 s) for the GPU sky table, the light colours and tests.
/// Units are photometric: with <see cref="SunIlluminance"/> in lux, radiance comes out in cd/m².
/// Directions use a local frame with +Z up (x, y horizontal). Thread-safe after construction.
/// </summary>
public sealed class AtmosphericScattering
{
    /// <summary>Planet radius, m (Hillaire 2020 / Bruneton 2017 Earth preset).</summary>
    public const double PlanetRadius = 6_360_000;

    /// <summary>Top of the atmosphere, m.</summary>
    public const double AtmosphereRadius = 6_460_000;

    /// <summary>Henyey–Greenstein/Cornette–Shanks asymmetry of aerosols (Hillaire 2020 uses 0.8).</summary>
    public const double MieAsymmetry = 0.8;

    /// <summary>Scale height of the Rayleigh (molecular) density, m.</summary>
    public const double RayleighHeight = 8_000;

    /// <summary>Scale height of the aerosol density, m (boundary-layer haze).</summary>
    public const double MieHeight = 1_200;

    /// <summary>Aerosol extinction / scattering (single-scattering albedo ≈ 0.9; Hillaire 2020: 4.40e-6 / 3.996e-6).</summary>
    public const double MieExtinctionRatio = 4.40 / 3.996;

    /// <summary>Koschmieder constant: meteorological visibility V = 3.912 / β_ext (2 % contrast threshold).</summary>
    public const double Koschmieder = 3.912;

    /// <summary>
    /// Meteorological visibility of the default clear day, m. 50 km is a clean continental air mass
    /// (aerosol optical depth ≈ 0.08 at 550 nm, AERONET background 0.05–0.15): a deep-blue zenith and
    /// distant terrain that turns blue before it fades.
    /// </summary>
    public const double DefaultVisibility = 50_000;
    private const int ViewSteps = 32;

    private const int TransmittanceMuSize = 256, TransmittanceRSize = 64, TransmittanceSteps = 40;
    private const int MsSize = 32, MsDirections = 8, MsSteps = 20;

    /// <summary>
    /// Rayleigh scattering at sea level, 1/m, at 680, 550 and 440 nm taken for the sRGB primaries (Bruneton 2017,
    /// Hillaire 2020): the shaders' aerial-perspective extinction over short paths (<see cref="AerialTransmittance"/>).
    /// The sky itself is computed spectrally (<see cref="SpectralSampling.RayleighScattering"/>).
    /// </summary>
    public static readonly Rgb RayleighScattering = new(5.802e-6, 13.558e-6, 33.1e-6);

    /// <summary>Ozone absorption at peak density, 1/m (tent profile centred at 25 km, half width 15 km), at 680, 550 and 440 nm.</summary>
    public static readonly Rgb OzoneAbsorption = new(0.650e-6, 1.881e-6, 0.085e-6);

    private readonly Band[] _bands = new Band[SpectralSampling.Bands];

    /// <summary>
    /// Aerosol scattering at sea level for a typical clear continental day, 1/m: aerosol optical depth
    /// ≈ 0.1 at 550 nm (AERONET background) over the 1.2 km scale height. With Rayleigh this gives a
    /// meteorological visibility of ~40 km (Koschmieder), a zenith of ~2.7 kcd/m² and ~15 % of the
    /// global illuminance as sky light at noon.
    /// </summary>
    public const double ClearContinentalAerosol = 8.0e-5;

    /// <summary>Hillaire 2020's Earth preset: an exceptionally clean, deep-blue sky (visibility ~200 km).</summary>
    public const double VeryClearAerosol = 3.996e-6;

    /// <summary>Builds the transmittance and multiple-scattering tables of every band for the given aerosol load.</summary>
    /// <param name="mieScattering">Aerosol scattering at sea level, 1/m (<see cref="MieScatteringForVisibility"/>); negative = the <see cref="DefaultVisibility"/> clear day.</param>
    /// <param name="groundAlbedo">Average ground albedo seen by multiple scattering.</param>
    public AtmosphericScattering(double mieScattering = -1, double groundAlbedo = 0.3)
    {
        if (mieScattering < 0)
            mieScattering = MieScatteringForVisibility(DefaultVisibility);
        MieScattering = mieScattering;
        GroundAlbedo = groundAlbedo;
        for (int k = 0; k < _bands.Length; k++)
        {
            var (a, b, c) = SpectralSampling.BandWavelengths(k);
            _bands[k] = new Band(
                new Rgb(SpectralSampling.RayleighScattering(a), SpectralSampling.RayleighScattering(b), SpectralSampling.RayleighScattering(c)),
                new Rgb(SpectralSampling.OzoneAbsorption(a), SpectralSampling.OzoneAbsorption(b), SpectralSampling.OzoneAbsorption(c)),
                mieScattering, groundAlbedo, SpectralSampling.BandToSrgb(k));
        }
    }

    /// <summary>Solar illuminance at the top of the atmosphere, lux (radiance results scale with it).</summary>
    public double SunIlluminance { get; set; } = Photometry.SolarIlluminance;

    /// <summary>Aerosol scattering coefficient at sea level, 1/m.</summary>
    public double MieScattering { get; }

    /// <summary>Ground albedo used by the multiple-scattering table.</summary>
    public double GroundAlbedo { get; }

    /// <summary>
    /// Aerosol scattering at sea level (1/m) that gives meteorological visibility <paramref name="visibility"/>
    /// (m) at sea level by Koschmieder: β_ext = 3.912 / V = β_Rayleigh(550 nm) + β_Mie,ext. Visibilities beyond
    /// the Rayleigh limit (~290 km) clamp to a trace of aerosol.
    /// </summary>
    public static double MieScatteringForVisibility(double visibility)
    {
        double total = Koschmieder / Math.Max(visibility, 1);
        double mieExtinction = Math.Max(total - RayleighScattering.G, 1e-7);
        return mieExtinction / MieExtinctionRatio;
    }

    /// <summary>Meteorological visibility (m) at <paramref name="altitude"/> (m) for this aerosol load (Koschmieder, 550 nm).</summary>
    public double Visibility(double altitude = 0)
    {
        double h = Math.Max(altitude, 0);
        return Koschmieder / (MieExtinctionSeaLevel * Math.Exp(-h / MieHeight) + RayleighScattering.G * Math.Exp(-h / RayleighHeight));
    }

    /// <summary>
    /// Transmittance of the aerial perspective (Common.fxh <c>AerialOpticalDepth</c>, the same formula): aerosol
    /// (grey) and Rayleigh (per channel) extinction integrated along a straight ray of length
    /// <paramref name="distance"/> (m) from <paramref name="altitude"/> (m MSL) with vertical direction
    /// component <paramref name="directionUp"/> (flat-Earth exponential layers).
    /// </summary>
    public Rgb AerialTransmittance(double altitude, double directionUp, double distance)
    {
        double h0 = Math.Max(altitude, 0);
        static double Path(double up, double dist, double scale)
        {
            double dy = up * dist / scale;
            return Math.Abs(dy) > 1e-4 ? dist * (1 - Math.Exp(-dy)) / dy : dist;
        }
        double mie = MieExtinctionSeaLevel * Math.Exp(-h0 / MieHeight) * Path(directionUp, distance, MieHeight);
        var rayleigh = RayleighScattering * (Math.Exp(-h0 / RayleighHeight) * Path(directionUp, distance, RayleighHeight));
        return Rgb.Exp(new Rgb(-mie - rayleigh.R, -mie - rayleigh.G, -mie - rayleigh.B));
    }

    /// <summary>Aerosol extinction at sea level, 1/m (grey).</summary>
    public double MieExtinctionSeaLevel => MieScattering * MieExtinctionRatio;

    /// <summary>Rayleigh phase function, 1/sr.</summary>
    public static double RayleighPhase(double cosTheta) => 3.0 / (16 * Math.PI) * (1 + cosTheta * cosTheta);

    /// <summary>Cornette–Shanks phase function for aerosols, 1/sr.</summary>
    public static double MiePhase(double cosTheta)
    {
        const double G = MieAsymmetry, G2 = G * G;
        return 3.0 / (8 * Math.PI) * (1 - G2) * (1 + cosTheta * cosTheta) / ((2 + G2) * Math.Pow(1 + G2 - 2 * G * cosTheta, 1.5));
    }

    /// <summary>Zenith angle of the geometric horizon seen from <paramref name="altitude"/>, rad (π/2 + dip).</summary>
    public static double HorizonZenithAngle(double altitude)
    {
        double r = PlanetRadius + Math.Max(altitude, 0);
        return Math.PI - Math.Asin(PlanetRadius / r);
    }

    /// <summary>
    /// Fraction of direct sunlight reaching an observer at <paramref name="altitude"/>, including the
    /// part of the solar disc hidden below the geometric horizon: the transmitted spectrum's sRGB over the sun's above
    /// the atmosphere, channel by channel.
    /// </summary>
    public Rgb SunTransmittance(double altitude, Vec3d sunDirectionUp)
    {
        var s = sunDirectionUp.Normalized();
        double r = PlanetRadius + Math.Max(altitude, 1);
        var sum = default(Rgb);
        foreach (var band in _bands)
            sum += band.ToSrgb(band.TransmittanceToSun(r, s.Z));
        return NonNegative(sum);
    }

    /// <summary>Optical depth from <paramref name="altitude"/> to space towards the zenith (for star extinction via air mass).</summary>
    public Rgb ZenithOpticalDepth(double altitude)
    {
        double r = PlanetRadius + Math.Max(altitude, 1);
        var t = default(Rgb);
        foreach (var band in _bands)
            t += band.ToSrgb(band.TransmittanceToSpace(r, 1));
        return new Rgb(-Math.Log(Math.Max(t.R, 1e-30)), -Math.Log(Math.Max(t.G, 1e-30)), -Math.Log(Math.Max(t.B, 1e-30)));
    }

    /// <summary>Sky radiance (cd/m² for <see cref="SunIlluminance"/> in lux) seen from <paramref name="altitude"/> along <paramref name="view"/>.</summary>
    public Rgb SkyRadiance(double altitude, Vec3d view, Vec3d sunDirectionUp)
    {
        view = view.Normalized();
        var sun = sunDirectionUp.Normalized();
        SkyRadianceSplit(altitude, view, sun, out var rayleigh, out var mie);
        return (rayleigh + mie * MiePhase(Vec3d.Dot(view, sun))) * SunIlluminance;
    }

    /// <summary>
    /// Sky radiance per unit solar illuminance split for a texture: <paramref name="rayleighAndMultiple"/>
    /// holds Rayleigh single scattering (phase included) plus multiple scattering;
    /// <paramref name="mieWithoutPhase"/> must be multiplied by <see cref="MiePhase"/> of the view–sun
    /// angle, which the GPU evaluates per pixel so the sharp aureole survives a coarse table.
    /// </summary>
    public void SkyRadianceSplit(double altitude, Vec3d view, Vec3d sunDirectionUp, out Rgb rayleighAndMultiple, out Rgb mieWithoutPhase)
    {
        var origin = new Vec3d(0, 0, PlanetRadius + Math.Max(altitude, 1));
        double length = RayLength(origin, view, out _);
        rayleighAndMultiple = default;
        mieWithoutPhase = default;
        if (length <= 0)
            return;
        foreach (var band in _bands)
        {
            band.SkyRadianceSplit(origin, view, sunDirectionUp, length, out var r, out var m);
            rayleighAndMultiple += band.ToSrgb(r);
            mieWithoutPhase += band.ToSrgb(m);
        }
        rayleighAndMultiple = NonNegative(rayleighAndMultiple);
        mieWithoutPhase = NonNegative(mieWithoutPhase);
    }

    /// <summary>
    /// Aerial perspective: the light <see cref="SkyRadianceSplit"/> integrates along a view ray, accumulated only out to
    /// each of <paramref name="distances"/> (m, increasing), split the same way (Rayleigh with phase plus multiple
    /// scattering; Mie without phase). The march follows the straight ray through the spherical atmosphere, so a path to
    /// a hill above the sea horizon and one to the sea below it get the air they cross, whatever lies beyond: no step at
    /// the horizon dip, where the sky table switches from rays to space to rays that end on the ground (R-FIX item 9).
    /// Past the ground or the top of the atmosphere the sums stay at their last value.
    /// </summary>
    public void AerialPerspectiveSplit(double altitude, Vec3d view, Vec3d sunDirectionUp, ReadOnlySpan<double> distances,
                                       Span<Rgb> rayleighAndMultiple, Span<Rgb> mieWithoutPhase)
    {
        const int MaxDistances = 64;
        if (distances.Length > MaxDistances)
            throw new ArgumentOutOfRangeException(nameof(distances), $"At most {MaxDistances} distances.");
        var origin = new Vec3d(0, 0, PlanetRadius + Math.Max(altitude, 1));
        double length = RayLength(origin, view, out _);
        Span<Rgb> bandR = stackalloc Rgb[distances.Length];
        Span<Rgb> bandM = stackalloc Rgb[distances.Length];
        rayleighAndMultiple[..distances.Length].Clear();
        mieWithoutPhase[..distances.Length].Clear();
        foreach (var band in _bands)
        {
            band.AerialPerspectiveSplit(origin, view, sunDirectionUp, length, distances, bandR, bandM);
            for (int k = 0; k < distances.Length; k++)
            {
                rayleighAndMultiple[k] += band.ToSrgb(bandR[k]);
                mieWithoutPhase[k] += band.ToSrgb(bandM[k]);
            }
        }
        for (int k = 0; k < distances.Length; k++)
        {
            rayleighAndMultiple[k] = NonNegative(rayleighAndMultiple[k]);
            mieWithoutPhase[k] = NonNegative(mieWithoutPhase[k]);
        }
    }

    /// <summary>
    /// Illuminance on a horizontal surface at <paramref name="altitude"/> (lux, luminance-weighted) for a
    /// sun at <paramref name="sunElevation"/> (rad): direct beam and diffuse sky, integrated numerically.
    /// </summary>
    public (double Direct, double Diffuse) HorizontalIlluminance(double altitude, double sunElevation)
    {
        var sun = new Vec3d(Math.Cos(sunElevation), 0, Math.Sin(sunElevation));
        double direct = SunTransmittance(altitude, sun).Luminance * SunIlluminance * Math.Max(0, Math.Sin(sunElevation));
        return (direct, SkyIrradiance(altitude, sun).Luminance);
    }

    /// <summary>Diffuse sky irradiance on a horizontal surface (RGB lux), cosine-weighted hemisphere integral.</summary>
    public Rgb SkyIrradiance(double altitude, Vec3d sunDirectionUp)
    {
        const int Elevations = 16, Azimuths = 32;
        var sun = sunDirectionUp.Normalized();
        var sum = default(Rgb);
        for (int i = 0; i < Elevations; i++)
        {
            // Uniform in sin²(elevation): equal cosine-weighted solid angle per band.
            double u = (i + 0.5) / Elevations;
            double sinE = Math.Sqrt(u);
            double cosE = Math.Sqrt(1 - u);
            for (int j = 0; j < Azimuths; j++)
            {
                double phi = (j + 0.5) / Azimuths * 2 * Math.PI;
                var view = new Vec3d(cosE * Math.Cos(phi), cosE * Math.Sin(phi), sinE);
                sum += SkyRadiance(altitude, view, sun);
            }
        }
        // E = ∫ L cosθ dω = π · mean(L) under cosine-weighted sampling.
        return sum * (Math.PI / (Elevations * Azimuths));
    }

    // Light outside the sRGB gamut (the deep red of a sun on the horizon) can give a slightly negative primary.
    private static Rgb NonNegative(Rgb c) => new(Math.Max(c.R, 0), Math.Max(c.G, 0), Math.Max(c.B, 0));

    private static double Integral(double sigma, double stepTransmittance, double dt) =>
        sigma > 1e-12 ? (1 - stepTransmittance) / sigma : dt;

    private static readonly double TopH = Math.Sqrt(AtmosphereRadius * AtmosphereRadius - PlanetRadius * PlanetRadius);

    private static double DistanceToTop(double r, double mu)
    {
        double disc = r * r * (mu * mu - 1) + AtmosphereRadius * AtmosphereRadius;
        return Math.Max(-r * mu + Math.Sqrt(Math.Max(disc, 0)), 0);
    }

    private static Rgb Bilinear(double[] table, int width, int height, double u, double v)
    {
        double x = Math.Clamp(u, 0, 1) * (width - 1);
        double y = Math.Clamp(v, 0, 1) * (height - 1);
        int x0 = Math.Min((int)x, width - 2), y0 = Math.Min((int)y, height - 2);
        double fx = x - x0, fy = y - y0;
        int k00 = (y0 * width + x0) * 3, k10 = k00 + 3, k01 = k00 + width * 3, k11 = k01 + 3;
        double w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
        return new Rgb(
            table[k00] * w00 + table[k10] * w10 + table[k01] * w01 + table[k11] * w11,
            table[k00 + 1] * w00 + table[k10 + 1] * w10 + table[k01 + 1] * w01 + table[k11 + 1] * w11,
            table[k00 + 2] * w00 + table[k10 + 2] * w10 + table[k01 + 2] * w01 + table[k11 + 2] * w11);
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

    /// <summary>
    /// Three wavelengths of the model (<see cref="SpectralSampling"/>), computed as the three channels of one RGB model:
    /// their own transmittance and multiple-scattering tables, the single-scattering marches, and the matrix that takes
    /// the three values to linear sRGB.
    /// </summary>
    private sealed class Band
    {
        private readonly Rgb _rayleigh, _ozone, _mieExtinction;
        private readonly double _mieScattering, _groundAlbedo;
        private readonly Mat3d _toSrgb;
        private readonly double[] _transmittance = new double[TransmittanceMuSize * TransmittanceRSize * 3];
        private readonly double[] _multiScattering = new double[MsSize * MsSize * 3];

        public Band(Rgb rayleigh, Rgb ozone, double mieScattering, double groundAlbedo, Mat3d toSrgb)
        {
            _rayleigh = rayleigh;
            _ozone = ozone;
            _mieScattering = mieScattering;
            double e = mieScattering * MieExtinctionRatio;
            _mieExtinction = new Rgb(e, e, e);
            _groundAlbedo = groundAlbedo;
            _toSrgb = toSrgb;
            BuildTransmittance();
            BuildMultipleScattering();
        }

        public Rgb ToSrgb(Rgb v)
        {
            var c = _toSrgb * new Vec3d(v.R, v.G, v.B);
            return new Rgb(c.X, c.Y, c.Z);
        }

        public void SkyRadianceSplit(Vec3d origin, Vec3d view, Vec3d sunDirectionUp, double length, out Rgb rayleighAndMultiple, out Rgb mieWithoutPhase)
        {
            rayleighAndMultiple = default;
            mieWithoutPhase = default;
            double phaseR = RayleighPhase(Vec3d.Dot(view, sunDirectionUp));
            var throughput = new Rgb(1, 1, 1);
            double previousT = 0;
            for (int i = 0; i < ViewSteps; i++)
            {
                // Quadratic step distribution: dense near the camera where the air is thickest.
                double f = (i + 1) / (double)ViewSteps;
                double t = length * f * f;
                double dt = t - previousT;
                var p = origin + view * (previousT + 0.5 * dt);
                previousT = t;
                Step(p, sunDirectionUp, phaseR, dt, ref throughput, ref rayleighAndMultiple, ref mieWithoutPhase);
            }
        }

        public void AerialPerspectiveSplit(Vec3d origin, Vec3d view, Vec3d sunDirectionUp, double length, ReadOnlySpan<double> distances,
                                           Span<Rgb> rayleighAndMultiple, Span<Rgb> mieWithoutPhase)
        {
            const int StepsPerSlice = 6;
            double phaseR = RayleighPhase(Vec3d.Dot(view, sunDirectionUp));
            var throughput = new Rgb(1, 1, 1);
            Rgb sumR = default, sumM = default;
            double start = 0;
            for (int k = 0; k < distances.Length; k++)
            {
                double end = Math.Min(distances[k], length);
                double dt = (end - start) / StepsPerSlice;
                for (int i = 0; i < StepsPerSlice && dt > 0; i++)
                    Step(origin + view * (start + (i + 0.5) * dt), sunDirectionUp, phaseR, dt, ref throughput, ref sumR, ref sumM);
                start = Math.Max(start, end);
                rayleighAndMultiple[k] = sumR;
                mieWithoutPhase[k] = sumM;
            }
        }

        // One energy-conserving step of the single-scattering march (Hillaire 2016, §5.6.3) at point p.
        private void Step(Vec3d p, Vec3d sunDirectionUp, double phaseR, double dt, ref Rgb throughput, ref Rgb sumR, ref Rgb sumM)
        {
            double r = p.Length;
            var (dr, dm, dO) = Densities(r - PlanetRadius);
            var extinction = _rayleigh * dr + _mieExtinction * dm + _ozone * dO;
            double mus = Vec3d.Dot(p, sunDirectionUp) / r;
            var sunT = TransmittanceToSun(r, mus);
            var ms = MultipleScattering(r - PlanetRadius, mus);
            var scatteringR = _rayleigh * dr;
            double scatteringM = _mieScattering * dm;
            var sourceR = sunT * scatteringR * phaseR + ms * (scatteringR + new Rgb(scatteringM, scatteringM, scatteringM));
            var sourceM = sunT * scatteringM;
            var stepT = Rgb.Exp(extinction * -dt);
            var weight = new Rgb(Integral(extinction.R, stepT.R, dt), Integral(extinction.G, stepT.G, dt), Integral(extinction.B, stepT.B, dt));
            sumR += throughput * sourceR * weight;
            sumM += throughput * sourceM * weight;
            throughput *= stepT;
        }

        // ---- Transmittance table (Bruneton 2017 parametrisation) ---------------------------------

        /// <summary>Transmittance to the top of the atmosphere from radius <paramref name="r"/> along cos-zenith <paramref name="mu"/> (ray assumed above the ground).</summary>
        public Rgb TransmittanceToSpace(double r, double mu)
        {
            r = Math.Clamp(r, PlanetRadius, AtmosphereRadius);
            double rho = Math.Sqrt(Math.Max(r * r - PlanetRadius * PlanetRadius, 0));
            double d = DistanceToTop(r, mu);
            double dMin = AtmosphereRadius - r, dMax = rho + TopH;
            double xMu = dMax > dMin ? (d - dMin) / (dMax - dMin) : 0;
            double xR = rho / TopH;
            return Bilinear(_transmittance, TransmittanceMuSize, TransmittanceRSize, xMu, xR);
        }

        /// <summary>Sun transmittance with the planet's shadow softened over the solar disc.</summary>
        public Rgb TransmittanceToSun(double r, double mus)
        {
            double sinHorizon = -Math.Sqrt(Math.Max(1 - PlanetRadius * PlanetRadius / (r * r), 0));
            double cosHorizon = PlanetRadius / r;
            double visible = MathUtil.Clamp01((mus - sinHorizon) / (2 * Photometry.SunAngularRadius * cosHorizon) + 0.5);
            if (visible <= 0)
                return default;
            return TransmittanceToSpace(r, Math.Max(mus, sinHorizon + 1e-6)) * visible;
        }

        private void BuildTransmittance()
        {
            // Rows are independent: build them in parallel (startup only).
            Parallel.For(0, TransmittanceRSize, ir =>
            {
                double rho = TopH * ir / (TransmittanceRSize - 1);
                double r = Math.Sqrt(rho * rho + PlanetRadius * PlanetRadius);
                double dMin = AtmosphereRadius - r, dMax = rho + TopH;
                for (int im = 0; im < TransmittanceMuSize; im++)
                {
                    double d = dMin + im / (double)(TransmittanceMuSize - 1) * (dMax - dMin);
                    double mu = d <= 0 ? 1 : Math.Clamp((TopH * TopH - rho * rho - d * d) / (2 * r * d), -1, 1);
                    var origin = new Vec3d(0, 0, r);
                    var dir = new Vec3d(Math.Sqrt(1 - mu * mu), 0, mu);
                    var optical = default(Rgb);
                    double ds = d / TransmittanceSteps;
                    for (int s = 0; s < TransmittanceSteps; s++)
                    {
                        double h = (origin + dir * ((s + 0.5) * ds)).Length - PlanetRadius;
                        var (dr, dm, dO) = Densities(h);
                        optical += (_rayleigh * dr + _mieExtinction * dm + _ozone * dO) * ds;
                    }
                    var t = Rgb.Exp(optical * -1.0);
                    int k = (ir * TransmittanceMuSize + im) * 3;
                    _transmittance[k] = t.R;
                    _transmittance[k + 1] = t.G;
                    _transmittance[k + 2] = t.B;
                }
            });
        }

        // ---- Multiple-scattering table Ψ_ms(h, μ_s) (Hillaire 2020 §5.5) -------------------------

        private Rgb MultipleScattering(double altitude, double mus)
        {
            double u = (Math.Clamp(mus, -1, 1) + 1) * 0.5;
            double v = Math.Clamp(altitude / (AtmosphereRadius - PlanetRadius), 0, 1);
            return Bilinear(_multiScattering, MsSize, MsSize, u, v);
        }

        private void BuildMultipleScattering()
        {
            const double IsotropicPhase = 1 / (4 * Math.PI);
            Parallel.For(0, MsSize, iv =>
            {
                double r = PlanetRadius + Math.Max(iv / (double)(MsSize - 1) * (AtmosphereRadius - PlanetRadius), 1);
                var origin = new Vec3d(0, 0, r);
                for (int iu = 0; iu < MsSize; iu++)
                {
                    double mus = -1 + 2.0 * iu / (MsSize - 1);
                    var sun = new Vec3d(Math.Sqrt(Math.Max(1 - mus * mus, 0)), 0, mus);
                    var secondOrder = default(Rgb);
                    var transfer = default(Rgb);
                    for (int a = 0; a < MsDirections; a++)
                    {
                        for (int b = 0; b < MsDirections; b++)
                        {
                            // Stratified uniform directions on the sphere.
                            double cosT = 1 - 2 * (b + 0.5) / MsDirections;
                            double sinT = Math.Sqrt(1 - cosT * cosT);
                            double phi = 2 * Math.PI * (a + 0.5) / MsDirections;
                            var dir = new Vec3d(sinT * Math.Cos(phi), sinT * Math.Sin(phi), cosT);
                            double length = RayLength(origin, dir, out bool hitsGround);
                            if (length <= 0)
                                continue;
                            double dt = length / MsSteps;
                            var throughput = new Rgb(1, 1, 1);
                            var luminance = default(Rgb);
                            var f = default(Rgb);
                            for (int s = 0; s < MsSteps; s++)
                            {
                                var p = origin + dir * ((s + 0.5) * dt);
                                double pr = p.Length;
                                var (dr, dm, dO) = Densities(pr - PlanetRadius);
                                var scattering = _rayleigh * dr + new Rgb(_mieScattering * dm, _mieScattering * dm, _mieScattering * dm);
                                var extinction = _rayleigh * dr + _mieExtinction * dm + _ozone * dO;
                                var sunT = TransmittanceToSun(pr, Vec3d.Dot(p, sun) / pr);
                                var stepT = Rgb.Exp(extinction * -dt);
                                var weight = new Rgb(Integral(extinction.R, stepT.R, dt), Integral(extinction.G, stepT.G, dt), Integral(extinction.B, stepT.B, dt));
                                luminance += throughput * sunT * scattering * IsotropicPhase * weight;
                                f += throughput * scattering * weight;
                                throughput *= stepT;
                            }
                            if (hitsGround)
                            {
                                var ground = origin + dir * length;
                                double gr = ground.Length;
                                double cosSun = Vec3d.Dot(ground, sun) / gr;
                                luminance += throughput * TransmittanceToSun(gr, cosSun) * (Math.Max(cosSun, 0) * _groundAlbedo / Math.PI);
                            }
                            secondOrder += luminance;
                            transfer += f;
                        }
                    }
                    const double N = MsDirections * MsDirections;
                    secondOrder *= 1 / N;
                    transfer *= 1 / N;
                    var psi = new Rgb(secondOrder.R / (1 - transfer.R), secondOrder.G / (1 - transfer.G), secondOrder.B / (1 - transfer.B));
                    int k = (iv * MsSize + iu) * 3;
                    _multiScattering[k] = psi.R;
                    _multiScattering[k + 1] = psi.G;
                    _multiScattering[k + 2] = psi.B;
                }
            });
        }
    }
}
