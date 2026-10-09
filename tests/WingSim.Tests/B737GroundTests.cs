using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>Ground handling validation of the 737 MAX 8 flight model.</summary>
public sealed class B737GroundTests(ITestOutputHelper output) : IDisposable
{
    private readonly SimHarness _sim = new();

    public void Dispose() => _sim.Dispose();

    [Fact]
    public void ParksInStaticEquilibrium()
    {
        _sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        _sim["controls.parking_brake"] = 1;
        _sim.Run(5);
        double nose = _sim["gear.nose.load_n"], left = _sim["gear.main.L.load_n"], right = _sim["gear.main.R.load_n"];
        double total = nose + left + right;
        double weight = _sim["mass.total_kg"] * 9.80665;
        output.WriteLine($"mass {_sim["mass.total_kg"]:0} kg  cg {_sim["mass.cg_x_m"]:0.00}  loads N/L/R {nose:0}/{left:0}/{right:0}  " +
                         $"compression N/L/R {_sim["gear.nose.compression_m"]:0.000}/{_sim["gear.main.L.compression_m"]:0.000}  pitch {_sim["attitude.pitch_deg"]:0.00}°");
        Assert.InRange(total / weight, 0.99, 1.01);
        Assert.InRange(nose / total, 0.05, 0.12);                  // 737: ~6–10 % on the nose gear
        Assert.InRange(_sim["attitude.pitch_deg"], -1.0, 1.0);
        Assert.InRange(_sim.Aircraft.State.VelocityEcef.Length, 0, 0.02);
        Assert.InRange(Math.Abs(_sim["gear.main.L.compression_m"]), 0, 0.08); // close to the modelled static pose
    }
}
