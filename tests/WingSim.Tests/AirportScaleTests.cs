using System.Text.RegularExpressions;
using WingSim.Engine.Graphics.Airport;
using WingSim.World.Airports;
using WingSim.World.Airports.Database;
using WingSim.World.Airports.Osm;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Airports are drawn at their real size: São Paulo/Guarulhos 10L/28R, built from its OurAirports record through the
/// same factory the simulator uses, has the published runway width and length and ICAO shoulders, and its markings,
/// read back from the signed-distance atlas the pavement shader samples (with the shader's own texture mapping),
/// have the ICAO Annex 14 Vol I chapter 5 dimensions in metres. A 737 MAX 8 (35.9 m) legitimately spans 80 % of
/// this 45 m runway.
/// </summary>
public sealed partial class AirportScaleTests(ITestOutputHelper output)
{
    // OurAirports runways.csv, SBGR: 12 139 × 148 ft, ASP, lighted; ends 10L and 28R (true headings 74° / 254°).
    private static readonly AirportEntry Guarulhos = new(0, "SBGR", AirportType.LargeAirport, "Guarulhos", -23.431944, -46.467778, 2459,
        "BR", "BR-SP", "São Paulo", true, "SBGR", "GRU", "SBGR", "", -21.5);

    private static readonly RunwayEntry Runway10L = new(12139, 148, "ASP", RunwaySurface.Asphalt, true, false,
        new RunwayEndEntry("10L", -23.434059, -46.482548, 2445, 74, 0, true),
        new RunwayEndEntry("28R", -23.425043, -46.449203, 2440, 254, 0, true));

    private static AirportLayout Layout() => AirportLayoutFactory.Build(Guarulhos, [Runway10L], (OsmData?)null);

    [Fact]
    public void RunwayHasThePublishedWidthLengthAndShoulders()
    {
        var runway = Layout().Runways.Single();
        output.WriteLine($"10L/28R: {runway.Runway.Length:0.0} × {runway.Runway.Width:0.00} m, shoulders {runway.ShoulderWidth} m");
        Assert.InRange(runway.Runway.Width, Runway10L.WidthM * 0.99, Runway10L.WidthM * 1.01);     // 45.11 m
        Assert.InRange(runway.Runway.Length, Runway10L.LengthM * 0.99, Runway10L.LengthM * 1.01);  // 3 700 m
        // Annex 14 3.2.1: code letter F (A380) needs 60 m of runway plus shoulders, i.e. 7.5 m each side of 45 m.
        Assert.Equal(7.5, runway.ShoulderWidth);
        Assert.True(runway.Runway.Width + 2 * runway.ShoulderWidth >= 60 - 1e-9);
    }

