using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather.Metar;

namespace WingSim.Environment.Weather.Field;

/// <summary>
/// The weather field's column at one point and time (research 14 B1 §3.1/§3.3): an <see cref="AtmosphereColumn"/> and a
/// <see cref="WindProfile"/> built from the model's levels above its ground, the 2 m and 10 m values and the boundary
/// layer below them, and the METAR analysis increments near the stations. Immutable.
/// </summary>
/// <remarks>
/// <para><b>Height coordinate.</b> Heights of the column (its levels, its wind layers, <see cref="GroundHeight"/>) are
/// "US-1976 geometric" heights: <see cref="StandardAtmosphere.GeopotentialToGeometric"/> of the model's geopotential.
/// The column's hydrostatics are then exactly the model's (dΦ = −R_d T_v d ln p in geopotential); sample it at
/// <see cref="Geopotential.ToStandardGeometric"/> of the true geometric height above MSL.</para>
/// <para><b>Below the first isobaric level above the ground</b> the temperature and humidity come from 2 m, the
/// pressure is anchored at the model's surface pressure on its orography, and the wind follows the
/// <see cref="BoundaryLayer"/> profile from the 10 m wind to the wind at the top of the model's boundary layer (HPBL).</para>
/// </remarks>
public sealed class FieldColumn
{
    private readonly double[] _heights;
    private readonly double[] _verticalWind;

    internal FieldColumn(AtmosphereColumn atmosphere, WindProfile wind, double groundHeight, double boundaryLayerHeight, double[] heights,
        double[] verticalWind, FieldSurface surface, SurfaceIncrement increment)
    {
        Atmosphere = atmosphere;
        Wind = wind;
        GroundHeight = groundHeight;
        BoundaryLayerHeight = boundaryLayerHeight;
        _heights = heights;
        _verticalWind = verticalWind;
        Surface = surface;
        Increment = increment;
    }

    /// <summary>Temperature, humidity and pressure.</summary>
    public AtmosphereColumn Atmosphere { get; }

    /// <summary>Horizontal mean wind (layers, 10 m wind, boundary layer).</summary>
    public WindProfile Wind { get; }

    /// <summary>Model orography, US-1976 geometric m (NaN when the field has no surface).</summary>
    public double GroundHeight { get; }

    /// <summary>Boundary-layer depth used, m above the model ground.</summary>
    public double BoundaryLayerHeight { get; }

    /// <summary>Heights of the column's nodes (ascending, US-1976 geometric m): its levels.</summary>
    public ReadOnlySpan<double> NodeHeights => _heights;

    /// <summary>The surface values the column was built from.</summary>
    public FieldSurface Surface { get; }

    /// <summary>The METAR analysis increment applied (zero without stations nearby).</summary>
    public SurfaceIncrement Increment { get; }

    /// <summary>Mean vertical wind (+ up, m/s) at a US-1976 geometric height: linear between nodes, 0 at and below the ground node.</summary>
    public double VerticalWind(double height)
    {
        var h = _heights;
        if (h.Length == 0 || height <= h[0])
            return h.Length == 0 ? 0 : _verticalWind[0];
        if (height >= h[^1])
            return _verticalWind[^1];
        int lo = 0, hi = h.Length - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (h[mid] <= height)
                lo = mid;
            else
                hi = mid;
        }
        double a = (height - h[lo]) / (h[hi] - h[lo]);
        return _verticalWind[lo] + (_verticalWind[hi] - _verticalWind[lo]) * a;
    }

    /// <summary>
    /// The wind (NED, m/s) at a US-1976 geometric height and a height above the ground: the profile's horizontal wind
    /// and the model's vertical wind.
    /// </summary>
    public Vec3d WindNed(double height, double heightAboveGround)
    {
        var w = Wind.VelocityNed(height, heightAboveGround);
        return new Vec3d(w.X, w.Y, -VerticalWind(height));
    }
}

/// <summary>Builds the <see cref="FieldColumn"/> of a <see cref="WeatherField"/> at a point.</summary>
public static class FieldColumnBuilder
{
    /// <summary>Boundary-layer depth when the field has none (ECMWF Open Data), m. Estimate: a mid-latitude daytime mean.</summary>
    public const double DefaultBoundaryLayerHeight = 1000;

    /// <summary>A model level closer than this to the 2 m node is dropped (the 2 m value describes that air better), m.</summary>
    public const double MinimumLevelSeparation = 10;

