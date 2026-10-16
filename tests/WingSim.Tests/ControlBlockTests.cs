using WingSim.Core.Mathematics;
using WingSim.Sdk.Control;

namespace WingSim.Tests;

/// <summary>
/// The control-block library (<c>WingSim.Sdk.Control</c>) against analytic responses: rate limits, exact lags,
/// Tustin filters, the spring-mass-damper, anti-windup and sensor statistics.
/// </summary>
public sealed class ControlBlockTests
{
    private const double Dt = 1.0 / 240.0;

    [Fact]
    public void PureRateLimitIsMoveTowards()
    {
        var actuator = new Actuator(rate: 50);
        actuator.Reset(0);
        double reference = 0;
        for (int i = 0; i < 240; i++)
        {
            double command = i < 120 ? 20 : -15;
            reference = MathUtil.MoveTowards(reference, command, 50 * Dt);
            Assert.Equal(reference, actuator.Update(command, Dt)); // bit-identical
        }
    }

    [Fact]
    public void SeparateRatesAndTravelLimits()
    {
        var actuator = new Actuator(minimum: -10, maximum: 10) { RateIncrease = 20, RateDecrease = 5 };
        actuator.Reset(0);
        for (int i = 0; i < 24; i++)
            actuator.Update(100, Dt);
        Assert.Equal(2.0, actuator.Output, 1e-12);       // 20 °/s for 0.1 s
        for (int i = 0; i < 240; i++)
            actuator.Update(100, Dt);
        Assert.Equal(10, actuator.Output);               // travel limit
        Assert.True(actuator.Saturated);
        for (int i = 0; i < 48; i++)
            actuator.Update(-100, Dt);
        Assert.Equal(9.0, actuator.Output, 1e-9);        // the internal state stopped at the limit: 5 °/s for 0.2 s
    }

    [Fact]
    public void ActuatorLagIsExactAndIndependentOfTheStep()
    {
        var fine = new Actuator { TimeConstant = 0.5 };
        var coarse = new Actuator { TimeConstant = 0.5 };
        fine.Reset(0);
        coarse.Reset(0);
        for (int i = 0; i < 240; i++)
            fine.Update(1, Dt);
        for (int i = 0; i < 10; i++)
            coarse.Update(1, 0.1);
        double analytic = 1 - Math.Exp(-1 / 0.5);
        Assert.Equal(analytic, fine.Output, 1e-12);
        Assert.Equal(analytic, coarse.Output, 1e-12);
    }

    [Fact]
    public void DeadbandHysteresisBiasAndFailures()
    {
        var deadband = new Actuator { DeadbandWidth = 2 };
        Assert.Equal(0, deadband.Update(0.9, Dt));
        Assert.Equal(1.0, deadband.Update(2, Dt), 12);

        var backlash = new Actuator { HysteresisWidth = 1 };
        backlash.Reset(0);
        Assert.Equal(0, backlash.Update(0.4, Dt));        // inside the play
        Assert.Equal(0.5, backlash.Update(1.0, Dt), 12);  // drags the output half a width behind
        Assert.Equal(0.5, backlash.Update(0.2, Dt), 12);  // reversing: the play is crossed first
        Assert.Equal(-0.3, backlash.Update(-0.8, Dt), 12);

        var failed = new Actuator(rate: 0, minimum: -20, maximum: 25) { Bias = 0.5 };
        failed.Reset(5);
        failed.Failure = ActuatorFailure.Stuck;
        Assert.Equal(5, failed.Update(10, Dt));
        failed.Failure = ActuatorFailure.Hardover;
        Assert.Equal(25, failed.Update(1, Dt));
        Assert.Equal(-20, failed.Update(-1, Dt));
        failed.Failure = ActuatorFailure.Zero;
        Assert.Equal(0.5, failed.Update(10, Dt));          // zero command plus the rigging bias
    }

