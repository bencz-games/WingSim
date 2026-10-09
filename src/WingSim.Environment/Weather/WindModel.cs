using WingSim.Core.Mathematics;

namespace WingSim.Environment.Weather;

/// <summary>Wind at one altitude band: direction the wind blows FROM (true, radians) and speed (m/s).</summary>
public readonly record struct WindLayer(double AltitudeMsl, double FromDirection, double Speed);

/// <summary>
/// Layered wind: linear interpolation between layers in altitude, and a logarithmic boundary layer
/// below the 10 m reference height of the surface wind (roughness length z0).
/// </summary>
public sealed class WindModel
{
    private readonly List<WindLayer> _layers = [];

    /// <summary>Aerodynamic roughness length, m (0.03 = open terrain / airports).</summary>
    public double RoughnessLength { get; set; } = 0.03;

    public IReadOnlyList<WindLayer> Layers => _layers;

    public void SetLayers(IEnumerable<WindLayer> layers)
    {
        _layers.Clear();
        _layers.AddRange(layers.OrderBy(l => l.AltitudeMsl));
    }

    /// <summary>Wind velocity (air movement) in NED, m/s.</summary>
    public Vec3d VelocityNed(double altitudeMsl, double heightAboveGround)
    {
        if (_layers.Count == 0)
            return Vec3d.Zero;

        double from, speed;
        if (altitudeMsl <= _layers[0].AltitudeMsl)
        {
            (from, speed) = (_layers[0].FromDirection, _layers[0].Speed);
        }
        else if (altitudeMsl >= _layers[^1].AltitudeMsl)
        {
            (from, speed) = (_layers[^1].FromDirection, _layers[^1].Speed);
        }
        else
        {
            int i = 0;
            while (altitudeMsl > _layers[i + 1].AltitudeMsl)
                i++;
            var a = _layers[i];
            var b = _layers[i + 1];
            double t = (altitudeMsl - a.AltitudeMsl) / (b.AltitudeMsl - a.AltitudeMsl);
            from = a.FromDirection + MathUtil.WrapPi(b.FromDirection - a.FromDirection) * t;
            speed = MathUtil.Lerp(a.Speed, b.Speed, t);
        }

        if (heightAboveGround < 10.0)
        {
            double h = Math.Max(heightAboveGround, RoughnessLength * 1.01);
            speed *= Math.Log(h / RoughnessLength) / Math.Log(10.0 / RoughnessLength);
        }

        // Air moves towards (from + π).
        return new Vec3d(-Math.Cos(from) * speed, -Math.Sin(from) * speed, 0);
    }
}
