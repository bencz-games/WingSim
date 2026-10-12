using WingSim.Core.Geodesy;
using WingSim.World;
using WingSim.World.Airports;

namespace WingSim.Tests;

/// <summary>
/// Airport layout data and the aeronautical ground lights generated from it, checked against ICAO
/// Annex 14 Vol I chapter 5 / FAA AC 150/5340-30 geometry and photometry.
/// </summary>
public class AirportLayoutTests
{
    private const double Deg = Math.PI / 180;
    private static readonly GeodeticPosition Reference = GeodeticPosition.FromDegrees(-23.0, -47.0, 0);
    private const double FieldElevation = 600;

    private static AirportLayout Layout()
    {
        var runway = new Runway("09", Reference with { Height = FieldElevation }, Math.PI / 2, 3000, 45);
        return AirportLayout.Synthesize(Reference, FieldElevation, runway);
    }

    [Fact]
    public void ApronFloodlightingLightsTheStandsToTheIcaoLevel()
    {
        // Annex 14 / ADM Part 4: ≈ 20 lux average horizontal illuminance on the stands, average/minimum ≤ 4.
        var layout = Layout();
        var flood = layout.Floodlighting;
        Assert.NotEmpty(flood.Masts);
        var samples = new List<double>();
        foreach (var a in layout.Aprons)
        {
            var along = PlanPoint.FromHeading(a.Heading);
            var right = PlanPoint.RightOf(a.Heading);
            int stands = (int)(a.Length / a.StandSpacing);
            for (int k = 0; k < stands; k++)
            {
                // Nose stop, mid-fuselage and tail of a code C aircraft on the stand (stop line 14 m from the edge).
                foreach (double back in new[] { 0.0, 20.0, 38.0 })
                    samples.Add(flood.Illuminance(a.Origin + along * ((k + 0.5) * a.StandSpacing) + right * (a.Depth - 14 - back)));
            }
        }
        double average = samples.Average(), minimum = samples.Min();
        Assert.InRange(average, 20, 50);
        Assert.True(average / minimum <= 4, $"uniformity {average / minimum:0.0} (avg {average:0.0}, min {minimum:0.0} lux)");
        // Cut-off: nothing beyond 75° from the nadir; the photometric model integrates to the stated flux.
        Assert.Equal(0, ApronFloodlighting.IntensityAt(76 * Deg));
        double flux = 0;
        for (double g = 0.0005; g < ApronFloodlighting.CutoffAngle; g += 0.001)
            flux += ApronFloodlighting.IntensityAt(g) * 2 * Math.PI * Math.Sin(g) * 0.001;
        Assert.Equal(ApronFloodlighting.LuminousFlux, flux, ApronFloodlighting.LuminousFlux * 0.01);
        // The lamp rings are light points, switched with the aerodrome lighting.
        Assert.Equal(flood.Masts.Count * ApronFloodlighting.ProjectorsPerMast,
            AirportLightingGenerator.Generate(layout).Count(l => l.Function == LightFunction.ApronFloodlight));
        // Each projector: its share of the flux in its beam; from afar (outside the beam) only the glass scatter.
        var projector = AirportLightingGenerator.Generate(layout).First(l => l.Function == LightFunction.ApronFloodlight);
        Assert.InRange(projector.Intensity, 30_000, 60_000);
        Assert.True(projector.IntensityToward(projector.BeamHeading, -2 * Deg) < 0.02 * projector.Intensity);
    }

    private static readonly int[] ExpectedFloodlightOrder = [1, 3, 2, 0];

