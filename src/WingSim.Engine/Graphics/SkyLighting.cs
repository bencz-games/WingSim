using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Celestial;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Turns the physical sky into GPU lighting, in photometric units: Sun, Moon and star directions from
/// the ephemerides; the sky-view tables (Rayleigh + multiple scattering, Mie without phase) from
/// <see cref="AtmosphericScattering"/>; extincted Sun/Moon illuminance; hemispheric ambient; the planar
/// shadow factor; the illuminant chromaticities for the white balance; the aerial-perspective
/// coefficients; and the analytic pre-exposure that keeps the HDR target in fp16 range. The aerosol load
/// follows <see cref="VisibilityM"/> (weather), through Koschmieder. Rebuilding the tables (~2 500 ray marches) runs on a worker thread whenever the Sun
/// moved ~0.1° or the camera altitude changed; the GPU keeps the previous table meanwhile.
/// </summary>
public sealed class SkyLighting : IDisposable
{
    /// <summary>Sky-view table size: azimuth from the Sun (0..π) × zenith angle (non-linear about the horizon).</summary>
    public const int LutWidth = 32, LutHeight = 64;

    /// <summary>
    /// Aerial-perspective slices in the sky texture after the sky tables (Atmosphere/Sky.hlsli: AerialSlices): slice k holds
    /// the in-scatter of the first <see cref="AerialFirstDistance"/>·2^k metres of every table direction.
    /// </summary>
    public const int AerialSlices = 11;

    /// <summary>Path length of the first aerial-perspective slice, m (Sky.hlsli: AerialFirstDistance); the last is 256 km.</summary>
    public const double AerialFirstDistance = 250;

    /// <summary>Texels per row of the sky texture: the Rayleigh and Mie tables, then the same pair per aerial slice.</summary>
    public const int TextureWidth = 2 * LutWidth * (1 + AerialSlices);

    /// <summary>Broadband albedo of the surroundings for the ground-bounce ambient (grass/asphalt, visible band).</summary>
    public const double GroundAlbedo = 0.12;

    // Moonlit sky: zenith radiance per lux of lunar illuminance (~0.03 sr⁻¹, the same ratio as daylight:
    // 5 kcd/m² for ~130 klux), with a Rayleigh-blue tint. A stand-in until the sky table is also
    // evaluated with the Moon as the source.
    private const double MoonSkyRadiancePerLux = 0.03;

    private volatile AtmosphericScattering _atmosphere = new();
    private double _requestVisibility = AtmosphericScattering.DefaultVisibility;
    private double _visibility = AtmosphericScattering.DefaultVisibility;
    private readonly (double X, double Y) _daylight;
    private readonly Texture2D _lut;
    private AtmosphereColumn? _refractionColumn;
    private AtmosphericRefraction? _refractionAir;
    private RefractionTable? _refraction;
    private readonly Thread _worker;
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _gate = new();
    private LutBuild _front = new(), _back = new();
    private bool _workerBusy, _resultReady, _initialised;
    private int _tableVersion;
    private double _requestElevation, _requestAltitude;
    private volatile bool _disposed;

    private static readonly Rgb MoonlightColor = Colorimetry.BlackbodyColor(4100);    // reflected sunlight, slightly reddened by regolith
    private static readonly Rgb NightSkyColor = Normalise(new Rgb(0.9, 1.0, 1.1));
    private static readonly Rgb MoonSkyColor = Normalise(new Rgb(0.45, 0.75, 1.5));

    public SkyLighting(GraphicsDevice device)
    {
        // Both tables side by side in one texture (Rayleigh left, Mie right): one texture slot in every effect.
        _lut = new Texture2D(device, TextureWidth, LutHeight, false, SurfaceFormat.HalfVector4);
        _daylight = DaylightChromaticity(_atmosphere);
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Sky tables", Priority = ThreadPriority.BelowNormal };
        _worker.Start();
    }

    /// <summary>The current atmosphere model (replaced when <see cref="VisibilityM"/> changes).</summary>
    public AtmosphericScattering Atmosphere => _atmosphere;

