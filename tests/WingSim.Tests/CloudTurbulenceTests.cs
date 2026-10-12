using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Turbulence;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Owner report: "inside clouds there is normally turbulence, in our simulator there isn't; some clouds generate
/// turbulence, some don't". The weather now derives turbulence (EDR, the ICAO metric: light 0.1–0.2, moderate
/// 0.3–0.4, severe ≥ 0.5 m^⅔/s) and convective drafts from the same cloud field the renderer draws, plus
/// clear-air turbulence from wind shear and mechanical turbulence from the surface wind.
/// </summary>
public sealed class CloudTurbulenceTests(ITestOutputHelper output)
{
    private static readonly LocalTangentFrame Frame = new(GeodeticPosition.FromDegrees(-23, -47, 0));

    private static WeatherSnapshot Snapshot(params CloudLayerSpec[] clouds) =>
        WeatherScenarioMapper.Build(WeatherScenario.Standard with { SurfaceTemperatureC = 25, DewPointC = 15, Clouds = clouds }, 0, Frame);

    private static WindQuery At(double east, double north, double altitude, double time = 0) =>
        new(Frame.LocalToEcef(new Vec3d(east, north, altitude)), altitude, altitude, time, Quatd.Identity);

    /// <summary>The point of the first volumetric layer's weather map with the most cloud (a cluster centre).</summary>
    private static (double East, double North) CloudCentre(WeatherSnapshot s, int layer = 0)
    {
        var clouds = s.Clouds!;
        double best = -1, be = 0, bn = 0;
        for (double e = -20_000; e <= 20_000; e += 500)
        {
            for (double n = -20_000; n <= 20_000; n += 500)
            {
                double w = clouds.LocalCoverage(layer, e, n);
                if (w > best)
                    (best, be, bn) = (w, e, n);
            }
        }
        return (be, bn);
    }

    [Theory]
    // genus, oktas, base/top ft AGL, expected in-cloud EDR range (ICAO intensity of the genus)
    [InlineData(CloudType.Cumulus, 4, 3_000, 7_000, 0.10, 0.20)]          // light
    [InlineData(CloudType.ToweringCumulus, 4, 3_000, 18_000, 0.28, 0.42)]  // moderate
    [InlineData(CloudType.Cumulonimbus, 4, 3_000, 35_000, 0.50, 0.70)]     // severe
    [InlineData(CloudType.Stratocumulus, 6, 3_000, 5_000, 0.08, 0.15)]     // light chop
    [InlineData(CloudType.Altocumulus, 5, 12_000, 14_000, 0.10, 0.25)]     // light (to moderate in castellanus)
    [InlineData(CloudType.Stratus, 8, 800, 2_500, 0.0, 0.05)]              // smooth
    [InlineData(CloudType.Altostratus, 8, 12_000, 16_000, 0.0, 0.06)]      // smooth
    [InlineData(CloudType.Nimbostratus, 8, 2_000, 9_000, 0.03, 0.10)]      // smooth to light
    public void EdrInsideAndOutsideEachGenus(CloudType type, int oktas, double baseFt, double topFt, double min, double max)
    {
        var s = Snapshot(new CloudLayerSpec(type, oktas, baseFt, topFt));
        var layer = s.Clouds!.Volumetric[0];
        var (e, n) = CloudCentre(s);
        // Densest height of the genus profile.
        double bestH = 0.5, bestP = 0;
        for (double h = 0.02; h < 1; h += 0.02)
        {
            double p = CloudLayers.Profile(type).Height(h);
            if (p > bestP)
                (bestP, bestH) = (p, h);
        }
        double inside = s.CloudTurbulence(At(e, n, layer.BaseMsl + bestH * layer.Thickness)).Edr;
        double above = s.CloudTurbulence(At(e, n, layer.TopMsl + 1500)).Edr;
        output.WriteLine($"{type} {oktas}/8: in-cloud EDR {inside:0.000}, 1 500 m above the top {above:0.000} m^2/3/s");
        Assert.InRange(inside, min, max);
        Assert.True(above < 0.01, "clear air above the layer is smooth");
    }

    [Fact]
    public void CirrusIsSmooth()
    {
        var s = Snapshot(new CloudLayerSpec(CloudType.Cirrus, 6, 30_000, 33_000));
        var ci = s.Clouds!.Cirrus!.Value;
        double edr = s.CloudTurbulence(At(0, 0, 0.5 * (ci.BaseMsl + ci.TopMsl))).Edr;
        output.WriteLine($"cirrus EDR {edr:0.000}");
        Assert.InRange(edr, 0.0, 0.05);
    }

