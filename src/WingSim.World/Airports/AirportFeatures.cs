using WingSim.Physics.Contact;

namespace WingSim.World.Airports;

/// <summary>What a surface is made of: decides the shader material and the tyre friction.</summary>
public enum PavementMaterial : byte
{
    Asphalt,
    Concrete,
    Grass,
    Gravel,
    Dirt,
    Water,
}

/// <summary>Material helpers.</summary>
public static class PavementMaterials
{
    /// <summary>Drawn by the pavement renderer (unpaved runways are drawn by the terrain shader).</summary>
    public static bool IsPaved(this PavementMaterial m) => m is PavementMaterial.Asphalt or PavementMaterial.Concrete;

    /// <summary>Physics surface type of a material.</summary>
    public static SurfaceType ToSurfaceType(this PavementMaterial m) => m switch
    {
        PavementMaterial.Asphalt => SurfaceType.Asphalt,
        PavementMaterial.Concrete => SurfaceType.Concrete,
        PavementMaterial.Grass => SurfaceType.Grass,
        PavementMaterial.Gravel => SurfaceType.Gravel,
        PavementMaterial.Water => SurfaceType.Water,
        _ => SurfaceType.Dirt,
    };

    /// <summary>Material from an OSM <c>surface=*</c> value (null when absent or unknown).</summary>
    public static PavementMaterial? FromOsm(string? surface) => surface?.ToUpperInvariant() switch
    {
        null => null,
        "ASPHALT" or "PAVED" or "CHIPSEAL" or "BITUMEN" => PavementMaterial.Asphalt,
        "CONCRETE" or "CONCRETE:PLATES" or "CONCRETE:LANES" or "PAVING_STONES" or "SETT" or "METAL" => PavementMaterial.Concrete,
        "GRASS" or "GRASS_PAVER" => PavementMaterial.Grass,
        "GRAVEL" or "FINE_GRAVEL" or "COMPACTED" or "PEBBLESTONE" => PavementMaterial.Gravel,
        "DIRT" or "EARTH" or "GROUND" or "SAND" or "MUD" or "UNPAVED" or "CLAY" => PavementMaterial.Dirt,
        _ => null,
    };
}

/// <summary>Kind of a taxiway centre line from OSM.</summary>
public enum TaxiwayPathKind : byte
{
    /// <summary><c>aeroway=taxiway</c>: a paved strip of its own.</summary>
    Taxiway,
    /// <summary><c>aeroway=taxilane</c> (apron taxi lane) or a taxiway crossing an apron: painted line only.</summary>
    Taxilane,
    /// <summary><c>aeroway=parking_position</c> drawn as a way: the stand lead-in line.</summary>
    LeadIn,
}

/// <summary>
/// A taxiway as a centre-line polyline on the plan (OSM <c>aeroway=taxiway</c>/<c>taxilane</c>), with its
/// paved width. <see cref="NodeIds"/> keeps the OSM node of every point so junctions (shared nodes) are found
/// exactly; synthesised or test paths may leave them 0.
/// </summary>
public sealed record TaxiwayPath(string Name, PlanPoint[] Points, double Width, TaxiwayPathKind Kind, PavementMaterial Material)
{
    public long[] NodeIds { get; init; } = [];
    public bool CentrelineLights { get; init; }
    public bool EdgeLights { get; init; }

    public double Length
    {
        get
        {
            double s = 0;
            for (int i = 1; i < Points.Length; i++)
                s += PlanPoint.Distance(Points[i - 1], Points[i]);
            return s;
        }
    }
}

/// <summary>A paved apron polygon (OSM <c>aeroway=apron</c>, way or multipolygon), outer ring and holes on the plan.</summary>
public sealed record ApronArea(PlanPoint[] Outer, PlanPoint[][] Holes, PavementMaterial Material, string Name);

/// <summary>Kind of an aircraft stand.</summary>
public enum StandKind : byte
{
    /// <summary><c>aeroway=parking_position</c>.</summary>
    ParkingPosition,
    /// <summary><c>aeroway=gate</c> (the passenger gate; the aircraft parks at the nearest parking position).</summary>
    Gate,
}

/// <summary>An aircraft stand: where the nose wheel stops, the heading the aircraft parks on, and its reference.</summary>
/// <param name="Ref">Stand or gate reference ("301", "A12").</param>
/// <param name="Position">Stop position of the nose wheel on the plan.</param>
/// <param name="Heading">True heading of the parked aircraft, rad (along the lead-in line, nose in).</param>
/// <param name="Kind">Parking position or gate.</param>
public readonly record struct Stand(string Ref, PlanPoint Position, double Heading, StandKind Kind);

