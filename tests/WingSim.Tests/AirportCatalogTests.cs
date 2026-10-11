using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.World.Airports;

namespace WingSim.Tests;

/// <summary>The catalog contract the flight-setup screen relies on, checked on the synthetic stub.</summary>
public class AirportCatalogTests
{
    private readonly SyntheticAirportCatalog _catalog = new();

    [Theory]
    [InlineData("xwsf")]
    [InlineData("WingSim")]
    [InlineData("guarulhos")]
    [InlineData("SBGR")]
    [InlineData("")]
    public void SearchFindsTheFieldByIdentNameOrCity(string query)
    {
        var results = _catalog.Search(query);
        Assert.Single(results);
        Assert.Equal(SyntheticAirportCatalog.Ident, results[0].Ident);
    }

    [Fact]
    public void SearchWithoutMatchIsEmpty() => Assert.Empty(_catalog.Search("KJFK"));

    [Fact]
    public void RunwayEndsAreReciprocal()
    {
        var ends = _catalog.GetRunways("xwsf");
        Assert.Equal(2, ends.Count);
        Assert.Equal("07", ends[0].Designator);      // 074° true (the synthesised markings use true headings)
        Assert.Equal("25", ends[0].ReciprocalDesignator);
        Assert.Equal(74, ends[0].HeadingDeg, 1e-9);
        Assert.Equal(254, ends[1].HeadingDeg, 1e-9);
        // The far threshold is one runway length away.
        double d = (Wgs84.GeodeticToEcef(ends[0].Threshold) - Wgs84.GeodeticToEcef(ends[1].Threshold)).Length;
        Assert.Equal(ends[0].Length, d, 0.01);
        Assert.Empty(_catalog.GetRunways("NONE"));
    }

    [Fact]
    public void WorldFromTheCatalogHasOneRunwayAndTheSynthesisedApron()
    {
        var airport = _catalog.GetAirport("XWSF")!;
        var (world, layout) = AirportWorldFactory.Build(airport, _catalog.GetRunways(airport.Ident));
        Assert.Single(world.Runways);       // one physical runway from two ends
        Assert.Equal("07", world.Runways[0].Name);
        Assert.Equal(SyntheticAirportCatalog.FieldElevation, world.FieldElevation);
        Assert.Same(layout, world.Layout);
        Assert.Single(layout.Aprons);
    }

    [Fact]
    public void StandsLieOnTheApronFacingAwayFromTheTaxilane()
    {
        var stands = _catalog.GetParking("XWSF");
        Assert.Equal(12, stands.Count); // 600 m apron, 48 m spacing
        var airport = _catalog.GetAirport("XWSF")!;
        var (_, layout) = AirportWorldFactory.Build(airport, _catalog.GetRunways(airport.Ident));
        var apron = layout.Aprons[0];
        foreach (var stand in stands)
        {
            var p = PlanPoint.FromGeodetic(layout.Frame, stand.Position);
            Assert.True(layout.TryGetPavement(p, out var element), stand.Name);
            Assert.Equal(PavementKind.Apron, element.Kind);
            Assert.Equal(MathUtil.Wrap2Pi(apron.Heading + Math.PI / 2), stand.Heading, 1e-9);
            Assert.Equal(ParkingKind.Stand, stand.Kind);
        }
        // Distinct positions, one spacing apart.
        var a = PlanPoint.FromGeodetic(layout.Frame, stands[0].Position);
        var b = PlanPoint.FromGeodetic(layout.Frame, stands[1].Position);
        Assert.Equal(apron.StandSpacing, PlanPoint.Distance(a, b), 0.01);
    }
}
