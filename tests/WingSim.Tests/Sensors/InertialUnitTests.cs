using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Sensors;
using WingSim.Physics.RigidBody;
using WingSim.World;
using Xunit.Abstractions;

namespace WingSim.Tests.Sensors;

/// <summary>
/// The inertial reference unit component (research 14 A4 §4.2): gyrocompass alignment that needs a stationary
/// aircraft and the package's time, slows down in gusts, restarts when moved and fails at high latitude; the ATT mode;
/// the stored magnetic variation table against the live magnetic model.
/// </summary>
public sealed class InertialUnitTests(ITestOutputHelper output)
{
    private static string Unit(double modeInitial, string errors = "") => $$"""
        { "type": "sensor.inertial_unit", "name": "ir1", "index": 1, "position": [-6, 0, 1.3], "modeVar": "controls.irs.1.mode",
          "modeInitial": {{modeInitial}}, "seed": 11, "alignTime": [[0, 600], [60, 600], [70.2, 1020], [78.25, 1020]] {{errors}} }
        """;

    private static RigidBodyState Parked(GeodeticPosition p, double rollDeg = 0, double offsetNorth = 0)
    {
        var at = offsetNorth == 0 ? p : Wgs84.EcefToGeodetic(new LocalTangentFrame(p).LocalToEcef(new Vec3d(0, offsetNorth, 0)));
        return RigidBodyState.FromGeodetic(at, rollDeg * MathUtil.DegToRad, 0.02, 1.0, Vec3d.Zero);
    }

    /// <summary>Selector OFF → NAV at t = 0 and the time the unit takes to reach NAV (∞ if never), with a disturbance.</summary>
    private static (double Time, SensorRig Rig) AlignmentTime(GeodeticPosition p, Func<double, RigidBodyState> parked, double maxSeconds)
    {
        var rig = new SensorRig(new FlatAirportWorld(p with { Height = 0 }, 0), null, Unit(0));
        rig.Run(_ => parked(0), 0.1);
        Assert.Equal(0, rig["iru.1.mode"]);
        rig["controls.irs.1.mode"] = 2;
        double t0 = rig.Time, done = double.PositiveInfinity;
        rig.Run(t => parked(t - t0), maxSeconds, t =>
        {
            if (double.IsPositiveInfinity(done) && rig["iru.1.mode"] == 2)
                done = t - t0;
        }, dt: 1.0 / 60);
        return (done, rig);
    }

    [Fact]
    public void AlignmentNeedsAStationaryAircraft()
    {
        var here = GeodeticPosition.FromDegrees(45, 10, 0);
        var (still, rig) = AlignmentTime(here, _ => Parked(here), 700);
        output.WriteLine($"stationary: NAV after {still:0.0} s (package 600 s); heading {rig["iru.1.heading_true_deg"]:0.000}° (true {57.2958:0.000}°)");
        Assert.InRange(still, 600 * 0.95, 600 * 1.05);

        // Gusts rocking the parked aircraft (±0.3° of bank at 0.4 Hz): the alignment takes longer.
        var (rocked, _) = AlignmentTime(here, t => Parked(here, 0.3 * Math.Sin(2 * Math.PI * 0.4 * t)), 2400);
        output.WriteLine($"rocking: NAV after {rocked:0.0} s");
        Assert.True(rocked > still * 1.2, "rocking must lengthen the alignment");

        // Pushed back 1 m at t = 300 s: the alignment restarts.
        var (moved, movedRig) = AlignmentTime(here, t => Parked(here, 0, t < 300 ? 0 : 1.0), 1000);
        output.WriteLine($"moved 1 m at 300 s: NAV after {moved:0.0} s, align fault {movedRig["iru.1.align_fault"]}");
        Assert.InRange(moved, 900 * 0.95, 900 * 1.05);

        // 80° N: no gyrocompassing (Ω·cos φ too small): FAULT, never NAV.
        var arctic = GeodeticPosition.FromDegrees(80, 10, 0);
        var (polar, polarRig) = AlignmentTime(arctic, _ => Parked(arctic), 1200);
        output.WriteLine($"80° N: mode {polarRig["iru.1.mode"]}, align fault {polarRig["iru.1.align_fault"]}");
        Assert.True(double.IsPositiveInfinity(polar));
        Assert.Equal((double)InertialMode.Fault, polarRig["iru.1.mode"]);
    }

    [Fact]
    public void AttModeHoldsAttitudeAndDriftsHeading()
    {
        // ATT mode for 30 min on the ground: the levelling keeps the attitude (±0.5°); the heading drifts freely at the
        // vertical gyro's bias.
        var here = GeodeticPosition.FromDegrees(45, 10, 0);
        var rig = new SensorRig(new FlatAirportWorld(here with { Height = 0 }, 0), null,
            Unit(3, """, "errors": { "gyroBiasDegPerHour": 0.5, "gyroRandomWalkDegPerRootHour": 0, "accelNoiseMicroGPerRootHz": 0 }"""));
        var unit = (InertialUnitComponent)rig.Model.Components.First(c => c is InertialUnitComponent);
        rig.Run(_ => Parked(here), 0.1);
        double h0 = rig["iru.1.heading_true_deg"];
        double worstAttitude = 0;
        rig.Run(_ => Parked(here), 1800, _ =>
        {
            worstAttitude = Math.Max(worstAttitude, Math.Max(Math.Abs(rig["iru.1.roll_deg"]), Math.Abs(rig["iru.1.pitch_deg"] - 0.02 * MathUtil.RadToDeg)));
        }, dt: 1.0 / 60);
        double drift = MathUtil.WrapPi((rig["iru.1.heading_true_deg"] - h0) * MathUtil.DegToRad) * MathUtil.RadToDeg;
        // The vertical gyro is body z (the aircraft is level within 1°): the heading drifts at b_z.
        double expected = unit.Errors.GyroBias.Z * 1800 * MathUtil.RadToDeg;
        output.WriteLine($"ATT 30 min: worst attitude error {worstAttitude:0.000}°, heading drift {drift:0.000}° (b_z·t = {expected:0.000}°)");
        Assert.Equal((double)InertialMode.Att, rig["iru.1.mode"]);
        Assert.True(worstAttitude < 0.5);
        Assert.Equal(expected, drift, Math.Abs(expected) * 0.1 + 0.005);
    }

    [Fact]
    public void StoredMagvarTableDiffersFromWmm()
    {
        // An IR's variation table of epoch 2025.0 read in 2030: it differs from the live model by the secular variation
        // of those five years, which is why the tables are revised (here at a point between grid nodes).
        var table = MagneticVariationTable.FromWmm2025(2025.0);
        var p = GeodeticPosition.FromDegrees(-23.43, -46.47, 0); // Guarulhos
        double stored = table.VariationDeg(p.LatitudeDegrees, p.LongitudeDegrees);
        double at2025 = WorldMagneticModel.Current.Field(p, 2025.0).DeclinationDeg;
        double at2030 = WorldMagneticModel.Current.Field(p, 2030.0).DeclinationDeg;
        output.WriteLine($"SBGR: stored (2025.0) {stored:0.000}°, WMM 2025.0 {at2025:0.000}°, WMM 2030.0 {at2030:0.000}°; " +
                         $"stored − live 2030 = {stored - at2030:0.000}° vs secular change {at2025 - at2030:0.000}°");
        Assert.Equal(at2025, stored, 0.1); // grid interpolation
        Assert.Equal(at2025 - at2030, stored - at2030, 0.1);
        Assert.True(Math.Abs(at2025 - at2030) > 0.2, "five years of secular variation at Guarulhos are well above the table's interpolation error");
    }
}
