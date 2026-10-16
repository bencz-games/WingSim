namespace WingSim.Sdk.Control;

/// <summary>
/// Consolidation of one parameter measured by three independent sources (three ADRs, three IRs, three AoA vanes), as a
/// fly-by-wire or flight guidance computer does it (research 14 A3 §2.6, A4 §2.5; structure from the BEA reports on
/// D-AXLA, 2010, and AF447, 2012; Traverse, Lacaze &amp; Souyris 2004):
/// <list type="bullet">
/// <item>a source whose word is not valid (<see cref="SensorValidity.NoComputedData"/>, <see cref="SensorValidity.FailureWarning"/>)
/// is left out at once;</item>
/// <item>with three valid sources the output is the <b>median</b>; a source that stays farther than
/// <see cref="Threshold"/> from it for <see cref="ConfirmTime"/> is <b>rejected</b> for the rest of the flight
/// (<see cref="Reset"/>). Two sources that agree on a wrong value therefore out-vote the right one: the XL888T case,
/// where two AoA vanes frozen at the same angle made the computers reject the third, good one;</item>
/// <item>with two sources left the output is their mean, and if they differ by more than the threshold for the
/// confirmation time the computer can no longer tell which one is right: <see cref="Disagree"/> latches (what makes an
/// Airbus revert to alternate law on a dual ADR disagreement);</item>
/// <item>with one source left the output is that source (<see cref="Sources"/> = 1: no monitoring possible); with none
/// the last output is held and <see cref="Consolidated"/> is false.</item>
/// </list>
/// The thresholds and confirmation times of the real computers are not public; each package states its own [est].
/// Allocation-free.
/// </summary>
public sealed class TriplexMonitor
{
    private readonly double[] _deviationTime = new double[3];
    private readonly bool[] _rejected = new bool[3];
    private double _disagreeTime;

    /// <summary>Creates a monitor.</summary>
    /// <param name="threshold">Largest deviation from the consolidated value tolerated, in the parameter's unit (&gt; 0).</param>
    /// <param name="confirmTime">Time the deviation must last before a source is rejected, s (≥ 0).</param>
    public TriplexMonitor(double threshold, double confirmTime)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(threshold);
        ArgumentOutOfRangeException.ThrowIfNegative(confirmTime);
        Threshold = threshold;
        ConfirmTime = confirmTime;
    }

    /// <summary>Largest tolerated deviation, parameter unit.</summary>
    public double Threshold { get; }

    /// <summary>Confirmation time of a deviation, s.</summary>
    public double ConfirmTime { get; }

    /// <summary>The consolidated value.</summary>
    public double Value { get; private set; }

    /// <summary>Number of valid, non-rejected sources used for <see cref="Value"/> this step (0–3).</summary>
    public int Sources { get; private set; }

    /// <summary>The last two sources disagreed beyond the threshold for the confirmation time (latched for the flight).</summary>
    public bool Disagree { get; private set; }

    /// <summary>
    /// The value is monitored: at least two valid, non-rejected sources and no disagreement between the last two. What a
    /// flight control computer needs to stay in its normal law.
    /// </summary>
    public bool Consolidated => Sources >= 2 && !Disagree;

    /// <summary>Whether source <paramref name="index"/> (0–2) was rejected by the monitoring.</summary>
    /// <param name="index">Source index.</param>
    /// <returns>True once rejected.</returns>
    public bool IsRejected(int index) => _rejected[index];

    /// <summary>A new flight: every source accepted again, no disagreement, the timers cleared.</summary>
    public void Reset()
    {
        Array.Clear(_deviationTime);
        Array.Clear(_rejected);
        _disagreeTime = 0;
        Disagree = false;
        Sources = 0;
    }

    /// <summary>Consolidates one step.</summary>
    /// <param name="a">Source 1 value.</param>
    /// <param name="validA">Source 1 word valid (<see cref="SensorValidity.Normal"/>).</param>
    /// <param name="b">Source 2 value.</param>
    /// <param name="validB">Source 2 word valid.</param>
    /// <param name="c">Source 3 value.</param>
    /// <param name="validC">Source 3 word valid.</param>
    /// <param name="dt">Step, s.</param>
    /// <returns>The consolidated value.</returns>
    public double Update(double a, bool validA, double b, bool validB, double c, bool validC, double dt)
    {
        bool ua = validA && !_rejected[0], ub = validB && !_rejected[1], uc = validC && !_rejected[2];
        int n = (ua ? 1 : 0) + (ub ? 1 : 0) + (uc ? 1 : 0);
        if (n == 3)
        {
            double m = Median(a, b, c);
            Monitor(0, a, m, dt);
            Monitor(1, b, m, dt);
            Monitor(2, c, m, dt);
            Value = m;
            _disagreeTime = 0;
        }
        else
        {
            for (int i = 0; i < 3; i++)
                _deviationTime[i] = 0;
            if (n == 2)
            {
                double x = ua ? a : b;
                double y = ua && ub ? b : c;
                Value = 0.5 * (x + y);
                _disagreeTime = Math.Abs(x - y) > Threshold ? _disagreeTime + dt : 0;
                if (_disagreeTime >= ConfirmTime && _disagreeTime > 0)
                    Disagree = true;
            }
            else if (n == 1)
            {
                Value = ua ? a : ub ? b : c;
                _disagreeTime = 0;
            }
        }
        Sources = n;
        return Value;
    }

    private void Monitor(int i, double x, double median, double dt)
    {
        _deviationTime[i] = Math.Abs(x - median) > Threshold ? _deviationTime[i] + dt : 0;
        if (_deviationTime[i] > 0 && _deviationTime[i] >= ConfirmTime)
            _rejected[i] = true;
    }

    /// <summary>Median of three values.</summary>
    /// <param name="a">First value.</param>
    /// <param name="b">Second value.</param>
    /// <param name="c">Third value.</param>
    /// <returns>The middle one.</returns>
    public static double Median(double a, double b, double c) => Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));
}
