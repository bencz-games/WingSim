using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Surface;
using WingSim.Environment.Weather;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.Performance;

/// <summary>
/// How the weather reaches the aircraft: QNH, temperature and humidity → density (and density altitude); the
/// IAS/TAS relation; wind → groundspeed and the take-off roll; runway slope; runway contamination (RWYCC).
/// </summary>
public sealed class EnvironmentEffectsTests(ITestOutputHelper output)
{
    // ------------------------------------------------------------------ density

    [Fact]
    public void QnhTemperatureAndHumidityChangeDensity()
    {
        // SBGR (Guarulhos), elevation 2 459 ft, on a summer afternoon: QNH 1013, 33 °C.
        double field = 2459 * Units.FeetToMeters;
        AtmosphereSample Station(double qnhHpa, double oatC, double dewC = double.NaN) =>
            AtmosphereColumn.FromQnh([new AtmosphereLevel(field, oatC + 273.15, double.IsNaN(dewC) ? double.NaN : dewC + 273.15)], qnhHpa * 100, field).Sample(field);

        var isa = Station(1013.25, 15 - 1.98 * 2.459);
        var hot = Station(1013.25, 33);
        var humid = Station(1013.25, 33, 22);
        var high = Station(1033, 33);
        var low = Station(993, 33);
        double Ft(AtmosphereSample s) => s.DensityAltitude * Units.MetersToFeet;
        output.WriteLine($"SBGR ISA: ρ {isa.Density:0.0000} DA {Ft(isa):0} ft; 33 °C: ρ {hot.Density:0.0000} DA {Ft(hot):0} ft; " +
                         $"dew 22 °C: DA {Ft(humid):0} ft; QNH 1033: DA {Ft(high):0} ft; QNH 993: DA {Ft(low):0} ft");

        // ISA at the field: density altitude = pressure altitude.
        Assert.InRange(Ft(isa), 2459 - 15, 2459 + 15);
        // FAA-H-8083-25 (PHAK, ch. 4): DA ≈ PA + 120 ft per °C above ISA → 2 459 + 120 × 23 ≈ 5 200 ft.
        Assert.InRange(Ft(hot), 5000, 5450);
        // Humidity: water vapour is lighter than air — "a few hundred feet" of extra density altitude (PHAK).
        Assert.InRange(Ft(humid) - Ft(hot), 150, 500);
        // QNH: ≈ 27–30 ft per hPa near sea level, through the pressure (ρ ∝ p at the same temperature).
        Assert.InRange(high.Density / low.Density, 1033.0 / 993 - 0.003, 1033.0 / 993 + 0.003);
        Assert.InRange((Ft(low) - Ft(high)) / 40, 30, 38); // density altitude per hPa (pressure + its temperature effect)
    }

    // ------------------------------------------------------------------ air data

