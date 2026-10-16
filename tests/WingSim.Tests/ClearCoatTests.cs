using SharpGLTF.Schema2;
using WingSim.Engine.Graphics.Models;
using Xunit;

namespace WingSim.Tests;

/// <summary>Clear-coat defaults of the paint families.</summary>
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
}
