using WingSim.Core.Geodesy;
using WingSim.Core.Units;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Flight-test style validation of the 737 MAX 8 against published / typical airline figures.
/// Each test flies the aircraft with the harness autopilot exactly as a test pilot would.
/// </summary>
public sealed class B737FlightTests(ITestOutputHelper output) : IDisposable
{
    private readonly SimHarness _sim = new();

    public void Dispose() => _sim.Dispose();

    [Fact]
    public void TakeoffFlaps5()
    {
        _sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        _sim["controls.flaps.lever"] = 3;
        _sim["controls.parking_brake"] = 1;
        _sim.Run(20); // flaps UP→5 take ~15 s
        _sim["controls.parking_brake"] = 0;
        _sim["controls.throttle.1"] = _sim["controls.throttle.2"] = 0.97;
        double start = _sim.DistanceFromOrigin, t = 0, vrDistance = -1, liftoffDistance = -1, liftoffIas = 0, vrTime = 0, liftoffPitch = 0;
        bool rotating = false;
        while (t < 90)
        {
            _sim.Run(0.1, () =>
            {
                if (rotating)
                    _sim.Rotate(Math.Min(15.0, 2.5 * (t - vrTime)));  // 2–3°/s rotation towards 15° (FCTM)
            });
            t += 0.1;
            double ias = _sim["airdata.ias_kt"];
            if (!rotating && ias >= 145)
            {
                rotating = true;
                vrDistance = _sim.DistanceFromOrigin - start;
                vrTime = t;
            }
            bool airborne = _sim["gear.main.L.wow"] < 0.5 && _sim["gear.main.R.wow"] < 0.5;
            if (rotating && airborne && liftoffDistance < 0)
            {
                liftoffDistance = _sim.DistanceFromOrigin - start;
                liftoffIas = ias;
                liftoffPitch = _sim["attitude.pitch_deg"];
            }
            if (liftoffDistance > 0 && t > vrTime + 8)
                break;
        }
        output.WriteLine($"VR at {vrDistance:0} m after {vrTime:0.0} s; liftoff at {liftoffDistance:0} m, {liftoffIas:0} kt, pitch {liftoffPitch:0.0}°; " +
                         $"N1 {_sim["engines.1.n1_pct"]:0.0}%  thrust {_sim["engines.1.thrust_n"] / 1000:0.0} kN; pitch {_sim["attitude.pitch_deg"]:0.0}°, " +
                         $"VS {_sim["airdata.vs_fpm"]:0} fpm, tail strike {_sim["damage.tail"]}");
        // 737 MAX 8 at ~67 t, flaps 5, near-max thrust: FAR TOD ≈ 1.6 km incl. 15 % margin and the airborne
        // segment, i.e. a ground roll of roughly 1.0–1.1 km.
        Assert.InRange(vrDistance, 800, 1300);
        Assert.InRange(liftoffDistance, 900, 1500);
        Assert.Equal(0.0, _sim["damage.tail"]);
        Assert.InRange(liftoffIas, 145, 162);         // VR + ~5–15 kt
        Assert.InRange(_sim["attitude.heading_deg"], 89.0, 91.0); // stays on the centre line without rudder input
        Assert.True(_sim["airdata.vs_fpm"] > 500, "should be climbing after liftoff");
    }

    /// <summary>
    /// FCTM take-off: flaps 5, ~67 t, rotation at 2–3°/s from VR ≈ 145 kt. The 737-800/MAX 8 lifts off at
    /// ~8.0° (FCTM liftoff attitude table, doc 02 §3.8) with tail clearance (tail strike at 11°).
    /// Liftoff = both main gears unloaded and the aircraft climbing (the oleos extend before the wheels
    /// actually leave the runway).
    /// </summary>
    [Fact]
    public void TakeoffLiftoffAttitudeMatchesFctm()
    {
        _sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        _sim["controls.flaps.lever"] = 3;
        _sim["controls.parking_brake"] = 1;
        _sim.Run(20);
        _sim["controls.parking_brake"] = 0;
        _sim["controls.throttle.1"] = _sim["controls.throttle.2"] = 0.97;
        double t = 0, vrTime = -1, liftoffPitch = double.NaN, liftoffIas = 0, maxPitchOnGround = 0;
        while (t < 80)
        {
            _sim.Run(0.05, () =>
            {
                if (vrTime >= 0)
                    _sim.Rotate(Math.Min(15.0, 2.75 * (t - vrTime)));
            });
            t += 0.05;
            if (vrTime < 0 && _sim["airdata.ias_kt"] >= 145)
                vrTime = t;
            bool unloaded = _sim["gear.main.L.wow"] < 0.5 && _sim["gear.main.R.wow"] < 0.5;
            if (!unloaded)
                maxPitchOnGround = Math.Max(maxPitchOnGround, _sim["attitude.pitch_deg"]);
            if (vrTime >= 0 && unloaded && double.IsNaN(liftoffPitch) && _sim["airdata.vs_fpm"] > 100)
            {
                liftoffPitch = _sim["attitude.pitch_deg"];
                liftoffIas = _sim["airdata.ias_kt"];
            }
            if (!double.IsNaN(liftoffPitch) && t > vrTime + 10)
                break;
        }
        output.WriteLine($"VR at {vrTime:0.0} s; liftoff {liftoffIas:0} kt at pitch {liftoffPitch:0.0}° (max on ground {maxPitchOnGround:0.0}°); " +
                         $"tail strike {_sim["damage.tail"]}");
        Assert.InRange(liftoffPitch, 7.0, 9.0);   // FCTM flaps 5: 8.0° ± 1
        // FCTM: V_LOF ≈ 150–153 kt; with full (undrated) thrust at this weight the 3 s rotation adds ~5 kt.
        Assert.InRange(liftoffIas, 148, 162);
        Assert.True(maxPitchOnGround < 11.0, "tail strike attitude reached on the ground");
        Assert.Equal(0.0, _sim["damage.tail"]);
    }