    /// <summary>
    /// Meteorological visibility at sea level, m (weather: <c>WeatherScenario.VisibilityM</c>, METAR). Sets the
    /// aerosol of the sky, the sun's extinction and the aerial perspective (Koschmieder: β_ext = 3.912 / V).
    /// A change rebuilds the atmosphere tables on the worker thread (~0.1 s); the old ones stay meanwhile.
    /// </summary>
    public double VisibilityM
    {
        get => _requestVisibility;
        set => _requestVisibility = Math.Clamp(double.IsFinite(value) ? value : AtmosphericScattering.DefaultVisibility, 1_000, 300_000);
    }

    /// <summary>
    /// Chromaticity of clear-noon daylight on a horizontal surface (sun at 60° plus sky, sea level): the
    /// white of a camera set to "daylight". With the model's D65 sun outside the atmosphere it lands at
    /// x ≈ 0.318, y ≈ 0.333 (≈ 6 100 K), between the 5 500 K of a camera's daylight preset and D65.
    /// </summary>
    public static (double X, double Y) DaylightChromaticity(AtmosphericScattering atmosphere)
    {
        ArgumentNullException.ThrowIfNull(atmosphere);
        double e = 60 * MathUtil.DegToRad;
        var sun = new Vec3d(Math.Cos(e), 0, Math.Sin(e));
        var global = atmosphere.SunTransmittance(0, sun) * (atmosphere.SunIlluminance * Math.Sin(e)) + atmosphere.SkyIrradiance(0, sun);
        return Colorimetry.Chromaticity(global);
    }

    /// <summary>Elevation of the Sun at the camera (refracted), rad.</summary>
    public double SunElevation { get; private set; }

    /// <summary>
    /// The air above the camera for the refraction of the sun, Moon and stars (the weather's column: the 4D field's, a
    /// METAR's with the standard lapse, or the standard day). A new column re-traces the table (<see cref="Refraction"/>).
    /// </summary>
    public AtmosphereColumn AirColumn { get; set; } = AtmosphereColumn.Standard;

    /// <summary>The refraction at the camera this frame (rebuilt when the column or the camera's height changes).</summary>
    public RefractionTable Refraction => _refraction ??= new RefractionTable(RefractionAir(), 0);

    private AtmosphericRefraction RefractionAir()
    {
        if (_refractionAir is null || !ReferenceEquals(_refractionColumn, AirColumn))
        {
            _refractionColumn = AirColumn;
            _refractionAir = AtmosphericRefraction.FromColumn(AirColumn);
            _refraction = null;
        }
        return _refractionAir;
    }

    // The table for the camera at altitudeMsl: re-traced when the column changes or the height by more than 1 % (20 m).
    private RefractionTable RefractionAt(double altitudeMsl)
    {
        var air = RefractionAir();
        if (_refraction is null || Math.Abs(_refraction.ObserverHeight - altitudeMsl) > Math.Max(20, 0.01 * altitudeMsl))
            _refraction = new RefractionTable(air, altitudeMsl);
        return _refraction;
    }

    /// <summary>
    /// Geoid undulation N near the camera, m (set by the game from the world's geoid): <see cref="RenderContext.CameraAltitude"/>
    /// is the height above mean sea level, the datum of the weather (cloud and fog heights) and of the atmosphere.
    /// </summary>
    public double GeoidUndulation { get; set; }

    /// <summary>The Moon at the camera (topocentric).</summary>
    public MoonState Moon { get; private set; }