    /// <summary>
    /// No step entering or leaving a cloud: vertically through base and top and horizontally across a cluster edge.
    /// A TCu base is sharp (the profile reaches its peak in ~6 % of 4.6 km), so the EDR ramps over ≈ 100 m there;
    /// the Dryden filters turn the σ ramp into a continuous gust field.
    /// </summary>
    [Fact]
    public void TransitionsAreSmooth()
    {
        var s = Snapshot(new CloudLayerSpec(CloudType.ToweringCumulus, 4, 3_000, 18_000));
        var l = s.Clouds!.Volumetric[0];
        var (e, n) = CloudCentre(s);
        double maxStep = 0, prev = double.NaN, maxDraftStep = 0, prevDraft = double.NaN;
        for (double z = l.BaseMsl - 600; z <= l.TopMsl + 600; z += 10)
        {
            var c = s.CloudTurbulence(At(e, n, z));
            double up = -s.WindNed(At(e, n, z)).Z;
            if (!double.IsNaN(prev))
            {
                maxStep = Math.Max(maxStep, Math.Abs(c.Edr - prev));
                maxDraftStep = Math.Max(maxDraftStep, Math.Abs(up - prevDraft));
            }
            prev = c.Edr;
            prevDraft = up;
        }
        double maxHorizontal = 0;
        prev = double.NaN;
        double mid = 0.5 * (l.BaseMsl + l.TopMsl);
        for (double x = e - 10_000; x <= e + 10_000; x += 20)
        {
            double edr = s.CloudTurbulence(At(x, n, mid)).Edr;
            if (!double.IsNaN(prev))
                maxHorizontal = Math.Max(maxHorizontal, Math.Abs(edr - prev));
            prev = edr;
        }
        output.WriteLine($"largest EDR change per 10 m vertically {maxStep:0.0000}, per 20 m horizontally {maxHorizontal:0.0000}; draft {maxDraftStep:0.000} m/s per 10 m");
        Assert.True(maxStep < 0.05 && maxHorizontal < 0.02 && maxDraftStep < 0.2);
    }

    /// <summary>
    /// Convective drafts: updrafts under and inside the clusters (Cu 1–3, TCu 5–10, Cb 10–30 m/s at the core of the
    /// field), sink between them, and no net vertical mass flux over the area.
    /// </summary>
    [Theory]
    [InlineData(CloudType.Cumulus, 7_000, 1.0, 3.0)]
    [InlineData(CloudType.ToweringCumulus, 18_000, 5.0, 10.0)]
    [InlineData(CloudType.Cumulonimbus, 35_000, 10.0, 30.0)]
    public void ConvectiveDraftsUnderAndInsideTheCells(CloudType type, double topFt, double minUp, double maxUp)
    {
        var s = Snapshot(new CloudLayerSpec(type, 3, 3_000, topFt));
        var l = s.Clouds!.Volumetric[0];
        var (e, n) = CloudCentre(s);
        double upInside = -s.WindNed(At(e, n, l.BaseMsl + 0.3 * l.Thickness)).Z;
        double upBelow = -s.WindNed(At(e, n, 0.7 * l.BaseMsl)).Z;
        double sum = 0, minDraft = 0;
        int count = 0;
        for (double x = -30_000; x <= 30_000; x += 1000)
        {
            for (double y = -30_000; y <= 30_000; y += 1000)
            {
                double w = -s.WindNed(At(x, y, 0.7 * l.BaseMsl)).Z;
                sum += w;
                minDraft = Math.Min(minDraft, w);
                count++;
            }
        }
        output.WriteLine($"{type}: updraft in the cell {upInside:0.0} m/s, under the base {upBelow:0.0} m/s; area mean {sum / count:+0.00;-0.00} m/s, strongest sink {minDraft:0.0} m/s");
        Assert.InRange(upInside, minUp, maxUp);
        Assert.True(upBelow > 0.3 * minUp);
        Assert.True(minDraft < -0.2, "sink between the cells");
        Assert.InRange(sum / count, -0.25 * minUp, 0.25 * minUp);
    }

    /// <summary>
    /// Clear-air turbulence: a jet stream with 70 kt of shear between FL300 and FL350 (Ri ≈ 0.2) is moderate;
    /// the presets' gentle shear aloft gives none.
    /// </summary>
    [Fact]
    public void ClearAirTurbulenceInJetStreamShear()
    {
        WeatherSnapshot Winds(double kt30, double kt35) => WeatherScenarioMapper.Build(WeatherScenario.Standard with
        {
            WindsAloft = [new WindLayerSpec(10_000, 270, 30), new WindLayerSpec(30_000, 270, kt30), new WindLayerSpec(35_000, 270, kt35)],
        }, 0, Frame);
        double fl325 = 32_500 * Units.FeetToMeters;
        double jet = Winds(80, 150).CloudTurbulence(At(0, 0, fl325)).Edr;
        double gentle = Winds(50, 60).CloudTurbulence(At(0, 0, fl325)).Edr;
        output.WriteLine($"FL325 between FL300/FL350: 80→150 kt EDR {jet:0.00}, 50→60 kt EDR {gentle:0.00}");
        Assert.InRange(jet, 0.3, 0.5);
        Assert.Equal(0, gentle, 3);
    }

