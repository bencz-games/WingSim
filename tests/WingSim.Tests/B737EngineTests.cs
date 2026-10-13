using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using WingSim.FlightDynamics.Propulsion;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// CFM LEAP-1B on the 737 MAX 8: operating states, start/relight, FADEC idle schedule, spool times and EGT,
/// against EASA TCDS E.115, 14 CFR 33.73 and the estimates documented in the package.
/// </summary>
public sealed class B737EngineTests(ITestOutputHelper output) : IDisposable
{
    private readonly SimHarness _sim = new();
    public void Dispose() => _sim.Dispose();

    private double State(int engine) => _sim[$"engines.{engine}.state"];

    [Fact]
    public void FuelStarvationFlamesOutAndWindmills()
    {
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3000 }, Math.PI / 2, 140, 3 * Math.PI / 180, 70);
        _sim["controls.throttle.1"] = _sim["controls.throttle.2"] = 0.7;
        _sim.Run(2);
        Assert.Equal(1.0, _sim["engines.1.running"]);

        _sim["fuel.left.kg"] = _sim["fuel.right.kg"] = _sim["fuel.center.kg"] = 0;
        _sim.Run(20, () => _sim.HoldPitch(0));
        Assert.Equal(0.0, _sim["engines.1.running"]);
        Assert.Equal((double)TurbofanState.FlameOut, State(1));
        Assert.Equal(1.0, _sim["engines.1.starved"]);
        Assert.Equal(0.0, _sim["engines.2.ff_kgph"]);
        Assert.True(_sim["engines.1.thrust_n"] < 0, "a windmilling fan produces drag");
        Assert.InRange(_sim["engines.1.n1_pct"], 5, 20);     // windmill N1 at ~270 kt TAS
    }

    [Fact]
    public void RunningN1N2AndEgtStayOnTheWorkingLineAndWithinLimits()
    {
        _sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        _sim["controls.parking_brake"] = 1;
        _sim.Run(5);
        double idleN1 = _sim["engines.1.n1_pct"], idleN2 = _sim["engines.1.n2_pct"], idleEgt = _sim["engines.1.egt_c"];
        double idleFf = _sim["engines.1.ff_kgph"];
        _sim["controls.throttle.1"] = _sim["controls.throttle.2"] = 1;
        _sim.Run(20);
        double n1 = _sim["engines.1.n1_pct"], n2 = _sim["engines.1.n2_pct"], egt = _sim["engines.1.egt_c"];
        output.WriteLine($"ground idle: N1 {idleN1:0.0}% N2 {idleN2:0.0}% EGT {idleEgt:0} °C FF {idleFf:0} kg/h; " +
                         $"take-off: N1 {n1:0.0}% ({_sim["engines.1.n1_rpm"]:0} rpm) N2 {n2:0.0}% ({_sim["engines.1.n2_rpm"]:0} rpm) " +
                         $"EGT {egt:0} °C FF {_sim["engines.1.ff_kgph"]:0} kg/h thrust {_sim["engines.1.thrust_n"] / 1000:0.0} kN");
        Assert.Equal((double)IdleMode.Ground, _sim["engines.1.idle_mode"]);
        Assert.InRange(idleN1, 20.5, 21.5);           // ground idle ~19–22 % N1
        Assert.InRange(idleN2, 58, 62);               // ~58–62 % N2
        Assert.InRange(idleFf, 250, 320);             // real ground idle ~250–320 kg/h (ICAO 7 % point 361)
        Assert.InRange(idleEgt, 350, 550);
        // Full-forward thrust lever = the EEC take-off rating: 100 % corrected N1 on an ISA sea-level day (the
        // rated 130.4 kN of EASA TCDS E.115); the flat rating raises it to ≈ 102.6 % at the 30 °C corner point,
        // below the 104.3 % red line (docs/research/07 §2).
        Assert.InRange(n1, 99.8, 100.2);
        Assert.Equal(51 + 0.47 * n1, n2, 6);          // working line
        Assert.Equal(n1 / 100 * 4397, _sim["engines.1.n1_rpm"], 3); // EASA TCDS E.115: 100 % N1 = 4 397 rpm
        Assert.Equal(n2 / 100 * 17167, _sim["engines.1.n2_rpm"], 3); // 100 % N2 = 17 167 rpm
        Assert.InRange(egt, 800, 1038);               // below the take-off EGT limit (1 038 °C indicated)
        Assert.Equal(1038, _sim["engines.1.egt_redline_c"]);
        Assert.Equal(0.0, _sim["engines.1.egt_exceedance"]);
        Assert.InRange(_sim["engines.1.ff_kgph"] / 3600, 0.95, 1.15); // ICAO EEDB take-off fuel flow 1.07 kg/s
    }

    /// <summary>Time for the thrust to reach 95 % of its final value after the throttles are slammed.</summary>
    private double SlamToTakeoff(Action? perStep = null)
    {
        var thrust = new List<double>();
        _sim["controls.throttle.1"] = _sim["controls.throttle.2"] = 1;
        _sim.Run(20, () =>
        {
            perStep?.Invoke();
            thrust.Add(_sim["engines.1.thrust_n"]);
        });
        double final = thrust[^1];
        int i = thrust.FindIndex(t => t >= 0.95 * final);
        return (i + 1) * SimHarness.Dt;
    }

    [Fact]
    public void SpoolUpFromGroundIdleTakesAboutSevenSeconds()
    {
        _sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        _sim["controls.parking_brake"] = 1;
        _sim.Run(5);
        double t = SlamToTakeoff();
        output.WriteLine($"ground idle → 95 % take-off thrust: {t:0.00} s");
        Assert.InRange(t, 5.5, 8.0); // typical ground idle → take-off ~7 s (docs/research/02 §3.5)
    }

    [Fact]
    public void SpoolUpFromFlightIdleMeetsFar33Point73()
    {
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 600 }, Math.PI / 2, TrimSpeed.Kcas(220));
        _sim["controls.throttle.1"] = _sim["controls.throttle.2"] = 0;
        _sim.Run(15, () => _sim.HoldPitch(0));
        double idle = _sim["engines.1.n1_pct"];
        Assert.Equal((double)IdleMode.Flight, _sim["engines.1.idle_mode"]);
        double t = SlamToTakeoff(() => _sim.HoldPitch(0));
        output.WriteLine($"flight idle ({idle:0.0} % N1) → 95 % take-off thrust: {t:0.00} s");
        Assert.InRange(idle, 25, 26);
        Assert.True(t <= 5.0, $"14 CFR 33.73(b): flight idle → 95 % rated thrust within 5 s (was {t:0.00} s)");
    }

    [Fact]
    public void ApproachIdleWithLandingFlapsOrGearDown()
    {
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 900 }, Math.PI / 2, TrimSpeed.Kcas(200));
        _sim["controls.throttle.1"] = _sim["controls.throttle.2"] = 0;
        _sim.Run(10, () => _sim.HoldPitch(2));
        double flightIdle = _sim["engines.1.n1_pct"];
        Assert.Equal((double)IdleMode.Flight, _sim["engines.1.idle_mode"]);

        _sim["controls.gear.lever"] = 1;
        _sim.Run(15, () => _sim.HoldPitch(2));
        double approachIdle = _sim["engines.1.n1_pct"];
        Assert.Equal((double)IdleMode.Approach, _sim["engines.1.idle_mode"]);
        _sim["controls.gear.lever"] = 0;
        _sim.Run(12, () => _sim.HoldPitch(2));
        Assert.Equal((double)IdleMode.Flight, _sim["engines.1.idle_mode"]);

        _sim["controls.flaps.lever"] = 5; // flaps 15
        _sim.Run(30, () => _sim.HoldPitch(2));
        Assert.Equal((double)IdleMode.Approach, _sim["engines.1.idle_mode"]);
        output.WriteLine($"flight idle {flightIdle:0.0} % N1, approach idle {approachIdle:0.0} % N1 (≈{_sim["airdata.altitude_msl_m"] * Units.MetersToFeet:0} ft)");
        Assert.InRange(approachIdle - flightIdle, 5, 7);
    }

    [Fact]
    public void GroundStartFromColdAndDark()
    {
        _sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2, coldAndDark: true);
        _sim["controls.parking_brake"] = 1;
        Assert.Equal((double)TurbofanState.Off, State(1));
        Assert.Equal(0.0, _sim["engines.1.n2_pct"]);
        Assert.Equal(0.0, _sim["controls.engine.1.fuel_control"]);
        Assert.Equal(0.0, _sim["engines.1.thrust_n"], 3);

        // Start switch GND: the starter motors the core; start lever to IDLE at 25 % N2 (FCOM procedure).
        _sim["controls.engine.1.start_switch"] = (double)EngineStartSwitch.Ground;
        double t = 0;
        while (_sim["engines.1.n2_pct"] < 25 && t < 60)
        {
            _sim.Run(0.1);
            t += 0.1;
        }
        output.WriteLine($"starter: 25 % N2 after {t:0.0} s");
        Assert.Equal((double)TurbofanState.Cranking, State(1));
        Assert.Equal(1.0, _sim["engines.1.starter"]);
        Assert.InRange(t, 10, 25);
        Assert.Equal(0.0, _sim["engines.1.ff_kgph"]);

        _sim["controls.engine.1.fuel_control"] = 1;
        double lightOff = -1, peakEgt = 0, cutout = -1, idle = -1;
        for (double s = 0; s < 90 && idle < 0; s += 0.1)
        {
            _sim.Run(0.1);
            peakEgt = Math.Max(peakEgt, _sim["engines.1.egt_c"]);
            if (lightOff < 0 && State(1) == (double)TurbofanState.Starting)
                lightOff = s;
            if (cutout < 0 && _sim["controls.engine.1.start_switch"] == (double)EngineStartSwitch.Off)
                cutout = s;
            if (State(1) == (double)TurbofanState.Running)
                idle = s;
            Assert.Equal(0.0, _sim["engines.1.egt_exceedance"]); // no hot start
        }
        _sim.Run(10);
        output.WriteLine($"light-off {lightOff:0.0} s after fuel, starter cut-out (56 % N2) at {cutout:0.0} s, stable idle at {idle:0.0} s; " +
                         $"peak EGT {peakEgt:0} °C; idle N1 {_sim["engines.1.n1_pct"]:0.0}% N2 {_sim["engines.1.n2_pct"]:0.0}% " +
                         $"EGT {_sim["engines.1.egt_c"]:0} °C FF {_sim["engines.1.ff_kgph"]:0} kg/h");
        Assert.InRange(lightOff, 2, 5);
        Assert.True(cutout > lightOff && cutout < idle, "the start switch releases to OFF before the engine is stable");
        Assert.InRange(idle, 20, 45);
        Assert.InRange(peakEgt, 550, 753);                 // start EGT limit 753 °C (TCDS E.115)
        Assert.Equal((double)TurbofanState.Running, State(1));
        Assert.InRange(_sim["engines.1.n1_pct"], 20.5, 21.5);
        Assert.Equal(0.0, _sim["engines.1.starter"]);
        Assert.Equal(0.0, _sim["engines.1.ignition"]);
        Assert.Equal((double)TurbofanState.Off, State(2)); // the other engine was not started
    }

    [Fact]
    public void ShutdownWindmillAndInFlightRelight()
    {
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3000 }, Math.PI / 2, TrimSpeed.Kcas(250));
        _sim["controls.engine.1.fuel_control"] = 0;
        _sim.Run(3, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        Assert.Equal((double)TurbofanState.Shutdown, State(1));
        Assert.Equal(0.0, _sim["engines.1.ff_kgph"]);
        _sim.Run(60, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        double windmillN2 = _sim["engines.1.n2_pct"];
        output.WriteLine($"windmilling at M{_sim["airdata.mach"]:0.00}: N1 {_sim["engines.1.n1_pct"]:0.0}% N2 {windmillN2:0.0}% " +
                         $"EGT {_sim["engines.1.egt_c"]:0} °C drag {-_sim["engines.1.thrust_n"] / 1000:0.0} kN");
        Assert.Equal((double)TurbofanState.Windmilling, State(1));
        Assert.InRange(windmillN2, 11, 20);              // enough for a windmill start (≥ 11 % N2)
        Assert.True(_sim["engines.1.thrust_n"] < 0);

        // QRH in-flight start: start switch FLT, start lever IDLE.
        _sim["controls.engine.1.start_switch"] = (double)EngineStartSwitch.Flight;
        _sim["controls.engine.1.fuel_control"] = 1;
        double relight = -1;
        for (double s = 0; s < 120 && relight < 0; s += 0.1)
        {
            _sim.Run(0.1, () => _sim.HoldAltitudeAndSpeed(3000, 250));
            if (State(1) == (double)TurbofanState.Running)
                relight = s;
        }
        output.WriteLine($"windmill relight: running after {relight:0.0} s, N1 {_sim["engines.1.n1_pct"]:0.0}%");
        Assert.InRange(relight, 20, 70);
        Assert.Equal(1.0, _sim["engines.1.igniters"] / 2);  // FLT fires both igniters
    }

    [Fact]
    public void NoRelightAboveTheStartEnvelope()
    {
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 10668 }, Math.PI / 2, TrimSpeed.FromMach(0.78));
        _sim["controls.engine.2.fuel_control"] = 0;
        _sim.Run(30, () => _sim.HoldPitch(2.5));
        _sim["controls.engine.2.start_switch"] = (double)EngineStartSwitch.Flight;
        _sim["controls.engine.2.fuel_control"] = 1;
        _sim.Run(30, () => _sim.HoldPitch(2.5));
        Assert.NotEqual((double)TurbofanState.Running, State(2));
        Assert.NotEqual((double)TurbofanState.Relight, State(2));
        Assert.Equal((double)TurbofanState.Running, State(1));
    }

    [Fact]
    public void PerEngineFeedStarvesOnlyTheEngineWhoseTankIsEmptyAndCrossfeedRelights()
    {
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3000 }, Math.PI / 2, TrimSpeed.Kcas(250));
        // Left main tank down to its unusable fuel plus 1 kg, centre tank empty: engine 1 starves, engine 2 does not.
        _sim["fuel.left.kg"] = 21;
        _sim.Run(10, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        output.WriteLine($"after 10 s: left {_sim["fuel.left.kg"]:0.00} kg, engine 1 state {State(1)}, engine 2 state {State(2)}");
        Assert.Equal((double)TurbofanState.FlameOut, State(1));
        Assert.Equal(0.0, _sim["engines.1.fuel_feed"]);
        Assert.InRange(_sim["fuel.left.kg"], 19.999, 20.001);  // unusable fuel stays in the tank
        Assert.Equal((double)TurbofanState.Running, State(2));

        // Crossfeed open: the right tank now feeds engine 1 and the FADEC auto-relight lights it again.
        _sim["controls.fuel.crossfeed"] = 1;
        double relight = -1;
        for (double s = 0; s < 120 && relight < 0; s += 0.1)
        {
            _sim.Run(0.1, () => _sim.HoldAltitudeAndSpeed(3000, 250));
            if (State(1) == (double)TurbofanState.Running)
                relight = s;
        }
        output.WriteLine($"crossfeed auto-relight after {relight:0.0} s");
        Assert.True(relight > 0, "auto-relight with the crossfeed open");
        Assert.Equal(1.0, _sim["engines.1.fuel_feed"]);
    }
}
