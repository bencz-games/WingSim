namespace WingSim.World.City;

/// <summary>Footprint measures the height rules need: plan area (m²) and the short side of its minimum oriented bounding box (m).</summary>
public readonly record struct FootprintMetrics(double Area, double ShortSide, double LongSide);

/// <summary>Heights of a building above its ground: top (roof included), bottom of a raised part, roof height, storeys.</summary>
public readonly record struct HeightEstimate(float Height, float MinHeight, float RoofHeight, int Levels, BuildingTraits Flags);

/// <summary>
/// Regional storey statistics: the distribution of tagged storey counts of similar buildings around a point
/// (see <see cref="StoreyStatistics"/>). <paramref name="quantile"/> in [0, 1] picks within it.
/// </summary>
public interface IStoreyStatistics
{
    bool TryLevels(BuildingClass cls, double area, double latitude, double longitude, double quantile, out double levels);
}

/// <summary>
/// The height rules of the city layer (docs/WORLD_DATA.md §9), applied at bake time:
/// <list type="number">
/// <item><b>height</b> tagged: that is the top, roof included (OSM Simple 3D Buildings). <b>min_height</b> or
/// <b>building:min_level</b> × storey height lifts the bottom (canopies, bridges between towers, building parts).</item>
/// <item>else <b>building:levels</b> (+ <b>roof:levels</b>): levels × the class's storey height (<see cref="StoreyHeight"/>),
/// plus the roof (pitched) or a 0.6 m parapet and slab edge (flat).</item>
/// <item>else the storeys are <b>estimated</b>: from the regional statistics of tagged buildings of the same class
/// group and footprint size around it (a deterministic quantile per building between the 25th and 75th
/// percentile, so a street of untagged buildings varies like the tagged ones nearby), and failing those from the
/// class and footprint defaults of <see cref="DefaultLevels"/>.</item>
/// </list>
/// Pitched roofs without <b>roof:height</b> rise at 25° across half the short side of the footprint's oriented
/// box (ceramic-tile roofs, 30–45 % slope), capped at half the building; domes rise half the short side.
/// </summary>
public static class BuildingHeights
{
    /// <summary>Floor-to-floor height of a class, m (CTBUH: 3.0–3.2 residential, 3.9 office; single-storey sheds 6 m).</summary>
    public static double StoreyHeight(BuildingClass cls) => cls switch
    {
        BuildingClass.Commercial => 3.8,
        BuildingClass.Civic => 4.0,
        BuildingClass.Industrial => 6.0,
        BuildingClass.Religious => 6.0,
        BuildingClass.Stadium => 6.0,
        _ => 3.0,
    };

    /// <summary>Parapet and slab edge above the last storey of a flat roof, m.</summary>
    public const double Parapet = 0.6;

    /// <summary>Pitch of untagged gabled/hipped/pyramidal roofs, rad (25°).</summary>
    public const double DefaultPitch = 25 * Math.PI / 180;

    /// <summary>
    /// Storeys when nothing is tagged and no statistics exist: by class, and for <see cref="BuildingClass.Generic"/>
    /// by footprint (small footprints are houses, large ones low halls).
    /// </summary>
    public static double DefaultLevels(BuildingClass cls, double area) => cls switch
    {
        BuildingClass.House => area < 60 ? 1 : 2,
        BuildingClass.Apartments => area < 300 ? 4 : area < 1500 ? 8 : 6,
        BuildingClass.Commercial => area < 200 ? 2 : 3,
        BuildingClass.Industrial or BuildingClass.Garage => 1,
        BuildingClass.Civic => 3,
        BuildingClass.Religious => 2,
        BuildingClass.Stadium => area > 20_000 ? 5 : 3,
        BuildingClass.Tower => 5,
        _ => area < 60 ? 1 : area < 150 ? 2 : area < 400 ? 3 : area < 1500 ? 4 : 2,
    };

    /// <summary>Roof height of an untagged roof shape on a footprint, m.</summary>
    public static double DefaultRoofHeight(RoofShape shape, FootprintMetrics f) => shape switch
    {
        RoofShape.Flat => 0,
        RoofShape.Dome => 0.5 * f.ShortSide,
        RoofShape.Skillion => Math.Tan(10 * Math.PI / 180) * f.ShortSide,
        _ => Math.Tan(DefaultPitch) * 0.5 * f.ShortSide,
    };

    /// <summary>The tallest structure ever built is 828 m (Burj Khalifa): no tagged height above this is real.</summary>
    public const double TallestStructure = 830;

    /// <summary>The most storeys any building has (Burj Khalifa: 163).</summary>
    public const double MostStoreys = 165;

