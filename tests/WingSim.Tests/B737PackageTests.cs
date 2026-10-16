namespace WingSim.Tests;

/// <summary>Package-level behaviour of the real 737 MAX 8 package (scripts, schedules, sequencing).</summary>
public sealed class B737PackageTests : IDisposable
{
    private readonly SimHarness _sim = new();

    public B737PackageTests() => _sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);

    public void Dispose() => _sim.Dispose();

    [Fact]
    public void PackageLoadsAndBusIsFrozen()
    {
        Assert.Equal("b737-max8", _sim.Aircraft.Package.Id);
        Assert.True(_sim.Aircraft.Instance.Variables.IsFrozen);
        Assert.True(_sim.Aircraft.Package.Animations.Bindings.Count > 50);
    }

    /// <summary>
    /// Research 14 A1 §7: every variable of each package's <c>failures.json</c> exists on its bus (a load error otherwise,
    /// checked here for every installed package and engine count) and every <c>failures.*</c> registered on the bus has a
    /// catalogue entry (a warning in the spec: here the catalogues are complete, so it is asserted). The engine controls
    /// of <c>cockpit.engineControls</c> resolve for every engine.
    /// </summary>
    [Theory]
    [InlineData("b737-max8", 2, 4)]
    [InlineData("kc135r", 4, 3)]
    [InlineData("e3a", 4, 3)]
    [InlineData("p3c", 4, 3)]
    [InlineData("e2d", 2, 3)]
    [InlineData("a320-214", 2, 3)]
    public void FailureCatalogMatchesTheBus(string id, int engines, int failuresPerEngine)
    {
        using var aircraft = new PackageHarness(id);
        var bus = aircraft.Aircraft.Instance.Variables;
        var catalog = aircraft.Package.Failures;
        Assert.Equal(engines * failuresPerEngine, catalog.Items.Count(i => i.Var.StartsWith("failures.engine.", StringComparison.Ordinal)));
        foreach (var item in catalog.Items)
            Assert.True(bus.TryResolve(item.Var, out _), $"{id}: {item.Var} is not registered");
        var uncatalogued = bus.Variables.Where(v => v.Name.StartsWith("failures.", StringComparison.Ordinal) && catalog.Find(v.Name) is null)
            .Select(v => v.Name).ToList();
        // The fire of an engine kind without a fire protection system is registered but deliberately not offered.
        uncatalogued.RemoveAll(n => n.EndsWith(".fire", StringComparison.Ordinal) && id != "b737-max8");
        Assert.True(uncatalogued.Count == 0, $"{id}: no catalogue entry for {string.Join(", ", uncatalogued)}");
        var layout = Engine.Input.CockpitLayout.Create(aircraft.Package.Manifest, bus);
        Assert.Equal(engines, layout.Engines);
        Assert.NotEmpty(layout.EngineControls);
        Assert.All(layout.EngineControls, c => Assert.Equal(c.PerEngine ? engines : 1, c.Handles.Count));
    }

    [Fact]
    public void FlapsFollowLeverAtActuatorRate()
    {
        _sim["controls.flaps.lever"] = 3; // flaps 5: segments UP→1 8 s, 1→2 3 s, 2→5 4 s
        _sim.Run(8.0);
        Assert.Equal(1.0, _sim["surfaces.flap.L.deg"], 2);
        _sim.Run(7.0);
        Assert.Equal(5.0, _sim["surfaces.flap.R.deg"], 2);
        Assert.Equal(50.0, _sim["surfaces.slat.L.pct"], 6);
    }

    [Fact]
    public void RightWheelRaisesRightSpoilersAndLeftAileronDown()
    {
        _sim["controls.roll"] = 1.0;
        _sim.Run(2.0);
        Assert.Equal(15.0, _sim["surfaces.aileron.L.deg"], 6);
        Assert.Equal(-20.0, _sim["surfaces.aileron.R.deg"], 6);
        Assert.True(_sim["surfaces.spoiler.R2.deg"] > 30);      // flight spoiler
        Assert.Equal(0.0, _sim["surfaces.spoiler.R1.deg"], 6);  // outermost panel is a ground spoiler
        Assert.Equal(0.0, _sim["surfaces.spoiler.L2.deg"], 6);
    }

    [Fact]
    public void WingFlexesUnderLiftAndSettles()
    {
        // Parked: the bones show the 3D model's ground shape once the ringing of the 5 cm settling drop
        // (ζ ≈ 2 % on the ground) has died out.
        _sim.Run(10.0);
        double groundTip = _sim["structure.wing.L.tip_deflection_ground_m"];
        Assert.InRange(groundTip, -0.01, 0.01);
        Assert.InRange(_sim["structure.wing.L.tip_deflection_m"], -0.15, -0.03); // droop vs the jig shape

        // One extra g of lift spread like the wing's own lift (test knob of structure.beam).
        _sim["structure.wing.lift_load"] = 1.0;
        _sim.Run(30.0);
        var beam = _sim.Aircraft.FlightModel.Component<WingSim.FlightDynamics.Structures.StructureBeamComponent>("wing");
        double mass = _sim["mass.total_kg"], fuel = _sim["fuel.left.kg"];
        var liftOnly = beam.Left.SolveStatic(0, 0.5 * mass * 9.80665, fuel);
        double tip = _sim["structure.wing.L.tip_deflection_ground_m"] - groundTip;
        Assert.Equal(liftOnly.TipDeflection, tip, 0.03 * liftOnly.TipDeflection);
        Assert.InRange(tip, 0.5, 1.0);
        Assert.Equal(tip, _sim["structure.wing.R.tip_deflection_ground_m"] - groundTip, 1e-3);
        Assert.True(Math.Abs(beam.Left.TipVelocity) < 0.01); // settled

        // The bone chain (10 segments + winglet) carries the slope change of the tip.
        double tipSlope = 0;
        for (int i = 1; i <= 11; i++)
            tipSlope += _sim[$"structure.wing.L.bend.{i:00}"];
        Assert.Equal(liftOnly.TipSlope, tipSlope, 0.08 * liftOnly.TipSlope); // 6 retained modes vs the exact static slope
    }
}
