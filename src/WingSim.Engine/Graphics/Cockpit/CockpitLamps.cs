using Microsoft.Xna.Framework;
using WingSim.Packages;
using WingSim.Packages.Cockpit;
using WingSim.Sdk.Variables;

namespace WingSim.Engine.Graphics.Cockpit;

/// <summary>
/// The lamp buffer of the cockpit shader (research 14 E1 §3.2): one entry per light ID of the flight-deck geometry
/// (vertex attribute <c>_LIGHTID</c>), filled every frame from the bus through <c>cockpit.json</c> → <c>annunciators</c>.
/// Entry = (luminance at full white, cd/m², in rgb; 1 in alpha while the lamp shows). The model shader hides the lamp
/// geometry whose entry is off and makes the lit geometry emit its texture's colour at that luminance, so ≈ 450
/// FlightGear lamp selects cost no draw call and no mesh variant.
/// <para>
/// Conditions are compiled once into flat arrays of operations on variable handles; evaluating them allocates nothing.
/// </para>
/// </summary>
public sealed class CockpitLamps
{
    /// <summary>Entries of the shader's lamp buffer (Model.fx MaxLamps); light IDs above are ignored.</summary>
    public const int MaxLamps = 512;

    private enum Op : byte { Const, Truthy, Compare, All, Any, Not }

    private readonly struct Node
    {
        public Op Op { get; init; }
        public VarHandle Var { get; init; }
        public VarHandle Other { get; init; }        // Invalid: compare with Value
        public double Value { get; init; }
        public byte Comparison { get; init; }        // 0 eq 1 ne 2 lt 3 le 4 gt 5 ge
        public int First { get; init; }              // All/Any: children [First, First + Count) in _children; Not: First = child
        public int Count { get; init; }
    }

    private readonly struct Lamp
    {
        public int LightId { get; init; }
        public int Condition { get; init; }          // root node, -1 = always shown
        public VarHandle Brightness { get; init; }
        public double Scale { get; init; }
        public double Offset { get; init; }
        public double Cdm2 { get; init; }
        public Vector3 Colour { get; init; }
    }

    private readonly VariableBus _bus;
    private readonly Node[] _nodes;
    private readonly int[] _children;
    private readonly Lamp[] _lamps;
    private readonly Vector4[] _values = new Vector4[MaxLamps];

    /// <summary>Compiles the annunciators of a cockpit document against the aircraft's (frozen) bus.</summary>
    public CockpitLamps(CockpitDocument document, VariableBus bus)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(bus);
        _bus = bus;
        var nodes = new List<Node>();
        var children = new List<int>();
        var lamps = new List<Lamp>();

        int Compile(CockpitCondition c)
        {
            if (c.Const is { } k)
            {
                nodes.Add(new Node { Op = Op.Const, Value = k ? 1 : 0 });
                return nodes.Count - 1;
            }
            if (c.Var is { } v)
            {
                if (c.Op is null)
                {
                    nodes.Add(new Node { Op = Op.Truthy, Var = Resolve(bus, v) });
                    return nodes.Count - 1;
                }
                byte cmp = c.Op switch { "eq" => 0, "ne" => 1, "lt" => 2, "le" => 3, "gt" => 4, _ => 5 };
                nodes.Add(new Node
                {
                    Op = Op.Compare, Var = Resolve(bus, v), Other = c.Other is { } o ? Resolve(bus, o) : VarHandle.Invalid,
                    Value = c.Value ?? 0, Comparison = cmp,
                });
                return nodes.Count - 1;
            }
            if (c.Not is { } not)
            {
                int child = Compile(not);
                nodes.Add(new Node { Op = Op.Not, First = child });
                return nodes.Count - 1;
            }
            var list = c.All ?? c.Any ?? [];
            var compiled = list.Select(Compile).ToList();
            int first = children.Count;
            children.AddRange(compiled);
            nodes.Add(new Node { Op = c.All is not null ? Op.All : Op.Any, First = first, Count = compiled.Count });
            return nodes.Count - 1;
        }

        foreach (var a in document.Annunciators)
        {
            if (a.LightId >= MaxLamps)
                continue;
            lamps.Add(new Lamp
            {
                LightId = a.LightId,
                Condition = a.Show is { } s ? Compile(s) : -1,
                Brightness = a.Brightness is { } b ? Resolve(bus, b.Var) : VarHandle.Invalid,
                Scale = a.Brightness?.Scale ?? 1,
                Offset = a.Brightness?.Offset ?? 0,
                Cdm2 = a.Cdm2,
                Colour = a.Colour is [var red, var green, var blue] ? new Vector3((float)red, (float)green, (float)blue) : Vector3.One,
            });
        }
        _nodes = nodes.ToArray();
        _children = children.ToArray();
        _lamps = lamps.ToArray();
        LampCount = _lamps.Length;
    }

    /// <summary>Number of annunciators compiled.</summary>
    public int LampCount { get; }

    /// <summary>Number of lamps shown by the last <see cref="Update"/>.</summary>
    public int LitCount { get; private set; }

    /// <summary>The buffer of the last <see cref="Update"/>, indexed by light ID.</summary>
    public ReadOnlySpan<Vector4> Values => _values;

    /// <summary>Evaluates every lamp on the current bus values. <paramref name="test"/> forces every lamp on at full brightness.</summary>
    public void Update(bool test = false)
    {
        int lit = 0;
        foreach (ref readonly var l in _lamps.AsSpan())
        {
            bool shown = test || l.Condition < 0 || Evaluate(l.Condition);
            double brightness = test ? 1 : l.Brightness.IsValid ? Math.Clamp(_bus[l.Brightness] * l.Scale + l.Offset, 0, 1) : 1;
            var rgb = l.Colour * (float)(l.Cdm2 * brightness);
            _values[l.LightId] = new Vector4(rgb, shown ? 1 : 0);
            if (shown)
                lit++;
        }
        LitCount = lit;
    }

    private bool Evaluate(int index)
    {
        ref readonly var n = ref _nodes[index];
        switch (n.Op)
        {
            case Op.Const:
                return n.Value != 0;
            case Op.Truthy:
                return _bus[n.Var] != 0;
            case Op.Compare:
                double a = _bus[n.Var], b = n.Other.IsValid ? _bus[n.Other] : n.Value;
                return n.Comparison switch
                {
                    0 => a == b,
                    1 => a != b,
                    2 => a < b,
                    3 => a <= b,
                    4 => a > b,
                    _ => a >= b,
                };
            case Op.Not:
                return !Evaluate(n.First);
            case Op.All:
                for (int i = 0; i < n.Count; i++)
                {
                    if (!Evaluate(_children[n.First + i]))
                        return false;
                }
                return true;
            default:
                for (int i = 0; i < n.Count; i++)
                {
                    if (Evaluate(_children[n.First + i]))
                        return true;
                }
                return false;
        }
    }

    private static VarHandle Resolve(VariableBus bus, string name) =>
        bus.TryResolve(name, out var h) ? h : throw new PackageException($"cockpit.json: unknown variable '{name}'.");
}
