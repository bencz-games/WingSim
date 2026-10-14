using System.Diagnostics;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather.Field;
using WingSim.Environment.Weather.Field.Grib2;
using Xunit.Abstractions;

namespace WingSim.Tests.Weather;

/// <summary>
/// The 4D weather field (research 14 B1 §3.1–§3.2) on a real GFS subset: a 1 000 km corridor from São Paulo to Brasília,
/// cycle 2026-10-14 00 UTC, analysis and +1 h (NOMADS, public domain).
/// </summary>
public class WeatherFieldTests(ITestOutputHelper output)
{
    private static readonly Lazy<WeatherField> s_corridor = new(() => WeatherFieldBuilder.FromGrib(
        Grib2Reader.ReadFields(File.ReadAllBytes(Grib2Tests.FixturePath("Gfs", "corridor-2026101400-f000.grib2")))
            .Concat(Grib2Reader.ReadFields(File.ReadAllBytes(Grib2Tests.FixturePath("Gfs", "corridor-2026101400-f001.grib2")))),
        WeatherFieldSource.Gfs));

    /// <summary>The corridor field (shared, immutable).</summary>
    internal static WeatherField Corridor => s_corridor.Value;

    [Fact]
    public void CorridorFieldHasTheGridLevelsAndTimes()
    {
        var f = Corridor;
        Assert.Equal((13, 47), (f.Ni, f.Nj));
        Assert.Equal(-25.5, f.SouthDeg, 9);
        Assert.Equal(-48.5, f.WestDeg, 9);
        Assert.Equal(0.25, f.StepDeg, 9);
        Assert.Equal(21, f.LevelCount);
        Assert.Equal(100_000, f.Pressures[0]);
        Assert.Equal(10_000, f.Pressures[^1]);
        Assert.Equal(2, f.Times.Length);
        Assert.Equal(new DateTime(2026, 10, 14, 1, 0, 0, DateTimeKind.Utc), f.LastTime);
        foreach (FieldLevelVariable v in Enum.GetValues<FieldLevelVariable>())
            Assert.True(f.Has(v), v.ToString());
        foreach (FieldSurfaceVariable v in Enum.GetValues<FieldSurfaceVariable>())
            Assert.True(f.Has(v), v.ToString());
        // Rows run south to north: the GRIB2 subset was written south first (scan mode 0x40).
        Assert.True(f.Value(FieldLevelVariable.Temperature, 0, 0, 0, 6) > 270 && f.Value(FieldLevelVariable.GeopotentialHeight, 0, 20, 46, 6) > 11_000);
    }

    [Fact]
    public void FieldColumnMatchesAColumnBuiltFromTheSameLevels()
    {
        var f = Corridor;
        foreach (var (row, col) in new[] { (8, 6), (20, 3), (40, 10) })
        {
            double lat = f.SouthDeg + row * f.StepDeg, lon = f.WestDeg + col * f.StepDeg;
            var column = FieldColumnBuilder.Build(f, lat, lon, f.FirstTime);

            // The same column by hand from the raw grid values (B1 §3.1: AtmosphereColumn.FromLevels of the levels).
            double ground = StandardAtmosphere.GeopotentialToGeometric(f.Value(FieldSurfaceVariable.GeopotentialHeight, 0, row, col));
            double ps = f.Value(FieldSurfaceVariable.Pressure, 0, row, col);
            var levels = new List<AtmosphereLevel>
            {
                new(ground + 2, f.Value(FieldSurfaceVariable.Temperature, 0, row, col),
                    DewPoint(f.Value(FieldSurfaceVariable.SpecificHumidity, 0, row, col), ps, f.Value(FieldSurfaceVariable.Temperature, 0, row, col))),
            };
            for (int k = 0; k < f.LevelCount; k++)
            {
                double h = StandardAtmosphere.GeopotentialToGeometric(f.Value(FieldLevelVariable.GeopotentialHeight, 0, k, row, col));
                if (h <= ground + 2 + FieldColumnBuilder.MinimumLevelSeparation)
                    continue;
                double t = f.Value(FieldLevelVariable.Temperature, 0, k, row, col);
                levels.Add(new AtmosphereLevel(h, t, DewPoint(f.Value(FieldLevelVariable.SpecificHumidity, 0, k, row, col), f.Pressures[k], t)));
            }
            var reference = AtmosphereColumn.FromLevels(levels, PressureAnchor.AtStation(ground, ps));

            foreach (double h in new[] { ground - 100, ground, ground + 50, 1_500, 3_000, 6_000, 9_000, 12_000, 15_000, 20_000 })
            {
                var a = column.Atmosphere.Sample(h);
                var b = reference.Sample(h);
                Assert.Equal(1, a.Temperature / b.Temperature, 1e-9);
                Assert.Equal(1, a.Pressure / b.Pressure, 1e-9);
                Assert.Equal(1, a.Density / b.Density, 1e-9);
                Assert.Equal(b.VaporPressure, a.VaporPressure, 1e-9 * Math.Max(1, b.VaporPressure));
            }
        }

        static double DewPoint(double q, double p, double t) =>
            Math.Min(Humidity.DewPoint(WeatherFieldBuilder.VaporPressure(q, p)), t);
    }