    /// <summary>
    /// Computes this frame's sky for the camera in <paramref name="ctx"/> at <paramref name="utc"/> and
    /// writes every lighting value (already pre-exposed) into <paramref name="ctx"/>.
    /// </summary>
    public void Update(RenderContext ctx, DateTime utc, RenderSpace space)
    {
        // Camera on the Earth (render = east, up, south → ENU = (x, −z, y)).
        var cp = ctx.CameraPosition;
        var cameraEcef = space.Anchor.LocalToEcef(new Vec3d(cp.X, -cp.Z, cp.Y));
        var geo = Wgs84.EcefToGeodetic(cameraEcef);
        double altitudeMsl = geo.Height - GeoidUndulation;
        double altitude = Math.Max(altitudeMsl, 0);
        var up = new Vec3d(Math.Cos(geo.Latitude) * Math.Cos(geo.Longitude), Math.Cos(geo.Latitude) * Math.Sin(geo.Longitude), Math.Sin(geo.Latitude));

        // Ephemerides, refracted by the air above the camera (traced: from altitude the horizon is below the horizontal,
        // and the low sun is flattened by the refraction's change across its disc).
        var refraction = RefractionAt(altitudeMsl);
        var sunTrue = SunPosition.ComputeGeometric(utc, geo.Latitude, geo.Longitude);
        var sun = sunTrue with { Elevation = refraction.Apparent(sunTrue.Elevation) };
        SunElevation = sun.Elevation;
        var sunEcef = Wgs84.NedToEcef(geo.Latitude, geo.Longitude).Rotate(sun.DirectionNed);
        var sunTrueEcef = Wgs84.NedToEcef(geo.Latitude, geo.Longitude).Rotate(sunTrue.DirectionNed);
        var moon = MoonPosition.Compute(utc, cameraEcef, sunTrueEcef);
        Moon = moon;
        double moonGeometric = Math.Asin(Math.Clamp(Vec3d.Dot(moon.DirectionEcef, up), -1, 1));
        double moonElevation = refraction.Apparent(moonGeometric);
        ctx.SunDirection = Vector3.Normalize(space.DirectionToRender(sunEcef));
        ctx.MoonDirection = Vector3.Normalize(space.DirectionToRender(Lift(moon.DirectionEcef, up, moonElevation - moonGeometric)));
        ctx.SunDiscAspect = (float)refraction.DiscAspect(sunTrue.Elevation, Photometry.SunAngularRadius);
        WriteStarRefraction(ctx, refraction);
        var j2000ToEcef = Sidereal.J2000ToEcef(utc);
        var x = space.DirectionToRender(j2000ToEcef * Vec3d.UnitX);
        var y = space.DirectionToRender(j2000ToEcef * Vec3d.UnitY);
        var z = space.DirectionToRender(j2000ToEcef * Vec3d.UnitZ);
        ctx.CelestialToRender = new Matrix(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);

        UpdateTables(sun.Elevation, altitude);
        var atmosphere = _atmosphere;

        // Direct light after extinction (lux). The Sun's illuminance scales with 1/r².
        double au = SunPosition.DistanceAu(utc);
        double sunToa = Photometry.SolarIlluminance / (au * au);
        var sunUp = new Vec3d(Math.Cos(sun.Elevation), 0, Math.Sin(sun.Elevation));
        var sunLight = atmosphere.SunTransmittance(altitude, sunUp) * sunToa;
        var moonUp = new Vec3d(Math.Cos(moonElevation), 0, Math.Sin(moonElevation));
        var moonLight = atmosphere.SunTransmittance(altitude, moonUp) * MoonlightColor * moon.Illuminance;

        // Diffuse light: the table's sky irradiance (built for a nearby sun elevation), the moonlit sky
        // and the natural night-sky background. nightRadiance is the zenith value; the shaders and the
        // IBL brighten it towards the horizon (Photometry.NightSkyGradient), so its cosine-weighted mean
        // is NightSkyIrradianceFactor times larger (≈ 1.1e-3 lux on the ground on a moonless night).
        var skyIrradiance = _front.SkyIrradiancePerLux * sunToa;
        double moonSky = moonLight.Luminance * MoonSkyRadiancePerLux * MathUtil.Clamp01(Math.Sin(moonElevation) * 3);
        var nightRadiance = NightSkyColor * Photometry.NightSkyLuminance + MoonSkyColor * moonSky;
        var skyMean = skyIrradiance * (1 / Math.PI) + nightRadiance * Photometry.NightSkyIrradianceFactor;
        double sinSun = Math.Max(Math.Sin(sun.Elevation), 0), sinMoon = Math.Max(Math.Sin(moonElevation), 0);
        var horizontal = sunLight * sinSun + moonLight * sinMoon + skyMean * Math.PI;
        var groundRadiance = horizontal * (GroundAlbedo / Math.PI);

        // Analytic exposure: half sky, half mid-reflectance ground → EV100 → pre-exposure.
        double averageLuminance = 0.5 * skyMean.Luminance + 0.5 * 0.15 * horizontal.Luminance / Math.PI;
        double ev = Math.Clamp(Photometry.Ev100FromAverageLuminance(averageLuminance), Photometry.MinEv100, Photometry.MaxEv100);
        double p = Photometry.Exposure(ev);
        ctx.EstimatedEv100 = (float)ev;
        ctx.PreExposure = (float)p;

        ctx.SunColor = ToVector(sunLight * p);
        double sunSolidAngle = 2 * Math.PI * (1 - Math.Cos(Photometry.SunAngularRadius / au));
        ctx.SunAngularRadius = (float)(Photometry.SunAngularRadius / au);
        ctx.SunDiscRadiance = ToVector(sunLight * (p / sunSolidAngle));
        ctx.MoonColor = ToVector(moonLight * p);
        double moonSolidAngle = 2 * Math.PI * (1 - Math.Cos(moon.AngularRadius));
        double fullMoon = Photometry.MagnitudeToIlluminance(-12.73) * Math.Pow(MoonPosition.MeanDistanceKm / moon.DistanceKm, 2);
        ctx.MoonDiscRadiance = ToVector(MoonlightColor * (fullMoon / moonSolidAngle * p));
        ctx.MoonAngularRadius = (float)moon.AngularRadius;
        ctx.SkyAmbient = ToVector(skyMean * p);
        ctx.GroundAmbient = ToVector(groundRadiance * p);
        ctx.NightSkyRadiance = ToVector(nightRadiance * p);
        ctx.SkyLut = _lut;
        ctx.SkyTableRayleighData = _front.RayleighFloats;
        ctx.SkyTableMieData = _front.MieFloats;
        ctx.SkyTableVersion = _tableVersion;
        ctx.SkyRayleighScale = (float)(_front.ScaleRayleigh * sunToa * p);
        ctx.SkyMieScale = (float)(_front.ScaleMie * sunToa * p);
        ctx.SkyHorizonZenith = (float)AtmosphericScattering.HorizonZenithAngle(altitude);
        ctx.StarOpticalDepth = ToVector(atmosphere.ZenithOpticalDepth(altitude));
        ctx.CameraAltitude = (float)altitudeMsl;

        // Planar shadow: what is left of a horizontal lit surface without the direct sun.
        var sunOnGround = sunLight * (sinSun / Math.PI);
        ctx.ShadowFactor = new Vector3(
            (float)Ratio(skyMean.R, sunOnGround.R),
            (float)Ratio(skyMean.G, sunOnGround.G),
            (float)Ratio(skyMean.B, sunOnGround.B));

        // White balance inputs (the policy is the post chain's, PostSettings.WhiteBalance) and the incident
        // light the exposure meter reads (the GPU applies the cloud shadow at the camera to the direct part).
        ctx.SceneIlluminant = Colorimetry.Chromaticity(horizontal);
        ctx.DaylightIlluminant = _daylight;
        ctx.DirectHorizontalIlluminance = (float)(sunLight * sinSun + moonLight * sinMoon).Luminance;
        ctx.DiffuseHorizontalIlluminance = (float)(skyMean * Math.PI).Luminance;

        // Aerial perspective from the same aerosol and air as the sky (Common.fxh ApplyAtmosphere).
        ctx.FogDensity = (float)atmosphere.MieExtinctionSeaLevel;
        ctx.FogHeight = (float)AtmosphericScattering.MieHeight;
    }

