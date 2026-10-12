using System.Runtime.CompilerServices;
using WingSim.World.Airports;
using WingSim.World.Airports.Geometry;

namespace WingSim.World.City;

/// <summary>Buildings the city layer must not draw because another renderer already does (a point in degrees).</summary>
public interface ICityExclusion
{
    bool Excludes(double latitudeDeg, double longitudeDeg);
}

/// <summary>
/// The airports' own buildings (W3: terminals, hangars, towers with their airport materials, from the same OSM data)
/// win over the city's copy: a city building whose footprint centroid lies inside a building of a fully loaded airport
/// is skipped. When an airport loads or unloads, the terrain under it is reloaded (<see cref="AirportSet.Changed"/>),
/// which makes the city rebuild the meshes there. Each airport's footprints are indexed in a 50 m grid once.
/// Thread-safe (mesh workers).
/// </summary>
public sealed class CityAirportExclusion(AirportSet airports) : ICityExclusion
{
    private const double Cell = 50;

    private sealed class Index
    {
        public readonly Dictionary<(int, int), List<int>> Grid = [];
        public required IReadOnlyList<AirportBuilding> Buildings { get; init; }
    }

    private readonly ConditionalWeakTable<LoadedAirport, Index> _indices = [];

    public bool Excludes(double latitudeDeg, double longitudeDeg)
    {
        double lat = latitudeDeg * Math.PI / 180, lon = longitudeDeg * Math.PI / 180;
        foreach (var a in airports.Airports)
        {
            if (a.Detail != AirportDetail.Full || !a.Covers(lat, lon))
                continue;
            var index = _indices.GetValue(a, Build);
            var p = a.ToPlan(lat, lon);
            if (!index.Grid.TryGetValue(((int)Math.Floor(p.East / Cell), (int)Math.Floor(p.North / Cell)), out var list))
                continue;
            foreach (int i in list)
            {
                if (Polygons.Contains(index.Buildings[i].Footprint, p))
                    return true;
            }
        }
        return false;
    }

    private static Index Build(LoadedAirport airport)
    {
        var buildings = airport.Layout.Features.Buildings;
        var index = new Index { Buildings = buildings };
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
