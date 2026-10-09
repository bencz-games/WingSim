using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>Measures handling qualities (diagnostic output, loose assertions).</summary>
public sealed class HandlingDiagnostics(ITestOutputHelper output) : IDisposable
{
    private readonly SimHarness _sim = new();
    public void Dispose() => _sim.Dispose();

    private void Trimmed(double altM, double kt, double tas)
    {
        _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = altM }, Math.PI / 2, tas, 3 * Math.PI / 180, 70);
        _sim["controls.stab_trim"] = 5;
        _sim.Run(90, () => _sim.HoldAltitudeAndSpeed(altM, kt));
    }

    [Fact]
    public void RollPitchYaw()
    {
        Trimmed(3000, 250, 140);
        double maxP = 0;
        _sim.Run(4, () => { _sim["controls.roll"] = 1; _sim["controls.pitch"] = 0; maxP = Math.Max(maxP, _sim["motion.p_dps"]); });
        double bank = _sim["attitude.roll_deg"];
        output.WriteLine($"full wheel 4 s @250kt: max roll rate {maxP:0.0}°/s, bank after 4 s {bank:0}°");

        Trimmed(3000, 250, 140);
        double maxQ = 0, maxNz = 0;
        _sim.Run(2, () => { _sim["controls.roll"] = 0; _sim["controls.pitch"] = 0.3; maxQ = Math.Max(maxQ, _sim["motion.q_dps"]); maxNz = Math.Max(maxNz, _sim["motion.load_factor"]); });
        output.WriteLine($"30% aft column 2 s @250kt: max pitch rate {maxQ:0.0}°/s, max nz {maxNz:0.00}");

        Trimmed(3000, 250, 140);
        var r = new List<double>();
        _sim.Run(1, () => { _sim["controls.yaw"] = 0.5; _sim["controls.roll"] = 0; _sim["controls.pitch"] = 0; });
        _sim.Run(20, () => { _sim["controls.yaw"] = 0; r.Add(_sim["motion.r_dps"]); });
        // Count zero crossings and peak decay.
        int crossings = 0; for (int i = 1; i < r.Count; i++) if (Math.Sign(r[i]) != Math.Sign(r[i - 1])) crossings++;
        double p1 = r.Take(r.Count / 2).Max(Math.Abs), p2 = r.Skip(r.Count / 2).Max(Math.Abs);
        output.WriteLine($"rudder doublet @250kt: yaw-rate zero crossings in 20 s {crossings}, peak first half {p1:0.00}°/s second half {p2:0.00}°/s");
    }
}
