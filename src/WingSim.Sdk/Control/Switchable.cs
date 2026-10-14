using WingSim.Sdk.Scripting;

namespace WingSim.Sdk.Control;

/// <summary>Failure of a <see cref="Switchable"/> source or consumer.</summary>
public enum SwitchableFailure
{
    /// <summary>Working normally.</summary>
    None = 0,

    /// <summary>Delivers nothing (a generator off line, a pump that stopped, a bus that lost its feed).</summary>
    Off = 1,

    /// <summary>Delivers <see cref="Switchable.DegradedFactor"/> of its supply (a worn pump, a generator in limited mode).</summary>
    Degraded = 2,
}

/// <summary>
/// An electrical or hydraulic source or consumer with a switch and a failure (research 14 A1 §3.2): output = supply
/// when switched on and serviceable, a fraction of it when degraded, nothing when off or failed. The building block of
/// the electrical and hydraulic systems of packages (workstreams A2/A3); a failed generator stops feeding its bus and
/// the bus switches off what depends on it, so failures propagate through the model, never "from outside".
/// Allocation-free.
/// </summary>
public sealed class Switchable
{
    private VarRef _failureVar;
    private bool _failureBound;

    /// <summary>The switch (cockpit control or automatic logic).</summary>
    public bool On { get; set; } = true;

    /// <summary>Injected failure (read from the bus each step after <see cref="BindFailure"/>).</summary>
    public SwitchableFailure Failure { get; set; }

    /// <summary>Fraction of the supply delivered while <see cref="SwitchableFailure.Degraded"/>, 0..1.</summary>
    public double DegradedFactor { get; set; } = 0.5;

    /// <summary>Last output.</summary>
    public double Output { get; private set; }

    /// <summary>The last output was positive.</summary>
    public bool Available => Output > 0;

    /// <summary>
    /// Reads the failure from a severity variable (unit <c>ratio</c>) at every <see cref="Update"/>: 0 serviceable,
    /// 1 (or more) <see cref="SwitchableFailure.Off"/>, in between <see cref="SwitchableFailure.Degraded"/> with
    /// <see cref="DegradedFactor"/> = 1 − value (the fraction lost).
    /// </summary>
    /// <param name="loss">The failure variable.</param>
    public void BindFailure(VarRef loss)
    {
        _failureVar = loss;
        _failureBound = true;
    }

    /// <summary>Passes <paramref name="supply"/> (volts, pressure, flow…) through the switch and the failure.</summary>
    /// <param name="supply">What is available upstream.</param>
    /// <returns>What is delivered downstream.</returns>
    public double Update(double supply)
    {
        if (_failureBound)
        {
            double loss = _failureVar.Value;
            if (loss >= 1)
            {
                Failure = SwitchableFailure.Off;
            }
            else if (loss > 0)
            {
                Failure = SwitchableFailure.Degraded;
                DegradedFactor = 1 - loss;
            }
            else
            {
                Failure = SwitchableFailure.None;
            }
        }
        double k = !On || Failure == SwitchableFailure.Off ? 0 : Failure == SwitchableFailure.Degraded ? Math.Clamp(DegradedFactor, 0, 1) : 1;
        Output = supply * k;
        return Output;
    }
}
