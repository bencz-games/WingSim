using WingSim.Core.AirData;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Sensors;
using WingSim.Physics.RigidBody;
using WingSim.World;
using Xunit.Abstractions;

namespace WingSim.Tests.Sensors;

/// <summary>
/// The pitot-static system of research 14 A4 §2.4 against the physics of a blocked probe and of the lines: a pitot
/// with its inlet blocked bleeds to static through its drain, with the drain blocked too it traps its pressure and the
/// airspeed indicator becomes an altimeter, a blocked static source freezes the altimeter, and the line lag follows
/// Poiseuille (growing with altitude).
/// </summary>
public sealed class PitotStaticTests(ITestOutputHelper output)
{
    private static readonly GeodeticPosition Origin = GeodeticPosition.FromDegrees(-23, -47, 0);

    private const string System = """
        { "type": "sensor.pitot_static", "name": "pitot_static", "liftCoefficientVar": "",
          "probes": [ { "id": "p1", "position": [-3.5, -1.5, 0.3], "line": { "lengthM": 5, "diameterMm": 3, "volumeCm3": 50 } } ],
          "staticSources": [ { "id": "s1", "ports": [ { "position": [-6, -1.9, 0.6] }, { "position": [-6, 1.9, 0.6] } ],
                               "line": { "lengthM": 5, "diameterMm": 3, "volumeCm3": 50 } } ] }
        """;

    private static SensorRig Rig() => new(new FlatAirportWorld(Origin, 0), null, System);

    /// <summary>The CAS an air data computer reads from the two transducers (no position error here).</summary>
    private static double Cas(SensorRig rig) =>
        StandardAirData.CalibratedAirspeed(rig["pitot.p1.pressure_pa"] - rig["static.s1.pressure_pa"]) * Units.MpsToKnots;