    private static double Ratio(double ambient, double direct) => ambient + direct > 1e-30 ? ambient / (ambient + direct) : 1;

    // A unit direction raised towards the zenith by angle (refraction keeps the azimuth).
    private static Vec3d Lift(Vec3d direction, Vec3d up, double angle)
    {
        double sinE = Math.Clamp(Vec3d.Dot(direction, up), -1, 1);
        double e = Math.Asin(sinE), cosE = Math.Cos(e);
        if (cosE < 1e-9)
            return direction;
        var horizontal = (direction - up * sinE) * (1 / cosE);
        double raised = e + angle;
        return horizontal * Math.Cos(raised) + up * Math.Sin(raised);
    }

    /// <summary>
    /// The refraction of the stars for Celestial.fx (<see cref="RenderContext.StarRefraction"/>): R at true elevations
    /// e_k = e_h + (90° − e_h)·(k/31)³ from the true horizon e_h, 32 samples in eight float4.
    /// </summary>
    private static void WriteStarRefraction(RenderContext ctx, RefractionTable table)
    {
        double eh = table.TrueHorizon;
        var values = ctx.StarRefraction;
        for (int k = 0; k < 32; k++)
        {
            double t = k / 31.0;
            double e = eh + (Math.PI / 2 - eh) * t * t * t;
            float r = (float)(table.Apparent(e) - e);
            ref var v = ref values[k >> 2];
            switch (k & 3)
            {
                case 0: v.X = r; break;
                case 1: v.Y = r; break;
                case 2: v.Z = r; break;
                default: v.W = r; break;
            }
        }
        ctx.StarRefractionHorizon = (float)eh;
    }