    /// <summary>
    /// A model gust counts as a reported gust only this far above the mean wind, m/s: the METAR rule (10 kt, WMO-No. 306
    /// FM 15 §15.5.5), so the model's ordinary gust estimate does not add turbulence the observation would not report.
    /// </summary>
    public const double GustThreshold = 5.144;

    /// <summary>Aerodynamic roughness of the column's boundary layer, m (open terrain; the land-cover map is workstream B2).</summary>
    public const double Roughness = 0.03;

    /// <summary>
    /// The column at (<paramref name="latDeg"/>, <paramref name="lonDeg"/>) at <paramref name="utc"/>, corrected near the
    /// stations by <paramref name="analysis"/>. Allocates (one column, one profile): call it off the per-step path.
    /// </summary>
    public static FieldColumn Build(WeatherField field, double latDeg, double lonDeg, DateTime utc, MetarAnalysis? analysis = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        return BuildWithIncrement(field, latDeg, lonDeg, utc, analysis?.At(latDeg, lonDeg, utc) ?? default);
    }

    /// <summary>The column with a given surface increment (the analysis computing its own innovations).</summary>
    internal static FieldColumn BuildWithIncrement(WeatherField field, double latDeg, double lonDeg, DateTime utc, SurfaceIncrement increment)
    {
        Span<FieldLevel> levels = stackalloc FieldLevel[field.LevelCount];
        var surface = field.SampleColumn(latDeg, lonDeg, utc, levels);
        return Build(levels, surface, increment);
    }

    /// <summary>The column of given levels and surface values (tests, sounding comparisons). Allocates.</summary>
    public static FieldColumn Build(ReadOnlySpan<FieldLevel> levels, in FieldSurface surface, SurfaceIncrement increment = default)
    {
        bool hasGround = !double.IsNaN(surface.GeopotentialHeight);
        double ground = hasGround ? StandardAtmosphere.GeopotentialToGeometric(surface.GeopotentialHeight) : double.NaN;
        double pbl = double.IsNaN(surface.BoundaryLayerHeight) ? DefaultBoundaryLayerHeight : Math.Clamp(surface.BoundaryLayerHeight, 50, 4000);

        var nodes = new List<Node>(levels.Length + 3);
        bool hasSurfaceAir = hasGround && !double.IsNaN(surface.Temperature) && !double.IsNaN(surface.Pressure);
        if (hasSurfaceAir)
        {
            double td = DewPoint(surface.SpecificHumidity, surface.Pressure, surface.Temperature);
            nodes.Add(new Node(ground + 2, surface.Temperature, td, 0, double.NaN, double.NaN, true));
        }
        double floor = hasSurfaceAir ? ground + 2 + MinimumLevelSeparation : hasGround ? ground : double.NegativeInfinity;
        foreach (var l in levels)
        {
            if (double.IsNaN(l.GeopotentialHeight) || double.IsNaN(l.Temperature))
                continue;
            double h = StandardAtmosphere.GeopotentialToGeometric(l.GeopotentialHeight);
            if (h <= floor)
                continue;
            nodes.Add(new Node(h, l.Temperature, DewPoint(l.SpecificHumidity, l.Pressure, l.Temperature),
                double.IsNaN(l.VerticalWind) ? 0 : l.VerticalWind, l.WindEast, l.WindNorth, false, l.Pressure));
        }
        if (nodes.Count == 0)
            throw new InvalidDataException("The weather field has no level above its ground here.");
        nodes.Sort(static (a, b) => a.Height.CompareTo(b.Height));

        // METAR increments in the boundary layer: full weight to 0.3·h_BL, none above h_BL (B1 §3.3), with nodes at both
        // breaks so the piecewise-linear column carries the weight's shape.
        if (hasGround && !increment.IsZero)
        {
            InsertBreak(nodes, ground + 0.3 * pbl);
            InsertBreak(nodes, ground + pbl);
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                double w = IncrementWeight(n.Height - ground, pbl);
                if (w <= 0)
                    continue;
                double t = n.Temperature + increment.Temperature * w;
                double td = double.IsNaN(n.DewPoint) ? n.DewPoint : Math.Min(n.DewPoint + increment.DewPoint * w, t);
                nodes[i] = n with
                {
                    Temperature = t,
                    DewPoint = td,
                    WindEast = n.WindEast + increment.WindEast * w,
                    WindNorth = n.WindNorth + increment.WindNorth * w,
                };
            }
        }

