using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.World.Airports;

/// <summary>
/// Builds the simulated aerodrome (ground provider + layout) from catalog data. Until real layouts are
/// imported (docs/WORLD_DATA.md) every runway of the airport is paved and lit, and the taxiways and apron are
/// synthesised around the longest one (<see cref="AirportLayout.Synthesize"/>).
/// </summary>
public static class AirportWorldFactory
{
    /// <summary>The flat world at the airport's elevation with all its runways and the layout.</summary>
    public static (FlatAirportWorld World, AirportLayout Layout) Build(AirportInfo airport, IReadOnlyList<RunwayEndInfo> runwayEnds)
    {
        ArgumentNullException.ThrowIfNull(airport);
        ArgumentNullException.ThrowIfNull(runwayEnds);
        double elevation = airport.Elevation;
        var runways = PhysicalRunways(runwayEnds, elevation);
        if (runways.Count == 0)
            throw new ArgumentException($"{airport.Ident} has no runways.", nameof(runwayEnds));

        int main = 0;
        for (int i = 1; i < runways.Count; i++)
        {
            if (runways[i].Length > runways[main].Length)
                main = i;
        }
        var reference = airport.Reference;
        var synthesized = AirportLayout.Synthesize(reference, elevation, runways[main]);
        var runwayLayouts = new List<RunwayLayout>(runways.Count) { synthesized.Runways[0] };
        for (int i = 0; i < runways.Count; i++)
        {
            if (i == main)
                continue;
            var r = runways[i];
            runwayLayouts.Add(new RunwayLayout(r,
                new RunwayEnd(RunwayEnd.DesignatorFor(r.Heading)),
                new RunwayEnd(RunwayEnd.DesignatorFor(r.Heading + Math.PI))));
        }
        var layout = runwayLayouts.Count == 1
            ? synthesized
            : new AirportLayout(reference, elevation, runwayLayouts, synthesized.Taxiways, synthesized.Aprons);

        var world = new FlatAirportWorld(reference, elevation);
        foreach (var r in runways)
            world.AddRunway(r);
        world.Layout = layout;
        return (world, layout);
    }

    /// <summary>One <see cref="Runway"/> per physical runway, from its first listed end.</summary>
    public static List<Runway> PhysicalRunways(IReadOnlyList<RunwayEndInfo> ends, double elevation)
    {
        ArgumentNullException.ThrowIfNull(ends);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<Runway>();
        foreach (var end in ends)
        {
            if (!taken.Add(end.Designator))
                continue;
            taken.Add(end.ReciprocalDesignator);
            list.Add(ToRunway(end, elevation));
        }
        return list;
    }

    /// <summary>The runway seen from one end: threshold, heading and the length ahead of it.</summary>
    public static Runway ToRunway(RunwayEndInfo end, double elevation)
    {
        ArgumentNullException.ThrowIfNull(end);
        return new Runway(end.Designator, end.Threshold with { Height = elevation }, end.Heading, end.Length, end.Width);
    }

    /// <summary>
    /// The nose-in stands painted on the layout's aprons (one per lead-in line, as Pavement.fx draws them):
    /// the nose stop point 14 m before the apron edge, facing away from the taxilane.
    /// </summary>
    public static List<ParkingInfo> Stands(AirportLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var stands = new List<ParkingInfo>();
        foreach (var apron in layout.Aprons)
        {
            if (apron.StandSpacing <= 0)
                continue;
            int count = (int)Math.Floor(apron.Length / apron.StandSpacing);
            var along = PlanPoint.FromHeading(apron.Heading);
            var right = PlanPoint.RightOf(apron.Heading);
            double heading = MathUtil.Wrap2Pi(apron.Heading + Math.PI / 2);
            for (int k = 0; k < count; k++)
            {
                var p = apron.Origin + along * ((k + 0.5) * apron.StandSpacing) + right * (apron.Depth - StopBarInset);
                var ecef = layout.Frame.LocalToEcef(new Vec3d(p.East, p.North, 0));
                var position = Wgs84.EcefToGeodetic(ecef) with { Height = layout.FieldElevation };
                stands.Add(new ParkingInfo($"Stand {stands.Count + 1}", position, heading, ParkingKind.Stand,
                    apron.StandSpacing - StandClearance));
            }
        }
        return stands;
    }

    /// <summary>Distance of the stop bar from the far edge of the apron, m (Pavement.fx <c>ApronMarkings</c>).</summary>
    private const double StopBarInset = 14;

    /// <summary>Wingtip clearance between adjacent stands, m (ICAO Annex 14 3.13.6, code C: 4.5 m; rounded up).</summary>
    private const double StandClearance = 7.5;
}
