using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// The CS/FAR 25.125 landing of the A320-214 flown end to end (as the 737's <c>LandingDistanceTests</c>): steady 3°
/// approach in CONF FULL at VREF = 1.23 VS1g to 50 ft over the threshold, idle and a flare from 25 ft, the armed ground
/// spoilers extending at touchdown, the nose lowered at ≈ 2°/s, maximum manual braking from 1 s after touchdown over
/// 1 s (AC 25-32 §8.3), no reverse credit.
/// <para>Reference: Airbus AC §3-4-1 "Landing Field Length – ISA Conditions, CFM56" (Rev. 44): the landing field length is
/// the actual (demonstrated) distance / 0.6. Digitised from the AC's vector chart, sea level: 4 002 ft at 55 t, 4 394 ft
/// at 60 t, 4 821 ft at the 64.5 t MLW; 4 000 ft pressure altitude: 4 874 ft at 60 t → demonstrated 732, 803, 882 and
/// 891 m.</para>
/// </summary>
public sealed class A320LandingTests(ITestOutputHelper output)
{
    internal sealed record Landing(double Total, double Air, double Ground, double TouchdownKt, double SinkFps, double Decel,
        bool GearDamaged, double PeakNoseKn, double MaxPitch);

    /// <summary>Optional trace of the ground roll, once per second (pilot-model tuning).</summary>
    internal static Action<string>? Trace { get; set; }

    internal static double Vref(double massKg) => 1.23 * A320FlightTests.Vs1gAt60t["FULL"] * Math.Sqrt(massKg / 60000);

