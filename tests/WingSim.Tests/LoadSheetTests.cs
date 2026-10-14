using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.MassBalance;
using WingSim.Packages;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// The load sheet (<see cref="LoadSheet"/>) on the 737 MAX 8 and A320 packages: the manufacturers' fill orders, balancing,
/// the burn order for the landing mass, the CG in % MAC against the approved envelope, the weight limits and the
/// published imbalance limits.
/// </summary>
public sealed class LoadSheetTests(ITestOutputHelper output)
{
    private static FlightModelDocument Document(string id) =>
        FlightDynamicsModel.Load(Path.Combine(AppContext.BaseDirectory, "data", "aircraft", id, "flight_model.json")).Document;

    private static LoadSheet Sheet(string id) => new(Document(id).Mass);

    private static double[] Fill(LoadSheet sheet, double kg)
    {
        var fill = new double[sheet.TankCount];
        sheet.StandardFill(kg, fill);
        return fill;
    }

    private static double Tank(LoadSheet sheet, double[] fill, string name) => fill[sheet.TankIndex(name)];

    /// <summary>737 FCOM: the main tanks are full before the centre tank takes fuel.</summary>
    [Fact]
    public void B737StandardFillPutsBothMainsFirst()
    {
        var sheet = Sheet("b737-max8");
        var fill = Fill(sheet, 10_000);
        Assert.Equal(3890, Tank(sheet, fill, "left"), 9);
        Assert.Equal(3890, Tank(sheet, fill, "right"), 9);
        Assert.Equal(10_000 - 2 * 3890, Tank(sheet, fill, "center"), 9);
        fill = Fill(sheet, 5_000);
        Assert.Equal(Tank(sheet, fill, "left"), Tank(sheet, fill, "right"), 9);
        Assert.Equal(30, Tank(sheet, fill, "center"), 9);      // only its unusable fuel
    }

    /// <summary>A320 FCOM refuelling: outer cells, then the inner tanks, then the centre tank.</summary>
    [Fact]
    public void A320StandardFillGoesOuterInnerCentre()
    {
        var sheet = Sheet("a320-214");
        var fill = Fill(sheet, 5_000);
        Assert.Equal(696, Tank(sheet, fill, "left_outer"), 9);
        Assert.Equal(696, Tank(sheet, fill, "right_outer"), 9);
        Assert.Equal(Tank(sheet, fill, "left_inner"), Tank(sheet, fill, "right_inner"), 9);
        Assert.Equal(20, Tank(sheet, fill, "center"), 9);
        Assert.Equal(5_000, fill.Sum(), 9);
        fill = Fill(sheet, 15_000);
        Assert.Equal(5588, Tank(sheet, fill, "left_inner"), 9);
        Assert.Equal(15_000 - 2 * (696 + 5588), Tank(sheet, fill, "center"), 9);
        Assert.Equal(sheet.FuelCapacity, Fill(sheet, 1e6).Sum(), 9);   // capped at the capacity
    }

    [Fact]
    public void BalanceEqualisesEachPairAndKeepsTheTotal()
    {
        var sheet = Sheet("a320-214");
        var fill = new double[sheet.TankCount];
        fill[sheet.TankIndex("left_inner")] = 5000;
        fill[sheet.TankIndex("right_inner")] = 3000;
        fill[sheet.TankIndex("left_outer")] = 696;
        fill[sheet.TankIndex("center")] = 1234;
        double total = fill.Sum();
        sheet.Balance(fill);
        Assert.Equal(4000, Tank(sheet, fill, "left_inner"), 9);
        Assert.Equal(4000, Tank(sheet, fill, "right_inner"), 9);
        Assert.Equal(348, Tank(sheet, fill, "right_outer"), 9);
        Assert.Equal(1234, Tank(sheet, fill, "center"), 9);
        Assert.Equal(total, fill.Sum(), 9);
        for (int k = 0; k < sheet.PairCount; k++)
            Assert.Equal(0, sheet.Imbalance(k, fill).Imbalance, 9);
    }

    [Fact]
    public void TripFuelBurnsInBurnOrder()
    {
        var sheet = Sheet("a320-214");
        var fill = Fill(sheet, 15_000);
        double centre = Tank(sheet, fill, "center");
        Assert.Equal(1000, sheet.Burn(fill, 1000), 9);
        Assert.Equal(centre - 1000, Tank(sheet, fill, "center"), 9);      // the centre tank first
        sheet.Burn(fill, 1e6);
        for (int i = 0; i < sheet.TankCount; i++)
            Assert.Equal(sheet.Definition.Tanks[i].Unusable, fill[i], 9);   // never below the unusable fuel
    }

