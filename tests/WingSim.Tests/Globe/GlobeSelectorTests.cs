using Microsoft.Xna.Framework;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Globe;
using WingSim.Environment.Celestial;
using WingSim.Environment.Weather;
using WingSim.Simulation.Setup;
using WingSim.World.Airports;
using WingSim.World.Airports.Database;
using Xunit.Abstractions;

namespace WingSim.Tests.Globe;

/// <summary>
/// The flight setup's globe airport selector (Engine/Globe, Game/Menus/LocationGlobe): the camera's projection and picking
/// agree with each other and with the GPU matrix, direct manipulation keeps the ground under the pointer, the fly-to
/// follows the optimal zoom-and-pan path, markers show by class and range and never through the Earth, the runway in use
/// follows the wind, the frequencies survive the database, and — the acceptance test — an airport picked on the globe
/// starts exactly the same flight as the same airport found by the search. Airports: the OurAirports fixture
/// (Data/OurAirports: KJFK, LOWI, SBGR, SBSP, a strip and a heliport).
/// </summary>
public sealed class GlobeSelectorTests(ITestOutputHelper output)
{
    private static readonly Lazy<AirportDatabase> s_db = new(() =>
        AirportDatabaseBuilder.BuildFromDirectory(Path.Combine(AppContext.BaseDirectory, "Data", "OurAirports")));

    private static AirportCatalog Catalog() => new(s_db.Value);

    private const int Width = 1600, Height = 900;

    private static GeodeticPosition Position(AirportCatalog catalog, string code) => catalog.GetAirport(code)!.Reference;

    [Fact]
    public void SunDirectionMatchesTheAlmanac()
    {
        var utc = new DateTime(2026, 10, 15, 17, 5, 0, DateTimeKind.Utc);
        var sun = SunPosition.DirectionEcef(utc);
        Assert.Equal(1, sun.Length, 12);
        foreach (var (lat, lon) in new[] { (-23.43, -46.47), (47.26, 11.34), (40.64, -73.78), (-8.6, -72.0) })
        {
            var p = GeodeticPosition.FromDegrees(lat, lon, 0);
            var almanac = SunPosition.Compute(utc, p.Latitude, p.Longitude);
            if (almanac.Elevation < 10 * Math.PI / 180)
                continue; // refraction
            double elevation = Math.Asin(Vec3d.Dot(Wgs84.UpEcef(p.Latitude, p.Longitude), sun));
            output.WriteLine($"{lat:0.0} {lon:0.0}: almanac {almanac.Elevation * 180 / Math.PI:0.00}°, globe {elevation * 180 / Math.PI:0.00}°");
            Assert.Equal(almanac.Elevation, elevation, 0.006); // ≤ 0.35°: refraction, geodetic vs geocentric up
        }
        // At 17:05 UTC in mid-October (equation of time +14 min: noon at Greenwich 11:46 UTC) the Sun stands over 79.8° W, 8.6° S.
        double subsolarLon = Math.Atan2(sun.Y, sun.X) * 180 / Math.PI, subsolarLat = Math.Asin(sun.Z) * 180 / Math.PI;
        Assert.InRange(subsolarLon, -80.5, -79);
        Assert.InRange(subsolarLat, -9.2, -8.0);
    }

