using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.MassBalance;

/// <summary>One tank → engine feed line of the fuel system (<c>mass.tanks[].feeds[]</c>).</summary>
public sealed class TankFeedDefinition
{
    /// <summary>Engine index (as in <c>engines.{index}.*</c>).</summary>
    public int Engine { get; set; } = 1;

    /// <summary>
    /// Boost pump switches (bool variables) on this line; any one running pressurises it. No pumps listed:
    /// the line is always pressurised (gravity feed or pumps outside the simulation).
    /// </summary>
    public string[] Pumps { get; set; } = [];

    /// <summary>The engine can suction-feed from this tank with its pumps off (main tanks; not the centre tank).</summary>
    public bool Suction { get; set; }
}

/// <summary>
/// Mass, CG and inertia from the empty airframe, payload stations and fuel tanks, plus the fuel feed
/// system: each engine draws from the tanks that can feed it.
/// <para>
/// Feed logic (the shape of a 737 fuel system, data-driven): an engine burns from the lowest-priority tanks
/// whose feed line to it is pressurised (centre tank first: its override pumps out-pressure the main tank
/// pumps); with the crossfeed valve open every pressurised line feeds both manifolds; failing that it
/// suction-feeds from its own main tank. Fuel below a tank's <see cref="TankDefinition.Unusable"/> level never
/// leaves the tank. An engine with no reachable usable fuel has no feed pressure
/// (<c>engines.N.fuel_feed = 0</c>) and flames out, even if other tanks still hold fuel.
/// Packages without any <c>feeds</c> keep the simple model: any tank feeds any engine, by priority.
/// </para>
/// Everything that runs per step is allocation-free.
/// </summary>
public sealed class MassModel
{
    private readonly MassDefinition _def;
    private readonly LoadSheet _sheet;
    private readonly double[] _fuel;
    private readonly double[] _unusable;
    private readonly int[] _tankPriority;
    private readonly double[] _payload;
    private readonly int[] _priorities;   // distinct tank priorities, ascending (burn order)
    private readonly int[] _engineIds;    // distinct engine indices that have feed lines
    private readonly FeedLine[] _lines;
    private readonly string[] _pumpNames;
    private VariableBus _bus = null!;
    private VarHandle[] _fuelVars = [];
    private VarHandle[] _payloadVars = [];
    private VarHandle[] _pumpVars = [];
    private VarHandle[] _pumpFailed = [];
    private VarHandle[] _leakVars = [];
    private VarHandle[] _feedOut = [];
    private VarHandle[] _engineFlow = [];
    private VarHandle _crossfeed = VarHandle.Invalid;
    private VarHandle _outMass, _outCgX, _outCgY, _outFuel, _outUsable, _outCrossfeedOpen;
    private VarHandle _outCgMac = VarHandle.Invalid;
    private VarHandle _outZeroFuel;
    private VarHandle[] _imbalanceKg = [], _imbalanceLimit = [], _imbalanceExceeded = [];
    private double _lastBuiltFuel;

    private readonly record struct FeedLine(int Tank, int EngineSlot, int PumpStart, int PumpCount, bool Suction);

    public MassModel(MassDefinition def)
    {
        _def = def;
        _sheet = new LoadSheet(def);
        _fuel = def.Tanks.Select(t => Math.Clamp(t.Initial, 0, t.Capacity)).ToArray();
        _unusable = def.Tanks.Select(t => Math.Max(0, t.Unusable)).ToArray();
        _tankPriority = def.Tanks.Select(t => t.Priority).ToArray();
        _payload = def.Payload.Select(p => p.Mass).ToArray();
        _priorities = def.Tanks.Select(t => t.Priority).Distinct().Order().ToArray();
        _engineIds = def.Tanks.SelectMany(t => t.Feeds).Select(f => f.Engine).Distinct().Order().ToArray();

        var lines = new List<FeedLine>();
        var pumps = new List<string>();
        for (int t = 0; t < def.Tanks.Count; t++)
        {
            foreach (var feed in def.Tanks[t].Feeds)
            {
                lines.Add(new FeedLine(t, Array.IndexOf(_engineIds, feed.Engine), pumps.Count, feed.Pumps.Length, feed.Suction));
                pumps.AddRange(feed.Pumps);
            }
        }
        _lines = [.. lines];
        _pumpNames = [.. pumps];
        Rebuild();
    }

