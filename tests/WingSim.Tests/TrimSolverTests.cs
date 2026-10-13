using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Trim on the full flight model: a trimmed in-flight start must hold its condition hands-off
/// (no autopilot, no inputs) — the acceptance criterion for scenario starts and for aero calibration.
/// </summary>
public sealed class TrimSolverTests(ITestOutputHelper output) : IDisposable
{
    private readonly SimHarness _sim = new();
    public void Dispose() => _sim.Dispose();

    [Theory]
    [InlineData(35_000, 0.78, 0)]   // cruise FL350 M0.78
    [InlineData(5_000, 0, 210)]     // terminal area, 5 000 ft 210 KIAS, clean
    public void TrimmedStateHoldsAltitudeAndSpeedHandsOff(double altitudeFt, double mach, double kcas)
    {
        var position = SimHarness.Airport with { Height = altitudeFt * Units.FeetToMeters };
        var speed = mach > 0 ? TrimSpeed.FromMach(mach) : TrimSpeed.Kcas(kcas);
        var trim = _sim.Aircraft.PlaceInAir(position, Math.PI / 2, speed);
        output.WriteLine(trim.ToString());
        Assert.True(trim.Converged, trim.Message);

        double alt0 = _sim["airdata.altitude_msl_m"], ias0 = _sim["airdata.ias_kt"];
        Assert.InRange(alt0, position.Height - 0.5, position.Height + 0.5);
        if (kcas > 0)
            Assert.InRange(ias0, kcas - 0.1, kcas + 0.1);
        else
            Assert.InRange(_sim["airdata.mach"], mach - 0.001, mach + 0.001);

        double maxAlt = 0, maxIas = 0, ffSum = 0;
        int n = 0;
        _sim.Run(60, () =>
        {
            maxAlt = Math.Max(maxAlt, Math.Abs(_sim["airdata.altitude_msl_m"] - alt0) * Units.MetersToFeet);
            maxIas = Math.Max(maxIas, Math.Abs(_sim["airdata.ias_kt"] - ias0));
            ffSum += _sim["engines.1.ff_kgph"] + _sim["engines.2.ff_kgph"];
            n++;
        });
        double ff = ffSum / n;
        output.WriteLine($"{altitudeFt:0} ft: 60 s hands-off: max |dh| {maxAlt:0.0} ft, max |dIAS| {maxIas:0.00} kt, " +
                         $"pitch {_sim["attitude.pitch_deg"]:0.00}°, roll {_sim["attitude.roll_deg"]:0.00}°, " +
                         $"stab trim {_sim["controls.stab_trim"]:0.00} u, N1 {_sim["engines.1.n1_pct"]:0.0}%, fuel {ff:0} kg/h");
        Assert.True(maxAlt <= 50, $"altitude wandered {maxAlt:0.0} ft");
        Assert.True(maxIas <= 2, $"airspeed wandered {maxIas:0.00} kt");
        if (mach > 0)
            Assert.InRange(ff, 2000, 2300); // 737 MAX 8 cruise FL350–370, 60–70 t (Aircraft Commerce nº 137)
    }

    /// <summary>
    /// The trim is an equilibrium of the mean flow: with turbulence on (the default few-clouds weather adds
    /// convective turbulence below cumulus), every evaluation used to see a different gust and the solver stopped
    /// after one iteration ("no further progress"). It now trims on the mean wind and restores the full coupling.
    /// </summary>
    [Fact]
    public void TrimsInTurbulenceOnTheMeanWind()
    {
        var fm = _sim.Aircraft.FlightModel;
        fm.Weather.Turbulence = WingSim.Environment.Weather.Turbulence.TurbulenceSettings.Moderate with { Seed = 7 };
        var trim = _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 600 }, Math.PI / 2, TrimSpeed.Kcas(160));
        output.WriteLine(trim.ToString());
        Assert.True(trim.Converged, trim.ToString());
        Assert.False(fm.MeanWindOnly);
        // The trim must not leave the turbulence filters in a bad state (dt = 0 probes produced NaN).
        _sim.Run(2);
        Assert.True(double.IsFinite(_sim["airdata.qbar_pa"]) && _sim["airdata.qbar_pa"] > 0);
        Assert.True(double.IsFinite(fm.WindCoupling.TurbulenceNed.X));
    }

    [Fact]
    public void TrimDoesNotAdvanceTimeOrBurnFuel()
    {
        double fuel = _sim["fuel.total_kg"];
        var position = SimHarness.Airport with { Height = 3000 };
        var trim = _sim.Aircraft.PlaceInAir(position, Math.PI / 2, TrimSpeed.Kcas(250));
        Assert.True(trim.Converged, trim.Message);
        Assert.Equal(fuel, _sim["fuel.total_kg"]);
        var geo = _sim.Aircraft.State.Geodetic;
        Assert.InRange(geo.Height, 2999.99, 3000.01);
        Assert.InRange(geo.LatitudeDegrees, -23.000001, -22.999999);
        Assert.InRange(trim.PitchRad * MathUtil.RadToDeg, 0, 8);
    }

    [Fact]
    public void TrimsApproachConfigurationOnGlidePath()
    {
        // Flaps 30, gear down, 3° descent at Vref30 + 5 ≈ 145 kt (66.7 t): approach idle in force, small thrust.
        _sim["controls.flaps.lever"] = 7;
        var trim = _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 600 }, Math.PI / 2, TrimSpeed.Kcas(145),
            -3 * MathUtil.DegToRad, gearDown: true, options: new TrimOptions { Log = output.WriteLine });
        output.WriteLine($"flaps {_sim["surfaces.flap.L.deg"]:0.0} slats {_sim["surfaces.slat.L.pct"]:0} gear {_sim["gear.position"]:0.00}");
        output.WriteLine(trim.ToString());
        Assert.True(trim.Converged, trim.Message);
        Assert.Equal(30.0, _sim["surfaces.flap.L.deg"], 3);
        Assert.Equal(2.0, _sim["engines.1.idle_mode"]);
        Assert.InRange(_sim["airdata.vs_fpm"], -800, -700); // 3° at ~145 KTAS ≈ 770 ft/min
    }
}
