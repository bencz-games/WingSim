using WingSim.Audio.Analysis;
using WingSim.Audio.Mixing;
using WingSim.Core.Mathematics;
using WingSim.Engine.Audio;
using WingSim.FlightDynamics.Initialization;
using WingSim.Tests.A320;
using Xunit.Abstractions;

namespace WingSim.Tests.Audio;

/// <summary>
/// The playback calibration (presentation, not physics): with the default listening level the A320's flight deck in
/// cruise plays at −20 LUFS (EBU R 128's −23 LUFS programme loudness plus 3 LU; ITU-R BS.1770-4: <see cref="Loudness"/>), measured on what
/// the speakers get (the playback gain <see cref="AudioEngine.CalibrationGainDb"/>, the compressor and the limiter), and
/// a take-off seen from beside the runway does not clip. Reported: the loudness of the flight deck at idle on the
/// ground, at take-off power on the roll and in cruise, and outside at take-off. The physical levels (EPNL, cockpit
/// dB(A)) are measured without the playback chain and do not change.
/// </summary>
public sealed class PlaybackLoudnessTests(ITestOutputHelper output)
{
    private static int Ear(AircraftSoundRig rig, SimHarness sim, MasterDynamics dynamics)
    {
        var eye = sim.Aircraft.Package.Manifest.Cameras!.CockpitEye!;
        return rig.AddListener(rig.OnBoard(new Vec3d(eye[0], eye[1], eye[2])), rig.AirAtAircraft(), dynamics,
            dynamics == MasterDynamics.Playback ? AudioEngine.CalibrationGainDb : 0);
    }

    private static (double Lufs, double PeakDbfs) Measure(AircraftSoundRig rig, int listener, double from)
    {
        var all = rig.Samples(listener);
        var segment = all.AsSpan(2 * (int)(from * Loudness.SampleRate));
        float peak = 0;
        foreach (float v in segment)
            peak = MathF.Max(peak, MathF.Abs(v));
        return (Loudness.Integrated(segment), 20 * Math.Log10(Math.Max(peak, 1e-9)));
    }

    [Fact]
    public void CockpitAndRunwayLoudness()
    {
        // Cruise, FL350 M0.78: the calibration point, with the levels as computed beside it.
        double cruise, cruiseRaw;
        using (var sim = A320Harness.Create())
        {
            A320Harness.Load(sim, 64000, 28);
            A320Harness.SetConf(sim, "0");
            Assert.True(A320Harness.Trim(sim, 35000 * 0.3048, TrimSpeed.FromMach(0.78)).Converged);
            using var rig = new AircraftSoundRig(sim);
            int raw = Ear(rig, sim, MasterDynamics.Measurement);
            int play = Ear(rig, sim, MasterDynamics.Playback);
            rig.Fly(10, _ => { sim.HoldAltitudeAndSpeed(35000 * 0.3048, sim["airdata.ias_kt"], autoThrottle: false); return true; });
            cruiseRaw = Measure(rig, raw, 2).Lufs;
            (cruise, double peak) = Measure(rig, play, 2);
            output.WriteLine(FormattableString.Invariant($"cockpit, cruise FL350 M0.78: {cruise:0.0} LUFS played (peak {peak:0.0} dBFS); {cruiseRaw:0.0} LUFS as computed (full scale 110 dB SPL)"));
        }

        // On the runway: idle, then take-off power from brake release; the flight deck and a spectator 120 m to the
        // side, 1 200 m down the runway (where the aircraft passes at about 140 kt).
        using (var sim = A320Harness.Create())
        {
            A320Harness.Load(sim, 70000, 28);
            A320Harness.SetConf(sim, "1+F");
            sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
            sim["controls.parking_brake"] = 1;
            sim.Run(5);
            using var rig = new AircraftSoundRig(sim);
            int ear = Ear(rig, sim, MasterDynamics.Playback);
            int side = rig.AddListener(AircraftSoundRig.Microphone(sim, 1200, -120, 1.6), AircraftSoundRig.CertificationAir(),
                MasterDynamics.Playback, AudioEngine.CalibrationGainDb);
            rig.Fly(8, _ => true);
            var (idle, idlePeak) = Measure(rig, ear, 2);
            output.WriteLine("flight deck at idle, sources:\n" + rig.Audible(ear));
            sim["controls.parking_brake"] = 0;
            sim["controls.throttle.1"] = sim["controls.throttle.2"] = A320Harness.LeverToga;
            rig.Fly(38, _ => { sim["controls.yaw"] = 0; return sim["airdata.ias_kt"] < 140; });
            double end = rig.Samples(ear).Length / 2.0 / Loudness.SampleRate;
            var all = rig.Samples(ear);
            var roll = all.AsSpan(2 * 12 * Loudness.SampleRate);
            double takeoff = Loudness.Integrated(roll);
            var (outside, outsidePeak) = Measure(rig, side, 8);
            output.WriteLine(FormattableString.Invariant($"cockpit, idle on the runway: {idle:0.0} LUFS (peak {idlePeak:0.0} dBFS)"));
            output.WriteLine(FormattableString.Invariant($"cockpit, take-off roll at TOGA to 140 kt: {takeoff:0.0} LUFS"));
            output.WriteLine(FormattableString.Invariant($"outside, 120 m beside the runway at take-off: {outside:0.0} LUFS, peak {outsidePeak:0.0} dBFS ({end:0} s rendered)"));
            Assert.InRange(cruise, -21, -19);
            Assert.True(outsidePeak <= 0, $"the take-off clips: {outsidePeak:0.0} dBFS");
            Assert.True(idle < cruise && takeoff > idle, "the flight deck is quieter at idle than in cruise and louder at take-off power");
        }
    }
}
