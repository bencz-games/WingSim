using System.Runtime.CompilerServices;

namespace WingSim.Sdk.Variables;

/// <summary>Opaque, resolved reference to a variable. Resolving a name happens once; access is an array index.</summary>
public readonly record struct VarHandle(int Index)
{
    public bool IsValid => Index >= 0;
    public static VarHandle Invalid => new(-1);
}

/// <summary>Metadata describing a variable on the bus.</summary>
public sealed record VariableInfo(string Name, string Unit, string Owner, string Description, double Initial);

/// <summary>
/// Central data exchange between components, scripts, animations, instruments and sound
/// (the equivalent of MSFS SimVars, X-Plane datarefs or the JSBSim property tree).
/// <para>
/// Lifecycle: every producer <see cref="Register"/>s its variables while a package loads, then the bus is
/// <see cref="Freeze">frozen</see>. After that the storage never moves, names are never looked up in hot
/// paths and reads/writes are plain array accesses through <see cref="VarHandle"/>s.
/// </para>
/// </summary>
public sealed class VariableBus
{
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private readonly List<VariableInfo> _infos = [];
    private double[] _values = new double[64];

    public bool IsFrozen { get; private set; }
    public int Count => _infos.Count;
    public IReadOnlyList<VariableInfo> Variables => _infos;

    /// <summary>
    /// Declares a variable. Registering an existing name with the same unit returns the existing handle
    /// (several readers may declare what they expect); a different unit is a package error.
    /// </summary>
    public VarHandle Register(string name, string unit = "", double initial = 0.0, string owner = "", string description = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_index.TryGetValue(name, out int existing))
        {
            var info = _infos[existing];
            if (!string.Equals(info.Unit, unit, StringComparison.Ordinal) && unit.Length > 0 && info.Unit.Length > 0)
                throw new InvalidOperationException($"Variable '{name}' already registered with unit '{info.Unit}', not '{unit}'.");
            if (info.Owner.Length == 0 && owner.Length > 0)
                _infos[existing] = info with { Owner = owner };
            return new VarHandle(existing);
        }
        if (IsFrozen)
            throw new InvalidOperationException($"Cannot register '{name}': the variable bus is frozen.");

        int index = _infos.Count;
        _infos.Add(new VariableInfo(name, unit, owner, description, initial));
        _index.Add(name, index);
        if (index >= _values.Length)
            Array.Resize(ref _values, _values.Length * 2);
        _values[index] = initial;
        return new VarHandle(index);
    }

    public VarHandle Resolve(string name) =>
        _index.TryGetValue(name, out int i) ? new VarHandle(i) : throw new KeyNotFoundException($"Unknown variable '{name}'.");

    public bool TryResolve(string name, out VarHandle handle)
    {
        bool found = _index.TryGetValue(name, out int i);
        handle = found ? new VarHandle(i) : VarHandle.Invalid;
        return found;
    }

    /// <summary>Ends the registration phase. Storage is trimmed and becomes fixed.</summary>
    public void Freeze()
    {
        if (IsFrozen)
            return;
        Array.Resize(ref _values, Math.Max(1, _infos.Count));
        IsFrozen = true;
    }

    public double this[VarHandle handle]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _values[handle.Index];
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => _values[handle.Index] = value;
    }

    public double this[string name]
    {
        get => _values[Resolve(name).Index];
        set => _values[Resolve(name).Index] = value;
    }

    /// <summary>All values, indexed by <see cref="VarHandle.Index"/> (for inspectors and snapshots).</summary>
    public ReadOnlySpan<double> Values => _values.AsSpan(0, _infos.Count);

    /// <summary>Copies all values into <paramref name="destination"/> (render snapshots, recording).</summary>
    public void CopyTo(Span<double> destination) => Values.CopyTo(destination);

    public void ResetToInitialValues()
    {
        for (int i = 0; i < _infos.Count; i++)
            _values[i] = _infos[i].Initial;
    }
}
