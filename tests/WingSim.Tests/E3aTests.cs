using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Validation of the E-3A package (sources in data/aircraft/e3a/README.md): ground equilibrium, on-station
/// cruise trim at FL290, stall speeds, a near-MTOW take-off, climb capability and the rotodome drive.
/// </summary>
public sealed class E3aTests(ITestOutputHelper output) : IDisposable
{
    private readonly Boeing707FamilyHarness _sim = new("e3a");

    public void Dispose() => _sim.Dispose();

    private static readonly Core.Geodesy.GeodeticPosition Airport = Boeing707FamilyHarness.Airport;

    [Fact]
    public void PackageLoads()
    {
        Assert.Equal("e3a", _sim.Aircraft.Package.Id);
        var cockpit = _sim.Aircraft.Package.Manifest.Cockpit;
        Assert.NotNull(cockpit);
        Assert.Equal(4, cockpit.Engines);
        Assert.Equal(8, cockpit.FlapDetents!.Count);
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
                         $"compression N/L/R {_sim["gear.nose.compression_m"]:0.000}/{_sim["gear.main.L.compression_m"]:0.000}  " +
                         $"pitch {_sim["attitude.pitch_deg"]:0.00}°  root moment {_sim["structure.wing.L.root_moment_nm"] / 1e6:0.00} MN·m " +
                         $"({_sim["structure.wing.L.root_moment_ratio"]:0.00} limit), mode 1 {_sim["structure.wing.L.mode1_hz"]:0.00} Hz");
        Assert.InRange(total / weight, 0.99, 1.01);
        Assert.InRange(nose / total, 0.04, 0.14);
        Assert.InRange(_sim["attitude.pitch_deg"], -1.0, 1.0);
        Assert.InRange(_sim.Aircraft.State.VelocityEcef.Length, 0, 0.02);
        Assert.Equal(0.0, _sim["damage.overstress"]);
    }

    /// <summary>On station: FL290 (the E-3 operates above 29,000 ft, USAF) at M0.74 [est].</summary>
    [Fact]
    public void CruiseTrimFL290()
    {
        var position = Airport with { Height = 29000 * Units.FeetToMeters };
        var trim = _sim.Aircraft.PlaceInAir(position, Math.PI / 2, TrimSpeed.FromMach(0.74));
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
        output.WriteLine($"FL290 M{mach:0.000}: IAS {ias:0} kt  alpha {alpha:0.00}°  N1 {n1:0.0}%  fuel {ff:0} kg/h  " +
                         $"thrust/eng {_sim["engines.1.thrust_n"] / 1000:0.0} kN  trim {_sim["controls.stab_trim"]:0.0}u  " +
                         $"mass {_sim["mass.total_kg"]:0}  wing CL {_sim["aero.wing.cl"]:0.000}");
        Assert.InRange(mach, 0.73, 0.75);
        Assert.InRange(alpha, 1.0, 5.0);
        Assert.InRange(n1, 75, 98);
        // TF33 E-3 on station at ~130 t: 6,000–9,000 kg/h (13,000–20,000 lb/h) [est, see README].
        Assert.InRange(ff, 6000, 9000);
        Assert.Equal(0.0, _sim["damage.overstress"]);
    }

    [Theory]
    // Targets at 120 t [est, see README]: clean ≈ 150, flaps 14 ≈ 128, flaps 25 ≈ 122, flaps 50 ≈ 114 KIAS.
    [InlineData(0, 142, 158)]
    [InlineData(2, 120, 136)]
    [InlineData(4, 115, 130)]
    [InlineData(7, 106, 122)]
    public void StallSpeed(int flapLever, double minKt, double maxKt)
    {
        var position = Airport with { Height = 1500 };
        var trim = _sim.Aircraft.PlaceInAir(position, Math.PI / 2, TrimSpeed.Kcas(flapLever > 0 ? 180 : 220), 0,
            gearDown: flapLever > 0, grossMassKg: 120000);
        Assert.True(trim.Converged, trim.ToString());
        _sim["controls.flaps.lever"] = flapLever;
        _sim.Run(70, () => _sim.HoldAltitudeAndSpeed(1500, flapLever > 0 ? 170 : 210));
        double minIas = double.MaxValue, alphaAtMin = 0, shakerIas = double.NaN;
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
            if (double.IsNaN(shakerIas) && _sim["warnings.stall"] >= 0.5)
                shakerIas = _sim["airdata.ias_kt"];
        }
        output.WriteLine($"flaps lever {flapLever} ({_sim["surfaces.flap.L.deg"]:0}°): minimum IAS {minIas:0} kt at alpha {alphaAtMin:0.0}°, " +
                         $"stick shaker at {shakerIas:0} kt, mass {_sim["mass.total_kg"]:0}");
        Assert.InRange(minIas, minKt, maxKt);
        Assert.InRange(shakerIas - minIas, Math.Max(5, 0.05 * minIas), 0.15 * minIas);
    }

    [Fact]
    public void TakeoffFlaps14NearMtow()
    {
        _sim.Aircraft.PlaceOnGround(Airport, Math.PI / 2);
        _sim.Aircraft.FlightModel.Mass.SetGrossMass(145000);
        _sim["controls.flaps.lever"] = 2;
        _sim["surfaces.flap.L.deg"] = _sim["surfaces.flap.R.deg"] = 14;
        _sim["surfaces.krueger.L.pct"] = _sim["surfaces.krueger.R.pct"] = 100;
        _sim["controls.stab_trim"] = 7.5;
        _sim["controls.parking_brake"] = 1;
        _sim.Run(10);
        _sim["controls.parking_brake"] = 0;
        _sim.SetThrottles(1.0);
        double start = _sim.DistanceFromOrigin, t = 0, vr = 155, vrTime = -1, vrDistance = -1, liftoffDistance = -1, liftoffIas = 0,
            liftoffPitch = 0, maxPitchOnGround = 0;
        while (t < 150)
        {
            _sim.Run(0.05, () =>
            {
                if (vrTime >= 0)
                    _sim.Rotate(Math.Min(7.0, 1.5 * (t - vrTime)));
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
        // 707-320B-class take-off at 145 t, flaps 14, full thrust, sea level ISA: all-engine ground roll ≈ 1.6–2.8 km
        // [est; the FAR take-off field length at MTOW is ≈ 3.3 km, D6-58322].
        Assert.InRange(vrDistance, 1300, 2600);
        Assert.InRange(liftoffDistance, 1600, 3000);
        Assert.InRange(liftoffIas, 155, 180);
        Assert.Equal(0.0, _sim["damage.tail"]);
        Assert.True(_sim["airdata.vs_fpm"] > 300, "should be climbing after liftoff");
    }

    /// <summary>Specific excess power at 130 t, 5,000 ft, 250 KCAS: 3,000–5,500 ft/min [est for a TF33 707-320B].</summary>
    [Fact]
    public void ClimbPerformance()
    {
        double h = 5000 * Units.FeetToMeters;
        var trim = _sim.Aircraft.PlaceInAir(Airport with { Height = h }, Math.PI / 2, TrimSpeed.Kcas(250), 0, gearDown: false, grossMassKg: 130000);
        Assert.True(trim.Converged, trim.ToString());
        _sim.SetThrottles(1.0);
        _sim.Run(12, () => _sim.HoldAltitudeAndSpeed(h, 0, autoThrottle: false));
        double v0 = _sim["airdata.tas_mps"];
        _sim.Run(4, () => _sim.HoldAltitudeAndSpeed(h, 0, autoThrottle: false));
        double v1 = _sim["airdata.tas_mps"];
        double ps = 0.5 * (v0 + v1) * (v1 - v0) / 4.0 / 9.80665 * 196.85;
        output.WriteLine($"130 t, 5,000 ft, ~250 KCAS: N1 {_sim.MeanN1():0.0}%, thrust/eng {_sim["engines.1.thrust_n"] / 1000:0.0} kN, " +
                         $"specific excess power {ps:0} ft/min");
        Assert.InRange(ps, 3000, 5500);
    }

    [Fact]
    public void RotodomeTurnsAtOperationalAndMaintenanceSpeeds()
    {
        _sim.Aircraft.PlaceOnGround(Airport, Math.PI / 2);
        _sim["controls.rotodome.mode"] = 2;
        _sim.Run(10);
        Assert.Equal(6.0, _sim["systems.rotodome.rpm"], 6);
        double a0 = _sim["systems.rotodome.azimuth_deg"];
        _sim.Run(5);
        double turned = (_sim["systems.rotodome.azimuth_deg"] - a0 + 360) % 360;
        Assert.Equal(180.0, turned, 1); // 6 rpm = 36°/s
        _sim["controls.rotodome.mode"] = 1;
        _sim.Run(10);
        Assert.Equal(0.25, _sim["systems.rotodome.rpm"], 6);
        _sim["controls.rotodome.mode"] = 0;
        _sim.Run(2);
        Assert.Equal(0.0, _sim["systems.rotodome.rpm"], 6);
    }

    [Fact]
    public void KruegerFlapsFollowTheFlapLever()
    {
        _sim.Aircraft.PlaceOnGround(Airport, Math.PI / 2);
        _sim["controls.flaps.lever"] = 2;
        _sim.Run(3);
        Assert.Equal(100.0, _sim["surfaces.krueger.L.pct"], 6);
        _sim.Run(12);
        Assert.Equal(14.0, _sim["surfaces.flap.R.deg"], 6);
        _sim["controls.flaps.lever"] = 0;
        _sim.Run(20);
        Assert.Equal(0.0, _sim["surfaces.krueger.R.pct"], 6);
    }
}