    public MassProperties Properties { get; private set; }

    /// <summary>The load sheet of this mass definition (fill order, CG envelope, imbalance limits).</summary>
    public LoadSheet Sheet => _sheet;

    /// <summary>Centre of gravity in datum coordinates.</summary>
    public Vec3d Cg { get; private set; }

    /// <summary>
    /// CG in percent of the reference mean aerodynamic chord (<see cref="MassDefinition.Mac"/>), NaN without one.
    /// </summary>
    public double CgPercentMac => _def.Mac is { Length: > 0 } mac ? 100 * (mac.Lemac - Cg.X) / mac.Length : double.NaN;

    /// <summary>Total fuel on board, including unusable fuel, kg.</summary>
    public double TotalFuel => SumFuel();

    /// <summary>Fuel that can still reach an engine, kg.</summary>
    public double UsableFuel
    {
        get
        {
            double sum = 0;
            for (int i = 0; i < _fuel.Length; i++)
                sum += Math.Max(0, _fuel[i] - _unusable[i]);
            return sum;
        }
    }

    /// <summary>Content of tank <paramref name="index"/> (order of <c>mass.tanks</c>), kg.</summary>
    public double TankFuel(int index) => _fuel[index];

    public void Bind(VariableBus bus)
    {
        _bus = bus;
        _fuelVars = _def.Tanks.Select((t, i) => bus.Register($"fuel.{t.Name}.kg", "kg", _fuel[i], "mass")).ToArray();
        // Constants of each tank, for package scripts (the fuel system's levels and transfers) and the instructor station.
        foreach (var t in _def.Tanks)
        {
            bus.Register($"fuel.{t.Name}.capacity_kg", "kg", t.Capacity, "mass", "Tank capacity including the unusable fuel");
            bus.Register($"fuel.{t.Name}.unusable_kg", "kg", Math.Max(0, t.Unusable), "mass", "Fuel below the pump inlets, never delivered");
        }
        _payloadVars = _def.Payload.Select(p => bus.Register($"payload.{p.Name}.kg", "kg", p.Mass, "mass")).ToArray();
        // The fixed parts of the weight and balance, for package systems that compute their own CG figures (the A320's
        // imported graph: zero-fuel CG from the empty mass and the payload stations, FlightGear's inertia/pointmass).
        foreach (var p in _def.Payload)
            bus.Register($"payload.{p.Name}.x_m", "m", p.Position[0], "mass", "Body x of the payload station (datum, forward positive)");
        bus.Register("mass.empty_kg", "kg", _def.EmptyMass, "mass", "Operating empty mass");
        bus.Register("mass.empty_cg_x_m", "m", _def.EmptyCg[0], "mass", "Body x of the operating empty CG (datum, forward positive)");
        _pumpVars = _pumpNames.Select(n => bus.Register(n, "bool", 1)).ToArray();
        // Failures (research 14 A1 §3.3): a leak from each tank, and (where the package lets the mass model own them) the
        // boost pumps. One failure variable per pump, shared by the lines it appears on.
        _leakVars = _def.Tanks.Select(t => bus.Register($"failures.fuel.{t.Name}.leak_kgps", "kg/s", 0, "mass",
            "Failure: fuel leaking out of the tank (structure, a fitting), kg/s")).ToArray();
        _pumpFailed = _def.PumpFailures
            ? _pumpNames.Select(n => bus.Register($"failures.fuel.pump.{n[(n.LastIndexOf('.') + 1)..]}", "bool", 0, "mass",
                "Failure: the boost pump stops; its line is pressurised only by another running pump on it")).ToArray()
            : [];
        if (!string.IsNullOrEmpty(_def.CrossfeedVar))
            _crossfeed = bus.Register(_def.CrossfeedVar, "bool", 0);
        _feedOut = _engineIds.Select(e => bus.Register($"engines.{e}.fuel_feed", "bool", 1, "mass", "Fuel reaching the engine (feed pressure)")).ToArray();
        _engineFlow = _engineIds.Select(e => bus.Register($"engines.{e}.ff_kgph", "kg/h")).ToArray();
        _outMass = bus.Register("mass.total_kg", "kg", Properties.Mass, "mass");
        _outCgX = bus.Register("mass.cg_x_m", "m", Cg.X, "mass");
        _outCgY = bus.Register("mass.cg_y_m", "m", Cg.Y, "mass", "Lateral CG (fuel imbalance)");
        if (_def.Mac is { Length: > 0 })
            _outCgMac = bus.Register("mass.cg_pct_mac", "%", CgPercentMac, "mass", "CG in % of the reference mean aerodynamic chord (load sheet)");
        _outFuel = bus.Register("fuel.total_kg", "kg", TotalFuel, "mass");
        _outUsable = bus.Register("fuel.usable_kg", "kg", UsableFuel, "mass", "Fuel above the unusable level of each tank");
        _outCrossfeedOpen = bus.Register("fuel.crossfeed_open", "bool", 0, "mass");
        _outZeroFuel = bus.Register("mass.zero_fuel_kg", "kg", Properties.Mass - TotalFuel, "mass", "Zero-fuel mass (total minus the fuel on board)");
        int pairs = _sheet.PairCount;
        _imbalanceKg = new VarHandle[pairs];
        _imbalanceLimit = new VarHandle[pairs];
        _imbalanceExceeded = new VarHandle[pairs];
        for (int k = 0; k < pairs; k++)
        {
            string n = _sheet.PairName(k);
            _imbalanceKg[k] = bus.Register($"fuel.imbalance.{n}.kg", "kg", 0, "mass", "Lateral fuel imbalance of the pair, right minus left");
            _imbalanceLimit[k] = bus.Register($"fuel.imbalance.{n}.limit_kg", "kg", 0, "mass", "The manufacturer's in-flight imbalance limit at the heavier side's quantity");
            _imbalanceExceeded[k] = bus.Register($"fuel.imbalance.{n}.exceeded", "bool", 0, "mass", "The imbalance exceeds the in-flight limit");
        }
        UpdateFeedPressure();
        PublishImbalance();
    }