    [Fact]
    public void FloodlightPoolsHaveNoHardEdge()
    {
        // Walking out from under a mast across the edge of its pool: the illuminance falls continuously to zero
        // (the beam edge fades over 60–75°), no step anywhere (it used to cut off at 70° in 3°, a sharp rim).
        var flood = new ApronFloodlighting([new FloodlightMast(new PlanPoint(0, 0), ApronFloodlighting.MastHeight)]);
        double previous = flood.Illuminance(new PlanPoint(0, 0)), maxStep = 0;
        for (double d = 0.05; d <= 120; d += 0.05)
        {
            double e = flood.Illuminance(new PlanPoint(d, 0));
            maxStep = Math.Max(maxStep, Math.Abs(e - previous));
            previous = e;
        }
        // Lipschitz: at most ~1 lux/m anywhere (a hard rim would jump by ~8 lux whatever the step).
        Assert.True(maxStep < 0.06, $"largest step {maxStep:0.000} lux per 5 cm");
        double edge = ApronFloodlighting.MastHeight * Math.Tan(ApronFloodlighting.CutoffAngle);
        Assert.Equal(0, flood.Illuminance(new PlanPoint(edge + 0.5, 0)));
        Assert.True(flood.Illuminance(new PlanPoint(edge - 10, 0)) > 0);

        // The shading lobe: same flux, zero at the cut-off, and the terrain's cone culling never drops a lit point.
        double flux = 0;
        for (double g = 0.0005; g < Math.PI / 2; g += 0.001)
            flux += WingSim.Engine.Graphics.Lights.FloodlightLobe.Intensity * WingSim.Engine.Graphics.Lights.FloodlightLobe.Shape(Math.Cos(g)) * 2 * Math.PI * Math.Sin(g) * 0.001;
        Assert.Equal(ApronFloodlighting.LuminousFlux, flux, ApronFloodlighting.LuminousFlux * 0.01);
        Assert.Equal(0, WingSim.Engine.Graphics.Lights.FloodlightLobe.Shape(Math.Cos(ApronFloodlighting.CutoffAngle)), 1e-9);
        var lamp = new System.Numerics.Vector3(0, 25, 0);
        var down = -System.Numerics.Vector3.UnitY;
        var random = new Random(3);
        for (int k = 0; k < 2000; k++)
        {
            var centre = new System.Numerics.Vector3((float)(random.NextDouble() * 400 - 200), (float)(random.NextDouble() * 60 - 30), (float)(random.NextDouble() * 400 - 200));
            float radius = (float)(random.NextDouble() * 30);
            if (WingSim.Engine.Graphics.Lights.FloodlightLobe.MayReach(lamp, down, WingSim.Engine.Graphics.Lights.FloodlightLobe.CosCutoff, centre, radius))
                continue;
            for (int j = 0; j < 20; j++)
            {
                var offset = new System.Numerics.Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f);
                var p = centre + System.Numerics.Vector3.Normalize(offset) * radius * (float)random.NextDouble();
                var toPoint = System.Numerics.Vector3.Normalize(p - lamp);
                Assert.Equal(0, WingSim.Engine.Graphics.Lights.FloodlightLobe.Shape(System.Numerics.Vector3.Dot(toPoint, down)), 1e-9);
            }
        }
    }

    [Fact]
    public void FloodlightsGoLastInTheLocalLightBudget()
    {
        // The pavement shades only the lights before the floodlights (it has them per vertex): the order of each
        // group is kept.
        var lights = new[]
        {
            new WingSim.Engine.Graphics.Lights.LocalLight { Flux = 1, Floodlight = true },
            new WingSim.Engine.Graphics.Lights.LocalLight { Flux = 1 },
            new WingSim.Engine.Graphics.Lights.LocalLight { Flux = 1, Floodlight = true },
            new WingSim.Engine.Graphics.Lights.LocalLight { Flux = 1 },
        };
        Span<int> ordered = stackalloc int[4];
        int lead = WingSim.Engine.Graphics.Lights.LocalLightBudget.FloodlightsLast(lights, [2, 1, 0, 3], ordered);
        Assert.Equal(2, lead);
        Assert.Equal(ExpectedFloodlightOrder, ordered.ToArray());

        // Pool bounces after the floodlights, at most MaxBounces of them; the terrain stops before them.
        var withBounces = new[]
        {
            new WingSim.Engine.Graphics.Lights.LocalLight { Flux = 1, Floodlight = true, GroundBounce = true },
            new WingSim.Engine.Graphics.Lights.LocalLight { Flux = 1, Floodlight = true },
            new WingSim.Engine.Graphics.Lights.LocalLight { Flux = 1 },
            new WingSim.Engine.Graphics.Lights.LocalLight { Flux = 1, Floodlight = true, GroundBounce = true },
            new WingSim.Engine.Graphics.Lights.LocalLight { Flux = 1, Floodlight = true, GroundBounce = true },
        };
        Span<int> order2 = stackalloc int[5];
        int lead2 = WingSim.Engine.Graphics.Lights.LocalLightBudget.FloodlightsLast(withBounces, [0, 1, 2, 3, 4], order2, out int total, out int beforeBounces);
        Assert.Equal(1, lead2);
        Assert.Equal(2, beforeBounces);
        Assert.Equal(2 + WingSim.Engine.Graphics.Lights.LocalLightBudget.MaxBounces, total);
        Assert.Equal(2, order2[0]);
        Assert.Equal(1, order2[1]);
        Assert.True(withBounces[order2[2]].GroundBounce && withBounces[order2[3]].GroundBounce);
    }

    [Fact]
    public void CurvatureMatchesTheEllipsoid()
    {
        // The tangent-plane drop must match the WGS-84 surface (raised to field elevation) to a few mm.
        var layout = Layout();
        foreach (var (east, north) in new[] { (3000.0, 0.0), (0.0, 10_000.0), (-20_000.0, 15_000.0) })
        {
            var enu = new WingSim.Core.Mathematics.Vec3d(east, north, 0);
            var geo = Wgs84.EcefToGeodetic(layout.Frame.LocalToEcef(enu));
            double heightAbovePlaneSurface = geo.Height - FieldElevation; // the plane point lies this far above the ground
            double drop = layout.Curvature.Drop(east, north);
            Assert.Equal(heightAbovePlaneSurface, drop, 0.01 + 1e-5 * drop);
        }
        Assert.Equal(0.31, layout.Curvature.Drop(2000, 0), 0.01);
    }

    [Fact]
    public void SynthesizedLayoutHasIcaoSeparationsAndDrawingOrder()
    {
        var layout = Layout();
        Assert.Single(layout.Runways);
        Assert.Equal("09", layout.Runways[0].Primary.Designator);
        Assert.Equal("27", layout.Runways[0].Reciprocal.Designator);
        Assert.Equal(27, layout.Runways[0].Reciprocal.Number);

        var parallel = layout.Taxiways.Single(t => t.Role == TaxiwayRole.Parallel);
        // Runway 09 runs east from the origin: the parallel taxiway is 182.5 m to the north (left).
        Assert.Equal(182.5, parallel.Start.North, 1e-6);
        Assert.Equal(3000, parallel.Length, 1e-6);
        Assert.All(layout.Taxiways.Where(t => t.Role == TaxiwayRole.Connector), c => Assert.Equal(90, c.HoldingPosition!.Value));

        for (int i = 1; i < layout.Elements.Count; i++)
            Assert.True(layout.Elements[i - 1].Kind <= layout.Elements[i].Kind);

        Assert.True(layout.TryGetPavement(new PlanPoint(1500, 0), out var e) && e.Kind == PavementKind.Runway);
        Assert.True(layout.TryGetPavement(new PlanPoint(1500, 24), out e) && e.Kind == PavementKind.RunwayShoulder);
        Assert.True(layout.TryGetPavement(new PlanPoint(-30, 0), out e) && e.Kind == PavementKind.BlastPad);
        Assert.True(layout.TryGetPavement(new PlanPoint(1500, 182.5), out e) && e.Kind == PavementKind.Taxiway);
        Assert.True(layout.TryGetPavement(new PlanPoint(1500, 182.5 + 45 + 75), out e) && e.Kind == PavementKind.Apron);
        Assert.False(layout.TryGetPavement(new PlanPoint(1500, -100), out _));
    }

    [Fact]
    public void GroundProviderReportsPavementFromTheLayout()
    {
        var layout = Layout();
        var world = new FlatAirportWorld(Reference, FieldElevation) { Layout = layout };
        Physics.Contact.SurfaceType At(double east, double north) =>
            world.Query(layout.Frame.LocalToEcef(new WingSim.Core.Mathematics.Vec3d(east, north, 1))).Surface;
        Assert.Equal(Physics.Contact.SurfaceType.Asphalt, At(1000, 0));
        Assert.Equal(Physics.Contact.SurfaceType.Asphalt, At(1000, 182.5));
        Assert.Equal(Physics.Contact.SurfaceType.Concrete, At(1500, 300));
        Assert.Equal(Physics.Contact.SurfaceType.Grass, At(1000, -120));
    }

    [Fact]
    public void RunwayEdgeLightsAreAtMost60mApartWithYellowCautionZone()
    {
        var layout = Layout();
        var lights = AirportLightingGenerator.Generate(layout);
        // Faces seen by traffic landing on 09 (beam pointing west, towards the aircraft).
        var edge = lights.Where(l => l.Function == LightFunction.RunwayEdge && Math.Abs(l.BeamHeading - 1.5 * Math.PI) < 0.2).ToList();
        var north = edge.Where(l => l.Position.North > 0).OrderBy(l => l.Position.East).ToList();
        Assert.Equal(edge.Count / 2, north.Count);
        for (int i = 1; i < north.Count; i++)
            Assert.InRange(north[i].Position.East - north[i - 1].Position.East, 1, AirportLightingGenerator.RunwayEdgeSpacing + 1e-9);
        Assert.All(north, l => Assert.InRange(l.Position.North, 22.5, 25.5)); // ≤ 3 m outside the edge
        foreach (var l in north)
            Assert.Equal(3000 - l.Position.East <= 600 ? AviationColour.Yellow : AviationColour.White, l.Colour);
    }

    [Fact]
    public void ThresholdAndEndLightsCoverTheWidthAt3mIntervals()
    {
        var lights = AirportLightingGenerator.Generate(Layout());
        var green09 = lights.Where(l => l.Function == LightFunction.Threshold && l.Position.East < 0).ToList();
        Assert.Equal(16, green09.Count); // 45 m / 3 m + 1
        Assert.All(green09, l => Assert.Equal(AviationColour.Green, l.Colour));
        var red = lights.Where(l => l.Function == LightFunction.RunwayEnd && l.Position.East > 1500).ToList();
        Assert.Equal(16, red.Count);
        Assert.All(red, l => Assert.Equal(AviationColour.Red, l.Colour));
    }

    [Fact]
    public void CentrelineLightsAreColourCodedTowardsTheEnd()
    {
        Assert.Equal(AviationColour.White, AirportLightingGenerator.CentrelineColour(1500, 100, 3000));
        Assert.Equal(AviationColour.Red, AirportLightingGenerator.CentrelineColour(250, 16, 3000));
        Assert.Equal(AviationColour.Red, AirportLightingGenerator.CentrelineColour(600, 40, 3000));
        Assert.Equal(AviationColour.White, AirportLightingGenerator.CentrelineColour(615, 41, 3000));

        var lights = AirportLightingGenerator.Generate(Layout());
        var cl = lights.Where(l => l.Function == LightFunction.RunwayCentreline && Math.Abs(l.BeamHeading - 1.5 * Math.PI) < 0.1)
            .OrderBy(l => l.Position.East).ToList();
        Assert.Equal(200, cl.Count); // 3000 m at 15 m
        Assert.Equal(15, cl[1].Position.East - cl[0].Position.East, 1e-9);
        int redInCoded = cl.Count(l => 3000 - l.Position.East is > 300 and <= 900 && l.Colour == AviationColour.Red);
        int whiteInCoded = cl.Count(l => 3000 - l.Position.East is > 300 and <= 900 && l.Colour == AviationColour.White);
        Assert.Equal(20, redInCoded);
        Assert.Equal(20, whiteInCoded);
        Assert.All(cl.Where(l => 3000 - l.Position.East <= 300), l => Assert.Equal(AviationColour.Red, l.Colour));
    }

    [Fact]
    public void TouchdownZoneHas30BarrettePairsOver900m()
    {
        var lights = AirportLightingGenerator.Generate(Layout());
        var tdz09 = lights.Where(l => l.Function == LightFunction.TouchdownZone && l.Position.East < 1500).ToList();
        Assert.Equal(30 * 2 * 3, tdz09.Count);
        Assert.Equal(900, tdz09.Max(l => l.Position.East), 1e-6);
        // Inner lamps 18 m apart, matching the touchdown-zone marking.
        Assert.Equal(9, tdz09.Min(l => Math.Abs(l.Position.North)), 1e-6);
    }

    [Fact]
    public void PapiShowsTwoWhiteTwoRedOnTheGlidePath()
    {
        var settings = Papi.Settings(3 * Deg);
        double[] expectedArcMin = [210, 190, 170, 150];
        for (int i = 0; i < 4; i++)
            Assert.Equal(expectedArcMin[i], settings[i] / Deg * 60, 1e-9);

        Assert.Equal(2, Papi.WhiteUnits(3.0 * Deg, 3 * Deg));
        Assert.Equal(4, Papi.WhiteUnits(3.6 * Deg, 3 * Deg));
        Assert.Equal(3, Papi.WhiteUnits(3.25 * Deg, 3 * Deg));
        Assert.Equal(1, Papi.WhiteUnits(2.75 * Deg, 3 * Deg));
        Assert.Equal(0, Papi.WhiteUnits(2.3 * Deg, 3 * Deg));
        // The transition is sharp: within 3′ of arc.
        Assert.Equal(0, Papi.WhiteFraction(settings[0] - 1.6 / 60 * Deg, settings[0]));
        Assert.Equal(1, Papi.WhiteFraction(settings[0] + 1.6 / 60 * Deg, settings[0]));

        var papi = AirportLightingGenerator.Generate(Layout()).Where(l => l.Function == LightFunction.Papi && l.Position.East < 1500)
            .OrderBy(l => l.Position.North).ToList();
        Assert.Equal(4, papi.Count);
        // Left of runway 09 (north), inner unit 15 m from the edge, 9 m apart, 330 m from the threshold.
        Assert.Equal(22.5 + 15, papi[0].Position.North, 1e-6);
        Assert.Equal(9, papi[1].Position.North - papi[0].Position.North, 1e-6);
        Assert.All(papi, l => Assert.Equal(330, l.Position.East, 1e-6));
        Assert.Equal(settings[0], papi[0].PapiTransition, 1e-12); // unit A is nearest the runway
    }

    [Fact]
    public void Alsf2HasTheFaaConfiguration()
    {
        var lights = AirportLightingGenerator.Generate(Layout());
        var approach = lights.Where(l => l.Function == LightFunction.Approach).ToList();
        var flashers = lights.Where(l => l.Function == LightFunction.SequencedFlasher).OrderBy(l => l.FlashOffset).ToList();
        var sideRow = lights.Where(l => l.Function == LightFunction.ApproachSideRow).ToList();
        Assert.Equal(24 * 5 + 2 * 4 + 2 * 5, approach.Count);
        Assert.Equal(9 * 2 * 3, sideRow.Count);
        Assert.All(sideRow, l => Assert.Equal(AviationColour.Red, l.Colour));
        Assert.Equal(15, flashers.Count);
        Assert.Equal(-2400 * AirportLightingGenerator.Foot, approach.Min(l => l.Position.East), 1e-6);
        // The rabbit runs towards the threshold: the outermost flasher fires first.
        Assert.True(flashers[0].Position.East < flashers[^1].Position.East);
        Assert.All(flashers, f => Assert.Equal(AirportLightingGenerator.FlasherPeriod, f.FlashPeriod));
        Assert.True(flashers[^1].FlashOffset < AirportLightingGenerator.FlasherPeriod);
    }

    [Fact]
    public void BeamIsHalfIntensityAtItsHalfAngle()
    {
        var l = new AirportLight(default, 0, LightFunction.Approach, AviationColour.White, 1000, 0, 5 * Deg, 10 * Deg, 6 * Deg);
        Assert.Equal(1000, l.IntensityToward(0, 5 * Deg), 1e-9);
        Assert.Equal(500, l.IntensityToward(10 * Deg, 5 * Deg), 1e-6);
        Assert.Equal(500, l.IntensityToward(0, -1 * Deg), 1e-6);
        Assert.Equal(500, l.IntensityToward(2 * Math.PI - 10 * Deg, 5 * Deg), 1e-6); // wraps through north
    }

    [Fact]
    public void ApproachLightsAreVisibleFrom10NmAtNight()
    {
        // Allard's law: E = I·T^d / d², visible when E exceeds the night illuminance threshold
        // (ICAO Annex 14 Att. A §14 / Doc 9328: E_t ≈ 8×10⁻⁷ lux at night). Meteorological visibility 40 km
        // (the renderer's default haze, σ = 3.912 / V), night brightness step, on the 3° glide path.
        var layout = Layout();
        var alsOuter = AirportLightingGenerator.Generate(layout)
            .Where(l => l.Function == LightFunction.Approach).OrderBy(l => l.Position.East).First();
        double d = 18_520 - 731;
        double elevation = Math.Atan2(18_520 * Math.Tan(3 * Deg), d);
        double brightness = AirportLightingControl.Brightness(AirportLightingMode.Automatic, -20 * Deg);
        double illuminance = alsOuter.IntensityToward(alsOuter.BeamHeading, elevation) * brightness * Math.Exp(-3.912 / 40_000 * d) / (d * d);
        Assert.True(illuminance > 8e-7, $"E = {illuminance:E2} lux");

        Assert.Equal(0, AirportLightingControl.Brightness(AirportLightingMode.Automatic, 30 * Deg));
        Assert.Equal(1, AirportLightingControl.Brightness(AirportLightingMode.On, 30 * Deg));
        Assert.Equal(0, AirportLightingControl.Brightness(AirportLightingMode.Off, -30 * Deg));
    }

    [Fact]
    public void TaxiwayLightsStayOffOtherPavementAndCodeTheRunwayStrip()
    {
        var layout = Layout();
        var lights = AirportLightingGenerator.Generate(layout);
        var centre = lights.Where(l => l.Function == LightFunction.TaxiwayCentreline).ToList();
        Assert.DoesNotContain(centre, l => layout.Runways.Count > 0 && Math.Abs(l.Position.North) < 22.5 && l.Position.East is > 0 and < 3000);
        Assert.Contains(centre, l => l.Colour == AviationColour.Yellow);
        var edges = lights.Where(l => l.Function == LightFunction.TaxiwayEdge).ToList();
        Assert.All(edges, l => Assert.Equal(AviationColour.Blue, l.Colour));
        // No blue edge light inside another taxiway (connector mouths stay clear).
        foreach (var l in edges)
        {
            int inside = layout.Elements.Count(e => e.Kind == PavementKind.Taxiway && e.Contains(l.Position));
            Assert.Equal(0, inside);
        }
        Assert.Equal(4 * 2, lights.Count(l => l.Function == LightFunction.RunwayGuard)); // a pair at each connector
    }

    [Fact]
    public void ThresholdStripesFollowAnnex14Table()
    {
        Assert.Equal(4, RunwayMarkings.ThresholdStripes(18));
        Assert.Equal(6, RunwayMarkings.ThresholdStripes(23));
        Assert.Equal(8, RunwayMarkings.ThresholdStripes(30));
        Assert.Equal(12, RunwayMarkings.ThresholdStripes(45));
        Assert.Equal(16, RunwayMarkings.ThresholdStripes(60));

        // 45 m: 12 stripes, doubled central gap, outermost edge 3 m inside the runway edge.
        var shapes = RunwayMarkings.Build(new RunwayEnd("09"), 3000, 45);
        var stripes = shapes.Where(m => m.IsBox && m.S0 == RunwayMarkings.ThresholdStart).ToList();
        Assert.Equal(12, stripes.Count);
        Assert.All(stripes, m => Assert.Equal(30, m.S1 - m.S0, 1e-9));
        Assert.Equal(22.5 - 3, stripes.Max(m => m.T1), 1e-9);
        double w = RunwayMarkings.ThresholdStripeWidth(45);
        Assert.InRange(w, 1.5, 1.8);
        Assert.Equal(w, stripes.Min(m => Math.Abs(m.T0) < Math.Abs(m.T1) ? Math.Abs(m.T0) : Math.Abs(m.T1)), 1e-9);
    }

    [Fact]
    public void TouchdownZoneAndAimingPointGeometry()
    {
        var shapes = RunwayMarkings.Build(new RunwayEnd("09"), 3000, 45);
        // Aiming point: 400–460 m, 9 m wide, inner edges 18 m apart.
        Assert.Contains(shapes, m => m.IsBox && m.S0 == 400 && m.S1 == 460 && m.T0 == 9 && m.T1 == 18);
        // Pattern A, 6 pairs (≥ 2 400 m), the one at 450 m omitted: 150, 300, 600, 750, 900, 1050 m.
        var starts = shapes.Where(m => m.IsBox && Math.Abs(m.S1 - m.S0 - 22.5) < 1e-9).Select(m => m.S0).Distinct().OrderBy(x => x).ToArray();
        Assert.Equal([150.0, 300, 600, 750, 900, 1050], starts);
        Assert.Equal(2 * 3, shapes.Count(m => m.IsBox && m.S0 == 150));
        Assert.Equal(2 * 1, shapes.Count(m => m.IsBox && m.S0 == 1050));
        Assert.Equal(4, RunwayMarkings.TouchdownPairs(2000));
    }

    [Fact]
    public void CentrelineStripesAreEvenlySpaced()
    {
        var shapes = RunwayMarkings.Build(new RunwayEnd("09"), 3000, 45);
        var cl = shapes.Where(m => m.IsBox && Math.Abs(m.T0 + 0.45) < 1e-9).OrderBy(m => m.S0).ToList();
        Assert.True(cl.Count > 10);
        for (int i = 1; i < cl.Count; i++)
            Assert.InRange(cl[i].S0 - cl[i - 1].S0, 50, 52);
        Assert.Equal(30, cl[0].S1 - cl[0].S0, 1e-9);
        Assert.True(cl[0].S0 > 60 && cl[0].S0 < 90);
    }

    [Fact]
    public void DesignationGlyphsReadUpright()
    {
        var shapes = RunwayMarkings.Build(new RunwayEnd("09"), 3000, 45);
        var glyphs = shapes.Where(m => !m.IsBox).ToList();
        // "0" (6 strokes) left of the centre line, "9" (6 strokes) right of it, 12 m after the threshold bars.
        Assert.Equal(6, glyphs.Count(m => m.T0 < 0));
        Assert.Equal(6, glyphs.Count(m => m.T0 > 0));
        Assert.Equal(48, glyphs.Min(m => Math.Min(m.S0, m.S1)) - 0.45, 1e-9);
        // The digit-9 tail (lower right) is on the threshold side: lower = smaller s.
        Assert.Equal(-0.45, new MarkingShape(0, 0, 0, 0, 0.45).Distance(0, 0), 1e-12);
        Assert.Equal(3, RunwayMarkings.Build(new RunwayEnd("27L"), 3000, 45).Count(m => !m.IsBox && m.S0 < 58));
    }
}