    private void UpdateTables(double sunElevation, double altitude)
    {
        if (!_initialised)
        {
            if (_requestVisibility != _visibility)
            {
                _atmosphere = new AtmosphericScattering(AtmosphericScattering.MieScatteringForVisibility(_requestVisibility));
                _visibility = _requestVisibility;
            }
            Build(_front, sunElevation, altitude);
            Upload(_front);
            _initialised = true;
            return;
        }

        lock (_gate)
        {
            if (_resultReady)
            {
                (_front, _back) = (_back, _front);
                _resultReady = false;
                Upload(_front);
            }
            bool changed = Math.Abs(sunElevation - _front.SunElevation) > 0.1 * MathUtil.DegToRad
                           || Math.Abs(altitude - _front.Altitude) > Math.Max(100, 0.03 * _front.Altitude)
                           || _requestVisibility != _visibility;
            if (changed && !_workerBusy)
            {
                _requestElevation = sunElevation;
                _requestAltitude = altitude;
                _workerBusy = true;
                _wake.Set();
            }
        }
    }

    private void WorkerLoop()
    {
        while (true)
        {
            _wake.WaitOne();
            if (_disposed)
                return;
            double elevation, altitude, visibility;
            lock (_gate)
            {
                elevation = _requestElevation;
                altitude = _requestAltitude;
                visibility = _requestVisibility;
            }
            bool newAtmosphere;
            lock (_gate)
                newAtmosphere = visibility != _visibility;
            if (newAtmosphere)
            {
                // New aerosol load: new transmittance and multiple-scattering tables, then the sky table.
                _atmosphere = new AtmosphericScattering(AtmosphericScattering.MieScatteringForVisibility(visibility));
            }
            Build(_back, elevation, altitude);
            lock (_gate)
            {
                _visibility = visibility;
                _resultReady = true;
                _workerBusy = false;
            }
        }
    }

