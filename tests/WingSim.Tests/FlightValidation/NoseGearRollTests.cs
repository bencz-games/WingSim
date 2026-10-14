using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Physics.Contact;
using Xunit.Abstractions;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// Owner-visible defect found with <c>--trace</c> at SBRJ: during the take-off roll the nose-gear load swung between
/// 0 and 22 kN from ~60 kt on, with the nose wheel leaving the runway for tenths of a second, so the nose wheel
/// steering came and went. At take-off thrust the thrust line (1.7 m below the CG) and the acceleration unload the
/// nose from ≈ 49 kN to ≈ 20 kN — physics — but the nose strut's extended pre-load was 20 kN, so it topped out and
/// the nose rode on its lightly damped tyres over the real runway's millimetre roughness; and the fixed take-off
/// trim (5.5 u) was too nose-up for the default CG, so the nose was nearly self-rotating (≈ 5 kN) 20 kt before VR.
/// Fixes: nose strut pre-load after Currey (extended:static ≈ 1:4), tyre damping that also acts on the airframe
/// mass a topped-out strut makes the tyres carry, and the take-off trim for the CG (≈ 3.6 u here).
/// Before: 60–130 KIAS nose load 11.5 ± 9.0 kN, off the runway 2.8 s. After: 17.6 ± 2.8 kN, never below 10 kN.
/// </summary>
public sealed class NoseGearRollTests(ITestOutputHelper output)
{
    /// <summary>
    /// A paved surface with ±5 mm of roughness along the take-off direction (wavelengths 9–37 m: a "good" runway,
    /// IRI ≈ 1–2 m/km, ICAO Annex 14 Att. A §5). Wraps the flat airport.
    /// </summary>
    private sealed class RoughRunway(IGroundProvider flat, LocalTangentFrame frame, double heading) : IGroundProvider
    {
        public GroundSample Query(Vec3d pointEcef)
        {
            var g = flat.Query(pointEcef);
            var p = frame.EcefToLocal(pointEcef);
            double x = p.X * Math.Sin(heading) + p.Y * Math.Cos(heading);
            double bump = 0.003 * Math.Sin(2 * Math.PI * x / 23) + 0.0015 * Math.Sin(2 * Math.PI * x / 37 + 1.3)
                          + 0.001 * Math.Sin(2 * Math.PI * x / 9 + 0.4);
            return g with { HeightAboveGround = g.HeightAboveGround - bump, GroundElevation = g.GroundElevation + bump };
        }

        public double GeoidUndulation(double latitude, double longitude) => flat.GeoidUndulation(latitude, longitude);
    }

    [Fact]
    public void NoseWheelStaysOnTheRoughRunwayUntilRotation()
    {
        using var sim = new SimHarness();
        double heading = Math.PI / 2;
        sim.Aircraft.FlightModel.Ground = new RoughRunway(sim.World, sim.World.Frame, heading);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, heading);
        sim["controls.flaps.lever"] = 3;
        sim["surfaces.flap.L.deg"] = sim["surfaces.flap.R.deg"] = 5;
        sim["surfaces.slat.L.pct"] = sim["surfaces.slat.R.pct"] = 50;
        // Take-off trim for this CG from the package's performance data, as the flight setup sets it.
        var model = Performance.TakeoffPerformanceFitTests.Model();
        double trim = model.StabTrim(model.Definition.Flaps.Single(f => f.Name == "5"), sim["mass.cg_x_m"]);
        sim["controls.stab_trim"] = trim;
        sim["controls.parking_brake"] = 0;
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 1.0;
        double minLoad = double.MaxValue, sum = 0, sum2 = 0, minStrut = double.MaxValue, airborneTime = 0;
        int n = 0;
        var bandMin = new double[8];
        var bandSum = new double[8];
        var bandN = new int[8];
        Array.Fill(bandMin, double.MaxValue);
        while (sim["airdata.ias_kt"] < 130)
        {
            sim.Run(SimHarness.Dt);
            if (sim["airdata.ias_kt"] < 60)
                continue;
            double load = sim["gear.nose.load_n"];
            int band = Math.Min(7, (int)((sim["airdata.ias_kt"] - 60) / 10));
            bandMin[band] = Math.Min(bandMin[band], load);
            bandSum[band] += load;
            bandN[band]++;
            minLoad = Math.Min(minLoad, load);
            minStrut = Math.Min(minStrut, sim["gear.nose.strut_m"]);
            if (load <= 0)
                airborneTime += SimHarness.Dt;
            sum += load;
            sum2 += load * load;
            n++;
        }
        double mean = sum / n, rms = Math.Sqrt(Math.Max(0, sum2 / n - mean * mean));
        output.WriteLine($"trim {trim:0.00} u; 60–130 KIAS: nose load mean {mean / 1000:0.0} kN, fluctuation RMS {rms / 1000:0.0} kN, min {minLoad / 1000:0.0} kN, " +
                         $"nose wheel off the ground {airborneTime:0.00} s, min strut stroke {minStrut:0.000} m");
        for (int b = 0; b < 7; b++)
            output.WriteLine($"  {60 + 10 * b}–{70 + 10 * b} kt: mean {bandSum[b] / Math.Max(1, bandN[b]) / 1000:0.0} kN, min {bandMin[b] / 1000:0.0} kN");
        Assert.True(minLoad > 0, "the nose wheel must stay on the runway before rotation");
        Assert.True(rms < 0.3 * mean, "the nose must not bounce on millimetre roughness");
    }
}
