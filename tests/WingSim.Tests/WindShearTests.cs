using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Gusts;
using WingSim.Environment.Weather.Shear;
using Xunit.Abstractions;

namespace WingSim.Tests;

public class WindShearTests(ITestOutputHelper output)
{
    private static readonly GeodeticPosition Center = GeodeticPosition.FromDegrees(-23.0, -47.0, 0);

    private static OsegueraBowlesMicroburst Burst(double peak = 12) =>
        OsegueraBowlesMicroburst.FromPeakOutflow(Center, peak, radius: 1000, heightScale: 400, boundaryLayerThickness: 30);

    private static WindQuery QueryAt(double north, double east, double height, double time = 0)
    {
        var q = Wgs84.NedToEcef(Center.Latitude, Center.Longitude);
        var p = Wgs84.GeodeticToEcef(Center) + q.Rotate(new Vec3d(north, east, -height));
        return new WindQuery(p, height, height, time, q);
    }

    [Fact]
    public void OsegueraBowlesIsDivergenceFree()
    {
        var mb = Burst();
        double lambda = mb.Lambda;
        foreach (double r in new[] { 50.0, 500, 1000, 1500, 3000 })
        {
            foreach (double z in new[] { 5.0, 30, 100, 300, 800 })
            {
                const double d = 1e-3;
                double dru = ((r + d) * mb.RadialVelocity(r + d, z, 1) - (r - d) * mb.RadialVelocity(r - d, z, 1)) / (2 * d) / r;
                double dwz = (mb.VerticalVelocity(r, z + d, 1) - mb.VerticalVelocity(r, z - d, 1)) / (2 * d);
                Assert.True(Math.Abs(dru + dwz) < 1e-7 * lambda, $"r={r} z={z}: div={dru + dwz:E3}");
            }
        }
        Assert.Equal(0, mb.VerticalVelocity(700, 0, 1), 1e-12);
        Assert.Equal(-lambda * (400 - 30), mb.VerticalVelocity(0, 20000, 1), 1e-6);
    }

    [Fact]
    public void PeakOutflowIsWhereTheModelSaysAndAsRequested()
    {
        var mb = Burst(15);
        Assert.Equal(1.1209, OsegueraBowlesMicroburst.PeakRadiusRatio, 1e-4);
        Assert.Equal(15, mb.PeakOutflow, 1e-9);
        double best = 0, rBest = 0, zBest = 0;
        for (double r = 500; r <= 2000; r += 1)
            for (double z = 20; z <= 200; z += 0.5)
            {
                double u = mb.RadialVelocity(r, z, 1);
                if (u > best) (best, rBest, zBest) = (u, r, z);
            }
        Assert.Equal(15, best, 1e-3);
        Assert.Equal(1120.9, rBest, 1.5);
        Assert.Equal(mb.PeakOutflowHeight, zBest, 0.5);

        // Through the WindFeature interface: north of the centre the outflow blows north.
        var w = mb.VelocityNed(QueryAt(rBest, 0, zBest));
        Assert.Equal(15, w.X, 0.05);
        Assert.Equal(0, w.Y, 0.05);
    }

    /// <summary>
    /// Straight penetration at 300 m AGL and 70 m/s: headwind → downdraft → tailwind, and the F-factor
    /// estimated from consecutive samples matches the analytic value at the core:
    /// F = V·λ·Z(z)/(2g) + λ·B(z)/V_air, Z = e^(−z/z*) − e^(−z/ε), B = ε(e^(−z/ε) − 1) − z*(e^(−z/z*) − 1).
    /// </summary>
    [Theory]
    [InlineData(12)]
    [InlineData(20)]
    public void FFactorAlongAPenetrationMatchesTheAnalyticValue(double peakOutflow)
    {
        var mb = Burst(peakOutflow);
        const double v = 70, z = 300, dt = 1.0 / 240;
        var estimator = new FFactorEstimator();
        double fMax = 0, fCenter = 0, headwindMax = 0, tailwindMax = 0, downMax = 0, avgMax = 0;
        for (double x = -4000; x <= 4000; x += v * dt)
        {
            var wind = mb.VelocityNed(QueryAt(x, 0, z));
            var air = new Vec3d(v, 0, 0) - wind;
            estimator.Update(wind, air, dt);
            fMax = Math.Max(fMax, estimator.Value);
            avgMax = Math.Max(avgMax, estimator.Averaged);
            if (Math.Abs(x) < v * dt / 2) fCenter = estimator.Value;
            headwindMax = Math.Max(headwindMax, -estimator.Tailwind);
            tailwindMax = Math.Max(tailwindMax, estimator.Tailwind);
            downMax = Math.Max(downMax, wind.Z);
        }
        double lam = mb.Lambda, zs = 400, eps = 30;
        double zf = Math.Exp(-z / zs) - Math.Exp(-z / eps);
        double bf = eps * (Math.Exp(-z / eps) - 1) - zs * (Math.Exp(-z / zs) - 1);
        // dW_x/dt uses the ground speed (the path), −W_h/V the airspeed, which includes the downdraft.
        double fAnalytic = v * lam * zf / (2 * Units.StandardGravity) + lam * bf / Math.Sqrt(v * v + lam * bf * lam * bf);
        output.WriteLine($"u_max={peakOutflow} m/s (ΔV={2 * peakOutflow * Units.MpsToKnots:F0} kt), λ={lam:F4}/s: " +
                         $"F_core analytic={fAnalytic:F3}, estimated={fCenter:F3}, max={fMax:F3}, 1-km avg max={avgMax:F3}; " +
                         $"headwind {headwindMax:F1} m/s, tailwind {tailwindMax:F1} m/s, downdraft {downMax:F1} m/s");
        Assert.Equal(fAnalytic, fCenter, fAnalytic * 0.01);
        Assert.True(headwindMax > 0.6 * peakOutflow && tailwindMax > 0.6 * peakOutflow);
        Assert.True(avgMax > 0.1, "a microburst of this strength must trip the 0.1 alert threshold");
    }