    /// <summary>A climb or descent at constant TAS along a straight path from a start height.</summary>
    private static RigidBodyState Climb(double startHeight, double speed, double gammaRad, double t)
    {
        var start = Origin with { Height = startHeight };
        var frame = new LocalTangentFrame(start);
        double d = speed * t;
        var p = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(d * Math.Cos(gammaRad), 0, d * Math.Sin(gammaRad))));
        return RigidBodyState.FromGeodetic(p, 0, gammaRad, Math.PI / 2, new Vec3d(speed, 0, 0));
    }

    [Fact]
    public void BlockedPitotWithDrainOpenReadsZero()
    {
        var rig = Rig();
        double tas = 250 / Units.MpsToKnots;
        rig.Run(t => SensorRig.Level(Origin with { Height = 3000 }, Math.PI / 2, tas, t), 2);
        double before = Cas(rig);
        double trueTas = rig["airdata.tas_mps"];
        rig["failures.pitot.p1.inlet_blocked"] = 1;
        double t0 = rig.Time, below30 = double.NaN;
        rig.Run(t => SensorRig.Level(Origin with { Height = 3000 }, Math.PI / 2, tas, t), 30, t =>
        {
            if (double.IsNaN(below30) && Cas(rig) < 30)
                below30 = t - t0;
        });
        output.WriteLine($"CAS before {before:0.0} kt; below 30 kt after {below30:0.00} s; after 30 s {Cas(rig):0.0} kt");
        Assert.True(below30 < 30, "the drained pitot must read below 30 kt within 30 s");
        Assert.Equal(trueTas, rig["airdata.tas_mps"], 1e-9); // the physics of the flight is untouched
    }

    [Fact]
    public void BlockedPitotAndDrainActsAsAltimeter()
    {
        // A 5 000 ft climb at constant TAS with the inlet and the drain blocked: the trapped total pressure stays, the
        // static pressure falls, the indicated CAS rises to CAS(p_trapped − p_s).
        var rig = Rig();
        double tas = 250 / Units.MpsToKnots, gamma = 5 * MathUtil.DegToRad;
        rig.Run(t => Climb(1000, tas, 0, t), 2);
        rig["failures.pitot.p1.inlet_blocked"] = 1;
        rig["failures.pitot.p1.drain_blocked"] = 1;
        double trapped = rig["pitot.p1.pressure_pa"];
        double casBefore = Cas(rig);
        double climbTime = 5000 * Units.FeetToMeters / (tas * Math.Sin(gamma));
        double t0 = rig.Time;
        rig.Run(t => Climb(1000, tas, gamma, t - t0), climbTime);
        rig.Run(t => Climb(1000 + 5000 * Units.FeetToMeters, tas, 0, t), 1); // settle the static line
        double expected = StandardAirData.CalibratedAirspeed(trapped - rig["static.s1.pressure_pa"]) * Units.MpsToKnots;
        double trueCas = rig["airdata.ias_kt"];
        output.WriteLine($"CAS before {casBefore:0.0} kt; after the climb indicated {Cas(rig):0.0} kt, analytic {expected:0.0} kt, true {trueCas:0.0} kt");
        Assert.Equal(expected, Cas(rig), expected * 0.02);
        Assert.True(Cas(rig) > casBefore + 10, "the indicated airspeed must rise in the climb");
    }

    [Fact]
    public void BlockedStaticFreezesAltimeterAndVsi()
    {
        var rig = Rig();
        var adc = new WingSim.Sdk.Avionics.AirDataComputer(7);
        double tas = 250 / Units.MpsToKnots, gamma = 4 * MathUtil.DegToRad;
        rig.Run(t => Climb(1000, tas, 0, t), 2, _ => adc.Update(rig["pitot.p1.pressure_pa"], rig["static.s1.pressure_pa"], 288, double.NaN, 1013.25, SensorRig.Dt));
        rig["failures.static.s1.port_blocked"] = 1;
        double frozenAlt = adc.BaroAltitudeFt;
        double trappedStatic = rig["static.s1.pressure_pa"];
        double t0 = rig.Time, worstAlt = 0, worstVs = 0;
        rig.Run(t => Climb(1000, tas, gamma, t - t0), 60, t =>
        {
            adc.Update(rig["pitot.p1.pressure_pa"], rig["static.s1.pressure_pa"], 288, double.NaN, 1013.25, SensorRig.Dt);
            if (t - t0 > 2)
            {
                worstAlt = Math.Max(worstAlt, Math.Abs(adc.BaroAltitudeFt - frozenAlt));
                worstVs = Math.Max(worstVs, Math.Abs(adc.VerticalSpeedFpm));
            }
        });
        double expectedCas = StandardAirData.CalibratedAirspeed(rig["pitot.p1.pressure_pa"] - trappedStatic) * Units.MpsToKnots;
        output.WriteLine($"altimeter moved {worstAlt:0.00} ft, VSI {worstVs:0.0} ft/min; CAS {adc.CasKt:0.0} kt (analytic {expectedCas:0.0}, true {rig["airdata.ias_kt"]:0.0})");
        Assert.True(worstAlt < 1, "the altimeter must stay frozen (±1 ft)");
        Assert.True(worstVs < 5, "the VSI must read zero (within the needle's width)");
        Assert.True(adc.CasKt < rig["airdata.ias_kt"] - 5, "the CAS reads low in a climb");
        Assert.Equal(expectedCas, adc.CasKt, expectedCas * 0.02);
    }

    [Fact]
    public void LineLagGrowsWithAltitude()
    {
        // A speed step at sea level and at FL390: the transducer follows with τ = 128·μ·L·V/(π·d⁴·p) (Poiseuille).
        foreach (double height in new[] { 0.0, 11_887 })
        {
            var rig = Rig();
            var start = Origin with { Height = height };
            double v0 = 150, v1 = 160;
            rig.Run(t => SensorRig.Level(start, Math.PI / 2, v0, t), 1);
            double p0 = rig["pitot.p1.pressure_pa"];
            double target = double.NaN, tau = double.NaN, t0 = rig.Time;
            var samples = new List<(double T, double P)>();
            rig.Run(t => SensorRig.Level(start, Math.PI / 2, v1, t), 1.0, t => samples.Add((t - t0, rig["pitot.p1.pressure_pa"])), dt: 1e-4);
            target = samples[^1].P;
            double level = p0 + (target - p0) * (1 - Math.Exp(-1));
            for (int i = 1; i < samples.Count; i++)
            {
                if (samples[i].P >= level)
                {
                    tau = samples[i - 1].T + (samples[i].T - samples[i - 1].T) * (level - samples[i - 1].P) / (samples[i].P - samples[i - 1].P);
                    break;
                }
            }
            var air = rig.Model.Weather.Atmosphere.Sample(height);
            double g = PneumaticLine.Conductance(3e-3, 5, air.DynamicViscosity);
            double expected = PneumaticLine.TimeConstant(50e-6, g, 0.5 * (p0 + target));
            output.WriteLine($"h {height:0} m: measured τ {tau * 1000:0.0} ms, Poiseuille {expected * 1000:0.0} ms");
            Assert.Equal(expected, tau, expected * 0.10);
        }
    }
}
