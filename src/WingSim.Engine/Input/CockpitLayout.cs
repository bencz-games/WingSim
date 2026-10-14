using System.Globalization;
using WingSim.Packages;
using WingSim.Sdk.Variables;

namespace WingSim.Engine.Input;

/// <summary>
/// The loaded package's <c>cockpit</c> and <c>hud</c> sections with every default filled in from the bus.
/// The generic keyboard input and the text HUD only ever read this, so they never assume an aircraft type:
/// the number of thrust levers, the flap detents and the trim travel all come from the package.
/// </summary>
public sealed class CockpitLayout
{
    /// <summary>Flap lever of a package that has one but names no detents: two positions.</summary>
    private static readonly string[] DefaultFlapDetents = ["UP", "DOWN"];

    /// <summary>
    /// Engine readout of a package without a <c>hud</c> list: what every <c>propulsion.turbofan</c> publishes
    /// (N1 per engine, total thrust, total fuel flow). Items whose variables are absent are dropped.
    /// </summary>
    public static readonly IReadOnlyList<HudItem> DefaultHud =
    [
        new() { Label = "N1", Var = "engines.{n}.n1_pct", Format = "0.0", Unit = "%" },
        new() { Label = "THR", Var = "engines.{n}.thrust_n", Format = "0.0", Unit = "kN", Scale = 0.001, Total = true },
        new() { Label = "FF", Var = "engines.{n}.ff_kgph", Format = "0", Unit = "kg/h", Total = true },
    ];

    private CockpitLayout(int engines, IReadOnlyList<string> flapDetents, bool speedbrake, bool speedbrakeArm, string trimUnit,
        double trimMin, double trimMax, double trimRate, IReadOnlyList<HudItem> hud)
    {
        HasSpeedbrakeArm = speedbrake && speedbrakeArm;
        Engines = engines;
        FlapDetents = flapDetents;
        HasSpeedbrake = speedbrake;
        TrimUnit = trimUnit;
        TrimMin = trimMin;
        TrimMax = trimMax;
        TrimRate = trimRate;
        Hud = hud;
    }

    /// <summary>Number of thrust levers (<c>controls.throttle.1..N</c>).</summary>
    public int Engines { get; }

    /// <summary>Flap lever detent names, indexed by the lever value.</summary>
    public IReadOnlyList<string> FlapDetents { get; }

    /// <summary>Highest flap lever position.</summary>
    public int FlapLeverMax => FlapDetents.Count - 1;

    public bool HasSpeedbrake { get; }

    /// <summary>The speedbrake lever has an ARMED detent (lever value −1).</summary>
    public bool HasSpeedbrakeArm { get; }
    public string TrimUnit { get; }

    /// <summary>Trim switch stops (infinite when the package declares none).</summary>
    public double TrimMin { get; }
    public double TrimMax { get; }

    /// <summary>Trim switch speed, units/s.</summary>
    public double TrimRate { get; }

    /// <summary>Rudder trim travel either side (<c>controls.rudder_trim</c>), units; 0 = the package has no rudder trim.</summary>
    public double RudderTrimRange { get; private init; }

    /// <summary>Rudder trim speed while held, units/s.</summary>
    public double RudderTrimRate { get; private init; } = 1.0;

    /// <summary>The thrust lever quadrant: detents, capture, reverse interlock, autothrottle style.</summary>
    public ThrustLeverLayout ThrustLevers { get; private init; } = ThrustLeverLayout.Free;

    private readonly EngineControl[] _engineControls = [];

    /// <summary>Engine start and fuel controls of the package (start levers, masters, start switches, condition levers).</summary>
    public IReadOnlyList<EngineControl> EngineControls
    {
        get => _engineControls;
        private init
        {
            _engineControls = [.. value];
            PrimaryToggle = Array.Find(_engineControls, c => c.Kind == EngineControlKind.Toggle);
            PrimarySelector = Array.Find(_engineControls, c => c.Kind == EngineControlKind.Selector);
        }
    }

