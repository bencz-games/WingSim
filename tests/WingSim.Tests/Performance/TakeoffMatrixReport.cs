using System.Globalization;
using System.Text;
using Xunit.Abstractions;

namespace WingSim.Tests.Performance;

/// <summary>
/// The full comparison against the airport-planning charts (≈ 30 conditions × 4 flap settings, ≈ 10 CPU-minutes):
/// opt-in with <c>WINGSIM_PERFORMANCE_MATRIX=1</c>. Writes the markdown table used in docs/research/07 to the test
/// output and to <c>takeoff-matrix.md</c> next to the test assembly. The default suite asserts a representative
/// subset (TakeoffFieldLengthTests).
/// </summary>
public sealed class TakeoffMatrixReport(ITestOutputHelper output)
{
    public static readonly int[] Flaps = [1, 5, 15, 25];

    [Fact]
    public void AirportPlanningMatrix()
    {
        if (System.Environment.GetEnvironmentVariable("WINGSIM_PERFORMANCE_MATRIX") != "1")
        {
            output.WriteLine("set WINGSIM_PERFORMANCE_MATRIX=1 to run the full take-off matrix");
            return;
        }
        var points = AirportPlanningCharts.Points;
        var results = new FieldLength[points.Length];
        Parallel.For(0, points.Length, new ParallelOptions { MaxDegreeOfParallelism = 3 }, i =>
        {
            var p = points[i];
            results[i] = TakeoffHarness.OptimumFieldLength(TakeoffConditions.Isa(p.PressureAltitudeFt, p.IsaDeviation, p.MassKg), Flaps);
        });

        var md = new StringBuilder();
        md.AppendLine("| Alt (ft) | ISA | Peso (t) | Boeing (m) | WingSim (m) | Erro | Flap | V1/VR/V2 (KCAS) | VLOF (KTAS) | Limite | 2º seg. |");
        md.AppendLine("|---:|---:|---:|---:|---:|---:|---:|---|---:|---|---:|");
        double sumAbs = 0, sum = 0;
        for (int i = 0; i < points.Length; i++)
        {
            var p = points[i];
            var r = results[i];
            double err = r.Required / p.FieldLengthM - 1;
            sumAbs += Math.Abs(err);
            sum += err;
            string limit = r.AllEngineDistance * 1.15 >= Math.Max(r.OneEngineDistance, r.AccelerateStopDistance) ? "AEO×1,15" : "BFL";
            md.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {p.PressureAltitudeFt:0} | +{p.IsaDeviation:0} | {p.MassKg / 1000:0.0} | {p.FieldLengthM:0} | {r.Required:0} | {err:+0.0%;-0.0%} | {r.Conditions.FlapsDeg} | {r.V1:0}/{r.Speeds.Vr:0}/{r.Speeds.V2:0} | {r.AllEngines.LiftoffKtas:0} | {limit} | {r.SecondSegmentGradient:0.0%}{(r.ClimbLimited ? " ⚠" : "")} |"));
        }
        md.AppendLine(string.Create(CultureInfo.InvariantCulture, $"\nMean error {sum / points.Length:+0.0%;-0.0%}, mean |error| {sumAbs / points.Length:0.0%}."));
        string text = md.ToString();
        output.WriteLine(text);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "takeoff-matrix.md"), text);

        // Acceptance (docs/research/07 §3.2): median error within 5 %, three quarters of the points within 8 %.
        var errors = new double[points.Length];
        int within = 0;
        for (int i = 0; i < points.Length; i++)
        {
            errors[i] = results[i].Required / points[i].FieldLengthM - 1;
            within += Math.Abs(errors[i]) <= 0.08 ? 1 : 0;
        }
        Array.Sort(errors);
        Assert.InRange(errors[errors.Length / 2], -0.05, 0.05);
        Assert.True(within >= 0.75 * points.Length, $"{within} of {points.Length} points within 8 %");
    }
}