    private void Build(LutBuild target, double sunElevation, double altitude)
    {
        var atmosphere = _atmosphere;
        var sun = new Vec3d(Math.Cos(sunElevation), 0, Math.Sin(sunElevation));
        double horizon = AtmosphericScattering.HorizonZenithAngle(altitude);
        var rayleigh = target.RayleighValues;
        var mie = target.MieValues;
        double maxR = 1e-30, maxM = 1e-30;
        Span<double> distances = stackalloc double[AerialSlices];
        for (int k = 0; k < AerialSlices; k++)
            distances[k] = AerialFirstDistance * Math.Pow(2, k);
        Span<Rgb> aerialR = stackalloc Rgb[AerialSlices];
        Span<Rgb> aerialM = stackalloc Rgb[AerialSlices];
        for (int row = 0; row < LutHeight; row++)
        {
            double theta = ZenithAngle(row / (double)(LutHeight - 1), horizon);
            for (int col = 0; col < LutWidth; col++)
            {
                double phi = col / (double)(LutWidth - 1) * Math.PI;
                var view = new Vec3d(Math.Sin(theta) * Math.Cos(phi), Math.Sin(theta) * Math.Sin(phi), Math.Cos(theta));
                atmosphere.SkyRadianceSplit(altitude, view, sun, out var r, out var m);
                int i = row * LutWidth + col;
                rayleigh[i] = r;
                mie[i] = m;
                atmosphere.AerialPerspectiveSplit(altitude, view, sun, distances, aerialR, aerialM);
                for (int k = 0; k < AerialSlices; k++)
                {
                    target.AerialRayleigh[k * rayleigh.Length + i] = aerialR[k];
                    target.AerialMie[k * rayleigh.Length + i] = aerialM[k];
                }
                maxR = Math.Max(maxR, r.Max);
                maxM = Math.Max(maxM, m.Max);
            }
        }
        // Normalise so the fp16 texture keeps full precision from twilight to noon.
        for (int i = 0; i < rayleigh.Length; i++)
        {
            var r = rayleigh[i] * (1 / maxR);
            var m = mie[i] * (1 / maxM);
            int row = i / LutWidth, col = i - row * LutWidth;
            target.Combined[row * TextureWidth + col] = new HalfVector4((float)r.R, (float)r.G, (float)r.B, 1f);
            target.Combined[row * TextureWidth + LutWidth + col] = new HalfVector4((float)m.R, (float)m.G, (float)m.B, 1f);
            // The aerial slices, in the same units (a path's in-scatter never exceeds the whole ray's).
            for (int k = 0; k < AerialSlices; k++)
            {
                var ar = target.AerialRayleigh[k * rayleigh.Length + i] * (1 / maxR);
                var am = target.AerialMie[k * rayleigh.Length + i] * (1 / maxM);
                int x = 2 * LutWidth * (1 + k) + col;
                target.Combined[row * TextureWidth + x] = new HalfVector4((float)ar.R, (float)ar.G, (float)ar.B, 1f);
                target.Combined[row * TextureWidth + LutWidth + x] = new HalfVector4((float)am.R, (float)am.G, (float)am.B, 1f);
            }
            target.RayleighFloats[i * 3] = (float)r.R;
            target.RayleighFloats[i * 3 + 1] = (float)r.G;
            target.RayleighFloats[i * 3 + 2] = (float)r.B;
            target.MieFloats[i * 3] = (float)m.R;
            target.MieFloats[i * 3 + 1] = (float)m.G;
            target.MieFloats[i * 3 + 2] = (float)m.B;
        }
        target.ScaleRayleigh = maxR;
        target.ScaleMie = maxM;
        target.SkyIrradiancePerLux = atmosphere.SkyIrradiance(altitude, sun) * (1 / atmosphere.SunIlluminance);
        target.SunElevation = sunElevation;
        target.Altitude = altitude;
    }

    /// <summary>Inverse of the shader's v mapping (Atmosphere/Sky.hlsli, SkyLutTexel): dense rows near the horizon.</summary>
    public static double ZenithAngle(double v, double horizonZenith) =>
        v < 0.5
            ? horizonZenith * (1 - (1 - 2 * v) * (1 - 2 * v))
            : horizonZenith + (Math.PI - horizonZenith) * (2 * v - 1) * (2 * v - 1);

    private void Upload(LutBuild build)
    {
        _lut.SetData(build.Combined);
        _tableVersion++;
    }

    private static Vector3 ToVector(Rgb c) => new((float)c.R, (float)c.G, (float)c.B);

    private static Rgb Normalise(Rgb c) => c * (1 / c.Luminance);

    public void Dispose()
    {
        _disposed = true;
        _wake.Set();
        _worker.Join(2000);
        _wake.Dispose();
        _lut.Dispose();
    }

    /// <summary>One generation of the sky tables plus the scalars derived with them.</summary>
    private sealed class LutBuild
    {
        // Upload layout: each row holds the Rayleigh table's row then the Mie table's (2 · LutWidth texels), then the same
        // pair for every aerial-perspective slice (TextureWidth texels).
        public readonly HalfVector4[] Combined = new HalfVector4[TextureWidth * LutHeight];
        public readonly Rgb[] AerialRayleigh = new Rgb[AerialSlices * LutWidth * LutHeight];
        public readonly Rgb[] AerialMie = new Rgb[AerialSlices * LutWidth * LutHeight];
        public readonly Rgb[] RayleighValues = new Rgb[LutWidth * LutHeight];
        public readonly Rgb[] MieValues = new Rgb[LutWidth * LutHeight];

        // CPU copies of the uploaded (normalised) tables, RGB triplets, for the IBL's SH projection.
        public readonly float[] RayleighFloats = new float[LutWidth * LutHeight * 3];
        public readonly float[] MieFloats = new float[LutWidth * LutHeight * 3];
        public double ScaleRayleigh, ScaleMie, SunElevation, Altitude;
        public Rgb SkyIrradiancePerLux;
    }
}