    /// <summary>Reads payload/fuel edits made through the bus (UI, scripts, load sheet) and the pump switches.</summary>
    public void SyncFromBus()
    {
        bool changed = false;
        for (int i = 0; i < _fuel.Length; i++)
        {
            double v = Math.Clamp(_bus[_fuelVars[i]], 0, _def.Tanks[i].Capacity);
            if (v != _fuel[i]) { _fuel[i] = v; changed = true; }
        }
        for (int i = 0; i < _payload.Length; i++)
        {
            double v = Math.Max(0, _bus[_payloadVars[i]]);
            if (v != _payload[i]) { _payload[i] = v; changed = true; }
        }
        if (changed)
            Rebuild();
        UpdateFeedPressure();
    }

    /// <summary>
    /// Burns <paramref name="kg"/> of fuel (allocation-free). With feed lines the total is split between the
    /// engines in proportion to their published fuel flow (<c>engines.N.ff_kgph</c>) and each share is drawn
    /// through that engine's feed. Returns the amount actually burned.
    /// </summary>
    public double Burn(double kg)
    {
        if (kg <= 0)
            return 0;
        double burned;
        double demand = 0;
        for (int e = 0; e < _engineFlow.Length; e++)
            demand += Math.Max(0, _bus[_engineFlow[e]]);
        if (_engineIds.Length == 0 || demand <= 0)
        {
            burned = Draw(-1, kg, suction: false);
        }
        else
        {
            burned = 0;
            for (int e = 0; e < _engineIds.Length; e++)
            {
                double share = kg * Math.Max(0, _bus[_engineFlow[e]]) / demand;
                double got = Draw(e, share, suction: false);
                if (share - got > 1e-12)
                    got += Draw(e, share - got, suction: true);
                burned += got;
            }
        }
        // Mass properties change slowly: rebuild every ~5 kg burned.
        if (Math.Abs(_lastBuiltFuel - TotalFuel) > 5)
            Rebuild();
        return burned;
    }

