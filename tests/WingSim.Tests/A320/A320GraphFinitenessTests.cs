using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// FECHA 2.3: the imported systems graph of the A320 never holds a non-finite value. JSBSim's quotient gives +∞ (its
/// HUGE_VAL) on a zero divisor, and the FlightGear graph divided by quantities WingSim did not feed: the zero-fuel CG
/// (Σm·x / Σm over FlightGear's empty weight and point masses) and the FMGC's knots-to-Mach factor (indicated Mach over
/// indicated airspeed). Every variable the graph owns is swept parked with the engines running, parked cold and dark, and
/// in cruise.
/// </summary>
public sealed class A320GraphFinitenessTests(ITestOutputHelper output)
{
    private static List<string> NonFinite(SimHarness sim)
    {
        var bus = sim.Aircraft.Instance.Variables;
        var bad = new List<string>();
        foreach (var v in bus.Variables)
        {
            if (v.Owner.StartsWith("systems:", StringComparison.Ordinal) && !double.IsFinite(bus[bus.Resolve(v.Name)]))
                bad.Add($"{v.Name} = {bus[bus.Resolve(v.Name)]}");
        }
        return bad;
    }

    [Fact]
    public void EveryGraphVariableIsFiniteParkedAndInFlight()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 64000, 28);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim.Run(10);
        var parked = NonFinite(sim);
        output.WriteLine($"parked, engines running: zero-fuel CG {sim["fdm.inertia.zfwcg_percent_mac"]:0.00} % MAC (WingSim CG {sim["mass.cg_pct_mac"]:0.00} %), " +
                         $"FlightGear CG {sim["fdm.inertia.cg_percent_mac"]:0.00} %; {parked.Count} non-finite: {string.Join(", ", parked)}");

        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2, coldAndDark: true);
        sim.Aircraft.SetColdAndDark();
        sim.Run(10);
        var dark = NonFinite(sim);
        output.WriteLine($"parked, cold and dark: {dark.Count} non-finite: {string.Join(", ", dark)}");

        foreach (var (name, value) in sim.Aircraft.Package.Manifest.StartStates["cruise"])
            sim[name] = value;
        var trim = A320Harness.Trim(sim, 10000, TrimSpeed.FromMach(0.78), alphaGuessRad: 0.03, throttleGuess: 0.45);
        Assert.True(trim.Converged, trim.ToString());
        sim.Run(10);
        var cruise = NonFinite(sim);
        output.WriteLine($"cruise: kts→Mach {sim["fmgc.internal.kts_to_mach_factor"]:0.000000}, {cruise.Count} non-finite: {string.Join(", ", cruise)}");

        Assert.Empty(parked);
        Assert.Empty(dark);
        Assert.Empty(cruise);
        // The FlightGear CG figures are WingSim's: the graph's CG is the mass model's, its zero-fuel CG the empty mass and the
        // payload stations alone.
        double m = sim["mass.empty_kg"], mx = m * sim["mass.empty_cg_x_m"];
        foreach (string s in new[] { "cabin_fwd", "cabin_mid", "cabin_aft", "cargo_fwd", "cargo_aft", "cargo_bulk" })
        {
            m += sim[$"payload.{s}.kg"];
            mx += sim[$"payload.{s}.kg"] * sim[$"payload.{s}.x_m"];
        }
        double zfwPercent = 100 * (A320Harness.Lemac - mx / m) / A320Harness.Mac;
        output.WriteLine($"zero-fuel CG: graph {sim["fdm.inertia.zfwcg_percent_mac"]:0.000} %, mass model {zfwPercent:0.000} %; CG graph {sim["fdm.inertia.cg_percent_mac"]:0.000} %, mass model {sim["mass.cg_pct_mac"]:0.000} %");
        Assert.Equal(zfwPercent, sim["fdm.inertia.zfwcg_percent_mac"], 1e-3);
        Assert.Equal(sim["mass.cg_pct_mac"], sim["fdm.inertia.cg_percent_mac"], 1e-3);
    }
}
