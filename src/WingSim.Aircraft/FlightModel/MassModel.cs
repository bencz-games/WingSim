using WingSim.Core.Mathematics;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.Aircraft.FlightModel;

/// <summary>
/// Mass, CG and inertia from the empty airframe, payload stations and fuel tanks. Fuel is drawn by
/// tank priority (centre tank first on airliners), and the mass properties are rebuilt as it burns.
/// </summary>
public sealed class MassModel
{
    private readonly MassDefinition _def;
    private readonly double[] _fuel;
    private readonly double[] _payload;
    private readonly int[][] _priorityGroups; // tank indices grouped by burn priority, lowest first
    private VariableBus _bus = null!;
    private VarHandle[] _fuelVars = [];
    private VarHandle[] _payloadVars = [];
    private VarHandle _outMass, _outCgX, _outFuel;
    private double _lastBuiltFuel;

    public MassModel(MassDefinition def)
    {
        _def = def;
        _fuel = def.Tanks.Select(t => t.Initial).ToArray();
        _payload = def.Payload.Select(p => p.Mass).ToArray();
        _priorityGroups = def.Tanks.Select((t, i) => (t.Priority, i)).GroupBy(x => x.Priority)
            .OrderBy(g => g.Key).Select(g => g.Select(x => x.i).ToArray()).ToArray();
        Rebuild();
    }

    public MassProperties Properties { get; private set; }

    /// <summary>Centre of gravity in datum coordinates.</summary>
    public Vec3d Cg { get; private set; }

    public double TotalFuel => SumFuel();

    public void Bind(VariableBus bus)
    {
        _bus = bus;
        _fuelVars = _def.Tanks.Select((t, i) => bus.Register($"fuel.{t.Name}.kg", "kg", t.Initial, "mass")).ToArray();
        _payloadVars = _def.Payload.Select(p => bus.Register($"payload.{p.Name}.kg", "kg", p.Mass, "mass")).ToArray();
        _outMass = bus.Register("mass.total_kg", "kg", Properties.Mass, "mass");
        _outCgX = bus.Register("mass.cg_x_m", "m", Cg.X, "mass");
        _outFuel = bus.Register("fuel.total_kg", "kg", TotalFuel, "mass");
    }

    /// <summary>Reads payload/fuel edits made through the bus (UI, scripts, load sheet).</summary>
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
    }

    /// <summary>Burns <paramref name="kg"/> of fuel by tank priority (allocation-free). Returns the amount burned.</summary>
    public double Burn(double kg)
    {
        double remaining = kg;
        foreach (var group in _priorityGroups)
        {
            while (remaining > 1e-12)
            {
                int withFuel = 0;
                foreach (int i in group)
                {
                    if (_fuel[i] > 0)
                        withFuel++;
                }
                if (withFuel == 0)
                    break;
                double share = remaining / withFuel;
                foreach (int i in group)
                {
                    double take = Math.Min(share, _fuel[i]);
                    _fuel[i] -= take;
                    remaining -= take;
                }
            }
        }
        // Mass properties change slowly: rebuild every ~5 kg burned.
        if (Math.Abs(_lastBuiltFuel - TotalFuel) > 5)
            Rebuild();
        return kg - remaining;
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
        _bus[_outFuel] = TotalFuel;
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
