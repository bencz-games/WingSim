using WingSim.Aircraft.Packages;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.Simulation;
using WingSim.World;
using WingSim.World.Airports;
using WingSim.World.Airports.Database;
using WingSim.World.Airports.Osm;

namespace WingSim.Tests;

/// <summary>
/// A runway start lines the aircraft up at the start of the take-off run available — the runway end, where a
/// displaced threshold's pavement (the arrows) is available for take-off — after a 90° turn onto the centre line
/// from the end, as a real full-length line-up would: not 60 m in, and not with the nose on the threshold markings.
/// </summary>
public class RunwayLineUpTests
{
    // SBGR 10L/28R (OurAirports) with a 300 ft displaced threshold on 10L.
    private static readonly AirportEntry Guarulhos = new(0, "SBGR", AirportType.LargeAirport, "Guarulhos", -23.431944, -46.467778, 2459,
        "BR", "BR-SP", "São Paulo", true, "SBGR", "GRU", "SBGR", "", -21.5);

    private static readonly RunwayEntry Displaced10L = new(12139, 148, "ASP", RunwaySurface.Asphalt, true, false,
        new RunwayEndEntry("10L", -23.434059, -46.482548, 2445, 74, 300, true),
        new RunwayEndEntry("28R", -23.425043, -46.449203, 2440, 254, 0, true));

    private static (double Wheelbase, double NoseGearAheadOfCg) Gear737()
    {
        var world = new FlatAirportWorld(SimHarness.Airport, fieldElevation: 0);
        var dir = Path.Combine(AppContext.BaseDirectory, "data", "aircraft", "b737-max8");
        using var entity = AircraftEntity.Create(AircraftPackage.Load(dir), world, new AtmosphereModel(), new WindModel());
        return entity.GearBase() ?? throw new InvalidOperationException("the 737 has gear struts");
    }

    [Fact]
    public void The737LinesUpWithItsMainGear16MetresFromTheEnd()
    {
        var (wheelbase, noseAhead) = Gear737();
        Assert.Equal(15.695, wheelbase, 1e-3); // 737 MAX 8 wheelbase (Boeing D6-58325-6: 15.6 m)
        // Entry taxiway centre 11.5 m in, nose gear on a 50° steering arc of wheelbase / sin 50° = 20.5 m.
        Assert.Equal(32.0, RunwayLineUp.NoseGearDistance(wheelbase), 0.1);
        Assert.Equal(16.3, RunwayLineUp.MainGearDistance(wheelbase), 0.1);
        double cg = RunwayLineUp.NoseGearDistance(wheelbase) - noseAhead;
        Assert.Equal(17.5, cg, 1.0); // AirportSession.LinedUpCg, the default without gear data
    }

    [Fact]
    public void LineUpIsAtTheRunwayEndBeforeADisplacedThreshold()
    {
        var layout = AirportLayoutFactory.Build(Guarulhos, [Displaced10L], (OsmData?)null);
        var r = layout.Runways[0];
        Assert.Equal(300 * 0.3048, r.Primary.DisplacedThreshold, 0.01);
        var (wheelbase, noseAhead) = Gear737();
        foreach (bool reciprocal in new[] { false, true })
        {
            var (start, dir) = RunwayLineUp.TakeoffRunStart(layout, r, reciprocal);
            var end = reciprocal ? layout.ThresholdOf(r) + PlanPoint.FromHeading(r.Runway.Heading) * r.Runway.Length : layout.ThresholdOf(r);
            Assert.True(PlanPoint.Distance(start, end) < 1e-6, "the take-off run starts at the runway end");
            var cg = RunwayLineUp.Position(layout, r, reciprocal, wheelbase, noseAhead);
            double along = PlanPoint.Dot(cg - start, dir);
            Assert.Equal(RunwayLineUp.NoseGearDistance(wheelbase) - noseAhead, along, 1e-6);
            Assert.Equal(0, dir.East * (cg - start).North - dir.North * (cg - start).East, 1e-6); // on the centre line
            // The nose (datum 4.05 m ahead of the nose gear) stays behind the landing threshold and its markings.
            double nose = along + noseAhead + 4.05;
            double threshold = (reciprocal ? r.Reciprocal : r.Primary).DisplacedThreshold;
            if (threshold > 0)
                Assert.True(nose < threshold, $"nose {nose:0.0} m from the end, threshold at {threshold:0.0} m");
        }
    }
}
