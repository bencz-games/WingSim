using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Clouds;
using WingSim.Environment.Celestial;
using WingSim.Environment.Weather;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// The probe's environment with the cloud layers in front of the clear sky and ground, for the diffuse spherical
/// harmonics: the CPU twin of <c>CloudColumnEnvironment</c> (<c>Atmosphere/CloudColumn.hlsli</c>), which builds the
/// specular environment from the same column transport (research 14 N1 §3.2). Along a direction the layers are met
/// front to back; each shows its cloudy part with the light the column solution says leaves it (the base's
/// downward-emergent light looking up, the top's upward-emergent light looking down, F/π), at the local coverage where
/// the direction meets the layer, through the haze in front of it, and lets its direct transmittance of what lies
/// behind through. The fluxes are the probe's own column (<see cref="CloudColumn.Solve"/>); the specular map reads the
/// GPU map at each meeting point. One model: no standard overcast sky blended in, no fixed base transmittance.
/// </summary>
public sealed class CloudColumnRadianceField : IRadianceField
{
    private readonly ColumnFluxes[] _fluxes = new ColumnFluxes[CloudColumnTransport.MaxLayers];
    private CloudLayers? _layers;
    private int _count;

    /// <summary>The clear environment behind the clouds (its <see cref="SkyRadianceField.Select"/> is changed while evaluating).</summary>
    public SkyRadianceField? Clear { get; set; }

    /// <summary>Which part of the environment <see cref="Radiance"/> returns: the sky with the clouds and the haze, or the ground they let through.</summary>
    public SkyRadianceField.Part Select { get; set; }

    /// <summary>Probe altitude, m MSL.</summary>
    public double Altitude { get; set; }

    /// <summary>The probe's weather-space horizontal position: east and north, m.</summary>
    public double East { get; set; }

    /// <inheritdoc cref="East"/>
    public double North { get; set; }

    /// <summary>
    /// The clear diffuse field's mean radiance, (clear sky E_diffuse / π + clear ground) / 2 (the shaders'
    /// <c>HazeClearAmbient</c>): the diffusely lit part of the clear haze's in-scatter, (1 − T) times it, is replaced by
    /// <see cref="HazeAmbient"/> (Sky.hlsli <c>RelitInScatter</c>).
    /// </summary>
    public Rgb HazeClearAmbient { get; set; }

    /// <summary>
    /// The diffuse field at the probe, (sky E / π + ground) / 2: under a deck, what its base sends down and the dark ground
    /// under it (the shaders' <c>(SkyAmbient + GroundAmbient) / 2</c>).
    /// </summary>
    public Rgb HazeAmbient { get; set; }

    /// <summary>Simulation time the layers' fields have drifted to, s.</summary>
    public double Time { get; set; }

    /// <summary>Whether any volumetric layer is set (without one the field is the clear environment).</summary>
    public bool HasLayers => _count > 0;

    /// <summary>
    /// Takes the layers and the probe column's solution (<paramref name="fluxes"/>, top down, as
    /// <see cref="CloudColumn.Solve"/> fills it); null or no layers: the clear environment.
    /// </summary>
    public void SetColumn(CloudLayers? layers, ReadOnlySpan<ColumnFluxes> fluxes)
    {
        _layers = layers;
        _count = layers is null ? 0 : Math.Min(layers.Volumetric.Length, fluxes.Length);
        fluxes[.._count].CopyTo(_fluxes);
    }

    /// <inheritdoc />
    public Rgb Radiance(Vec3d direction)
    {
        var clear = Clear ?? throw new InvalidOperationException("No clear environment.");
        var previous = clear.Select;
        try
        {
            clear.Select = Select;
            var behind = clear.Radiance(direction);
            if (_count == 0 || _layers is not { } layers)
                return behind;
            var clouds = Clouds(layers, clear, direction, out double transmittance, out var nearClear);
            if (Select != SkyRadianceField.Part.SkyAndHaze)
                return behind * transmittance;
            var far = behind - nearClear;
            return clouds + new Rgb(Math.Max(far.R, 0), Math.Max(far.G, 0), Math.Max(far.B, 0)) * transmittance;
        }
        finally
        {
            clear.Select = previous;
        }
    }

