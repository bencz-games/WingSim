using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// Climb, cruise and descent of the A320-214. Cruise: the specific range Airbus guarantees in A320 purchase agreements
/// (filed with the US SEC, quoted by Law Insider "Specific Range" clauses): 0.0783 nm/lb at 155 000 lb, FL350, ISA+10,
/// M0.78, and 0.0839 nm/lb at 145 000 lb, FL370, ISA+10, M0.78. A guarantee sits a few per cent below the nominal value
/// and the engine of those contracts is not stated (CFM56-5B or V2500), so the criterion is one-sided with a margin:
/// 0.97–1.10 × the guarantee. Climb and descent: rates and gradients of the A320 FCOM/FCTM order of magnitude [est].
/// </summary>
public sealed class A320ClimbCruiseDescentTests(ITestOutputHelper output)
{
    /// <summary>Geometric height (m) of a pressure altitude (ft) in an ISA + <paramref name="isaDeviation"/> column.</summary>
    private static double HeightOfPressureAltitude(AtmosphereModel atmosphere, double pressureAltitudeFt)
    {
        double target = StandardAtmosphere.Pressure(pressureAltitudeFt * Units.FeetToMeters);
        double lo = 0, hi = 15000;
        for (int i = 0; i < 60; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (atmosphere.Sample(mid).Pressure > target) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    [Theory]
    [InlineData(155000, 350, 0.0783)]
    [InlineData(145000, 370, 0.0839)]
    public void SpecificRangeMeetsTheGuarantee(double massLb, double flightLevel, double guarantee)
    {
        var atmosphere = new AtmosphereModel { IsaDeviation = 10 };
        using var sim = A320Harness.Create(atmosphere: atmosphere);
        A320Harness.Load(sim, massLb * 0.45359237, 30);
        A320Harness.SetConf(sim, "0");
        double h = HeightOfPressureAltitude(atmosphere, flightLevel * 100);
        var trim = A320Harness.Trim(sim, h, TrimSpeed.FromMach(0.78), alphaGuessRad: 0.03, throttleGuess: 0.45);
        Assert.True(trim.Converged, trim.ToString());
        double ffLb = A320Harness.TotalFuelFlow(sim) / 0.45359237;
        double tasKt = trim.TrueAirspeed * Units.MpsToKnots;
        double sr = tasKt / ffLb;
        output.WriteLine($"{massLb:0} lb FL{flightLevel:0} ISA+10 M0.78: TAS {tasKt:0} kt, N1 {sim["engines.1.n1_pct"]:0.0} %, FF {A320Harness.TotalFuelFlow(sim):0} kg/h, " +
                         $"α {trim.AlphaRad * 180 / Math.PI:0.0}°, SR {sr:0.0000} nm/lb (guarantee {guarantee}, {100 * (sr / guarantee - 1):+0.0;-0.0} %)");
        Assert.InRange(sr / guarantee, 0.97, 1.10);
    }

    /// <summary>
    /// The N1 of the cruise and of the climb rating at the cruise level (research 14 FECHA 1.3): FL350, M0.78, 64 t, ISA,
    /// cruise N1 83–85 % (the CFM56-5B4 at that point; FlightGear's A320 with its own FADEC deck: 83.2 %); the CL rating
    /// a few per cent above the cruise N1 and below the take-off N1 at altitude (it was 98.9 % when the take-off rating sat
    /// at 100 % N1). The take-off N1 at sea level, 15 °C: 89.2 % (FlightGear's FADEC TOGA table).
    /// </summary>
    [Fact]
    public void CruiseAndClimbN1()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 64000, 30);
        A320Harness.SetConf(sim, "0");
        var trim = A320Harness.Trim(sim, 35000 * Units.FeetToMeters, TrimSpeed.FromMach(0.78), alphaGuessRad: 0.03, throttleGuess: 0.45);
        Assert.True(trim.Converged, trim.ToString());
        double cruise = sim["engines.1.n1_pct"];
        A320Harness.SetLevers(sim, A320Harness.LeverClimb);
        sim.Run(15, () => sim.HoldPitch(sim["attitude.pitch_deg"]));
        double climb = sim["engines.1.n1_pct"];
        output.WriteLine($"FL350 M0.78 64 t ISA: cruise N1 {cruise:0.0} %, CL N1 {climb:0.0} % (limit {sim["engines.1.n1_limit_pct"]:0.0} %)");
        Assert.InRange(cruise, 83, 85);
        Assert.InRange(climb, cruise + 1, 92);
    }

