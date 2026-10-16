using WingSim.World.Terrain;

namespace WingSim.World.City;

/// <summary>
/// What a building is used for: decides its default storey height and levels, its facade (window grid, glazing,
/// night occupancy) and its roof. From OSM <c>building=*</c> (see <see cref="BuildingClassifier"/>).
/// </summary>
public enum BuildingClass : byte
{
    /// <summary><c>building=yes</c> and unknown values: storeys from the regional statistics.</summary>
    Generic,
    /// <summary>Houses (detached, semi-detached, terraces, bungalows, huts, farmhouses).</summary>
    House,
    /// <summary>Apartment blocks, residential buildings, dormitories.</summary>
    Apartments,
    /// <summary>Offices, commercial, retail, hotels, malls.</summary>
    Commercial,
    /// <summary>Industrial, warehouses, factories, sheds, hangars outside airports.</summary>
    Industrial,
    /// <summary>Churches, chapels, temples, mosques, synagogues.</summary>
    Religious,
    /// <summary>Schools, universities, hospitals, public and government buildings, stations.</summary>
    Civic,
    /// <summary>Garages, carports, canopies and roofs on pillars.</summary>
    Garage,
    /// <summary>Stadiums and grandstands, sports halls.</summary>
    Stadium,
    /// <summary>Towers, masts, chimneys, statues and monuments (thin, tall structures).</summary>
    Tower,
}

/// <summary>Roof shapes the mesh builder makes (OSM <c>roof:shape</c>; the rest map to the nearest).</summary>
public enum RoofShape : byte
{
    Flat,
    Gabled,
    Hipped,
    Pyramidal,
    Skillion,
    Dome,
}

/// <summary>Main facade material (OSM <c>building:material</c>, else from the class and height).</summary>
public enum FacadeMaterial : byte
{
    Plaster,
    Concrete,
    Brick,
    Glass,
    Metal,
    Stone,
    Wood,
}

/// <summary>Provenance and shape flags of a building record.</summary>
[Flags]
public enum BuildingTraits : ushort
{
    None = 0,
    /// <summary><c>height</c> was tagged.</summary>
    HeightTagged = 1,
    /// <summary><c>building:levels</c> was tagged (height from levels × storey height).</summary>
    LevelsTagged = 2,
    /// <summary>Height estimated from the class, footprint and regional statistics (no height or levels tag).</summary>
    Estimated = 4,
    /// <summary>Procedural infill from built-up land cover and the street grid: not in OSM.</summary>
    Synthetic = 8,
    /// <summary>An OSM <c>building:part</c> (its outline building is not stored).</summary>
    Part = 16,
    /// <summary>Wall colour tagged (<c>building:colour</c>).</summary>
    WallColourTagged = 32,
    /// <summary>Roof colour tagged (<c>roof:colour</c>).</summary>
    RoofColourTagged = 64,
    /// <summary><c>roof:orientation=across</c>: the ridge runs across the longest side.</summary>
    RidgeAcross = 128,
    /// <summary>A named landmark (name, wikidata) worth keeping at every distance.</summary>
    Landmark = 256,
    /// <summary>Roof height tagged (<c>roof:height</c> or <c>roof:levels</c>); else the mesh builder derives it from the footprint.</summary>
    RoofHeightTagged = 512,
    /// <summary>
    /// A <c>height</c> or <c>building:levels</c> tag was rejected as impossible for the building (a unit or typing error in
    /// OSM, <see cref="BuildingHeights.IsPlausible"/>): the height comes from the next rule instead.
    /// </summary>
    ImplausibleTag = 1024,
}

/// <summary>
/// A building of a city tile: footprint rings in the tile's point arrays (first ring outer, then holes),
/// heights above the ground in metres (OSM convention: <see cref="Height"/> is the top including the roof,
/// <see cref="MinHeight"/> the bottom of a raised part), and what the renderer needs for its facade and roof.
/// Colours are sRGB 0xRRGGBB.
/// </summary>
public struct CityBuilding
{
    /// <summary>OSM way id (positive), relation id (negative), or 0 for synthetic buildings.</summary>
    public long OsmId { get; set; }
    public int FirstRing { get; set; }
    public int RingCount { get; set; }
    public float Height { get; set; }
    public float MinHeight { get; set; }
    /// <summary>Roof height, m (0 for flat roofs; derived from the footprint when not tagged, see <see cref="BuildingTraits.RoofHeightTagged"/>).</summary>
    public float RoofHeight { get; set; }
    public byte Levels { get; set; }
    public BuildingClass Class { get; set; }
    public RoofShape Roof { get; set; }
    public FacadeMaterial Material { get; set; }
    public BuildingTraits Flags { get; set; }
    public int WallColour { get; set; }
    public int RoofColour { get; set; }
}

