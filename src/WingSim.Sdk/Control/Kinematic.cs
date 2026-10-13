namespace WingSim.Sdk.Control;

/// <summary>
/// A device that moves between detents at a speed set per segment by its published transit times: flaps, gear,
/// slats, a speedbrake lever actuator. The block JSBSim calls <c>&lt;kinematic&gt;</c> (<c>FGKinemat</c>),
/// re-implemented. Example (737 flaps): detents 0, 1, 2, 5, 10, 15, 25, 30, 40° and segment times 8, 3, 4, 4, 3, 5, 3,
/// 7 s give the FCOM's ≈ 37 s from UP to 40. Allocation-free after construction.
/// </summary>
public sealed class Kinematic
{
    private readonly double[] _positions;
    private readonly double[] _times;

    /// <summary>Creates the device at its first detent.</summary>
    /// <param name="positions">Detent positions, strictly increasing (at least two).</param>
    /// <param name="segmentTimes">Transit time of each segment between consecutive detents, s (one fewer than positions).</param>
    public Kinematic(IReadOnlyList<double> positions, IReadOnlyList<double> segmentTimes)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(segmentTimes);
        if (positions.Count < 2 || segmentTimes.Count != positions.Count - 1)
            throw new ArgumentException("A kinematic needs n ≥ 2 detents and n − 1 segment times.");
        _positions = [.. positions];
        _times = [.. segmentTimes];
        for (int i = 1; i < _positions.Length; i++)
        {
            if (_positions[i] <= _positions[i - 1])
                throw new ArgumentException("Kinematic detents must be strictly increasing.");
            if (!(_times[i - 1] > 0))
                throw new ArgumentException("Kinematic segment times must be positive.");
        }
        Output = _positions[0];
    }

    /// <summary>Number of detents.</summary>
    public int DetentCount => _positions.Length;

    /// <summary>Position of detent <paramref name="index"/>.</summary>
    public double Detent(int index) => _positions[index];

    /// <summary>Current position.</summary>
    public double Output { get; private set; }

    /// <summary>True while moving towards the last commanded position.</summary>
    public bool InTransit { get; private set; }

    /// <summary>Places the device at <paramref name="position"/> without transit (initial conditions).</summary>
    public void Reset(double position)
    {
        Output = Math.Clamp(position, _positions[0], _positions[^1]);
        InTransit = false;
    }

    /// <summary>
    /// The rate (position units per second) of the segment the device is in when travelling towards
    /// <paramref name="target"/>: each segment is crossed in its own published time.
    /// </summary>
    public double RateTowards(double target)
    {
        double current = Output;
        bool extending = target > current;
        for (int k = 0; k < _times.Length; k++)
        {
            double a = _positions[k], b = _positions[k + 1];
            bool inside = extending ? current >= a && current < b : current > a && current <= b;
            if (inside)
                return (b - a) / _times[k];
        }
        return 1.0;
    }

    /// <summary>Moves towards the detent with index <paramref name="detent"/> (clamped to the valid range) for one step.</summary>
    public double UpdateToDetent(int detent, double dt) => Update(_positions[Math.Clamp(detent, 0, _positions.Length - 1)], dt);

    /// <summary>Moves towards <paramref name="target"/> (clamped to the travel) for one step and returns the position.</summary>
    public double Update(double target, double dt)
    {
        target = Math.Clamp(target, _positions[0], _positions[^1]);
        double step = RateTowards(target) * dt;
        double current = Output;
        Output = Math.Abs(target - current) <= step ? target : current + Math.Sign(target - current) * step;
        InTransit = Output != target;
        return Output;
    }
}
