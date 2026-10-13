using WingSim.FlightDynamics.Propulsion;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Blade-element/momentum propeller maps against full-scale wind-tunnel data: NACA Report 640 (Hartman &amp;
/// Biermann, 1938), propeller 5868-9 (Navy drawing), Clark Y sections, 10 ft diameter. Geometry read from the
/// report's fig. 2 (blade form: chord b/D, thickness h/b, geometric pitch p/D for the 15° setting); results from
/// fig. 5 (efficiency) and fig. 6 (power coefficient), 2 blades, and the report's finding that 2- and 4-blade
/// versions of the same blade differ by only ~2 % in peak efficiency.
/// </summary>
public sealed class PropellerTests(ITestOutputHelper output)
{
    /// <summary>NACA TR-640 propeller 5868-9 (Clark Y), as a package would describe it.</summary>
    public static PropellerDefinition Naca5868(int blades) => new()
    {
        Name = $"naca5868-9-{blades}",
        Diameter = 3.048,
        Blades = blades,
        HubRatio = 0.2,
        RatedRpm = 1000,
        Inertia = 10,
        Pitch = new PropellerPitchDefinition { Control = "constantSpeed", Reverse = 0, Feather = 50, LowPitchStop = 5 },
        Blade = new PropellerBladeDefinition
        {
            ReferenceStation = 0.75,
            // Fig. 2: b/D of propellers 5868-9 and 5868-R6.
            Chord = [[0.2, 0.038], [0.3, 0.056], [0.4, 0.070], [0.5, 0.076], [0.6, 0.074], [0.7, 0.067], [0.8, 0.059], [0.9, 0.050], [0.95, 0.0445], [1.0, 0.038]],
            // Fig. 2: geometric pitch of the 15° setting → section angle relative to 0.75 R.
            Twist = [[0.2, 20.6], [0.3, 16.2], [0.4, 11.8], [0.5, 7.2], [0.6, 3.6], [0.7, 1.1], [0.75, 0], [0.8, -0.8], [0.9, -2.25], [1.0, -3.4]],
            // Fig. 2: h/b.
            Thickness = [[0.2, 0.45], [0.3, 0.36], [0.35, 0.27], [0.4, 0.19], [0.5, 0.152], [0.6, 0.124], [0.7, 0.105], [0.8, 0.094], [0.9, 0.086], [1.0, 0.081]],
            // Clark Y: zero-lift angle ≈ −3.6° (c_li ≈ 0.40), CLmax ≈ 1.5, Cd0 ≈ 0.010 at the test Reynolds numbers (~2·10⁶) (Abbott & von Doenhoff).
            Section = new PropellerSectionDefinition { LiftSlope = 5.9, DesignLift = 0.40, ClMax = 1.5, Cd0 = 0.010, CdLift = 0.01, Cd90 = 1.25 },
        },
    };

    // Fig. 5 / fig. 6, 2 blades: (blade angle, peak η, J at peak, J at zero thrust (η = 0), static Cp).
    private static readonly (double Beta, double PeakEta, double JPeak, double JZero, double Cp0)[] Tr640 =
    [
        (15, 0.81, 0.67, 0.81, 0.040),
        (20, 0.84, 0.85, 1.04, 0.067),
        (25, 0.862, 1.03, 1.30, 0.110),
        (30, 0.86, 1.23, 1.55, 0.142),
        (35, 0.852, 1.47, 1.82, 0.189),
        (40, 0.846, 1.72, 2.20, 0.237),
    ];

    // Tunnel tip Mach: ~1 000 rpm on a 10 ft propeller.
    private const double TestTipMach = 0.48;

    /// <summary>
    /// The report's efficiency is that of the propeller-engine unit: its thrust is T − ΔD, ΔD being the drag
    /// increase of the nacelle in the slipstream. With the report's nacelle (59 lb at 100 mph: D/q = 2.3 ft²) and
    /// its slipstream relation (V_s/V)² = 1 + 2.545·C_T/J², ΔC_T = 2.3 ft² · ½ · 2.545 · C_T / D² ≈ 0.029·C_T.
    /// </summary>
    private const double NacelleScrubbing = 0.029;

    private static (double PeakEta, double JPeak, double JZero) Scan(PropellerPerformance map, double beta)
    {
        double peak = 0, jPeak = 0, jZero = double.NaN;
        for (double j = 0.05; j < 3.2; j += 0.005)
        {
            var (ct, _, isolated) = map.Classical(j, beta, TestTipMach);
            double eta = isolated * (1 - NacelleScrubbing);
            if (ct > 0 && eta > peak)
            {
                peak = eta;
                jPeak = j;
            }
            if (ct <= 0 && double.IsNaN(jZero))
                jZero = j;
        }
        return (peak, jPeak, jZero);
    }

    [Fact]
    public void Naca640Propeller5868MatchesTheWindTunnelCharts()
    {
        var map = PropellerPerformance.For(Naca5868(2));
        foreach (var (beta, peakEta, jPeak, jZero, cp0) in Tr640)
        {
            var (eta, jp, jz) = Scan(map, beta);
            var (ct0, cp, _) = map.Classical(0, beta, TestTipMach);
            output.WriteLine($"β {beta}°: peak η {eta:0.000} (NACA {peakEta:0.000}) at J {jp:0.00} ({jPeak:0.00}); zero thrust J {jz:0.00} ({jZero:0.00}); static Cp {cp:0.000} ({cp0:0.000}) Ct {ct0:0.000}");
            Assert.InRange(eta, peakEta - 0.04, peakEta + 0.03);
            Assert.InRange(jz, jZero * 0.93, jZero * 1.07);
            Assert.InRange(jp, jPeak * 0.88, jPeak * 1.12);
            // Static power is only checked at the low angles, where the report's curves are measured down to J ≈ 0
            // (they are dashed extrapolations into the stalled range at the higher angles).
            if (beta <= 20)
                Assert.InRange(cp, cp0 * 0.75, cp0 * 1.25);
        }
    }

    [Fact]
    public void AddingBladesCostsOnlyAboutTwoPercentOfPeakEfficiency()
    {
        // NACA TR-640 summary: "only about 2 percent difference in peak efficiency between a 2-blade and a 4-blade
        // propeller"; momentum theory would predict much more (the 4-blade propeller has twice the loading).
        var two = PropellerPerformance.For(Naca5868(2));
        var four = PropellerPerformance.For(Naca5868(4));
        foreach (double beta in new[] { 20.0, 25, 30, 35 })
        {
            double e2 = Scan(two, beta).PeakEta, e4 = Scan(four, beta).PeakEta;
            output.WriteLine($"β {beta}°: peak η 2 blades {e2:0.000}, 4 blades {e4:0.000}, Δ {(e2 - e4) * 100:0.0} %");
            Assert.InRange(e2 - e4, -0.005, 0.04);
        }
    }

    [Fact]
    public void EfficiencyStaysBelowTheFroudeLimit()
    {
        // Actuator-disc (Froude) ideal efficiency for the thrust loading: η_i = 2/(1 + √(1 + 8C_T/(πJ²))).
        var map = PropellerPerformance.For(Naca5868(4));
        for (double beta = 15; beta <= 45; beta += 5)
        {
            for (double j = 0.2; j < 2.5; j += 0.1)
            {
                var (ct, _, eta) = map.Classical(j, beta, TestTipMach);
                if (ct <= 0.001)
                    continue;
                double ideal = 2 / (1 + Math.Sqrt(1 + 8 * ct / (Math.PI * j * j)));
                Assert.True(eta < ideal, $"β {beta}° J {j:0.0}: η {eta:0.000} above the ideal {ideal:0.000}");
            }
        }
    }
}
