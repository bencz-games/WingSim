using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using Xunit.Abstractions;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// Owner report: "the aircraft goes to the right on every runway". Cause: the default weather presets carry a
/// 5–7 kt westerly surface wind (and a reported calm was turned into a 2–6 kt wind derived from the winds aloft),
/// and with the pedals neutral a tricycle airliner weathervanes into any crosswind component. These tests pin
/// the three facts: a truly calm take-off roll tracks the centre line on any heading and latitude, a reported
/// calm is calm at the wheels, and a crosswind turns the nose into the wind (not always to the right) and is
/// held on the centre line with rudder, as a pilot flies it.
/// </summary>
public sealed class TakeoffRollTrackingTests(ITestOutputHelper output)
{
    /// <summary>Lateral deviation (m, right positive) and heading change (°) of a hands-off roll to 140 KIAS.</summary>
    private static (double MaxLateral, double MaxHeading, double FinalLateral) Roll(double latitudeDeg, double headingDeg, WindModel wind,
        Func<SimHarness, double, double, double>? rudder = null, string control = "controls.yaw")
    {
        var origin = GeodeticPosition.FromDegrees(latitudeDeg, -47, 0);
        double heading = headingDeg * MathUtil.DegToRad;
        using var sim = new SimHarness(origin, heading, 0, new AtmosphereModel(), wind);
        sim.Aircraft.PlaceOnGround(origin, heading);
        sim["controls.flaps.lever"] = 3;
        sim["surfaces.flap.L.deg"] = sim["surfaces.flap.R.deg"] = 5;
        sim["surfaces.slat.L.pct"] = sim["surfaces.slat.R.pct"] = 50;
        sim["controls.stab_trim"] = 5.5;
        sim["controls.parking_brake"] = 0;
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 1.0;
        var frame = new LocalTangentFrame(origin);
        double maxLateral = 0, maxHeading = 0, lateral = 0;
        for (int i = 0; i < 600 && sim["airdata.ias_kt"] < 140; i++)
        {
            sim.Run(0.1, () =>
            {
                if (rudder is not null)
                {
                    var q = frame.EcefToLocal(sim.Aircraft.State.PositionEcef);
                    double across = q.X * Math.Cos(heading) - q.Y * Math.Sin(heading);
                    double dPsi = MathUtil.WrapPi(sim["attitude.heading_deg"] * MathUtil.DegToRad - heading) * MathUtil.RadToDeg;
                    sim[control] = rudder(sim, across, dPsi);
                }
            });
            var p = frame.EcefToLocal(sim.Aircraft.State.PositionEcef);
            lateral = p.X * Math.Cos(heading) - p.Y * Math.Sin(heading);
            double dHeading = MathUtil.WrapPi(sim["attitude.heading_deg"] * MathUtil.DegToRad - heading) * MathUtil.RadToDeg;
            maxLateral = Math.Max(maxLateral, Math.Abs(lateral));
            maxHeading = Math.Max(maxHeading, Math.Abs(dHeading));
        }
        return (maxLateral, maxHeading, lateral);
    }

    /// <summary>
    /// Calm air, neutral controls: the roll to 140 KIAS stays within 1 m of the centre line and 0.5° of the runway
    /// heading at any heading and latitude. What remains is the Coriolis force of the rotating Earth (2mΩV·sinφ,
    /// ≈ 0.5 kN at 60 m/s): it deflects the roll to the right in the northern hemisphere and to the left in the
    /// southern, by ≈ 0.7 m at 60° (JSBSim's 737 shows the same, 1.8 m over 2.1 km at 47° N).
    /// </summary>
    [Theory]
    [InlineData(-23, 0)]
    [InlineData(-23, 90)]
    [InlineData(-23, 200)]
    [InlineData(-23, 290)]
    [InlineData(0, 45)]
    [InlineData(47, 135)]
    [InlineData(60, 0)]
    [InlineData(-60, 270)]
    public void CalmRollTracksTheCentreLine(double latitudeDeg, double headingDeg)
    {
        var (lateral, heading, final) = Roll(latitudeDeg, headingDeg, new WindModel());
        output.WriteLine($"lat {latitudeDeg}°, heading {headingDeg}°: max lateral {lateral:0.000} m (final {final:+0.000;-0.000}), max heading change {heading:0.000}°");
        Assert.True(lateral < 1.0, $"lateral deviation {lateral:0.00} m");
        Assert.True(heading < 0.5, $"heading change {heading:0.00}°");
        // The residual is the Coriolis deflection: to the right in the north, to the left in the south.
        if (Math.Abs(latitudeDeg) > 30)
            Assert.Equal(Math.Sign(latitudeDeg), Math.Sign(final));
    }

