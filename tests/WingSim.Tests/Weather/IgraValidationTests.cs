using System.Globalization;
using WingSim.Core.Mathematics;
using WingSim.Environment.Weather.Field;
using WingSim.Environment.Weather.Field.Grib2;
using Xunit.Abstractions;

namespace WingSim.Tests.Weather;

/// <summary>
/// The weather field's column against radiosonde ascents (research 14 B1 §6, research 13 §21): IGRA v2 soundings (NOAA
/// NCEI, public domain) at São Paulo/Campo de Marte (SBMT, BRM00083779), Rio de Janeiro/Galeão (SBGL, BRM00083746) and
/// Pittsburgh (PIT, USM00072520), 16 January and 16 July 2026 (southern summer and winter), 00 and 12 UTC, against the GFS
/// 0.25° analysis (f000) and the previous cycle's 6-hour forecast (f006) valid at launch time, cropped around each
/// station (<c>Fixtures/Weather/Igra</c>, <c>tools/validation/weather/make_fixtures.py</c>). Between 850 and 300 hPa the
/// model's temperature and wind at each reported pressure come from WingSim's column (bilinear in space; the height of
/// the pressure from the column's own hydrostatics).
/// </summary>
public class IgraValidationTests(ITestOutputHelper output)
{
    private static readonly (string Id, double Lat, double Lon)[] Stations =
    [
        ("BRM00083779", -23.5000, -46.6333),
        ("BRM00083746", -22.8167, -43.2500),
        ("USM00072520", 40.5167, -80.2167),
    ];

    private static readonly string[] Times = ["2026011600", "2026011612", "2026071600", "2026071612"];

    /// <summary>
    /// One reported level: pressure (Pa), geopotential height (gpm, NaN), temperature (K, NaN), wind east/north (m/s, NaN),
    /// seconds since launch (NaN) and the balloon's drift east/north of the station (m), integrated from the winds.
    /// </summary>
    private readonly record struct SondeLevel(double Pressure, double Height, double Temperature, double East, double North, double Elapsed,
        double DriftEast = 0, double DriftNorth = 0);

