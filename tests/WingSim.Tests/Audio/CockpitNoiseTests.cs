using System.Globalization;
using WingSim.Audio.Dsp;
using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Initialization;
using WingSim.Tests.A320;
using Xunit.Abstractions;

namespace WingSim.Tests.Audio;

/// <summary>
/// Research 14 E2 §5.1 (cabin): the sound at the captain's ear in cruise, FL350 M0.78, against the measured flight-deck
/// noise of airliners: free-field ambient levels of 74–80 dB(A) over whole flights, mostly cruise (Müller &amp; Schneider
/// 2017, "Noise exposure and auditory thresholds of German airline pilots", Table 2: A310 74.9–76.7, B737-300 77.3,
/// B767 74.4 dB(A); Lindgren et al. 71–76 dB(A); Lower &amp; Bagshaw 71–79 dB(A)). No A320-specific spectrum is
/// published; its acceptance is 76 ± 3 dB(A). The 737 MAX 8 keeps the 737-300's nose, windshield and flight deck, so
/// its acceptance is the 737-300's 77.3 ± 3 dB(A). The spectrum's shape is printed (a boundary-layer spectrum falling
/// above 250 Hz, the engines below it through the wall).
/// </summary>
public sealed class CockpitNoiseTests(ITestOutputHelper output)
{
    /// <summary>The sources heard at the end of the last cruise run (diagnostics).</summary>
    [ThreadStatic]
    internal static string? Sources;

    private static (double LaEq, double[] Bands) Cruise(SimHarness sim, Func<TrimResult> trim, double seconds)
    {
        var result = trim();
        Assert.True(result.Converged, result.ToString());
        using var rig = new AircraftSoundRig(sim);
        var eye = sim.Aircraft.Package.Manifest.Cameras!.CockpitEye!;
        int ear = rig.AddListener(rig.OnBoard(new Vec3d(eye[0], eye[1], eye[2])), rig.AirAtAircraft());
        rig.Fly(seconds, _ =>
        {
            sim.HoldAltitudeAndSpeed(35000 * 0.3048, sim["airdata.ias_kt"], autoThrottle: false);
            return true;
        });
        var bands = rig.BandLevels(ear, 2, seconds);
        Sources = rig.Audible(ear);
        return (ThirdOctave.AWeightedLevel(bands), bands);
    }

    internal static (double LaEq, double[] Bands) A320Cruise(double seconds = 10)
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 64000, 28);
        A320Harness.SetConf(sim, "0");
        return Cruise(sim, () => A320Harness.Trim(sim, 35000 * 0.3048, TrimSpeed.FromMach(0.78)), seconds);
    }

    internal static (double LaEq, double[] Bands) B737Cruise(double seconds = 10)
    {
        using var sim = SimHarness.ForPackage(SimHarness.DefaultPackage);
        sim.Aircraft.FlightModel.Mass.SetGrossMass(66000);
        sim["controls.flaps.lever"] = 0;
        return Cruise(sim, () => sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 35000 * 0.3048 }, Math.PI / 2,
            TrimSpeed.FromMach(0.78), 0, gearDown: false), seconds);
    }

    private void Report(string name, double la, double[] bands)
    {
        var sb = new System.Text.StringBuilder();
        for (int b = 0; b < ThirdOctave.Nominal.Count; b++)
            sb.Append(CultureInfo.InvariantCulture, $" {ThirdOctave.Nominal[b]:0}:{bands[b]:0}");
        output.WriteLine(FormattableString.Invariant($"{name} FL350 M0.78: {la:0.0} dB(A); third octaves (dB):{sb}"));
        output.WriteLine("sources:\n" + Sources);
    }

    [Fact]
    public void A320CruiseAtTheCaptainsEar()
    {
        var (la, bands) = A320Cruise();
        Report("A320-214", la, bands);
        Assert.InRange(la, 73, 79);
    }

    [Fact]
    public void B737CruiseAtTheCaptainsEar()
    {
        var (la, bands) = B737Cruise();
        Report("737 MAX 8", la, bands);
        Assert.InRange(la, 74.3, 80.3);
    }
}