/// <summary>A taxiway guidance sign mapped in OSM: position, facing (true heading of the face's normal, NaN when untagged) and inscription.</summary>
public readonly record struct OsmSign(PlanPoint Position, double Facing, string Text);

/// <summary>A service road centre line and its width, m.</summary>
public sealed record ServiceRoad(PlanPoint[] Points, double Width);

/// <summary>A runway-holding position from OSM (<c>aeroway=holding_position</c>).</summary>
/// <param name="Position">Plan position (on the taxiway centre line).</param>
/// <param name="Type">OSM <c>holding_position:type</c>: "runway", "ILS", "intermediate" or "".</param>
public readonly record struct HoldingPoint(PlanPoint Position, string Type);

/// <summary>What a building is, for its default height and material.</summary>
public enum BuildingKind : byte
{
    Generic,
    Terminal,
    Hangar,
    ControlTower,
    Industrial,
    Residential,
    Parking,
    Roof,
    JetBridge,

    /// <summary>Floodlight mast or its lamp head (generated, not from OSM).</summary>
    Mast,
}

/// <summary>An extruded building footprint (OSM <c>building=*</c>): outer ring on the plan, base and top heights above the ground.</summary>
public sealed record AirportBuilding(PlanPoint[] Footprint, double MinHeight, double Height, BuildingKind Kind, string Name)
{
    /// <summary>Roof colour from OSM <c>roof:colour</c>/<c>building:colour</c> when tagged (#rrggbb or a CSS name), else null.</summary>
    public string? Colour { get; init; }
}

/// <summary>
/// Everything of an aerodrome beyond its runways that comes from OpenStreetMap: taxiway centre lines,
/// aprons, stands, holding positions, buildings and the aerodrome boundary (© OpenStreetMap contributors, ODbL).
/// </summary>
public sealed class AirportFeatures
{
    public static readonly AirportFeatures Empty = new();

    public IReadOnlyList<TaxiwayPath> Taxiways { get; init; } = [];
    public IReadOnlyList<ApronArea> Aprons { get; init; } = [];
    public IReadOnlyList<Stand> Stands { get; init; } = [];
    public IReadOnlyList<HoldingPoint> HoldingPoints { get; init; } = [];
    public IReadOnlyList<AirportBuilding> Buildings { get; init; } = [];

    /// <summary>Aerodrome boundary outer rings (OSM <c>aeroway=aerodrome</c>), empty when unmapped.</summary>
    public IReadOnlyList<PlanPoint[]> Boundary { get; init; } = [];

    /// <summary>Taxiway guidance signs mapped in OSM (<c>aeroway=sign</c> with their inscription).</summary>
    public IReadOnlyList<OsmSign> Signs { get; init; } = [];

    /// <summary>Wind direction indicators mapped in OSM (<c>aeroway=windsock</c>).</summary>
    public IReadOnlyList<PlanPoint> Windsocks { get; init; } = [];

    /// <summary>Passenger boarding bridges (<c>aeroway=jet_bridge</c> centre lines, terminal end first when known).</summary>
    public IReadOnlyList<PlanPoint[]> JetBridges { get; init; } = [];

    /// <summary>Service roads inside the aerodrome (<c>highway=service</c>).</summary>
    public IReadOnlyList<ServiceRoad> ServiceRoads { get; init; } = [];

    /// <summary>Fences inside the aerodrome (<c>barrier=fence</c>).</summary>
    public IReadOnlyList<PlanPoint[]> Fences { get; init; } = [];

    /// <summary>Apron light masts mapped in OSM (<c>man_made=mast</c> tagged for lighting, <c>highway=street_lamp</c>, on an apron).</summary>
    public IReadOnlyList<PlanPoint> LightMasts { get; init; } = [];

    /// <summary>A copy with other taxiways (the factory adjusts their lights), everything else kept.</summary>
    public AirportFeatures WithTaxiways(IReadOnlyList<TaxiwayPath> taxiways) => new()
    {
        Taxiways = taxiways, Aprons = Aprons, Stands = Stands, HoldingPoints = HoldingPoints, Buildings = Buildings, Boundary = Boundary,
        Signs = Signs, Windsocks = Windsocks, JetBridges = JetBridges, ServiceRoads = ServiceRoads, Fences = Fences, LightMasts = LightMasts,
    };

    /// <summary>The features that stay when the taxiway network is synthesised (no OSM taxiways, aprons or stands).</summary>
    public AirportFeatures WithoutMovementArea() => new()
    {
        Buildings = Buildings, Boundary = Boundary, Windsocks = Windsocks, ServiceRoads = ServiceRoads, Fences = Fences,
    };

    /// <summary>True when OSM had a usable taxiway network (otherwise the layout synthesises one).</summary>
    public bool HasTaxiways => Taxiways.Any(t => t.Kind == TaxiwayPathKind.Taxiway);
}
