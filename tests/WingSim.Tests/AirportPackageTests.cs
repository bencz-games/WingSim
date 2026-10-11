using WingSim.Core.Mathematics;
using WingSim.Physics.Contact;
using WingSim.World;
using WingSim.World.Airports;
using WingSim.World.Airports.Database;
using WingSim.World.Airports.Packages;

namespace WingSim.Tests;

/// <summary>
/// Airport packages (data/airports/&lt;ICAO&gt;), runway profiles and surface roughness: Lukla's sloped
/// runway (VNLK, 527 m at 11.7 %) is the reference case.
/// </summary>
public class AirportPackageTests
{
    private static AirportPackage Lukla() =>
        AirportPackage.Load(Path.Combine(AppContext.BaseDirectory, "data", "airports", "VNLK", "airport.json"));

    /// <summary>VNLK as OurAirports publishes it (public domain): 06/24, 1 729 × 98 ft, asphalt, unlit, 9 134 / 9 334 ft.</summary>
    private static (AirportEntry Airport, RunwayEntry Runway) LuklaData()
    {
        var airport = new AirportEntry(0, "VNLK", AirportType.MediumAirport, "Tenzing-Hillary Airport", 27.686768, 86.729479, 9380,
            "NP", "NP-P1", "Lukla", true, "VNLK", "LUA", "VNLK", "", 0);
        var runway = new RunwayEntry(1729, 98, "asphalt", RunwaySurface.Asphalt, false, false,
            new RunwayEndEntry("06", 27.685678, 86.727219, 9134, 60, 0, false),
            new RunwayEndEntry("24", 27.688025, 86.731718, 9334, 240, 0, false));
        return (airport, runway);
    }

    [Fact]
    public void LuklaPackageParsesAndDescribesTheRunway()
    {
        var p = Lukla();
        Assert.Equal("VNLK", p.Icao);
        Assert.Equal(60, p.TerrainBlendRingM);
        var r = Assert.Single(p.Runways);
        Assert.NotNull(p.FindRunway("24", "06"));
        Assert.Equal(5, r.Profile.Count);
        Assert.Equal(PavementMaterial.Asphalt, r.Surface);
        Assert.Equal(RunwayMarkingClass.Visual, r.EndSettings["06"].Markings);
        Assert.Equal(ApproachLightingSystem.None, r.EndSettings["06"].Approach);
        Assert.Equal(0, r.EndSettings["06"].PapiUnits);
    }

    [Fact]
    public void LuklaDepartsOn24AndLandsOn06()
    {
        // One-way operation (CAAN): landings uphill on 06, take-offs downhill on 24. The catalog lists the
        // default departure first, and an approach start flies to the end that takes landings.
        var (airport, runway) = LuklaData();
        var layout = AirportLayoutFactory.Build(airport, [runway], null, null, Lukla());
        var r = Assert.Single(layout.Runways);
        Assert.False(r.Primary.Departures);
        Assert.True(r.Primary.Arrivals);
        Assert.True(r.Reciprocal.Departures);
        Assert.False(r.Reciprocal.Arrivals);
        var ends = AirportCatalog.RunwayEnds(layout);
        Assert.Equal("24", ends[0].Designator);
        Assert.False(ends[0].Arrivals);
        Assert.Equal("06", ends[1].Designator);
        Assert.True(ends[1].Arrivals);
        Assert.Empty(layout.Floodlighting.Masts); // unlit aerodrome
        // The approach start flies the published path: the package's 4° and the 50 ft threshold crossing height.
        Assert.Equal(4.0, ends[1].GlideSlopeDeg ?? 0, 1e-9);
        Assert.Equal(15, ends[1].ThresholdCrossingHeight, 1e-9);
    }

