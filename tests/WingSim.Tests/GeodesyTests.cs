using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.Tests;

public class GeodesyTests
{
    [Theory]
    [InlineData(-23.4356, -46.4731, 750.0)]
    [InlineData(51.4700, -0.4543, 25.0)]
    [InlineData(89.9, 120.0, 10000.0)]
    [InlineData(0.0, 0.0, -50.0)]
    public void GeodeticEcefRoundTrip(double latDeg, double lonDeg, double h)
    {
        var p = GeodeticPosition.FromDegrees(latDeg, lonDeg, h);
        var back = Wgs84.EcefToGeodetic(Wgs84.GeodeticToEcef(p));
        Assert.Equal(p.Latitude, back.Latitude, 1e-10);
        Assert.Equal(p.Longitude, back.Longitude, 1e-10);
        Assert.Equal(p.Height, back.Height, 1e-4);
    }

    [Fact]
    public void NedFrameAxesPointTheRightWay()
    {
        var q = Wgs84.NedToEcef(0, 0);
        var down = q.Rotate(Vec3d.UnitZ);
        var north = q.Rotate(Vec3d.UnitX);
        Assert.Equal(-1.0, down.X, 1e-12);
        Assert.Equal(1.0, north.Z, 1e-12);
    }

    [Fact]
    public void SurfaceGravityMatchesNormalGravity()
    {
        // At the equator gravitation minus centrifugal ≈ 9.780 m/s².
        var r = Wgs84.GeodeticToEcef(new GeodeticPosition(0, 0, 0));
        var g = Wgs84.GravitationEcef(r).Length - Wgs84.RotationRate * Wgs84.RotationRate * r.Length;
        Assert.InRange(g, 9.775, 9.785);
    }
}
