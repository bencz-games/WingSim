using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Physics.RigidBody;
using WingSim.World;
using Xunit.Abstractions;

namespace WingSim.Tests.Sensors;

/// <summary>
/// The AoA vane of research 14 A4 §3: it reads the local flow (upwash k_up·α + offset), the left and right vanes split
/// in a sideslip by the crossflow term, and it moves as a second-order system whose frequency grows with √q̄.
/// </summary>
public sealed class AoaVaneTests(ITestOutputHelper output)
{
    private static readonly GeodeticPosition Origin = GeodeticPosition.FromDegrees(-23, -47, 0);

    private static SensorRig Rig() => new(new FlatAirportWorld(Origin, 0), null,
        """{ "type": "sensor.aoa_vane", "name": "aoa1", "index": 1, "position": [-3, -1.5, 0.7], "side": -1, "upwash": 1.3, "offsetDeg": 0.5, "sideslipGain": 0.5, "quantumDeg": 0 }""",
        """{ "type": "sensor.aoa_vane", "name": "aoa2", "index": 2, "position": [-3, 1.5, 0.7], "side": 1, "upwash": 1.3, "offsetDeg": 0.5, "sideslipGain": 0.5, "quantumDeg": 0 }""");

    private static RigidBodyState Flow(double speed, double alphaRad, double betaRad) =>
        RigidBodyState.FromGeodetic(Origin with { Height = 2000 }, 0, 0, 0,
            new Vec3d(speed * Math.Cos(alphaRad) * Math.Cos(betaRad), speed * Math.Sin(betaRad), speed * Math.Sin(alphaRad) * Math.Cos(betaRad)));

    [Fact]
    public void AoaVaneSeesUpwashAndSideslip()
    {
        var rig = Rig();
        double alpha = 4 * MathUtil.DegToRad, v = 130;
        rig.Run(_ => Flow(v, alpha, 0), 2);
        double expected = 1.3 * 4 + 0.5;
        output.WriteLine($"α 4°: vanes {rig["aoa.1.angle_deg"]:0.000}° / {rig["aoa.2.angle_deg"]:0.000}°, expected {expected:0.000}°");
        Assert.Equal(expected, rig["aoa.1.angle_deg"], 0.1);
        Assert.Equal(expected, rig["aoa.2.angle_deg"], 0.1);

        double beta = 5 * MathUtil.DegToRad;
        rig.Run(_ => Flow(v, alpha, beta), 2);
        double split = rig["aoa.2.angle_deg"] - rig["aoa.1.angle_deg"];
        output.WriteLine($"β 5°: left {rig["aoa.1.angle_deg"]:0.000}°, right {rig["aoa.2.angle_deg"]:0.000}°, split {split:0.000}° (2·k_β·β = 5.000°)");
        Assert.Equal(2 * 0.5 * 5, split, 0.1);
    }

    [Fact]
    public void VaneDynamicsFollowTheDynamicPressure()
    {
        // A step of α at 250 kt EAS (sea level): damped oscillation at ω_d = ω_n·√(1 − ζ²), ω_n = 2π·10 Hz.
        var rig = Rig();
        double v = 250 / Units.MpsToKnots;
        rig.Run(_ => Flow(v, 2 * MathUtil.DegToRad, 0), 1);
        var trace = new List<(double T, double A)>();
        double t0 = rig.Time;
        rig.Run(_ => Flow(v, 6 * MathUtil.DegToRad, 0), 0.5, t => trace.Add((t - t0, rig["aoa.1.angle_deg"])), dt: 1e-4);
        double final = 1.3 * 6 + 0.5;
        // Peaks of the overshoot: the damped period between the first two maxima of (angle − final).
        var peaks = new List<double>();
        for (int i = 1; i < trace.Count - 1; i++)
        {
            if (trace[i].A - final > trace[i - 1].A - final && trace[i].A - final >= trace[i + 1].A - final && trace[i].A > final)
                peaks.Add(trace[i].T);
        }
        Assert.True(peaks.Count >= 2, "the vane must oscillate (ζ = 0.5)");
        double wd = 2 * Math.PI / (peaks[1] - peaks[0]);
        double wn = wd / Math.Sqrt(1 - 0.25);
        double air = rig.Model.Weather.Atmosphere.Sample(2000).Density;
        double eas = v * Math.Sqrt(air / 1.225) * Units.MpsToKnots;
        double expected = 2 * Math.PI * 10 * eas / 250;
        output.WriteLine($"measured ω_n {wn:0.0} rad/s, expected {expected:0.0} rad/s at {eas:0} kt EAS");
        Assert.Equal(expected, wn, expected * 0.10);
    }
}
