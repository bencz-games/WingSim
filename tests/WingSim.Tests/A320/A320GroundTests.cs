using System.Text.Json;
using WingSim.Core.Mathematics;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// The A320 standing on its gear against the Airbus AC (Rev. 44): the ground clearances of §2-3-0 (door sills, fin top,
/// CFM56-5B nacelle low point) at the AC's light weight and at the maximum ramp weight with forward and aft CGs, the
/// static gear loads of §7-3-0, and the tail strike attitudes of the gear geometry (FCOM/FCTM: 13.5° with the main
/// struts extended, 11.7° compressed).
/// </summary>
public sealed class A320GroundTests(ITestOutputHelper output)
{
    // Model points (body axes, m): door 1 and door 2 sills (left), fin top, CFM56-5B nacelle low point.
    private static readonly Vec3d Door1Sill = new(-5.03, -1.9, 0.40);
    private static readonly Vec3d Door2Sill = new(-29.66, -1.75, 0.40);
    private static readonly Vec3d FinTop = new(-36.54, 0, -8.036);
    private static readonly Vec3d NacelleLow = new(-13.0, -5.62, 3.26);

    /// <summary>
    /// AC §2-3-0 (wing-tip fences): mass (kg), CG (% MAC) and the heights of door 1 (D1), door 2 (D4), the fin top (VT)
    /// and the CFM 5B nacelle low point (N1), m.
    /// </summary>
    public static TheoryData<double, double, double, double, double, double> Clearances => new()
    {
        { 41244, 26.5, 3.482, 3.701, 12.078, 0.672 },
        { 73900, 17.0, 3.381, 3.615, 11.996, 0.577 },
        { 73900, 40.0, 3.482, 3.490, 11.805, 0.592 },
        { 78400, 36.8, 3.450, 3.503, 11.832, 0.577 },
    };

