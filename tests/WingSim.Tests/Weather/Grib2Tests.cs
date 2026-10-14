using System.Globalization;
using WingSim.Environment.Weather.Field.Grib2;

namespace WingSim.Tests.Weather;

/// <summary>
/// WingSim's own GRIB2 decoder (research 14 B1 §0 decision 2) against ecCodes on versioned fixtures
/// (<c>Fixtures/Weather/Gfs</c>, built by <c>tools/validation/weather/make_fixtures.py</c>; NOAA data, public domain).
/// </summary>
public class Grib2Tests
{
    internal static string FixturePath(params string[] parts) =>
        Path.Combine([AppContext.BaseDirectory, "Fixtures", "Weather", .. parts]);

    [Theory]
    [InlineData("simple", 0)]
    [InlineData("complex", 2)]
    [InlineData("complex-spatial", 3)]
    [InlineData("ccsds", 42)]
    [InlineData("bitmap", 0)]
    public void Grib2DecodesSimpleAndComplexPacking(string name, int template)
    {
        var fields = Grib2Reader.ReadFields(File.ReadAllBytes(FixturePath("Gfs", $"packing-{name}.grib2")));
        var f = Assert.Single(fields);
        Assert.Equal(template, f.DataTemplate);
        Assert.Equal(new Grib2Parameter(0, 0, 0), f.Parameter);
        Assert.Equal(Grib2Level.Isobaric, f.Level.Type);
        Assert.Equal(50000, f.Level.Value);
        Assert.Equal((48, 40), (f.Grid.Ni, f.Grid.Nj));
        Assert.Equal(new DateTime(2026, 10, 14, 0, 0, 0, DateTimeKind.Utc), f.ValidTime);

        var values = f.Decode();
        var bytes = File.ReadAllBytes(FixturePath("Gfs", $"packing-{name}.f32"));
        var reference = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, reference, 0, bytes.Length);
        Assert.Equal(reference.Length, values.Length);
        // Two correct decoders agree to half the quantisation step 2^E/10^D (plus float32 rounding of ~250 K).
        double tolerance = 0.5 * f.Precision + 3e-5;
        int missing = 0;
        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(float.IsNaN(reference[i]), float.IsNaN(values[i]));
            if (float.IsNaN(reference[i]))
            {
                missing++;
                continue;
            }
            Assert.True(Math.Abs(values[i] - reference[i]) <= tolerance, $"{name}[{i}]: {values[i]} vs {reference[i]}");
            Assert.InRange(values[i], 230f, 280f); // 500 hPa temperatures over South America
        }
        Assert.Equal(name == "bitmap" ? (values.Length + 6) / 7 : 0, missing);
    }

    [Fact]
    public void Grib2RejectsUnknownTemplates()
    {
        var bytes = File.ReadAllBytes(FixturePath("Gfs", "packing-simple.grib2"));
        // Patch the data representation template (section 5, octets 10–11) to 5.40, JPEG 2000.
        int p = 16;
        while (bytes[p + 4] != 5)
            p += (bytes[p] << 24) | (bytes[p + 1] << 16) | (bytes[p + 2] << 8) | bytes[p + 3];
        bytes[p + 9] = 0;
        bytes[p + 10] = 40;
        var ex = Assert.Throws<NotSupportedException>(() => Grib2Reader.ReadFields(bytes));
        Assert.Contains("5.40", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>A real NOMADS subset (NCEP's server-side output): every message's identification and values as ecCodes reads them.</summary>
    [Theory]
    [InlineData("corridor-2026101400-f000")]
    [InlineData("corridor-2026101400-f001")]
    public void NomadsSubsetMatchesEcCodes(string name)
    {
        var fields = Grib2Reader.ReadFields(File.ReadAllBytes(FixturePath("Gfs", name + ".grib2")));
        var rows = File.ReadAllLines(FixturePath("Gfs", name + ".ref.csv")).Skip(1).ToArray();
        Assert.Equal(rows.Length, fields.Count);
        foreach (var row in rows)
        {
            var c = row.Split(',');
            double D(int i) => double.Parse(c[i], CultureInfo.InvariantCulture);
            var f = fields[int.Parse(c[0], CultureInfo.InvariantCulture)];
            Assert.Equal(new Grib2Parameter((int)D(1), (int)D(2), (int)D(3)), f.Parameter);
            Assert.Equal((int)D(4), f.Level.Type);
            Assert.Equal(D(5), f.Level.Value, 6);
            Assert.Equal(((int)D(6), (int)D(7)), (f.Grid.Ni, f.Grid.Nj));
            Assert.Equal(D(8), f.Grid.FirstLatitudeDeg, 6);
            Assert.Equal(D(9), f.Grid.FirstLongitudeDeg, 6);
            Assert.Equal(D(10), f.ForecastOffset.TotalHours, 9);
            var v = f.Decode();
            double tolerance = 0.5 * f.Precision + Math.Abs(D(11)) * 1e-7;
            Assert.True(Math.Abs(v[0] - D(11)) <= tolerance, $"{row}: first {v[0]}");
            Assert.True(Math.Abs(v[v.Length / 2] - D(12)) <= tolerance, $"{row}: middle {v[v.Length / 2]}");
            Assert.True(Math.Abs(v[^1] - D(13)) <= tolerance, $"{row}: last {v[^1]}");
        }
    }
}