    /// <summary>The shader maps runway metres to the atlas with the atlas' own extents (no duplicated scale factor drifting).</summary>
    [Fact]
    public void PavementShaderUsesTheAtlasExtents()
    {
        string fx = File.ReadAllText(Path.Combine(ShaderLiteralTests.ShaderDirectory(), "Pavement.fx"));
        var along = AlongExtentRegex().Match(fx);
        var across = HalfAcrossRegex().Match(fx);
        Assert.True(along.Success && across.Success, "Pavement.fx: the marking atlas mapping (extent, across) was not found.");
        double alongMargin = double.Parse(along.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        double acrossMargin = double.Parse(across.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(RunwayMarkingAtlas.AlongExtent(3700), 3700 * 0.5 + alongMargin, 9);
        Assert.Equal(RunwayMarkingAtlas.HalfAcross(45), 45 * 0.5 + acrossMargin, 9);
    }

    [GeneratedRegex(@"float extent = L \* 0\.5 \+ ([0-9.]+);")]
    private static partial Regex AlongExtentRegex();

    [GeneratedRegex(@"float across = 2\.0 \* \(hw \+ ([0-9.]+)\);")]
    private static partial Regex HalfAcrossRegex();

    /// <summary>
    /// Reads the marking distance field of the 10L block back the way Pavement.fx samples it: u = s / extent,
    /// v = (t + half-across) / (2 · half-across) within the block; bilinear like the GPU sampler.
    /// </summary>
    private sealed class MarkingField
    {
        private readonly byte[] _data;
        private readonly int _width, _height;
        private readonly double _extent, _halfAcross;

        public MarkingField(AirportLayout layout)
        {
            _data = RunwayMarkingAtlas.Build(layout, out _width, out _height);
            var r = layout.Runways[0].Runway;
            _extent = RunwayMarkingAtlas.AlongExtent(r.Length);
            _halfAcross = RunwayMarkingAtlas.HalfAcross(r.Width);
        }

        /// <summary>Signed distance to the nearest marking at (s along from the 10L threshold, t right of the centre line), m.</summary>
        public double Distance(double s, double t)
        {
            double x = s / _extent * _width - 0.5;
            double y = (t + _halfAcross) / (2 * _halfAcross) * RunwayMarkingAtlas.AcrossTexels - 0.5; // block 0
            int x0 = Math.Clamp((int)Math.Floor(x), 0, _width - 2), y0 = Math.Clamp((int)Math.Floor(y), 0, RunwayMarkingAtlas.AcrossTexels - 2);
            double fx = Math.Clamp(x - x0, 0, 1), fy = Math.Clamp(y - y0, 0, 1);
            double D(int i, int j) => (0.5 - _data[((y0 + j) * _width + x0 + i) * 4] / 255.0) * 2 * RunwayMarkingAtlas.Range;
            return (D(0, 0) * (1 - fx) + D(1, 0) * fx) * (1 - fy) + (D(0, 1) * (1 - fx) + D(1, 1) * fx) * fy;
        }

        /// <summary>Painted intervals along a line, by the zero crossings of the distance (sub-texel, 1 cm steps).</summary>
        public List<(double From, double To)> Runs(Func<double, (double S, double T)> at, double from, double to)
        {
            var runs = new List<(double, double)>();
            double? start = null;
            double prev = Distance(at(from).S, at(from).T);
            for (double u = from + 0.01; u <= to; u += 0.01)
            {
                var (s, t) = at(u);
                double d = Distance(s, t);
                if ((prev < 0) != (d < 0))
                {
                    double edge = u - 0.01 * d / (d - prev);
                    if (d < 0)
                        start = edge;
                    else if (start is { } a)
                    {
                        runs.Add((a, edge));
                        start = null;
                    }
                }
                prev = d;
            }
            return runs;
        }
    }

    private void Log(string what, List<(double From, double To)> runs) =>
        output.WriteLine($"{what}: " + string.Join("  ", runs.Select(r => $"[{r.From:0.00} .. {r.To:0.00}] {r.To - r.From:0.00} m")));

    [Fact]
    public void MarkingsHaveTheAnnex14Dimensions()
    {
        var layout = Layout();
        double half = layout.Runways[0].Runway.Width / 2;
        var field = new MarkingField(layout);

        // Across the threshold stripes (5.2.4): 12 stripes for a 45 m runway, ≈1.8 m (here 1.625 m so the pattern
        // stays 3 m inside the edges), equal gaps, a double gap on the centre line; side stripes 0.9 m (5.2.8.3).
        var across = field.Runs(t => (20, t), -half - 0.5, half + 0.5);
        Log("threshold, across", across);
        Assert.Equal(14, across.Count);
        foreach (var side in new[] { across[0], across[^1] })
            Assert.InRange(side.To - side.From, 0.85, 0.95);
        Assert.InRange(across[0].From, -half - 0.05, -half + 0.05);
        Assert.InRange(across[^1].To, half - 0.05, half + 0.05);
        var stripes = across.Skip(1).Take(12).ToList();
        foreach (var s in stripes)
            Assert.InRange(s.To - s.From, 1.55, 1.85);
        Assert.InRange(stripes[0].From - -half, 2.95, 3.05);
        Assert.InRange(stripes[6].From - stripes[5].To, 3.1, 3.7);

        // Along a threshold stripe: begins 6 m after the threshold, at least 30 m long (5.2.4.5, 5.2.4.6).
        var stripeCentre = (stripes[0].From + stripes[0].To) / 2;
        var along = field.Runs(s => (s, stripeCentre), 0, 60);
        Log("threshold stripe, along", along);
        Assert.Equal(6, along[0].From, 1);
        Assert.InRange(along[0].To - along[0].From, 29.9, 30.1);

        // Aiming point (5.2.5, Table 5-1, LDA ≥ 2 400 m): from 400 m, 45–60 m long, 6–10 m wide, inner edges 18–22.5 m apart.
        var aimAcross = field.Runs(t => (430, t), -half + 1.5, half - 1.5);
        Log("aiming point, across", aimAcross);
        var aim = aimAcross.Where(r => r.To - r.From > 5).ToList();
        Assert.Equal(2, aim.Count);
        foreach (var a in aim)
            Assert.InRange(a.To - a.From, 6, 10);
        Assert.InRange(aim[1].From - aim[0].To, 18, 22.5);
        var aimAlong = field.Runs(s => (s, (aim[1].From + aim[1].To) / 2), 350, 500);
        Log("aiming point, along", aimAlong);
        Assert.Equal(400, aimAlong[0].From, 0);
        Assert.InRange(aimAlong[0].To - aimAlong[0].From, 45, 60.1);

        // Centre line (5.2.7.4–5): 30 m stripes, stripe + gap 50–75 m (the gaps stretch a little so the stripes
        // divide the runway evenly), 0.9 m wide on a Cat II/III runway.
        var centre = field.Runs(s => (s, 0), 500, 1000);
        Log("centre line, along", centre);
        foreach (var c in centre.Skip(1).SkipLast(1))
            Assert.InRange(c.To - c.From, 29.9, 30.1);
        for (int i = 2; i < centre.Count - 1; i++)
            Assert.InRange(centre[i].From - centre[i - 1].From, 50, 51); // ≥ 50 m, within 2 % of the nominal 30 + 20
        var centreWidth = field.Runs(t => ((centre[1].From + centre[1].To) / 2, t), -2, 2);
        Log("centre line, across", centreWidth);
        Assert.InRange(Assert.Single(centreWidth).To - centreWidth[0].From, 0.85, 0.95);
    }

    /// <summary>Building heights are the OSM tags in metres (feet converted), storeys at 3.2 m, with no scale applied.</summary>
    [Fact]
    public void BuildingHeightsComeFromTheOsmTagsInMetres()
    {
        static Dictionary<string, string> Tags(params string[] kv) =>
            Enumerable.Range(0, kv.Length / 2).ToDictionary(i => kv[2 * i], i => kv[2 * i + 1]);
        Assert.Equal(27.45, OsmAirportExtractor.Heights(Tags("building", "yes", "height", "27.45"), BuildingKind.Generic, 1000).Height, 9);
        Assert.Equal(90 * 0.3048, OsmAirportExtractor.Heights(Tags("building", "yes", "height", "90 ft"), BuildingKind.Generic, 1000).Height, 9);
        Assert.Equal(8 * OsmAirportExtractor.LevelHeight, OsmAirportExtractor.Heights(Tags("building", "office", "building:levels", "8"), BuildingKind.Generic, 1000).Height, 9);
    }
}