    [Fact]
    public void ProjectionPickingAndTheGpuMatrixAgree()
    {
        var catalog = Catalog();
        var sbgr = Position(catalog, "SBGR");
        var camera = new GlobeCamera();
        camera.LookAt(sbgr.Latitude, sbgr.Longitude, 40_000, heading: 0.7, tilt: 0.5);
        var view = camera.View(Width, Height, shiftNdc: 0.3);
        // The target lies on the optical axis, which the shift moves to the free part of the screen.
        Assert.True(view.Project(camera.TargetEcef, out var centre, out _));
        Assert.Equal(view.Centre.X, centre.X, 0.05);
        Assert.Equal(view.Centre.Y, centre.Y, 0.05);

        var vp = view.ViewProjection;
        foreach (var (e, n) in new[] { (0.0, 0.0), (3000.0, 1000.0), (-8000.0, 12000.0), (15000.0, -5000.0) })
        {
            var frame = new LocalTangentFrame(sbgr with { Height = 0 });
            var point = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(e, n, 0))) with { Height = 0 };
            var ecef = Wgs84.GeodeticToEcef(point);
            Assert.True(view.Project(ecef, out var screen, out _));
            // GPU: camera-relative ECEF through the float matrix.
            var rel = ecef - view.CameraEcef;
            var clip = Vector4.Transform(new Vector4((float)rel.X, (float)rel.Y, (float)rel.Z, 1), vp);
            var gpu = new Vector2((clip.X / clip.W * 0.5f + 0.5f) * Width, (0.5f - clip.Y / clip.W * 0.5f) * Height);
            Assert.True(Vector2.Distance(screen, gpu) < 0.05f, $"CPU {screen} GPU {gpu}");
            // Picking inverts the projection on the ellipsoid.
            Assert.True(view.Pick(screen, 0, out var hit));
            Assert.True((hit - ecef).Length < 0.5, $"pick off by {(hit - ecef).Length:0.00} m");
        }
    }

    [Fact]
    public void DragKeepsTheGrabbedGroundUnderThePointer()
    {
        var camera = new GlobeCamera();
        camera.LookAt(47.26 * Math.PI / 180, 11.34 * Math.PI / 180, 300_000, 0.3, 0.2);
        var from = new Vector2(1000, 400);
        var to = new Vector2(1180, 520);
        var view = camera.View(Width, Height);
        Assert.True(view.Pick(from, 0, out var grabbed));
        camera.Drag(view, from, to, 1.0 / 60);
        camera.Release(1); // no coasting
        var after = camera.View(Width, Height);
        Assert.True(after.Project(grabbed, out var now, out _));
        output.WriteLine($"grabbed point now at {now}, pointer at {to}");
        Assert.True(Vector2.Distance(now, to) < 1.5f, $"{now} vs {to}");
    }

    [Fact]
    public void WheelZoomKeepsTheGroundUnderTheCursor()
    {
        var camera = new GlobeCamera();
        camera.LookAt(-23.43 * Math.PI / 180, -46.47 * Math.PI / 180, 200_000);
        var cursor = new Vector2(1100, 300);
        var view = camera.View(Width, Height);
        Assert.True(view.Pick(cursor, 0, out var under));
        camera.ZoomAt(view, cursor, 0.5);
        for (int i = 0; i < 120; i++)
            camera.Update(1.0 / 60);
        Assert.Equal(100_000, camera.Range, 1);
        Assert.True(camera.View(Width, Height).Project(under, out var now, out _));
        output.WriteLine($"zoom ×2: the point under the cursor moved {Vector2.Distance(now, cursor):0.0} px");
        Assert.True(Vector2.Distance(now, cursor) < 6f, $"{now} vs {cursor}");
    }

    [Fact]
    public void FlyToFollowsTheOptimalZoomAndPanPath()
    {
        var catalog = Catalog();
        var from = Position(catalog, "SBGR");
        var to = Position(catalog, "LOWI");
        var camera = new GlobeCamera();
        camera.LookAt(from.Latitude, from.Longitude, 20_000);
        camera.FlyTo(to.Latitude, to.Longitude, 15_000, 0, 0.5);
        double highest = 0, seconds = 0;
        while (camera.Flying && seconds < 10)
        {
            camera.Update(1.0 / 60);
            seconds += 1.0 / 60;
            highest = Math.Max(highest, camera.Range);
        }
        output.WriteLine($"SBGR → LOWI: {seconds:0.0} s, highest range {highest / 1000:0} km");
        Assert.False(camera.Flying);
        Assert.InRange(seconds, 1.5, 4.6);
        // Out and back in: at 9 800 km apart the path climbs to a view of thousands of kilometres.
        Assert.InRange(highest, 2_000_000, GlobeCamera.MaximumRange);
        Assert.Equal(to.Latitude, camera.TargetLatitude, 1e-6);
        Assert.Equal(to.Longitude, camera.TargetLongitude, 1e-6);
        Assert.Equal(15_000, camera.Range, 1e-6);
        Assert.Equal(0.5, camera.Tilt, 1e-9);
    }

    [Fact]
    public void MarkersShowByClassAndRangeAndNeverThroughTheEarth()
    {
        var catalog = Catalog();
        var markers = catalog.Markers;
        Assert.Equal(s_db.Value.Count, markers.Count);
        int Marker(string code) => catalog.MarkerOf(code);
        Assert.Equal(AirportMarkerClass.Large, markers.Classes[Marker("SBGR")]);
        Assert.Equal(AirportMarkerClass.Unpaved, markers.Classes[Marker("SDRA")]); // a grass strip
        Assert.Equal(AirportMarkerClass.Heliport, markers.Classes[Marker("00A")]);
        var layout = new GlobeMarkerLayout(markers);
        var camera = new GlobeCamera();

        bool Shown(string code)
        {
            int m = Marker(code);
            foreach (int v in layout.Visible)
            {
                if (v == m)
                    return true;
            }
            return false;
        }

        // The whole globe over South America (horizon 74° away): the large airports there and New York (66°), not the strip,
        // not Innsbruck behind the Earth (93°).
        var sbgr = Position(catalog, "SBGR");
        camera.LookAt(sbgr.Latitude, sbgr.Longitude, 17_000_000);
        layout.Update(camera.View(Width, Height));
        Assert.True(Shown("SBGR") && Shown("SBSP"));
        Assert.False(Shown("SDRA"));
        Assert.True(Shown("KJFK"));
        Assert.False(Shown("LOWI"));

        // Close in over the strip: the strip shows.
        var sdra = Position(catalog, "SDRA");
        camera.LookAt(sdra.Latitude, sdra.Longitude, 60_000);
        layout.Update(camera.View(Width, Height));
        Assert.True(Shown("SDRA"));

        // The heliport only from close by.
        var heliport = Position(catalog, "00A");
        camera.LookAt(heliport.Latitude, heliport.Longitude, 400_000);
        layout.Update(camera.View(Width, Height));
        Assert.False(Shown("00A"));
        Assert.True(Shown("KJFK"));
        camera.LookAt(heliport.Latitude, heliport.Longitude, 30_000);
        layout.Update(camera.View(Width, Height));
        Assert.True(Shown("00A"));

        // Per-frame work allocates nothing.
        var view = camera.View(Width, Height);
        Assert.Equal(0, AllocationAssert.SteadyState(() =>
        {
            layout.Update(view);
            layout.Pick(new Vector2(800, 450), 14);
        }));
    }

    [Fact]
    public void RunwayInUseFollowsTheWind()
    {
        var runways = Catalog().GetRunways("SBGR");
        var designators = string.Join(" ", runways.Select(r => r.Designator));
        output.WriteLine($"SBGR runway ends: {designators}");
        string? InUse(double from, double kt) => RunwayInUse.ForDeparture(runways, from, kt)?.Designator;
        // West wind: the 254° direction; east wind: the 074° direction; the longer runway of a pair.
        Assert.Equal("28R", InUse(270, 15));
        Assert.Equal("10L", InUse(090, 12));
        // Calm and light winds keep the preferential (main) runway, the catalog's first departure end.
        Assert.Equal(runways[0].Designator, InUse(270, 3));
    }

    [Fact]
    public void FrequenciesArePublishedPerAirportAndSurviveTheDatabaseFile()
    {
        var db = s_db.Value;
        using var stream = new MemoryStream();
        db.Write(stream);
        stream.Position = 0;
        var loaded = AirportDatabase.Load(stream);
        var list = loaded.GetFrequencies(loaded.Find("SBGR"));
        Assert.Contains(list, f => f.Type == "TWR" && Math.Abs(f.Mhz - 132.75) < 1e-9 && f.Description == "GUARULHOS TWR");
        Assert.Contains(list, f => f.Type == "ATIS" && Math.Abs(f.Mhz - 127.75) < 1e-9);
        Assert.Equal(10, list.Count);
        Assert.Empty(loaded.GetFrequencies(loaded.Find("SDRA")));
        Assert.Equal(list, new AirportCatalog(loaded).GetFrequencies("SBGR"));
    }

    /// <summary>
    /// Acceptance: the same airport picked on the globe (its marker under the pointer at a regional view) and found by the
    /// search starts exactly the same flight: the same catalog record, runways, departure runway, threshold, stands and
    /// start, with and without a wind that selects the runway in use.
    /// </summary>
    [Theory]
    [InlineData("SBGR", null, null)]
    [InlineData("LOWI", null, null)]
    [InlineData("KJFK", 300.0, 18.0)]
    [InlineData("SBSP", 160.0, 9.0)]
    public void GlobePickStartsTheSameFlightAsTheSearch(string code, double? windFrom, double? windKt)
    {
        var catalog = Catalog();
        var wind = windFrom is { } f ? new SurfaceWindSpec(f, windKt!.Value) : null;

        // Search.
        var bySearch = catalog.Search(code, 5)[0];
        var a = new FlightSetup();
        a.SetAirport(catalog, bySearch, wind);

        // Globe: a regional view of the airport, its marker on screen, a pick there.
        var layout = new GlobeMarkerLayout(catalog.Markers);
        var camera = new GlobeCamera();
        camera.LookAt(bySearch.Reference.Latitude, bySearch.Reference.Longitude, 400_000, 0.4, 0.3);
        var view = camera.View(Width, Height, 0.3);
        layout.Update(view);
        int marker = catalog.MarkerOf(code);
        Assert.True(view.Project(layout.Ecef[marker], out var screen, out _));
        int picked = layout.Pick(screen + new Vector2(3, -2), 14); // a few pixels off, as a hand clicks
        Assert.Equal(marker, picked);
        var byGlobe = catalog.MarkerInfo(picked);
        var b = new FlightSetup();
        b.SetAirport(catalog, byGlobe, wind);

        Assert.Equal(bySearch, byGlobe);
        Assert.Equal(a.Airport, b.Airport);
        Assert.Equal(a.Runways, b.Runways);
        Assert.Equal(a.RunwayDesignator, b.RunwayDesignator);
        Assert.Equal(a.Runway, b.Runway);
        Assert.Equal(a.ParkingSpots, b.ParkingSpots);
        Assert.Equal(a.ParkingName, b.ParkingName);
        Assert.Equal(a.Start, b.Start);
        Assert.Equal(a.ApproachRunway, b.ApproachRunway);
        output.WriteLine($"{code}: start {b.Start} RWY {b.RunwayDesignator} (threshold {b.Runway!.Threshold.LatitudeDegrees:0.00000}, {b.Runway.Threshold.LongitudeDegrees:0.00000}, " +
                         $"{b.Runway.HeadingDeg:0.0}° T), {b.ParkingSpots.Count} stands");
        if (wind is not null)
            Assert.Equal(RunwayInUse.ForDeparture(b.Runways, wind.FromDirectionDeg, wind.SpeedKt)!.Designator, b.RunwayDesignator);
    }
    /// <summary>
    /// A preset with a true wind (few-clouds: 250°/7 kt) picks the runway into that wind when an airport is selected, as
    /// a manual wind does; a runway-relative preset (a crosswind at any airport) and real weather before its report never
    /// pick one. Owner's flight of 2026-10-15: SBGR started on 10L and LOWI on 08, both with a 7 kt tailwind.
    /// </summary>
    [Theory]
    [InlineData("SBGR", false, false, "28")]
    [InlineData("LOWI", false, false, "26")]
    [InlineData("SBGR", true, false, null)]
    [InlineData("LOWI", false, true, null)]
    public void PresetWithATrueWindSelectsTheRunwayIntoIt(string code, bool runwayRelative, bool realWeather, string? expectedPrefix)
    {
        var catalog = Catalog();
        var setup = new FlightSetup
        {
            Weather = WeatherScenario.Standard with { SurfaceWind = new SurfaceWindSpec(250, 7), RealWeather = realWeather },
            WeatherWindFollowsRunway = runwayRelative,
        };
        var first = new FlightSetup();
        first.SetAirport(catalog, catalog.Search(code, 5)[0]);
        setup.SetAirport(catalog, catalog.Search(code, 5)[0], setup.RunwaySelectionWind);
        if (expectedPrefix is null)
        {
            Assert.Null(setup.RunwaySelectionWind);
            Assert.Equal(first.RunwayDesignator, setup.RunwayDesignator);
        }
        else
        {
            Assert.StartsWith(expectedPrefix, setup.RunwayDesignator, StringComparison.Ordinal);
            double head = 7 * Math.Cos((250 - setup.Runway!.HeadingDeg) * Math.PI / 180);
            Assert.True(head > 0, $"{code} RWY {setup.RunwayDesignator}: headwind {head:0.0} kt");
        }
        output.WriteLine($"{code}: relative {runwayRelative}, real {realWeather} -> RWY {setup.RunwayDesignator}");
    }
}
