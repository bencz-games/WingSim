using System.Globalization;
using WingSim.Audio.Analysis;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using WingSim.Tests.A320;
using WingSim.Tests.Performance;
using Xunit.Abstractions;

namespace WingSim.Tests.Audio;

/// <summary>
/// Research 14 E2 §5.1: each package's sound heard where ICAO Annex 16 Vol. I measures it, reduced to EPNL by the
/// procedure of Appendix 2 (<see cref="Epnl"/>) and compared with the certificated levels. The aircraft flies the
/// noise-certification procedures in the <see cref="SimHarness"/> (sea level, calm; propagation in the Annex 16 reference
/// air, 25 °C and 70 % RH) with the package's whole sound set rendered offline at 1.2 m microphones over grass:
/// <list type="bullet">
/// <item>take-off at MTOW, take-off flaps, full take-off thrust, V2 + 10 kt: the lateral (full-power) level is the
/// highest along the 450 m sideline; the flyover point is 6 500 m from brake release on the centre line, with the thrust
/// cut back at 300 m height (Annex 16 Ch. 3 §3.6.2 c, d: two engines) to the greater of the thrust that keeps a 4 % climb
/// gradient with both engines and the thrust that holds level flight with one engine inoperative;</item>
/// <item>approach at MLW, landing flaps, gear down, VREF + 10 kt on a 3° path: the microphone 2 000 m from the
/// threshold, 120 m below the aircraft.</item>
/// </list>
/// References (ICAO Annex 16 Vol. I Ch. 4): EASA TCDSN EASA.A.064.3 Issue 28 (2020), A320-214 CFM56-5B4/3 with mod.
/// 37147 (TIP), variant 017 (78 000 / 66 000 kg): lateral 93.6, flyover 86.4, approach 95.3 EPNdB; EASA TCDSN
/// EASA.IM.A.120.6 Issue 14 (2026), 737-8 LEAP-1B25 Block 2, record A122366 (82 644 / 69 308 kg): lateral 87.4,
/// flyover 84.5, approach 94.2 EPNdB. Acceptance (§5.1): within 3 EPNdB at each point.
/// </summary>
public sealed class CertificationNoiseTests(ITestOutputHelper output)
{
    /// <summary>What the procedures need to know about one aircraft.</summary>
    internal sealed record Aircraft(
        string Name,
        Func<SimHarness> Create,
        double TakeoffMass,
        Action<SimHarness> ConfigureTakeoff,
        Func<(double Vr, double V2)> TakeoffSpeeds,
        double FullThrustLever,
        double ApproachMass,
        Action<SimHarness> ConfigureApproach,
        double ApproachSpeedKt,
        double MainGearZ,
        (double Lateral, double Flyover, double Approach) Certificated);

    internal static readonly Aircraft A320 = new(
        "A320-214",
        () => A320Harness.Create(),
        78000,
        sim =>
        {
            A320Harness.Load(sim, 78000, 28);
            A320Harness.SetConf(sim, "1+F");
            sim["controls.speedbrake.lever"] = -1;
            sim["controls.stab_trim"] = 0.5;
        },
        () => A320Takeoff.Speeds(78000, 1) is var s ? (s.Vr, s.V2) : default,
        A320Harness.LeverToga,
        66000,
        sim =>
        {
            A320Harness.Load(sim, 66000, 28, fuelKg: 4000);
            A320Harness.SetConf(sim, "FULL");
        },
        A320LandingTests.Vref(66000) + 10,
        4.409,
        (93.6, 86.4, 95.3));

    internal static readonly Aircraft B737 = new(
        "737 MAX 8",
        () => SimHarness.ForPackage(SimHarness.DefaultPackage),
        82644,
        sim =>
        {
            var conditions = new TakeoffConditions(0, 15, 82644, FlapsDeg: 5);
            TakeoffProfile.B737.Load(sim, conditions);
            sim.Aircraft.FlightModel.Mass.SyncFromBus();
            sim.Aircraft.FlightModel.Mass.SetGrossMass(82644);
            TakeoffProfile.B737.Configure(sim, conditions);
        },
        () => TakeoffSpeeds.For(82644, 5) is var s ? (s.Vr, s.V2) : default,
        1.0,
        69308,
        sim =>
        {
            sim["payload.cabin.kg"] = Math.Max(0, 69308 - 45000 - 2500 - 5000);
            sim.Aircraft.FlightModel.Mass.SyncFromBus();
            sim.Aircraft.FlightModel.Mass.SetGrossMass(69308);
            sim["controls.flaps.lever"] = 7; // flaps 30
        },
        136 * Math.Sqrt(69308 / 60000.0) + 10,
        3.98,
        (87.4, 84.5, 94.2));