    [Fact]
    public void KinematicCrossesEachSegmentInItsPublishedTime()
    {
        // 737 MAX flaps (FCOM): UP→40 through 1, 2, 5, 10, 15, 25, 30 in 37 s.
        var flaps = new Kinematic([0, 1, 2, 5, 10, 15, 25, 30, 40], [8, 3, 4, 4, 3, 5, 3, 7]);
        double t = 0;
        while (flaps.Output < 40 && t < 60)
        {
            flaps.UpdateToDetent(8, Dt);
            t += Dt;
        }
        Assert.Equal(37, t, 0.05); // at most one step lost per detent crossing
        Assert.False(flaps.InTransit);
        flaps.Update(30, 3.5); // half the 30→40 segment back: 7 s per 10°
        Assert.Equal(35, flaps.Output, 1e-9);
    }

    [Fact]
    public void LagAndWashoutAreComplementary()
    {
        var lag = new LagFilter(3);
        var washout = new WashoutFilter(3);
        lag.Reset(0);
        washout.Reset(0);
        for (int i = 0; i < 240 * 3; i++)
        {
            double l = lag.Update(2, Dt), w = washout.Update(2, Dt);
            Assert.Equal(2, l + w, 1e-12);
        }
        Assert.Equal(2 * Math.Exp(-1), washout.Output, 1e-9); // one time constant later
    }

    [Fact]
    public void LeadLagHasItsDcGainAndHighFrequencyGain()
    {
        var filter = FirstOrderFilter.LeadLag(2, 0.5);
        filter.Reset(0);
        double first = filter.Update(1, Dt);
        // Tustin: the first output after a step is (2τ_lead/dt + 1)/(2τ_lag/dt + 1).
        Assert.Equal((2 * 2 / Dt + 1) / (2 * 0.5 / Dt + 1), first, 1e-12);
        for (int i = 0; i < 240 * 10; i++)
            filter.Update(1, Dt);
        Assert.Equal(1, filter.Output, 1e-6);
    }

    [Fact]
    public void SecondOrderStepOvershootMatchesTheDampingRatio()
    {
        var column = new SecondOrderFilter(8, 0.5);
        column.Reset(0);
        double peak = 0;
        for (int i = 0; i < 240 * 3; i++)
            peak = Math.Max(peak, column.Update(1, Dt));
        double overshoot = Math.Exp(-Math.PI * 0.5 / Math.Sqrt(1 - 0.25)); // 16.3 %
        Assert.Equal(1 + overshoot, peak, 0.01);
        Assert.Equal(1, column.Output, 1e-3);
    }

    [Fact]
    public void IntegratorIsTrapezoidalAndLimited()
    {
        var integrator = new Integrator(maximum: 1);
        integrator.Reset(0);
        for (int i = 0; i < 120; i++)
            integrator.Update(1, Dt);
        Assert.Equal(0.5, integrator.Output, 1e-12);
        for (int i = 0; i < 1000; i++)
            integrator.Update(1, Dt);
        Assert.Equal(1, integrator.Output);
        integrator.Update(-1, Dt, hold: true);
        Assert.Equal(1, integrator.Output);
    }

    [Fact]
    public void PidRegulatesAFirstOrderPlantWithoutWindup()
    {
        // Plant: dx/dt = (u − x)/τ, τ = 1 s. PI tuned to cancel the pole: Kp = 2, Ki = 2 → closed loop 1/(0.5 s + 1).
        var pid = new Pid(2, 2, 0, -1.5, 1.5);
        double x = 0;
        for (int i = 0; i < 240 * 10; i++)
        {
            double u = pid.Update(1, x, Dt);
            x += (u - x) * (1 - Math.Exp(-Dt));
        }
        Assert.Equal(1, x, 1e-3);

        // Saturated for a long time towards an unreachable target: no windup, so the output leaves the limit
        // as soon as the target comes back within reach.
        var limited = new Pid(1, 5, 0, -1, 1);
        double y = 0;
        for (int i = 0; i < 240 * 10; i++)
        {
            double u = limited.Update(10, y, Dt);
            y += (u - y) * (1 - Math.Exp(-Dt));
        }
        Assert.True(limited.Saturated);
        limited.Update(0.5, y, Dt);
        for (int i = 0; i < 24; i++)
            limited.Update(0.5, y, Dt);
        Assert.True(limited.Output < 1, $"output {limited.Output:0.000} still wound up");
    }

