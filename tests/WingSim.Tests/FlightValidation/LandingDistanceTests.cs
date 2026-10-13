using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// The 14 CFR 25.125 landing, flown end to end through every segment the distance is made of:
/// <list type="bullet">
/// <item>steady 3° approach at VREF to 50 ft over the threshold;</item>
/// <item>thrust to idle and a flare from 25 ft; the air distance comes out at ≈ 1 000 ft with a 5–6 ft/s touchdown,
/// the certification technique (AC 25-32 §8.2.2: § 25.125 air distances allow up to 8 ft/s);</item>
/// <item>automatic speedbrake (ARMED → UP at main-gear touchdown, after the wheel spin-up);</item>
/// <item>nose flown down at ≈ 2 °/s; maximum manual braking pressed from 1 s after the main-gear touchdown over 1 s
/// (AC 25-32 §8.3: at least 1 s per pilot action), through the brake pressure build-up, the anti-skid and the tyre
/// friction model;</item>
/// <item>reverse thrust where stated: lever up at touchdown, reverser transit ≈ 2 s, spool-up to reverse N1, max reverse
/// to 60 kt, then reverse idle.</item>
/// </list>
/// <para>Reference: Boeing D6-38A004 Rev K §3.4.5/§3.4.6 (737-8, LEAP-1B, sea level, standard day, dry, auto spoilers,
/// anti-skid). The FAA/EASA landing field length is the demonstrated distance from 50 ft / 0.6 (14 CFR 121.195), so
/// the demonstrated distance = chart × 0.6:
/// <list type="table">
/// <item>Flaps 40: 4 300 ft at 130 000 lb (59.0 t) → 786 m; 4 980 ft at the 69.3 t MLW → 911 m.</item>
/// <item>Flaps 30: 4 650 ft at 59.0 t → 850 m; 5 400 ft at MLW → 988 m.</item>
/// </list>
/// Chart readings ±50 ft. VREF: 141 kt at MLW flaps 40 (docs/research/02 §3.7), 136 kt at 60 t flaps 30, ∝ √W.</para>
/// </summary>
public sealed class LandingDistanceTests(ITestOutputHelper output)
{
    /// <summary>Optional per-step trace of the flare (for tuning the pilot model).</summary>
    internal static Action<string>? Trace { get; set; }

    internal sealed record Landing(double Total, double Air, double Ground, double TouchdownKt, double SinkFps, double PeakReverseKn,
        double Decel, bool GearDamaged, double PeakNoseKn);