    internal sealed record TakeoffResult(double Lateral, double LateralAt, double Flyover, double FlyoverHeight, string Report);

    /// <summary>The certification take-off with the sideline array and the flyover microphone.</summary>
    internal static TakeoffResult FlyTakeoff(Aircraft aircraft, bool cutback)
    {
        using var sim = aircraft.Create();
        aircraft.ConfigureTakeoff(sim);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["controls.parking_brake"] = 0;
        using var rig = new AircraftSoundRig(sim);
        var air = AircraftSoundRig.CertificationAir();
        double[] sideline = [1000, 1500, 2000, 2500, 3000, 3500, 4000, 4500, 5000, 5500, 6000];
        var lateral = sideline.Select(x => rig.AddListener(AircraftSoundRig.Microphone(sim, x, -450), air)).ToArray();
        int flyover = rig.AddListener(AircraftSoundRig.Microphone(sim, 6500, 0), air);

        var (vr, v2) = aircraft.TakeoffSpeeds();
        double vTarget = v2 + 10;
        var frame = new LocalTangentFrame(sim.Origin);
        double pitchIntegral = 0, pitchTarget = 0, lever = aircraft.FullThrustLever, flyoverHeight = double.NaN, lastSpeed = double.NaN, dragEstimate = double.NaN, lastThrust = double.NaN;
        double cutbackTarget = double.NaN, flyoverIas = double.NaN, flyoverPitch = double.NaN, flyoverN1 = double.NaN, flyoverThrust = double.NaN, flyoverGradient = double.NaN;
        bool rotating = false, airborne = false, cutting = false;
        var lastPosition = frame.EcefToLocal(sim.Aircraft.State.PositionEcef);
        var track = new List<(double East, double Height)>();
        void Levers(double l) => sim["controls.throttle.1"] = sim["controls.throttle.2"] = l;
        Levers(lever);
        rig.Fly(160, t =>
        {
            var p = frame.EcefToLocal(sim.Aircraft.State.PositionEcef);
            track.Add((p.X, p.Z));
            if (p.X > 9500)
                return false;
            if (double.IsNaN(flyoverHeight) && p.X >= 6500)
            {
                flyoverHeight = p.Z;
                flyoverN1 = sim["engines.1.n1_pct"];
                flyoverIas = sim["airdata.ias_kt"];
                flyoverPitch = sim["attitude.pitch_deg"];
                flyoverThrust = sim["engines.1.thrust_n"] + sim["engines.2.thrust_n"];
                flyoverGradient = sim["airdata.vs_fpm"] / 196.85 / Math.Max(sim["airdata.tas_mps"], 1);
            }
            double ias = sim["airdata.ias_kt"];
            double heading = MathUtil.WrapPi(sim["attitude.heading_deg"] * MathUtil.DegToRad - Math.PI / 2) * MathUtil.RadToDeg;
            sim["controls.yaw"] = Math.Clamp(-0.3 * heading - 0.02 * p.Y, -1, 1);
            if (!rotating && ias >= vr)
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
                // Drag from the flight path, D = T − W sin γ − m dV/dt (an identity at any thrust), low-passed over 3 s. Per-engine
                // thrust after the cutback: the greater of (0.04 W + D) / 2 (4 % with both engines) and D (level flight
                // on one engine). The flight path comes from the position (no wind: air and ground paths agree).
                double m = sim["mass.total_kg"], w = m * Units.StandardGravity;
                double speed = (p - lastPosition).Length * 60;
                double sinGamma = (p.Z - lastPosition.Z) * 60 / Math.Max(speed, 1);
                double accel = double.IsNaN(lastSpeed) ? 0 : (speed - lastSpeed) * 60;
                lastSpeed = speed;
                double drag = sim["engines.1.thrust_n"] + sim["engines.2.thrust_n"] - w * sinGamma - m * accel;
                dragEstimate = double.IsNaN(dragEstimate) ? drag : dragEstimate + (drag - dragEstimate) / 180;
                cutting |= cutback && agl >= 300;
                if (cutting)
                {
                    // The lever integrates the thrust error less 1.5 s of the thrust's rate: the lead cancels the spool lag.
                    double perEngine = Math.Max((0.04 * w + dragEstimate) / 2, dragEstimate);
                    cutbackTarget = perEngine;
                    double t1 = sim["engines.1.thrust_n"];
                    double rate = double.IsNaN(lastThrust) ? 0 : (t1 - lastThrust) * 60;
                    lever = Math.Clamp(lever + 5e-8 * (perEngine - t1 - 1.5 * rate), 0.2, aircraft.FullThrustLever);
                    Levers(lever);
                    lastThrust = t1;
                }
            }
            lastPosition = p;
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
        {
            report.AppendLine(CultureInfo.InvariantCulture,
                $"  sideline {sideline[i],5:0} m: EPNL {results[i].EpnlDb:0.0} (PNLTM {results[i].PnltmDb:0.0}, D {results[i].DurationDb:0.0}, C {results[i].ToneDb:0.0}, {results[i].DurationSeconds:0.0} s), aircraft at PNLTM {At(results[i].PeakIndex).East:0} m, {At(results[i].PeakIndex).Height:0} m high");
        }
        report.AppendLine(CultureInfo.InvariantCulture, $"  flyover 6500 m at {flyoverHeight:0} m, N1 {flyoverN1:0.0} %, thrust {flyoverThrust / 1000:0} kN (cutback target {2 * cutbackTarget / 1000:0} kN, drag {dragEstimate / 1000:0} kN), IAS {flyoverIas:0} kt, pitch {flyoverPitch:0.0}°, climb gradient {100 * flyoverGradient:0.0} %: EPNL {fly.EpnlDb:0.0} (PNLTM {fly.PnltmDb:0.0}, D {fly.DurationDb:0.0}, C {fly.ToneDb:0.0})");
        report.Append(Spectrum(rig, lateral[best], results[best].PeakIndex));
        report.Append(Spectrum(rig, flyover, fly.PeakIndex));
        return new TakeoffResult(results[best].EpnlDb, sideline[best], fly.EpnlDb, flyoverHeight, report.ToString());
    }

    /// <summary>The certification approach over the microphone 2 000 m from the threshold.</summary>
    internal static (double Epnl, double Height, string Report) FlyApproach(Aircraft aircraft)
    {
        using var sim = aircraft.Create();
        aircraft.ConfigureApproach(sim);
        double vapp = aircraft.ApproachSpeedKt;
        const double gamma = -3 * MathUtil.DegToRad;
        double mainBelowCg = aircraft.MainGearZ - sim.Aircraft.FlightModel.Mass.Cg.Z;
        var frame = new LocalTangentFrame(sim.Origin);
        const double back = 5500;
        var start = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(-back, 0, 0)));
        start = start with { Height = sim.Origin.Height + 15 + mainBelowCg + back * Math.Tan(-gamma) };
        var trim = sim.Aircraft.PlaceInAir(start, Math.PI / 2, TrimSpeed.Kcas(vapp), gamma, gearDown: true);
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
            throttle = Math.Clamp(throttle + 0.12 / 60 * (vapp - sim["airdata.ias_kt"]), 0, 0.9);
            sim["controls.throttle.1"] = sim["controls.throttle.2"] = throttle;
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

