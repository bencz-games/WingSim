using SharpGLTF.Schema2;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Lighting;
using WingSim.Engine.Graphics.Models;
using WingSim.Environment.Celestial;
using Xunit;

namespace WingSim.Tests;

/// <summary>Clear-coat defaults of the paint families, and the clouds' change of the diffuse environment.</summary>
public sealed class ClearCoatTests
{
    private static string AircraftModel(string id) => Path.Combine(AppContext.BaseDirectory, "data", "aircraft", id, "model", "model.glb");

    [Fact]
    public void GlossPaintGetsAFullSmoothCoatAndInteriorsNone()
    {
        var root = ModelRoot.Load(AircraftModel("b737-max8"));
        var materials = root.LogicalMaterials.ToDictionary(m => m.Name, GltfMaterialReader.Read);
        var gloss = materials.Values.First(m => m.Name.StartsWith("paint_gloss", StringComparison.Ordinal));
        Assert.Equal(1f, gloss.ClearCoatFactor);
        Assert.Equal(0.03f, gloss.ClearCoatRoughness, 5);
        var satin = materials.Values.First(m => m.Name.StartsWith("paint_satin", StringComparison.Ordinal));
        Assert.Equal(0.5f, satin.ClearCoatFactor);
        Assert.All(materials.Values.Where(m => m.Name.StartsWith("interior", StringComparison.Ordinal)), m => Assert.Equal(0f, m.ClearCoatFactor));
    }

    [Fact]
    public void ClearSkyMapChangesNothing()
    {
        var field = new CloudEnvironmentField { Clear = SkyField(), Select = SkyRadianceField.Part.SkyAndHaze };
        field.SetMap(Map(t: 1f, l: 0f), 4);
        var sh = new ShL2();
        sh.Project(field, 16);
        Assert.Equal(0, sh[0].G, 9);
    }

    [Fact]
    public void OpaqueWhiteDeckReplacesTheEnvironment()
    {
        // Every direction covered by an opaque cloud of radiance 2: the change is 2 − clear, so clear + change = 2.
        var clear = SkyField();
        var field = new CloudEnvironmentField { Clear = clear, Select = SkyRadianceField.Part.SkyAndHaze };
        field.SetMap(Map(t: 0f, l: 2f), 4);
        var up = new Vec3d(0, 1, 0);
        Assert.Equal(2.0, clear.Radiance(up).G + field.Radiance(up).G, 6);
        field.Select = SkyRadianceField.Part.Ground;
        var down = new Vec3d(0, -1, 0);
        clear.Select = SkyRadianceField.Part.Ground;
        Assert.Equal(0.0, clear.Radiance(down).G + field.Radiance(down).G, 6); // the ground is hidden
    }

    private static SkyRadianceField SkyField() => new()
    {
        NightSky = new Rgb(0.3, 0.4, 0.5),
        Ground = new Rgb(0.1, 0.1, 0.1),
        HeightAboveGround = 1000,
    };

    private static float[] Map(float t, float l)
    {
        var m = new float[4 * 4 * 4];
        for (int i = 0; i < 16; i++)
        {
            m[4 * i] = l;
            m[4 * i + 1] = l;
            m[4 * i + 2] = l;
            m[4 * i + 3] = t;
        }
        return m;
    }
}
