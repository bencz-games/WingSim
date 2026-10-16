using WingSim.Packages;
using WingSim.Sdk.Variables;

namespace WingSim.Simulation.Scenarios;

/// <summary>
/// A compiled <see cref="ScenarioConditionDocument"/>: the tree flattened into arrays with the variables resolved to
/// handles, evaluated on the fixed step without allocating or looking anything up by name.
/// </summary>
public sealed class ScenarioCondition
{
    private enum Kind : byte
    {
        All,
        Any,
        Compare,
        Time,
    }

    private enum Op : byte
    {
        Eq,
        Ne,
        Lt,
        Le,
        Gt,
        Ge,
    }

    private readonly Kind[] _kind;
    private readonly Op[] _op;
    private readonly VarHandle[] _handle;
    private readonly double[] _value;
    private readonly int[] _first, _count; // children of All/Any: _children[_first .. _first + _count)
    private readonly int[] _children;

    private ScenarioCondition(ScenarioConditionDocument source, Kind[] kind, Op[] op, VarHandle[] handle, double[] value, int[] first, int[] count,
        int[] children)
    {
        Source = source;
        _kind = kind;
        _op = op;
        _handle = handle;
        _value = value;
        _first = first;
        _count = count;
        _children = children;
    }

    /// <summary>Compiles a condition against an aircraft's bus.</summary>
    /// <param name="document">The condition.</param>
    /// <param name="bus">The aircraft's bus (every variable must exist).</param>
    /// <returns>The compiled condition.</returns>
    /// <exception cref="PackageException">Malformed condition or unknown variable.</exception>
    public static ScenarioCondition Compile(ScenarioConditionDocument document, VariableBus bus)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(bus);
        var kind = new List<Kind>();
        var op = new List<Op>();
        var handle = new List<VarHandle>();
        var value = new List<double>();
        var first = new List<int>();
        var count = new List<int>();
        var children = new List<int>();

        int Add(ScenarioConditionDocument d)
        {
            int shapes = (d.All is null ? 0 : 1) + (d.Any is null ? 0 : 1) + (d.Var is null ? 0 : 1) + (d.Time is null ? 0 : 1);
            if (shapes != 1)
                throw new PackageException("a scenario condition is exactly one of all, any, var (with one comparison) or time.");
            int index = kind.Count;
            kind.Add(Kind.Time);
            op.Add(Op.Ge);
            handle.Add(VarHandle.Invalid);
            value.Add(0);
            first.Add(0);
            count.Add(0);
            if (d.Time is { } t)
            {
                value[index] = t;
                return index;
            }
            if (d.Var is { } name)
            {
                if (name.Contains('*', StringComparison.Ordinal))
                    throw new PackageException($"condition on '{name}': patterns are not allowed in conditions.");
                if (!bus.TryResolve(name, out var h))
                    throw new PackageException($"condition on unknown variable '{name}'.");
                var comparisons = new List<(Op Op, double Value)>();
                if (d.Eq is { } eq) comparisons.Add((Op.Eq, eq));
                if (d.Ne is { } ne) comparisons.Add((Op.Ne, ne));
                if (d.Lt is { } lt) comparisons.Add((Op.Lt, lt));
                if (d.Le is { } le) comparisons.Add((Op.Le, le));
                if (d.Gt is { } gt) comparisons.Add((Op.Gt, gt));
                if (d.Ge is { } ge) comparisons.Add((Op.Ge, ge));
                if (comparisons.Count != 1)
                    throw new PackageException($"condition on '{name}' needs exactly one of eq, ne, lt, le, gt, ge.");
                kind[index] = Kind.Compare;
                op[index] = comparisons[0].Op;
                handle[index] = h;
                value[index] = comparisons[0].Value;
                return index;
            }
            var list = d.All ?? d.Any!;
            if (list.Count == 0)
                throw new PackageException("all/any needs at least one condition.");
            kind[index] = d.All is not null ? Kind.All : Kind.Any;
            var ids = list.Select(Add).ToArray();
            first[index] = children.Count;
            count[index] = ids.Length;
            children.AddRange(ids);
            return index;
        }

        Add(document);
        return new ScenarioCondition(document, [.. kind], [.. op], [.. handle], [.. value], [.. first], [.. count], [.. children]);
    }

    /// <summary>The document it was compiled from (what "save as scenario" writes back).</summary>
    public ScenarioConditionDocument Source { get; }

    /// <summary>Evaluates the condition (allocation free).</summary>
    /// <param name="bus">The bus it was compiled against.</param>
    /// <param name="time">Scenario time, s.</param>
    /// <returns>Whether it holds.</returns>
    public bool Evaluate(VariableBus bus, double time)
    {
        ArgumentNullException.ThrowIfNull(bus);
        return Evaluate(bus, time, 0);
    }

    private bool Evaluate(VariableBus bus, double time, int node)
    {
        switch (_kind[node])
        {
            case Kind.Time:
                return time >= _value[node];
            case Kind.Compare:
            {
                double x = bus[_handle[node]], v = _value[node];
                return _op[node] switch
                {
                    Op.Eq => x == v,
                    Op.Ne => x != v,
                    Op.Lt => x < v,
                    Op.Le => x <= v,
                    Op.Gt => x > v,
                    _ => x >= v,
                };
            }
            case Kind.All:
                for (int i = 0; i < _count[node]; i++)
                {
                    if (!Evaluate(bus, time, _children[_first[node] + i]))
                        return false;
                }
                return true;
            default:
                for (int i = 0; i < _count[node]; i++)
                {
                    if (Evaluate(bus, time, _children[_first[node] + i]))
                        return true;
                }
                return false;
        }
    }
}
