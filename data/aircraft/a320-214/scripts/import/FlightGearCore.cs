using WingSim.Sdk.Scripting;

namespace A320;

/// <summary>
/// FlightGear core properties the imported systems graph reads that no WingSim physics variable maps to (research 14 A2:
/// <c>systems/IMPORT.md</c>, writer "fg-core" or set by <c>Nasal/property-tree-setup.nas</c>). It leaves the package with
/// the imported graph (research 14 P1 decision 1).
/// <para>
/// <c>sim.time.elapsed_sec</c> (FlightGear's <c>/sim/time/elapsed-sec</c>, seconds since the simulator started): the
/// FlightGear A320's logic uses it only as power-up inhibits of the moment FlightGear starts, never as a time of day:
/// the generator and APU line contactors and the GCU fault reset stay open below 10 s (<c>a320-electrical.xml</c>), the
/// pneumatic and air-conditioning logic waits 10 and 20 s, the FWC flight phases 10 s, and the RAT's automatic extension
/// is armed after 30 s. Nothing produced it, so it stayed at 0: the generators never came on line and AC BUS 1 and 2
/// were dead in every flight. WingSim places the aircraft already running (engines on, systems powered: every start
/// state of the package), the state FlightGear reaches only once its own start-up is over, so the clock starts at
/// <see cref="RunningStartSeconds"/>, beyond every inhibit, and counts simulated time from there. A cold-and-dark start
/// would start it at 0.
/// </para>
/// </summary>
public sealed class FlightGearCore : AircraftScript
{
    /// <summary>
    /// Clock of a placed, running aircraft, s: past the longest FlightGear power-up inhibit (30 s); a running airliner has
    /// been powered at least since its cockpit preparation (FCOM PRO-NOR-SOP), which this rounds to 10 min [est].
    /// </summary>
    public const double RunningStartSeconds = 600;

    private VarRef _elapsed;

    public override void OnLoad() =>
        _elapsed = Context.DefineVar("sim.time.elapsed_sec", "s", RunningStartSeconds,
            "FlightGear's simulator clock for the imported systems graph (its power-up inhibits), s");

    public override void OnReset() => _elapsed.Value = RunningStartSeconds;

    public override void OnSimulate(double dt) => _elapsed.Value += dt;
}
