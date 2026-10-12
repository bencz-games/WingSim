using System.Runtime.CompilerServices;
using WingSim.World.Airports;
using WingSim.World.Airports.Geometry;

namespace WingSim.World.City;

/// <summary>Buildings the city layer must not draw because another renderer already does, or nothing belongs there.</summary>
public interface ICityExclusion
{
    /// <summary>True when a building with this bounding box (degrees) must be skipped.</summary>
    bool Excludes(double south, double west, double north, double east);
}

/// <summary>
/// The airports win over the city (W3 draws their terminals, hangars and jet bridges with their own materials). A city
/// building — from OSM or procedural — is skipped when, for a fully loaded airport, its box's centre or a corner lies
/// inside the aerodrome boundary (OSM <c>aeroway=aerodrome</c>, <see cref="AirportFeatures.Boundary"/>), within
/// <see cref="PavementClearance"/> of the flattened area (pavement, unpaved runways, graded strips:
/// <see cref="LoadedAirport.Footprint"/>), or inside one of the airport's buildings. The bake already drops what lies on
/// OSM aerodromes; this also covers airports without a mapped boundary and data baked before. When an airport loads or
/// unloads, the terrain under it is reloaded (<see cref="AirportSet.Changed"/>), which makes the city rebuild the meshes
/// there. Thread-safe (mesh workers); each airport's footprints are indexed in a 50 m grid once.
/// </summary>
public sealed class CityAirportExclusion(AirportSet airports) : ICityExclusion
{
    /// <summary>No city building within this distance of an airport's flattened area, m.</summary>
    public const double PavementClearance = 25;

    private const double Cell = 50;

    private sealed class Index
    {
        public readonly Dictionary<(int, int), List<int>> Grid = [];
        public required IReadOnlyList<AirportBuilding> Buildings { get; init; }
        public required IReadOnlyList<PlanPoint[]> Boundary { get; init; }
    }

    private readonly ConditionalWeakTable<LoadedAirport, Index> _indices = [];

    public bool Excludes(double south, double west, double north, double east)
    {
        double lat0 = (south + north) * 0.5 * Math.PI / 180, lon0 = (west + east) * 0.5 * Math.PI / 180;
        foreach (var a in airports.Airports)
        {
            if (a.Detail != AirportDetail.Full || !a.Covers(lat0, lon0) && !a.Covers(south * Math.PI / 180, west * Math.PI / 180) && !a.Covers(north * Math.PI / 180, east * Math.PI / 180))
                continue;
            var index = _indices.GetValue(a, Build);
            if (Hit(a, index, (south + north) * 0.5, (west + east) * 0.5, centre: true)
                || Hit(a, index, south, west, false) || Hit(a, index, south, east, false) || Hit(a, index, north, west, false) || Hit(a, index, north, east, false))
                return true;
        }
        return false;
    }

    private static bool Hit(LoadedAirport a, Index index, double latDeg, double lonDeg, bool centre)
    {
        var p = a.ToPlan(latDeg * Math.PI / 180, lonDeg * Math.PI / 180);
        foreach (var ring in index.Boundary)
        {
            if (Polygons.Contains(ring, p))
                return true;
        }
        if (a.Footprint.Covers(p) && a.Footprint.Sample(p) < PavementClearance)
            return true;
        if (!centre || !index.Grid.TryGetValue(((int)Math.Floor(p.East / Cell), (int)Math.Floor(p.North / Cell)), out var list))
            return false;
        foreach (int i in list)
        {
            if (Polygons.Contains(index.Buildings[i].Footprint, p))
                return true;
        }
        return false;
    }

    private static Index Build(LoadedAirport airport)
    {
        var buildings = airport.Layout.Features.Buildings;
        var index = new Index { Buildings = buildings, Boundary = [.. airport.Layout.Features.Boundary.Where(r => r.Length >= 3)] };
        for (int i = 0; i < buildings.Count; i++)
        {
            var ring = buildings[i].Footprint;
            if (ring.Length < 3)
                continue;
            double w = ring.Min(q => q.East), e = ring.Max(q => q.East), s = ring.Min(q => q.North), n = ring.Max(q => q.North);
            for (int x = (int)Math.Floor(w / Cell); x <= (int)Math.Floor(e / Cell); x++)
            {
                for (int y = (int)Math.Floor(s / Cell); y <= (int)Math.Floor(n / Cell); y++)
                {
                    if (!index.Grid.TryGetValue((x, y), out var list))
                        index.Grid[(x, y)] = list = [];
                    list.Add(i);
                }
            }
        }
        return index;
    }
}