    [Theory]
    // Reference TAS for a CAS (ICAO Doc 7488 / standard compressible air-data relations, ISA; values computed
    // independently of the simulator): 250 KCAS at 10 000 ft = 148.51 m/s (288.7 KTAS); 200 KCAS at 8 000 ft
    // ISA+20 = 119.77 m/s (232.8 KTAS, 16 % above the CAS on that hot day); 280 KCAS at 25 000 ft = 208.0 m/s (M 0.672).
    [InlineData(3048.0, 0.0, 148.511, 250.0)]
    [InlineData(2438.4, 20.0, 119.774, 200.0)]
    [InlineData(7620.0, 0.0, 207.995, 280.0)]
    public void IndicatedAirspeedFollowsTheAtmosphere(double altitude, double isaDeviation, double tas, double expectedCas)
    {
        var atmosphere = new AtmosphereModel { IsaDeviation = isaDeviation };
        // A uniform ISA + ΔT column has its pressure integrated with the warm temperature; the reference uses the
        // ISA pressure at the altitude, so anchor the column there.
        atmosphere.SetColumn(AtmosphereColumn.FromLevels([new AtmosphereLevel(altitude, StandardAtmosphere.Temperature(altitude) + isaDeviation)],
            PressureAnchor.AtStation(altitude, StandardAtmosphere.Pressure(altitude))));
        using var sim = new SimHarness(0, atmosphere, new WindModel());
        sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = altitude }, Math.PI / 2, TrimSpeed.Tas(tas));
        output.WriteLine($"{altitude:0} m ISA{isaDeviation:+0;-0}: TAS {sim["airdata.tas_mps"]:0.00} m/s → IAS {sim["airdata.ias_kt"]:0.00} kt, M {sim["airdata.mach"]:0.0000}");
        Assert.Equal(tas, sim["airdata.tas_mps"], 0.05);
        Assert.Equal(expectedCas, sim["airdata.ias_kt"], 0.3);
    }

    [Fact]
    public void WindGivesTheGroundspeed()
    {
        var wind = new WindModel { BoundaryLayer = BoundaryLayer.Default with { Height = 0 } };
        wind.SetLayers([new WindLayer(0, 90 * Math.PI / 180, 30 * Units.KnotsToMps)]); // 30 kt from the east
        using var sim = new SimHarness(0, new AtmosphereModel(), wind);
        sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 1500 }, Math.PI / 2, TrimSpeed.Kcas(250));
        sim.Run(5, () => sim.HoldAltitudeAndSpeed(1500, 250));
        double tasKt = sim["airdata.tas_mps"] * Units.MpsToKnots;
        output.WriteLine($"heading 090, wind 090/30: TAS {tasKt:0.0} kt, GS {sim["motion.groundspeed_kt"]:0.0} kt, wind {sim["weather.wind_from_deg"]:0}/{sim["weather.wind_speed_kt"]:0.0}");
        Assert.Equal(tasKt - 30, sim["motion.groundspeed_kt"], 1.0);
        Assert.Equal(30, sim["weather.wind_speed_kt"], 0.1);
    }

    // ------------------------------------------------------------------ take-off roll

    private static TakeoffRunResult AllEngines(TakeoffConditions c) => TakeoffHarness.Run(c, TakeoffHarness.RunKind.AllEngines);

    [Fact]
    public void HeadwindShortensAndTailwindLengthensTheRoll()
    {
        var calm = TakeoffConditions.Isa(0, 0, 70000);
        TakeoffRunResult still = null!, head = null!, tail = null!;
        Parallel.Invoke(
            () => still = AllEngines(calm),
            () => head = AllEngines(calm with { HeadwindKt = 15 }),
            () => tail = AllEngines(calm with { HeadwindKt = -10 }));
        // Same IAS at liftoff, so the ground speed to reach differs by the wind: s ∝ (V − Vw)² at roughly the
        // same mean acceleration (Torenbeek, Synthesis of Subsonic Airplane Design, §K.2).
        double v = still.LiftoffKtas;
        double headEstimate = Math.Pow((v - 15) / v, 2), tailEstimate = Math.Pow((v + 10) / v, 2);
        output.WriteLine($"liftoff distance: calm {still.LiftoffDistance:0} m, 15 kt headwind {head.LiftoffDistance:0} m " +
                         $"(×{head.LiftoffDistance / still.LiftoffDistance:0.000}, estimate ×{headEstimate:0.000}), 10 kt tailwind {tail.LiftoffDistance:0} m " +
                         $"(×{tail.LiftoffDistance / still.LiftoffDistance:0.000}, estimate ×{tailEstimate:0.000})");
        Assert.InRange(head.LiftoffDistance / still.LiftoffDistance, headEstimate - 0.04, headEstimate + 0.04);
        Assert.InRange(tail.LiftoffDistance / still.LiftoffDistance, tailEstimate - 0.04, tailEstimate + 0.04);
    }

    [Fact]
    public void CrosswindTakeoffStaysOnTheCentreLine()
    {
        double maxCrossTrack = 0;
        var r = TakeoffHarness.Run(TakeoffConditions.Isa(0, 0, 70000) with { CrosswindKt = 20 }, TakeoffHarness.RunKind.AllEngines,
            trace: (sim, _) =>
            {
                if (sim["gear.main.L.wow"] > 0.5 && sim.World.TryLocate(sim.Aircraft.State.PositionEcef, out var loc))
                    maxCrossTrack = Math.Max(maxCrossTrack, Math.Abs(loc.CrossTrack));
            });
        output.WriteLine($"20 kt crosswind: liftoff {r.LiftoffDistance:0} m, max cross-track on the ground {maxCrossTrack:0.0} m, heading deviation {r.MaxHeadingDeviation:0.0}°");
        Assert.True(maxCrossTrack < 5, $"left the centre line by {maxCrossTrack:0.0} m");
        Assert.True(r.MaxHeadingDeviation < 3);
        Assert.False(r.TailStrike);
    }

    [Fact]
    public void RunwaySlopeChangesTheRoll()
    {
        var level = TakeoffConditions.Isa(0, 0, 70000);
        TakeoffRunResult flat = null!, up = null!, down = null!;
        Parallel.Invoke(
            () => flat = AllEngines(level),
            () => up = AllEngines(level with { Slope = 0.01 }),
            () => down = AllEngines(level with { Slope = -0.01 }));
        // A 1 % gradient adds or removes g·0.01 ≈ 0.1 m/s² from a mean acceleration of ≈ 2.3 m/s²: ≈ ±4–5 % of
        // the roll (Boeing AFM-DPI slope corrections are of this order for the 737).
        double upRatio = up.LiftoffDistance / flat.LiftoffDistance, downRatio = down.LiftoffDistance / flat.LiftoffDistance;
        double meanAccel = Math.Pow(flat.LiftoffKtas * Units.KnotsToMps, 2) / (2 * flat.LiftoffDistance);
        double expected = Units.StandardGravity * 0.01 / meanAccel;
        output.WriteLine($"liftoff: level {flat.LiftoffDistance:0} m, 1 % up ×{upRatio:0.000}, 1 % down ×{downRatio:0.000}; mean accel {meanAccel:0.00} m/s² → ±{expected:P1}");
        Assert.InRange(upRatio - 1, 0.7 * expected, 1.4 * expected);
        Assert.InRange(1 - downRatio, 0.7 * expected, 1.4 * expected);
    }

    [Fact]
    public void ContaminatedRunwayLengthensTheStop()
    {
        var c = TakeoffConditions.Isa(0, 0, 70000);
        int[] codes = [6, 5, 3, 1];
        var stops = new double[codes.Length];
        TakeoffRunResult reported = null!;
        Parallel.Invoke(
            () => Parallel.For(0, codes.Length, i => stops[i] = Stop(TakeoffHarness.Run(c with { Rwycc = codes[i] }, TakeoffHarness.RunKind.Rejected, 130))),
            // Same wet runway, but reported through the weather (GRF report) instead of the gear's own input.
            () => reported = TakeoffHarness.Run(c, TakeoffHarness.RunKind.Rejected, 130, setup: sim =>
                sim.Aircraft.FlightModel.Weather.DefaultRunway = RunwayConditionReport.Uniform(RunwayCondition.Assess(RunwayContaminant.Wet))));
        for (int i = 0; i < codes.Length; i++)
            output.WriteLine($"RWYCC {codes[i]}: stop from V1 {stops[i]:0} m (×{stops[i] / stops[0]:0.00})");
        output.WriteLine($"wet via the weather report: {Stop(reported):0} m");
        for (int i = 1; i < codes.Length; i++)
            Assert.True(stops[i] > stops[i - 1] * 1.05, $"RWYCC {codes[i]} must stop longer than {codes[i - 1]}");
        // Wet (5): the 14 CFR 25.109(c) wet-runway braking coefficient is about half the dry one at 100–130 kt, so
        // the braking part grows ≈ 1.4–2× (drag and spoilers help); ice (1, μ_B ≈ 0.07 against ≈ 0.4 dry,
        // RWYCC matrix) roughly triples or quadruples it.
        Assert.InRange(stops[1] / stops[0], 1.3, 2.0);
        Assert.InRange(stops[3] / stops[0], 2.0, 4.5);
        Assert.Equal(stops[1], Stop(reported), stops[1] * 0.01);
    }

    /// <summary>Braking part of a rejected take-off: total distance minus the distance to V1 (≈ liftoff-free run).</summary>
    private static double Stop(TakeoffRunResult r) => r.Distance - r.V1Distance;
}
