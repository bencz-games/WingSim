using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;
using WingSim.Core.Mathematics;
using WingSim.Environment.Celestial;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Turns the physical atmosphere model into GPU lighting: a small HDR sky radiance table
/// (relative azimuth × elevation) shared by the sky and the aerial perspective, the sun colour after
/// atmospheric extinction, hemispheric ambient terms and an eye-adaptation exposure.
/// The table is refreshed only when the sun or the camera altitude changed noticeably.
/// </summary>
public sealed class SkyLighting : IDisposable
{
    public const int Columns = 8;   // relative azimuth 0..π
    public const int Rows = 16;     // s = sqrt((elevation + 10°) / 100°)

    private readonly AtmosphericScattering _atmosphere = new();
    private readonly Texture2D _lut;
    private readonly HalfVector4[] _data = new HalfVector4[Columns * Rows];
    private double _lastElevation = double.NaN, _lastAltitude = double.NaN;
    private double _exposure = 1.0;
    private Vector3 _sunColor, _skyAmbient, _groundAmbient;

    public SkyLighting(GraphicsDevice device)
    {
        _lut = new Texture2D(device, Columns, Rows, false, SurfaceFormat.HalfVector4);
    }

    public Texture2D Lut => _lut;
    public AtmosphericScattering Atmosphere => _atmosphere;

    /// <summary>Exposure compensation applied on top of eye adaptation (EV-like multiplier).</summary>
    public double ExposureBias { get; set; } = 1.0;

    /// <summary>Night sky radiance floor (airglow, starlight) and a hint of moonlight.</summary>
    public Vector3 NightAmbient { get; set; } = new(0.0012f, 0.0016f, 0.0028f);

    public void Update(RenderContext ctx, Vector3 sunDirection, double cameraAltitude, double dt)
    {
        double elevation = Math.Asin(Math.Clamp(sunDirection.Y, -1f, 1f));
        bool changed = double.IsNaN(_lastElevation)
                       || Math.Abs(elevation - _lastElevation) > 0.15 * MathUtil.DegToRad
                       || Math.Abs(cameraAltitude - _lastAltitude) > Math.Max(150, cameraAltitude * 0.05);
        if (changed)
        {
            Rebuild(elevation, cameraAltitude);
            _lastElevation = elevation;
            _lastAltitude = cameraAltitude;
        }

        // Eye adaptation: aim the scene "key" (ambient + sun on a horizontal surface) at mid-grey.
        double key = Luminance(_skyAmbient) + 0.15 * Luminance(_sunColor) * Math.Max(0, Math.Sin(elevation)) + 1e-4;
        double target = Math.Clamp(0.55 / key, 0.5, 60) * ExposureBias;
        _exposure = MathUtil.FirstOrderLag(_exposure, target, 1.5, dt > 0 ? dt : 1.0);

        ctx.SunDirection = sunDirection;
        ctx.SunColor = _sunColor;
        ctx.SkyAmbient = _skyAmbient + NightAmbient;
        ctx.GroundAmbient = _groundAmbient + NightAmbient * 0.3f;
        ctx.Exposure = (float)_exposure;
        ctx.SkyLut = _lut;
        ctx.CameraAltitude = (float)cameraAltitude;
        ctx.NightFactor = (float)MathUtil.SmoothStep(-4 * MathUtil.DegToRad, -14 * MathUtil.DegToRad, elevation);
    }

    private void Rebuild(double sunElevation, double altitude)
    {
        var sunUp = new Vec3d(Math.Cos(sunElevation), 0, Math.Sin(sunElevation));
        var ambient = default(Rgb);
        double weight = 0;
        for (int r = 0; r < Rows; r++)
        {
            double s = r / (double)(Rows - 1);
            double e = (100 * s * s - 10) * MathUtil.DegToRad;
            for (int c = 0; c < Columns; c++)
            {
                double phi = c / (double)(Columns - 1) * Math.PI;
                var view = new Vec3d(Math.Cos(e) * Math.Cos(phi), Math.Cos(e) * Math.Sin(phi), Math.Sin(e));
                var L = _atmosphere.SkyRadiance(altitude, view, sunUp);
                _data[r * Columns + c] = new HalfVector4((float)L.R, (float)L.G, (float)L.B, 1f);
                if (e > 0)
                {
                    double w = Math.Sin(e) * Math.Cos(e); // cosine-weighted hemisphere
                    ambient += L * w;
                    weight += w;
                }
            }
        }
        _lut.SetData(_data);

        var sky = weight > 0 ? ambient * (1.0 / weight) : default;
        var sun = _atmosphere.SunTransmittance(altitude, sunUp) * _atmosphere.SunIntensity;
        _sunColor = ToVector(sun);
        _skyAmbient = ToVector(sky);
        // Light bounced off a ~15 % albedo ground (sun on a horizontal surface + sky).
        double sunOnGround = Math.Max(0, Math.Sin(sunElevation)) / Math.PI;
        _groundAmbient = ToVector(sun * (0.15 * sunOnGround) + sky * 0.15);
    }

    private static Vector3 ToVector(Rgb c) => new((float)c.R, (float)c.G, (float)c.B);
    private static double Luminance(Vector3 c) => 0.2126 * c.X + 0.7152 * c.Y + 0.0722 * c.Z;

    public void Dispose() => _lut.Dispose();
}