    /// <summary>
    /// Sets the fuel load so the gross mass becomes <paramref name="grossMass"/> (payload unchanged), filling the tanks in
    /// the package's standard order (<see cref="LoadSheet.StandardFill"/>: mains before the centre tank, as a load sheet
    /// does). Returns the gross mass achieved (limited by the tank capacities and the unusable fuel).
    /// </summary>
    public double SetGrossMass(double grossMass)
    {
        double fixedMass = _def.EmptyMass;
        foreach (double p in _payload)
            fixedMass += p;
        _sheet.StandardFill(grossMass - fixedMass, _fuel);
        Rebuild();
        if (_bus is not null)
        {
            Publish();
            UpdateFeedPressure();
        }
        return Properties.Mass;
    }

    /// <summary>
    /// Draws fuel for engine slot <paramref name="engine"/> (−1: any tank, legacy) by priority, splitting each
    /// priority level evenly between the tanks that can deliver. Returns the amount drawn.
    /// </summary>
    private double Draw(int engine, double kg, bool suction)
    {
        double remaining = kg;
        bool crossfeed = CrossfeedOpen;
        foreach (int priority in _priorities)
        {
            while (remaining > 1e-12)
            {
                int count = 0;
                for (int t = 0; t < _fuel.Length; t++)
                {
                    if (_tankPriority[t] == priority && _fuel[t] - _unusable[t] > 1e-12 && Reaches(engine, t, suction, crossfeed))
                        count++;
                }
                if (count == 0)
                    break;
                double share = remaining / count;
                for (int t = 0; t < _fuel.Length; t++)
                {
                    if (_tankPriority[t] != priority || _fuel[t] - _unusable[t] <= 1e-12 || !Reaches(engine, t, suction, crossfeed))
                        continue;
                    double take = Math.Min(share, _fuel[t] - _unusable[t]);
                    _fuel[t] -= take;
                    remaining -= take;
                }
            }
        }
        return kg - remaining;
    }

    /// <summary>
    /// Can tank <paramref name="tank"/> deliver to engine slot <paramref name="engine"/>? Pumped: a pressurised
    /// line to this engine, or to any engine with the crossfeed open. Suction: a suction-capable line to this engine.
    /// </summary>
    private bool Reaches(int engine, int tank, bool suction, bool crossfeed)
    {
        if (engine < 0)
            return true;
        foreach (var line in _lines)
        {
            if (line.Tank != tank)
                continue;
            if (suction)
            {
                if (line.EngineSlot == engine && line.Suction)
                    return true;
            }
            else if ((line.EngineSlot == engine || crossfeed) && Pressurised(line))
            {
                return true;
            }
        }
        return false;
    }

