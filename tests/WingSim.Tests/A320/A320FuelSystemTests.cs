using System.Text.Json;
using WingSim.FlightDynamics.Initialization;
using WingSim.FlightDynamics.Propulsion;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// The A320 fuel system (<c>scripts/FuelSystem.cs</c>) against the published behaviour (FCOM DSC-28-20, public A320
/// fuel-system descriptions): centre tank first with the slats retracted (AUTO), wing tanks with the slats out, the inner
/// "full" stop and its 500 kg restart, the 5-minute stop after the centre low level, the 2-minute run after an engine
/// start, the outer-to-inner transfer when an inner tank reaches 750 kg (both wings, latched), gravity feed and
/// crossfeed, fuel used per engine and the imbalance warning. Quantities marked [est] in the script are checked as the
/// script states them, not as published values.
/// </summary>
public sealed class A320FuelSystemTests(ITestOutputHelper output) : IDisposable
{
    private readonly SimHarness _sim = A320Harness.Create();

    public void Dispose() => _sim.Dispose();

    private const double Altitude = 3000;

    private void Tanks(double outer, double inner, double centre, double? innerRight = null)
    {
        _sim["fuel.left_outer.kg"] = _sim["fuel.right_outer.kg"] = outer;
        _sim["fuel.left_inner.kg"] = inner;
        _sim["fuel.right_inner.kg"] = innerRight ?? inner;
        _sim["fuel.center.kg"] = centre;
    }