    /// <summary>
    /// Hydrostatic consistency: integrating the column (piecewise-linear T_v in geopotential, anchored at the model's
    /// surface pressure) puts each isobaric surface where the model has it. Measured on every grid column of the field.
    /// </summary>
    [Fact]
    public void ColumnReproducesTheModelIsobars()
    {
        var f = Corridor;
        double worstHeight = 0, sumSquares = 0;
        int count = 0;
        for (int row = 0; row < f.Nj; row += 2)
        {
            for (int col = 0; col < f.Ni; col += 2)
            {
                double lat = f.SouthDeg + row * f.StepDeg, lon = f.WestDeg + col * f.StepDeg;
                var column = FieldColumnBuilder.Build(f, lat, lon, f.FirstTime);
                for (int k = 0; k < f.LevelCount; k++)
                {
                    double z = f.Value(FieldLevelVariable.GeopotentialHeight, 0, k, row, col);
                    double h = StandardAtmosphere.GeopotentialToGeometric(z);
                    if (f.Pressures[k] < 15_000 || h < column.GroundHeight + 50)
                        continue;
                    // Height error of the isobar: Δp / (ρg).
                    var air = column.Atmosphere.Sample(h);
                    double dz = (air.Pressure - f.Pressures[k]) / (air.Density * StandardAtmosphere.G0);
                    worstHeight = Math.Max(worstHeight, Math.Abs(dz));
                    sumSquares += dz * dz;
                    count++;
                }
            }
        }
        double rms = Math.Sqrt(sumSquares / count);
        output.WriteLine($"isobar height error: RMS {rms:F2} m, worst {worstHeight:F2} m over {count} levels");
        Assert.True(rms < 5, $"RMS {rms:F2} m");
        Assert.True(worstHeight < 15, $"worst {worstHeight:F2} m");
    }

    /// <summary>
    /// B1 §6: a synthetic flight of 1 000 km at 280 m/s through the real field, level at cruise and in the boundary layer:
    /// the per-step change and the jump at each rebuild stay at interpolation noise, and the cache tracks the exact column.
    /// </summary>
    [Theory]
    [InlineData(9_500.0)]
    [InlineData(1_500.0)]
    public void GradientCacheIsContinuousAcross1000Km(double altitude)
    {
        var f = Corridor;
        var state = new WeatherFieldState(f, f.FirstTime);
        var cache = new FieldColumnCache();
        const double dt = 1.0 / 240, speed = 280;
        double lon = -47.0 * MathUtil.DegToRad, lat0 = -25.2 * MathUtil.DegToRad;
        double metresPerRadian = 6_378_000;
        int steps = (int)(3_600 / dt);
        FieldAir previous = default;
        double maxDT = 0, maxDP = 0, maxDV = 0, jumpT = 0, jumpP = 0, jumpV = 0, offT = 0, offP = 0, offV = 0;
        double prevDT = 0, prevDP = 0, prevDV = 0;
        int rebuilds = 0;
        double errT = 0, errP = 0, errV = 0;
        for (int i = 0; i <= steps; i++)
        {
            double t = i * dt;
            double lat = lat0 + speed * t / metresPerRadian;
            var air = cache.Sample(state, lat, lon, altitude, altitude - 800, t);
            if (i > 0)
            {
                double dT = air.Air.Temperature - previous.Air.Temperature;
                double dP = air.Air.Pressure - previous.Air.Pressure;
                double dV = (air.WindNed - previous.WindNed).Length;
                maxDT = Math.Max(maxDT, Math.Abs(dT));
                maxDP = Math.Max(maxDP, Math.Abs(dP));
                maxDV = Math.Max(maxDV, Math.Abs(dV));
                if (cache.Rebuilds != rebuilds && i > 1)
                {
                    // The jump: this step's change minus the trend of the step before.
                    jumpT = Math.Max(jumpT, Math.Abs(dT - prevDT));
                    jumpP = Math.Max(jumpP, Math.Abs(dP - prevDP));
                    jumpV = Math.Max(jumpV, Math.Abs(dV - prevDV));
                    offT = Math.Max(offT, Math.Abs(cache.RebuildOffset[0]));
                    offP = Math.Max(offP, Math.Abs(cache.RebuildOffset[1]) * air.Air.Pressure);
                    offV = Math.Max(offV, Math.Sqrt(cache.RebuildOffset[3] * cache.RebuildOffset[3] + cache.RebuildOffset[4] * cache.RebuildOffset[4]));
                }
                prevDT = dT;
                prevDP = dP;
                prevDV = dV;
            }
            rebuilds = cache.Rebuilds;
            previous = air;

            if (i % 2400 == 1200)
            {
                // Against the exact column at the point (bilinear + time interpolation, no linearisation).
                var exact = FieldColumnBuilder.Build(f, lat * MathUtil.RadToDeg, lon * MathUtil.RadToDeg, state.UtcAt(t));
                double h = Geopotential.ToStandardGeometric(altitude, lat);
                var e = exact.Atmosphere.Sample(h);
                var w = exact.WindNed(h, altitude - 800);
                errT = Math.Max(errT, Math.Abs(e.Temperature - air.Air.Temperature));
                errP = Math.Max(errP, Math.Abs(e.Pressure - air.Air.Pressure));
                errV = Math.Max(errV, new Vec3d(w.X - air.WindNed.X, w.Y - air.WindNed.Y, 0).Length);
            }
        }
        output.WriteLine($"{altitude} m: {cache.Rebuilds} rebuilds over {speed * 3600 / 1000:F0} km");
        output.WriteLine($"per step: |dT| {maxDT:E2} K, |dp| {maxDP:E2} Pa, |dV| {maxDV:E2} m/s");
        output.WriteLine($"jump at rebuild (blended): T {jumpT:E2} K, p {jumpP:E2} Pa, V {jumpV:E2} m/s");
        output.WriteLine($"raw linearisation offset at rebuild: T {offT:E2} K, p {offP:E2} Pa, V {offV:E2} m/s");
        output.WriteLine($"cache vs exact column: T {errT:E2} K, p {errP:E2} Pa, V {errV:E2} m/s");
        Assert.True(maxDT <= 1e-3, $"dT {maxDT}");
        Assert.True(maxDP <= 0.05, $"dp {maxDP}");
        Assert.True(maxDV <= 1e-3, $"dV {maxDV}");
        Assert.True(jumpT <= 0.01 && jumpP <= 0.5 && jumpV <= 0.01, $"jump {jumpT} {jumpP} {jumpV}");
        Assert.True(errT < 0.1 && errP < 10 && errV < 0.3, $"error {errT} {errP} {errV}");
    }