    [Fact]
    public void SensorNoiseStatisticsDelayAndQuantisation()
    {
        var noisy = new Sensor { NoiseSigma = 0.5 };
        noisy.Reset(0);
        double sum = 0, sumSq = 0;
        const int n = 200_000;
        for (int i = 0; i < n; i++)
        {
            double v = noisy.Update(0, Dt);
            sum += v;
            sumSq += v * v;
        }
        double mean = sum / n, sigma = Math.Sqrt(sumSq / n - mean * mean);
        Assert.InRange(mean, -0.01, 0.01);
        Assert.Equal(0.5, sigma, 0.01);

        var delayed = new Sensor(delaySteps: 3) { Quantum = 0.25 };
        delayed.Reset(0);
        Assert.Equal(0, delayed.Update(1.1, Dt));
        Assert.Equal(0, delayed.Update(1.1, Dt));
        Assert.Equal(0, delayed.Update(1.1, Dt));
        Assert.Equal(1.0, delayed.Update(1.1, Dt));      // three steps late, rounded to the quantum

        var replay1 = new Sensor(seed: 42) { NoiseSigma = 1 };
        var replay2 = new Sensor(seed: 42) { NoiseSigma = 1 };
        for (int i = 0; i < 100; i++)
            Assert.Equal(replay1.Update(0, Dt), replay2.Update(0, Dt));
    }

    /// <summary>
    /// Research 14 A1 §3.2: each <see cref="SensorFailure"/> mode against its analytic response, read from a bus variable
    /// through <see cref="Sensor.BindFailure"/>, with a validity that tells a detected failure (railed: failure warning;
    /// invalid: no computed data) from a reading that is valid but wrong (frozen, bias, drift, noise, erratic).
    /// </summary>
    [Fact]
    public void SensorFailureModes()
    {
        var bus = new WingSim.Sdk.Variables.VariableBus();
        var failure = new WingSim.Sdk.Scripting.VarRef(bus, bus.Register("failures.airdata.pitot.mode", "enum"));
        bus.Freeze();
        var s = new Sensor(seed: 7) { Minimum = 0, Maximum = 400, FailureBias = 12, FailureDriftRate = 2, FailureNoiseSigma = 3, ErraticJump = 40, ErraticRate = 2 };
        s.BindFailure(failure);
        double t = 0;
        double True(double time) => 150 + 5 * time; // a steady acceleration, kt
        void Run(double seconds)
        {
            for (int i = 0; i < (int)Math.Round(seconds / Dt); i++)
            {
                t += Dt;
                s.Update(True(t), Dt);
            }
        }
        Run(1);
        Assert.Equal(True(t), s.Output, 1e-9);
        Assert.Equal(SensorValidity.Normal, s.Validity);

        failure.Value = (double)SensorFailure.Frozen;
        double last = s.Output;
        Run(2);
        Assert.Equal(last, s.Output);                                   // held at the last good reading
        Assert.Equal(SensorValidity.Normal, s.Validity);                // valid, but wrong

        failure.Value = (double)SensorFailure.Bias;
        Run(1);
        Assert.Equal(True(t) + 12, s.Output, 1e-9);

        failure.Value = (double)SensorFailure.Drift;
        Run(3);
        Assert.Equal(True(t) + 2 * 3, s.Output, 1e-6);                 // the ramp starts at the onset

        failure.Value = (double)SensorFailure.Noise;
        double sum = 0, sumSq = 0;
        const int n = 100_000;
        for (int i = 0; i < n; i++)
        {
            double e = s.Update(200, Dt) - 200;
            sum += e;
            sumSq += e * e;
        }
        Assert.Equal(3, Math.Sqrt(sumSq / n - sum * sum / n / n), 0.06);

        failure.Value = (double)SensorFailure.Railed;
        s.Update(200, Dt);
        Assert.Equal(400, s.Output);
        Assert.Equal(SensorValidity.FailureWarning, s.Validity);         // the range monitor trips

        failure.Value = (double)SensorFailure.Erratic;
        int jumps = 0;
        double previousOffset = double.NaN;
        var offsets = new HashSet<double>();
        s.FailureNoiseSigma = 0;
        for (int i = 0; i < 240 * 60; i++)
        {
            double offset = s.Update(200, Dt) - 200;
            Assert.InRange(offset, -40, 40);
            if (!double.IsNaN(previousOffset) && offset != previousOffset)
                jumps++;
            previousOffset = offset;
            offsets.Add(offset);
        }
        Assert.InRange(jumps, 90, 150);                                  // Poisson, 2 per second for 60 s: 120 ± 3σ

        failure.Value = (double)SensorFailure.Invalid;
        s.Update(250, Dt);
        Assert.Equal(SensorValidity.NoComputedData, s.Validity);

        failure.Value = 0;                                              // repaired: the healthy chain kept running
        s.Update(260, Dt);
        Assert.Equal(260, s.Output, 1e-9);
        Assert.Equal(SensorValidity.Normal, s.Validity);
    }

