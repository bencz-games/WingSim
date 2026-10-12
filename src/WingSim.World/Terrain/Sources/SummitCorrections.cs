using System.Globalization;

namespace WingSim.World.Terrain.Sources;

/// <summary>A surveyed summit: position (degrees), elevation above mean sea level (m) and name.</summary>
public readonly record struct Summit(double Latitude, double Longitude, double Elevation, string Name);

/// <summary>
/// Raises the DEM to surveyed summit elevations where it falls short (docs/WORLD_DATA.md §6.x, W2).
/// <para>
/// Copernicus GLO-30 is a radar DSM at 1″; on narrow, steep monoliths its 30 m posts and the radar's layover
/// and shadow cut the tops off: Rio's Sugarloaf reads ~330 m against 396 m surveyed, Corcovado ~630 m against
/// 710 m. Those are the landmarks a pilot recognises, so where an OSM <c>natural=peak</c> with an <c>ele</c> tag
/// stands above the DEM's local maximum by more than <see cref="MinimumDeficit"/> (and less than
/// <see cref="MaximumDeficit"/>, which would be a wrong tag), the relief around it is stretched up:
/// <code>h' = min(h + d · w(r) · ((h − base) / (h_max − base))², surveyed)</code>
/// with d the deficit, h_max the DEM maximum within <see cref="SearchRadius"/> of the node, base the 20th
/// percentile of the DEM on a ring at <see cref="Radius"/> (the foot), and w = 1 within half the radius, easing
/// to 0 at the ring. The top reaches the surveyed height, the foot stays where it is, and the square keeps the
/// lower slopes nearly unchanged while the upper part steepens — the shape of a dome, which is what the radar
/// rounded off. Applied to every DEM read of the tile builder, so all levels agree.
/// </para>
/// Summits come from <c>sources/summits/*.csv</c> under the data directory (see <see cref="Load"/>; ODbL,
/// extracted from OSM), elevations orthometric like the DEM.
/// </summary>
public sealed class SummitCorrections
{
    /// <summary>Smallest deficit corrected, m (below it the DEM is within its own accuracy).</summary>
    public const double MinimumDeficit = 15;

    /// <summary>Largest deficit corrected, m (beyond it the tag or the position is more likely wrong than the DEM).</summary>
    public const double MaximumDeficit = 150;

    /// <summary>
    /// Distance from the node within which the DEM maximum is sought, m: summit nodes are placed by hand, and
    /// Corcovado's DEM top lies ~140 m from its node.
    /// </summary>
    public const double SearchRadius = 200;

    /// <summary>Radius of the stretched area, m (the ring at the foot of the monolith).</summary>
    public const double Radius = 500;

    private const double MetresPerDegree = 111_195;

    private readonly Summit[] _summits;
    private readonly Lazy<Correction?>[] _corrections;

    /// <param name="summits">The surveyed summits.</param>
    /// <param name="dem">Orthometric DEM height at a point (degrees), at full resolution: used once per summit.</param>
    public SummitCorrections(IReadOnlyList<Summit> summits, Func<double, double, double> dem)
    {
        ArgumentNullException.ThrowIfNull(summits);
        ArgumentNullException.ThrowIfNull(dem);
        _summits = [.. summits];
        _corrections = new Lazy<Correction?>[_summits.Length];
        for (int k = 0; k < _summits.Length; k++)
        {
            var summit = _summits[k];
            _corrections[k] = new Lazy<Correction?>(() => Measure(summit, dem), LazyThreadSafetyMode.ExecutionAndPublication);
        }
    }

    public int Count => _summits.Length;

