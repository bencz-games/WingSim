using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Physics.Contact;
using WingSim.World.Airports.Database;
using WingSim.World.Airports.Geometry;

namespace WingSim.World.Airports;

/// <summary>How much of an airport is loaded.</summary>
public enum AirportDetail
{
    /// <summary>Runways from OurAirports and their lights: what shows from far away at night.</summary>
    Lights,
    /// <summary>Everything: OSM taxiways, aprons, buildings, taxiway lights, surfaces for the gear.</summary>
    Full,
}

/// <summary>Runway condition reported for an airport (feeds the gear's RWYCC and contaminant inputs).</summary>
/// <param name="Rwycc">Runway condition code, 6 dry … 0 nil.</param>
/// <param name="ContaminantDepthMm">Standing water / slush depth, mm.</param>
/// <param name="Wetness">Visual wetness of the pavement, 0 dry … 1 flooded.</param>
public readonly record struct AirportRunwayCondition(int Rwycc, double ContaminantDepthMm, double Wetness)
{
    public static AirportRunwayCondition Dry => new(6, 0, 0);
}

/// <summary>
/// One airport in memory: its layout and lights, and the footprint the terrain is flattened to. It answers
/// the terrain contracts for points around it: <see cref="TryGetSurface"/> (pavement height, surface type)
/// and <see cref="TryFlatten"/> (terrain replaced by the airport's height field over the paved areas and
/// the runway strips, blended back into the natural terrain over a ring).
/// </summary>
public sealed class LoadedAirport
{
    /// <summary>Default distance beyond the footprint over which the airport height is kept before blending, m (<see cref="AirportLayout.TerrainFlatMargin"/>).</summary>
    public const double FlatMargin = 30;

    /// <summary>Default width of the blend ring between the flattened airport and the natural terrain, m (<see cref="AirportLayout.TerrainBlendRing"/>).</summary>
    public const double BlendRing = 300;

    /// <summary>Height of the lowest pavement layer above the flattened terrain and the step per layer (PavementMesh uses the same), m.</summary>
    public const double BaseLift = 0.01, LayerLift = 0.004;

    private readonly double _minLat, _maxLat, _minLon, _maxLon;
    private readonly int _seed; // roughness phases: fixed per airport

    public LoadedAirport(int databaseIndex, AirportEntry? info, AirportLayout layout, IReadOnlyList<AirportLight> lights, AirportDetail detail)
    {
        DatabaseIndex = databaseIndex;
        Info = info;
        Layout = layout;
        Lights = lights;
        Detail = detail;
        Footprint = BuildFootprint(layout);
        foreach (char c in layout.Code)
            _seed = _seed * 31 + c;
        // Geographic box of everything this airport affects (footprint plus the blend ring).
        double reach = layout.TerrainFlatMargin + layout.TerrainBlendRing + 10;
        var min = Footprint.MinCorner;
        double ext = Footprint.Extent;
        _minLat = double.MaxValue; _maxLat = double.MinValue; _minLon = double.MaxValue; _maxLon = double.MinValue;
        foreach (var (e, n) in new[] { (min.East - reach, min.North - reach), (min.East + ext + reach, min.North - reach),
                     (min.East - reach, min.North + ext + reach), (min.East + ext + reach, min.North + ext + reach) })
        {
            var g = Wgs84.EcefToGeodetic(layout.Frame.LocalToEcef(new Vec3d(e, n, 0)));
            _minLat = Math.Min(_minLat, g.Latitude); _maxLat = Math.Max(_maxLat, g.Latitude);
            _minLon = Math.Min(_minLon, g.Longitude); _maxLon = Math.Max(_maxLon, g.Longitude);
        }
    }

    /// <summary>Index in the airport database (−1 for synthetic airports).</summary>
    public int DatabaseIndex { get; }

    public AirportEntry? Info { get; }
    public AirportLayout Layout { get; }
    public IReadOnlyList<AirportLight> Lights { get; }
    public AirportDetail Detail { get; }

    /// <summary>Signs, windsocks, ILS antennas, approach light structures, fences and jet bridges (built on first use).</summary>
    public AirportFurniture Furniture => _furniture ??= AirportFurniture.Generate(Layout, Lights);

    private AirportFurniture? _furniture;

    /// <summary>Signed distance to the flattened area (pavement, unpaved runways, graded runway strips), m.</summary>
    public DistanceField Footprint { get; }

    /// <summary>Runway condition (default dry); set by the weather or the user.</summary>
    public AirportRunwayCondition Condition { get; set; } = AirportRunwayCondition.Dry;

    public string Code => Layout.Code;

    /// <summary>Geographic box of everything the airport affects (surfaces, footprint, blend ring), degrees.</summary>
    public (double South, double West, double North, double East) BoundsDegrees =>
        (_minLat * 180 / Math.PI, _minLon * 180 / Math.PI, _maxLat * 180 / Math.PI, _maxLon * 180 / Math.PI);

    /// <summary>True when the geographic point may be affected by this airport (cheap box test).</summary>
    public bool Covers(double latitudeRad, double longitudeRad) =>
        latitudeRad >= _minLat && latitudeRad <= _maxLat && longitudeRad >= _minLon && longitudeRad <= _maxLon;

