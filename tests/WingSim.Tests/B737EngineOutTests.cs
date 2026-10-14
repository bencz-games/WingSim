using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Initialization;
using WingSim.FlightDynamics.Performance;
using WingSim.FlightDynamics.Propulsion;
using WingSim.Tests.Performance;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// One engine inoperative: control (14 CFR 25.149) with the critical engine cut (start lever CUTOFF: a windmilling fan,
/// drag included, as AC 25-7D §4.3 flies it), the free response to asymmetric thrust against JSBSim's 737 (doc 10
/// §2.1 b) and the second-segment gradient with the engine cut at V1 against the AFM (doc 10 §2.2).
/// </summary>
public sealed class B737EngineOutTests(ITestOutputHelper output) : IDisposable
{
    private readonly SimHarness _sim = new();
    public void Dispose() => _sim.Dispose();

    private double _headingRef, _rudderIntegral, _rollIntegral;

    /// <summary>
    /// Pilot model for engine-out flight: rudder holds heading, aileron holds a small bank towards the
    /// live engine (≤ 5°, as §25.149 allows), elevator flies the target airspeed.
    /// </summary>
    private void FlyEngineOut(double targetIas, double bankDeg)
    {
        double ias = _sim["airdata.ias_kt"];
        double pitchTarget = Math.Clamp(_sim["attitude.pitch_deg"] + 0.6 * (ias - targetIas), -5, 30);
        _sim.HoldPitch(pitchTarget);
        double headingError = MathUtil.WrapPi((_headingRef - _sim["attitude.heading_deg"]) * MathUtil.DegToRad) * MathUtil.RadToDeg;
        _rudderIntegral = Math.Clamp(_rudderIntegral + headingError * 0.02 * SimHarness.Dt, -1, 1);
        _sim["controls.yaw"] = Math.Clamp(0.25 * headingError - 0.3 * _sim["motion.r_dps"] + _rudderIntegral, -1, 1);
        double bankError = bankDeg - _sim["attitude.roll_deg"];
        _rollIntegral = Math.Clamp(_rollIntegral + bankError * 0.05 * SimHarness.Dt, -0.8, 0.8);
        _sim["controls.roll"] = Math.Clamp(0.15 * bankError - 0.1 * _sim["motion.p_dps"] + _rollIntegral, -1, 1);
    }