    [Theory]
    [InlineData(0, 1.5, 4.0)]
    [InlineData(6, 2.0, 5.0)]
    public void InterpolatedColumnMatchesIgraSounding(int lead, double maxTemperatureRms, double maxWindRms)
    {
        double sumT = 0, sumV = 0;
        int nT = 0, nV = 0, cases = 0;
        var heights = new List<double>();
        foreach (var (id, lat, lon) in Stations)
        {
            var soundings = ReadIgra(Grib2Tests.FixturePath("Igra", $"{id}-2026.txt"));
            foreach (string time in Times)
            {
                if (!soundings.TryGetValue(time, out var levels))
                    continue; // no ascent at that time (SBGL has none in mid-January)
                var field = WeatherFieldBuilder.FromGrib(
                    Grib2Reader.ReadFields(File.ReadAllBytes(Grib2Tests.FixturePath("Igra", $"gfs-{time}-f{lead:000}-{id}.grib2"))),
                    WeatherFieldSource.Gfs);
                var valid = DateTime.ParseExact(time, "yyyyMMddHH", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                Assert.Equal(valid, field.FirstTime);
                double cT = 0, cV = 0, drift = 0;
                int kT = 0, kV = 0;
                foreach (var l in levels)
                {
                    if (l.Pressure > 85_000 || l.Pressure < 30_000)
                        continue;
                    // Where the balloon is (it drifts with the wind: ~100 km in a winter jet by 300 hPa).
                    double la = lat + l.DriftNorth / 111_195.0;
                    double lo = lon + l.DriftEast / (111_195.0 * Math.Cos(la * Math.PI / 180));
                    la = Math.Clamp(la, field.SouthDeg, field.NorthDeg);
                    lo = Math.Clamp(lo, field.WestDeg, field.EastDeg);
                    drift = Math.Max(drift, Math.Sqrt(l.DriftEast * l.DriftEast + l.DriftNorth * l.DriftNorth));
                    var column = FieldColumnBuilder.Build(field, la, lo, valid);
                    double h = HeightOfPressure(column, l.Pressure);
                    if (!double.IsNaN(l.Temperature))
                    {
                        double d = column.Atmosphere.Temperature(h) - l.Temperature;
                        cT += d * d;
                        kT++;
                    }
                    if (!double.IsNaN(l.East))
                    {
                        var w = column.Wind.VelocityNed(h, h);
                        double de = w.Y - l.East, dn = w.X - l.North;
                        cV += de * de + dn * dn;
                        kV++;
                    }
                    if (!double.IsNaN(l.Height) && l.Pressure is 85_000 or 70_000 or 50_000 or 40_000 or 30_000)
                    {
                        // Height of the mandatory isobar: our column (US-1976 geometric of the model geopotential) vs the sonde's gpm.
                        double z = WingSim.Environment.Atmosphere.StandardAtmosphere.GeometricToGeopotential(h) - l.Height;
                        heights.Add(Math.Abs(z));
                        if (Math.Abs(z) > 100)
                            output.WriteLine($"  {id} {time} {l.Pressure / 100:0} hPa: sonde {l.Height:0} gpm, column {l.Height + z:0} gpm (suspect report)");
                    }
                }
                Assert.True(kT >= 5 && kV >= 5, $"{id} {time}: {kT} temperatures, {kV} winds in 850–300 hPa");
                output.WriteLine($"{id} {time} f{lead:000}: T RMS {Math.Sqrt(cT / kT):F2} K ({kT}), wind RMS {Math.Sqrt(cV / kV):F2} m/s ({kV}), drift to {drift / 1000:F0} km");
                sumT += cT;
                nT += kT;
                sumV += cV;
                nV += kV;
                cases++;
            }
        }
        double rmsT = Math.Sqrt(sumT / nT), rmsV = Math.Sqrt(sumV / nV);
        heights.Sort();
        output.WriteLine($"f{lead:000}, {cases} ascents: T RMS {rmsT:F2} K over {nT} levels, vector wind RMS {rmsV:F2} m/s over {nV}; " +
            $"mandatory isobar heights |Δz| median {heights[heights.Count / 2]:F0} gpm over {heights.Count} (diagnostic: SBMT codes 400/300 hPa in decametres)");
        Assert.True(cases >= 10, $"{cases} cases");
        Assert.True(rmsT <= maxTemperatureRms, $"T RMS {rmsT:F2} K");
        Assert.True(rmsV <= maxWindRms, $"wind RMS {rmsV:F2} m/s");
    }

    /// <summary>The US-1976 geometric height where the column's pressure equals <paramref name="pressure"/> (bisection).</summary>
    private static double HeightOfPressure(FieldColumn column, double pressure)
    {
        double lo = -1_000, hi = 30_000;
        for (int i = 0; i < 80; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (column.Atmosphere.Pressure(mid) > pressure)
                lo = mid;
            else
                hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    /// <summary>IGRA v2 station file: ascents by "yyyyMMddHH" (IGRA v2 data format description, NCEI 2016).</summary>
    private static Dictionary<string, List<SondeLevel>> ReadIgra(string path)
    {
        var result = new Dictionary<string, List<SondeLevel>>(StringComparer.Ordinal);
        List<SondeLevel>? current = null;
        foreach (var line in File.ReadLines(path))
        {
            if (line.StartsWith('#'))
            {
                string key = string.Concat(line.AsSpan(13, 4), line.AsSpan(18, 2), line.AsSpan(21, 2), line.AsSpan(24, 2));
                current = [];
                result[key] = current;
                continue;
            }
            if (current is null || line.Length < 51)
                continue;
            int etime = Field(line, 3, 5), press = Field(line, 9, 6), gph = Field(line, 16, 5), temp = Field(line, 22, 5), dir = Field(line, 40, 5), speed = Field(line, 46, 5);
            if (press <= 0)
                continue;
            double east = double.NaN, north = double.NaN;
            if (dir >= 0 && speed >= 0)
            {
                double from = dir * MathUtil.DegToRad, s = speed / 10.0;
                east = -Math.Sin(from) * s;
                north = -Math.Cos(from) * s;
            }
            double elapsed = etime >= 0 ? etime / 100 * 60 + etime % 100 : double.NaN;
            current.Add(new SondeLevel(press, gph > -8888 ? gph : double.NaN, temp > -8888 ? temp / 10.0 + 273.15 : double.NaN, east, north, elapsed));
        }
        foreach (var key in result.Keys.ToList())
            result[key] = WithDrift(result[key]);
        return result;
    }

    /// <summary>Balloon drift: the reported winds integrated over the elapsed time (trapezoid between levels with both).</summary>
    private static List<SondeLevel> WithDrift(List<SondeLevel> levels)
    {
        var track = levels.Where(l => !double.IsNaN(l.Elapsed) && !double.IsNaN(l.East)).OrderBy(l => l.Elapsed).ToList();
        var times = new List<double> { 0 };
        var east = new List<double> { 0 };
        var north = new List<double> { 0 };
        for (int i = 0; i < track.Count; i++)
        {
            var a = i == 0 ? track[0] with { Elapsed = 0 } : track[i - 1];
            var b = track[i];
            double dt = b.Elapsed - a.Elapsed;
            times.Add(b.Elapsed);
            east.Add(east[^1] + 0.5 * (a.East + b.East) * dt);
            north.Add(north[^1] + 0.5 * (a.North + b.North) * dt);
        }
        var result = new List<SondeLevel>(levels.Count);
        foreach (var l in levels)
        {
            double t = l.Elapsed;
            if (double.IsNaN(t))
            {
                // No time: that of the nearest level in pressure that has one.
                var near = levels.Where(o => !double.IsNaN(o.Elapsed)).OrderBy(o => Math.Abs(o.Pressure - l.Pressure)).FirstOrDefault();
                t = double.IsNaN(near.Elapsed) ? 0 : near.Elapsed;
            }
            int k = times.FindLastIndex(x => x <= t);
            if (k < 0)
                k = 0;
            double de = east[k], dn = north[k];
            if (k + 1 < times.Count && times[k + 1] > times[k])
            {
                double f = (t - times[k]) / (times[k + 1] - times[k]);
                de += (east[k + 1] - east[k]) * f;
                dn += (north[k + 1] - north[k]) * f;
            }
            result.Add(l with { DriftEast = de, DriftNorth = dn });
        }
        return result;
    }

    private static int Field(string line, int start, int length) =>
        int.Parse(line.AsSpan(start, length).Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
}
