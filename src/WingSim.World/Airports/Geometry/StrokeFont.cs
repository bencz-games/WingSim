using System.Globalization;

namespace WingSim.World.Airports.Geometry;

/// <summary>
/// A plain single-stroke font for markings painted on pavement (stand identifications): digits, capitals and
/// the hyphen as polylines in a 1 × 2 box (x right, y up, the baseline at y = 0). Painted pavement letters
/// are simple block forms; the strokes are drawn as painted lines (<see cref="PavementGeometry"/>).
/// </summary>
public static class StrokeFont
{
    /// <summary>Strokes per character (each a polyline of (x, y) points).</summary>
    public static readonly IReadOnlyDictionary<char, (double X, double Y)[][]> Glyphs = Build(new Dictionary<char, string>
    {
        ['0'] = "0,0 1,0 1,2 0,2 0,0",
        ['1'] = "0.5,0 0.5,2 0.2,1.7|0.2,0 0.8,0",
        ['2'] = "1,0 0,0 0,1 1,1 1,2 0,2",
        ['3'] = "0,0 1,0 1,2 0,2|0,1 1,1",
        ['4'] = "1,0 1,2|0,2 0,1 1,1",
        ['5'] = "0,0 1,0 1,1 0,1 0,2 1,2",
        ['6'] = "1,2 0,2 0,0 1,0 1,1 0,1",
        ['7'] = "0,2 1,2 0.4,0",
        ['8'] = "0,0 1,0 1,2 0,2 0,0|0,1 1,1",
        ['9'] = "0,0 1,0 1,2 0,2 0,1 1,1",
        ['A'] = "0,0 0,1.4 0.5,2 1,1.4 1,0|0,1 1,1",
        ['B'] = "0,0 0,2 0.8,2 1,1.8 1,1.2 0.8,1 0,1|0.8,1 1,0.8 1,0.2 0.8,0 0,0",
        ['C'] = "1,0 0,0 0,2 1,2",
        ['D'] = "0,0 0,2 0.6,2 1,1.6 1,0.4 0.6,0 0,0",
        ['E'] = "1,0 0,0 0,2 1,2|0,1 0.7,1",
        ['F'] = "0,0 0,2 1,2|0,1 0.7,1",
        ['G'] = "1,1.6 1,2 0,2 0,0 1,0 1,1 0.5,1",
        ['H'] = "0,0 0,2|1,0 1,2|0,1 1,1",
        ['I'] = "0.5,0 0.5,2|0.2,0 0.8,0|0.2,2 0.8,2",
        ['J'] = "0,0.4 0,0 1,0 1,2",
        ['K'] = "0,0 0,2|1,2 0,1 1,0",
        ['L'] = "0,2 0,0 1,0",
        ['M'] = "0,0 0,2 0.5,1 1,2 1,0",
        ['N'] = "0,0 0,2 1,0 1,2",
        ['O'] = "0,0 1,0 1,2 0,2 0,0",
        ['P'] = "0,0 0,2 1,2 1,1 0,1",
        ['Q'] = "0,0 1,0 1,2 0,2 0,0|0.6,0.4 1,0",
        ['R'] = "0,0 0,2 1,2 1,1 0,1 1,0",
        ['S'] = "0,0 1,0 1,1 0,1 0,2 1,2",
        ['T'] = "0,2 1,2|0.5,2 0.5,0",
        ['U'] = "0,2 0,0 1,0 1,2",
        ['V'] = "0,2 0.5,0 1,2",
        ['W'] = "0,2 0.25,0 0.5,1 0.75,0 1,2",
        ['X'] = "0,0 1,2|0,2 1,0",
        ['Y'] = "0,2 0.5,1 1,2|0.5,1 0.5,0",
        ['Z'] = "0,2 1,2 0,0 1,0",
        ['-'] = "0.2,1 0.8,1",
    });

    private static Dictionary<char, (double X, double Y)[][]> Build(Dictionary<char, string> source) =>
        source.ToDictionary(kv => kv.Key, kv => kv.Value.Split('|').Select(stroke => stroke.Split(' ').Select(point =>
        {
            var xy = point.Split(',');
            return (double.Parse(xy[0], CultureInfo.InvariantCulture), double.Parse(xy[1], CultureInfo.InvariantCulture));
        }).ToArray()).ToArray());
}
