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
}