    private void TakeoffPoints(Aircraft aircraft)
    {
        var full = FlyTakeoff(aircraft, cutback: false);
        output.WriteLine($"{aircraft.Name} full power: lateral {full.Lateral:0.0} EPNdB at {full.LateralAt:0} m (certificated {aircraft.Certificated.Lateral}), flyover without cutback {full.Flyover:0.0}");
        output.WriteLine(full.Report);
        var cut = FlyTakeoff(aircraft, cutback: true);
        output.WriteLine($"{aircraft.Name} cutback: flyover {cut.Flyover:0.0} EPNdB at {cut.FlyoverHeight:0} m (certificated {aircraft.Certificated.Flyover})");
        output.WriteLine(cut.Report);
        Assert.InRange(full.Lateral, aircraft.Certificated.Lateral - 3, aircraft.Certificated.Lateral + 3);
        Assert.InRange(cut.Flyover, aircraft.Certificated.Flyover - 3, aircraft.Certificated.Flyover + 3);
    }

    private void ApproachPoint(Aircraft aircraft)
    {
        var (epnl, height, report) = FlyApproach(aircraft);
        output.WriteLine($"{aircraft.Name} approach {epnl:0.0} EPNdB at {height:0} m (certificated {aircraft.Certificated.Approach})");
        output.WriteLine(report);
        Assert.InRange(height, 110, 130);
        Assert.InRange(epnl, aircraft.Certificated.Approach - 3, aircraft.Certificated.Approach + 3);
    }

    [Fact]
    public void A320LateralAndFlyover() => TakeoffPoints(A320);

    [Fact]
    public void A320Approach() => ApproachPoint(A320);

    [Fact]
    public void B737LateralAndFlyover() => TakeoffPoints(B737);

    [Fact]
    public void B737Approach() => ApproachPoint(B737);
}
