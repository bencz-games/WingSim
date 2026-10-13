using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Flight-test style validation of the P-3C Orion package against published figures: Jane's / P-3 Orion Research
/// Group (p3orion.nl) performance — take-off run 1 292 m at maximum take-off weight, maximum level speed 411 KTAS at
/// 15 000 ft, economical cruise 328 KTAS at FL250, maximum climb 1 950 ft/min at 1 500 ft, stall 133 kt clean /
/// 112 kt flaps down — and the NATOPS flap and approach speeds. Single-engine handling (VMCA) sanity.
/// </summary>
public sealed class P3CFlightTests(ITestOutputHelper output) : IDisposable
{
    private readonly PackageHarness _sim = new("p3c");

    public void Dispose() => _sim.Dispose();

    private const double DesignLandingMass = 47120;   // 103 880 lb [NATOPS]
    private const double NormalTakeoffMass = 61235;   // 135 000 lb [NATOPS]
    private const double MaxTakeoffMass = 64410;      // 142 000 lb [Jane's]

    [Fact]
    public void SitsOnItsGearAtTheStaticAttitude()
    {
        _sim["controls.parking_brake"] = 1;
        _sim.Aircraft.PlaceOnGround(PackageHarness.Airport, Math.PI / 2);
        _sim.Run(5);
        foreach (var v in _sim.Aircraft.Instance.Variables.Variables)
        {
            if (v.Name.StartsWith("damage.", StringComparison.Ordinal) && _sim[v.Name] > 0.5)
                output.WriteLine($"{v.Name} = {_sim[v.Name]}");
        }
        output.WriteLine($"nose strut {_sim["gear.nose.strut_m"]:0.000} wow {_sim["gear.nose.wow"]} gear.position {_sim["gear.position"]}");
        double pitch = _sim["attitude.pitch_deg"];
        output.WriteLine($"pitch {pitch:0.00}°, nose load {_sim["gear.nose.load_n"] / 1000:0.0} kN, mains {_sim["gear.main.L.load_n"] / 1000:0.0}/{_sim["gear.main.R.load_n"] / 1000:0.0} kN, " +
                         $"strut {_sim["gear.main.L.strut_m"]:0.000} m, mass {_sim["mass.total_kg"]:0}, ground speed {_sim["gear.ground_speed_mps"]:0.000}");
        Assert.InRange(pitch, -1.8, 0.5);                    // published static attitude 0.81° nose down (NASA P-3B handbook)
        Assert.InRange(_sim["gear.nose.load_n"] / (_sim["mass.total_kg"] * 9.81), 0.04, 0.15);
        Assert.InRange(Math.Abs(_sim["gear.ground_speed_mps"]), 0, 0.05);
        Assert.Equal(0.0, _sim["damage.crashed"]);
    }

