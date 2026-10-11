using WingSim.Aircraft.Packages;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.Simulation;
using WingSim.World;

namespace WingSim.Tests;

/// <summary>
/// Placing an aircraft on the ground at its maximum take-off mass must not damage it: the settle used to
/// release the full weight onto fully extended struts at once, and the dynamic overshoot collapsed the main
/// gear above ~75 t (737) — every start at MTOW, and every heavy type, began wrecked.
/// </summary>
public class HeavyGroundPlacementTests
{
    [Theory]
    [InlineData("b737-max8", 82_600)]
    [InlineData("kc135r", 146_000)]
    public void PlacementAtMtowLeavesTheGearIntact(string aircraft, double mtow)
    {
        var world = new FlatAirportWorld(SimHarness.Airport, fieldElevation: 0);
        world.AddRunway(new Runway("09", SimHarness.Airport, Math.PI / 2, 3000, 45));
        var dir = Path.Combine(AppContext.BaseDirectory, "data", "aircraft", aircraft);
        using var entity = AircraftEntity.Create(AircraftPackage.Load(dir), world, new AtmosphereModel(), new WindModel());
        entity.FlightModel.Mass.SetGrossMass(mtow);
        entity.PlaceOnGround(SimHarness.Airport, Math.PI / 2);

        var v = entity.Instance.Variables;
        foreach (var variable in v.Variables)
        {
            if (variable.Name.StartsWith("damage.", StringComparison.Ordinal) && variable.Unit == "bool")
                Assert.True(v[variable.Name] == 0, $"{aircraft} at {mtow:0} kg: {variable.Name} set after placement");
        }
        Assert.True(entity.State.VelocityEcef.Length < 0.05, "settled at rest");
    }
}
