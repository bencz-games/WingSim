using Microsoft.Xna.Framework;
using WingSim.Engine.Graphics.Models;

namespace WingSim.Tests;

/// <summary>
/// The cabin map (R-FIX item 6): what a surface inside the hull sees of the outdoors, from a visibility function of the
/// model-space direction. The GPU half (the six views from the pilot's eye) runs in the game; here the resampling into the
/// octahedral map, its blur levels and the cosine-weighted spherical harmonics are checked against closed forms.
/// </summary>
public sealed class CabinVisibilityTests
{
    [Fact]
    public void OpenSkyIsVisibleEverywhere()
    {
        var cabin = CabinVisibility.FromFunction(_ => 1f);
        Assert.Equal(1f, cabin.Mean, 3);
        foreach (var t in cabin.Map)
        {
            Assert.Equal(1f, t.X, 4);
            Assert.Equal(1f, t.Z, 4);
        }
        // The convolved SH of a constant is the constant (only the DC term).
        Assert.Equal(1f, cabin.Sh[0].X * 0.282095f, 3);
        Assert.Equal(0f, cabin.Sh[0].Y, 3);
    }

    [Fact]
    public void WindowAboveLetsInTheUpperHemisphereOnly()
    {
        // Everything above the horizontal plane (model +z) through a "window", nothing below.
        var cabin = CabinVisibility.FromFunction(d => d.Z > 0f ? 1f : 0f);
        Assert.Equal(0.5f, cabin.Mean, 2);
        Assert.Equal(1f, cabin.Lookup(Vector3.UnitZ, 0), 3);
        Assert.Equal(0f, cabin.Lookup(-Vector3.UnitZ, 0), 3);
        Assert.Equal(1f, cabin.Lookup(Vector3.Normalize(new Vector3(1, 0, 1)), 0), 3);
        // Cosine-weighted visibility around a normal: 1 facing up, 0 facing down, 1/2 for a wall (exact values; L2 is
        // within ≈ 0.1 of them for a step function).
        Assert.InRange(Diffuse(cabin, Vector3.UnitZ), 0.9f, 1.1f);
        Assert.InRange(Diffuse(cabin, -Vector3.UnitZ), -0.1f, 0.1f);
        Assert.InRange(Diffuse(cabin, Vector3.UnitX), 0.45f, 0.55f);
        // The blur levels soften the horizon: half visible on it at every level.
        Assert.InRange(cabin.Lookup(Vector3.UnitX, 2), 0.35f, 0.65f);
    }

    // Model.fx, CabinDiffuseVisibility: the SH evaluated at a model-space normal (same basis order as ShL2.Basis).
    private static float Diffuse(CabinVisibility cabin, Vector3 m)
    {
        var c = cabin.Sh;
        return c[0].X * 0.282095f + c[0].Y * (0.488603f * m.Y) + c[0].Z * (0.488603f * m.Z) + c[0].W * (0.488603f * m.X)
             + c[1].X * (1.092548f * m.X * m.Y) + c[1].Y * (1.092548f * m.Y * m.Z) + c[1].Z * (0.315392f * (3f * m.Z * m.Z - 1f))
             + c[1].W * (1.092548f * m.X * m.Z) + c[2].X * (0.546274f * (m.X * m.X - m.Y * m.Y));
    }
}