    [Fact]
    public void TakeoffRunAtMaximumTakeoffWeight()
    {
        _sim.Aircraft.PlaceOnGround(PackageHarness.Airport, Math.PI / 2);
        // Full fuel plus stores up to the 142 000 lb maximum take-off weight (maximum expendable load 20 000 lb).
        _sim["payload.mission.kg"] = MaxTakeoffMass - 27890 - 1200 - 28355;
        _sim.Run(PackageHarness.Dt);
        _sim.Aircraft.FlightModel.Mass.SetGrossMass(MaxTakeoffMass);
        _sim.ApplyStartState("runway");
        _sim.Run(3);
        foreach (var v in _sim.Aircraft.Instance.Variables.Variables)
        {
            if (v.Name.StartsWith("damage.", StringComparison.Ordinal) && _sim[v.Name] > 0.5)
                output.WriteLine($"{v.Name} = {_sim[v.Name]}");
        }
        output.WriteLine($"mass {_sim["mass.total_kg"]:0} state {_sim["engines.1.state"]} rpm {_sim["engines.1.rpm_pct"]:0}");
        _sim["controls.parking_brake"] = 0;
        _sim.Throttle = 1;
        double start = _sim.DistanceFromOrigin, t = 0, liftoff = -1, liftoffIas = 0, rotateAt = -1, fiftyFeet = -1;
        double ground = _sim["airdata.altitude_msl_m"];
        while (t < 120)
        {
            _sim.Run(0.05, () =>
            {
                if (rotateAt >= 0)
                    _sim.Rotate(Math.Min(9.0, 2.5 * (t - rotateAt)));
            });
            t += 0.05;
            // NATOPS: rotate at 115 KIAS below 108 000 lb; scaled with √W to 142 000 lb: 132 KIAS.
            if (rotateAt < 0 && _sim.IasKt >= 115 * Math.Sqrt(142.0 / 108.0))
                rotateAt = t;
            bool airborne = _sim["gear.main.L.wow"] < 0.5 && _sim["gear.main.R.wow"] < 0.5;
            if (airborne && liftoff < 0)
            {
                liftoff = _sim.DistanceFromOrigin - start;
                liftoffIas = _sim.IasKt;
            }
            if (liftoff > 0 && fiftyFeet < 0 && _sim["airdata.altitude_msl_m"] - ground > 15.24 + 3.4)
                fiftyFeet = _sim.DistanceFromOrigin - start;
            if (fiftyFeet > 0)
                break;
        }
        output.WriteLine($"rotate after {rotateAt:0.0} s, liftoff at {liftoff:0} m / {liftoffIas:0} KIAS, 50 ft at {fiftyFeet:0} m; " +
                         $"TQ {_sim["engines.1.torque_pct"]:0}% TIT {_sim["engines.1.tit_c"]:0} thrust/eng {_sim["engines.1.thrust_n"] / 1000:0.0} kN; tail {_sim["damage.tail"]}");
        Assert.InRange(liftoff, 1292 * 0.85, 1292 * 1.15);    // 4 240 ft take-off run at MTOW
        Assert.InRange(fiftyFeet, 1673 * 0.85, 1673 * 1.15);  // 5 490 ft to 50 ft
        Assert.Equal(0.0, _sim["damage.tail"]);
    }

    [Fact]
    public void EconomicalCruiseAtFL250()
    {
        // 328 KTAS at 25 000 ft [p3orion.nl]; "cruise power ≈ 2 × gross weight in thousands of lb" SHP per engine
        // [NATOPS gouge] → ≈2 200 SHP at 110 000 lb.
        _sim.ApplyStartState("cruise");
        var trim = _sim.Trim(7620, TrimSpeed.Tas(328 * Units.KnotsToMps), mass: 49895);
        output.WriteLine(trim.ToString());
        Assert.True(trim.Converged, trim.Message);
        _sim.Run(60, () => _sim.HoldAltitudeAndSpeed(7620, 224));
        double shp = _sim["engines.1.shp"], ff = 0;
        for (int n = 1; n <= 4; n++) ff += _sim[$"engines.{n}.ff_kgph"];
        output.WriteLine($"FL250 {_sim.TasKt:0} KTAS: α {_sim["airdata.alpha_deg"]:0.0}° pitch {_sim["attitude.pitch_deg"]:0.0}° SHP {shp:0} TQ {_sim["engines.1.torque_pct"]:0}% " +
                         $"TIT {_sim["engines.1.tit_c"]:0} °C β {_sim["engines.1.blade_angle_deg"]:0.0}° η {_sim["engines.1.prop_efficiency"]:0.00} fuel {ff:0} kg/h, trim {_sim["controls.stab_trim"]:0.0}°");
        Assert.InRange(_sim.TasKt, 318, 338);
        Assert.InRange(shp, 2200 * 0.75, 2200 * 1.3);
        Assert.InRange(_sim["attitude.pitch_deg"], -1, 4);
        Assert.InRange(_sim["engines.1.tit_c"], 750, 1010);  // below the normal rated (continuous) TIT
    }