    /// <summary>
    /// Whether a tagged height can belong to this building: not above <see cref="TallestStructure"/>, not above the
    /// tallest of its class (garages, carports and roofs on pillars 40 m; houses 40 m; places of worship 170 m, Ulm Minster
    /// 161.5 m; stadiums 120 m), and not more slender than the most slender towers built (height ≤ 30 × the short side of
    /// the footprint's oriented box, Steinway Tower 1:24; thin structures excepted). A height that fails is a unit or
    /// typing error in OSM (way 1250470004, a roof near São Paulo's Campo de Marte, has <c>height=5824</c>; FECHA 7.1).
    /// </summary>
    /// <param name="height">Tagged height, m.</param>
    /// <param name="cls">Building class.</param>
    /// <param name="footprint">Footprint measures.</param>
    /// <returns>True when the height is possible.</returns>
    public static bool IsPlausible(double height, BuildingClass cls, FootprintMetrics footprint)
    {
        if (!(height <= TallestStructure))
            return false;
        double classMax = cls switch
        {
            BuildingClass.Garage => 40,
            BuildingClass.House => 40,
            BuildingClass.Religious => 170,
            BuildingClass.Stadium => 120,
            _ => TallestStructure,
        };
        if (height > classMax)
            return false;
        return cls == BuildingClass.Tower || footprint.ShortSide <= 0 || height <= 30 * footprint.ShortSide;
    }

    /// <summary>Applies the rules to one building. <paramref name="seed"/> picks the statistics quantile deterministically.</summary>
    public static HeightEstimate Estimate(IReadOnlyDictionary<string, string> tags, BuildingClass cls, RoofShape roof, FootprintMetrics footprint,
        double latitude, double longitude, IStoreyStatistics? statistics, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(tags);
        double storey = StoreyHeight(cls);
        double height = BuildingTags.ParseLength(tags.GetValueOrDefault("height"));
        double levels = BuildingTags.ParseLength(tags.GetValueOrDefault("building:levels"));
        double roofLevels = BuildingTags.ParseLength(tags.GetValueOrDefault("roof:levels"));
        double roofHeight = BuildingTags.ParseLength(tags.GetValueOrDefault("roof:height"));
        double minHeight = BuildingTags.ParseLength(tags.GetValueOrDefault("min_height"));
        double minLevel = BuildingTags.ParseLength(tags.GetValueOrDefault("building:min_level"));
        var flags = BuildingTraits.None;
        // Tags that cannot be true for this building fall through to the next rule (FECHA 7.1).
        if (height > 0 && !IsPlausible(height, cls, footprint))
        {
            height = double.NaN;
            flags |= BuildingTraits.ImplausibleTag;
        }
        if (levels > 0 && (levels > MostStoreys || !IsPlausible(levels * storey, cls, footprint)))
        {
            levels = double.NaN;
            flags |= BuildingTraits.ImplausibleTag;
        }

        if (!double.IsNaN(roofHeight) || !double.IsNaN(roofLevels))
            flags |= BuildingTraits.RoofHeightTagged;
        if (double.IsNaN(roofHeight))
            roofHeight = !double.IsNaN(roofLevels) && roofLevels > 0 ? roofLevels * 2.5 : DefaultRoofHeight(roof, footprint);
        if (roof == RoofShape.Flat)
            roofHeight = 0;

        if (height > 0)
        {
            flags |= BuildingTraits.HeightTagged;
            if (double.IsNaN(levels))
                levels = Math.Max(1, Math.Round((height - roofHeight) / storey));
        }
        else
        {
            if (levels >= 0 && !double.IsNaN(levels))
                flags |= BuildingTraits.LevelsTagged;
            else
            {
                flags |= BuildingTraits.Estimated;
                double quantile = 0.25 + 0.5 * ((seed >> 11) * (1.0 / (1UL << 53)));
                levels = statistics is not null && statistics.TryLevels(cls, footprint.Area, latitude, longitude, quantile, out double l)
                    ? l : DefaultLevels(cls, footprint.Area);
                levels = Math.Max(1, Math.Round(levels));
            }
            height = levels * storey + (roof == RoofShape.Flat ? Parapet : roofHeight);
            if (levels == 0)
                height = Math.Max(roofHeight, 2.5); // building:levels=0: a roof on pillars
        }
        if (double.IsNaN(minHeight))
            minHeight = !double.IsNaN(minLevel) && minLevel > 0 ? minLevel * storey : 0;

        height = Math.Clamp(height, 2, 900);
        minHeight = Math.Clamp(minHeight, 0, Math.Max(0, height - 1));
        roofHeight = Math.Clamp(roofHeight, 0, 0.5 * (height - minHeight));
        return new HeightEstimate((float)height, (float)minHeight, (float)roofHeight, (int)Math.Clamp(levels, 0, 255), flags);
    }
}
