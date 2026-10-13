using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Gusts;
using WingSim.Environment.Weather.Shear;
using WingSim.Environment.Weather.Turbulence;
using WingSim.Physics.RigidBody;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>Coupling of the weather snapshot (wind, turbulence, shear) into the 737 flight model.</summary>
public class WeatherCouplingTests(ITestOutputHelper output)
{
    private const double Dt = SimHarness.Dt;

    private static RigidBodyState Cruise(SimHarness sim, double altitude = 3000, double tas = 150)
    {
        sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = altitude }, 0, tas, 2 * MathUtil.DegToRad, 75);
        return sim.Aircraft.State;
    }

    private static Vec3d BodyRate(in RigidBodyState s, Vec3d rateNed)
    {
        var geo = s.Geodetic;
        var bodyToNed = Wgs84.NedToEcef(geo.Latitude, geo.Longitude).Conjugate() * s.BodyToEcef;
        return bodyToNed.InverseRotate(rateNed);
    }

    [Fact]
    public void TurbulenceIsOffByDefault()
    {
        using var sim = new SimHarness();
        Cruise(sim);
        sim.Run(1);
        Assert.Equal(Vec3d.Zero, sim.Aircraft.FlightModel.WindCoupling.TurbulenceNed);
        Assert.Equal(Vec3d.Zero, sim.Aircraft.FlightModel.WindCoupling.GustRateNed);
        Assert.Equal(0, sim["weather.windshear_f_factor"]);
        Assert.Equal(6, sim["weather.runway_rwycc"]);
    }

    /// <summary>Uniform constant wind ⇒ loads identical to flying with the same air velocity in still air.</summary>
    [Fact]
    public void UniformWindIsGalileanInvariant()
    {
        using var windy = new SimHarness();
        using var calm = new SimHarness();
        // Both aircraft are trimmed in identical calm air first (PlaceInAir trims), then the wind is applied.
        var s0 = Cruise(calm);
        Cruise(windy);
        windy.Aircraft.FlightModel.Weather.Wind.BoundaryLayer = BoundaryLayer.Default with { Height = 0 };
        windy.Aircraft.FlightModel.Weather.Wind.SetLayers([new WindLayer(0, 250 * MathUtil.DegToRad, 25)]);
        var windNed = windy.Aircraft.FlightModel.Weather.Wind.VelocityNed(3000, 3000);
        var geo = s0.Geodetic;
        var sWind = s0 with { VelocityEcef = s0.VelocityEcef + Wgs84.NedToEcef(geo.Latitude, geo.Longitude).Rotate(windNed) };

        calm.Aircraft.FlightModel.BeginStep(s0, 0, Dt);
        windy.Aircraft.FlightModel.BeginStep(sWind, 0, Dt);
        var a = calm.Aircraft.FlightModel.ComputeLoads(s0, 0, true);
        var b = windy.Aircraft.FlightModel.ComputeLoads(sWind, 0, true);
        Assert.Equal(a.Force.X, b.Force.X, Math.Abs(a.Force.Z) * 1e-9);
        Assert.Equal(a.Force.Z, b.Force.Z, Math.Abs(a.Force.Z) * 1e-9);
        Assert.Equal(a.Moment.Y, b.Moment.Y, Math.Abs(a.Moment.Y) * 1e-9 + 1e-3);
    }

    /// <summary>
    /// The rotational gust enters as ω_air = ω − ω_g: an aircraft rotating at ω0 + ω_g inside the turbulence
    /// must feel exactly what an aircraft rotating at ω0 feels in a deterministic gust with the same linear
    /// velocity and no rotation.
    /// </summary>
    [Fact]
    public void RotationalGustIsSubtractedFromTheAngularRate()
    {
        using var turbulent = new SimHarness();
        using var reference = new SimHarness();
        // Trim both in calm air (PlaceInAir trims), then switch the turbulence on.
        var s0 = Cruise(turbulent);
        Cruise(reference);
        turbulent.Aircraft.FlightModel.Weather.Turbulence = TurbulenceSettings.Severe with { Seed = 11 };
        var omega0 = new Vec3d(0.02, -0.01, 0.005);
        s0 = s0 with { AngularVelocityBody = s0.AngularVelocityBody + omega0 };

        var fm = turbulent.Aircraft.FlightModel;
        fm.BeginStep(s0, 0, Dt);
        var gustRate = BodyRate(s0, fm.WindCoupling.GustRateNed);
        Assert.True(gustRate.Length > 1e-4, $"rotational gust {gustRate}");

        reference.Aircraft.FlightModel.Weather.Features = [new CosineGustEvent(fm.WindCoupling.TurbulenceNed, -1, 0, 100, 0)];
        reference.Aircraft.FlightModel.BeginStep(s0, 0, Dt);
        var expected = reference.Aircraft.FlightModel.ComputeLoads(s0, 0, true);

        var sGust = s0 with { AngularVelocityBody = s0.AngularVelocityBody + gustRate };
        var actual = fm.ComputeLoads(sGust, 0, true);
        var uncompensated = fm.ComputeLoads(s0, 0, true);
        output.WriteLine($"ω_g body = {gustRate} rad/s; ΔL from ω_g = {(uncompensated.Moment - expected.Moment).X:F0} N·m");

        double tol = expected.Moment.Length * 1e-9 + 1e-3;
        Assert.Equal(expected.Moment.X, actual.Moment.X, tol);
        Assert.Equal(expected.Moment.Y, actual.Moment.Y, tol);
        Assert.Equal(expected.Moment.Z, actual.Moment.Z, tol);
        Assert.Equal(expected.Force.Z, actual.Force.Z, Math.Abs(expected.Force.Z) * 1e-9);
        Assert.True((uncompensated.Moment - expected.Moment).Length > 100 * tol);
    }

    [Fact]
    public void ModerateTurbulenceShakesButDoesNotUpsetThe737()
    {
        double Run(TurbulenceSettings settings, out double rollRateRms, out double altError)
        {
            using var sim = new SimHarness();
            sim.Aircraft.FlightModel.Weather.Turbulence = settings;
            Cruise(sim);
            sim["controls.stab_trim"] = 5;
            sim.Run(30, () => sim.HoldAltitudeAndSpeed(3000, 260));
            double nz = 0, nz2 = 0, p2 = 0, maxErr = 0;
            int n = 0;
            sim.Run(20, () =>
            {
                sim.HoldAltitudeAndSpeed(3000, 260);
                double g = sim["motion.load_factor"];
                nz += g;
                nz2 += g * g;
                p2 += sim["motion.p_dps"] * sim["motion.p_dps"];
                maxErr = Math.Max(maxErr, Math.Abs(sim["airdata.altitude_msl_m"] - 3000));
                n++;
            });
            rollRateRms = Math.Sqrt(p2 / n);
            altError = maxErr;
            return Math.Sqrt(nz2 / n - nz * nz / n / n);
        }

        double calm = Run(TurbulenceSettings.Off, out double pCalm, out double errCalm);
        double rough = Run(TurbulenceSettings.Moderate with { Seed = 3 }, out double pRough, out double errRough);
        output.WriteLine($"σ(nz): calm {calm:F4} g, moderate {rough:F4} g; p rms: calm {pCalm:F3}, moderate {pRough:F3} °/s; " +
                         $"max alt error calm {errCalm:F0} m, moderate {errRough:F0} m");
        Assert.InRange(rough, 0.03, 0.4);   // moderate: ±0.5–1 g peaks are "severe"
        Assert.True(rough > 3 * calm);
        Assert.True(pRough > 0.3 && pRough > 3 * pCalm);
        Assert.True(errRough < 150);
    }

    /// <summary>
    /// Microburst penetration with the SimHarness autopilot (doc 03 §9.3): headwind → downdraft → tailwind
    /// and an F-factor that trips the alert.
    /// </summary>
    [Fact]
    public void MicroburstPenetrationShowsTheClassicSequence()
    {
        using var sim = new SimHarness();
        const double altitude = 300, tas = 120;
        var start = SimHarness.Airport with { Height = altitude };
        var ned = Wgs84.NedToEcef(start.Latitude, start.Longitude);
        var center = Wgs84.EcefToGeodetic(Wgs84.GeodeticToEcef(start) + ned.Rotate(new Vec3d(4000, 0, 0)));
        var burst = OsegueraBowlesMicroburst.FromPeakOutflow(center, peakOutflow: 12, radius: 1000);
        sim.Aircraft.FlightModel.Weather.Features = [burst];
        sim.Aircraft.PlaceInAir(start, 0, tas, 2 * MathUtil.DegToRad, 70);
        sim["controls.stab_trim"] = 5.5;

        var coupling = sim.Aircraft.FlightModel.WindCoupling;
        double tHead = 0, tDown = 0, tTail = 0, head = 0, down = 0, tail = 0, fMax = 0, fAvgMax = 0, t = 0;
        sim.Run(70, () =>
        {
            sim.HoldAltitudeAndSpeed(altitude, 232);
            t += Dt;
            if (-coupling.WindShear.Tailwind > head) (head, tHead) = (-coupling.WindShear.Tailwind, t);
            if (coupling.WindShear.Tailwind > tail) (tail, tTail) = (coupling.WindShear.Tailwind, t);
            if (coupling.SmoothWindNed.Z > down) (down, tDown) = (coupling.SmoothWindNed.Z, t);
            fMax = Math.Max(fMax, sim["weather.windshear_f_factor"]);
            fAvgMax = Math.Max(fAvgMax, sim["weather.windshear_f_factor_avg"]);
        });
        output.WriteLine($"headwind {head:F1} m/s at {tHead:F1} s, downdraft {down:F1} m/s at {tDown:F1} s, " +
                         $"tailwind {tail:F1} m/s at {tTail:F1} s; F max {fMax:F3}, 1-km avg max {fAvgMax:F3}");
        Assert.True(tHead < tDown && tDown < tTail);
        Assert.True(head > 5 && tail > 5 && down > 5, "outflow and downdraft must be felt");
        Assert.InRange(fAvgMax, 0.1, 0.5);
    }

    [Fact]
    public void AirDataPublishesTatDensityAltitudeAndHumidity()
    {
        using var sim = new SimHarness();
        var fm = sim.Aircraft.FlightModel;
        fm.Weather.Atmosphere.IsaDeviation = 15;
        Cruise(sim);
        sim.Run(0.5);
        double sat = sim["airdata.oat_c"] + 273.15, mach = sim["airdata.mach"];
        Assert.Equal(sat * (1 + 0.2 * mach * mach) - 273.15, sim["airdata.tat_c"], 1e-6);
        double h = sim["airdata.altitude_msl_m"];
        double expectedDa = fm.Weather.Atmosphere.Sample(h).DensityAltitude * Units.MetersToFeet;
        Assert.Equal(expectedDa, sim["airdata.density_altitude_ft"], 1.0);   // sampled at the start of the step
        Assert.True(sim["airdata.density_altitude_ft"] > h * Units.MetersToFeet + 1000);   // hot day
        Assert.Equal(-273.15, sim["weather.dewpoint_c"]);
    }
}
