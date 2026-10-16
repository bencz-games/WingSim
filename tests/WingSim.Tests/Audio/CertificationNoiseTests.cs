using System.Globalization;
using WingSim.Audio.Analysis;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Tests.A320;
using Xunit.Abstractions;

namespace WingSim.Tests.Audio;

/// <summary>
/// Research 14 E2 §5.1: the A320-214's sound heard where ICAO Annex 16 Vol. I measures it, reduced to EPNL by the
/// procedure of Appendix 2 (<see cref="Epnl"/>) and compared with the certificated levels. The aircraft flies the
/// noise-certification procedures in the <see cref="SimHarness"/> (sea level, calm; propagation in the Annex 16
/// reference air, 25 °C and 70 % RH) with the package's whole sound set rendered offline at 1.2 m microphones over grass:
/// <list type="bullet">
/// <item>take-off at MTOW 78 t, CONF 1+F, TOGA, V2 + 10 kt: the lateral (full-power) level is the highest at the 450 m
/// sideline; the flyover point is 6 500 m from brake release on the centre line, with the thrust cut back at 300 m
/// height (Annex 16 Ch. 3 §3.6.2: two engines) to the thrust that keeps a 4 % climb gradient with one engine out;</item>
/// <item>approach at MLW 66 t, CONF FULL, gear down, VREF + 10 kt on a 3° path: the microphone 2 000 m from the
/// threshold, 120 m below the aircraft.</item>
/// </list>
/// Reference: EASA TCDSN EASA.A.064.3 Issue 28 (2020), A320-214 CFM56-5B4/3 with mod. 37147 (TIP), variant 017
/// (78 000 / 66 000 kg), ICAO Annex 16 Vol. I Ch. 4: lateral 93.6, flyover 86.4, approach 95.3 EPNdB. Acceptance
/// (§5.1): within 3 EPNdB at each point.
/// </summary>
public sealed class CertificationNoiseTests(ITestOutputHelper output)
{
    private const double LateralTcds = 93.6, FlyoverTcds = 86.4, ApproachTcds = 95.3;

    internal sealed record TakeoffResult(double Lateral, double LateralAt, double Flyover, double FlyoverHeight, string Report);