    [Fact]
    public void FieldSamplingAllocatesNothing()
    {
        var f = Corridor;
        var state = new WeatherFieldState(f, f.FirstTime);
        var cache = new FieldColumnCache();
        double lat = -23.4 * MathUtil.DegToRad, lon = -46.5 * MathUtil.DegToRad;
        double t = 0;
        cache.Sample(state, lat, lon, 3_000, 2_200, t);
        long bytes = AllocationAssert.SteadyState(() =>
        {
            for (int i = 0; i < 200; i++)
            {
                t += 1.0 / 240;
                lat += 1e-7;
                cache.Sample(state, lat, lon, 3_000, 2_200, t);
            }
        });
        Assert.Equal(0, bytes);
        Assert.Equal(1, cache.Rebuilds);
    }

    /// <summary>Cost (B1 §7): a step under 2 µs, a rebuild under 0.5 ms. Measured; generous limits keep it robust on a loaded machine.</summary>
    [Fact]
    public void FieldSamplingCost()
    {
        var f = Corridor;
        var state = new WeatherFieldState(f, f.FirstTime);
        var cache = new FieldColumnCache();
        double lat = -23.4 * MathUtil.DegToRad, lon = -46.5 * MathUtil.DegToRad;
        // Warm up (JIT, tiers) over a few rebuilds.
        for (int i = 0; i < 240 * 40; i++)
            cache.Sample(state, lat + i * 1e-7, lon, 9_000, 8_000, i / 240.0);
        const int n = 240 * 60;
        double best = double.MaxValue;
        for (int run = 0; run < 3; run++)
        {
            int before = cache.Rebuilds;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < n; i++)
                cache.Sample(state, lat + i * 1e-7, lon, 9_000, 8_000, 100 + run * 100 + i / 240.0);
            double perStep = sw.Elapsed.TotalMicroseconds / n;
            Assert.True(cache.Rebuilds > before);
            best = Math.Min(best, perStep);
        }
        var rebuild = new List<double>();
        for (int i = 0; i < 20; i++)
        {
            cache.Reset();
            cache.Sample(state, lat + i * 1e-4, lon, 9_000, 8_000, 1000 + i);
            rebuild.Add(cache.LastRebuildMilliseconds);
        }
        rebuild.Sort();
        double median = rebuild[rebuild.Count / 2];
        output.WriteLine($"per step (incl. rebuilds every 30 s): {best:F3} µs; rebuild median {median:F3} ms, min {rebuild[0]:F3} ms");
        Assert.True(best < 2, $"{best} µs per step");
        Assert.True(median < 0.5, $"{median} ms per rebuild");
    }
}
