using System.Globalization;
using System.Text.Json;
using WingSim.World.Airports;
using WingSim.World.City.Osm;

namespace WingSim.World.City;

/// <summary>One box of a landmark model: centre offset (m, across and along the facing), size (m), heights above the ground (m).</summary>
public readonly record struct LandmarkBox(double Across, double Along, double Width, double Depth, double Bottom, double Top);

/// <summary>A landmark model attached to an OSM node: boxes in the frame of its facing direction, and its material.</summary>
public sealed record LandmarkModel(long NodeId, string Name, double HeadingDeg, IReadOnlyList<LandmarkBox> Boxes, FacadeMaterial Material, int? Colour);

/// <summary>
/// Shapes for famous structures that OpenStreetMap maps only as a node (Christ the Redeemer is a <c>man_made=monument</c>
/// point with no height): <c>data/world/landmarks.json</c> gives a few boxes with published dimensions, applied by the
/// bake to the node with that id. Data, not code: adding a landmark is an entry in the file, each with its source.
/// </summary>
public static class LandmarkModels
{
    /// <summary>Reads the file; an empty list when it does not exist.</summary>
    public static IReadOnlyList<LandmarkModel> Load(string path)
    {
        if (!File.Exists(path))
            return [];
        using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var list = new List<LandmarkModel>();
        foreach (var e in doc.RootElement.GetProperty("landmarks").EnumerateArray())
        {
            string osm = e.GetProperty("osm").GetString() ?? "";
            if (!osm.StartsWith("node/", StringComparison.Ordinal))
                throw new InvalidDataException($"landmarks.json: only OSM nodes are supported ('{osm}').");
            long id = long.Parse(osm[5..], CultureInfo.InvariantCulture);
            var boxes = new List<LandmarkBox>();
            foreach (var b in e.GetProperty("boxes").EnumerateArray())
            {
                boxes.Add(new LandmarkBox(Get(b, "across"), Get(b, "along"), Get(b, "width"), Get(b, "depth"), Get(b, "bottom"), Get(b, "top")));
            }
            var material = BuildingTags.ParseMaterial(e.TryGetProperty("material", out var m) ? m.GetString() : null) ?? FacadeMaterial.Stone;
            int? colour = e.TryGetProperty("colour", out var c) ? BuildingTags.ParseColour(c.GetString()) : null;
            list.Add(new LandmarkModel(id, e.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "", Get(e, "heading"), boxes, material, colour));
        }
        return list;

        static double Get(JsonElement o, string name) => o.TryGetProperty(name, out var v) ? v.GetDouble() : 0;
    }

    /// <summary>The buildings (one per box) of a model placed at a node.</summary>
    public static IEnumerable<BakedBuilding> Place(LandmarkModel model, OsmPointFeature node)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(node);
        double h = model.HeadingDeg * Math.PI / 180;
        var along = PlanPoint.FromHeading(h);
        var across = PlanPoint.RightOf(h);
        foreach (var box in model.Boxes)
        {
            var c = across * box.Across + along * box.Along;
            var a = across * (0.5 * box.Width);
            var d = along * (0.5 * box.Depth);
            PlanPoint[] corners = [c - a - d, c + a - d, c + a + d, c - a + d];
            var ring = corners.Select(p => FootprintGeometry.ToGeodetic(p, node.Lat, node.Lon)).ToList();
            ring.Add(ring[0]);
            var (lat, lon) = FootprintGeometry.ToGeodetic(c, node.Lat, node.Lon);
            var flags = BuildingTraits.HeightTagged | BuildingTraits.Landmark | BuildingTraits.Part;
            if (model.Colour is not null)
                flags |= BuildingTraits.WallColourTagged | BuildingTraits.RoofColourTagged;
            yield return new BakedBuilding
            {
                Record = new CityBuilding
                {
                    OsmId = node.Id, Height = (float)box.Top, MinHeight = (float)box.Bottom, Class = BuildingClass.Tower, Roof = RoofShape.Flat,
                    Material = model.Material, Flags = flags, WallColour = model.Colour ?? 0, RoofColour = model.Colour ?? 0,
                },
                Rings = [[.. ring]], CentroidLat = lat, CentroidLon = lon,
            };
        }
    }
}