    /// <summary>A reported calm (METAR 00000KT) is zero wind at the wheels, whatever the winds aloft.</summary>
    [Fact]
    public void ReportedCalmIsCalmAtTheSurface()
    {
        var scenario = WeatherScenario.Standard with
        {
            SurfaceWind = SurfaceWindSpec.Calm,
            WindsAloft = [new WindLayerSpec(3000, 280, 12), new WindLayerSpec(10000, 290, 25)],
        };
        var profile = scenario.BuildWind();
        const double field = 3;
        foreach (double agl in new[] { 1.0, 3.5, 10.0 })
        {
            var w = profile.VelocityNed(field + agl, agl);
            Assert.Equal(0, Math.Sqrt(w.X * w.X + w.Y * w.Y), 6);
        }
        // Above the boundary layer the winds aloft are untouched.
        var aloft = profile.VelocityNed(3000 * Units.FeetToMeters, 3000 * Units.FeetToMeters - field);
        Assert.Equal(12 * Units.KnotsToMps, Math.Sqrt(aloft.X * aloft.X + aloft.Y * aloft.Y), 3);
    }

    /// <summary>
    /// A 10 kt direct crosswind with the pedals neutral turns the nose INTO the wind (weathervaning: the fin is
    /// behind the main gear), on either side; a pilot holding the centre line with the rudder pedals (rudder and
    /// the nose wheel through the pedal linkage) keeps it within a few metres. FCTM: "the airplane tends to
    /// weathervane into the wind ... use rudder to maintain the centre line".
    /// </summary>
    [Theory]
    [InlineData(270)]   // from the left of a north-bound roll
    [InlineData(90)]    // from the right
    public void CrosswindWeathervanesIntoTheWindAndIsHeldWithRudder(double windFromDeg)
    {
        WindModel Wind()
        {
            var w = new WindModel();
            w.Surface = new SurfaceWind(windFromDeg * MathUtil.DegToRad, 10 * Units.KnotsToMps);
            return w;
        }
        var free = Roll(-23, 0, Wind());
        output.WriteLine($"wind {windFromDeg:000}/10, pedals neutral: max lateral {free.MaxLateral:0.0} m, final {free.FinalLateral:+0.0;-0.0} m, max heading change {free.MaxHeading:0.0}°");
        int windSide = windFromDeg > 180 ? -1 : 1; // −1: wind from the left
        Assert.Equal(windSide, Math.Sign(free.FinalLateral));

        double maxRudder = 0;
        var flown = Roll(-23, 0, Wind(), (sim, across, dPsi) =>
        {
            double cmd = Math.Clamp(-0.08 * across - 0.25 * dPsi - 0.15 * sim["motion.r_dps"], -1, 1);
            maxRudder = Math.Max(maxRudder, Math.Abs(cmd));
            return cmd;
        });
        output.WriteLine($"  held with the pedals: max lateral {flown.MaxLateral:0.00} m, max heading change {flown.MaxHeading:0.00}°, max pedal {maxRudder:0.00}");
        Assert.True(flown.MaxLateral < 3.0, $"lateral deviation {flown.MaxLateral:0.0} m with rudder");
        Assert.True(maxRudder < 0.8, "a 10 kt crosswind needs well under full rudder");
    }

    /// <summary>
    /// Keyboard pilots cannot hold 15 % of pedal with spring-loaded keys. The 737's rudder trim (Ctrl+Z / Ctrl+X, ±16
    /// units, 2 units/s while held) repositions rudder and pedals and stays where it is set: a keyboard-style pilot
    /// who only taps the trim (bang-bang at the knob rate, pedals untouched) keeps a 10 kt crosswind roll within 5 m.
    /// </summary>
    [Fact]
    public void CrosswindRollHeldWithTheRudderTrimAlone()
    {
        var wind = new WindModel { Surface = new SurfaceWind(270 * MathUtil.DegToRad, 10 * Units.KnotsToMps) };
        double trim = 0, maxTrim = 0;
        var flown = Roll(-23, 0, wind, (sim, across, dPsi) =>
        {
            double wanted = Math.Clamp((-0.08 * across - 0.25 * dPsi - 0.15 * sim["motion.r_dps"]) * 26, -16, 16);
            double step = 2.0 * SimHarness.Dt;
            if (Math.Abs(wanted - trim) > 0.3)
                trim += Math.Sign(wanted - trim) * step;   // key held at the knob rate
            maxTrim = Math.Max(maxTrim, Math.Abs(trim));
            return trim;
        }, "controls.rudder_trim");
        output.WriteLine($"wind 270/10, rudder trim only: max lateral {flown.MaxLateral:0.0} m, max heading change {flown.MaxHeading:0.0}°, max trim {maxTrim:0.0} u");
        Assert.True(flown.MaxLateral < 5.0, $"lateral deviation {flown.MaxLateral:0.0} m");
    }
}
