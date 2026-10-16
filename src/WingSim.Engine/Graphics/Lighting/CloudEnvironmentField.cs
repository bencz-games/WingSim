using WingSim.Core.Mathematics;
using WingSim.Environment.Celestial;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// What the cloud layers change in the probe's environment, for the diffuse spherical harmonics. The
/// specular map gets the clouds from the GPU (CloudRenderer.EnvironmentClouds); reading that map back for
/// the SH stalls the pipeline (a GetData submits and waits for the frame; ~10 ms per update when measured with the
/// OpenGL backend), so the diffuse part uses the layers analytically
/// instead: a direction that meets the nearest layer below the probe sees its sunlit top, one that meets
/// the nearest layer above sees its base, each with the layer's coverage. A thick cumulus deck reflects about
/// 80 % of the light falling on it and transmits about 20 % (albedo of optically thick water cloud), spread
/// diffusely; the change along a direction is <c>c·(L_cloud − E)</c> over the clear environment E, projected
/// separately for the sky part and the ground part the clouds hide. A white deck below brightens an
/// aircraft's belly, an overcast above greys its top.
/// </summary>
public sealed class CloudEnvironmentField : IRadianceField
{
    private const int MaxLayers = 8;
    private readonly double[] _base = new double[MaxLayers], _top = new double[MaxLayers], _coverage = new double[MaxLayers];
    private int _count;

    /// <summary>Reflectance of a thick cloud top (diffuse), and transmittance of its base.</summary>
    public const double TopAlbedo = 0.8, BaseTransmittance = 0.2;

    /// <summary>The clear environment the clouds sit in (its <see cref="SkyRadianceField.Select"/> is changed while projecting).</summary>
    public SkyRadianceField? Clear { get; set; }

    /// <summary>Probe altitude, m MSL.</summary>
    public double Altitude { get; set; }

    /// <summary>Direct sun illuminance on a horizontal surface above the clouds (same units as the clear field).</summary>
    public Rgb SunOnHorizontal { get; set; }

    /// <summary>Sky irradiance on a horizontal surface divided by π (the mean sky radiance, same units).</summary>
    public Rgb SkyMeanRadiance { get; set; }

    /// <summary>Which part of the change to return (same meaning as for the clear field).</summary>
    public SkyRadianceField.Part Select { get; set; }

    public bool HasLayers => _count > 0;

    public void ClearLayers() => _count = 0;

    /// <summary>Adds a volumetric layer (m MSL, coverage 0–1); at most eight are kept.</summary>
    public void AddLayer(double baseMsl, double topMsl, double coverage)
    {
        if (_count >= MaxLayers || coverage <= 0)
            return;
        _base[_count] = baseMsl;
        _top[_count] = topMsl;
        _coverage[_count] = Math.Clamp(coverage, 0, 1);
        _count++;
    }

    public Rgb Radiance(Vec3d direction)
    {
        if (_count == 0 || Clear is null)
            return default;
        // The nearest layer the direction meets: below the probe for downward rays, above it for upward ones.
        double coverage = 0;
        bool top = false;
        double best = double.MaxValue;
        for (int i = 0; i < _count; i++)
        {
            if (direction.Y < 0 && _top[i] < Altitude && Altitude - _top[i] < best)
            {
                best = Altitude - _top[i];
                coverage = _coverage[i];
                top = true;
            }
            else if (direction.Y > 0 && _base[i] > Altitude && _base[i] - Altitude < best)
            {
                best = _base[i] - Altitude;
                coverage = _coverage[i];
                top = false;
            }
        }
        if (coverage <= 0)
            return default;
        var previous = Clear.Select;
        Clear.Select = Select;
        var clear = Clear.Radiance(direction);
        Clear.Select = previous;
        var change = clear * -coverage;
        if (Select == SkyRadianceField.Part.SkyAndHaze)
        {
            var incident = SunOnHorizontal * (1 / Math.PI) + SkyMeanRadiance;
            change += incident * ((top ? TopAlbedo : BaseTransmittance) * coverage);
        }
        return change;
    }
}
