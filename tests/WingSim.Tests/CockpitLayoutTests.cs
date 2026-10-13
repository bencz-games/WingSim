using System.Globalization;
using System.Text;
using WingSim.Aircraft.Packages;
using WingSim.Engine.Input;
using WingSim.Engine.UI;
using WingSim.Sdk.Variables;

namespace WingSim.Tests;

/// <summary>
/// Package-driven cockpit description (<c>cockpit</c>, <c>cameras</c>, <c>hud</c>, <c>startConditions</c> in
/// <c>package.json</c>): parsing, defaults, the generic HUD for any engine count and the flap lever travel.
/// </summary>
public sealed class CockpitLayoutTests : IDisposable
{
    private static readonly string[] B737Detents = ["UP", "1", "2", "5", "10", "15", "25", "30", "40"];
    private static readonly double[] B737TrimRange = [0.0, 17.0];
    private static readonly string[] InstalledAB = ["a", "b"];
    private static readonly string[] TwoPositionFlaps = ["UP", "DOWN"];

    private readonly string _root =Path.Combine(Path.GetTempPath(), "wingsim-cockpit-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    /// <summary>A minimal package on disk with <paramref name="extra"/> appended to its manifest.</summary>
    private string WritePackage(string id, string extra)
    {
        string dir = Path.Combine(_root, id);
        Directory.CreateDirectory(Path.Combine(dir, "model"));
        File.WriteAllText(Path.Combine(dir, "model", "model.glb"), "");
        File.WriteAllText(Path.Combine(dir, "variables.json"), "[]");
        File.WriteAllText(Path.Combine(dir, "animations.json"), "{ \"bindings\": [] }");
        File.WriteAllText(Path.Combine(dir, "package.json"), $$"""
            { "id": "{{id}}", "name": "Test {{id}}", "category": "test" {{extra}} }
            """);
        return dir;
    }

    [Fact]
    public void NewSectionsParse()
    {
        var m = AircraftPackage.Load(WritePackage("quad", """
            , "cockpit": { "engines": 4, "flapDetents": ["UP", "1", "2", "5", "10", "15", "25", "30", "40"],
                           "speedbrake": true, "trimUnit": "u" },
              "cameras": { "cockpitEye": [-3.3, -0.55, -0.6], "chaseDistance": 60, "tailDistance": 45, "orbitDistance": 70 },
              "hud": [ { "label": "TQ", "var": "engines.{n}.torque_pct", "format": "0" } ],
              "startConditions": { "approach": { "kcas": 125 }, "cruise": { "altitudeFt": 25000, "kcas": 280 } }
            """)).Manifest;

        Assert.Equal(4, m.Cockpit!.Engines);
        Assert.Equal(9, m.Cockpit.FlapDetents!.Count);
        Assert.Equal("40", m.Cockpit.FlapDetents[8]);
        Assert.True(m.Cockpit.Speedbrake);
        Assert.Equal("u", m.Cockpit.TrimUnit);
        Assert.Equal(new[] { -3.3, -0.55, -0.6 }, m.Cameras!.CockpitEye!);
        Assert.Equal(60, m.Cameras.ChaseDistance);
        Assert.Equal(45, m.Cameras.TailDistance);
        Assert.Equal(70, m.Cameras.OrbitDistance);
        var item = Assert.Single(m.Hud!);
        Assert.Equal(("TQ", "engines.{n}.torque_pct", "0", false), (item.Label, item.Var, item.Format, item.Total));
        Assert.Equal(125, m.StartConditions!.Approach!.Kcas);
        Assert.Equal(3, m.StartConditions.Approach.GlidePathDeg); // unspecified fields keep their defaults
        Assert.Equal(280, m.StartConditions.Cruise!.Kcas);
        Assert.Null(m.StartConditions.Cruise.Mach);
    }

    [Fact]
    public void SectionsAreOptional()
    {
        var m = AircraftPackage.Load(WritePackage("bare", "")).Manifest;
        Assert.Null(m.Cockpit);
        Assert.Null(m.Cameras);
        Assert.Null(m.Hud);
        Assert.Null(m.StartConditions);
    }

    [Theory]
    [InlineData(""", "cockpit": { "engines": 0 }""")]
    [InlineData(""", "cockpit": { "flapDetents": [] }""")]
    [InlineData(""", "cockpit": { "trimRange": [5, 1] }""")]
    [InlineData(""", "cameras": { "cockpitEye": [1, 2] }""")]
    [InlineData(""", "cameras": { "chaseDistance": -5 }""")]
    [InlineData(""", "dimensions": { "span": 35.9, "length": 0, "height": 12 }""")]
    [InlineData(""", "dimensions": { "span": 3590, "length": 3952, "height": 1229 }""")] // centimetres
    [InlineData(""", "hud": [ { "label": "N1" } ]""")]
    [InlineData(""", "cockpit": { "engine": 2 }""")] // typo: unknown members are rejected
    [InlineData(""", "startConditions": { "cruise": { "altitudeFt": 0 } }""")]
    public void InvalidSectionsFailAtLoad(string extra)
    {
        string dir = WritePackage("bad", extra);
        Assert.Throws<PackageException>(() => AircraftPackage.Load(dir));
    }

    [Fact]
    public void The737PackageDescribesItsCockpit()
    {
        var m = AircraftPackage.Load(Path.Combine(AppContext.BaseDirectory, "data", "aircraft", "b737-max8")).Manifest;
        Assert.Equal(2, m.Cockpit!.Engines);
        Assert.Equal(B737Detents, m.Cockpit.FlapDetents!);
        Assert.Equal(B737TrimRange, m.Cockpit.TrimRange!);
        Assert.Equal(new[] { -3.3, -0.55, -0.6 }, m.Cameras!.CockpitEye!);
        // Distances are left to the size-preserving framing law (AircraftViewGeometry.FramingRadius).
        Assert.Equal((null, null, null), (m.Cameras.ChaseDistance, m.Cameras.TailDistance, m.Cameras.OrbitDistance));
        Assert.Equal((35.92, 39.52), (m.Dimensions!.Span, m.Dimensions.Length));
    }

    [Fact]
    public void InstalledPackagesAreFolderWithAManifest()
    {
        WritePackage("b", "");
        WritePackage("a", "");
        Directory.CreateDirectory(Path.Combine(_root, "under-construction", "model"));
        Assert.Equal(InstalledAB, AircraftPackage.FindInstalled(_root));
        Assert.Empty(AircraftPackage.FindInstalled(Path.Combine(_root, "missing")));
    }

    [Fact]
    public void DefaultsComeFromTheBus()
    {
        var bus = FakeBus(engines: 3, speedbrakeAndTrim: false);
        var layout = CockpitLayout.Create(new PackageManifest(), bus);
        Assert.Equal(3, layout.Engines);
        Assert.Equal(TwoPositionFlaps, layout.FlapDetents);
        Assert.False(layout.HasSpeedbrake);
        Assert.Equal("", layout.TrimUnit);
        Assert.True(double.IsNegativeInfinity(layout.TrimMin) && double.IsPositiveInfinity(layout.TrimMax));
        Assert.Same(CockpitLayout.DefaultHud, layout.Hud);

        // A package that declares a speedbrake but publishes no lever has none.
        var declared = new PackageManifest { Cockpit = new CockpitSection { Speedbrake = true } };
        Assert.False(CockpitLayout.Create(declared, bus).HasSpeedbrake);
        Assert.True(CockpitLayout.Create(new PackageManifest(), FakeBus(2)).HasSpeedbrake);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(4)]
    [InlineData(1)]
    public void FlapLeverStaysOnItsDetents(int detents)
    {
        var names = Enumerable.Range(0, detents).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToList();
        var layout = CockpitLayout.Create(new PackageManifest { Cockpit = new CockpitSection { FlapDetents = names } }, FakeBus(2));
        Assert.Equal(detents - 1, layout.FlapLeverMax);

        double lever = 0;
        for (int i = 0; i < detents + 3; i++)
            lever = layout.StepFlapLever(lever, +1);
        Assert.Equal(detents - 1, lever);
        Assert.Equal(names[^1], layout.FlapName(lever));
        Assert.Equal(names[^1], layout.FlapName(40)); // a stray value shows the nearest detent
        for (int i = 0; i < detents + 3; i++)
            lever = layout.StepFlapLever(lever, -1);
        Assert.Equal(0, lever);
        Assert.Equal(names[0], layout.FlapName(-2));
        Assert.Equal(Math.Min(1, detents - 1), layout.StepFlapLever(0.4, +1)); // steps from the nearest detent
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void HudShowsEveryEngine(int engines)
    {
        var bus = FakeBus(engines);
        for (int n = 1; n <= engines; n++)
        {
            bus[$"engines.{n}.n1_pct"] = 20 + n;
            bus[$"engines.{n}.thrust_n"] = 1000 * n;
            bus[$"engines.{n}.ff_kgph"] = 100 * n;
        }
        var manifest = new PackageManifest { Cockpit = new CockpitSection { Engines = engines } };
        string text = Compose(bus, manifest);

        string n1 = string.Concat(Enumerable.Range(1, engines).Select(n => FormattableString.Invariant($" {20 + n,5:0.0}")));
        int sum = engines * (engines + 1) / 2;
        Assert.Contains(FormattableString.Invariant($"N1{n1} %   THR {sum,5:0.0} kN   FF {100 * sum,5:0} kg/h   FUEL"), text, StringComparison.Ordinal);
    }

    [Fact]
    public void HudFollowsThePackageList()
    {
        var bus = FakeBus(4, extra: ["engines.{n}.torque_pct", "engines.{n}.rpm"]);
        for (int n = 1; n <= 4; n++)
        {
            bus[$"engines.{n}.torque_pct"] = 80 + n;
            bus[$"engines.{n}.rpm"] = 1020;
        }
        var manifest = new PackageManifest
        {
            Hud =
            [
                new HudItem { Label = "TQ", Var = "engines.{n}.torque_pct", Format = "0", Unit = "%" },
                new HudItem { Label = "RPM", Var = "engines.{n}.rpm", Format = "0" },
                new HudItem { Label = "EGT", Var = "engines.{n}.egt_c", Format = "0" }, // not published: dropped
            ],
        };
        string text = Compose(bus, manifest);
        Assert.Contains("TQ    81    82    83    84 %   RPM  1020  1020  1020  1020   FUEL", text, StringComparison.Ordinal);
        Assert.DoesNotContain("EGT", text, StringComparison.Ordinal);
        Assert.DoesNotContain("N1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void HudShowsFlapNamesAndLeavesOutMissingSystems()
    {
        var bus = FakeBus(2, speedbrakeAndTrim: false);
        bus["controls.flaps.lever"] = 2;
        var manifest = new PackageManifest { Cockpit = new CockpitSection { FlapDetents = ["UP", "TO", "LDG"] } };
        string text = Compose(bus, manifest);
        Assert.Contains("FLAP LEVER LDG   GEAR DOWN", text, StringComparison.Ordinal); // no flap/slat surfaces published
        Assert.DoesNotContain("SPDBRK", text, StringComparison.Ordinal);
        Assert.DoesNotContain("TRIM", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ComposeAllocatesNothing()
    {
        var bus = FakeBus(4);
        var hud = new FlightDataHud(bus, CockpitLayout.Create(new PackageManifest(), bus));
        var text = new StringBuilder(4096);
        hud.Compose(text);
        long bytes = AllocationAssert.SteadyState(() =>
        {
            for (int i = 0; i < 50; i++)
            {
                text.Clear();
                hud.Compose(text);
            }
        });
        Assert.Equal(0, bytes);
    }

    /// <summary>
    /// The 737 readout is unchanged: the package-driven HUD reproduces the former hard-coded format exactly
    /// on the real package's bus.
    /// </summary>
    [Fact]
    public void The737ReadoutIsUnchanged()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["controls.flaps.lever"] = 3;
        sim["controls.throttle.1"] = 0.4;
        sim["controls.throttle.2"] = 0.4;
        sim.Run(3);
        var bus = sim.Aircraft.Instance.Variables;
        string text = Compose(bus, sim.Aircraft.Package.Manifest);

        var c = CultureInfo.InvariantCulture;
        double v(string name) => bus[name];
        double gear = v("gear.position");
        string gearText = gear >= 0.999 ? "DOWN" : gear <= 0.001 ? "UP" : "TRANSIT";
        string wow = $"{(v("gear.main.L.wow") > 0.5 ? "L" : "-")}{(v("gear.nose.wow") > 0.5 ? "N" : "-")}{(v("gear.main.R.wow") > 0.5 ? "R" : "-")}";
        string[] flapNames = ["UP", "1", "2", "5", "10", "15", "25", "30", "40"];
        string expected =
            string.Create(c, $"N1 {v("engines.1.n1_pct"),5:0.0} {v("engines.2.n1_pct"),5:0.0} %   THR {(v("engines.1.thrust_n") + v("engines.2.thrust_n")) / 1000,5:0.0} kN   FF {v("engines.1.ff_kgph") + v("engines.2.ff_kgph"),5:0} kg/h   ") +
            string.Create(c, $"FUEL {v("fuel.total_kg"),6:0} kg   GW {v("mass.total_kg") / 1000:0.0} t\n") +
            string.Create(c, $"FLAP LEVER {flapNames[(int)Math.Round(v("controls.flaps.lever"))]} -> flaps {v("surfaces.flap.L.deg"):0.0}°  slats {v("surfaces.slat.L.pct"):0}%   GEAR {gearText}  [{wow}]   ") +
            string.Create(c, $"SPDBRK {(v("controls.speedbrake.lever") > 1.05 ? "UP" : v("controls.speedbrake.lever") > 0.5 ? "FLT" : "DN")}   COL 0 %   TRIM {v("controls.stab_trim"):0.0}u");
        Assert.Contains(expected, text, StringComparison.Ordinal);
        Assert.Contains("FLAP LEVER 5 -> flaps", text, StringComparison.Ordinal);
    }

    private static string Compose(VariableBus bus, PackageManifest manifest)
    {
        var hud = new FlightDataHud(bus, CockpitLayout.Create(manifest, bus));
        var text = new StringBuilder();
        hud.Compose(text);
        return text.ToString();
    }

    /// <summary>The standard variables the HUD reads, with <paramref name="engines"/> turbofan-style engines.</summary>
    private static VariableBus FakeBus(int engines, bool speedbrakeAndTrim = true, string[]? extra = null)
    {
        var bus = new VariableBus();
        foreach (string name in (string[])["airdata.ias_kt", "airdata.mach", "motion.groundspeed_kt", "airdata.altitude_ft", "airdata.vs_fpm",
                     "airdata.height_agl_m", "attitude.heading_deg", "attitude.pitch_deg", "attitude.roll_deg", "airdata.alpha_deg",
                     "motion.load_factor", "fuel.total_kg", "mass.total_kg", "controls.flaps.lever", "gear.main.L.wow", "gear.main.R.wow", "gear.nose.wow"])
            bus.Register(name);
        bus.Register("gear.position", "", 1);
        if (speedbrakeAndTrim)
        {
            bus.Register("controls.speedbrake.lever");
            bus.Register("controls.stab_trim");
        }
        for (int n = 1; n <= engines; n++)
        {
            foreach (string template in (string[])["controls.throttle.{n}", "engines.{n}.n1_pct", "engines.{n}.thrust_n", "engines.{n}.ff_kgph", .. extra ?? []])
                bus.Register(CockpitLayout.EngineVariable(template, n));
        }
        bus.Freeze();
        return bus;
    }
}