    /// <summary>
    /// Criteria: door sills and nacelle within ±5 cm, the attitude (from the sills) within ±0.2°; the fin within ±20 cm
    /// (the converted model's fin is drawn ≈ 0.13 m taller than the AC relative to the door sills, measured at the light
    /// weight where the attitude agrees: an E1 model gap, backlog 08 §11).
    /// </summary>
    [Theory]
    [MemberData(nameof(Clearances))]
    public void GroundClearancesMatchTheAircraftCharacteristics(double massKg, double cgPercentMac, double d1, double d4, double vt, double nacelle)
    {
        using var sim = A320Harness.Create();
        if (massKg < A320Harness.Oew)
        {
            // The AC's light weight (41 244 kg, 26.5 %): the package's empty aircraft (42 400 kg, CG 26.5 %), no payload
            // or usable fuel; 1.2 t heavier, ≈ 1 cm lower on its struts.
            foreach (string s in new[] { "cabin_fwd", "cabin_mid", "cabin_aft", "cargo_fwd", "cargo_aft", "cargo_bulk" })
                sim[$"payload.{s}.kg"] = 0;
            sim.Aircraft.FlightModel.Mass.SyncFromBus();
            sim.Aircraft.FlightModel.Mass.SetGrossMass(A320Harness.Oew);
        }
        else
        {
            A320Harness.Load(sim, massKg, cgPercentMac);
        }
        double cg = sim.Aircraft.FlightModel.Mass.CgPercentMac;
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2, settleSeconds: 8);
        double h1 = Height(sim, Door1Sill), h4 = Height(sim, Door2Sill), hv = Height(sim, FinTop), hn = Height(sim, NacelleLow);
        double pitch = Math.Atan2(h1 - h4, Door1Sill.X - Door2Sill.X) * 180 / Math.PI;
        double acPitch = Math.Atan2(d1 - d4, Door1Sill.X - Door2Sill.X) * 180 / Math.PI;
        output.WriteLine($"{sim["mass.total_kg"]:0} kg, CG {cg:0.0} % (AC {massKg:0} kg, {cgPercentMac:0.0} %): D1 {h1:0.000} (AC {d1:0.000}), D4 {h4:0.000} ({d4:0.000}), " +
                         $"VT {hv:0.000} ({vt:0.000}), N1 {hn:0.000} ({nacelle:0.000}); pitch {pitch:+0.00;-0.00}° (AC {acPitch:+0.00;-0.00}°); " +
                         $"struts nose {sim["gear.nose.load_n"] / 1000:0} kN, mains {sim["gear.main.L.load_n"] / 1000:0}/{sim["gear.main.R.load_n"] / 1000:0} kN");
        Assert.InRange(h1 - d1, -0.05, 0.05);
        Assert.InRange(h4 - d4, -0.05, 0.05);
        Assert.InRange(hn - nacelle, -0.05, 0.05);
        Assert.InRange(pitch - acPitch, -0.2, 0.2);
        Assert.InRange(hv - vt, -0.20, 0.20);
    }

    /// <summary>
    /// AC §7-3-0 maximum pavement loads (A320-200, WV000): static nose gear load 10 000 kg at 72 t with the CG at 17 % MAC;
    /// static main gear load per strut 34 720 kg at 73.9 t with the CG at 40 % MAC. Criterion ±4 % (the AC's loads are
    /// computed for the level aircraft; ours stands at its own −0.7° nose-down attitude with a forward CG, whose weight
    /// component along the fuselage moves ≈ 0.3 t onto the nose gear).
    /// </summary>
    [Theory]
    [InlineData(72000, 17, "gear.nose.load_n", 10000)]
    [InlineData(73900, 40, "gear.main.L.load_n", 34720)]
    public void StaticGearLoadsMatchThePavementLoadTable(double massKg, double cgPercentMac, string load, double acKg)
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, massKg, cgPercentMac);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2, settleSeconds: 8);
        double kg = sim[load] / 9.80665;
        output.WriteLine($"{massKg:0} kg, CG {sim["mass.cg_pct_mac"]:0.0} %: {load} {kg:0} kg (AC {acKg:0} kg, {100 * (kg / acKg - 1):+0.0;-0.0} %)");
        Assert.InRange(kg / acKg, 0.96, 1.04);
    }

    /// <summary>
    /// Tail strike attitudes from the flight model's own geometry (the main-gear contact and the aft-fuselage contact
    /// point): pitch about the main wheels until the tail touches, with the struts extended (FCOM: 13.5°) and fully
    /// compressed with the static tyre deflection (FCOM: 11.7°). Criterion ±0.3° extended, ±0.4° compressed (the tyre
    /// deflection taken at the MLW static load).
    /// </summary>
    [Fact]
    public void TailStrikeAttitudes()
    {
        using var sim = A320Harness.Create();
        var doc = sim.Aircraft.FlightModel.Document;
        Vec3d main = default, tail = default;
        double stroke = 0;
        foreach (var e in doc.Components)
        {
            string type = e.GetProperty("type").GetString()!;
            if (type == "gear.strut" && e.GetProperty("name").GetString() == "main_L")
            {
                main = Read(e.GetProperty("contact"));
                stroke = e.GetProperty("stroke").GetDouble();
            }
            if (type == "contact.points")
            {
                foreach (var p in e.GetProperty("points").EnumerateArray())
                {
                    if (p.GetProperty("name").GetString() == "tail")
                        tail = Read(p.GetProperty("position"));
                }
            }
        }
        double Angle(double wheelZ) => Math.Atan2(wheelZ - tail.Z, main.X - tail.X) * 180 / Math.PI;
        double extended = Angle(main.Z), compressed = Angle(main.Z - stroke - 0.08);
        output.WriteLine($"tail strike: {extended:0.00}° struts extended (FCOM 13.5°), {compressed:0.00}° compressed (FCOM 11.7°)");
        Assert.InRange(extended, 13.2, 13.8);
        Assert.InRange(compressed, 11.3, 12.1);
    }

    private static Vec3d Read(JsonElement a) => new(a[0].GetDouble(), a[1].GetDouble(), a[2].GetDouble());

    private static double Height(SimHarness sim, Vec3d body)
    {
        var s = sim.Aircraft.State;
        var point = s.PositionEcef + s.BodyToEcef.Rotate(body - sim.Aircraft.FlightModel.Mass.Cg);
        return sim.World.Frame.EcefToLocal(point).Z;
    }
}
