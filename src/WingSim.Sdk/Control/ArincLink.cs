namespace WingSim.Sdk.Control;

/// <summary>
/// One label of an avionics data bus (ARINC 429 style) between a source and its receivers: the source's value is
/// <b>sampled at the label's transmission rate</b> and arrives after the equipment's <b>transport delay</b>; between
/// two words the receiver holds the last one (sample and hold). The word carries the sign/status matrix
/// (<see cref="SensorValidity"/>) with it. Control laws and displays that read an air data or inertial value through
/// this link see the latency of the real installation instead of the flight model's instant truth (research 14 A4 §7).
/// <para>
/// Typical rates (ARINC 429 Part 1 attachment 2, ARINC 704/706 [verificar]): inertial attitude and body rates 50–64 Hz,
/// air data CAS/Mach/altitude 16–32 Hz, radio altitude 16–32 Hz. Allocation-free after construction.
/// </para>
/// </summary>
public sealed class ArincLink
{
    private readonly double[] _values;
    private readonly double[] _release;
    private readonly SensorValidity[] _status;
    private int _head, _count;
    private double _time, _sinceTransmit;
    private bool _primed;

    /// <summary>Creates a link.</summary>
    /// <param name="rateHz">Transmission rate of the label, Hz (&gt; 0).</param>
    /// <param name="transportDelay">Delay from sampling to the word being usable by the receiver, s (≥ 0).</param>
    public ArincLink(double rateHz, double transportDelay = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rateHz);
        ArgumentOutOfRangeException.ThrowIfNegative(transportDelay);
        Period = 1.0 / rateHz;
        TransportDelay = transportDelay;
        int capacity = (int)Math.Ceiling(transportDelay / Period) + 2;
        _values = new double[capacity];
        _release = new double[capacity];
        _status = new SensorValidity[capacity];
    }

    /// <summary>Time between two transmissions of the label, s.</summary>
    public double Period { get; }

    /// <summary>Transport delay of the equipment, s.</summary>
    public double TransportDelay { get; }

    /// <summary>The value the receiver holds.</summary>
    public double Value { get; private set; }

    /// <summary>The sign/status matrix of the held word.</summary>
    public SensorValidity Validity { get; private set; }

    /// <summary>Sets the held word and empties the words in flight (a reset, or the receiver's first sample).</summary>
    /// <param name="value">Value to hold.</param>
    /// <param name="validity">Status to hold.</param>
    public void Reset(double value, SensorValidity validity = SensorValidity.Normal)
    {
        Value = value;
        Validity = validity;
        _head = _count = 0;
        _sinceTransmit = 0;
        _time = 0;
        _primed = true;
    }

    /// <summary>
    /// Forgets the held word and the words in flight: the next <see cref="Update"/> starts the link from the source's
    /// value (a placement or a reset flight: the receiver must not hold a word of the previous flight).
    /// </summary>
    public void Clear() => _primed = false;

    /// <summary>
    /// Advances the link by one step: transmits the source's current value when the label is due and delivers every
    /// word whose transport delay has elapsed.
    /// </summary>
    /// <param name="source">The source's value at this step.</param>
    /// <param name="validity">The source's status at this step.</param>
    /// <param name="dt">Step length, s.</param>
    /// <returns>The value the receiver holds after the step.</returns>
    public double Update(double source, SensorValidity validity, double dt)
    {
        if (!_primed)
            Reset(source, validity);
        _time += dt;
        _sinceTransmit += dt;
        if (_sinceTransmit >= Period - 1e-9)
        {
            _sinceTransmit -= Period;
            if (_sinceTransmit > Period)
                _sinceTransmit = 0;
            if (_count == _values.Length)
            {
                // Should not happen with the computed capacity; drop the oldest rather than allocate.
                _head = (_head + 1) % _values.Length;
                _count--;
            }
            int tail = (_head + _count) % _values.Length;
            _values[tail] = source;
            _status[tail] = validity;
            _release[tail] = _time + TransportDelay;
            _count++;
        }
        while (_count > 0 && _release[_head] <= _time + 1e-9)
        {
            Value = _values[_head];
            Validity = _status[_head];
            _head = (_head + 1) % _values.Length;
            _count--;
        }
        return Value;
    }
}