    // The layers along `d`, front to back (CloudColumnEnvironment): their radiance with the haze in front, what is left of
    // the background, and the clear in-scatter in front of the first layer that the background holds (the haze there is
    // relit for the whole direction, gaps included).
    private Rgb Clouds(CloudLayers layers, SkyRadianceField clear, Vec3d d, out double transmittance, out Rgb nearClear)
    {
        transmittance = 1;
        nearClear = default;
        bool first = true;
        var radiance = default(Rgb);
        var volumetric = layers.Volumetric;
        bool up = d.Y >= 0;
        double mu = Math.Max(Math.Abs(d.Y), 0.05);
        const double g = CloudColumnTransport.DropletAsymmetry;
        for (int m = 0; m < _count; m++)
        {
            int k = up ? m : _count - 1 - m;          // volumetric index (ascending altitude)
            var layer = volumetric[k];
            var f = _fluxes[_count - 1 - k];           // the column runs top down
            bool inside = Altitude >= layer.BaseMsl && Altitude <= layer.TopMsl;
            if (!inside && (up ? layer.TopMsl < Altitude : layer.BaseMsl > Altitude))
                continue;
            double t = inside ? 0 : SphereDistance(d, Altitude, up ? layer.BaseMsl : layer.TopMsl);
            if (t < 0)
                continue;
            double c = layers.LocalCoverage(k, East + d.X * t, North - d.Z * t, Time);
            if (!inside)
                c = SlantCoverage(c, layer.Thickness, CloudSize(layer.Type), Math.Abs(d.Y));
            Rgb cloud;
            if (inside)
            {
                double h = Math.Clamp((Altitude - layer.BaseMsl) / layer.Thickness, 0, 1);
                var fluxDown = f.DownBaseCloud + (f.DownTop - f.DownBaseCloud) * h;
                var fluxUp = f.UpBase + (f.UpTopCloud - f.UpBase) * h;
                cloud = (fluxDown * (1 + d.Y) + fluxUp * (1 - d.Y)) * (0.5 / Math.PI);
            }
            else
            {
                cloud = (up ? f.DownBaseCloud : f.UpTopCloud) * (1 / Math.PI);
            }
            double direct = Math.Exp(-(1 - g * g) * layers.VerticalOpticalDepth(k) / mu);
            // The haze between the probe and the cloud, as the clear environment's (exponential aerosol, sky colour)
            // relit like the shaders' RelitInScatter: its sky-lit part by the diffuse light at the probe, its sun-lit part
            // as far as the beam reaches (under the layer: what the column lets through it).
            double beam = up ? f.BeamTransmittanceAbove * (1 - c + c * direct) : f.BeamTransmittanceAbove;
            double haze = clear.HazeTransmittance(d, t);
            var flat = new Vec3d(d.X, Math.Max(d.Y, -0.02), d.Z).Normalized();
            var inScatter = clear.Sky(flat) * (1 - haze);
            var skyLit = HazeClearAmbient * (1 - haze);
            skyLit = new Rgb(Math.Min(skyLit.R, inScatter.R), Math.Min(skyLit.G, inScatter.G), Math.Min(skyLit.B, inScatter.B));
            if (first)
            {
                // In front of the first layer: lit by the sun as far as it reaches the probe (the GPU environment uses the
                // cloud shadow at the camera; here the probe column's own share, its coverage at the probe).
                first = false;
                nearClear = inScatter;
                double probeCoverage = up && !inside ? layers.LocalCoverage(k, East, North, Time) : c;
                double probeBeam = up ? f.BeamTransmittanceAbove * (1 - probeCoverage + probeCoverage * direct) : f.BeamTransmittanceAbove;
                radiance += (inScatter - skyLit) * probeBeam + HazeAmbient * (1 - haze);
                cloud *= haze;
            }
            else
            {
                cloud = cloud * haze + (inScatter - skyLit) * beam + HazeAmbient * (1 - haze);
            }
            radiance += cloud * (transmittance * c);
            transmittance *= 1 - c + c * direct;
        }
        return radiance;
    }

    /// <summary>
    /// Size of one cloud element of a genus, m: a quarter of its shape-noise tile (<see cref="CloudTypeProfile.ShapeScale"/>
    /// holds about four cloud cells).
    /// </summary>
    public static double CloudSize(CloudType type) => CloudLayers.Profile(type).ShapeScale / 4;

    /// <summary>
    /// The share of a slant view a broken layer hides (<c>ColumnSlantCoverage</c>): a ray at cosine <paramref name="mu"/>
    /// from the vertical crosses 1 + H·tan θ / ℓ cloud elements and sees through only where all of them leave a gap.
    /// </summary>
    public static double SlantCoverage(double coverage, double thickness, double size, double mu)
    {
        double across = thickness * Math.Sqrt(Math.Max(1 - mu * mu, 0)) / Math.Max(mu, 1e-3);
        return 1 - Math.Pow(Math.Clamp(1 - coverage, 0, 1), 1 + across / Math.Max(size, 1));
    }

    // Distance along unit d from the probe at altitude h0 to the sphere of altitude h (near root ahead), or −1.
    private static double SphereDistance(Vec3d d, double h0, double h)
    {
        const double R = 6_360_000;
        double r0 = R + h0, r = R + h;
        double b = d.Y * r0;
        double c = (h0 - h) * (r0 + r);
        double disc = b * b - c;
        if (disc < 0)
            return -1;
        double s = Math.Sqrt(disc);
        double t0 = -b - s, t1 = -b + s;
        return t0 > 0 ? t0 : t1 > 0 ? t1 : -1;
    }
}
