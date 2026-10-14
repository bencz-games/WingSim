using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Weather;
using Xunit.Abstractions;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// A parked airliner with the wind from behind (owner's report 2026-10-14, A320 on SBGR 10L, 5 kt of tailwind): the true
/// angle of attack is ≈ 180°, every wing strip is "separated", yet nothing may buffet, warn or show an AoA. The buffet
/// is the separated flow's unsteady force, ∝ q·S/W (AeroSurfaceComponent.BuffetIntensity), so it vanishes at rest; the
/// AoA is invalid below 60 kt CAS (AirDataPublisher.AlphaValidMinimumCasKt) and the stall warnings need a valid AoA and
/// the aircraft in the air. The cockpit camera's shake is the wing and speedbrake buffet (WingSimGame.CockpitBuffet):
/// zero buffet, no camera motion.
/// </summary>
public sealed class ParkedInTailwindTests(ITestOutputHelper output)
{
    /// <summary>What the cockpit camera shakes with (WingSimGame.CockpitBuffet).</summary>
    private static readonly string[] BuffetVariables = ["aero.wing.buffet", "aero.speedbrake.buffet"];

    [Theory]
    [InlineData("b737-max8", 10)]
    [InlineData("a320-214", 10)]
    [InlineData("a320-214", 25)]
    public void NoBuffetNoStallWarningNoAoA(string packageId, double tailwindKt)
    {
        var wind = new WindModel { Surface = new SurfaceWind(270 * MathUtil.DegToRad, tailwindKt * Units.KnotsToMps) };
        using var sim = SimHarness.ForPackage(packageId, wind: wind);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2, settleSeconds: 3);
        sim["controls.parking_brake"] = 1;
        double maxBuffet = 0, maxStall = 0, maxValid = 0;
        sim.Run(20, () =>
        {
            foreach (string v in BuffetVariables)
            {
                if (sim.Aircraft.Instance.Variables.TryResolve(v, out var h))
                    maxBuffet = Math.Max(maxBuffet, sim.Aircraft.Instance.Variables[h]);
            }
            maxStall = Math.Max(maxStall, sim["warnings.stall"]);
            maxValid = Math.Max(maxValid, sim["airdata.alpha_valid"]);
        });
        output.WriteLine($"{packageId}, {tailwindKt} kt tailwind: true α {sim["airdata.alpha_deg"]:0.0}°, CAS {sim["airdata.ias_kt"]:0.0} kt, " +
                         $"wing separation {sim["aero.wing.separation"]:0.00}, q {sim["airdata.qbar_pa"]:0} Pa; max buffet {maxBuffet}, stall {maxStall}, AoA valid {maxValid}");
        Assert.True(Math.Abs(sim["airdata.alpha_deg"]) > 90, "tailwind");
        Assert.Equal(0, maxBuffet);
        Assert.Equal(0, maxStall);
        Assert.Equal(0, maxValid);
    }

    /// <summary>
    /// The buffet law: zero at rest whatever the separation; a 1 g stall at C_L 1.5 is heavy buffet; a flapped 1 g stall
    /// at C_L 2.8 lighter; a 2 g pull into the buffet at high speed heavy.
    /// </summary>
    [Fact]
    public void BuffetScalesWithDynamicPressure()
    {
        double Buffet(double sep, double loadRatio) => WingSim.FlightDynamics.Aerodynamics.AeroSurfaceComponent.BuffetIntensity(sep, loadRatio);
        double rest = Buffet(1, 10 * 122.6 / (69000 * 9.80665));
        double cleanStall = Buffet(0.3, 1 / 1.5), flappedStall = Buffet(0.3, 1 / 2.8), pull = Buffet(0.3, 2 / 1.1);
        output.WriteLine($"rest {rest}, 1 g clean stall {cleanStall:0.00}, 1 g flapped stall {flappedStall:0.00}, 2 g high-speed buffet {pull:0.00}");
        Assert.Equal(0, rest);
        Assert.Equal(1, cleanStall, 1e-9);
        Assert.InRange(flappedStall, 0.4, 0.6);
        Assert.Equal(1, pull, 1e-9);
    }
}
