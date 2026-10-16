using WingSim.Core.AirData;
using WingSim.Core.Geodesy;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Initialization;
using WingSim.Sdk.Avionics;
using WingSim.Tests.A320;
using WingSim.World;
using Xunit.Abstractions;

namespace WingSim.Tests.Sensors;

/// <summary>
/// The air data chain against certification limits and published references (research 14 A4 §2.3, §2.6, §3): the
/// residual position error after the ADR's SSEC within 14 CFR / CS 25.1323(b) (3 % or 5 kt) and 25.1325(e) (±30 ft per
/// 100 kt CAS), the RVSM altimetry system error (AC 91-85B: ≤ 200 ft), the cold-temperature altimeter error of ICAO
/// PANS-OPS (Doc 8168 Vol. I Part III §1.4) and the recovery of a TAT probe.
/// </summary>
public sealed class AirDataCalibrationTests(ITestOutputHelper output)
{
    /// <summary>
    /// A simulated tower fly-by: trimmed level flight from near the stall to the maximum operating speed in three
    /// configurations; ADR 1 against the true CAS and pressure altitude of the freestream.
    /// </summary>
    [Theory]
    [InlineData("a320-214")]
    [InlineData("b737-max8")]
    public void PositionErrorWithinCertificationLimits(string package)
    {
        bool airbus = package == A320Harness.Id;
        // (flap lever, flaps deg, slats, height m, speeds kt CAS)
        var cases = airbus
            ? new (string Conf, double Height, double[] Speeds)[]
            {
                ("0", 3000, [210, 260, 310, 340]), ("3", 1000, [140, 160, 185]), ("FULL", 600, [125, 140, 160]),
            }
            : [("UP", 3000, [220, 270, 320, 340]), ("15", 1000, [150, 170, 195]), ("30", 600, [140, 155, 170])];
        foreach (var (conf, height, speeds) in cases)
        {
            foreach (double kcas in speeds)
            {
                using var sim = SimHarness.ForPackage(package);
                SetConfiguration(sim, airbus, conf);
                var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = height }, Math.PI / 2, TrimSpeed.Kcas(kcas),
                    0, gearDown: conf is "FULL" or "30", alphaGuessRad: 0.05, throttleGuess: 0.5);
                Assert.True(trim.Converged, $"{package} {conf} {kcas} kt: {trim}");
                sim["instruments.capt.baro_std"] = 1;
                double casErr = 0, altErr = 0;
                int n = 0;
                sim.Run(4);
                for (int i = 0; i < 240; i++)
                {
                    sim.Run(1.0 / 240);
                    double trueHp = StandardAirData.PressureAltitude(sim.Aircraft.FlightModel.CurrentStep.Air.Pressure) * Units.MetersToFeet;
                    casErr += sim["adr.1.cas_kt"] - sim["airdata.ias_kt"];
                    altErr += sim["adr.1.pressure_alt_ft"] - trueHp;
                    n++;
                }
                casErr /= n;
                altErr /= n;
                double cas = sim["airdata.ias_kt"];
                double casLimit = Math.Max(0.03 * cas, 5);
                double altLimit = 30 * cas / 100;
                output.WriteLine($"{package} {conf,-4} {cas,6:0.0} kt: ADR CAS error {casErr,6:0.00} kt (limit {casLimit:0.0}), " +
                                 $"altitude error {altErr,6:0.0} ft (limit {altLimit:0}); raw standby {StandbyError(sim, airbus):0.00} kt");
                Assert.True(Math.Abs(casErr) <= casLimit, $"{conf} {kcas}: CAS error {casErr:0.00} kt");
                Assert.True(Math.Abs(altErr) <= altLimit, $"{conf} {kcas}: altitude error {altErr:0.0} ft");
            }
        }

        // RVSM: FL350, M0.78 — altimetry system error ≤ 200 ft (AC 91-85B).
        using (var sim = SimHarness.ForPackage(package))
        {
            SetConfiguration(sim, airbus, airbus ? "0" : "UP");
            // The solver's default guesses, as the game's cruise start uses them: for the A320 the default lever (0.6)
            // lies above CL, where the thrust is already held at the CLB limit, and the solver must find its way below.
            var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 10_680 }, Math.PI / 2, TrimSpeed.FromMach(0.78));
            Assert.True(trim.Converged, trim.ToString());
            sim.Run(5);
            double trueHp = StandardAirData.PressureAltitude(sim.Aircraft.FlightModel.CurrentStep.Air.Pressure) * Units.MetersToFeet;
            double ase = sim["adr.1.pressure_alt_ft"] - trueHp;
            output.WriteLine($"{package} FL350 M0.78: ASE {ase:0.0} ft (RVSM limit 200 ft); Mach error {sim["adr.1.mach"] - sim["airdata.mach"]:0.0000}");
            Assert.True(Math.Abs(ase) <= 200);
        }
    }

    private static double StandbyError(SimHarness sim, bool airbus) =>
        (airbus ? sim["isis.cas_kt"] : sim["isfd.cas_kt"]) - sim["airdata.ias_kt"];

    private static void SetConfiguration(SimHarness sim, bool airbus, string conf)
    {
        if (airbus)
        {
            A320Harness.SetConf(sim, conf);
            return;
        }
        (int lever, double flap, double slat) = conf switch
        {
            "15" => (5, 15.0, 100.0),
            "30" => (7, 30.0, 100.0),
            _ => (0, 0.0, 0.0),
        };
        sim["controls.flaps.lever"] = lever;
        sim["surfaces.flap.L.deg"] = sim["surfaces.flap.R.deg"] = flap;
        sim["surfaces.slat.L.pct"] = sim["surfaces.slat.R.pct"] = slat;
        sim["surfaces.krueger.L.pct"] = sim["surfaces.krueger.R.pct"] = flap > 0 ? 100 : 0;
    }

    [Fact]
    public void ColdTemperatureAltimeterError()
    {
        // Field at sea level at −30 °C (ISA −45), QNH 1013.25: 1 000 ft above the field the altimeter reads high by the
        // ICAO correction H·(15 − t₀)/(273 + t₀ − 0.5·L₀·H) = 186 ft (PANS-OPS table: 190 ft at −30 °C, 1 000 ft).
        var atmosphere = new AtmosphereModel { IsaDeviation = -45 };
        var origin = GeodeticPosition.FromDegrees(60, 10, 0);
        var rig = new SensorRig(new FlatAirportWorld(origin, 0), atmosphere, """
            { "type": "sensor.pitot_static", "name": "ps", "liftCoefficientVar": "",
              "probes": [ { "id": "p", "position": [-16, 0, 0] } ],
              "staticSources": [ { "id": "s", "ports": [ { "position": [-16, 0, 0] } ] } ] }
            """);
        var adc = new AirDataComputer(3);
        double trueHeight = 1000 * Units.FeetToMeters;
        rig.Run(t => SensorRig.Level(origin with { Height = trueHeight }, 0, 70, t), 3,
            _ => adc.Update(rig["pitot.p.pressure_pa"], rig["static.s.pressure_pa"], 250, double.NaN, 1013.25, SensorRig.Dt));
        double indicated = adc.BaroAltitudeFt;
        double h = 1000 * Units.FeetToMeters, t0 = -30;
        double icao = h * (15 - t0) / (273 + t0 - 0.5 * 0.0065 * h) * Units.MetersToFeet;
        output.WriteLine($"indicated {indicated:0.0} ft at a true 1 000 ft: error {indicated - 1000:0.0} ft; ICAO formula {icao:0.0} ft, table 190 ft");
        Assert.Equal(icao, indicated - 1000, 10.0);
        Assert.Equal(190, indicated - 1000, 10.0);
    }

    [Fact]
    public void TatRecoveryFactor()
    {
        // M 0.78 in the stratosphere (SAT −56.5 °C): TAT = SAT·(1 + 0.2·0.98·M²) ± 0.1 K.
        var origin = GeodeticPosition.FromDegrees(0, 0, 11_500);
        var rig = new SensorRig(new FlatAirportWorld(origin with { Height = 0 }, 0), null, """{ "type": "sensor.tat_probe", "name": "tat1", "index": 1 }""");
        double sat = rig.Model.Weather.Atmosphere.Sample(11_500).Temperature;
        double a = rig.Model.Weather.Atmosphere.Sample(11_500).SpeedOfSound;
        rig.Run(t => SensorRig.Level(origin, 0, 0.78 * a, t), 15);
        double expected = sat * (1 + 0.2 * 0.98 * 0.78 * 0.78);
        output.WriteLine($"SAT {sat - 273.15:0.00} °C, TAT {rig["tat.1.temperature_k"] - 273.15:0.00} °C, expected {expected - 273.15:0.00} °C");
        Assert.Equal(expected, rig["tat.1.temperature_k"], 0.1);
    }
}