    /// <summary>Flies the landing; distances in metres from the 50 ft point. <paramref name="autobrake"/> 0 = max manual braking.</summary>
    internal static Landing Fly(double massKg, int flapLever, double vrefKt, int rwycc = 6, bool reverse = false, int autobrake = 0, double pedalTime = 1.0)
    {
        using var sim = new SimHarness();
        sim["payload.cabin.kg"] = Math.Max(0, massKg - 45000 - 2500 - 5000);   // ≈ 5 t of fuel left
        sim.Aircraft.FlightModel.Mass.SyncFromBus();
        sim.Aircraft.FlightModel.Mass.SetGrossMass(massKg);
        sim["controls.flaps.lever"] = flapLever;
        sim["runway.rwycc"] = rwycc;
        const double gamma = -3 * MathUtil.DegToRad;
        // CG height that puts the main wheels at 50 ft (gear extended).
        double mainBelowCg = 3.98 - sim.Aircraft.FlightModel.Mass.Cg.Z;
        var frame = new LocalTangentFrame(SimHarness.Airport);
        // Start 300 m before the 50 ft point so the approach is steady on the 3° path.
        const double back = 300;
        var start = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(-back, 0, 0)));
        start = start with { Height = 15.24 + mainBelowCg + back * Math.Tan(-gamma) };
        var trim = sim.Aircraft.PlaceInAir(start, Math.PI / 2, TrimSpeed.Kcas(vrefKt), gamma, gearDown: true);
        Assert.True(trim.Converged, trim.ToString());
        sim["controls.speedbrake.lever"] = -1;   // ARMED
        sim["controls.autobrake"] = autobrake;

        double peakNose = 0, x50 = double.NaN, xTouch = double.NaN, tTouch = double.NaN, touchKt = 0, sink = 0, peakReverse = 0, t = 0;
        double throttle = sim["controls.throttle.1"];
        bool flare = false, onGround = false, noseDown = false;
        double t100 = double.NaN, t40 = double.NaN, pitchFlare = 0, pitchTouch = 0, pitchIntegral = sim["controls.pitch"];
        while (t < 150)
        {
            double east = frame.EcefToLocal(sim.Aircraft.State.PositionEcef).X;
            double wheels = sim["airdata.height_agl_m"] - mainBelowCg;
            if (double.IsNaN(x50) && wheels <= 15.24)
                x50 = east;
            double vs = sim["airdata.vs_fpm"] / 196.85;
            if (!onGround)
            {
                if (!flare && wheels <= 7.6)   // 25 ft: thrust to idle, start the flare
                {
                    flare = true;
                    pitchFlare = sim["attitude.pitch_deg"];
                }
                double gs = sim["motion.groundspeed_kt"] * Units.KnotsToMps;
                // Flare: raise the nose by up to ≈ 3.5° to bring the sink rate down from ≈ 3.3 m/s at 25 ft towards
                // ≈ 1 m/s at the runway, without floating.
                double targetPitch = flare
                    ? Math.Clamp(sim["attitude.pitch_deg"] + 1.2 * (-(1.0 + 0.3 * wheels) - vs), pitchFlare - 1, pitchFlare + 3.5)
                    : Math.Clamp(sim["attitude.pitch_deg"] + (gs * Math.Tan(gamma) - vs) * 1.2, -5, 9);
                PitchLoop(sim, targetPitch, ref pitchIntegral);
                sim["controls.throttle.1"] = sim["controls.throttle.2"] = flare ? 0 : Math.Clamp(throttle + 0.05 * (vrefKt - sim["airdata.ias_kt"]), 0, 1);
            }
            else
            {
                // FCTM: fly the nose wheels smoothly onto the runway without delay, then neutral column; keep straight.
                if (sim["gear.nose.wow"] > 0.5)
                    noseDown = true;
                if (noseDown)
                {
                    sim["controls.pitch"] = 0;
                    sim["controls.roll"] = 0;
                }
                else
                {
                    PitchLoop(sim, pitchTouch - 2.0 * (t - tTouch), ref pitchIntegral);
                }
                sim["controls.yaw"] = Math.Clamp(-0.3 * MathUtil.WrapPi(sim["attitude.heading_deg"] * MathUtil.DegToRad - Math.PI / 2) * MathUtil.RadToDeg, -1, 1);
                sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
                // Pedals pressed from 1 s after touchdown, to full in 1 s (a step at full speed with the nose still high
                // adds the brake drag's nose-down moment to the derotation and slams the nose gear).
                double brakes = autobrake != 0 ? 0 : pedalTime <= 0 ? (t - tTouch >= 1.0 ? 1 : 0) : Math.Clamp((t - tTouch - 1.0) / pedalTime, 0, 1);
                sim["controls.brakes.left"] = sim["controls.brakes.right"] = brakes;
                double gsKt = sim["motion.groundspeed_kt"];
                double lever = !reverse ? 0 : gsKt > 60 ? 1.0 : gsKt > 5 ? 0.06 : 0;
                sim["controls.reverser.1"] = sim["controls.reverser.2"] = lever;
                if (double.IsNaN(t100) && gsKt <= 100) t100 = t;
                if (double.IsNaN(t40) && gsKt <= 40) t40 = t;
                if (gsKt < 1)
                    break;
            }
            sim.Run(0.02);
            t += 0.02;
            if (Trace is not null && Math.Abs(t * 10 - Math.Round(t * 10)) < 0.01)
                Trace($"t {t:0.0} wheels {wheels:0.0} vs {vs:0.00} pitch {sim["attitude.pitch_deg"]:0.00} q {sim["motion.q_dps"]:0.0} col {sim["controls.pitch"]:0.00} " +
                      $"ias {sim["airdata.ias_kt"]:0} nose {sim["gear.nose.load_n"] / 1000:0} kN brake {sim["gear.main.L.brake_pressure_psi"]:0} psi " +
                      $"thrust {sim["engines.1.thrust_n"] / 1000:0.0} kN");
            peakReverse = Math.Max(peakReverse, -sim["engines.1.thrust_n"]);
            peakNose = Math.Max(peakNose, sim["gear.nose.load_n"]);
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
        return new Landing(stop - x50, xTouch - x50, stop - xTouch, touchKt, sink, peakReverse / 1000, decel, damaged, peakNose / 1000);
    }

    /// <summary>A pilot's pitch loop on the column (firmer than the harness cruise loop, as in the flare).</summary>
    private static void PitchLoop(SimHarness sim, double targetPitchDeg, ref double integral)
    {
        double e = targetPitchDeg - sim["attitude.pitch_deg"];
        integral = Math.Clamp(integral + 0.1 * e * 0.02, -1, 1);
        sim["controls.pitch"] = Math.Clamp(integral + 0.3 * e - 0.15 * sim["motion.q_dps"], -1, 1);
        sim["controls.roll"] = Math.Clamp(-0.05 * sim["attitude.roll_deg"] - 0.08 * sim["motion.p_dps"], -1, 1);
    }

    private static double Vref(int flapLever, double massKg) =>
        flapLever == 8 ? 141 * Math.Sqrt(massKg / 69308) : 136 * Math.Sqrt(massKg / 60000);

    private static string Describe(Landing l) =>
        $"air {l.Air:0} m, ground {l.Ground:0} m, touchdown {l.TouchdownKt:0} kt at {l.SinkFps:0.0} ft/s, decel 100→40 kt {l.Decel:0.00} g, " +
        $"peak reverse {l.PeakReverseKn:0} kN/engine, peak nose gear {l.PeakNoseKn:0} kN{(l.GearDamaged ? ", GEAR COLLAPSED" : "")}";

    /// <summary>Demonstrated landing distance (no reverse) against the Boeing certified field length × 0.6, ±5 %.</summary>
    [Theory]
    [InlineData(8, 58967, 786)]
    [InlineData(8, 69308, 911)]
    [InlineData(7, 58967, 850)]
    [InlineData(7, 69308, 988)]
    public void DemonstratedLandingDistanceMatchesTheBoeingChart(int flapLever, double massKg, double boeing)
    {
        double vref = Vref(flapLever, massKg);
        var l = Fly(massKg, flapLever, vref);
        output.WriteLine($"flaps {(flapLever == 8 ? 40 : 30)}, {massKg / 1000:0.0} t, VREF {vref:0} kt: total {l.Total:0} m " +
                         $"(Boeing {boeing} m, {100 * (l.Total / boeing - 1):+0.0;-0.0} %), {Describe(l)}");
        Assert.False(l.GearDamaged, "gear collapsed");
        // The segments themselves: ≈ 1 000 ft of air distance, a certification-style firm touchdown (≤ 8 ft/s, AC 25-32
        // §8.2.2) near VREF, and the dry maximum-braking deceleration of a 737 (≈ 0.5–0.6 g with spoilers).
        Assert.InRange(l.Air, 270, 360);
        Assert.InRange(l.SinkFps, 2, 8);
        Assert.InRange(l.TouchdownKt, vref - 5, vref + 3);
        Assert.InRange(l.Decel, 0.48, 0.62);
        Assert.InRange(l.Total / boeing, 0.95, 1.05);
    }

    /// <summary>
    /// Boeing advisory (operational) data quoted in IFALPA briefing leaflet 12ADOBL03: 737-900, 59 t, flaps 40, maximum
    /// manual braking, auto speedbrake, 1 000 ft air distance. Dry 894 m without reverse, 860 m with; braking action POOR
    /// 2 965 m without, 2 069 m with.
    /// <para>The reverse-thrust credit is the comparable quantity: it is what the reversers and the engines take off the
    /// stop, whatever the brakes do. Boeing: 34 m dry (the brakes dominate) and 896 m POOR. The absolute distances
    /// differ for known reasons, so they are bounded one-sided: operational data use 90 % of the certified dry braking
    /// (AC 25-32 table 2), our POOR is the AC 25-32 ice coefficient 0.083, and the 737-900 is a different airframe and
    /// engine. The certified 737-8 distances above are the tight check.</para>
    /// </summary>
    [Theory]
    [InlineData(6, 894, 860)]
    [InlineData(1, 2965, 2069)]
    public void ReverseThrustCreditMatchesBoeingAdvisoryData(int rwycc, double boeingNoReverse, double boeingReverse)
    {
        const double mass = 58967;
        var plain = Fly(mass, 8, Vref(8, mass), rwycc);
        var reversed = Fly(mass, 8, Vref(8, mass), rwycc, reverse: true);
        double credit = plain.Total - reversed.Total, boeingCredit = boeingNoReverse - boeingReverse;
        output.WriteLine($"RWYCC {rwycc}, no reverse: {plain.Total:0} m (Boeing {boeingNoReverse}, {100 * (plain.Total / boeingNoReverse - 1):+0.0;-0.0} %), {Describe(plain)}");
        output.WriteLine($"RWYCC {rwycc}, reverse:    {reversed.Total:0} m (Boeing {boeingReverse}, {100 * (reversed.Total / boeingReverse - 1):+0.0;-0.0} %), {Describe(reversed)}");
        output.WriteLine($"reverse credit {credit:0} m (Boeing {boeingCredit:0} m)");
        Assert.False(plain.GearDamaged || reversed.GearDamaged, "gear collapsed");
        Assert.InRange(reversed.PeakReverseKn, 20, 35);   // ≈ 20–25 % of the 130 kN rating at max reverse N1
        if (rwycc == 6)
            Assert.InRange(credit, 10, 80);                // a few per cent of the stop on a dry runway
        else
            Assert.InRange(credit / boeingCredit, 0.85, 1.15);
        Assert.InRange(plain.Total / boeingNoReverse, 0.85, 1.0);
        Assert.InRange(reversed.Total / boeingReverse, 0.80, 1.0);
    }

    /// <summary>
    /// A line landing with autobrake MAX and full reverse (the hardest the normal procedures brake) must not break the
    /// nose gear: the autobrake waits for the wheel spin-up and ramps its deceleration target in.
    /// </summary>
    [Fact]
    public void AutobrakeMaxWithReverseKeepsTheGearIntact()
    {
        var l = Fly(69308, 7, Vref(7, 69308), reverse: true, autobrake: 4);
        output.WriteLine($"autobrake MAX + reverse, MLW flaps 30: total {l.Total:0} m, {Describe(l)}");
        Assert.False(l.GearDamaged, "gear collapsed");
        Assert.InRange(l.Decel, 0.35, 0.5);   // MAX: 14 ft/s² (0.44 g) above 80 kt, 12 ft/s² below
    }

    /// <summary>
    /// Full brakes stamped on in one go 1 s after touchdown, with the nose still 4–5° up (the keyboard brake used to do
    /// this). The brake drag below the CG pitches the nose down hard even against full up elevator, but the nose strut,
    /// sized for the 10 ft/s level landing and the 25.493 sudden-braking reaction, absorbs the slap-down within its limit
    /// load: a firm nose, not a broken gear.
    /// </summary>
    [Theory]
    [InlineData(8, 69308, false)]
    [InlineData(8, 58967, true)]
    [InlineData(7, 69308, true)]
    public void BrakingWithTheNoseStillHighDoesNotBreakTheNoseGear(int flapLever, double massKg, bool reverse)
    {
        var l = Fly(massKg, flapLever, Vref(flapLever, massKg), reverse: reverse, pedalTime: 0);
        output.WriteLine($"flaps {(flapLever == 8 ? 40 : 30)}, {massKg / 1000:0.0} t, reverse {reverse}, brakes stamped on: total {l.Total:0} m, {Describe(l)}");
        Assert.False(l.GearDamaged, "gear collapsed");
        Assert.InRange(l.PeakNoseKn, 50, 258);   // below the 25.493(e) limit load
    }
}