    [Fact]
    public void MaximumLevelSpeedAt15000Feet()
    {
        // 411 KTAS clean at 15 000 ft, 105 000 lb [Jane's].
        double lo = 330, hi = 470;
        for (int i = 0; i < 6; i++)
        {
            double mid = 0.5 * (lo + hi);
            var trim = _sim.Trim(4572, TrimSpeed.Tas(mid * Units.KnotsToMps), mass: 47630);
            bool ok = trim.Converged && trim.Throttle < 0.999;
            output.WriteLine($"{mid:0} KTAS: {trim}");
            if (ok) lo = mid; else hi = mid;
        }
        output.WriteLine($"maximum level speed ≈ {lo:0}–{hi:0} KTAS");
        Assert.InRange(0.5 * (lo + hi), 411 * 0.95, 411 * 1.05);
    }

    [Fact]
    public void ClimbRateAt1500Feet()
    {
        // 1 950 ft/min at 1 500 ft [p3orion.nl], four engines at maximum continuous, best-climb speed ≈ 190 KIAS [est].
        var trim = _sim.Trim(457, TrimSpeed.Kcas(190), mass: 52000);
        Assert.True(trim.Converged, trim.Message);
        _sim.Throttle = 0.85;
        double vs = 0;
        int n = 0;
        _sim.Run(30, () =>
        {
            _sim.HoldPitch(_sim["attitude.pitch_deg"] + Math.Clamp((_sim.IasKt - 190) * 0.05, -1, 1) * PackageHarness.Dt * 60);
            vs += _sim["airdata.vs_fpm"];
            n++;
        });
        double rate = vs / n;
        output.WriteLine($"climb {rate:0} ft/min at {_sim.IasKt:0} KIAS, TIT {_sim["engines.1.tit_c"]:0} °C TQ {_sim["engines.1.torque_pct"]:0}%");
        Assert.InRange(rate, 1950 * 0.75, 1950 * 1.3);
    }

    [Fact]
    public void ApproachWithLandFlapsIsNoseUpEnough()
    {
        // 10 NM final at 140 KCAS (1.35 Vs + 5, NATOPS), land flaps, gear down, 3° path, at the design landing weight.
        _sim.ApplyStartState("approach");
        _sim["controls.gear.lever"] = 1;
        var trim = _sim.Trim(900, TrimSpeed.Kcas(140), -3 * Math.PI / 180, gearDown: true, mass: DesignLandingMass);
        output.WriteLine(trim.ToString());
        Assert.True(trim.Converged, trim.Message);
        _sim.Run(20, () => _sim.HoldWingsLevel());
        output.WriteLine($"hands-off 20 s: IAS {_sim.IasKt:0} pitch {_sim["attitude.pitch_deg"]:0.0}° VS {_sim["airdata.vs_fpm"]:0} TQ {_sim["engines.1.torque_pct"]:0}%");
        Assert.InRange(trim.PitchRad * 180 / Math.PI, -3.5, 6);   // main gear first at the flare
        Assert.InRange(_sim.IasKt, 130, 150);
        Assert.InRange(_sim["engines.1.torque_pct"], 5, 60);
    }

