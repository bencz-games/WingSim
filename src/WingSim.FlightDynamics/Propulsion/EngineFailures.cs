using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Propulsion;

/// <summary>
/// The failure variables every engine component registers for its engine N (research 14 A1 §3.3), with the same names
/// for every engine kind so the instructor station, scenarios and catalogues do not depend on the type:
/// <list type="bullet">
/// <item><c>failures.engine.N.flameout</c> (bool): combustion cannot be sustained (contaminated fuel, a failed fuel
/// control); the engine flames out and runs down, and it relights once the failure is repaired.</item>
/// <item><c>failures.engine.N.seize</c> (bool): the rotors seize; they stop within a few seconds, the fan disc drags
/// more than a windmilling one and the spool's angular momentum reacts on the airframe.</item>
/// <item><c>failures.engine.N.fire</c> (bool): a fire in the nacelle. The engine keeps running until the fuel is shut
/// off; the fire protection system (package script: detection loop, warning, fire switch, bottles) reads this variable
/// and clears it when an extinguishing agent puts the fire out.</item>
/// <item><c>failures.engine.N.thrust_loss</c> (ratio 0..1): partial power loss; the fraction of the power range above
/// idle the control can no longer reach (damaged core, a stuck bleed), with a hotter EGT for the same speed.</item>
/// </list>
/// 0 is serviceable. The component owns the effect; writers (IOS, scenarios, tests) only set the variable.
/// </summary>
public struct EngineFailures
{
    private VariableBus _bus;
    private VarHandle _flameout, _seize, _fire, _thrustLoss;

    /// <summary>Registers the failure variables of engine <paramref name="index"/>.</summary>
    public void Bind(VariableBus bus, int index, string owner)
    {
        ArgumentNullException.ThrowIfNull(bus);
        _bus = bus;
        string p = $"failures.engine.{index}.";
        _flameout = bus.Register(p + "flameout", "bool", 0, owner, "Failure: combustion cannot be sustained (flame-out; relight after repair)");
        _seize = bus.Register(p + "seize", "bool", 0, owner, "Failure: rotors seized (stop, fan drag, spool reaction torque)");
        _fire = bus.Register(p + "fire", "bool", 0, owner, "Failure: nacelle fire (cleared by the extinguishing agent)");
        _thrustLoss = bus.Register(p + "thrust_loss", "ratio", 0, owner, "Failure: fraction of the power range above idle lost");
    }

    /// <summary>Combustion cannot be sustained.</summary>
    public readonly bool Flameout => _bus is not null && _bus[_flameout] >= 0.5;

    /// <summary>The rotors are seized.</summary>
    public readonly bool Seized => _bus is not null && _bus[_seize] >= 0.5;

    /// <summary>A fire burns in the nacelle.</summary>
    public readonly bool Fire => _bus is not null && _bus[_fire] >= 0.5;

    /// <summary>Fraction of the power range above idle lost, 0..1.</summary>
    public readonly double ThrustLoss => _bus is null ? 0 : Math.Clamp(_bus[_thrustLoss], 0, 1);

    /// <summary>Clears every failure (a fresh, serviceable engine for a new flight).</summary>
    public readonly void Repair()
    {
        if (_bus is null)
            return;
        _bus[_flameout] = 0;
        _bus[_seize] = 0;
        _bus[_fire] = 0;
        _bus[_thrustLoss] = 0;
    }
}
