namespace WingSim.World.Terrain.Layers.Sources;

/// <summary>One street for the night-light layer: its centreline (degrees), carriageway width (m) and whether it is lit.</summary>
public sealed record RoadLine((double Lat, double Lon)[] Points, double Width, bool Lit);

/// <summary>
/// Streets inside a box (degrees) for the surface layer's street channel (<see cref="SurfaceTile.RoadScale"/>):
/// the night lights shine from them. Implemented by worldgen over an OSM extract; the World layer only needs the
/// geometry.
/// </summary>
public interface IRoadSource
{
    /// <summary>The streets that may touch the box (a margin beyond it is fine).</summary>
    IReadOnlyList<RoadLine> Roads(double south, double west, double north, double east);
}

/// <summary>
/// Carriageway widths of OSM highway classes where <c>width</c> and <c>lanes</c> are untagged, m, and which
/// classes are street-lit by default in a built-up area (motorways often are not, but their junctions are).
/// </summary>
public static class RoadWidths
{
    /// <summary>Default width of a highway class, m (null for classes the night layer ignores: tracks, paths, footways).</summary>
    public static double? Of(string highway) => highway switch
    {
        "motorway" => 22,
        "trunk" => 18,
        "primary" => 14,
        "secondary" => 11,
        "tertiary" => 9,
        "unclassified" or "residential" or "living_street" or "road" or "busway" => 7,
        "pedestrian" => 6,
        "service" => 4.5,
        "motorway_link" or "trunk_link" => 8,
        "primary_link" or "secondary_link" or "tertiary_link" => 7,
        _ => null,
    };

    /// <summary>
    /// Width from OSM tags: <c>width</c> in metres when it parses, else 3.3 m per lane plus shoulders, else the
    /// class default.
    /// </summary>
    public static double? FromTags(IReadOnlyDictionary<string, string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (!tags.TryGetValue("highway", out var highway) || Of(highway) is not { } fallback)
            return null;
        if (tags.TryGetValue("width", out var w) && double.TryParse(w.Replace(" m", "", StringComparison.Ordinal),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double metres) && metres is > 2 and < 80)
            return metres;
        if (tags.TryGetValue("lanes", out var l) && int.TryParse(l, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int lanes) && lanes is > 0 and < 16)
            return lanes * 3.3 + 2;
        return fallback;
    }
}
