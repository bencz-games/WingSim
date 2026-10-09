using WingSim.Core.Mathematics;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// One-engine-inoperative control (14 CFR 25.149). The critical engine is at idle (the engine model has no
/// fuel-cut input yet, so idle thrust stands in for a windmilling engine — slightly optimistic, ~1 % of
/// the live engine's thrust), the other at take-off thrust, flaps 5, gear up.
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
        _sim["controls.throttle.1"] = 0;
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
        _sim["controls.throttle.1"] = 0;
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
}
