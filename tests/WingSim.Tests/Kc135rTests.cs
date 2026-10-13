using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Validation of the KC-135R package against published and estimated performance (sources in
/// data/aircraft/kc135r/README.md): ground equilibrium, cruise trim at FL300 M0.78, clean and flapped stall
/// speeds, a take-off at a typical tanker weight, and the package systems (flaps, outboard aileron lockout,
/// boom).
/// </summary>
public sealed class Kc135rTests(ITestOutputHelper output) : IDisposable
{
    private readonly Boeing707FamilyHarness _sim = new("kc135r");

    public void Dispose() => _sim.Dispose();

    private static readonly Core.Geodesy.GeodeticPosition Airport = Boeing707FamilyHarness.Airport;

    [Fact]
    public void PackageLoads()
    {
        Assert.Equal("kc135r", _sim.Aircraft.Package.Id);
        var cockpit = _sim.Aircraft.Package.Manifest.Cockpit;
        Assert.NotNull(cockpit);
        Assert.Equal(4, cockpit.Engines);
        Assert.Equal(5, cockpit.FlapDetents!.Count);
        Assert.True(_sim.Aircraft.Instance.Variables.IsFrozen);
    }

    [Fact]
    public void ParksInStaticEquilibrium()
    {
        _sim.Aircraft.PlaceOnGround(Airport, Math.PI / 2);
        _sim["controls.parking_brake"] = 1;
        _sim.Run(6);
        double nose = _sim["gear.nose.load_n"], left = _sim["gear.main.L.load_n"], right = _sim["gear.main.R.load_n"];
        double total = nose + left + right;
        double weight = _sim["mass.total_kg"] * 9.80665;
        output.WriteLine($"mass {_sim["mass.total_kg"]:0} kg  cg {_sim["mass.cg_x_m"]:0.00}  loads N/L/R {nose:0}/{left:0}/{right:0}  " +
                         $"compression N/L/R {_sim["gear.nose.compression_m"]:0.000}/{_sim["gear.main.L.compression_m"]:0.000}/{_sim["gear.main.R.compression_m"]:0.000}  " +
                         $"pitch {_sim["attitude.pitch_deg"]:0.00}°  wing tip {_sim["structure.wing.L.tip_deflection_m"]:0.000} m  " +
                         $"root moment {_sim["structure.wing.L.root_moment_nm"] / 1e6:0.00} MN·m ({_sim["structure.wing.L.root_moment_ratio"]:0.00} limit), " +
                         $"mode 1 {_sim["structure.wing.L.mode1_hz"]:0.00} Hz");
        Assert.Equal(0.0, _sim["damage.overstress"]);
        Assert.InRange(total / weight, 0.99, 1.01);
        Assert.InRange(nose / total, 0.04, 0.14);
        Assert.InRange(_sim["attitude.pitch_deg"], -1.0, 1.0);
        Assert.InRange(_sim.Aircraft.State.VelocityEcef.Length, 0, 0.02);
    }

    [Fact]
    public void CruiseTrimFL300Mach078()
    {
        var position = Airport with { Height = 30000 * Units.FeetToMeters };
        var trim = _sim.Aircraft.PlaceInAir(position, Math.PI / 2, TrimSpeed.FromMach(0.78));
        output.WriteLine($"trim: {trim}");
        Assert.True(trim.Converged, trim.ToString());
        double alt = position.Height, alphaSum = 0, n1Sum = 0, ffSum = 0, machSum = 0;
        int samples = 0;
        double ias = _sim["airdata.ias_kt"];
        _sim.Run(60, () => _sim.HoldAltitudeAndSpeed(alt, ias));
        _sim.Run(30, () =>
        {
            _sim.HoldAltitudeAndSpeed(alt, ias);
            alphaSum += _sim["airdata.alpha_deg"];
            n1Sum += _sim.MeanN1();
            ffSum += _sim.TotalFuelFlow();
            machSum += _sim["airdata.mach"];
            samples++;
        });
        double alpha = alphaSum / samples, n1 = n1Sum / samples, ff = ffSum / samples, mach = machSum / samples;
        output.WriteLine($"FL300 M{mach:0.000}: IAS {ias:0} kt  alpha {alpha:0.00}°  pitch {_sim["attitude.pitch_deg"]:0.00}°  N1 {n1:0.0}%  " +
                         $"fuel {ff:0} kg/h  thrust/eng {_sim["engines.1.thrust_n"] / 1000:0.0} kN  trim {_sim["controls.stab_trim"]:0.0}u  " +
                         $"mass {_sim["mass.total_kg"]:0}  wing CL {_sim["aero.wing.cl"]:0.000}  tip {_sim["structure.wing.L.tip_deflection_m"]:0.00} m");
        Assert.InRange(mach, 0.77, 0.79);
        Assert.InRange(alpha, 1.0, 4.0);
        Assert.InRange(n1, 75, 95);
        // KC-135R cruise burn at ~105 t: 3,600–5,000 kg/h (8,000–11,000 lb/h) [est, see README].
        Assert.InRange(ff, 3600, 5000);
    }

    [Theory]
    // Targets at 100 t [est, see README]: clean ~150 KIAS (validation target), flaps 20 ≈ 129, 30 ≈ 125,
    // 50 ≈ 118 KIAS.
    [InlineData(0, 143, 158)]
    [InlineData(1, 122, 136)]
    [InlineData(2, 118, 132)]
    [InlineData(4, 111, 125)]
    public void StallSpeed(int flapLever, double minKt, double maxKt)
    {
        var position = Airport with { Height = 1500 };
        var trim = _sim.Aircraft.PlaceInAir(position, Math.PI / 2, TrimSpeed.Kcas(flapLever > 0 ? 180 : 220), 0,
            gearDown: flapLever > 0, grossMassKg: 100000);
        Assert.True(trim.Converged, trim.ToString());
        _sim["controls.flaps.lever"] = flapLever;
        _sim.Run(70, () => _sim.HoldAltitudeAndSpeed(1500, flapLever > 0 ? 170 : 210));
        double minIas = double.MaxValue, maxAlpha = 0, alphaAtMin = 0, shakerIas = double.NaN;
        _sim.SetThrottles(0);
        for (int i = 0; i < 1200; i++)
        {
            _sim.Run(0.1, () => _sim.HoldAltitudeAndSpeed(1500, 0, autoThrottle: false, maxPitchDeg: 25));
            if (_sim["airdata.altitude_msl_m"] < 1500 - 60)
                break;
            if (_sim["airdata.ias_kt"] < minIas)
            {
                minIas = _sim["airdata.ias_kt"];
                alphaAtMin = _sim["airdata.alpha_deg"];
            }
            maxAlpha = Math.Max(maxAlpha, _sim["airdata.alpha_deg"]);
            if (double.IsNaN(shakerIas) && _sim["warnings.stall"] >= 0.5)
                shakerIas = _sim["airdata.ias_kt"];
        }
        output.WriteLine($"flaps lever {flapLever} ({_sim["surfaces.flap.L.deg"]:0}°): minimum IAS {minIas:0} kt at alpha {alphaAtMin:0.0}°, max alpha {maxAlpha:0.0}°, " +
                         $"stick shaker at {shakerIas:0} kt, mass {_sim["mass.total_kg"]:0}");
        Assert.InRange(minIas, minKt, maxKt);
        Assert.InRange(shakerIas - minIas, Math.Max(5, 0.05 * minIas), 0.15 * minIas);
    }

    [Fact]
    public void TakeoffFlaps20()
    {
        _sim.Aircraft.PlaceOnGround(Airport, Math.PI / 2);
        _sim.Aircraft.FlightModel.Mass.SetGrossMass(120000);
        _sim["controls.flaps.lever"] = 1;
        _sim["surfaces.flap.L.deg"] = _sim["surfaces.flap.R.deg"] = 20;
        _sim["controls.stab_trim"] = 7.0;
        _sim["controls.parking_brake"] = 1;
        _sim.Run(10);
        _sim["controls.parking_brake"] = 0;
        _sim.SetThrottles(1.0);
        double start = _sim.DistanceFromOrigin, t = 0, vr = 150, vrTime = -1, vrDistance = -1, liftoffDistance = -1, liftoffIas = 0,
            liftoffPitch = 0, maxPitchOnGround = 0;
        while (t < 120)
        {
            _sim.Run(0.05, () =>
            {
                if (vrTime >= 0)
                    _sim.Rotate(Math.Min(7.5, 1.5 * (t - vrTime)));
            });
            t += 0.05;
            double ias = _sim["airdata.ias_kt"];
            if (vrTime < 0 && ias >= vr)
            {
                vrTime = t;
                vrDistance = _sim.DistanceFromOrigin - start;
            }
            bool airborne = _sim["gear.main.L.wow"] < 0.5 && _sim["gear.main.R.wow"] < 0.5;
            if (!airborne)
                maxPitchOnGround = Math.Max(maxPitchOnGround, _sim["attitude.pitch_deg"]);
            if (vrTime >= 0 && airborne && liftoffDistance < 0 && _sim["airdata.vs_fpm"] > 100)
            {
                liftoffDistance = _sim.DistanceFromOrigin - start;
                liftoffIas = ias;
                liftoffPitch = _sim["attitude.pitch_deg"];
            }
            if (liftoffDistance > 0 && t > vrTime + 10)
                break;
        }
        output.WriteLine($"VR {vr} kt at {vrDistance:0} m ({vrTime:0.0} s); liftoff {liftoffIas:0} kt at {liftoffDistance:0} m, pitch {liftoffPitch:0.0}° " +
                         $"(max on ground {maxPitchOnGround:0.0}°); N1 {_sim.MeanN1():0.0}%, thrust/eng {_sim["engines.1.thrust_n"] / 1000:0.0} kN; " +
                         $"VS {_sim["airdata.vs_fpm"]:0} fpm; tail strike {_sim["damage.tail"]}");
        // KC-135R at 120 t, flaps 20, full thrust, sea level ISA: ground roll ≈ 1.4–2.0 km [est].
        Assert.InRange(vrDistance, 1000, 1900);
        Assert.InRange(liftoffDistance, 1200, 2300);
        Assert.InRange(liftoffIas, 150, 172);
        Assert.Equal(0.0, _sim["damage.tail"]);
        Assert.True(_sim["airdata.vs_fpm"] > 500, "should be climbing after liftoff");
    }

    /// <summary>
    /// Climb capability as specific excess power: accelerating in level flight at full thrust,
    /// Ps = V·(dV/dt)/g is the rate of climb available at that speed. USAF fact sheet: 4,900 ft/min
    /// (weight not stated); at 120 t, 5,000 ft, 250 KCAS the KC-135R should have 4,000–6,000 ft/min [est].
    /// </summary>
    [Fact]
    public void ClimbPerformance()
    {
        double h = 5000 * Units.FeetToMeters;
        var trim = _sim.Aircraft.PlaceInAir(Airport with { Height = h }, Math.PI / 2, TrimSpeed.Kcas(250), 0, gearDown: false, grossMassKg: 120000);
        Assert.True(trim.Converged, trim.ToString());
        _sim.SetThrottles(1.0);
        _sim.Run(10, () => _sim.HoldAltitudeAndSpeed(h, 0, autoThrottle: false));
        double v0 = _sim["airdata.tas_mps"];
        _sim.Run(4, () => _sim.HoldAltitudeAndSpeed(h, 0, autoThrottle: false));
        double v1 = _sim["airdata.tas_mps"];
        double ps = 0.5 * (v0 + v1) * (v1 - v0) / 4.0 / 9.80665 * 196.85; // ft/min
        output.WriteLine($"120 t, 5,000 ft, ~250 KCAS: N1 {_sim.MeanN1():0.0}%, thrust/eng {_sim["engines.1.thrust_n"] / 1000:0.0} kN, " +
                         $"specific excess power {ps:0} ft/min");
        Assert.InRange(ps, 4000, 6000);
    }

    [Fact]
    public void SystemsFlapsAileronLockoutAndBoom()
    {
        _sim.Aircraft.PlaceOnGround(Airport, Math.PI / 2);
        // Flaps 0 → 20 at ≈ 1°/s.
        _sim["controls.flaps.lever"] = 1;
        _sim.Run(10);
        Assert.InRange(_sim["surfaces.flap.L.deg"], 9.5, 10.5);
        _sim.Run(12);
        Assert.Equal(20.0, _sim["surfaces.flap.R.deg"], 6);

        // Outboard ailerons locked out with the flaps up, free with flaps down.
        _sim["controls.flaps.lever"] = 0;
        _sim.Run(25);
        _sim["controls.roll"] = 1;
        _sim.Run(4);
        Assert.Equal(0.0, _sim["surfaces.aileron.L.out.deg"], 3);
        Assert.True(_sim["surfaces.aileron.L.in.deg"] > 5);
        Assert.True(_sim["surfaces.spoiler.R2.deg"] > 30); // roll spoilers on the up-going (right) wing
        _sim["controls.roll"] = 0;

        // Boom on the ground: lowered by the hoist to the horizontal only, telescope works.
        Assert.Equal(1.0, _sim["boom.stowed"]);
        _sim["controls.boom.hoist"] = 0;
        _sim["controls.boom.telescope"] = 1;
        _sim["controls.boom.pitch"] = 1;
        _sim.Run(10);
        Assert.Equal(0.0, _sim["surfaces.boom.elevation_deg"], 6);
        Assert.Equal(5.8, _sim["surfaces.boom.extension_m"], 6);
        _sim["controls.boom.hoist"] = 1;
        _sim["controls.boom.telescope"] = 0;
        _sim.Run(10);
        Assert.Equal(1.0, _sim["boom.stowed"]);
    }

    [Fact]
    public void BoomFliesInsideTheContactEnvelope()
    {
        var position = Airport with { Height = 25000 * Units.FeetToMeters };
        Assert.True(_sim.Aircraft.PlaceInAir(position, Math.PI / 2, TrimSpeed.Kcas(275)).Converged);
        _sim["controls.boom.hoist"] = 0;
        _sim.Run(6);
        _sim["controls.boom.pitch"] = 1;
        _sim.Run(5);
        _sim["controls.boom.pitch"] = 0;
        _sim["controls.boom.telescope"] = 1;
        _sim.Run(2);
        _sim["controls.boom.telescope"] = 0;
        output.WriteLine($"boom elevation {_sim["surfaces.boom.elevation_deg"]:0.0}°, extension {_sim["surfaces.boom.extension_m"]:0.00} m, " +
                         $"envelope {_sim["boom.in_envelope"]}");
        Assert.InRange(_sim["surfaces.boom.elevation_deg"], 20, 40);
        Assert.Equal(1.0, _sim["boom.in_envelope"]);
    }
}