    /// <summary>
    /// Climb at 250 KCAS through FL100 at 70 t with the levers in the CL detent: 2 000–3 500 ft/min [est: A320 FCOM climb
    /// charts give ≈ 2 500 ft/min there]; at FL370 and M0.78, 66 t, the CL thrust still gives ≥ 300 ft/min (the residual
    /// rate of climb that defines the A320's maximum altitude; FL370–FL380 at that weight in the FCOM). Measured as the
    /// energy height rate over the last 20 s of a minute at constant speed (the climb plus the speed change the pilot's
    /// speed loop has not yet turned into climb: the bare climb rate measured the loop, 366 → 269 ft/min with the A320's
    /// corrected elevator for the same 719 ft/min of excess power; FECHA 1.8). Measured 2026-10-16: 2 990 and 719 ft/min.
    /// </summary>
    [Theory]
    [InlineData(70000, 10000, 250, 2000, 3500)]
    [InlineData(66000, 37000, 0, 300, 1200)]
    public void ClimbRateWithClimbThrust(double massKg, double altitudeFt, double kcas, double minFpm, double maxFpm)
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, massKg, 30);
        A320Harness.SetConf(sim, "0");
        var speed = kcas > 0 ? TrimSpeed.Kcas(kcas) : TrimSpeed.FromMach(0.78);
        var trim = A320Harness.Trim(sim, altitudeFt * Units.FeetToMeters, speed, alphaGuessRad: 0.04, throttleGuess: 0.45);
        Assert.True(trim.Converged, trim.ToString());
        double target = sim["airdata.ias_kt"], pitch = sim["attitude.pitch_deg"], vs = 0;
        int n = 0;
        A320Harness.SetLevers(sim, A320Harness.LeverClimb);
        sim.Run(40, () =>
        {
            double error = sim["airdata.ias_kt"] - target;
            pitch = Math.Clamp(pitch + 0.05 * error * sim.StepSeconds, -5, 20);
            sim.HoldPitch(pitch + 0.4 * error);
            if (n >= 0) { vs += sim["airdata.vs_fpm"]; n++; }
        });
        vs = 0; n = 0;
        double tas0 = sim["airdata.tas_mps"];
        sim.Run(20, () =>
        {
            double error = sim["airdata.ias_kt"] - target;
            pitch = Math.Clamp(pitch + 0.05 * error * sim.StepSeconds, -5, 20);
            sim.HoldPitch(pitch + 0.4 * error);
            vs += sim["airdata.vs_fpm"];
            n++;
        });
        vs /= n;
        // The rate of climb at constant speed: the climb plus what the speed the pitch loop has not yet settled gains or
        // loses (energy height rate, V·dV/dt / g), so the pilot's speed loop does not leak into the airplane's figure.
        double tas1 = sim["airdata.tas_mps"];
        double kinetic = 0.5 * (tas0 + tas1) * (tas1 - tas0) / 20 / Units.StandardGravity / Units.FeetToMeters * 60;
        output.WriteLine($"{massKg / 1000:0} t, {altitudeFt:0} ft, {target:0} KCAS (M{sim["airdata.mach"]:0.00}), CL: N1 {sim["engines.1.n1_pct"]:0.0} %, " +
                         $"{vs:0} ft/min + {kinetic:0} ft/min of speed change, FF {A320Harness.TotalFuelFlow(sim):0} kg/h");
        vs += kinetic;
        Assert.InRange(vs, minFpm, maxFpm);
    }

    /// <summary>
    /// Idle descent at 280 KCAS from FL350 to FL100, 60 t, clean: 2.6–3.6 NM per 1 000 ft (the "3 × altitude" planning rule
    /// of the Airbus FCTM, ≈ 3 NM per 1 000 ft for an idle descent at 280–300 kt without wind).
    /// </summary>
    [Fact]
    public void IdleDescentGradient()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 60000, 30);
        A320Harness.SetConf(sim, "0");
        var trim = A320Harness.Trim(sim, 35000 * Units.FeetToMeters, TrimSpeed.Kcas(280), -2.5 * Math.PI / 180, alphaGuessRad: 0.02, throttleGuess: 0.1);
        Assert.True(trim.Converged, trim.ToString());
        double pitch = sim["attitude.pitch_deg"], start = sim["airdata.altitude_msl_m"], t = 0;
        var startPos = sim.Aircraft.State.PositionEcef;
        A320Harness.SetLevers(sim, 0);
        while (sim["airdata.altitude_msl_m"] > 10000 * Units.FeetToMeters && t < 1500)
        {
            sim.Run(1, () =>
            {
                double error = sim["airdata.ias_kt"] - 280;
                pitch = Math.Clamp(pitch + 0.05 * error * sim.StepSeconds, -10, 10);
                sim.HoldPitch(pitch + 0.4 * error);
            });
            t += 1;
        }
        double distanceNm = (sim.Aircraft.State.PositionEcef - startPos).Length / 1852;
        double lostKft = (start - sim["airdata.altitude_msl_m"]) / Units.FeetToMeters / 1000;
        output.WriteLine($"idle descent FL350→FL100 at 280 KCAS: {distanceNm:0} NM in {t / 60:0.0} min over {lostKft:0.0} kft: {distanceNm / lostKft:0.00} NM per 1 000 ft, " +
                         $"mean {lostKft * 1000 / (t / 60):0} ft/min");
        Assert.InRange(distanceNm / lostKft, 2.6, 3.6);
    }
}
