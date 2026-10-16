using WingSim.FlightDynamics.Executive;

namespace WingSim.FlightDynamics.MassBalance;

/// <summary>One loading condition of the load sheet: mass and centre of gravity.</summary>
/// <param name="Mass">Mass, kg.</param>
/// <param name="CgX">Longitudinal CG, body x from the datum (aft is negative), m.</param>
/// <param name="CgY">Lateral CG, body y (right positive), m.</param>
/// <param name="CgPercentMac">CG in % of the reference MAC, NaN without one.</param>
public readonly record struct LoadCondition(double Mass, double CgX, double CgY, double CgPercentMac);

/// <summary>Lateral fuel imbalance of one tank pair against the manufacturer's limit.</summary>
/// <param name="Imbalance">Right side minus left side, kg (positive: right heavy).</param>
/// <param name="Heavier">Fuel in the heavier side, kg (the limit tables are keyed by it).</param>
/// <param name="Limit">Maximum imbalance in flight and for landing at that quantity, kg.</param>
/// <param name="TakeoffLimit">Maximum imbalance for take-off, kg.</param>
public readonly record struct ImbalanceStatus(double Imbalance, double Heavier, double Limit, double TakeoffLimit)
{
    /// <summary>The in-flight limit is exceeded.</summary>
    public bool Exceeded => Math.Abs(Imbalance) > Limit;

    /// <summary>The take-off limit is exceeded.</summary>
    public bool ExceedsTakeoff => Math.Abs(Imbalance) > TakeoffLimit;
}

/// <summary>
/// The load and trim sheet of an aircraft's <see cref="MassDefinition"/>: how the tanks are filled (the manufacturer's
/// standard order, balanced, or tank by tank), the mass and CG of a load, the CG in % MAC against the approved
/// envelope, the weight limits and the lateral fuel imbalance of each declared tank pair against its limit. The flight
/// setup and the instructor station show it; the <see cref="MassModel"/> uses the same fill order and imbalance
/// definitions, so what the menu shows is what flies. Everything after construction is allocation-free.
/// </summary>
public sealed class LoadSheet
{
    private readonly int[][] _fillGroups;
    private readonly int[][] _pairLeft, _pairRight;
    private readonly int[] _priorities;

    public LoadSheet(MassDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        Definition = definition;
        var tanks = definition.Tanks;
        int Index(string name, string where)
        {
            int i = tanks.FindIndex(t => string.Equals(t.Name, name, StringComparison.Ordinal));
            return i >= 0 ? i : throw new InvalidDataException($"mass.{where}: no tank named '{name}'.");
        }

        var groups = new List<int[]>();
        var named = new HashSet<int>();
        if (definition.FillOrder.Count > 0)
        {
            foreach (var group in definition.FillOrder)
            {
                var indices = group.Select(n => Index(n, "fillOrder")).ToArray();
                foreach (int i in indices)
                {
                    if (!named.Add(i))
                        throw new InvalidDataException($"mass.fillOrder: tank '{tanks[i].Name}' is listed twice.");
                }
                groups.Add(indices);
            }
            var rest = Enumerable.Range(0, tanks.Count).Where(i => !named.Contains(i)).ToArray();
            if (rest.Length > 0)
                groups.Add(rest);
        }
        else
        {
            // Reverse burn order: the tanks burned last are filled first (mains before the centre tank).
            foreach (int p in tanks.Select(t => t.Priority).Distinct().OrderDescending())
                groups.Add(Enumerable.Range(0, tanks.Count).Where(i => tanks[i].Priority == p).ToArray());
        }
        _fillGroups = [.. groups];
        _priorities = tanks.Select(t => t.Priority).Distinct().Order().ToArray();

        _pairLeft = new int[definition.Imbalance.Count][];
        _pairRight = new int[definition.Imbalance.Count][];
        for (int k = 0; k < definition.Imbalance.Count; k++)
        {
            var pair = definition.Imbalance[k];
            if (string.IsNullOrWhiteSpace(pair.Name) || pair.Left.Length == 0 || pair.Right.Length == 0 || pair.Limit.Length == 0)
                throw new InvalidDataException($"mass.imbalance[{k}]: a pair needs a name, left and right tanks and a limit.");
            _pairLeft[k] = pair.Left.Select(n => Index(n, "imbalance")).ToArray();
            _pairRight[k] = pair.Right.Select(n => Index(n, "imbalance")).ToArray();
            ValidateTable(pair.Limit, $"mass.imbalance[{k}].limit");
            ValidateTable(pair.TakeoffLimit, $"mass.imbalance[{k}].takeoffLimit");
        }
        if (definition.CgEnvelope is { } envelope)
        {
            if (definition.Mac is not { Length: > 0 })
                throw new InvalidDataException("mass.cgEnvelope needs mass.mac (the envelope is in % MAC).");
            ValidateTable(envelope.Forward, "mass.cgEnvelope.forward");
            ValidateTable(envelope.Aft, "mass.cgEnvelope.aft");
            if (envelope.Forward.Length == 0 || envelope.Aft.Length == 0)
                throw new InvalidDataException("mass.cgEnvelope needs forward and aft limits.");
        }
    }