    /// <summary>The engine controls as a span (per-frame loops without an enumerator allocation).</summary>
    public ReadOnlySpan<EngineControl> EngineControlSpan => _engineControls;

    /// <summary>The first two-position control (start lever / ENG MASTER), or null: what <c>EngineControlToggleN</c> moves.</summary>
    public EngineControl? PrimaryToggle { get; private set; }

    /// <summary>The first multi-position control (start switch / condition lever), or null: what <c>EngineControlNext/PrevN</c> move.</summary>
    public EngineControl? PrimarySelector { get; private set; }

    public IReadOnlyList<HudItem> Hud { get; }

    /// <summary>Resolves the layout for a package whose variables are on <paramref name="bus"/>.</summary>
    public static CockpitLayout Create(PackageManifest manifest, VariableBus bus)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(bus);
        var c = manifest.Cockpit;
        int engines = c?.Engines ?? CountEngines(bus);
        IReadOnlyList<string> detents = c?.FlapDetents is { Count: > 0 } names ? names.ToArray() : DefaultFlapDetents;
        bool speedbrake = (c?.Speedbrake ?? true) && bus.TryResolve("controls.speedbrake.lever", out _);
        double min = c?.TrimRange is [var lo, var hi] ? lo : double.NegativeInfinity;
        double max = c?.TrimRange is [_, var top] ? top : double.PositiveInfinity;
        bool rudderTrim = c?.RudderTrimRange > 0 && bus.TryResolve("controls.rudder_trim", out _);
        return new CockpitLayout(engines, detents, speedbrake, c?.SpeedbrakeArm ?? false, c?.TrimUnit ?? "", min, max, c?.TrimRate ?? 0.3,
            manifest.Hud is { } hud ? hud.ToArray() : DefaultHud)
        {
            RudderTrimRange = rudderTrim ? c!.RudderTrimRange : 0,
            RudderTrimRate = c?.RudderTrimRate ?? 1.0,
            ThrustLevers = ThrustLeverLayout.From(c?.ThrustLevers),
            EngineControls = ResolveEngineControls(c?.EngineControls, engines, bus),
        };
    }

    /// <summary>The package's engine controls whose variables exist on the bus (all of them after the load-time check).</summary>
    private static EngineControl[] ResolveEngineControls(List<EngineControlDefinition>? definitions, int engines, VariableBus bus)
    {
        if (definitions is null)
            return [];
        var list = new List<EngineControl>();
        foreach (var d in definitions)
        {
            int count = d.PerEngine ? Math.Max(1, engines) : 1;
            var handles = new VarHandle[count];
            var labels = new string[count];
            bool complete = true;
            for (int i = 0; i < count; i++)
            {
                string name = d.PerEngine ? EngineVariable(d.Var, i + 1) : d.Var;
                complete &= bus.TryResolve(name, out handles[i]);
                labels[i] = d.PerEngine ? EngineVariable(d.Label, i + 1) : d.Label;
            }
            if (complete)
                list.Add(new EngineControl(d, handles, labels));
        }
        return [.. list];
    }

    /// <summary>Consecutive thrust levers on the bus: <c>controls.throttle.1</c>, <c>.2</c>…</summary>
    public static int CountEngines(VariableBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        int n = 0;
        while (bus.TryResolve(EngineVariable("controls.throttle.{n}", n + 1), out _))
            n++;
        return n;
    }

    /// <summary>Replaces <c>{n}</c> in a variable template by the 1-based engine number.</summary>
    public static string EngineVariable(string template, int engine)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template.Replace("{n}", engine.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    /// <summary>Flap lever moved <paramref name="step"/> detents from <paramref name="lever"/>, kept on the lever's travel.</summary>
    public double StepFlapLever(double lever, int step) => Math.Clamp(Math.Round(lever) + step, 0, FlapLeverMax);

    /// <summary>Name of the detent nearest to the lever value.</summary>
    public string FlapName(double lever) => FlapDetents[(int)Math.Clamp(Math.Round(lever), 0, FlapLeverMax)];
}
