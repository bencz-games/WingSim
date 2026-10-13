namespace WingSim.Simulation;

/// <summary>
/// Converts variable frame times into a whole number of fixed simulation steps ("fix your timestep").
/// The remainder becomes <see cref="Alpha"/>, used by the renderer to interpolate between the last two
/// simulated states. A cap on steps per frame prevents the spiral of death after a hitch.
/// </summary>
public sealed class FixedStepClock
{
    private double _accumulator;

    /// <summary>Creates the clock.</summary>
    /// <param name="stepHz">Physics rate, Hz (240 by convention; never change per frame).</param>
    /// <param name="maxStepsPerFrame">Cap on steps per frame; time beyond it is dropped.</param>
    public FixedStepClock(double stepHz = 240.0, int maxStepsPerFrame = 24)
    {
        Step = 1.0 / stepHz;
        MaxStepsPerFrame = maxStepsPerFrame;
    }

    /// <summary>Fixed step length, s.</summary>
    public double Step { get; }

    /// <summary>Cap on steps per call to <see cref="Accumulate"/>.</summary>
    public int MaxStepsPerFrame { get; }

    /// <summary>Simulated time, seconds.</summary>
    public double Time { get; private set; }

    /// <summary>Interpolation factor between the previous and current state, in [0, 1).</summary>
    public double Alpha => _accumulator / Step;

    /// <summary>Number of steps dropped because the frame took too long (diagnostics).</summary>
    public long DroppedSteps { get; private set; }

    /// <summary>Adds frame time and returns how many fixed steps the caller must run now.</summary>
    public int Accumulate(double realDt, double timeScale = 1.0)
    {
        _accumulator += Math.Max(0.0, realDt) * timeScale;
        int steps = (int)(_accumulator / Step);
        if (steps > MaxStepsPerFrame)
        {
            DroppedSteps += steps - MaxStepsPerFrame;
            steps = MaxStepsPerFrame;
            _accumulator = 0;
        }
        else
        {
            _accumulator -= steps * Step;
        }
        Time += steps * Step;
        return steps;
    }
}
