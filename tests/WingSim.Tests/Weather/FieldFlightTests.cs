using WingSim.Core.Geodesy;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Field;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.Weather;

/// <summary>
/// The 737 MAX 8 flown in the real GFS field near São Paulo (cycle 2026-10-14 00 UTC, 21 h local) against the same
/// flights in ISA at the same elevation (research 14 B1 §6: "with the field on, document every change"). The aircraft
/// and the harness are the validated ones; only the air differs, so every difference must be explained by the air.
/// </summary>
public class FieldFlightTests(ITestOutputHelper output)
{
    private static readonly WeatherField Field = WeatherFieldTests.Corridor;

    /// <summary>The model's ground at the harness airport, true MSL: the runway is put there.</summary>
    private static double Elevation()
    {
        var column = FieldColumnBuilder.Build(Field, SimHarness.Airport.LatitudeDegrees, SimHarness.Airport.LongitudeDegrees, Field.FirstTime);
        return Geopotential.FromStandardGeometric(column.GroundHeight, SimHarness.Airport.Latitude);
    }

    private static SimHarness Harness(bool field, double elevation)
    {
        var sim = new SimHarness(SimHarness.Airport, Math.PI / 2, elevation, new AtmosphereModel(), new WindModel());
        if (field)
            sim.Aircraft.FlightModel.Weather.Submit(WeatherSnapshot.Standard with { Field = new WeatherFieldState(Field, Field.FirstTime) });
        return sim;
    }

    [Fact]
    public void TakeoffRollFollowsTheFieldsDensityAndWind()
    {
        double elevation = Elevation();
        var isa = TakeoffRoll(false, elevation);
        var gfs = TakeoffRoll(true, elevation);
        output.WriteLine($"runway at {elevation:F0} m MSL (model ground)");
        output.WriteLine($"ISA: OAT {isa.Oat:F1} °C, σ {isa.Sigma:F4}, wind {isa.Wind:F1} kt, VR at {isa.Distance:F0} m after {isa.Time:F1} s, N1 {isa.N1:F1} %");
        output.WriteLine($"GFS: OAT {gfs.Oat:F1} °C, σ {gfs.Sigma:F4}, headwind {gfs.Wind:F1} kt, VR at {gfs.Distance:F0} m after {gfs.Time:F1} s, N1 {gfs.N1:F1} %");
        // The field's evening air is warmer than ISA: less dense, so a longer roll to the same indicated speed.
        Assert.True(gfs.Oat > isa.Oat, "GFS evening at São Paulo warmer than ISA");
        Assert.True(gfs.Sigma < isa.Sigma);
        // Ground roll to a given IAS scales with 1/σ (TAS²) and with the thrust; the wind changes the ground speed. A
        // first-order estimate (thrust lapse with density neglected, ±10 %) of the ratio from σ and the headwind.
        double vr = 145 * Units.KnotsToMps;
        double predicted = isa.Distance * isa.Sigma / gfs.Sigma * Math.Pow(1 - gfs.Wind * Units.KnotsToMps / (vr * Math.Sqrt(1 / gfs.Sigma)), 2);
        output.WriteLine($"σ and wind predict {predicted:F0} m");
        Assert.InRange(gfs.Distance / predicted, 0.9, 1.15);
    }

    [Fact]
    public void CruiseTrimFollowsTheFieldsTemperature()
    {
        var isa = Cruise(false);
        var gfs = Cruise(true);
        output.WriteLine($"ISA FL350-ish: SAT {isa.Sat:F1} °C, TAS {isa.Tas:F1} m/s, N1 {isa.N1:F1} %, α {isa.Alpha:F2}°, wind {isa.Wind:F1} kt");
        output.WriteLine($"GFS:           SAT {gfs.Sat:F1} °C, TAS {gfs.Tas:F1} m/s, N1 {gfs.N1:F1} %, α {gfs.Alpha:F2}°, wind {gfs.Wind:F1} kt, ISA dev {gfs.IsaDeviation:F1} °C");
        // Same Mach: TAS scales with √T.
        Assert.Equal(Math.Sqrt((gfs.Sat + 273.15) / (isa.Sat + 273.15)), gfs.Tas / isa.Tas, 0.003);
        Assert.True(gfs.Wind > 1, "the field has wind at cruise");
    }

    private static (double Distance, double Time, double Oat, double Sigma, double Wind, double N1) TakeoffRoll(bool field, double elevation)
    {
        using var sim = Harness(field, elevation);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport with { Height = elevation }, Math.PI / 2);
        sim["controls.flaps.lever"] = 3;
        sim["controls.parking_brake"] = 1;
        sim.Run(20);
        sim["controls.parking_brake"] = 0;
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0.97;
        double start = sim.DistanceFromOrigin, t = 0;
        double oat = sim["airdata.oat_c"];
        double sigma = Math.Pow(1 - sim["airdata.density_altitude_ft"] * Units.FeetToMeters * 0.0065 / 288.15, 4.2559);
        // Headwind on runway 090: the wind from the east.
        double from = sim["weather.wind_from_deg"] * Math.PI / 180, speed = sim["weather.wind_speed_kt"];
        double headwind = speed * Math.Cos(from - Math.PI / 2);
        while (t < 90 && sim["airdata.ias_kt"] < 145)
        {
            sim.Run(0.05);
            t += 0.05;
        }
        return (sim.DistanceFromOrigin - start, t, oat, sigma, headwind, sim["engines.1.n1_pct"]);
    }

    private static (double Sat, double Tas, double N1, double Alpha, double Wind, double IsaDeviation) Cruise(bool field)
    {
        using var sim = Harness(field, 0);
        var position = GeodeticPosition.FromDegrees(-21.0, -47.0, 10_668);
        sim.Aircraft.PlaceInAir(position, Math.PI / 2, TrimSpeed.FromMach(0.79));
        sim.Run(2, () => sim.HoldWingsLevel());
        return (sim["airdata.oat_c"], sim["airdata.tas_mps"], sim["engines.1.n1_pct"], sim["airdata.alpha_deg"], sim["weather.wind_speed_kt"],
            sim["weather.isa_deviation_c"]);
    }
}