    /// <summary>Plan position of a geodetic point.</summary>
    public PlanPoint ToPlan(double latitudeRad, double longitudeRad) =>
        PlanPoint.FromGeodetic(Layout.Frame, new GeodeticPosition(latitudeRad, longitudeRad, Layout.FieldElevation));

    /// <summary>Surface (pavement or unpaved runway) at a plan point: height (m, ellipsoidal) and type.</summary>
    public bool TryGetSurface(PlanPoint p, out double height, out SurfaceType surface, out SurfacePiece? piece)
    {
        if (!Layout.Surface.TryLocate(p, out var found))
        {
            height = 0;
            surface = SurfaceType.Grass;
            piece = null;
            return false;
        }
        piece = found;
        height = Layout.Elevation.Height(p) + (found.Visible ? BaseLift + LayerLift * found.Layer : 0) + Roughness(p, found);
        surface = found.Material.ToSurfaceType();
        return true;
    }

    /// <summary>
    /// Bumps of the surface under a point (<see cref="SurfaceRoughness"/>): runways in their own axes with their
    /// roughness index, other pavement in plan axes (IRI 2, taxiways and aprons are rougher than runways).
    /// </summary>
    private double Roughness(PlanPoint p, SurfacePiece piece)
    {
        if (piece.Kind is PavementKind.Runway or PavementKind.RunwayShoulder or PavementKind.BlastPad && piece.Owner < Layout.Runways.Count)
        {
            var r = Layout.Runways[piece.Owner];
            var d = p - Layout.ThresholdOf(r);
            var dir = PlanPoint.FromHeading(r.Runway.Heading);
            double along = PlanPoint.Dot(d, dir), across = d.East * dir.North - d.North * dir.East;
            return SurfaceRoughness.Height(along, across, r.RoughnessIri, _seed + piece.Owner);
        }
        double iri = piece.Material.IsPaved() ? 2.0 : SurfaceRoughness.TypicalIri(piece.Material);
        return SurfaceRoughness.Height(p.North, p.East, iri, _seed - 1);
    }

    /// <summary>Flattened terrain height at a plan point, blended with <paramref name="terrainHeight"/>; false outside the ring.</summary>
    public bool TryFlatten(PlanPoint p, double terrainHeight, out double height)
    {
        double d = Footprint.Covers(p) ? Footprint.Sample(p) : double.MaxValue;
        if (d >= Layout.TerrainFlatMargin + Layout.TerrainBlendRing)
        {
            height = terrainHeight;
            return false;
        }
        double airport = Layout.Elevation.Height(p);
        double x = Math.Clamp((d - Layout.TerrainFlatMargin) / Layout.TerrainBlendRing, 0, 1);
        double w = x * x * (3 - 2 * x);
        height = airport + (terrainHeight - airport) * w;
        return true;
    }

    /// <summary>
    /// The area the terrain is flattened to: visible pavement, unpaved runways and every runway's graded
    /// strip (Annex 14 3.4.8: 75 m either side of the centre line on code 3/4 instrument runways, 40 m on
    /// smaller ones, 60 m beyond the ends).
    /// </summary>
    private static DistanceField BuildFootprint(AirportLayout layout)
    {
        var (min, max) = layout.Surface.Bounds;
        foreach (var r in layout.Runways)
        {
            var t = layout.ThresholdOf(r);
            foreach (var p in new[] { t, t + PlanPoint.FromHeading(r.Runway.Heading) * r.Runway.Length })
            {
                min = new PlanPoint(Math.Min(min.East, p.East - 150), Math.Min(min.North, p.North - 150));
                max = new PlanPoint(Math.Max(max.East, p.East + 150), Math.Max(max.North, p.North + 150));
            }
        }
        double margin = layout.TerrainFlatMargin + layout.TerrainBlendRing + 50;
        double extent = Math.Max(max.East - min.East, max.North - min.North) + 2 * margin;
        int size = Math.Clamp((int)Math.Ceiling(extent / 6.0), 64, 1024);
        double cell = extent / size;
        var centre = (min + max) * 0.5;
        var corner = new PlanPoint(centre.East - extent * 0.5, centre.North - extent * 0.5);
        var surface = layout.Surface;
        return DistanceField.Build(corner, cell, size, cover =>
        {
            var v = surface.Vertices;
            var idx = surface.Indices;
            foreach (var piece in surface.Pieces)
            {
                for (int i = piece.FirstIndex; i < piece.FirstIndex + piece.IndexCount; i += 3)
                    cover.Triangle(v[idx[i]].Position, v[idx[i + 1]].Position, v[idx[i + 2]].Position);
            }
            for (int i = 0; i < layout.Runways.Count; i++)
            {
                var r = layout.Runways[i];
                double half = r.Runway.Length >= 1200 ? 75 : 40;
                cover.Rectangle(new PavementElement(PavementKind.Runway, layout.ThresholdOf(r), r.Runway.Heading, -60, r.Runway.Length + 60, half, i));
            }
        });
    }
}