    [Fact]
    public void EnvelopeAndDrift()
    {
        var mb = new OsegueraBowlesMicroburst(Center, 1000, 400, 30, 0.02, startTime: 10, growthTime: 60, holdTime: 120,
            decayTime: 60, driftNed: new Vec3d(0, 5, 0));
        Assert.Equal(0, mb.Envelope(5));
        Assert.Equal(0.5, mb.Envelope(40), 1e-12);
        Assert.Equal(1, mb.Envelope(100));
        Assert.Equal(0.5, mb.Envelope(220), 1e-12);
        Assert.Equal(0, mb.Envelope(260));
        // After 100 s the cell centre has moved 500 m east.
        var (n, e) = mb.OffsetFromCenter(QueryAt(0, 500, 100, 110));
        Assert.Equal(0, n, 0.01);
        Assert.Equal(0, e, 0.01);
    }

    [Fact]
    public void CosineGustEventPhases()
    {
        var g = new CosineGustEvent(new Vec3d(0, 10, 0), startTime: 2, riseTime: 2, holdTime: 3, decayTime: 1);
        Assert.Equal(0, g.Profile(1.9));
        Assert.Equal(0.5, g.Profile(3), 1e-12);
        Assert.Equal(1, g.Profile(5));
        Assert.Equal(0.5, g.Profile(7.5), 1e-12);
        Assert.Equal(0, g.Profile(8.1));
        Assert.Equal(5, g.VelocityNed(QueryAt(0, 0, 100, 3)).Y, 1e-9);
    }

    [Fact]
    public void SpatialGustSweepsFromNoseToTail()
    {
        // Ground-fixed gust, aircraft flying north: propagation −north. 1−cos over 2·d_m = 60 m.
        var gust = new SpatialCosineGust(Center, new Vec3d(-1, 0, 0), 30, new Vec3d(0, 0, -8), GustShape.Full);
        // A point 15 m further north (the nose) is 15 m deeper into the gust than the CG.
        double cg = gust.PenetrationDistance(QueryAt(-10, 0, 100));
        double nose = gust.PenetrationDistance(QueryAt(5, 0, 100));
        Assert.Equal(15, nose - cg, 1e-6);
        Assert.Equal(-8, gust.VelocityNed(QueryAt(30, 0, 100)).Z, 1e-6);       // peak at x = d_m
        Assert.Equal(0, gust.VelocityNed(QueryAt(-1, 0, 100)).Z, 1e-9);        // not reached yet
        Assert.Equal(0, gust.VelocityNed(QueryAt(61, 0, 100)).Z, 1e-9);        // passed
        var ramp = new SpatialCosineGust(Center, new Vec3d(-1, 0, 0), 30, new Vec3d(0, 0, -8), GustShape.Ramp);
        Assert.Equal(-8, ramp.VelocityNed(QueryAt(200, 0, 100)).Z, 1e-6);
    }

    [Fact]
    public void TunedGustFollowsCs25341()
    {
        Assert.Equal(17.07, TunedDiscreteGust.ReferenceVelocity(0), 1e-12);
        Assert.Equal(13.41, TunedDiscreteGust.ReferenceVelocity(4572), 1e-12);
        Assert.Equal(6.36, TunedDiscreteGust.ReferenceVelocity(18288), 1e-12);
        // H = 107 m at sea level, F_g = 1: U_ds = U_ref.
        Assert.Equal(17.07, TunedDiscreteGust.DesignVelocity(107, 0, 1, 1), 1e-9);
        Assert.Equal(17.07 * Math.Pow(30 / 107.0, 1 / 6.0) / Math.Sqrt(0.5), TunedDiscreteGust.DesignVelocity(30, 0, 1, 0.5), 1e-9);
    }
}
