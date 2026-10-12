using System.Globalization;

namespace WingSim.World.City;

/// <summary>
/// OSM tag interpretation shared by the city layer and the airport buildings: building class, roof shape, facade
/// material, lengths and colours (https://wiki.openstreetmap.org/wiki/Simple_3D_Buildings).
/// </summary>
public static class BuildingTags
{
    /// <summary>Class of a building from its tags (<c>building</c>, <c>building:part</c>, <c>man_made</c>, <c>amenity</c>).</summary>
    public static BuildingClass Classify(IReadOnlyDictionary<string, string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        string b = (tags.GetValueOrDefault("building") ?? tags.GetValueOrDefault("building:part") ?? "").ToUpperInvariant();
        string manMade = (tags.GetValueOrDefault("man_made") ?? "").ToUpperInvariant();
        if (manMade is "TOWER" or "MAST" or "CHIMNEY" or "COMMUNICATIONS_TOWER" or "LIGHTHOUSE" or "WATER_TOWER" or "STATUE" or "OBELISK")
            return BuildingClass.Tower;
        var byValue = b switch
        {
            "HOUSE" or "DETACHED" or "SEMIDETACHED_HOUSE" or "SEMI" or "TERRACE" or "BUNGALOW" or "FARM" or "CABIN" or "HUT" or "STATIC_CARAVAN" or "BARN" => BuildingClass.House,
            "APARTMENTS" or "RESIDENTIAL" or "DORMITORY" or "FLATS" => BuildingClass.Apartments,
            "COMMERCIAL" or "OFFICE" or "OFFICES" or "RETAIL" or "HOTEL" or "SUPERMARKET" or "MALL" or "KIOSK" or "BANK" or "SHOP" => BuildingClass.Commercial,
            "INDUSTRIAL" or "WAREHOUSE" or "FACTORY" or "MANUFACTURE" or "STORAGE_TANK" or "HANGAR" or "SERVICE" or "SHED" or "GREENHOUSE" or "SILO" or "TRANSFORMER_TOWER" => BuildingClass.Industrial,
            "CHURCH" or "CATHEDRAL" or "CHAPEL" or "MOSQUE" or "TEMPLE" or "SYNAGOGUE" or "RELIGIOUS" or "SHRINE" or "MONASTERY" or "BASILICA" => BuildingClass.Religious,
            "SCHOOL" or "UNIVERSITY" or "COLLEGE" or "HOSPITAL" or "PUBLIC" or "CIVIC" or "GOVERNMENT" or "FIRE_STATION" or "TRAIN_STATION" or "TRANSPORTATION" or "KINDERGARTEN" or "MUSEUM" or "LIBRARY" or "POLICE" => BuildingClass.Civic,
            "GARAGE" or "GARAGES" or "CARPORT" or "PARKING" or "ROOF" => BuildingClass.Garage,
            "STADIUM" or "GRANDSTAND" or "SPORTS_CENTRE" or "SPORTS_HALL" or "RIDING_HALL" => BuildingClass.Stadium,
            "TOWER" or "BUNKER" => BuildingClass.Tower,
            _ => BuildingClass.Generic,
        };
        if (byValue != BuildingClass.Generic)
            return byValue;
        // building=yes: the amenity or use of the same feature, when tagged.
        string amenity = (tags.GetValueOrDefault("amenity") ?? "").ToUpperInvariant();
        if (amenity is "PLACE_OF_WORSHIP")
            return BuildingClass.Religious;
        if (amenity is "SCHOOL" or "UNIVERSITY" or "COLLEGE" or "HOSPITAL" or "TOWNHALL" or "LIBRARY" or "FIRE_STATION" or "POLICE")
            return BuildingClass.Civic;
        if (tags.ContainsKey("shop") || tags.ContainsKey("office") || tags.GetValueOrDefault("tourism") == "hotel")
            return BuildingClass.Commercial;
        if (tags.GetValueOrDefault("leisure") is "stadium" or "sports_centre")
            return BuildingClass.Stadium;
        return BuildingClass.Generic;
    }