    /// <summary>The actuator failure modes added for A1 (floating, slow rate, oscillating) and the bus-bound failure.</summary>
    [Fact]
    public void ActuatorFloatingSlowAndOscillatingFailures()
    {
        var bus = new WingSim.Sdk.Variables.VariableBus();
        var mode = new WingSim.Sdk.Scripting.VarRef(bus, bus.Register("failures.fctl.elevator.L.mode", "enum"));
        bus.Freeze();
        var a = new Actuator(rate: 40, minimum: -20, maximum: 20) { FloatPosition = -8, FloatTimeConstant = 0.5 };
        a.BindFailure(mode);
        a.Reset(10);

        mode.Value = (double)ActuatorFailure.Floating;                 // no pressure: trails to −8° with τ = 0.5 s
        for (int i = 0; i < 120; i++)
            a.Update(10, Dt);
        Assert.Equal(-8 + 18 * Math.Exp(-1), a.Output, 1e-9);

        mode.Value = (double)ActuatorFailure.SlowRate;                 // a quarter of the rate: 10 °/s
        double start = a.Output;
        for (int i = 0; i < 24; i++)
            a.Update(20, Dt);
        Assert.Equal(start + 1.0, a.Output, 1e-9);

        mode.Value = (double)ActuatorFailure.Oscillating;
        a.OscillationAmplitude = 3;
        a.OscillationFrequency = 2;
        a.Reset(0);
        double max = double.MinValue, min = double.MaxValue;
        for (int i = 0; i < 240; i++)
        {
            double y = a.Update(0, Dt);
            max = Math.Max(max, y);
            min = Math.Min(min, y);
        }
        Assert.Equal(3, max, 0.01);
        Assert.Equal(-3, min, 0.01);

        mode.Value = 0;                                                  // repaired: back on the command
        for (int i = 0; i < 240; i++)
            a.Update(5, Dt);
        Assert.Equal(5, a.Output, 1e-9);
        Assert.Equal(ActuatorFailure.None, a.Failure);
    }

    /// <summary>A switchable source: off, degraded by the severity variable (fraction lost), switched off by its switch.</summary>
    [Fact]
    public void SwitchableSourceFailsOffOrDegraded()
    {
        var bus = new WingSim.Sdk.Variables.VariableBus();
        var loss = new WingSim.Sdk.Scripting.VarRef(bus, bus.Register("failures.elec.gen.1.loss", "ratio"));
        bus.Freeze();
        var generator = new Switchable();
        generator.BindFailure(loss);
        Assert.Equal(115, generator.Update(115));
        loss.Value = 0.25;
        Assert.Equal(115 * 0.75, generator.Update(115), 1e-12);
        Assert.Equal(SwitchableFailure.Degraded, generator.Failure);
        loss.Value = 1;
        Assert.Equal(0, generator.Update(115));
        Assert.False(generator.Available);
        loss.Value = 0;
        generator.On = false;
        Assert.Equal(0, generator.Update(115));
    }

