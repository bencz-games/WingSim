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

    [Theory]
    [InlineData(0.0, 0.0, 9144.0)]
    [InlineData(-23.0, -47.0, 3000.0)]
    [InlineData(60.0, 10.0, 0.0)]
    [InlineData(89.0, -100.0, 12000.0)]
    public void GravitationIsMinusTheGradientOfThePotential(double latDeg, double lonDeg, double h)
    {
        // A0 §3.2: the energy audit needs U with g = −∇U exactly (central differences, 1 m: truncation ~ g·(1/r)² ≈ 2e-13).
        var r = Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(latDeg, lonDeg, h));
        var g = Wgs84.GravitationEcef(r);
        const double d = 1.0;
        double Du(Vec3d axis) => (Wgs84.GravitationalPotential(r + axis * d) - Wgs84.GravitationalPotential(r - axis * d)) / (2 * d);
        var grad = new Vec3d(Du(Vec3d.UnitX), Du(Vec3d.UnitY), Du(Vec3d.UnitZ));
        // Relative 1e-9 of |g|: the difference of two potentials of 6.2e7 J/kg loses ~1e-8 J/kg to rounding, /2 m.
        Assert.True((g + grad).Length < 1e-9 * g.Length, $"|g + ∇U| = {(g + grad).Length:E3} m/s²");
    }

    [Fact]
    public void J2IsTheWgs84Value()
    {
        // NIMA TR8350.2: C̄2,0 = −0.484166774985e-3, J2 = −√5·C̄2,0; NASA TM-2015-218675 uses 1.08262982e-3.
        Assert.True(Math.Abs(Wgs84.J2 - Math.Sqrt(5) * 0.484166774985e-3) < 1e-14);
        Assert.Equal(1.08262982e-3, Wgs84.J2, 1e-11);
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