    /// <summary>A320 FCOM LIM-28 imbalance limits as declared (heavier inner tank quantity → limit).</summary>
    [Theory]
    [InlineData(5588, 1500, 500)]
    [InlineData(4300, 1600, 773.73)]
    [InlineData(3000, 2012.20, 1050)]
    [InlineData(2250, 2250, 1243.55)]
    [InlineData(1000, 2250, 1450)]
    public void A320InnerImbalanceLimitFollowsTheHeavierTank(double heavier, double flight, double takeoff)
    {
        var sheet = Sheet("a320-214");
        int inner = Enumerable.Range(0, sheet.PairCount).Single(k => sheet.PairName(k) == "inner");
        var fill = new double[sheet.TankCount];
        fill[sheet.TankIndex("left_inner")] = heavier;
        fill[sheet.TankIndex("right_inner")] = heavier - 100;
        var s = sheet.Imbalance(inner, fill);
        Assert.Equal(-100, s.Imbalance, 9);
        Assert.Equal(flight, s.Limit, 0.01);
        Assert.Equal(takeoff, s.TakeoffLimit, 0.01);
    }

    [Fact]
    public void B737ImbalanceLimitIs453Kg()
    {
        var sheet = Sheet("b737-max8");
        var fill = Fill(sheet, 7000);
        fill[sheet.TankIndex("right")] += 454;
        var s = sheet.Imbalance(0, fill);
        Assert.Equal("main", sheet.PairName(0));
        Assert.Equal(453, s.Limit, 9);
        Assert.True(s.Exceeded && s.ExceedsTakeoff);
    }

    [Fact]
    public void CgEnvelopeLimitsInterpolateAndEndAtTheMassRange()
    {
        var sheet = Sheet("b737-max8");
        Assert.Equal((7.0, 33.0), sheet.CgLimits(50_000));
        var (fwd, aft) = sheet.CgLimits(82_644);
        Assert.Equal(13, fwd, 9);
        Assert.Equal(29, aft, 9);
        Assert.True(double.IsNaN(sheet.CgLimits(90_000).Forward));
        Assert.False(sheet.WithinEnvelope(new LoadCondition(90_000, -18.5, 0, 20)));
        Assert.True(sheet.WithinEnvelope(new LoadCondition(60_000, -18.5, 0, 20)));
        Assert.False(sheet.WithinEnvelope(new LoadCondition(60_000, -18.5, 0, 35)));
    }

    /// <summary>
    /// Each package's default load is a legal one: ZFW, take-off and landing (default load less a trip burning all the
    /// fuel but 2.5 t) within the certified limits and the CG envelope; the % MAC the sheet computes is the mass model's
    /// <c>mass.cg_pct_mac</c> and the take-off page's (performance.json uses the same MAC).
    /// </summary>
    [Theory]
    [InlineData("b737-max8")]
    [InlineData("a320-214")]
    public void DefaultLoadIsLegalAndConsistent(string id)
    {
        var package = AircraftPackage.Load(Path.Combine(AppContext.BaseDirectory, "data", "aircraft", id));
        var def = Document(id).Mass;
        var sheet = new LoadSheet(def);
        var payload = def.Payload.Select(p => p.Mass).ToArray();
        var fuel = def.Tanks.Select(t => t.Initial).ToArray();
        var zfw = sheet.Condition(payload, new double[fuel.Length]);
        var tow = sheet.Condition(payload, fuel);
        sheet.Burn(fuel, fuel.Sum() - 2500);   // a trip that lands with 2.5 t
        var lw = sheet.Condition(payload, fuel);
        var limits = def.Limits!;
        output.WriteLine($"{id}: ZFW {zfw.Mass:0} kg {zfw.CgPercentMac:0.0} %, TOW {tow.Mass:0} kg {tow.CgPercentMac:0.0} %, LW {lw.Mass:0} kg {lw.CgPercentMac:0.0} % MAC");
        Assert.True(zfw.Mass <= limits.MaxZeroFuel && tow.Mass <= limits.MaxTakeoff && lw.Mass <= limits.MaxLanding);
        Assert.True(sheet.WithinEnvelope(zfw) && sheet.WithinEnvelope(tow) && sheet.WithinEnvelope(lw));

        using var sim = SimHarness.ForPackage(id);
        Assert.Equal(sim.Aircraft.FlightModel.Mass.CgPercentMac, sim["mass.cg_pct_mac"], 9);
        Assert.Equal(tow.CgPercentMac, sim["mass.cg_pct_mac"], 1e-6);
        Assert.Equal(zfw.Mass, sim["mass.zero_fuel_kg"], 1e-6);
        var takeoff = package.Performance?.Takeoff;
        Assert.NotNull(takeoff);
        Assert.Equal(def.Mac!.Lemac, takeoff.Lemac, 9);
        Assert.Equal(def.Mac.Length, takeoff.Mac, 9);
    }

    [Fact]
    public void SetGrossMassFillsInTheStandardOrder()
    {
        using var sim = SimHarness.ForPackage("a320-214");
        double zfw = sim["mass.total_kg"] - sim["fuel.total_kg"];
        sim.Aircraft.FlightModel.Mass.SetGrossMass(zfw + 3000);
        Assert.Equal(696, sim["fuel.left_outer.kg"], 9);
        Assert.Equal(20, sim["fuel.center.kg"], 9);
        Assert.Equal(sim["fuel.left_inner.kg"], sim["fuel.right_inner.kg"], 9);
    }
}
