using System.Globalization;
using WingSim.Audio.Dsp;
using WingSim.Audio.Model;
using WingSim.Audio.Document;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Tests.A320;
using Xunit.Abstractions;

namespace WingSim.Tests.Audio;

/// <summary>
/// Research 14 E2 §5.1 (ground): the engines at ground idle heard around the parked aircraft, against the taxiway noise
/// measured by Wyle at Washington National (DCA, 30 June 2008) for ACRP 11-02 Task 8, "Enhanced Modeling of Aircraft
/// Taxiway Noise, Volume 1: Scoping" (Transportation Research Board, 2009, doi:10.17226/22992), Figure 22: the overall
/// sound pressure level (unweighted) of 737-700s (CFM56-7B) and an A319 (CFM56-5) taxiing at ground idle, corrected to
/// free field and normalised to a 150 ft (45.7 m) radius, against the angle from the nose. The reference curve is the
/// mean of the four events that agree (737 events 2, 15 and 19, A319 event 14; event 6 runs 3–7 dB above them abeam,
/// "likely due to differences in engine operating states", §3.2). The same report's Appendix C gives 97 dB OASPL for an
/// A320-232 idling 70–75 ft from its nearer engine, 50° off the nose (≈ 91 dB at 150 ft, consistent).
/// Acceptance: the A320 within 4 dB of the curve at every angle and within 2 dB on average; the 737 MAX 8 (LEAP-1B,
/// no published taxi data) is printed against the same CFM56 curve.
/// </summary>
public sealed class GroundIdleNoiseTests(ITestOutputHelper output)
{
    /// <summary>ACRP 11-02 Task 8 Figure 22, mean of the agreeing events: angle from the nose (deg), OASPL (dB) at 45.7 m.</summary>
    internal static readonly (double Angle, double Oaspl)[] Reference =
    [
        (20, 93.0), (30, 91.0), (40, 88.5), (50, 86.5), (60, 85.3), (70, 84.8), (80, 85.3), (90, 86.2),
        (100, 87.2), (110, 87.8), (120, 87.0), (130, 86.0), (140, 85.0), (150, 83.5), (160, 81.5),
    ];

    private const double Radius = 45.72;

    internal static (double[] Levels, double N1, double N2, string Report) Measure(SimHarness sim)
    {
        sim["controls.parking_brake"] = 1;
        sim.Run(20); // engines settled at ground idle
        using var rig = new AircraftSoundRig(sim);
        var set = SoundSet.Load(sim.Aircraft.Package.Directory, sim.Aircraft.Package.SoundFiles);
        // The centre: midway between the engines' inlets (the report normalises to the aircraft, its engines at the centre).
        var inlet = set.Sounds.First(s => s.Name == "eng1_fan_inlet").Position!;
        var pose = rig.Pose();
        var centre = pose.DatumPosition + pose.BodyToEcef.Rotate(new Vec3d(inlet[0], 0, inlet[2]));
        var up = new LocalTangentFrame(sim.Origin).EnuToEcef * Vec3d.UnitZ;
        var nose = pose.BodyToEcef.Rotate(Vec3d.UnitX);
        nose = (nose - up * Vec3d.Dot(nose, up)).Normalized();
        var left = Vec3d.Cross(up, nose); // the left side of the aircraft (port), where engine 1 is
        var listeners = new int[Reference.Length];
        for (int i = 0; i < Reference.Length; i++)
        {
            double a = Reference[i].Angle * MathUtil.DegToRad;
            var position = centre + (nose * Math.Cos(a) + left * Math.Sin(a)) * Radius;
            var listener = new ListenerState
            {
                Position = position,
                Orientation = Quatd.Identity,
                InsideEmitter = -1,
                Space = SoundSpace.Exterior,
                GroundHeight = double.NaN, // free field, as the report's corrected data
                Up = up,
                GroundFlowResistivity = 200,
            };
            listeners[i] = rig.AddListener(_ => listener, AircraftSoundRig.CertificationAir());
        }
        rig.Fly(6, _ => true);
        var levels = new double[Reference.Length];
        var report = new System.Text.StringBuilder();
        for (int i = 0; i < Reference.Length; i++)
        {
            var bands = rig.BandLevels(listeners[i], 2, 6);
            double sum = 0;
            foreach (double b in bands)
                sum += Math.Pow(10, b / 10);
            levels[i] = 10 * Math.Log10(sum);
            report.AppendLine(CultureInfo.InvariantCulture,
                $"  {Reference[i].Angle,4:0}°: {levels[i],5:0.0} dB (measured {Reference[i].Oaspl:0.0}, {levels[i] - Reference[i].Oaspl:+0.0;-0.0}), {ThirdOctave.AWeightedLevel(bands),5:0.0} dB(A)");
        }
        report.AppendLine("  sources at 30°:\n" + rig.Audible(listeners[1]));
        return (levels, sim["engines.1.n1_pct"], sim["engines.1.n2_pct"], report.ToString());
    }

    private void Check(string name, (double[] Levels, double N1, double N2, string Report) r, bool assert)
    {
        double mean = 0, worst = 0;
        for (int i = 0; i < Reference.Length; i++)
        {
            double d = r.Levels[i] - Reference[i].Oaspl;
            mean += d / Reference.Length;
            worst = Math.Max(worst, Math.Abs(d));
        }
        output.WriteLine(FormattableString.Invariant($"{name} at ground idle (N1 {r.N1:0.0} %, N2 {r.N2:0.0} %), 45.7 m free field: mean {mean:+0.0;-0.0} dB, worst {worst:0.0} dB"));
        output.WriteLine(r.Report);
        if (assert)
        {
            Assert.InRange(mean, -2, 2);
            Assert.True(worst <= 4, $"worst angle {worst:0.0} dB");
        }
    }

    [Fact]
    public void A320AroundTheParkedAircraft()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 64000, 28);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        Check("A320-214", Measure(sim), assert: true);
    }

    [Fact]
    public void B737AroundTheParkedAircraft()
    {
        using var sim = SimHarness.ForPackage(SimHarness.DefaultPackage);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        Check("737 MAX 8", Measure(sim), assert: false);
    }
}
