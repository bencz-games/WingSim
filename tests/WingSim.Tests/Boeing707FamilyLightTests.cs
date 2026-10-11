using WingSim.Aircraft.Lighting;
using WingSim.Aircraft.Packages;
using WingSim.Core.Mathematics;

namespace WingSim.Tests;

/// <summary>
/// Position and anti-collision lights of the KC-135R and E-3A packages against FAR 25.1389–25.1401 (the same
/// minimums, vertical fractions and overlap limits <see cref="ExteriorLightTests"/> checks for the 737). Both
/// packages carry one rear white light on the tail cone instead of the 737's pair of wing-tip lamps.
/// </summary>
public class Boeing707FamilyLightTests
{
    private static ExteriorLightSet Load(string id) =>
        AircraftPackage.Load(Path.Combine(AppContext.BaseDirectory, "data", "aircraft", id)).Lights;

    private static Vec3d Direction(double azimuthDeg, double elevationDeg)
    {
        double a = azimuthDeg * Math.PI / 180, e = elevationDeg * Math.PI / 180;
        return new Vec3d(Math.Cos(e) * Math.Cos(a), Math.Cos(e) * Math.Sin(a), -Math.Sin(e));
    }

    private static double PositionVerticalFactor(double elevationDeg)
    {
        double e = Math.Abs(elevationDeg);
        return e == 0 ? 1.0 : e <= 5 ? 0.90 : e <= 10 ? 0.80 : e <= 15 ? 0.70 : e <= 20 ? 0.50 : e <= 30 ? 0.30 : e <= 40 ? 0.10 : 0.05;
    }

    private static double AntiCollisionVerticalFactor(double elevationDeg)
    {
        double e = Math.Abs(elevationDeg);
        return e <= 5 ? 1.0 : e <= 10 ? 0.6 : e <= 20 ? 0.25 : e <= 30 ? 0.15 : 0.10;
    }

    private static readonly double[] Elevations = [-87.5, -60.5, -40.5, -30.5, -20.5, -15.5, -10.5, -5.5, -2.5, 0,
        2.5, 5.5, 10.5, 15.5, 20.5, 30.5, 40.5, 60.5, 87.5];

    [Theory]
    [InlineData("kc135r")]
    [InlineData("e3a")]
    public void PositionLightsMeetFar251391To251393(string id)
    {
        var lights = Load(id);
        var red = lights.Lights.Single(l => l.Name == "nav.red");
        var green = lights.Lights.Single(l => l.Name == "nav.green");
        var white = lights.Lights.Single(l => l.Name == "nav.white");
        foreach (double el in Elevations)
        {
            for (double angle = 0.5; angle < 110; angle += 1)
            {
                double required = (angle <= 10 ? 40 : angle <= 20 ? 30 : 5) * PositionVerticalFactor(el);
                Assert.True(red.IntensityToward(Direction(-angle, el)) >= required, $"{id} red at {angle}° {el}°");
                Assert.True(green.IntensityToward(Direction(angle, el)) >= required, $"{id} green at {angle}° {el}°");
            }
            for (double az = 110.5; az < 250; az += 1)
                Assert.True(white.IntensityToward(Direction(az, el)) >= 20 * PositionVerticalFactor(el), $"{id} white at {az}° {el}°");
            for (double past = 10.5; past < 70; past += 1)
            {
                double limit = past < 20 ? 10 : 1;
                Assert.True(red.IntensityToward(Direction(past, el)) <= limit, $"{id} red {past}° into the right side");
                Assert.True(green.IntensityToward(Direction(-past, el)) <= limit, $"{id} green {past}° into the left side");
            }
            for (double az = 0.5; az < 100; az += 1)
            {
                double limit = az > 90 ? 5 : 1;
                Assert.True(white.IntensityToward(Direction(az, el)) <= limit, $"{id} white at {az}°");
                Assert.True(white.IntensityToward(Direction(-az, el)) <= limit, $"{id} white at -{az}°");
            }
        }
    }

    [Theory]
    [InlineData("kc135r")]
    [InlineData("e3a")]
    public void AntiCollisionSystemMeetsFar251401(string id)
    {
        var flashing = Load(id).Lights.Where(l => l.Kind == ExteriorLightKind.Flash).ToList();
        Assert.Equal(5, flashing.Count); // two red beacons, three white strobes
        foreach (var light in flashing)
            Assert.InRange(light.Flash!.PerMinute, 40, 100);
        for (double az = -179.5; az < 180; az += 2)
        {
            for (double el = -74.5; el <= 75; el += 3)
            {
                var d = Direction(az, el);
                double best = flashing.Max(l => l.Intensity * l.Flash!.EffectiveIntensityRatio * l.Distribution.Factor(l.ToLightFrame(d)));
                Assert.True(best >= 400 * AntiCollisionVerticalFactor(el), $"{id} anti-collision at {az}° {el}°: {best:0} cd");
            }
        }
    }
}
