using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Sensors;
using WingSim.Physics.RigidBody;
using WingSim.World;
using Xunit.Abstractions;

namespace WingSim.Tests.Sensors;

/// <summary>
/// The standby compass of research 14 A4 §4.3: a pendulous card, so the northerly turning error and the acceleration
/// error emerge from the magnetic dip (FAA-H-8083-25C ch. 8) and vanish at the magnetic equator; the magnetometer
/// reads the WMM field in body axes.
/// </summary>
public sealed class CompassTests(ITestOutputHelper output)
{
    private const double G = 9.80665;

    private static SensorRig Rig(GeodeticPosition p) =>
        new(new FlatAirportWorld(p with { Height = 0 }, 0), null,
            """{ "type": "sensor.standby_compass", "name": "standby_compass" }""",
            """{ "type": "sensor.magnetometer", "name": "mag1", "index": 1, "noiseNt": 0 }""");

    private static double Declination(GeodeticPosition p) => WorldMagneticModel.Current.Field(p, 2026.5).DeclinationDeg;

    /// <summary>A coordinated level turn: bank φ, turn rate g·tanφ/V about the vertical, specific force along body Z.</summary>
    private static RigidBodyState Turn(GeodeticPosition p, double headingRad, double bankRad, double rate)
    {
        var omegaBody = new Vec3d(0, Math.Sin(bankRad) * rate, Math.Cos(bankRad) * rate);
        return RigidBodyState.FromGeodetic(p, bankRad, 0, headingRad, new Vec3d(120, 0, 0), omegaBody);
    }

    private static double Wrap(double deg) => (deg + 540) % 360 - 180;

    [Fact]
    public void CompassTurningAndAccelerationErrors()
    {
        // Northern mid latitudes, dip ≈ 60°: a 15° coordinated right turn through magnetic north.
        var north = GeodeticPosition.FromDegrees(45, 10, 1000);
        double dip = WorldMagneticModel.Current.Field(north, 2026.5).InclinationDeg;
        double bank = 15 * MathUtil.DegToRad, v = 120, rate = G * Math.Tan(bank) / v;
        double decl = Declination(north);
        var rig = Rig(north);
        rig.SpecificForce = new Vec3d(0, 0, -G / Math.Cos(bank));
        double startTrue = (330 + decl) * MathUtil.DegToRad;
        double reading = double.NaN;
        double t0 = rig.Time;
        rig.Run(t => Turn(north, startTrue + rate * (t - t0), bank, rate), 30 / (rate * MathUtil.RadToDeg) + 1e-9, t =>
        {
            double magnetic = Wrap((startTrue + rate * (t - t0)) * MathUtil.RadToDeg - decl);
            if (double.IsNaN(reading) && magnetic >= 0)
                reading = Wrap(rig["compass.standby_deg"]);
        });
        // The pendulous card lies in the wings' plane: at magnetic north it reads −atan(tan I·sin φ) (it lags the turn).
        double expected = -Math.Atan(Math.Tan(dip * MathUtil.DegToRad) * Math.Sin(bank)) * MathUtil.RadToDeg;
        output.WriteLine($"dip {dip:0.0}°: passing magnetic north in a 15° right turn the compass reads {reading:0.0}° (pendulous card {expected:0.0}°)");
        Assert.Equal(expected, reading, 2.0);

        // Accelerating at 0.1 g on an easterly heading: the card shows a turn toward north (ANDS).
        var accel = Rig(north);
        accel.SpecificForce = new Vec3d(0.1 * G, 0, -G);
        double east = (90 + decl) * MathUtil.DegToRad;
        accel.Run(_ => Turn(north, east, 0, 0), 15);
        double accelReading = accel["compass.standby_deg"];
        output.WriteLine($"accelerating east at 0.1 g: compass {accelReading:0.0}° (heading 090°)");
        Assert.True(accelReading < 90 - 3, "acceleration on an east heading must show a turn to the north");

        // At the magnetic equator (no dip) the same turn shows no turning error.
        var equator = FindDipEquator();
        double varEq = Declination(equator);
        var eq = Rig(equator);
        eq.SpecificForce = new Vec3d(0, 0, -G / Math.Cos(bank));
        startTrue = (330 + varEq) * MathUtil.DegToRad;
        reading = double.NaN;
        t0 = eq.Time;
        eq.Run(t => Turn(equator, startTrue + rate * (t - t0), bank, rate), 30 / (rate * MathUtil.RadToDeg) + 1e-9, t =>
        {
            double magnetic = Wrap((startTrue + rate * (t - t0)) * MathUtil.RadToDeg - varEq);
            if (double.IsNaN(reading) && magnetic >= 0)
                reading = Wrap(eq["compass.standby_deg"]);
        });
        output.WriteLine($"magnetic equator ({equator.LatitudeDegrees:0.0}°, {equator.LongitudeDegrees:0.0}°): reading at north {reading:0.0}°");
        Assert.Equal(0, reading, 2.0);
    }

    private static GeodeticPosition FindDipEquator()
    {
        // Along the 30° E meridian, the latitude where the WMM inclination crosses zero.
        double lo = -30, hi = 30;
        for (int i = 0; i < 40; i++)
        {
            double mid = 0.5 * (lo + hi);
            double inc = WorldMagneticModel.Current.Field(GeodeticPosition.FromDegrees(mid, 30, 1000), 2026.5).InclinationDeg;
            if (inc > 0)
                hi = mid;
            else
                lo = mid;
        }
        return GeodeticPosition.FromDegrees(0.5 * (lo + hi), 30, 1000);
    }

    [Fact]
    public void MagnetometerReadsTheWmmFieldInBodyAxes()
    {
        var p = GeodeticPosition.FromDegrees(-23.4, -46.5, 1000);
        var rig = Rig(p);
        var state = RigidBodyState.FromGeodetic(p, 0.2, 0.1, 1.3, new Vec3d(100, 0, 0));
        rig.Run(_ => state, 0.1);
        var f = WorldMagneticModel.Current.Field(p, 2026.5);
        var expected = state.BodyToNed(p).InverseRotate(new Vec3d(f.North, f.East, f.Down));
        output.WriteLine($"body field ({rig["magnetometer.1.bx_nt"]:0}, {rig["magnetometer.1.by_nt"]:0}, {rig["magnetometer.1.bz_nt"]:0}) nT, expected {expected}");
        Assert.Equal(expected.X, rig["magnetometer.1.bx_nt"], 1.0);
        Assert.Equal(expected.Y, rig["magnetometer.1.by_nt"], 1.0);
        Assert.Equal(expected.Z, rig["magnetometer.1.bz_nt"], 1.0);
    }
}