    /// <summary>
    /// The triplex monitor (research 14 A3 §2.6): the median of three; a source that stays beyond the threshold for the
    /// confirmation time is rejected for the flight; an invalid word is left out at once; the two remaining that
    /// disagree latch a disagreement; a reset accepts every source again.
    /// </summary>
    [Fact]
    public void TriplexMonitorVotesRejectsAndLatches()
    {
        var m = new TriplexMonitor(threshold: 5, confirmTime: 1);
        Assert.Equal(11, m.Update(10, true, 11, true, 12, true, Dt));
        Assert.True(m.Consolidated);
        Assert.Equal(3, m.Sources);

        // Source 1 drifts away: the median ignores it at once (12, the middle of 40, 11, 12), the rejection waits for the
        // confirmation time.
        int steps = 0;
        while (!m.IsRejected(0))
        {
            Assert.Equal(12, m.Update(40, true, 11, true, 12, true, Dt), 12);
            steps++;
        }
        Assert.InRange(steps, 239, 241); // 1 s at 240 Hz
        // Rejected for good: even back in agreement it is left out (the mean of the two others).
        Assert.Equal(11.5, m.Update(11, true, 11, true, 12, true, Dt), 12);
        Assert.Equal(2, m.Sources);
        Assert.True(m.Consolidated);

        // An invalid word is left out at once, without a rejection: one source is left.
        Assert.Equal(12, m.Update(11, true, 11, false, 12, true, Dt));
        Assert.Equal(1, m.Sources);
        Assert.False(m.Consolidated);
        Assert.False(m.IsRejected(1));

        // The last two disagree for the confirmation time: the disagreement latches (an Airbus's ADR DISAGREE).
        for (int i = 0; i < 241; i++)
            m.Update(11, true, 11, true, 30, true, Dt);
        Assert.True(m.Disagree);
        Assert.False(m.Consolidated);
        m.Update(11, true, 11, true, 11, true, Dt);
        Assert.True(m.Disagree);

        m.Reset();
        m.Update(11, true, 11, true, 11, true, Dt);
        Assert.False(m.Disagree);
        Assert.False(m.IsRejected(0));
        Assert.Equal(3, m.Sources);
    }

    /// <summary>
    /// Two sources that agree on a wrong value out-vote the right one (the XL888T accident, BEA 2010: AoA 1 and 2 frozen,
    /// AoA 3 right): the median is the wrong value and the good source is rejected.
    /// </summary>
    [Fact]
    public void TwoAgreeingWrongSourcesOutVoteTheRightOne()
    {
        var m = new TriplexMonitor(threshold: 5, confirmTime: 1);
        double alpha = 2;
        for (int i = 0; i < 240 * 5; i++)
        {
            alpha = Math.Min(15, alpha + 3 * Dt); // the real AoA rises; vanes 1 and 2 stay frozen at 2°
            m.Update(2, true, 2, true, alpha, true, Dt);
        }
        Assert.True(m.IsRejected(2));
        Assert.Equal(2, m.Value);
        Assert.True(m.Consolidated); // what the computers see: two agreeing sources, no alarm
    }

    /// <summary>
    /// An ARINC 429 label (research 14 A4 §7): the receiver holds the word sampled at the label rate and delivered after the
    /// transport delay; <see cref="ArincLink.Clear"/> forgets the held word and the words in flight.
    /// </summary>
    [Fact]
    public void ArincLinkSamplesHoldsAndDelays()
    {
        var link = new ArincLink(rateHz: 16, transportDelay: 0.03);
        link.Update(0, SensorValidity.Normal, Dt);
        // A step of the source at t = 0.1 s reaches the receiver at the next transmission (every 1/16 s) plus 30 ms.
        double t = Dt, arrived = double.NaN;
        while (t < 0.5)
        {
            double source = t >= 0.1 ? 10 : 0;
            if (link.Update(source, SensorValidity.Normal, Dt) == 10 && double.IsNaN(arrived))
                arrived = t + Dt;
            t += Dt;
        }
        double nextTransmission = Math.Ceiling(0.1 * 16 - 1e-9) / 16;
        Assert.Equal(nextTransmission + 0.03, arrived, Dt * 1.01);
        link.Update(20, SensorValidity.FailureWarning, Dt);
        link.Clear();
        Assert.Equal(-5, link.Update(-5, SensorValidity.NoComputedData, Dt));
        Assert.Equal(SensorValidity.NoComputedData, link.Validity);
    }

    /// <summary>A reset sensor repeats its noise bit for bit (a reset flight repeats the previous one: research 14 A0 §5).</summary>
    [Fact]
    public void SensorResetRepeatsItsNoise()
    {
        var sensor = new Sensor(seed: 42) { NoiseSigma = 1 };
        sensor.Reset(0);
        var first = new double[50];
        for (int i = 0; i < first.Length; i++)
            first[i] = sensor.Update(0, Dt);
        sensor.Reset(0);
        for (int i = 0; i < first.Length; i++)
            Assert.Equal(first[i], sensor.Update(0, Dt));
    }
}