    [Fact]
    public void LuklaRunwayFollowsItsProfile()
    {
        var (airport, runway) = LuklaData();
        var layout = AirportLayoutFactory.Build(airport, [runway], null, null, Lukla());
        var r = Assert.Single(layout.Runways);
        Assert.Equal("06", r.Primary.Designator);
        Assert.Equal(527, r.Runway.Length, 2.0);
        Assert.Equal(30, r.Runway.Width, 1e-9);
        Assert.False(r.Lighted);
        Assert.Empty(AirportLightingGenerator.Generate(layout));
        Assert.Equal(60, layout.TerrainBlendRing);

        // Through every surveyed point, rising all the way, steeper in the upper half, 11.6 % on average.
        var t = layout.ThresholdOf(r);
        var dir = PlanPoint.FromHeading(r.Runway.Heading);
        foreach (var (d, ft) in new[] { (0.0, 9134.0), (100, 9150), (230, 9192), (380, 9262) })
            Assert.Equal(ft * 0.3048, layout.Elevation.CentrelineHeight(0, d), 0.01);
        double previous = double.MinValue;
        for (double s = 0; s <= r.Runway.Length; s += 5)
        {
            double h = layout.Elevation.Height(t + dir * s);
            Assert.True(h >= previous - 1e-6);
            previous = h;
        }
        double SlopeAt(double s) => (layout.Elevation.Height(t + dir * (s + 5)) - layout.Elevation.Height(t + dir * (s - 5))) / 10;
        Assert.InRange(SlopeAt(50), 0.02, 0.08);
        Assert.InRange(SlopeAt(400), 0.12, 0.20);
        Assert.Equal((9334 - 9134) * 0.3048 / r.Runway.Length, (r.ReciprocalEndHeight - r.PrimaryEndHeight) / r.Runway.Length, 0.01);
        // The fitted plane may follow the runway's slope (it is not held to 2 %).
        var (ge, gn) = layout.Elevation.PlaneGradient;
        Assert.True(Math.Sqrt(ge * ge + gn * gn) > 0.05);

        // The gear rolls on that profile.
        var set = new AirportSet();
        set.Add(new LoadedAirport(-1, airport, layout, [], AirportDetail.Full));
        var world = new AirportWorld(set, layout.FieldElevation);
        var low = world.Query(layout.Frame.LocalToEcef(new Vec3d((t + dir * 50).East, (t + dir * 50).North, 30)));
        var high = world.Query(layout.Frame.LocalToEcef(new Vec3d((t + dir * 450).East, (t + dir * 450).North, 30)));
        Assert.Equal(SurfaceType.Asphalt, low.Surface);
        Assert.True(high.GroundElevation - low.GroundElevation > 40);
    }

    [Fact]
    public void ProfileFromTheSecondEndIsFlipped()
    {
        var (airport, runway) = LuklaData();
        var package = Lukla();
        var flipped = package with
        {
            Runways =
            [
                package.Runways[0] with
                {
                    Ends = ["24", "06"],
                    Profile = [new ProfileSample(0, 9334), new ProfileSample(527, 9134)],
                    CrossSlopePct = 2,
                },
            ],
        };
        var layout = AirportLayoutFactory.Build(airport, [runway], null, null, flipped);
        var r = layout.Runways[0];
        Assert.Equal(9134 * 0.3048, r.PrimaryEndHeight, 0.01); // 06 end, low
        Assert.Equal(9334 * 0.3048, r.ReciprocalEndHeight, 0.01);
        Assert.Equal(-0.02, r.CrossSlope, 1e-12); // right of 24 lower = left of 06 lower
    }

    [Fact]
    public void MonotoneCubicKeepsMonotoneDataMonotone()
    {
        var c = new MonotoneCubic([0, 10, 20, 30], [0, 0.1, 5, 5.2]);
        double previous = double.MinValue;
        for (double x = -5; x <= 35; x += 0.25)
        {
            double y = c.Evaluate(x);
            Assert.True(y >= previous - 1e-12);
            Assert.InRange(y, 0, 5.2);
            previous = y;
        }
        Assert.Equal(0.1, c.Evaluate(10), 1e-12);
        Assert.Equal(5, c.Evaluate(20), 1e-12);
        Assert.Equal(0.02, new MonotoneCubic([0, 100], [0, 2]).Slope(50), 1e-12); // two points: a line
    }

    [Fact]
    public void RoughnessHasTheIsoSpectrumLevelAndIsDeterministic()
    {
        foreach (double iri in new[] { 1.5, 6.0 })
        {
            double sum = 0, sum2 = 0;
            int n = 0;
            for (double s = 0; s < 4000; s += 0.25)
            {
                double h = SurfaceRoughness.Height(s, 0, iri, 7);
                sum += h;
                sum2 += h * h;
                n++;
            }
            double mean = sum / n, rms = Math.Sqrt(sum2 / n - mean * mean);
            double expected = SurfaceRoughness.Rms(iri);
            Assert.InRange(rms, expected * 0.6, expected * 1.4);
            Assert.True(Math.Abs(mean) < expected * 0.3);
        }
        // Good pavement: millimetres; grass: about a centimetre.
        Assert.InRange(SurfaceRoughness.Rms(1.5), 0.001, 0.004);
        Assert.InRange(SurfaceRoughness.Rms(6), 0.004, 0.015);
        Assert.Equal(SurfaceRoughness.Height(123.4, 2, 3, 11), SurfaceRoughness.Height(123.4, 2, 3, 11));
        Assert.NotEqual(SurfaceRoughness.Height(123.4, 2, 3, 11), SurfaceRoughness.Height(123.4, 2, 3, 12));
        Assert.Equal(0, SurfaceRoughness.Height(5, 0, 0, 1));
        // The two main gears (3 m either side) see related, not identical, bumps.
        Assert.NotEqual(SurfaceRoughness.Height(500, -3, 3, 5), SurfaceRoughness.Height(500, 3, 3, 5));
    }
}