    private void Cruise()
    {
        var trim = _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = Altitude }, Math.PI / 2, TrimSpeed.Kcas(250));
        Assert.True(trim.Converged, trim.ToString());
    }

    private void Fly(double seconds) => _sim.Run(seconds, () => _sim.HoldAltitudeAndSpeed(Altitude, 250));

    private (double LeftOuter, double LeftInner, double Centre, double RightInner, double RightOuter) Read() =>
        (_sim["fuel.left_outer.kg"], _sim["fuel.left_inner.kg"], _sim["fuel.center.kg"], _sim["fuel.right_inner.kg"], _sim["fuel.right_outer.kg"]);

    [Fact]
    public void CentreTankFeedsFirstWithSlatsRetractedThenWingsWithSlatsOut()
    {
        Tanks(696, 4000, 3000);
        Cruise();
        var a = Read();
        Fly(60);
        var b = Read();
        output.WriteLine($"AUTO, clean, 60 s: centre −{a.Centre - b.Centre:0.0} kg, inners −{a.LeftInner - b.LeftInner:0.000}/−{a.RightInner - b.RightInner:0.000} kg");
        Assert.Equal(1, _sim["fuel.pump.ctr1.running"]);
        Assert.Equal(1, _sim["fuel.pump.ctr2.running"]);
        Assert.InRange(a.Centre - b.Centre, 15, 80);
        Assert.Equal(a.LeftInner, b.LeftInner, 9);
        Assert.Equal(a.RightInner, b.RightInner, 9);
        Assert.Equal(a.LeftOuter, b.LeftOuter, 9);

        // CONF 1: slats 18° → in AUTO the centre pumps stop and each engine burns its inner tank.
        _sim["controls.flaps.lever"] = 1;
        Fly(40);
        Assert.True(_sim["surfaces.slat.L.deg"] > 16);
        Assert.Equal(0, _sim["fuel.pump.ctr1.running"]);
        Assert.Equal(0, _sim["fuel.pump.ctr2.running"]);
        var c = Read();
        Fly(30);
        var d = Read();
        output.WriteLine($"AUTO, slats out, 30 s: centre −{c.Centre - d.Centre:0.000} kg, inners −{c.LeftInner - d.LeftInner:0.0}/−{c.RightInner - d.RightInner:0.0} kg");
        Assert.Equal(c.Centre, d.Centre, 9);
        Assert.True(c.LeftInner - d.LeftInner > 5 && c.RightInner - d.RightInner > 5);
        Assert.Equal(c.LeftInner - d.LeftInner, c.RightInner - d.RightInner, 0.5);

        // MAN: the pushbuttons run the centre pumps whatever the slats.
        _sim["controls.fuel.switches.center_mode"] = 0;
        Fly(1);
        Assert.Equal(1, _sim["fuel.pump.ctr1.running"]);
        var e = Read();
        Fly(20);
        Assert.True(e.Centre - Read().Centre > 5);
    }

    [Fact]
    public void AFullInnerTankStopsItsCentrePumpUntil500KgAreUsed()
    {
        double capacity = _sim["fuel.left_inner.capacity_kg"];
        Tanks(696, capacity, 3000, 4000);
        Cruise();
        _sim.Run(0.1);
        Assert.Equal(0, _sim["fuel.pump.ctr1.running"]);   // left inner full: overflow protection
        Assert.Equal(1, _sim["fuel.pump.ctr2.running"]);
        _sim["fuel.left_inner.kg"] = capacity - 490;       // 490 kg used: still stopped
        _sim.Run(0.1);
        Assert.Equal(0, _sim["fuel.pump.ctr1.running"]);
        _sim["fuel.left_inner.kg"] = capacity - 510;       // 510 kg used: restarts
        _sim.Run(0.1);
        Assert.Equal(1, _sim["fuel.pump.ctr1.running"]);
    }

    [Fact]
    public void CentrePumpsStopFiveMinutesAfterTheCentreLowLevel()
    {
        Tanks(696, 4000, 3000);
        Cruise();
        _sim["fuel.center.kg"] = 95;                        // below the low-level sensor from now on
        Fly(290);
        Assert.Equal(1, _sim["fuel.pump.ctr1.running"]);
        Fly(15);
        output.WriteLine($"centre {_sim["fuel.center.kg"]:0.0} kg (unusable {_sim["fuel.center.unusable_kg"]:0}) after 305 s below the low level");
        Assert.Equal(0, _sim["fuel.pump.ctr1.running"]);
        Assert.Equal(0, _sim["fuel.pump.ctr2.running"]);
        Assert.Equal(0, _sim["fuel.center_pumps_auto"]);
    }

    [Fact]
    public void OuterCellsTransferIntoTheInnerTanksWhenOneReaches750Kg()
    {
        Tanks(696, 760, 20, innerRight: 900);
        Cruise();
        double t = 0, innerAtLatch = double.NaN;
        while (_sim["fuel.transfer_latched"] < 0.5 && t < 120)
        {
            Assert.True(_sim["fuel.left_inner.kg"] > 749.9, "no transfer above 750 kg");
            Assert.Equal(696, _sim["fuel.left_outer.kg"], 9);
            Assert.Equal(696, _sim["fuel.right_outer.kg"], 9);
            _sim.Run(SimHarness.Dt, () => _sim.HoldAltitudeAndSpeed(Altitude, 250));
            innerAtLatch = _sim["fuel.left_inner.kg"];
            t += SimHarness.Dt;
        }
        output.WriteLine($"transfer valves latched after {t:0.0} s, left inner {innerAtLatch:0.00} kg");
        Assert.Equal(1, _sim["fuel.transfer_latched"]);
        Assert.InRange(innerAtLatch, 749, 750.1);
        var start = Read();
        Fly(5);
        Assert.Equal(1, _sim["fuel.valve.transfer.left"]);
        Assert.Equal(1, _sim["fuel.valve.transfer.right"]);   // both wings at once
        Fly(200);
        var end = Read();
        output.WriteLine($"after 205 s: outers {end.LeftOuter:0.0}/{end.RightOuter:0.0} kg, inners {start.LeftInner:0}→{end.LeftInner:0} / {start.RightInner:0}→{end.RightInner:0} kg");
        Assert.Equal(_sim["fuel.left_outer.unusable_kg"], end.LeftOuter, 6);
        Assert.Equal(_sim["fuel.right_outer.unusable_kg"], end.RightOuter, 6);
        Assert.True(end.LeftInner > start.LeftInner + 500, "the left outer cell's fuel reached the left inner tank");
        Assert.True(end.RightInner > start.RightInner + 500);
        // Latched: the valves stay open after the outer cells are empty.
        Assert.Equal(1, _sim["fuel.transfer_latched"]);
    }

    [Fact]
    public void GravityFeedWithFailedPumpsAndCrossfeedFromThePressurisedSide()
    {
        Tanks(696, 4000, 20);
        Cruise();
        _sim["failures.fuel.l1_pump.fail"] = _sim["failures.fuel.l2_pump.fail"] = 1;
        double l0 = _sim["fuel.left_inner.kg"];
        Fly(20);
        Assert.Equal(0, _sim["fuel.pump.l1.running"]);
        Assert.Equal(1.0, _sim["engines.1.running"]);           // gravity (suction) feed
        Assert.True(_sim["fuel.left_inner.kg"] < l0);

        _sim["controls.fuel.switches.crossfeed"] = 1;
        Fly(3);
        Assert.Equal(1, _sim["fuel.valve.crossfeed"]);
        Assert.Equal(1, _sim["fuel.crossfeed_open"]);
        l0 = _sim["fuel.left_inner.kg"];
        double r0 = _sim["fuel.right_inner.kg"];
        Fly(20);
        output.WriteLine($"X FEED, left pumps failed: left −{l0 - _sim["fuel.left_inner.kg"]:0.000} kg, right −{r0 - _sim["fuel.right_inner.kg"]:0.0} kg");
        Assert.Equal(l0, _sim["fuel.left_inner.kg"], 9);
        Assert.True(r0 - _sim["fuel.right_inner.kg"] > 5);
    }

    [Fact]
    public void EngineStartRunsTheCentrePumpsTwoMinutesAndResetsFuelUsed()
    {
        Tanks(696, 3000, 2000);
        _sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2, coldAndDark: true);
        _sim["controls.parking_brake"] = 1;
        _sim["controls.flaps.lever"] = 1;            // slats out for take-off: AUTO keeps the centre pumps off
        _sim.Run(30);
        Assert.True(_sim["surfaces.slat.L.deg"] > 16);
        Assert.Equal(0, _sim["fuel.pump.ctr1.running"]);

        _sim["controls.engine.1.start_switch"] = (double)EngineStartSwitch.Ground;
        double t = 0;
        while (_sim["engines.1.n2_pct"] < 25 && t < 60)
        {
            _sim.Run(0.1);
            t += 0.1;
        }
        _sim["controls.engine.1.master"] = 1;
        // engines.1.running, not .state: the imported ignition graph writes FlightGear's engine state into the latter.
        while (_sim["engines.1.running"] < 0.5 && t < 180)
        {
            _sim.Run(0.1);
            t += 0.1;
        }
        Assert.Equal(1, _sim["engines.1.running"]);
        _sim.Run(0.2);
        output.WriteLine($"engine 1 running after {t:0} s; FU1 {_sim["fuel.used.1.kg"]:0.00} kg");
        Assert.Equal(1, _sim["fuel.pump.ctr1.running"]);   // the 2-minute ground check
        Assert.Equal(1, _sim["systems.fuel.ctr_pump_cmd_on_eng_start"]);
        Assert.InRange(_sim["fuel.used.1.kg"], 0.01, 5);   // reset when the start began
        Assert.Equal(0, _sim["fuel.used.2.kg"]);

        double used = _sim["fuel.used.1.kg"];
        _sim.Run(110);
        Assert.Equal(1, _sim["fuel.pump.ctr1.running"]);
        double ff = _sim["engines.1.ff_kgph"];
        Assert.Equal(used + ff / 3600 * 110, _sim["fuel.used.1.kg"], 0.05 * ff / 3600 * 110 + 0.01);
        _sim.Run(15);
        Assert.Equal(0, _sim["fuel.pump.ctr1.running"]);   // 2 min elapsed, slats still out
    }

    [Fact]
    public void ImbalanceBeyondTheFcomLimitRaisesTheWarning()
    {
        Tanks(696, 5000, 20, innerRight: 3600);              // 1 400 kg, under the 1 546 kg limit at 5 000 kg
        Cruise();
        _sim.Run(0.1);
        output.WriteLine($"inner imbalance {_sim["fuel.imbalance.inner.kg"]:0} kg, limit {_sim["fuel.imbalance.inner.limit_kg"]:0} kg");
        Assert.Equal(1546, _sim["fuel.imbalance.inner.limit_kg"], 1.0);
        Assert.Equal(0, _sim["warnings.fuel_imbalance"]);
        _sim["fuel.right_inner.kg"] = 3300;                  // 1 700 kg
        _sim.Run(0.1);
        Assert.Equal(1, _sim["fuel.imbalance.inner.exceeded"]);
        Assert.Equal(1, _sim["warnings.fuel_imbalance"]);
    }

    /// <summary>
    /// The imported systems graph's fuel inputs that FlightGear's fuel.nas and core wrote are now produced by the script
    /// (no longer the interface's "pending" constants), and the graph's own fuel logic agrees with the script's.
    /// </summary>
    [Fact]
    public void TheGraphsPendingFuelInputsAreProducedByTheScript()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "data", "aircraft", A320Harness.Id, "systems", "interface.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var bus = _sim.Aircraft.Instance.Variables;
        var pending = new List<string>();
        foreach (var p in doc.RootElement.GetProperty("pending").EnumerateArray())
        {
            bool fuelNas = p.TryGetProperty("files", out var files) && files.EnumerateArray().Any(f => f.GetString()!.EndsWith("fuel.nas", StringComparison.Ordinal));
            string name = p.GetProperty("var").GetString()!;
            bool fuelCore = name.StartsWith("consumables.fuel.", StringComparison.Ordinal) || name.Contains("fuel_used_lbs", StringComparison.Ordinal);
            if (!fuelNas && !fuelCore)
                continue;
            Assert.True(bus.TryResolve(name, out var h), name);
            string owner = bus.Variables[h.Index].Owner;
            if (owner.Contains("pending:", StringComparison.Ordinal))
                pending.Add(name);
        }
        Assert.True(pending.Count == 0, "still pending: " + string.Join(", ", pending));

        // The graph's MODE SEL FAULT (centre ≥ 250 kg with a wing under 5 000 kg) from the levels the script feeds.
        Tanks(696, 3000, 2000);
        Cruise();
        _sim.Run(1);
        Assert.Equal(1, _sim["warnings.fuel_mode_sel_fault"]);
        Assert.Equal(1, _sim["systems.fuel.mode_fault"]);
        Assert.Equal(0, _sim["systems.fuel.quantity.left_wing_inner_low"]);
        _sim["fuel.left_inner.kg"] = 700;
        _sim.Run(1);
        Assert.Equal(1, _sim["systems.fuel.quantity.left_wing_inner_low"]);  // the graph's 1 650 lb = the script's 750 kg
        Assert.Equal(1, _sim["fuel.transfer_latched"]);
    }
}