    /// <summary>The mass definition this sheet reads.</summary>
    public MassDefinition Definition { get; }

    /// <summary>Number of tanks (order of <c>mass.tanks</c>).</summary>
    public int TankCount => Definition.Tanks.Count;

    /// <summary>Number of declared imbalance pairs.</summary>
    public int PairCount => _pairLeft.Length;

    /// <summary>Total capacity of all tanks, kg (including unusable fuel).</summary>
    public double FuelCapacity
    {
        get
        {
            double sum = 0;
            foreach (var t in Definition.Tanks)
                sum += t.Capacity;
            return sum;
        }
    }

    /// <summary>Index of a tank by name, −1 if none.</summary>
    public int TankIndex(string name)
    {
        var tanks = Definition.Tanks;
        for (int i = 0; i < tanks.Count; i++)
        {
            if (string.Equals(tanks[i].Name, name, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    /// <summary>
    /// The manufacturer's standard fill for <paramref name="totalKg"/> of fuel: every tank first gets its unusable fuel,
    /// then the fill-order groups are filled one after the other, the tanks of a group to the same fraction of their
    /// remaining room (equal tanks stay balanced). Writes one entry per tank into <paramref name="fill"/> and returns the
    /// fuel loaded (the total, limited by the capacity).
    /// </summary>
    public double StandardFill(double totalKg, Span<double> fill)
    {
        var tanks = Definition.Tanks;
        double fuel = Math.Max(0, totalKg);
        for (int i = 0; i < tanks.Count; i++)
        {
            fill[i] = Math.Min(Math.Max(0, tanks[i].Unusable), tanks[i].Capacity);
            fuel -= fill[i];
        }
        foreach (var group in _fillGroups)
        {
            if (fuel <= 0)
                break;
            double room = 0;
            foreach (int i in group)
                room += tanks[i].Capacity - fill[i];
            double fraction = room > 0 ? Math.Clamp(fuel / room, 0, 1) : 0;
            foreach (int i in group)
            {
                double add = (tanks[i].Capacity - fill[i]) * fraction;
                fill[i] += add;
                fuel -= add;
            }
        }
        double loaded = 0;
        for (int i = 0; i < tanks.Count; i++)
            loaded += fill[i];
        return loaded;
    }

    /// <summary>
    /// Balances every declared pair: the two sides get the mean of their contents (the total is kept); within a side
    /// the tanks keep their proportions, limited by their capacity. Tanks outside the pairs do not change.
    /// </summary>
    public void Balance(Span<double> fill)
    {
        var tanks = Definition.Tanks;
        for (int k = 0; k < _pairLeft.Length; k++)
        {
            double left = Sum(_pairLeft[k], fill), right = Sum(_pairRight[k], fill);
            double target = 0.5 * (left + right);
            Scale(_pairLeft[k], fill, left, target);
            Scale(_pairRight[k], fill, right, target);
        }

        void Scale(int[] side, Span<double> f, double current, double target)
        {
            if (current <= 1e-9)
            {
                // An empty side takes the target in proportion to its capacity.
                double capacity = 0;
                foreach (int i in side)
                    capacity += tanks[i].Capacity;
                foreach (int i in side)
                    f[i] = capacity > 0 ? Math.Min(tanks[i].Capacity, target * tanks[i].Capacity / capacity) : 0;
                return;
            }
            foreach (int i in side)
                f[i] = Math.Min(tanks[i].Capacity, f[i] * target / current);
        }
    }

    /// <summary>
    /// Draws <paramref name="kg"/> of fuel in burn order (lowest priority first, evenly between the tanks of a
    /// priority), never below the unusable fuel: the fuel left at landing after a trip. Returns the fuel drawn.
    /// </summary>
    public double Burn(Span<double> fill, double kg)
    {
        var tanks = Definition.Tanks;
        double remaining = Math.Max(0, kg);
        foreach (int priority in _priorities)
        {
            while (remaining > 1e-9)
            {
                int count = 0;
                for (int t = 0; t < tanks.Count; t++)
                {
                    if (tanks[t].Priority == priority && fill[t] - tanks[t].Unusable > 1e-9)
                        count++;
                }
                if (count == 0)
                    break;
                double share = remaining / count;
                for (int t = 0; t < tanks.Count; t++)
                {
                    if (tanks[t].Priority != priority || fill[t] - tanks[t].Unusable <= 1e-9)
                        continue;
                    double take = Math.Min(share, fill[t] - tanks[t].Unusable);
                    fill[t] -= take;
                    remaining -= take;
                }
            }
        }
        return Math.Max(0, kg) - remaining;
    }

    /// <summary>Mass and CG of the airframe with <paramref name="payload"/> (per station, <c>mass.payload</c> order) and <paramref name="fuel"/> (per tank).</summary>
    public LoadCondition Condition(ReadOnlySpan<double> payload, ReadOnlySpan<double> fuel)
    {
        var d = Definition;
        double mass = d.EmptyMass, mx = d.EmptyMass * d.EmptyCg[0], my = d.EmptyMass * d.EmptyCg[1];
        for (int i = 0; i < d.Payload.Count && i < payload.Length; i++)
        {
            double kg = payload[i];
            mass += kg;
            mx += kg * d.Payload[i].Position[0];
            my += kg * d.Payload[i].Position[1];
        }
        for (int i = 0; i < d.Tanks.Count && i < fuel.Length; i++)
        {
            double kg = fuel[i];
            mass += kg;
            mx += kg * d.Tanks[i].Position[0];
            my += kg * d.Tanks[i].Position[1];
        }
        double cgX = mx / mass;
        return new LoadCondition(mass, cgX, my / mass, PercentMac(cgX));
    }

    /// <summary>
    /// Splits <paramref name="payloadKg"/> between the foremost and the aftmost payload station so the airframe with
    /// <paramref name="fuel"/> has its CG at <paramref name="targetPercentMac"/> (clamped to what the two can reach), the
    /// other stations empty: the load of a scenario that gives only a mass and a CG. Writes <paramref name="payload"/>
    /// (per station) and returns the CG reached, % MAC.
    /// </summary>
    public double DistributePayload(double payloadKg, double targetPercentMac, ReadOnlySpan<double> fuel, Span<double> payload)
    {
        var stations = Definition.Payload;
        payload.Clear();
        if (stations.Count == 0)
            return Condition(payload, fuel).CgPercentMac;
        int fwd = 0, aft = 0;
        for (int i = 1; i < stations.Count; i++)
        {
            if (stations[i].Position[0] > stations[fwd].Position[0])
                fwd = i;
            if (stations[i].Position[0] < stations[aft].Position[0])
                aft = i;
        }
        double kg = Math.Max(0, payloadKg);
        payload[aft] = kg;
        double cgAft = Condition(payload, fuel).CgPercentMac;
        payload[aft] = 0;
        payload[fwd] = kg;
        double cgFwd = Condition(payload, fuel).CgPercentMac;
        // The CG is linear in the share carried forward (the total mass does not change).
        double share = Math.Abs(cgFwd - cgAft) > 1e-9 ? Math.Clamp((targetPercentMac - cgAft) / (cgFwd - cgAft), 0, 1) : 1;
        payload[fwd] = kg * share;
        payload[aft] += kg * (1 - share);
        return Condition(payload, fuel).CgPercentMac;
    }

    /// <summary>CG in % of the reference MAC for a body x (NaN without <c>mass.mac</c>).</summary>
    public double PercentMac(double cgX) =>
        Definition.Mac is { Length: > 0 } mac ? 100 * (mac.Lemac - cgX) / mac.Length : double.NaN;

    /// <summary>
    /// Forward and aft CG limits (% MAC) at <paramref name="mass"/>; NaN without an envelope or outside its mass range.
    /// </summary>
    public (double Forward, double Aft) CgLimits(double mass)
    {
        if (Definition.CgEnvelope is not { } e)
            return (double.NaN, double.NaN);
        double lo = Math.Max(e.Forward[0][0], e.Aft[0][0]);
        double hi = Math.Min(e.Forward[^1][0], e.Aft[^1][0]);
        if (mass < lo - 1e-6 || mass > hi + 1e-6)
            return (double.NaN, double.NaN);
        return (Table(e.Forward, mass), Table(e.Aft, mass));
    }

    /// <summary>Whether a condition lies inside the approved envelope (true when the package declares none).</summary>
    public bool WithinEnvelope(in LoadCondition condition)
    {
        if (Definition.CgEnvelope is null)
            return true;
        var (fwd, aft) = CgLimits(condition.Mass);
        return condition.CgPercentMac >= fwd && condition.CgPercentMac <= aft;
    }

    /// <summary>Name of imbalance pair <paramref name="pair"/>.</summary>
    public string PairName(int pair) => Definition.Imbalance[pair].Name;

    /// <summary>Lateral imbalance of pair <paramref name="pair"/> for the tank contents <paramref name="fuel"/>.</summary>
    public ImbalanceStatus Imbalance(int pair, ReadOnlySpan<double> fuel)
    {
        var def = Definition.Imbalance[pair];
        double left = Sum(_pairLeft[pair], fuel), right = Sum(_pairRight[pair], fuel);
        double heavier = Math.Max(left, right);
        double limit = Table(def.Limit, heavier);
        double takeoff = def.TakeoffLimit.Length > 0 ? Table(def.TakeoffLimit, heavier) : limit;
        return new ImbalanceStatus(right - left, heavier, limit, takeoff);
    }

    /// <summary>Piecewise-linear lookup of <c>[x, y]</c> points (ascending x), constant beyond the ends.</summary>
    public static double Table(double[][] table, double x)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (table.Length == 0)
            return double.NaN;
        if (x <= table[0][0])
            return table[0][1];
        for (int i = 1; i < table.Length; i++)
        {
            if (x <= table[i][0])
            {
                double t = (x - table[i - 1][0]) / (table[i][0] - table[i - 1][0]);
                return table[i - 1][1] + t * (table[i][1] - table[i - 1][1]);
            }
        }
        return table[^1][1];
    }

    private static double Sum(int[] tanks, ReadOnlySpan<double> fuel)
    {
        double sum = 0;
        foreach (int i in tanks)
            sum += fuel[i];
        return sum;
    }

    private static void ValidateTable(double[][] table, string where)
    {
        for (int i = 0; i < table.Length; i++)
        {
            if (table[i] is not { Length: 2 } || !double.IsFinite(table[i][0]) || !double.IsFinite(table[i][1]))
                throw new InvalidDataException($"{where}[{i}]: expected [x, y].");
            if (i > 0 && !(table[i][0] > table[i - 1][0]))
                throw new InvalidDataException($"{where}: points must have ascending x.");
        }
    }
}
