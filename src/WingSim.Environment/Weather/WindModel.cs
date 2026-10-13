using WingSim.Core.Mathematics;

namespace WingSim.Environment.Weather;

/// <summary>
/// Mutable front end to the immutable <see cref="WindProfile"/>: winds aloft (layers), an optional METAR
/// surface wind and the boundary-layer parameters. Each change rebuilds the profile (off the hot path) and
/// bumps <see cref="Version"/> so the <see cref="WeatherSystem"/> can publish a new snapshot at the next step
/// boundary. <see cref="VelocityNed"/> never allocates.
/// </summary>
public sealed class WindModel
{
    private WindLayer[] _layers = [];
    private SurfaceWind? _surface;
    private BoundaryLayer _boundaryLayer = BoundaryLayer.Default;

    /// <summary>Current immutable profile.</summary>
    public WindProfile Profile { get; private set; } = WindProfile.Calm;

    /// <summary>Incremented on every change.</summary>
    public long Version { get; private set; }

    /// <summary>Aerodynamic roughness length, m (0.03 = open terrain / airports).</summary>
    public double RoughnessLength
    {
        get => _boundaryLayer.RoughnessLength;
        set => BoundaryLayer = _boundaryLayer with { RoughnessLength = value };
    }

    /// <summary>Boundary-layer parameters (depth, stability, Ekman turning, profile law).</summary>
    public BoundaryLayer BoundaryLayer
    {
        get => _boundaryLayer;
        set
        {
            _boundaryLayer = value;
            Rebuild();
        }
    }

    /// <summary>METAR surface wind (null = derive it from the winds aloft).</summary>
    public SurfaceWind? Surface
    {
        get => _surface;
        set
        {
            _surface = value;
            Rebuild();
        }
    }

    /// <summary>Current winds aloft.</summary>
    public IReadOnlyList<WindLayer> Layers => _layers;

    /// <summary>Replaces the winds aloft and rebuilds the profile.</summary>
    public void SetLayers(IEnumerable<WindLayer> layers)
    {
        _layers = [.. layers];
        Rebuild();
    }

    /// <summary>Replaces everything with an existing profile.</summary>
    public void SetProfile(WindProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Profile = profile;
        _layers = [.. profile.Layers];
        _surface = profile.Surface;
        _boundaryLayer = profile.BoundaryLayer;
        Version++;
    }

    /// <summary>Mean wind velocity (air movement) in NED, m/s.</summary>
    public Vec3d VelocityNed(double altitudeMsl, double heightAboveGround) => Profile.VelocityNed(altitudeMsl, heightAboveGround);

    private void Rebuild()
    {
        Profile = new WindProfile(_layers, _boundaryLayer, _surface);
        Version++;
    }
}