    private void Setup(double massPayload, double ias, double tas)
    {
        _sim["payload.cabin.kg"] = massPayload;
        _sim["payload.cargo.kg"] = 0;
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 600 }, Math.PI / 2, tas, 5 * Math.PI / 180, 85);
        _sim["controls.flaps.lever"] = 3;
        _sim["controls.stab_trim"] = 6;
        _sim.Run(40, () => _sim.HoldAltitudeAndSpeed(600, ias));
        _headingRef = _sim["attitude.heading_deg"];
    }

    /// <summary>
    /// Engine failure at V2 (flaps 5, ~67 t, V2 ≈ 150 kt): the aircraft must stay on heading with ≤ 5° of
    /// bank and rudder to spare. Doc 01 §2.3.2 found the old model needed full rudder already at 160 kt.
    /// </summary>
    [Fact]
    public void EngineFailureAtV2IsControllable()
    {
        Setup(12000, 150, 79);
        _sim["controls.engine.1.fuel_control"] = 0; // engine 1 cut: runs down and windmills
        _sim["controls.throttle.2"] = 1;
        double maxDev = 0, maxRudder = 0, maxBank = 0;
        _sim.Run(40, () =>
        {
            FlyEngineOut(150, 3);
            maxDev = Math.Max(maxDev, Math.Abs(MathUtil.WrapPi((_sim["attitude.heading_deg"] - _headingRef) * MathUtil.DegToRad) * MathUtil.RadToDeg));
            maxRudder = Math.Max(maxRudder, Math.Abs(_sim["surfaces.rudder.deg"]));
            maxBank = Math.Max(maxBank, Math.Abs(_sim["attitude.roll_deg"]));
        });
        output.WriteLine($"V2 engine out: IAS {_sim["airdata.ias_kt"]:0} kt, heading deviation max {maxDev:0.0}°, rudder max {maxRudder:0.0}° (steady {_sim["surfaces.rudder.deg"]:0.0}°), " +
                         $"bank max {maxBank:0.0}°, β {_sim["airdata.beta_deg"]:0.0}°, thrust {_sim["engines.2.thrust_n"] / 1000:0} / {_sim["engines.1.thrust_n"] / 1000:0} kN, VS {_sim["airdata.vs_fpm"]:0} fpm");
        Assert.True(maxDev < 10, $"heading deviation {maxDev:0.0}°");
        Assert.True(Math.Abs(_sim["surfaces.rudder.deg"]) < 20, "steady rudder should leave margin at V2");
        Assert.True(_sim["airdata.vs_fpm"] > 0, "must climb on one engine at V2 (§25.121)");
    }

    /// <summary>
    /// VMCA by deceleration (AC 25-7D §4.3): flaps 5, light weight so the stall does not mask it, one engine
    /// at idle, the other at full thrust, ≤ 5° bank. The speed where heading can no longer be held within
    /// 20° is VMCA. 737NG/MAX VMCA is not published; a ~108 KIAS figure is quoted (doc 01 §4.3), and
    /// §25.149 requires VMC ≤ 1.13·VSR (≈ 128 kt at this weight with flaps 5).
    /// </summary>
    [Fact]
    public void VmcaFlaps5IsRealistic()
    {
        Setup(0, 150, 79);
        _sim["controls.engine.1.fuel_control"] = 0; // the critical engine cut, windmilling (AC 25-7D §4.3)
        _sim["controls.throttle.2"] = 1;
        double target = 150, vmca = double.NaN, minIas = double.MaxValue;
        for (int i = 0; i < 900; i++)
        {
            target = Math.Max(target - 0.1, 90); // ≈1 kt/s
            _sim.Run(0.1, () => FlyEngineOut(target, 5));
            double ias = _sim["airdata.ias_kt"];
            minIas = Math.Min(minIas, ias);
            if (i % 20 == 0)
                output.WriteLine($"  {ias:0} kt rudder {_sim["surfaces.rudder.deg"]:0.0} yaw {_sim["controls.yaw"]:0.00} roll {_sim["controls.roll"]:0.00} ail {_sim["surfaces.aileron.L.deg"]:0.0} bank {_sim["attitude.roll_deg"]:0.0} β {_sim["airdata.beta_deg"]:0.0} hdg {_sim["attitude.heading_deg"] - _headingRef:0.0} sp {_sim["surfaces.spoiler.R2.deg"]:0}/{_sim["surfaces.spoiler.L2.deg"]:0}");
            double dev = Math.Abs(MathUtil.WrapPi((_sim["attitude.heading_deg"] - _headingRef) * MathUtil.DegToRad) * MathUtil.RadToDeg);
            if (dev > 20)
            {
                vmca = ias;
                break;
            }
            if (_sim["aero.wing.separation"] > 0.15 || ias < 95)
                break; // stall (or the floor of the sweep) reached first
        }
        output.WriteLine($"VMCA {(double.IsNaN(vmca) ? "not reached" : $"{vmca:0} kt")}; lowest IAS flown {minIas:0} kt, rudder {_sim["surfaces.rudder.deg"]:0.0}°, " +
                         $"β {_sim["airdata.beta_deg"]:0.0}°, bank {_sim["attitude.roll_deg"]:0.0}°, mass {_sim["mass.total_kg"]:0}");
        double controllableDownTo = double.IsNaN(vmca) ? minIas : vmca;
        Assert.InRange(controllableDownTo, 95, 120);
    }

    /// <summary>
    /// Doc 10 §2.1 b, free response to asymmetric thrust: trimmed at 250 KIAS / 10 000 ft, hands off, yaw damper off;
    /// engine 1 to idle and engine 2 to full thrust in 1 s, then 5 s untouched. Yaw rate and sideslip go towards the
    /// idle engine (nose left: r &lt; 0, β &gt; 0) and the roll follows to the same side (yaw–roll coupling and the
    /// dihedral effect of the swept wing). Magnitudes against JSBSim's 737 (<c>references/jsbsim/aircraft/737</c>,
    /// JSBSim 1.3.2, same script with its yaw damper removed; tools/validation/jsbsim/asymmetric_thrust.py):
    /// after 5 s r −2.37 °/s, β +1.70°, φ −28.1° with a yaw moment of 292.6 kN·m on I_zz 2.69e6 kg·m² (0.1087 rad/s²).
    /// The two airframes differ (737-300 class at 48.5 t with a 20 klbf CFM56 deck against the MAX 8 at its loaded
    /// mass), so each response is divided by its own initial yaw acceleration N/I_zz; the normalised yaw rate and
    /// sideslip must agree within a factor of 2, the bank within a factor of 3 (JSBSim's 737 rolls through a tabulated
    /// Clβ, WingSim's through the strip model's sideslip on the swept, dihedral wing).
    /// </summary>
    [Fact]
    public void AsymmetricThrustYawsAndRollsTowardTheIdleEngine()
    {
        const double jsbR = -2.365, jsbBeta = 1.704, jsbPhi = -28.089, jsbAccel = 0.1087; // °/s, °, °, rad/s²
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3048 }, Math.PI / 2, TrimSpeed.Kcas(250));
        _sim["controls.yaw_damper"] = 0;
        double thr0 = _sim["controls.throttle.1"];
        int steps = (int)Math.Round(6.0 / SimHarness.Dt);
        double accel = double.NaN;
        var engines = _sim.Aircraft.FlightModel.Components.OfType<TurbofanComponent>().ToArray();
        double izz = _sim.Aircraft.FlightModel.Mass.Properties.Inertia.M33;
        for (int i = 0; i < steps; i++)
        {
            double k = Math.Min(1.0, i * SimHarness.Dt / 1.0);
            _sim["controls.throttle.1"] = thr0 * (1 - k);
            _sim["controls.throttle.2"] = thr0 + (1 - thr0) * k;
            _sim.Aircraft.Step(SimHarness.Dt);
            if (i == steps - 1)
            {
                // The yaw moment of the thrust asymmetry at the end (both engines settled), about the CG.
                double moment = 0;
                foreach (var e in engines)
                    moment += e.Thrust * e.Definition.Position[1];
                accel = -moment / izz;
            }
        }
        double r = _sim["motion.r_dps"], beta = _sim["airdata.beta_deg"], phi = _sim["attitude.roll_deg"], p = _sim["motion.p_dps"];
        output.WriteLine($"WingSim after 5 s: r {r:0.000} °/s, β {beta:0.000}°, φ {phi:0.000}°, p {p:0.000} °/s; " +
                         $"N/Izz {Math.Abs(accel):0.0000} rad/s² (Izz {izz:0.000e0} kg·m², thrust {engines[0].Thrust / 1000:0.0}/{engines[1].Thrust / 1000:0.0} kN, " +
                         $"mass {_sim["mass.total_kg"]:0} kg)");
        Assert.True(r < 0, "yaw rate towards the idle (left) engine");
        Assert.True(beta > 0, "sideslip with the nose towards the idle engine");
        Assert.True(phi < 0 && p < 0, "roll towards the idle engine");
        double scale = Math.Abs(accel) / jsbAccel;
        double rRatio = r / scale / jsbR, betaRatio = beta / scale / jsbBeta, phiRatio = phi / scale / jsbPhi;
        output.WriteLine($"normalised to JSBSim's yaw acceleration (×{1 / scale:0.000}): r {rRatio:0.00}, β {betaRatio:0.00}, φ {phiRatio:0.00} of JSBSim");
        Assert.InRange(rRatio, 0.5, 2.0);
        Assert.InRange(betaRatio, 0.5, 2.0);
        Assert.InRange(phiRatio, 1 / 3.0, 3.0);
    }

    /// <summary>
    /// Doc 10 §2.2: the engine cut at V1 with the start lever (fuel CUTOFF: the fan windmills and drags) and the take-off
    /// continued, gear up at the screen, the second segment flown at V2 with take-off flaps. At the climb-limited mass of
    /// the AFM (the package's <c>performance.json</c>: 8 000 ft, ISA, flaps 5) the gross gradient must be the
    /// 14 CFR 25.121(b) minimum the AFM is built on, 2.4 %, within 0.3 points.
    /// </summary>
    [Fact]
    public void EngineCutAtV1WindmillDragMatchesTheAfmGradient()
    {
        var model = TakeoffPerformanceFitTests.Model();
        const double pressureAltitudeFt = 8000;
        var isa = TakeoffConditions.Isa(pressureAltitudeFt, 0, 70000);
        var afm = model.Compute(new TakeoffInput(4000, pressureAltitudeFt, isa.OatC, 0, 0, 6, 70000), "5").Selected;
        double mass = afm.ClimbLimitMass;
        var conditions = TakeoffConditions.Isa(pressureAltitudeFt, 0, mass);
        // The FAR take-off of the harness the AFM was built from: balanced V1 (engine 1 start lever to CUTOFF one second
        // before it), VR raised until V2 is reached at the screen (25.107(e)), gear up at 35 ft, 30 s at V2.
        var run = TakeoffHarness.FieldLength(conditions);
        output.WriteLine($"AFM climb limit at {pressureAltitudeFt:0} ft ISA, flaps 5: {mass / 1000:0.0} t; V1 {run.V1:0} KIAS, VR {run.Speeds.Vr:0}, " +
                         $"V2 {run.Speeds.V2:0}: second segment {run.SecondSegmentGradient:P2} (minimum {model.Definition.MinimumSecondSegmentGradient:P1})");
        Assert.InRange(run.SecondSegmentGradient, model.Definition.MinimumSecondSegmentGradient - 0.003, model.Definition.MinimumSecondSegmentGradient + 0.003);
    }
}
