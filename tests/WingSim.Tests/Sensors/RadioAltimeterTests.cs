using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Physics.Contact;
using WingSim.Physics.RigidBody;
using Xunit.Abstractions;

namespace WingSim.Tests.Sensors;

/// <summary>
/// The radio altimeter of research 14 A4 §5: it reads the nearest return inside its beam (a ridge beside the track
/// shortens the reading), its error over flat ground is inside ARINC 707's ±1.5 ft or 2 %, and over calm water the
/// return comes only from the specular point under the aircraft: once a bank takes that point far enough out of the
/// beam, the lock is lost (no computed data) while land at the same bank still answers.
/// </summary>
public sealed class RadioAltimeterTests(ITestOutputHelper output)
{
    private static readonly GeodeticPosition Origin = GeodeticPosition.FromDegrees(-23, -47, 500);

    // The rig's CG is at x = −16; the antenna 6 m ahead and 2 m below it.
    private const string Altimeter = """{ "type": "sensor.radio_altimeter", "name": "ra1", "index": 1, "position": [-10, 0, 2], "noiseFt": 0 }""";

    private static SensorRig Rig(Func<double, double, double> elevation, Func<double, double, SurfaceType>? surface = null) =>
        new(new FunctionGround(Origin, elevation, surface), null, Altimeter);

    private static RigidBodyState At(double heightAboveOrigin, double bankDeg = 0) =>
        RigidBodyState.FromGeodetic(Origin with { Height = Origin.Height + heightAboveOrigin }, bankDeg * MathUtil.DegToRad, 0, 0,
            new Vec3d(70, 0, 0));

    /// <summary>The antenna's height above a flat ground at the origin's level, m.</summary>
    private static double AntennaHeight(in RigidBodyState s) =>
        Wgs84.EcefToGeodetic(s.PointPositionEcef(new Vec3d(6, 0, 2))).Height - Origin.Height;

    [Fact]
    public void ErrorOverFlatGroundIsWithinArinc707()
    {
        foreach (double h in new[] { 10.0, 100, 300, 700 })
        {
            var rig = Rig((_, _) => 0);
            var s = At(h);
            rig.Run(_ => s, 0.1);
            double truth = AntennaHeight(s) * Units.MetersToFeet;
            double error = rig["ra.1.height_ft"] - truth;
            output.WriteLine($"{truth,7:0.0} ft: RA {rig["ra.1.height_ft"],7:0.0} ft, error {error:0.00} ft");
            Assert.True(Math.Abs(error) <= Math.Max(1.5, 0.02 * truth));
            Assert.Equal(0, rig["ra.1.valid"]);
        }
    }

    [Fact]
    public void RadioAltimeterReadsTheNearestReturn()
    {
        // A ridge 100 m to the right of the track, 120 m high: inside the beam, nearer than the ground straight below.
        static double Ridge(double east, double north) => 120 * Math.Exp(-(east - 100) * (east - 100) / (2 * 25.0 * 25.0));
        var rig = Rig(Ridge);
        var s = At(300);
        rig.Run(_ => s, 0.1);
        // The geometric nearest point of the ridge within the beam, by brute force.
        var antenna = s.PointPositionEcef(new Vec3d(6, 0, 2));
        var frame = new LocalTangentFrame(Origin);
        var boresight = s.BodyToEcef.Rotate(Vec3d.UnitZ);
        double nearest = double.PositiveInfinity;
        for (double e = -400; e <= 400; e += 2)
        {
            for (double n = -400; n <= 400; n += 2)
            {
                var g = frame.LocalToEcef(new Vec3d(e, n, Ridge(e, n)));
                var d = g - antenna;
                if (Vec3d.Dot(d.Normalized(), boresight) > Math.Cos(50 * MathUtil.DegToRad))
                    nearest = Math.Min(nearest, d.Length);
            }
        }
        double reading = rig["ra.1.height_ft"] * Units.FeetToMeters;
        double vertical = AntennaHeight(s);
        output.WriteLine($"vertical {vertical:0.0} m, nearest return in the beam {nearest:0.0} m, RA {reading:0.0} m");
        Assert.True(reading < vertical - 50, "the ridge must shorten the reading");
        Assert.Equal(nearest, reading, nearest * 0.05);
    }

    [Fact]
    public void CalmWaterLosesTheReturnInSteepBanks()
    {
        static SurfaceType Water(double e, double n) => SurfaceType.Water;
        foreach (double heightFt in new[] { 500.0, 2000 })
        {
            double waterLost = double.NaN;
            for (double bank = 0; bank <= 80; bank += 5)
            {
                var water = Rig((_, _) => 0, Water);
                var land = Rig((_, _) => 0);
                var s = At(heightFt * Units.FeetToMeters, bank);
                water.Run(_ => s, 0.1);
                land.Run(_ => s, 0.1);
                output.WriteLine($"{heightFt} ft, bank {bank,2:0}°: water {(water["ra.1.valid"] == 0 ? $"{water["ra.1.height_ft"]:0} ft" : "NCD"),8}, " +
                                 $"land {(land["ra.1.valid"] == 0 ? $"{land["ra.1.height_ft"]:0} ft" : "NCD"),8} (vertical {AntennaHeight(s) * Units.MetersToFeet:0} ft)");
                if (bank <= 20)
                    Assert.Equal(0, water["ra.1.valid"]);
                if (double.IsNaN(waterLost) && water["ra.1.valid"] != 0)
                {
                    waterLost = bank;
                    // Low down, where calm water goes quiet, diffuse land in the beam still answers (and reads long: the
                    // slant range of the beam's near edge). Higher up the land's long reading leaves the 2 500 ft scale.
                    if (heightFt <= 500)
                    {
                        Assert.Equal(0, land["ra.1.valid"]);
                        Assert.True(land["ra.1.height_ft"] > AntennaHeight(s) * Units.MetersToFeet);
                    }
                }
            }
            output.WriteLine($"{heightFt} ft: calm water lost at {waterLost}° of bank");
            Assert.False(double.IsNaN(waterLost), "the specular return must leave the beam in a steep bank");
        }
    }
}