    private bool Pressurised(in FeedLine line)
    {
        if (line.PumpCount == 0)
            return true;
        for (int i = line.PumpStart; i < line.PumpStart + line.PumpCount; i++)
        {
            if (_bus[_pumpVars[i]] >= 0.5 && (_pumpFailed.Length == 0 || _bus[_pumpFailed[i]] < 0.5))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Fuel lost through leaks over <paramref name="dt"/> (s): each tank with a leak failure loses its rate until it is
    /// empty, unusable fuel included (a leak drains the tank from below its pump inlets). Returns the mass lost, kg.
    /// </summary>
    public double Leak(double dt)
    {
        double lost = 0;
        for (int t = 0; t < _leakVars.Length; t++)
        {
            double rate = _bus[_leakVars[t]];
            if (!(rate > 0))
                continue;
            double take = Math.Min(rate * dt, _fuel[t]);
            _fuel[t] -= take;
            lost += take;
        }
        if (lost > 0 && Math.Abs(_lastBuiltFuel - TotalFuel) > 5)
            Rebuild();
        return lost;
    }

    /// <summary>Clears the fuel failures (a serviceable aircraft for a new flight).</summary>
    public void Repair()
    {
        foreach (var v in _leakVars)
            _bus[v] = 0;
        foreach (var v in _pumpFailed)
            _bus[v] = 0;
    }

    private bool CrossfeedOpen => _crossfeed.IsValid && _bus[_crossfeed] >= 0.5;

    /// <summary>Publishes, per engine, whether any usable fuel can reach it.</summary>
    private void UpdateFeedPressure()
    {
        bool crossfeed = CrossfeedOpen;
        for (int e = 0; e < _engineIds.Length; e++)
        {
            bool fed = false;
            for (int t = 0; t < _fuel.Length && !fed; t++)
                fed = _fuel[t] - _unusable[t] > 1e-9 && (Reaches(e, t, false, crossfeed) || Reaches(e, t, true, crossfeed));
            _bus[_feedOut[e]] = fed ? 1 : 0;
        }
        _bus[_outCrossfeedOpen] = crossfeed ? 1 : 0;
    }

    private double SumFuel()
    {
        double sum = 0;
        foreach (double f in _fuel)
            sum += f;
        return sum;
    }

    public void Publish()
    {
        for (int i = 0; i < _fuel.Length; i++)
            _bus[_fuelVars[i]] = _fuel[i];
        _bus[_outMass] = Properties.Mass;
        _bus[_outCgX] = Cg.X;
        _bus[_outCgY] = Cg.Y;
        if (_outCgMac.IsValid)
            _bus[_outCgMac] = CgPercentMac;
        _bus[_outFuel] = TotalFuel;
        _bus[_outUsable] = UsableFuel;
        _bus[_outZeroFuel] = Properties.Mass - TotalFuel;
        UpdateFeedPressure();
        PublishImbalance();
    }

    /// <summary>Lateral imbalance of each declared tank pair against the package's in-flight limit.</summary>
    private void PublishImbalance()
    {
        for (int k = 0; k < _imbalanceKg.Length; k++)
        {
            var status = _sheet.Imbalance(k, _fuel);
            _bus[_imbalanceKg[k]] = status.Imbalance;
            _bus[_imbalanceLimit[k]] = status.Limit;
            _bus[_imbalanceExceeded[k]] = status.Exceeded ? 1 : 0;
        }
    }

    /// <summary>
    /// A new flight: mass, CG and inertia recomputed at the current contents (the rebuild point of the burn, which only
    /// rebuilds every few kilograms, starts where a new model starts) and published.
    /// </summary>
    public void ResetDynamics()
    {
        if (_bus is null)
        {
            Rebuild();
            return;
        }
        // The load on the bus is the new flight's (the host wrote its start state before the placement).
        for (int i = 0; i < _fuel.Length; i++)
            _fuel[i] = Math.Clamp(_bus[_fuelVars[i]], 0, _def.Tanks[i].Capacity);
        for (int i = 0; i < _payload.Length; i++)
            _payload[i] = Math.Max(0, _bus[_payloadVars[i]]);
        Rebuild();
        Publish();
        UpdateFeedPressure();
    }

    /// <summary>Recomputes mass, CG and inertia (allocation-free: runs during flight as fuel burns).</summary>
    private void Rebuild()
    {
        var emptyCg = FlightComponent.Vec(_def.EmptyCg);
        double mass = _def.EmptyMass;
        var moment = emptyCg * _def.EmptyMass;
        for (int i = 0; i < _payload.Length; i++)
        {
            mass += _payload[i];
            moment += FlightComponent.Vec(_def.Payload[i].Position) * _payload[i];
        }
        for (int i = 0; i < _fuel.Length; i++)
        {
            mass += _fuel[i];
            moment += FlightComponent.Vec(_def.Tanks[i].Position) * _fuel[i];
        }
        var cg = moment / mass;

        var e = _def.EmptyInertia;
        var inertia = new Mat3d(e[0], 0, -e[3], 0, e[1], 0, -e[3], 0, e[2])
                      + Mat3d.PointMassInertia(_def.EmptyMass, emptyCg - cg);
        for (int i = 0; i < _payload.Length; i++)
            inertia += Mat3d.PointMassInertia(_payload[i], FlightComponent.Vec(_def.Payload[i].Position) - cg);
        for (int i = 0; i < _fuel.Length; i++)
            inertia += Mat3d.PointMassInertia(_fuel[i], FlightComponent.Vec(_def.Tanks[i].Position) - cg);

        Properties = new MassProperties(mass, inertia);
        Cg = cg;
        _lastBuiltFuel = TotalFuel;
    }
}