    /// <summary>Roof shape from <c>roof:shape</c> (null or unknown = flat).</summary>
    public static RoofShape ParseRoofShape(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "GABLED" or "SALTBOX" or "GAMBREL" or "HALF-HIPPED" or "SIDE_HIPPED" or "SIDE_HALF-HIPPED" => RoofShape.Gabled,
        "HIPPED" or "MANSARD" or "HIPPED-AND-GABLED" => RoofShape.Hipped,
        "PYRAMIDAL" or "CONE" => RoofShape.Pyramidal,
        "SKILLION" or "LEAN_TO" => RoofShape.Skillion,
        "DOME" or "ONION" or "ROUND" => RoofShape.Dome,
        _ => RoofShape.Flat,
    };

    /// <summary>Facade material from <c>building:material</c> (null when absent or unknown).</summary>
    public static FacadeMaterial? ParseMaterial(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "PLASTER" or "CEMENT_BLOCK" or "MUD" or "ADOBE" => FacadeMaterial.Plaster,
        "CONCRETE" or "REINFORCED_CONCRETE" => FacadeMaterial.Concrete,
        "BRICK" => FacadeMaterial.Brick,
        "GLASS" or "MIRROR" => FacadeMaterial.Glass,
        "METAL" or "STEEL" or "ALUMINIUM" or "METAL_PLATES" => FacadeMaterial.Metal,
        "STONE" or "SANDSTONE" or "LIMESTONE" or "MARBLE" or "GRANITE" => FacadeMaterial.Stone,
        "WOOD" or "TIMBER_FRAMING" => FacadeMaterial.Wood,
        _ => null,
    };

    /// <summary>
    /// A length tag in metres: plain numbers are metres, "m"/"ft"/"'" units and a decimal comma are accepted
    /// ("12", "12.5 m", "12,5", "40 ft", "40'"); NaN when absent or unparseable.
    /// </summary>
    public static double ParseLength(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return double.NaN;
        var v = value.Trim().ToUpperInvariant().Replace(',', '.');
        double scale = 1;
        if (v.EndsWith("FT", StringComparison.Ordinal) || v.EndsWith('\''))
        {
            scale = 0.3048;
            v = v.TrimEnd('\'').Replace("FT", "", StringComparison.Ordinal);
        }
        else if (v.EndsWith('M'))
            v = v[..^1];
        v = v.Trim();
        // Ranges ("3-4") and lists ("3;4"): the first value.
        int cut = v.IndexOfAny(['-', ';'], 1);
        if (cut > 0)
            v = v[..cut];
        return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) && double.IsFinite(x) && x >= 0 ? x * scale : double.NaN;
    }

    /// <summary>
    /// An OSM colour (<c>#rgb</c>, <c>#rrggbb</c> or a common CSS name) as sRGB 0xRRGGBB, or null when unknown.
    /// </summary>
    public static int? ParseColour(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var v = value.Trim().ToUpperInvariant();
        if (v.StartsWith('#'))
        {
            var hex = v[1..];
            if (hex.Length == 3)
                hex = string.Concat(hex.Select(c => new string(c, 2)));
            return hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb) ? rgb : null;
        }
        return v switch
        {
            "WHITE" => 0xF2F2F2,
            "SILVER" or "LIGHTGREY" or "LIGHTGRAY" => 0xBFBFBF,
            "GREY" or "GRAY" => 0x808080,
            "DARKGREY" or "DARKGRAY" or "ANTHRACITE" => 0x404040,
            "BLACK" => 0x262626,
            "RED" or "DARKRED" or "MAROON" => 0xA0402E,
            "BROWN" => 0x7A5236,
            "ORANGE" => 0xC8703A,
            "GREEN" or "DARKGREEN" or "OLIVE" => 0x4D734D,
            "BLUE" or "NAVY" or "TEAL" => 0x40598C,
            "BEIGE" or "TAN" or "WHEAT" => 0xD2C3A0,
            "YELLOW" => 0xD8C060,
            "PINK" => 0xD8A0A0,
            _ => null,
        };
    }
}