    /// <summary>Flies the landing; distances in metres from the 50 ft point.</summary>
    internal static Landing Fly(double massKg, double fieldElevationM = 0, int autobrake = 0, bool reverse = false)
    {
        using var sim = A320Harness.Create(fieldElevationM);
        A320Harness.Load(sim, massKg, 28, fuelKg: 4000);
        A320Harness.SetConf(sim, "FULL");
        double vref = Vref(massKg);
        const double gamma = -3 * MathUtil.DegToRad;
        double mainBelowCg = 4.409 - sim.Aircraft.FlightModel.Mass.Cg.Z;
        var origin = SimHarness.Airport with { Height = fieldElevationM };
        var frame = new LocalTangentFrame(origin);
        const double back = 300;
        var start = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(-back, 0, 0)));
        start = start with { Height = fieldElevationM + 15.24 + mainBelowCg + back * Math.Tan(-gamma) };
        var trim = sim.Aircraft.PlaceInAir(start, Math.PI / 2, TrimSpeed.Kcas(vref), gamma, gearDown: true);
        Assert.True(trim.Converged, trim.ToString());
        sim["controls.speedbrake.lever"] = -1; // ground spoilers armed
        sim["controls.autobrake"] = autobrake;
        sim["controls.parking_brake"] = 0;

        double x50 = double.NaN, xTouch = double.NaN, tTouch = double.NaN, touchKt = 0, sink = 0, t = 0, peakNose = 0, maxPitch = 0;
        double throttle = sim["controls.throttle.1"];
        bool flare = false, onGround = false, noseDown = false;
        double t100 = double.NaN, t40 = double.NaN, pitchFlare = 0, pitchTouch = 0, integral = sim["controls.pitch"];
        while (t < 150)
        {
            double east = frame.EcefToLocal(sim.Aircraft.State.PositionEcef).X;
            double wheels = sim["airdata.height_agl_m"] - mainBelowCg;
            if (double.IsNaN(x50) && wheels <= 15.24)
                x50 = east;
            double vs = sim["airdata.vs_fpm"] / 196.85;
            if (!onGround)
            {
                if (!flare && wheels <= 7.6)
                {
                    flare = true;
                    pitchFlare = sim["attitude.pitch_deg"];
                }
                double gs = sim["motion.groundspeed_kt"] * Units.KnotsToMps;
                double targetPitch = flare
                    ? Math.Clamp(sim["attitude.pitch_deg"] + 1.2 * (-(1.0 + 0.3 * wheels) - vs), pitchFlare - 1, pitchFlare + 3.5)
                    : Math.Clamp(sim["attitude.pitch_deg"] + (gs * Math.Tan(gamma) - vs) * 1.2, -5, 9);
                PitchLoop(sim, targetPitch, ref integral);
                A320Harness.SetLevers(sim, flare ? 0 : Math.Clamp(throttle + 0.03 * (vref - sim["airdata.ias_kt"]), 0, A320Harness.LeverClimb));
            }
            else
            {
                if (sim["gear.nose.wow"] > 0.5)
                    noseDown = true;
                if (noseDown)
                {
                    sim["controls.pitch"] = 0;
                    sim["controls.roll"] = 0;
                }
                else
                {
                    PitchLoop(sim, pitchTouch - 2.0 * (t - tTouch), ref integral);
                }
                sim["controls.yaw"] = Math.Clamp(-0.3 * MathUtil.WrapPi(sim["attitude.heading_deg"] * MathUtil.DegToRad - Math.PI / 2) * MathUtil.RadToDeg, -1, 1);
                A320Harness.SetLevers(sim, 0);
                double brakes = autobrake != 0 ? 0 : Math.Clamp(t - tTouch - 1.0, 0, 1);
                sim["controls.brakes.left"] = sim["controls.brakes.right"] = brakes;
                double gsKt = sim["motion.groundspeed_kt"];
                sim["controls.reverser.1"] = sim["controls.reverser.2"] = !reverse ? 0 : gsKt > 70 ? 1.0 : gsKt > 5 ? 0.06 : 0;
                if (double.IsNaN(t100) && gsKt <= 100) t100 = t;
                if (double.IsNaN(t40) && gsKt <= 40) t40 = t;
                if (gsKt < 1)
                    break;
            }
            sim.Run(0.02);
            t += 0.02;
            if (Trace is not null && onGround && Math.Abs(t * 2 - Math.Round(t * 2)) < 0.01)
                Trace(FormattableString.Invariant($"t {t - tTouch:0.0} gs {sim["motion.groundspeed_kt"]:0} kt spoilers {sim["surfaces.spoiler.L3.deg"]:0}° gs-out {sim["fctl.ground_spoilers"]} ") +
                      FormattableString.Invariant($"loads nose {sim["gear.nose.load_n"] / 1000:0} main {sim["gear.main.L.load_n"] / 1000:0} kN drag {sim["gear.main.L.drag_n"] / 1000:0} kN psi {sim["gear.main.L.brake_pressure_psi"]:0} ") +
                      FormattableString.Invariant($"antiskid {sim["gear.main.L.antiskid_active"]} wheel {sim["gear.main.L.wheel_speed_mps"]:0.0} m/s lift {sim["aero.wing.lift_n"] / 1000:0} kN pitch {sim["attitude.pitch_deg"]:0.0}"));
            peakNose = Math.Max(peakNose, sim["gear.nose.load_n"]);
            maxPitch = Math.Max(maxPitch, sim["attitude.pitch_deg"]);
            if (!onGround && (sim["gear.main.L.wow"] > 0.5 || sim["gear.main.R.wow"] > 0.5))
            {
                onGround = true;
                tTouch = t;
                xTouch = frame.EcefToLocal(sim.Aircraft.State.PositionEcef).X;
                touchKt = sim["airdata.ias_kt"];
                pitchTouch = sim["attitude.pitch_deg"];
                sink = -vs / Units.FeetToMeters;
            }
        }
        double stop = frame.EcefToLocal(sim.Aircraft.State.PositionEcef).X;
        double decel = double.IsNaN(t100) || double.IsNaN(t40) ? double.NaN : (100 - 40) * Units.KnotsToMps / (t40 - t100) / Units.StandardGravity;
        bool damaged = sim["damage.gear.nose"] + sim["damage.gear.main.L"] + sim["damage.gear.main.R"] > 0;
        return new Landing(stop - x50, xTouch - x50, stop - xTouch, touchKt, sink, decel, damaged, peakNose / 1000, maxPitch);
    }

    private static void PitchLoop(SimHarness sim, double targetPitchDeg, ref double integral)
    {
        double e = targetPitchDeg - sim["attitude.pitch_deg"];
        // Gains for the A320's elevator power (Cmδe −1.12 /rad, FECHA 1.8): the pilot's stick per degree of pitch error.
        integral = Math.Clamp(integral + 0.19 * e * 0.02, -1, 1);
        sim["controls.pitch"] = Math.Clamp(integral + 0.55 * e - 0.28 * sim["motion.q_dps"], -1, 1);
        sim.HoldWingsLevel();
    }

    private static string Describe(Landing l) =>
        $"air {l.Air:0} m, ground {l.Ground:0} m, touchdown {l.TouchdownKt:0} KCAS at {l.SinkFps:0.0} ft/s, decel 100→40 kt {l.Decel:0.00} g, " +
        $"max pitch {l.MaxPitch:0.0}°, peak nose gear {l.PeakNoseKn:0} kN{(l.GearDamaged ? ", GEAR COLLAPSED" : "")}";

    /// <summary>
    /// Demonstrated landing distance against the AC chart × 0.6, criterion ±10 %; the segments within AC 25-32's bounds.
    /// The ground runs scale with VREF² as the chart's; the air distance of the flare technique is ≈ 310 m at every weight,
    /// where the chart's shortens with VREF (≈ 240 m at 55 t), so the light-weight point is the long one.
    /// </summary>
    [Theory]
    [InlineData(55000, 0, 732)]
    [InlineData(60000, 0, 803)]
    [InlineData(64500, 0, 882)]
    [InlineData(60000, 4000, 891)]
    public void DemonstratedLandingDistanceMatchesTheAirbusChart(double massKg, double altitudeFt, double airbus)
    {
        Trace = massKg == 60000 && altitudeFt == 0 ? output.WriteLine : null;
        var l = Fly(massKg, altitudeFt * Units.FeetToMeters);
        Trace = null;
        output.WriteLine($"CONF FULL, {massKg / 1000:0.0} t, {altitudeFt:0} ft, VREF {Vref(massKg):0} KCAS: total {l.Total:0} m (AC {airbus} m, " +
                         $"{100 * (l.Total / airbus - 1):+0.0;-0.0} %), {Describe(l)}");
        Assert.False(l.GearDamaged, "gear collapsed");
        Assert.InRange(l.Air, 250, 400);
        Assert.InRange(l.SinkFps, 1.5, 8);
        Assert.True(l.MaxPitch < 10, "tail strike margin (11.7° with the struts compressed)");
        Assert.InRange(l.Total / airbus, 0.90, 1.10);
    }

    /// <summary>Autobrake MED (3 m/s², FCOM DSC-32-30) with full reverse at MLW: the deceleration the selector asks for, gear intact.</summary>
    [Fact]
    public void AutobrakeMediumHoldsItsDeceleration()
    {
        var l = Fly(64500, autobrake: 2, reverse: true);
        output.WriteLine($"autobrake MED + reverse, MLW: total {l.Total:0} m, {Describe(l)}");
        Assert.False(l.GearDamaged, "gear collapsed");
        Assert.InRange(l.Decel * Units.StandardGravity, 2.7, 3.4);
    }
}