/// <summary>What a bridge carries.</summary>
public enum BridgeKind : byte
{
    Road,
    Rail,
    Path,
}

/// <summary>
/// A bridge deck (OSM highway/railway way with <c>bridge=*</c>): centre-line points in the tile's point arrays,
/// width (m) and OSM <c>layer</c>. Deck heights come from the terrain at the ends at run time.
/// </summary>
public struct CityBridge
{
    public long OsmId { get; set; }
    public int FirstPoint { get; set; }
    public int PointCount { get; set; }
    public float Width { get; set; }
    public sbyte Layer { get; set; }
    public BridgeKind Kind { get; set; }

    /// <summary>Bit 0: the first point continues as another bridge way; bit 1: the last point does (no ramp down there).</summary>
    public byte Continues { get; set; }
}

/// <summary>Constants of the city layer.</summary>
public static class CityTiles
{
    /// <summary>
    /// Quadtree level of city tiles (the terrain's <see cref="TileId"/> addressing): 180° / 2^13 = 0.022°, about
    /// 2.4 km north–south. Small enough that a tile's buildings decode and mesh in a few tens of milliseconds and
    /// that distance LOD per tile (with 4 × 4 sub-cells, see the renderer) is fine-grained; large enough that a
    /// metropolis is a few thousand files.
    /// </summary>
    public const int Level = 13;

    /// <summary>Relative path of a city tile: <c>city/13/X/Y.wsc</c>.</summary>
    public static string RelativePath(TileId id) =>
        Path.Combine("city", id.Level.ToString(System.Globalization.CultureInfo.InvariantCulture),
            id.X.ToString(System.Globalization.CultureInfo.InvariantCulture), id.Y.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".wsc");
}

/// <summary>
/// The buildings and bridges of one city tile (<see cref="CityTiles.Level"/>), each assigned to the tile holding its
/// footprint centroid (not clipped: a building near an edge may reach into the neighbour). Points are geodetic
/// degrees (stored at the OSM precision of 1e-7°). Immutable once built; shared between threads.
/// </summary>
public sealed class CityTile
{
    public CityTile(TileId id, CityBuilding[] buildings, int[] ringStarts, double[] latitudes, double[] longitudes, CityBridge[] bridges)
    {
        ArgumentNullException.ThrowIfNull(buildings);
        ArgumentNullException.ThrowIfNull(ringStarts);
        ArgumentNullException.ThrowIfNull(latitudes);
        ArgumentNullException.ThrowIfNull(longitudes);
        ArgumentNullException.ThrowIfNull(bridges);
        Id = id;
        Buildings = buildings;
        RingStarts = ringStarts;
        Latitudes = latitudes;
        Longitudes = longitudes;
        Bridges = bridges;
        Bounds = new (double South, double West, double North, double East)[buildings.Length];
        for (int b = 0; b < buildings.Length; b++)
        {
            ref readonly var building = ref buildings[b];
            int start = ringStarts[building.FirstRing], end = ringStarts[building.FirstRing + 1];
            double s = double.MaxValue, w = double.MaxValue, n = double.MinValue, e = double.MinValue;
            for (int k = start; k < end; k++)
            {
                s = Math.Min(s, latitudes[k]);
                n = Math.Max(n, latitudes[k]);
                w = Math.Min(w, longitudes[k]);
                e = Math.Max(e, longitudes[k]);
            }
            Bounds[b] = (s, w, n, e);
            MaxHeight = Math.Max(MaxHeight, building.Height);
        }
    }

    public TileId Id { get; }
    public CityBuilding[] Buildings { get; }

    /// <summary>Start of each ring in the point arrays; one more entry than rings (the end of the last).</summary>
    public int[] RingStarts { get; }
    public double[] Latitudes { get; }
    public double[] Longitudes { get; }
    public CityBridge[] Bridges { get; }

    /// <summary>Bounding box of each building's outer ring, degrees.</summary>
    public (double South, double West, double North, double East)[] Bounds { get; }

    /// <summary>Tallest building top above its ground, m.</summary>
    public float MaxHeight { get; }

    public int RingCount => RingStarts.Length - 1;
    public int PointCount => Latitudes.Length;

    /// <summary>Approximate memory of the decoded tile, bytes (cache budget).</summary>
    public long Bytes => 64L * Buildings.Length + 32L * Buildings.Length + 4L * RingStarts.Length + 16L * Latitudes.Length + 24L * Bridges.Length + 256;

    /// <summary>Points of ring <paramref name="ring"/> (index range into the point arrays).</summary>
    public (int Start, int End) Ring(int ring) => (RingStarts[ring], RingStarts[ring + 1]);
}