    [Theory]
    // Jane's: stall 133 kt flaps up, 112 kt flaps down; the weight is not given — at the design landing weight these
    // need C_L,max ≈ 1.34 / 1.88, plausible for the NACA 0014-0012 wing, so that weight is assumed. ±6 %.
    [InlineData(0, 133)]
    [InlineData(3, 112)]
    public void StallSpeeds(int flapLever, double knots)
    {
        _sim["controls.flaps.lever"] = flapLever;
        _sim["controls.gear.lever"] = flapLever > 0 ? 1 : 0;
        var trim = _sim.Trim(1500, TrimSpeed.Kcas(knots * 1.35), gearDown: flapLever > 0, mass: DesignLandingMass);
        Assert.True(trim.Converged, trim.Message);
        _sim.Run(20, () => _sim.HoldAltitudeAndSpeed(1500, knots * 1.35));
        // Flight idle and hold altitude: the speed bleeds off until the wing can no longer support the aircraft.
        _sim.Throttle = 0;
        double minIas = double.MaxValue, maxAlpha = 0, shaker = double.NaN, alphaAtMin = 0;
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
            maxAlpha = Math.Max(maxAlpha, _sim["airdata.alpha_deg"]);
            if (double.IsNaN(shaker) && _sim["warnings.stall"] >= 0.5)
                shaker = _sim.IasKt;
        }
        output.WriteLine($"flaps lever {flapLever}: minimum level IAS {minIas:0} kt (published {knots}) at α {alphaAtMin:0.0}°, max α {maxAlpha:0.0}°, shaker at {shaker:0} kt, " +
                         $"CL {_sim["aero.wing.cl"]:0.00}, mass {_sim["mass.total_kg"]:0}");
        Assert.InRange(minIas, knots * 0.94, knots * 1.06);
        Assert.InRange(shaker - minIas, Math.Max(5, 0.05 * minIas), 0.15 * minIas);
    }

    /// <summary>
    /// Single-engine handling (VMCA) sanity: outboard engine 1 feathered, the other three at take-off power, take-off
    /// flaps. Above the minimum control speed the rudder and ≤ 5° of bank into the live engines hold the heading
    /// (FAR 25.149); the pedal it takes grows as the speed falls, and well below it full rudder no longer suffices.
    /// </summary>
    [Fact]
    public void OutboardEngineFailureIsControllableAboveVmca()
    {
        double rudderAt160 = EngineOutRudder(160, out double heading160);
        double rudderAt130 = EngineOutRudder(130, out double heading130);
        output.WriteLine($"engine 1 out: pedal {rudderAt160:0.00} at 160 KIAS (heading drift {heading160:0.0}°), {rudderAt130:0.00} at 130 KIAS (drift {heading130:0.0}°)");
        Assert.InRange(rudderAt160, 0.1, 0.8);
        Assert.InRange(Math.Abs(heading160), 0, 5);
        Assert.True(rudderAt130 > rudderAt160, "less speed, more rudder");
    }

    private double EngineOutRudder(double kias, out double headingDrift)
    {
        using var sim = new PackageHarness("p3c");
        sim["controls.flaps.lever"] = 2;
        var trim = sim.Trim(600, TrimSpeed.Kcas(kias), mass: 55000);
        Assert.True(trim.Converged, trim.Message);
        double h0 = sim["attitude.heading_deg"];
        sim["controls.engine.1.condition"] = 0;          // FEATHER
        for (int n = 2; n <= 4; n++)
            sim[$"controls.throttle.{n}"] = 1;
        double pedal = 0;
        int samples = 0;
        sim.Run(25, () =>
        {
            double e = sim["attitude.heading_deg"] - h0;
            sim["controls.yaw"] = Math.Clamp(-0.15 * e - 0.4 * sim["motion.r_dps"], -1, 1);
            sim["controls.roll"] = Math.Clamp(0.05 * (3 - sim["attitude.roll_deg"]) - 0.08 * sim["motion.p_dps"], -1, 1);
            double speedError = sim.IasKt - kias;
            double pitch = sim["attitude.pitch_deg"] + Math.Clamp(0.05 * speedError, -0.5, 0.5);
            double err = pitch - sim["attitude.pitch_deg"];
            sim["controls.pitch"] = Math.Clamp(0.08 * err - 0.15 * sim["motion.q_dps"], -1, 1);
        });
        sim.Run(5, () =>
        {
            double e = sim["attitude.heading_deg"] - h0;
            sim["controls.yaw"] = Math.Clamp(-0.15 * e - 0.4 * sim["motion.r_dps"], -1, 1);
            sim["controls.roll"] = Math.Clamp(0.05 * (3 - sim["attitude.roll_deg"]) - 0.08 * sim["motion.p_dps"], -1, 1);
            sim["controls.pitch"] = Math.Clamp(-0.15 * sim["motion.q_dps"] + 0.004 * (sim.IasKt - kias), -1, 1);
            pedal += sim["controls.yaw"];
            samples++;
        });
        headingDrift = sim["attitude.heading_deg"] - h0;
        output.WriteLine($"{kias} KIAS: feathered {sim["engines.1.prop_feathered"]}, IAS {sim.IasKt:0}, bank {sim["attitude.roll_deg"]:0.0}°, β {sim["airdata.beta_deg"]:0.0}°, rudder {sim["surfaces.rudder.deg"]:0.0}°");
        return pedal / samples;
    }
}
