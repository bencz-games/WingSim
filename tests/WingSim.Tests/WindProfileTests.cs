using WingSim.Core.Mathematics;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Turbulence;

namespace WingSim.Tests;

public class WindProfileTests
{
    private static double Deg(double d) => d * MathUtil.DegToRad;

    private static double Speed(Vec3d w) => Math.Sqrt(w.X * w.X + w.Y * w.Y);

    private static double FromDeg(Vec3d w) => MathUtil.Wrap2Pi(WindProfile.FromDirectionOf(w.X, w.Y)) * MathUtil.RadToDeg;

    [Fact]
    public void NeutralProfileIsTheLogLawUpToTheTopOfTheBoundaryLayer()
    {
        var profile = new WindProfile([new WindLayer(3000, Deg(270), 20)], new BoundaryLayer(RoughnessLength: 0.03, Height: 500));
        foreach (double z in new[] { 1.0, 2, 10, 50, 49.9, 50.1, 200, 499 })
        {
            double expected = 20 * Math.Log(z / 0.03) / Math.Log(500 / 0.03);
            Assert.Equal(expected, Speed(profile.VelocityNed(z, z)), 1e-9);
        }
        Assert.Equal(20, Speed(profile.VelocityNed(800, 800)), 1e-9);
    }

    [Fact]
    public void MetarSurfaceWindIsHonouredAtTenMetres()
    {
        var profile = new WindProfile([new WindLayer(1500, Deg(300), 25)], BoundaryLayer.Default,
            new SurfaceWind(Deg(250), 8, 15));
        var w10 = profile.VelocityNed(10 + 600, 10);   // field at 600 m MSL
        Assert.Equal(8, Speed(w10), 1e-9);
        Assert.Equal(250, FromDeg(w10), 1e-6);
        Assert.Equal(25, Speed(profile.VelocityNed(1500, 900)), 1e-9);
        // Continuous at the top of the boundary layer.
        Assert.Equal(Speed(profile.VelocityNed(600 + 500 - 1e-6, 500 - 1e-6)), Speed(profile.VelocityNed(600 + 500 + 1e-6, 500 + 1e-6)), 1e-6);
    }

    [Fact]
    public void StabilityChangesTheShearAsBusingerDyer()
    {
        const double z0 = 0.03;
        var surface = new SurfaceWind(0, 10);
        double Ratio(double obukhov) =>
            Speed(new WindProfile([], new BoundaryLayer(z0, 1000, obukhov), surface).VelocityNed(50, 50)) / 10;

        // Stable, L = 100 m: ψ = −5ζ ⇒ U(z)/U(10) = [ln(z/z0) + 5(z − z0)/L] / [ln(10/z0) + 5(10 − z0)/L].
        double stable = (Math.Log(50 / z0) + 5 * (50 - z0) / 100) / (Math.Log(10 / z0) + 5 * (10 - z0) / 100);
        Assert.Equal(stable, Ratio(100), 1e-9);

        // Unstable, L = −50 m: Paulson integrated function.
        static double Psi(double zeta)
        {
            double x = Math.Pow(1 - 16 * zeta, 0.25);
            return 2 * Math.Log((1 + x) / 2) + Math.Log((1 + x * x) / 2) - 2 * Math.Atan(x) + Math.PI / 2;
        }
        double Phi(double z) => Math.Log(z / z0) - Psi(z / -50.0) + Psi(z0 / -50.0);
        Assert.Equal(Phi(50) / Phi(10), Ratio(-50), 1e-9);

        double neutral = Math.Log(50 / z0) / Math.Log(10 / z0);
        Assert.True(Ratio(100) > neutral && neutral > Ratio(-50));
        Assert.Equal(neutral, Ratio(double.PositiveInfinity), 1e-12);
    }

    [Fact]
    public void LayersInterpolateByComponentsThroughCalm()
    {
        // Opposite winds: polar interpolation would invent 10 m/s from the south at mid level.
        var profile = new WindProfile([new WindLayer(1000, Deg(90), 10), new WindLayer(2000, Deg(270), 10)], BoundaryLayer.Default with { Height = 0 });
        Assert.Equal(0, Speed(profile.VelocityNed(1500, 1500)), 1e-9);
        var quarter = profile.VelocityNed(1250, 1250);
        Assert.Equal(5, Speed(quarter), 1e-9);
        Assert.Equal(90, FromDeg(quarter), 1e-9);
    }

    [Fact]
    public void EkmanVeerIsMonotonicInTheBoundaryLayer()
    {
        var profile = new WindProfile([new WindLayer(2000, Deg(270), 15)], new BoundaryLayer(0.1, 800, SurfaceBacking: Deg(30)));
        double previous = FromDeg(profile.VelocityNed(5, 5));
        Assert.Equal(240, FromDeg(profile.VelocityNed(10, 10)), 1e-6);
        double previousSpeed = 0;
        for (double z = 10; z <= 800; z += 10)
        {
            var w = profile.VelocityNed(z, z);
            double from = FromDeg(w);
            Assert.True(from >= previous - 1e-9, $"z={z}: {from} < {previous}");
            Assert.True(Speed(w) >= previousSpeed - 1e-9);
            previous = from;
            previousSpeed = Speed(w);
        }
        Assert.Equal(270, previous, 1e-6);
        // Typical surface/top speed ratio over land ≈ 0.5–0.6.
        Assert.InRange(Speed(profile.VelocityNed(10, 10)) / 15, 0.45, 0.65);
    }

    [Fact]
    public void ShearIsPresentAboveTenMetres()
    {
        // The former model was constant between 10 m and the first layer: short-final shear was missing.
        var model = new WindModel();
        model.SetLayers([new WindLayer(0, Deg(180), 12), new WindLayer(3000, Deg(200), 30)]);
        Assert.True(Speed(model.VelocityNed(100, 100)) > Speed(model.VelocityNed(15, 15)) + 1);
    }

    [Fact]
    public void FacadeDefaultsToCalmAndBumpsVersions()
    {
        var model = new WindModel();
        Assert.Equal(Vec3d.Zero, model.VelocityNed(1000, 1000));
        long v = model.Version;
        model.Surface = new SurfaceWind(Deg(90), 5);
        Assert.True(model.Version > v);
        var w = model.VelocityNed(10, 10);
        Assert.Equal(-5, w.Y, 1e-9);   // from the east ⇒ air moves west
    }

    [Fact]
    public void ReportedGustSetsLowAltitudeTurbulence()
    {
        // METAR 25010G20KT-like: U = 10, G = 20 m/s ⇒ σ_u ≈ (G − U)/2.5 = 4 m/s at 10 m.
        var surface = new SurfaceWind(Deg(250), 10, 20);
        Assert.Equal(4, surface.GustSigmaU, 1e-12);
        var p = TurbulenceIntensity.Compute(TurbulenceSettings.Off, 10, 10, 9, surface.GustSigmaU, surface.ReferenceHeight);
        Assert.Equal(4, p.SigmaU, 1e-9);
        Assert.True(p.SigmaW < p.SigmaU);
        // Without the gust and with turbulence off there is nothing.
        Assert.True(TurbulenceIntensity.Compute(TurbulenceSettings.Off, 10, 10, 9).IsZero);
    }
}
