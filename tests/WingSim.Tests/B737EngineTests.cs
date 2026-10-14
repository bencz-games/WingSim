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

    // ---- Failures (research 14 A1 §3.3; failures.engine.N.*) -------------------------------------------------------------

    /// <summary>
    /// A seizure stops the rotors (N1 below 1 % within 3 s), the locked fan drags more than a windmilling one at the same
    /// dynamic pressure, and the spool's angular momentum goes into the airframe: the reaction torque −dh/dt integrated
    /// over the stop equals the momentum h₀ the spool had (doc 10 §2.4, within 5 %).
    /// </summary>
    [Fact]
    public void SeizedEngineStopsAndDragsMoreThanWindmilling()
    {
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3000 }, Math.PI / 2, TrimSpeed.Kcas(250));
        _sim["controls.engine.2.fuel_control"] = 0;                       // the reference: a windmilling engine
        _sim.Run(60, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        Assert.Equal((double)TurbofanState.Windmilling, State(2));

        var engine = _sim.Aircraft.FlightModel.Components.OfType<TurbofanComponent>().First(e => e.Definition.Index == 1);
        var h0 = engine.AngularMomentumBody;
        _sim["failures.engine.1.seize"] = 1;
        var impulse = WingSim.Core.Mathematics.Vec3d.Zero;
        double stopTime = double.NaN;
        for (int i = 0; i < 4 * 240; i++)
        {
            _sim.HoldAltitudeAndSpeed(3000, 250);
            _sim.Aircraft.Step(SimHarness.Dt);
            impulse += engine.SpoolReactionTorque * SimHarness.Dt;
            if (double.IsNaN(stopTime) && _sim["engines.1.n1_pct"] < 1)
                stopTime = i * SimHarness.Dt;
        }
        double windmill = _sim["engines.2.thrust_n"], seized = _sim["engines.1.thrust_n"];
        output.WriteLine($"seizure: N1 < 1 % after {stopTime:0.00} s; drag {-seized / 1000:0.00} kN seized vs {-windmill / 1000:0.00} kN windmilling; " +
                         $"h0 {h0.Length:0} N·m·s, ∫−dh/dt dt {impulse.Length:0} N·m·s");
        Assert.Equal((double)TurbofanState.Seized, State(1));
        Assert.InRange(stopTime, 0, 3);
        Assert.Equal(0.0, _sim["engines.1.n2_pct"]);
        Assert.True(seized < windmill && windmill < 0, "a locked fan is more drag than a windmilling one");
        Assert.Equal(1.0, impulse.Length / h0.Length, 0.05);
        Assert.True(WingSim.Core.Mathematics.Vec3d.Dot(impulse, h0) > 0, "the airframe takes the spool's momentum in its direction");
    }

    /// <summary>
    /// A flame-out failure: combustion stops with the start lever at IDLE (state FLAME-OUT, the EEC fires the igniters),
    /// the engine runs down and windmills; once repaired the auto-relight brings it back inside the start envelope.
    /// </summary>
    [Fact]
    public void FlameoutFailureWindmillsAndRelightsOnceRepaired()
    {
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3000 }, Math.PI / 2, TrimSpeed.Kcas(250));
        _sim["failures.engine.1.flameout"] = 1;
        _sim.Run(20, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        Assert.Equal((double)TurbofanState.FlameOut, State(1));
        Assert.Equal(1.0, _sim["engines.1.ignition"]);                  // auto-relight tries, but nothing burns
        Assert.True(_sim["engines.1.n2_pct"] < 45, $"N2 {_sim["engines.1.n2_pct"]:0.0} % runs down");
        Assert.Equal((double)TurbofanState.Running, State(2));

        _sim["failures.engine.1.flameout"] = 0;
        double relight = -1;
        for (double t = 0; t < 90 && relight < 0; t += 0.1)
        {
            _sim.Run(0.1, () => _sim.HoldAltitudeAndSpeed(3000, 250));
            if (State(1) == (double)TurbofanState.Running)
                relight = t;
        }
        output.WriteLine($"flame-out repaired: running again after {relight:0.0} s");
        Assert.InRange(relight, 1, 70);
    }

    /// <summary>
    /// Partial power loss: with 50 % of the range above idle lost, full thrust lever gives the N1 half-way between idle and
    /// the EEC maximum, with a hotter EGT than a healthy engine would show at that N1.
    /// </summary>
    [Fact]
    public void PartialPowerLossCapsN1AndRaisesEgt()
    {
        _sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        _sim["controls.parking_brake"] = 1;
        _sim["failures.engine.1.thrust_loss"] = 0.5;
        _sim["controls.throttle.1"] = _sim["controls.throttle.2"] = 1;
        _sim.Run(25);
        double n1Max = _sim["engines.1.n1_max_pct"], idle = 21;
        double n1 = _sim["engines.1.n1_pct"], healthy = _sim["engines.2.n1_pct"];
        output.WriteLine($"thrust loss 50 %: N1 {n1:0.0} % (healthy {healthy:0.0} %), EGT {_sim["engines.1.egt_c"]:0} °C vs {_sim["engines.2.egt_c"]:0} °C, " +
                         $"thrust {_sim["engines.1.thrust_n"] / 1000:0.0} / {_sim["engines.2.thrust_n"] / 1000:0.0} kN");
        Assert.InRange(n1, idle + 0.45 * (n1Max - idle), idle + 0.55 * (n1Max - idle));
        Assert.InRange(healthy, 99.5, 100.5);
        // The healthy engine's EGT taken down the working line (5.2 °C per % N1) to engine 1's N1, plus the degradation.
        double healthyAtN1 = _sim["engines.2.egt_c"] - 5.2 * (healthy - n1);
        Assert.InRange(_sim["engines.1.egt_c"] - healthyAtN1, 60, 90);   // 150 °C × 0.5 [est]
        Assert.True(_sim["engines.1.thrust_n"] < 0.6 * _sim["engines.2.thrust_n"]);
    }

    /// <summary>
    /// Engine fire and the fire protection script (737 FCOM 8.20): warning after the detection delay, bell, the engine
    /// keeps running until the fire switch is pulled (fuel shutoff), a bottle discharged into the nacelle puts the fire
    /// out (a seeded draw per bottle; the second one if the warning persists), the warning goes out and the bottles show
    /// discharged.
    /// </summary>
    [Fact]
    public void EngineFireWarnsShutsOffWithTheFireSwitchAndTheBottlePutsItOut()
    {
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3000 }, Math.PI / 2, TrimSpeed.Kcas(250));
        double egtBefore = _sim["engines.2.egt_c"];
        _sim["failures.engine.2.fire"] = 1;
        _sim.Run(0.5, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        Assert.Equal(0.0, _sim["warnings.engine.2.fire"]);              // the loop needs a second to respond
        _sim.Run(1, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        Assert.Equal(1.0, _sim["warnings.engine.2.fire"]);
        Assert.Equal(1.0, _sim["warnings.fire_bell"]);
        Assert.Equal(0.0, _sim["warnings.engine.1.fire"]);
        _sim["controls.fire.bell_cutout"] = 1;
        _sim.Run(10, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        Assert.Equal(0.0, _sim["warnings.fire_bell"]);                  // silenced, the light stays
        Assert.Equal(1.0, _sim["warnings.engine.2.fire"]);
        Assert.Equal((double)TurbofanState.Running, State(2));          // a fire does not stop the engine by itself
        Assert.True(_sim["engines.2.egt_c"] > egtBefore + 50);

        // Fire switch pulled: the fuel shutoff valve closes and the engine runs down; then rotate to discharge bottle L.
        _sim["controls.engine.2.fire_handle"] = 1;
        _sim.Run(2, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        Assert.Equal((double)TurbofanState.Shutdown, State(2));
        _sim["controls.engine.2.fire_discharge"] = 1;
        _sim.Run(3, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        Assert.Equal(0.0, _sim["controls.engine.2.fire_discharge"]);    // the switch springs back
        Assert.Equal(1.0, _sim["fire.bottle.L.discharged"]);
        Assert.Equal(0.0, _sim["fire.bottle.R.discharged"]);
        // FCOM: if the warning persists after 30 s, rotate to the other bottle (each succeeds with p = 0.9, fuel off [est]).
        _sim.Run(30, () => _sim.HoldAltitudeAndSpeed(3000, 250));
        bool firstBottle = _sim["warnings.engine.2.fire"] == 0;
        if (!firstBottle)
        {
            _sim["controls.engine.2.fire_discharge"] = 2;
            _sim.Run(3, () => _sim.HoldAltitudeAndSpeed(3000, 250));
            Assert.Equal(1.0, _sim["fire.bottle.R.discharged"]);
        }
        output.WriteLine($"engine 2 fire out with the {(firstBottle ? "first" : "second")} bottle (seeded draw)");
        Assert.Equal(0.0, _sim["failures.engine.2.fire"]);
        Assert.Equal(0.0, _sim["warnings.engine.2.fire"]);

        // A reset is a new aircraft: switches in, bottles recharged.
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3000 }, Math.PI / 2, TrimSpeed.Kcas(250));
        Assert.Equal(0.0, _sim["fire.bottle.L.discharged"]);
        Assert.Equal(0.0, _sim["controls.engine.2.fire_handle"]);
    }
}
