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
    public void NoLayersChangeNothing()
    {
        var field = new CloudEnvironmentField { Clear = SkyField(), Select = SkyRadianceField.Part.SkyAndHaze, Altitude = 3000 };
        var sh = new ShL2();
        sh.Project(field, 16);
        Assert.Equal(0, sh[0].G, 9);
    }

    [Fact]
    public void FullDeckBelowReplacesTheGroundWithLitCloudTops()
    {
        var clear = SkyField();
        var field = new CloudEnvironmentField
        {
            Clear = clear,
            Altitude = 3000,
            SunOnHorizontal = new Rgb(Math.PI, Math.PI, Math.PI), // E/π = 1
            SkyMeanRadiance = new Rgb(0.5, 0.5, 0.5),
        };
        field.AddLayer(1000, 2000, 1.0);
        var down = new Vec3d(0, -1, 0);
        // Sky part: the haze below becomes the deck (0.8 × (1 + 0.5)); ground part: the ground is hidden.
        field.Select = SkyRadianceField.Part.SkyAndHaze;
        clear.Select = SkyRadianceField.Part.SkyAndHaze;
        Assert.Equal(1.2, clear.Radiance(down).G + field.Radiance(down).G, 6);
        field.Select = SkyRadianceField.Part.Ground;
        clear.Select = SkyRadianceField.Part.Ground;
        Assert.Equal(0.0, clear.Radiance(down).G + field.Radiance(down).G, 6);
        // Nothing above the probe: the sky is untouched.
        field.Select = SkyRadianceField.Part.SkyAndHaze;
        Assert.Equal(0.0, field.Radiance(new Vec3d(0, 1, 0)).G, 9);
    }

    private static SkyRadianceField SkyField() => new()
    {
        NightSky = new Rgb(0.3, 0.4, 0.5),
        Ground = new Rgb(0.1, 0.1, 0.1),
        HeightAboveGround = 1000,
    };
}