    /// <summary>
    /// The summits read from <c>sources/summits/*.csv</c> (empty when there are none). Columns are found by the
    /// header: <c>lat</c>, <c>lon</c>, <c>ele</c>, optionally <c>name</c> and <c>kind</c> (only <c>peak</c> and
    /// <c>volcano</c> rows are used when it is present); without a header, <c>id,lat,lon,ele,name</c>.
    /// </summary>
    public static List<Summit> Load(string dataDirectory)
    {
        var list = new List<Summit>();
        string directory = Path.Combine(dataDirectory, "sources", "summits");
        if (!Directory.Exists(directory))
            return list;
        foreach (var file in Directory.EnumerateFiles(directory, "*.csv").Order(StringComparer.Ordinal))
        {
            int latColumn = 1, lonColumn = 2, eleColumn = 3, nameColumn = 4, kindColumn = -1;
            bool first = true;
            foreach (var line in File.ReadLines(file))
            {
                var parts = SplitCsv(line);
                if (first)
                {
                    first = false;
                    int Find(string name) => parts.FindIndex(p => p.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (Find("lat") >= 0)
                    {
                        (latColumn, lonColumn, eleColumn, nameColumn, kindColumn) = (Find("lat"), Find("lon"), Find("ele"), Find("name"), Find("kind"));
                        continue;
                    }
                }
                if (eleColumn < 0 || parts.Count <= Math.Max(latColumn, Math.Max(lonColumn, eleColumn))
                    || (kindColumn >= 0 && kindColumn < parts.Count && parts[kindColumn] is not ("peak" or "volcano"))
                    || !double.TryParse(parts[latColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
                    || !double.TryParse(parts[lonColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)
                    || !double.TryParse(parts[eleColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out double ele))
                    continue; // not a summit, or an unparsable ele tag ("392 m", "~400")
                list.Add(new Summit(lat, lon, ele, nameColumn >= 0 && nameColumn < parts.Count ? parts[nameColumn] : ""));
            }
        }
        return list;
    }

    /// <summary>Splits one CSV line (double-quoted fields may hold commas; "" is a quote).</summary>
    private static List<string> SplitCsv(string line)
    {
        var fields = new List<string>();
        var field = new System.Text.StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(field.ToString()); field.Clear(); }
            else field.Append(c);
        }
        fields.Add(field.ToString());
        return fields;
    }

    /// <summary>Whether any correction may reach the box (degrees): the tile builder skips the per-read work otherwise.</summary>
    public bool Touches(double south, double west, double north, double east)
    {
        double margin = Radius / MetresPerDegree;
        foreach (var s in _summits)
        {
            double marginLon = margin / Math.Max(Math.Cos(s.Latitude * Math.PI / 180), 0.05);
            if (s.Latitude + margin >= south && s.Latitude - margin <= north && s.Longitude + marginLon >= west && s.Longitude - marginLon <= east)
                return true;
        }
        return false;
    }

    /// <summary>The corrected orthometric height of a DEM read <paramref name="height"/> at a point (degrees).</summary>
    public double Correct(double latitudeDeg, double longitudeDeg, double height)
    {
        double degrees = Radius / MetresPerDegree;
        for (int k = 0; k < _summits.Length; k++)
        {
            var s = _summits[k];
            double dLat = latitudeDeg - s.Latitude;
            if (Math.Abs(dLat) > degrees)
                continue;
            double cos = Math.Cos(s.Latitude * Math.PI / 180);
            double dLon = (longitudeDeg - s.Longitude) * cos;
            if (Math.Abs(dLon) > degrees)
                continue;
            if (_corrections[k].Value is not { } c)
                continue;
            double r = Math.Sqrt(dLat * dLat + dLon * dLon) * MetresPerDegree;
            if (r >= Radius)
                continue;
            double t = Math.Clamp((Radius - r) / (Radius / 2), 0, 1);
            double w = t * t * (3 - 2 * t);
            double f = Math.Clamp((height - c.Base) / (c.Maximum - c.Base), 0, 1);
            // Never above the surveyed top (a higher DEM point inside the radius belongs to another summit).
            height = Math.Max(height, Math.Min(height + c.Deficit * w * f * f, s.Elevation));
        }
        return height;
    }

    /// <summary>The correction of one summit (null when the DEM already reaches it or the tag looks wrong).</summary>
    public Correction? CorrectionOf(int index) => _corrections[index].Value;

    private static Correction? Measure(Summit s, Func<double, double, double> dem)
    {
        double cos = Math.Max(Math.Cos(s.Latitude * Math.PI / 180), 0.05);
        const double step = 10; // m, finer than the 30 m posts so the bilinear maximum is found
        double maximum = double.MinValue;
        for (double y = -SearchRadius; y <= SearchRadius; y += step)
        {
            for (double x = -SearchRadius; x <= SearchRadius; x += step)
            {
                if (x * x + y * y > SearchRadius * SearchRadius)
                    continue;
                double h = dem(s.Latitude + y / MetresPerDegree, s.Longitude + x / MetresPerDegree / cos);
                if (!double.IsNaN(h))
                    maximum = Math.Max(maximum, h);
            }
        }
        var ring = new List<double>();
        for (int a = 0; a < 72; a++)
        {
            double angle = a * Math.PI / 36;
            double h = dem(s.Latitude + Math.Sin(angle) * Radius / MetresPerDegree, s.Longitude + Math.Cos(angle) * Radius / MetresPerDegree / cos);
            if (!double.IsNaN(h))
                ring.Add(h);
        }
        if (maximum == double.MinValue || ring.Count < 36)
            return null;
        ring.Sort();
        double foot = ring[ring.Count / 5];
        double deficit = s.Elevation - maximum;
        if (deficit < MinimumDeficit || deficit > MaximumDeficit || maximum - foot < 50)
            return null;
        return new Correction(maximum, foot, deficit);
    }

    /// <summary>DEM maximum near the summit, the foot (20th percentile on the ring) and the deficit, m.</summary>
    public readonly record struct Correction(double Maximum, double Base, double Deficit);
}