        var atmosphereLevels = new AtmosphereLevel[nodes.Count];
        var heights = new double[nodes.Count];
        var vertical = new double[nodes.Count];
        var layers = new List<WindLayer>(nodes.Count);
        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            atmosphereLevels[i] = new AtmosphereLevel(n.Height, n.Temperature, n.DewPoint);
            heights[i] = n.Height;
            vertical[i] = n.VerticalWind;
            if (!n.IsSurface && !double.IsNaN(n.WindEast) && !double.IsNaN(n.WindNorth))
                layers.Add(Layer(n.Height, n.WindEast, n.WindNorth));
        }

        double lnp = increment.LogPressure;
        PressureAnchor anchor;
        if (hasSurfaceAir)
        {
            anchor = PressureAnchor.AtStation(ground, surface.Pressure * Math.Exp(lnp));
        }
        else
        {
            var first = nodes.Find(static n => !n.IsSurface && n.Pressure > 0);
            anchor = PressureAnchor.AtStation(first.Height, first.Pressure * Math.Exp(lnp));
        }
        var column = AtmosphereColumn.FromLevels(atmosphereLevels, anchor);

        SurfaceWind? surfaceWind = null;
        if (!double.IsNaN(surface.WindEast) && !double.IsNaN(surface.WindNorth))
        {
            double u = surface.WindEast + increment.WindEast, v = surface.WindNorth + increment.WindNorth;
            double speed = Math.Sqrt(u * u + v * v);
            double gust = !double.IsNaN(surface.Gust) && surface.Gust - speed >= GustThreshold ? surface.Gust : 0;
            surfaceWind = new SurfaceWind(WindProfile.FromDirectionOf(v, u), speed, gust);
        }
        var wind = new WindProfile(layers, new BoundaryLayer(Roughness, hasGround ? pbl : 0), hasGround ? surfaceWind : null);
        return new FieldColumn(column, wind, ground, pbl, heights, vertical, surface, increment);
    }

    /// <summary>Weight of the surface increment at a height above the model ground: 1 to 0.3·h_BL, linear to 0 at h_BL.</summary>
    public static double IncrementWeight(double heightAboveGround, double boundaryLayerHeight)
    {
        if (heightAboveGround <= 0.3 * boundaryLayerHeight)
            return 1;
        if (heightAboveGround >= boundaryLayerHeight)
            return 0;
        return (boundaryLayerHeight - heightAboveGround) / (0.7 * boundaryLayerHeight);
    }

    private static WindLayer Layer(double height, double east, double north)
    {
        double speed = Math.Sqrt(east * east + north * north);
        return new WindLayer(height, WindProfile.FromDirectionOf(north, east), speed);
    }

    private static double DewPoint(double specificHumidity, double pressure, double temperature)
    {
        if (double.IsNaN(specificHumidity) || specificHumidity <= 1e-7)
            return double.NaN;
        double e = WeatherFieldBuilder.VaporPressure(specificHumidity, pressure);
        return Math.Min(Humidity.DewPoint(e), temperature);
    }

    private static void InsertBreak(List<Node> nodes, double height)
    {
        int i = 0;
        while (i < nodes.Count && nodes[i].Height < height)
            i++;
        if (i == 0 || i == nodes.Count)
            return;
        var a = nodes[i - 1];
        var b = nodes[i];
        if (height - a.Height < 1 || b.Height - height < 1)
            return;
        // Linear in geopotential, as the column interpolates between its nodes: the break changes nothing by itself.
        double za = StandardAtmosphere.GeometricToGeopotential(a.Height), zb = StandardAtmosphere.GeometricToGeopotential(b.Height);
        double f = (StandardAtmosphere.GeometricToGeopotential(height) - za) / (zb - za);
        double td = double.IsNaN(a.DewPoint) || double.IsNaN(b.DewPoint) ? double.NaN : a.DewPoint + (b.DewPoint - a.DewPoint) * f;
        // A break node carries temperature, humidity and vertical wind only; the wind keeps the model's layers.
        nodes.Insert(i, new Node(height, a.Temperature + (b.Temperature - a.Temperature) * f, td,
            a.VerticalWind + (b.VerticalWind - a.VerticalWind) * f, double.NaN, double.NaN, false));
    }

    private readonly record struct Node(double Height, double Temperature, double DewPoint, double VerticalWind, double WindEast,
        double WindNorth, bool IsSurface, double Pressure = double.NaN);
}