    /// <summary>Mechanical turbulence: 25 kt of surface wind gives σ_w ≈ 0.1·W20 near the ground, more over rough ground.</summary>
    [Fact]
    public void SurfaceWindMakesMechanicalTurbulence()
    {
        var settings = TurbulenceSettings.Off with { Mechanical = true };
        double w20 = 22 * Units.KnotsToMps;
        var open = TurbulenceIntensity.Compute(settings, 15, 15, w20, 0, 10, 0.03);
        var city = TurbulenceIntensity.Compute(settings, 15, 15, w20, 0, 10, 0.5);
        var off = TurbulenceIntensity.Compute(TurbulenceSettings.Off, 15, 15, w20);
        output.WriteLine($"W20 22 kt: σ_w open {open.SigmaW:0.00} m/s, rough (z0 0.5) {city.SigmaW:0.00} m/s, off {off.SigmaW:0.00}");
        Assert.Equal(0.1 * w20, open.SigmaW, 6);
        Assert.True(city.SigmaW > 1.5 * open.SigmaW);
        Assert.Equal(0, off.SigmaW);
    }

    /// <summary>
    /// The 737 at 250 KIAS level inside a TCu field (moderate, EDR ≈ 0.35 → σ ≈ 3.6 m/s): vertical-acceleration
    /// RMS 0.08–0.25 g. Gust-response estimate (MIL-HDBK-1797 / Hoblit 1988): σ_nz ≈ ρVC_LαS/(2W)·σ_w·K with
    /// ρVC_LαS/(2W) ≈ 0.07 g per m/s at 3 000 m and an attenuation K ≈ 0.6–0.8 for the 737's short-period filtering
    /// of the 1 750 ft Dryden spectrum ⇒ ≈ 0.15–0.2 g; in Cu (light) a third of that. Same seed, same ride.
    /// </summary>
    [Fact]
    public void The737FeelsTheCloudsItFliesThrough()
    {
        (double Sigma, double[] Trace) Fly(CloudType type, double topFt, ulong seed)
        {
            using var sim = new SimHarness();
            var snapshot = WeatherScenarioMapper.Build(WeatherScenario.Standard with
            {
                SurfaceTemperatureC = 25, DewPointC = 15, Clouds = [new CloudLayerSpec(type, 8, 3_000, topFt)],
            }, 0, new LocalTangentFrame(SimHarness.Airport));
            snapshot = snapshot with { Turbulence = snapshot.Turbulence with { Seed = seed } };
            var layer = snapshot.Clouds!.Volumetric[0];
            double alt = layer.BaseMsl + 0.4 * layer.Thickness;
            sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = alt }, Math.PI / 2, 148, 3 * MathUtil.DegToRad, 70);
            sim.Aircraft.FlightModel.Weather.Submit(snapshot);
            sim.Run(10, () => sim.HoldAltitudeAndSpeed(alt, 250));
            var trace = new List<double>();
            double sum = 0, sum2 = 0;
            sim.Run(30, () =>
            {
                sim.HoldAltitudeAndSpeed(alt, 250);
                double g = sim["motion.load_factor"];
                trace.Add(g);
                sum += g;
                sum2 += g * g;
            });
            int k = trace.Count;
            return (Math.Sqrt(sum2 / k - sum * sum / k / k), [.. trace]);
        }

        var tcu = Fly(CloudType.ToweringCumulus, 18_000, 7);
        var again = Fly(CloudType.ToweringCumulus, 18_000, 7);
        var other = Fly(CloudType.ToweringCumulus, 18_000, 8);
        var cu = Fly(CloudType.Cumulus, 7_000, 7);
        var st = Fly(CloudType.Stratus, 7_000, 7);
        output.WriteLine($"σ(nz) at 250 KIAS: TCu {tcu.Sigma:0.000} g, Cu {cu.Sigma:0.000} g, St {st.Sigma:0.000} g; other seed TCu {other.Sigma:0.000} g");
        Assert.InRange(tcu.Sigma, 0.08, 0.25);
        Assert.InRange(cu.Sigma, 0.02, 0.10);
        Assert.True(st.Sigma < 0.5 * cu.Sigma, "stratus is smooth");
        Assert.Equal(tcu.Trace, again.Trace);           // deterministic for a seed
        Assert.NotEqual(tcu.Trace, other.Trace);
    }

    [Fact]
    public void EvaluationDoesNotAllocate()
    {
        var s = Snapshot(new CloudLayerSpec(CloudType.Cumulonimbus, 4, 3_000, 35_000), new CloudLayerSpec(CloudType.Cirrus, 3, 38_000, 40_000));
        var coupling = new AircraftWindCoupling();
        var q = At(1000, 2000, 2500);
        double acc = 0;
        long bytes = AllocationAssert.SteadyState(() =>
        {
            for (int i = 0; i < 1000; i++)
            {
                acc += s.CloudTurbulence(q).Edr + s.WindNed(q).Z;
                coupling.Update(s, q, new Vec3d(150, 0, 0), SimHarness.Dt);
            }
        });
        Assert.True(acc != 0);
        Assert.Equal(0, bytes);
    }
}
