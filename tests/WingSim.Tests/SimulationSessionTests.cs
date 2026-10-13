using WingSim.Simulation;

namespace WingSim.Tests;

/// <summary>The headless simulation loop: fixed steps from frame time, pause/hold, crash freeze, interpolation.</summary>
public sealed class SimulationSessionTests
{
    [Fact]
    public void AdvanceRunsWholeFixedStepsAndKeepsTheRemainderForInterpolation()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        var session = new SimulationSession { Aircraft = sim.Aircraft };
        var before = sim.Aircraft.State;

        Assert.Equal(4, session.Advance(4.5 / 240, running: true));
        Assert.Equal(0.5, session.Alpha, 1e-9);
        Assert.NotEqual(before, sim.Aircraft.State);
        Assert.Equal(4 / 240.0, session.Clock.Time, 1e-12);
    }

    [Fact]
    public void PausedHeldOrCrashedSessionsDoNotStep()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        var session = new SimulationSession { Aircraft = sim.Aircraft };
        var state = sim.Aircraft.State;

        Assert.Equal(0, session.Advance(0.1, running: false));
        Assert.Equal(0, session.Advance(0.1, running: true, hold: true));
        sim["damage.crashed"] = 1;
        Assert.True(session.Crashed);
        Assert.Equal(0, session.Advance(0.1, running: true));
        Assert.Equal(state, sim.Aircraft.State);
    }

    [Fact]
    public void StepOnceMatchesTheEntityStep()
    {
        using var a = new SimHarness();
        using var b = new SimHarness();
        a.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        b.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        var session = new SimulationSession { Aircraft = a.Aircraft };
        a["controls.throttle.1"] = a["controls.throttle.2"] = b["controls.throttle.1"] = b["controls.throttle.2"] = 0.8;
        for (int i = 0; i < 240; i++)
        {
            session.StepOnce();
            b.Aircraft.Step(SimHarness.Dt);
        }
        Assert.Equal(b.Aircraft.State, a.Aircraft.State); // bit-identical
    }
}
