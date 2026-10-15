using WingSim.Environment.Atmosphere;

namespace WingSim.Environment.Weather.Field;

/// <summary>
/// A column part way between two field columns: the render column's transition when the weather field or its METAR
/// analysis is replaced (the physics blends in its own <see cref="FieldColumnCache"/>). Temperature, dew point and wind
/// are interpolated linearly at the union of both columns' node heights, the pressure anchor in ln p.
/// </summary>
public static class FieldColumnBlend
{
    /// <summary>The atmosphere and wind <paramref name="f"/> of the way from <paramref name="from"/> to <paramref name="to"/> (0–1).</summary>
    public static (AtmosphereColumn Atmosphere, WindProfile Wind) Blend(FieldColumn from, FieldColumn to, double f)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        f = Math.Clamp(f, 0, 1);
        if (f <= 0)
            return (from.Atmosphere, from.Wind);
        if (f >= 1)
            return (to.Atmosphere, to.Wind);

        var heights = new SortedSet<double>();
        foreach (double h in from.NodeHeights)
            heights.Add(Math.Round(h, 1));
        foreach (double h in to.NodeHeights)
            heights.Add(Math.Round(h, 1));
        var levels = new List<AtmosphereLevel>(heights.Count);
        var layers = new List<WindLayer>(heights.Count);
        double last = double.NegativeInfinity;
        foreach (double h in heights)
        {
            if (h - last < 5)
                continue;
            last = h;
            var a = from.Atmosphere.Sample(h);
            var b = to.Atmosphere.Sample(h);
            double t = a.Temperature + (b.Temperature - a.Temperature) * f;
            double td = a.VaporPressure > 0 && b.VaporPressure > 0 ? Math.Min(a.DewPoint + (b.DewPoint - a.DewPoint) * f, t) : double.NaN;
            levels.Add(new AtmosphereLevel(h, t, td));
            var wa = from.Wind.VelocityNed(h, 10_000);
            var wb = to.Wind.VelocityNed(h, 10_000);
            double north = wa.X + (wb.X - wa.X) * f, east = wa.Y + (wb.Y - wa.Y) * f;
            layers.Add(new WindLayer(h, WindProfile.FromDirectionOf(north, east), Math.Sqrt(north * north + east * east)));
        }
        double h0 = levels[0].AltitudeMsl;
        double p = Math.Exp(Math.Log(from.Atmosphere.Pressure(h0)) * (1 - f) + Math.Log(to.Atmosphere.Pressure(h0)) * f);
        var atmosphere = AtmosphereColumn.FromLevels(levels, PressureAnchor.AtStation(h0, p));

        SurfaceWind? surface = null;
        if (from.Wind.Surface is { } sa && to.Wind.Surface is { } sb)
        {
            var (na, ea) = new WindLayer(0, sa.FromDirection, sa.Speed).Components;
            var (nb, eb) = new WindLayer(0, sb.FromDirection, sb.Speed).Components;
            double north = na + (nb - na) * f, east = ea + (eb - ea) * f;
            surface = new SurfaceWind(WindProfile.FromDirectionOf(north, east), Math.Sqrt(north * north + east * east),
                sa.GustSpeed + (sb.GustSpeed - sa.GustSpeed) * f);
        }
        var bl = to.Wind.BoundaryLayer with
        {
            Height = from.Wind.BoundaryLayer.Height + (to.Wind.BoundaryLayer.Height - from.Wind.BoundaryLayer.Height) * f,
        };
        return (atmosphere, new WindProfile(layers, bl, surface ?? (f < 0.5 ? from.Wind.Surface : to.Wind.Surface)));
    }
}