    /// <summary>The certification take-off with the sideline array and the flyover microphone.</summary>
    internal static TakeoffResult FlyA320Takeoff(bool cutback)
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 78000, 28);
        A320Harness.SetConf(sim, "1+F");
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["controls.parking_brake"] = 0;
        sim["controls.speedbrake.lever"] = -1;
        sim["controls.stab_trim"] = 0.5;
        using var rig = new AircraftSoundRig(sim);
        var air = AircraftSoundRig.CertificationAir();
        double[] sideline = [1000, 1500, 2000, 2500, 3000, 3500, 4000, 4500, 5000, 5500, 6000];
        var lateral = sideline.Select(x => rig.AddListener(AircraftSoundRig.Microphone(sim, x, -450), air)).ToArray();
        int flyover = rig.AddListener(AircraftSoundRig.Microphone(sim, 6500, 0), air);

        var speeds = A320Takeoff.Speeds(78000, 1);
        double vTarget = speeds.V2 + 10;
        var frame = new LocalTangentFrame(sim.Origin);
        double pitchIntegral = 0, pitchTarget = 0, lever = A320Harness.LeverToga, flyoverHeight = double.NaN;
        bool rotating = false, airborne = false, cutDone = false;
        double lastIas = 0;
        var track = new List<(double East, double Height)>();
        A320Harness.SetLevers(sim, lever);
        rig.Fly(160, t =>
        {
            var p = frame.EcefToLocal(sim.Aircraft.State.PositionEcef);
            track.Add((p.X, p.Z));
            if (p.X > 9500)
                return false;
            if (double.IsNaN(flyoverHeight) && p.X >= 6500)
                flyoverHeight = p.Z;
            double ias = sim["airdata.ias_kt"];
            double heading = MathUtil.WrapPi(sim["attitude.heading_deg"] * MathUtil.DegToRad - Math.PI / 2) * MathUtil.RadToDeg;
            sim["controls.yaw"] = Math.Clamp(-0.3 * heading - 0.02 * p.Y, -1, 1);
            if (!rotating && ias >= speeds.Vr)
                rotating = true;
            double agl = sim["airdata.height_agl_m"];
            if (rotating && !airborne)
            {
                pitchTarget = Math.Min(15, pitchTarget + 3.0 / 60);
                sim.Rotate(pitchTarget);
                if (sim["gear.main.L.wow"] < 0.5 && sim["gear.main.R.wow"] < 0.5 && agl > 3)
                {
                    airborne = true;
                    pitchIntegral = sim["attitude.pitch_deg"];
                }
            }
            else if (airborne)
            {
                double err = ias - vTarget;
                pitchIntegral = Math.Clamp(pitchIntegral + 0.25 * err / 60, 4, 22);
                double target = Math.Clamp(pitchIntegral + 0.8 * err, 4, 22);
                double e = target - sim["attitude.pitch_deg"];
                sim["controls.pitch"] = Math.Clamp(0.3 * e - 0.15 * sim["motion.q_dps"], -1, 1);
                sim.HoldWingsLevel();
                if (agl > 10.7 && sim["airdata.vs_fpm"] > 0)
                    sim["controls.gear.lever"] = 0;
                if (cutback && agl >= 300)
                {
                    // Thrust for a 4 % gradient with one engine out: T1 = 0.04 W + D, D = T − W sin γ − m dV/dt.
                    double m = sim["mass.total_kg"], w = m * Units.StandardGravity;
                    double tas = sim["airdata.tas_mps"];
                    double sinGamma = sim["airdata.vs_fpm"] / 196.85 / Math.Max(tas, 1);
                    double accel = (ias - lastIas) * Units.KnotsToMps * 60;
                    double thrust = sim["engines.1.thrust_n"] + sim["engines.2.thrust_n"];
                    double drag = thrust - w * sinGamma - m * accel;
                    double t1 = 0.04 * w + drag;
                    if (!cutDone)
                    {
                        lever = A320Harness.LeverClimb;
                        cutDone = true;
                    }
                    lever = Math.Clamp(lever + 2e-7 * (t1 - sim["engines.1.thrust_n"]), 0.2, A320Harness.LeverToga);
                    A320Harness.SetLevers(sim, lever);
                }
            }
            lastIas = ias;
            return true;
        });
        var results = lateral.Select(i => rig.Epnl(i)).ToArray();
        int best = 0;
        for (int i = 1; i < results.Length; i++)
        {
            if (results[i].EpnlDb > results[best].EpnlDb)
                best = i;
        }
        var fly = rig.Epnl(flyover);
        var report = new System.Text.StringBuilder();
        (double East, double Height) At(int peak) => track[Math.Clamp((int)Math.Round((peak * 0.5 + 0.5) * 60), 0, track.Count - 1)];
        for (int i = 0; i < results.Length; i++)
            report.AppendLine(CultureInfo.InvariantCulture, $"  sideline {sideline[i],5:0} m: EPNL {results[i].EpnlDb:0.0} (PNLTM {results[i].PnltmDb:0.0}, D {results[i].DurationDb:0.0}, C {results[i].ToneDb:0.0}, {results[i].DurationSeconds:0.0} s), aircraft at PNLTM {At(results[i].PeakIndex).East:0} m, {At(results[i].PeakIndex).Height:0} m high");
        report.AppendLine(CultureInfo.InvariantCulture, $"  flyover 6500 m at {flyoverHeight:0} m: EPNL {fly.EpnlDb:0.0} (PNLTM {fly.PnltmDb:0.0}, D {fly.DurationDb:0.0}, C {fly.ToneDb:0.0})");
        report.Append(Spectrum(rig, lateral[best], results[best].PeakIndex));
        report.Append(Spectrum(rig, flyover, fly.PeakIndex));
        return new TakeoffResult(results[best].EpnlDb, sideline[best], fly.EpnlDb, flyoverHeight, report.ToString());
    }

    /// <summary>The certification approach over the microphone 2 000 m from the threshold.</summary>
    internal static (double Epnl, double Height, string Report) FlyA320Approach()
    {
        using var sim = A320Harness.Create();
        const double mass = 66000;
        A320Harness.Load(sim, mass, 28, fuelKg: 4000);
        A320Harness.SetConf(sim, "FULL");
        double vapp = A320LandingTests.Vref(mass) + 10;
        const double gamma = -3 * MathUtil.DegToRad;
        double mainBelowCg = 4.409 - sim.Aircraft.FlightModel.Mass.Cg.Z;
        var frame = new LocalTangentFrame(sim.Origin);
        const double back = 5500;
        var start = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(-back, 0, 0)));
        start = start with { Height = sim.Origin.Height + 15 + mainBelowCg + back * Math.Tan(-gamma) };
        var trim = sim.Aircraft.PlaceInAir(start, Math.PI / 2, WingSim.FlightDynamics.Initialization.TrimSpeed.Kcas(vapp), gamma, gearDown: true);
        Assert.True(trim.Converged, trim.ToString());
        using var rig = new AircraftSoundRig(sim);
        int mic = rig.AddListener(AircraftSoundRig.Microphone(sim, -2000, 0), AircraftSoundRig.CertificationAir());
        double throttle = sim["controls.throttle.1"], integral = sim["controls.pitch"], heightOverMic = double.NaN;
        rig.Fly(80, t =>
        {
            var p = frame.EcefToLocal(sim.Aircraft.State.PositionEcef);
            if (p.X > -400)
                return false;
            if (double.IsNaN(heightOverMic) && p.X >= -2000)
                heightOverMic = p.Z;
            double gs = sim["motion.groundspeed_kt"] * Units.KnotsToMps;
            double vs = sim["airdata.vs_fpm"] / 196.85;
            double wheels = p.Z - mainBelowCg;
            double pathError = (15 + (-p.X) * Math.Tan(-gamma)) - wheels;
            double targetPitch = Math.Clamp(sim["attitude.pitch_deg"] + (gs * Math.Tan(gamma) - vs) * 1.2 + 0.02 * pathError, -5, 9);
            double e = targetPitch - sim["attitude.pitch_deg"];
            integral = Math.Clamp(integral + 0.1 * e / 60, -1, 1);
            sim["controls.pitch"] = Math.Clamp(integral + 0.3 * e - 0.15 * sim["motion.q_dps"], -1, 1);
            sim.HoldWingsLevel();
            throttle = Math.Clamp(throttle + 0.03 / 60 * (vapp - sim["airdata.ias_kt"]) * 4, 0, A320Harness.LeverClimb);
            A320Harness.SetLevers(sim, throttle);
            return true;
        });
        var r = rig.Epnl(mic);
        string report = FormattableString.Invariant(
            $"  approach: EPNL {r.EpnlDb:0.0} (PNLTM {r.PnltmDb:0.0}, D {r.DurationDb:0.0}, C {r.ToneDb:0.0}, {r.DurationSeconds:0.0} s), height over the microphone {heightOverMic:0} m, N1 {sim["engines.1.n1_pct"]:0.0} %\n")
            + Spectrum(rig, mic, r.PeakIndex);
        return (r.EpnlDb, heightOverMic, report);
    }

    private static string Spectrum(AircraftSoundRig rig, int listener, int peakIndex)
    {
        double t = peakIndex * 0.5;
        var bands = rig.BandLevels(listener, t, t + 1.0);
        var sb = new System.Text.StringBuilder("  spectrum at PNLTM (dB):");
        for (int b = 0; b < WingSim.Audio.Dsp.ThirdOctave.Nominal.Count; b++)
        {
            double f = WingSim.Audio.Dsp.ThirdOctave.Nominal[b];
            if (f >= 50 && f <= 10000)
                sb.Append(CultureInfo.InvariantCulture, $" {f:0}:{bands[b]:0}");
        }
        return sb.Append('\n').ToString();
    }

    [Fact]
    public void A320LateralAndFlyover()
    {
        var full = FlyA320Takeoff(cutback: false);
        output.WriteLine($"full power: lateral {full.Lateral:0.0} EPNdB at {full.LateralAt:0} m (TCDS {LateralTcds}), flyover without cutback {full.Flyover:0.0}");
        output.WriteLine(full.Report);
        var cut = FlyA320Takeoff(cutback: true);
        output.WriteLine($"cutback: flyover {cut.Flyover:0.0} EPNdB at {cut.FlyoverHeight:0} m (TCDS {FlyoverTcds})");
        output.WriteLine(cut.Report);
        Assert.InRange(full.Lateral, LateralTcds - 3, LateralTcds + 3);
        Assert.InRange(cut.Flyover, FlyoverTcds - 3, FlyoverTcds + 3);
    }

    [Fact]
    public void A320Approach()
    {
        var (epnl, height, report) = FlyA320Approach();
        output.WriteLine($"approach {epnl:0.0} EPNdB at {height:0} m (TCDS {ApproachTcds})");
        output.WriteLine(report);
        Assert.InRange(height, 110, 130);
        Assert.InRange(epnl, ApproachTcds - 3, ApproachTcds + 3);
    }
}
