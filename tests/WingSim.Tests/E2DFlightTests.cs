using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Flight-test style validation of the E-2D Advanced Hawkeye package against published figures (FAS DOD-101 "E-2
/// Hawkeye": height 5.58 m, minimum take-off run 564 m, approach speed 103 kt, landing-configuration stall 75 kt,
/// maximum level speed 338 kt for the E-2C+; Northrop Grumman: E-2D maximum speed ≈ 350 kt, cruise ≈ 300 kt) and the
/// carrier systems (wing fold on the ground only, hook, rotodome). Single-engine handling (VMCA) sanity.
/// </summary>
public sealed class E2DFlightTests(ITestOutputHelper output) : IDisposable
{
    private readonly PackageHarness _sim = new("e2d");

    public void Dispose() => _sim.Dispose();

    private const double LandingMass = 20000;   // typical arrested-landing weight [est]
    private const double MaxTakeoffMass = 26083; // 57 500 lb [Northrop Grumman]

    [Fact]
    public void SitsAtThePublishedHeight()
    {
        _sim["controls.parking_brake"] = 1;
        _sim.Aircraft.PlaceOnGround(PackageHarness.Airport, Math.PI / 2);
        _sim.Run(5);
        var mass = _sim.Aircraft.FlightModel.Mass;
        double cgHeight = _sim["airdata.height_agl_m"];
        double domeTop = cgHeight + (mass.Cg.Z - (-3.67));    // top of the rotodome, z −3.67 in the model
        output.WriteLine($"pitch {_sim["attitude.pitch_deg"]:0.00}°, rotodome top {domeTop:0.00} m above the ground, struts {_sim["gear.main.L.strut_m"]:0.000} / {_sim["gear.nose.strut_m"]:0.000} m, " +
                         $"nose load {_sim["gear.nose.load_n"] / 1000:0.0} kN, mains {_sim["gear.main.L.load_n"] / 1000:0.0} kN, mass {_sim["mass.total_kg"]:0}");
        Assert.InRange(domeTop, 5.58 - 0.12, 5.58 + 0.12);       // height 5.58 m [FAS]
        Assert.InRange(_sim["attitude.pitch_deg"], -1.5, 1.5);
        foreach (var v in _sim.Aircraft.Instance.Variables.Variables)
        {
            if (v.Name.StartsWith("damage.", StringComparison.Ordinal) && v.Unit == "bool")
                Assert.True(_sim[v.Name] < 0.5, v.Name);
        }
    }

    [Fact]
    public void WingsFoldOnlyOnTheGroundAndTheRotodomeTurns()
    {
        _sim.Aircraft.PlaceOnGround(PackageHarness.Airport, Math.PI / 2);
        _sim["controls.wing_fold"] = 1;
        _sim.Run(30);
        output.WriteLine($"fold {_sim["surfaces.wing_fold.deg"]:0.0}°, rotodome {_sim["radar.rotodome_rpm"]:0.0} rpm");
        Assert.Equal(113.39, _sim["surfaces.wing_fold.deg"], 1);
        Assert.InRange(_sim["radar.rotodome_rpm"], 5, 6);         // 5–6 rpm [pub]
        _sim["controls.wing_fold"] = 0;
        _sim.Run(30);
        Assert.Equal(0, _sim["surfaces.wing_fold.deg"], 3);

        var trim = _sim.Trim(1000, TrimSpeed.Kcas(200));
        Assert.True(trim.Converged, trim.Message);
        _sim["controls.wing_fold"] = 1;
        _sim["controls.tailhook"] = 1;
        _sim.Run(5, () => _sim.HoldPitch(_sim["attitude.pitch_deg"]));
        Assert.Equal(0, _sim["surfaces.wing_fold.deg"], 3);       // no folding in flight
        Assert.Equal(65, _sim["gear.tailhook.deg"], 1);
    }

    [Fact]
    public void TakeoffRun()
    {
        _sim.Aircraft.PlaceOnGround(PackageHarness.Airport, Math.PI / 2);
        _sim.ApplyStartState("runway");
        _sim.Aircraft.FlightModel.Mass.SetGrossMass(23000);
        _sim.Run(3);
        _sim["controls.parking_brake"] = 0;
        _sim.Throttle = 1;
        double start = _sim.DistanceFromOrigin, t = 0, liftoff = -1, liftoffIas = 0, rotateAt = -1;
        while (t < 90)
        {
            _sim.Run(0.05, () =>
            {
                if (rotateAt >= 0)
                    _sim.Rotate(Math.Min(10.0, 3 * (t - rotateAt)));
            });
            t += 0.05;
            if (rotateAt < 0 && _sim.IasKt >= 95)                  // V_R [est]
                rotateAt = t;
            if (_sim["gear.main.L.wow"] < 0.5 && _sim["gear.main.R.wow"] < 0.5)
            {
                liftoff = _sim.DistanceFromOrigin - start;
                liftoffIas = _sim.IasKt;
                break;
            }
        }
        output.WriteLine($"liftoff at {liftoff:0} m / {liftoffIas:0} KIAS after {t:0.0} s; TQ {_sim["engines.1.torque_pct"]:0}% thrust/eng {_sim["engines.1.thrust_n"] / 1000:0.0} kN; tail {_sim["damage.tail"]}");
        // FAS: minimum take-off run 564 m (weight not stated; a mid weight is used) ±30 %.
        Assert.InRange(liftoff, 564 * 0.7, 564 * 1.3);
        Assert.Equal(0.0, _sim["damage.tail"]);
    }

    [Fact]
    public void CruiseAt300Knots()
    {
        _sim.ApplyStartState("cruise");
        var trim = _sim.Trim(7620, TrimSpeed.Tas(300 * Units.KnotsToMps), mass: 23500);
        output.WriteLine(trim.ToString());
        Assert.True(trim.Converged, trim.Message);
        _sim.Run(60, () => _sim.HoldAltitudeAndSpeed(7620, 205));
        double ff = _sim["engines.1.ff_kgph"] + _sim["engines.2.ff_kgph"];
        output.WriteLine($"FL250 {_sim.TasKt:0} KTAS: α {_sim["airdata.alpha_deg"]:0.0}° SHP {_sim["engines.1.shp"]:0} TQ {_sim["engines.1.torque_pct"]:0}% TIT {_sim["engines.1.tit_c"]:0} " +
                         $"η {_sim["engines.1.prop_efficiency"]:0.00} fuel {ff:0} kg/h trim {_sim["controls.stab_trim"]:0.0}°");
        Assert.InRange(_sim.TasKt, 290, 310);
        Assert.InRange(trim.Throttle, 0.2, 0.9);
        Assert.InRange(_sim["attitude.pitch_deg"], -1, 5);
    }

    [Fact]
    public void MaximumLevelSpeed()
    {
        // E-2D ≈ 350 kt [Northrop Grumman]; E-2C+ 338 kt [FAS]. Altitude not published: 15 000 ft assumed.
        double lo = 280, hi = 420;
        for (int i = 0; i < 6; i++)
        {
            double mid = 0.5 * (lo + hi);
            var trim = _sim.Trim(4572, TrimSpeed.Tas(mid * Units.KnotsToMps), mass: 23000);
            if (trim.Converged && trim.Throttle < 0.999) lo = mid; else hi = mid;
        }
        output.WriteLine($"maximum level speed ≈ {lo:0}–{hi:0} KTAS");
        Assert.InRange(0.5 * (lo + hi), 338 * 0.95, 350 * 1.05);
    }

    [Fact]
    public void CarrierApproachIsStable()
    {
        // On-speed approach: 103 kt [FAS] at a light landing weight; here 110 KCAS at 20 t, land flaps, gear and hook down.
        _sim.ApplyStartState("approach");
        _sim["controls.gear.lever"] = 1;
        var trim = _sim.Trim(300, TrimSpeed.Kcas(110), -3 * Math.PI / 180, gearDown: true, mass: LandingMass);
        output.WriteLine(trim.ToString());
        Assert.True(trim.Converged, trim.Message);
        _sim.Run(20, () => _sim.HoldWingsLevel());
        output.WriteLine($"after 20 s hands-off: IAS {_sim.IasKt:0} α {_sim["airdata.alpha_deg"]:0.0}° VS {_sim["airdata.vs_fpm"]:0} fpm TQ {_sim["engines.1.torque_pct"]:0}%");
        Assert.InRange(trim.AlphaRad * 180 / Math.PI, 0, 11);
        Assert.InRange(trim.PitchRad * 180 / Math.PI, -3.5, 8);     // never nose-gear first on the 3° path
        Assert.InRange(_sim.IasKt, 100, 120);
    }

    [Theory]
    // Landing configuration, flight idle: FAS gives 75 kt, apparently power-on (C_L ≈ 2.9 at any plausible landing
    // weight); power off at the landing weight the minimum speed must stay well below the approach speed: ≤ 110 / 1.15.
    [InlineData(2, 75, 96)]
    [InlineData(0, 85, 110)]   // clean [est: C_L,max ≈ 1.4–1.6 at 20 t]
    public void StallSpeeds(int flapLever, double minKt, double maxKt)
    {
        _sim["controls.flaps.lever"] = flapLever;
        _sim["controls.gear.lever"] = flapLever > 0 ? 1 : 0;
        var trim = _sim.Trim(1500, TrimSpeed.Kcas(maxKt * 1.3), gearDown: flapLever > 0, mass: LandingMass);
        Assert.True(trim.Converged, trim.Message);
        _sim.Run(20, () => _sim.HoldAltitudeAndSpeed(1500, maxKt * 1.3));
        _sim.Throttle = 0;
        double minIas = double.MaxValue, shaker = double.NaN, alphaAtMin = 0;
        for (int i = 0; i < 1500; i++)
        {
            _sim.Run(0.1, () => _sim.HoldAltitudeAndSpeed(1500, 0, maxPitchDeg: 25, autoThrottle: false));
            if (_sim["airdata.altitude_msl_m"] < 1500 - 60)
                break;
            if (_sim.IasKt < minIas)
            {
                minIas = _sim.IasKt;
                alphaAtMin = _sim["airdata.alpha_deg"];
            }
            if (double.IsNaN(shaker) && _sim["warnings.stall"] >= 0.5)
                shaker = _sim.IasKt;
        }
        output.WriteLine($"flaps lever {flapLever}: minimum level IAS {minIas:0} kt at α {alphaAtMin:0.0}°, warning at {shaker:0} kt");
        Assert.InRange(minIas, minKt, maxKt);
        Assert.InRange(shaker - minIas, Math.Max(5, 0.05 * minIas), 0.15 * minIas);
    }

    [Fact]
    public void EngineFailureIsControllableAboveVmca()
    {
        // Left engine feathered, right at take-off power, take-off flaps: rudder holds the heading at 130 KIAS.
        _sim["controls.flaps.lever"] = 1;
        var trim = _sim.Trim(600, TrimSpeed.Kcas(130), mass: 23000);
        Assert.True(trim.Converged, trim.Message);
        double h0 = _sim["attitude.heading_deg"];
        _sim["controls.engine.1.condition"] = 0;
        _sim["controls.throttle.2"] = 1;
        _sim.Run(25, () =>
        {
            double e = _sim["attitude.heading_deg"] - h0;
            _sim["controls.yaw"] = Math.Clamp(-0.15 * e - 0.4 * _sim["motion.r_dps"], -1, 1);
            _sim["controls.roll"] = Math.Clamp(0.05 * (3 - _sim["attitude.roll_deg"]) - 0.08 * _sim["motion.p_dps"], -1, 1);
            _sim["controls.pitch"] = Math.Clamp(-0.15 * _sim["motion.q_dps"] + 0.004 * (_sim.IasKt - 130), -1, 1);
        });
        double drift = _sim["attitude.heading_deg"] - h0;
        output.WriteLine($"engine 1 out at {_sim.IasKt:0} KIAS: pedal {_sim["controls.yaw"]:0.00}, rudder {_sim["surfaces.rudder.deg"]:0.0}°, bank {_sim["attitude.roll_deg"]:0.0}°, drift {drift:0.0}°");
        Assert.InRange(Math.Abs(drift), 0, 5);
        Assert.InRange(_sim["controls.yaw"], 0.05, 0.95);
    }
}