    [Fact]
    public void CruiseFL350Mach078()
    {
        var position = SimHarness.Airport with { Height = 10668 };
        _sim.Aircraft.PlaceInAir(position, Math.PI / 2, 231.3, 2.0 * Math.PI / 180, 85);
        _sim["controls.stab_trim"] = 4.5;
        double alt = 10668, alphaSum = 0, n1Sum = 0, ffSum = 0, machSum = 0;
        int samples = 0;
        _sim.Run(240, () => _sim.HoldAltitudeAndSpeed(alt, 264.7));
        _sim.Run(60, () =>
        {
            _sim.HoldAltitudeAndSpeed(alt, 264.7);
            alphaSum += _sim["airdata.alpha_deg"];
            n1Sum += _sim["engines.1.n1_pct"];
            ffSum += _sim["engines.1.ff_kgph"] + _sim["engines.2.ff_kgph"];
            machSum += _sim["airdata.mach"];
            samples++;
        });
        double alpha = alphaSum / samples, n1 = n1Sum / samples, ff = ffSum / samples, mach = machSum / samples;
        output.WriteLine($"FL350 M{mach:0.000}: alpha {alpha:0.00}°  N1 {n1:0.0}%  fuel {ff:0} kg/h  " +
                         $"thrust/eng {_sim["engines.1.thrust_n"] / 1000:0.0} kN  trim {_sim["controls.stab_trim"]:0.0}u  " +
                         $"column {_sim["controls.pitch"]:0.000}  alt err {(_sim["airdata.altitude_msl_m"] - alt) * Units.MetersToFeet:0} ft  " +
                         $"mass {_sim["mass.total_kg"]:0}  wing CL {_sim["aero.wing.cl"]:0.000}");
        Assert.InRange(mach, 0.77, 0.79);
        Assert.InRange(alpha, 2.5, 3.0);  // QRH pitch at FL350 ≈ 2.5–3.0° (doc 02 §3.8)
        Assert.InRange(n1, 76, 92);
        Assert.InRange(ff, 2000, 2300);   // 737 MAX 8 typical cruise at ~67 t (doc 02 §3.8)
    }

    [Theory]
    // Targets at 66.7 t from doc 02 §3.7 (VSR UP ≈ 157–160, F5 ≈ 129, F30 ≈ 117, F40 ≈ 113 kt), ±3–4 kt.
    [InlineData(0, 154, 163)]   // clean
    [InlineData(3, 125, 134)]   // flaps 5
    [InlineData(7, 113, 121)]   // flaps 30
    [InlineData(8, 109, 117)]   // flaps 40
    public void StallSpeed(int flapLever, double minKt, double maxKt)
    {
        var position = SimHarness.Airport with { Height = 1500 };
        _sim.Aircraft.PlaceInAir(position, Math.PI / 2, 95, 4 * Math.PI / 180, 60);
        _sim["controls.stab_trim"] = 6;
        _sim["controls.flaps.lever"] = flapLever;
        if (flapLever > 0)
            _sim["controls.gear.lever"] = 1;
        _sim.Run(60, () => _sim.HoldAltitudeAndSpeed(1500, flapLever > 0 ? 160 : 210));
        // Idle and hold altitude: the speed bleeds off until the wing can no longer support the aircraft.
        double minIas = double.MaxValue, maxAlpha = 0, shakerIas = double.NaN;
        _sim["controls.throttle.1"] = _sim["controls.throttle.2"] = 0;
        for (int i = 0; i < 1200; i++)
        {
            _sim.Run(0.1, () => _sim.HoldAltitudeAndSpeed(1500, 0, autoThrottle: false, maxPitchDeg: 25));
            double h = _sim["airdata.altitude_msl_m"];
            if (h < 1500 - 60)
                break;
            minIas = Math.Min(minIas, _sim["airdata.ias_kt"]);
            maxAlpha = Math.Max(maxAlpha, _sim["airdata.alpha_deg"]);
            if (double.IsNaN(shakerIas) && _sim["warnings.stall"] >= 0.5)
                shakerIas = _sim["airdata.ias_kt"];
        }
        output.WriteLine($"flaps lever {flapLever}: minimum level-flight IAS {minIas:0} kt, max alpha {maxAlpha:0.0}°, column {_sim["controls.pitch"]:0.00}, trim {_sim["controls.stab_trim"]:0.0}, " +
                         $"stalled strips {_sim["aero.wing.stalled"]:0.00}, mass {_sim["mass.total_kg"]:0}");
        Assert.InRange(minIas, minKt, maxKt);
        // FAR 25.207: the stall warning starts at least 5 kt or 5 % (whichever is greater) above the stall,
        // and not so early that it becomes a nuisance.
        output.WriteLine($"stick shaker at {shakerIas:0} kt ({shakerIas - minIas:0.0} kt margin)");
        Assert.InRange(shakerIas - minIas, Math.Max(5, 0.05 * minIas), 0.15 * minIas);
    }
}
