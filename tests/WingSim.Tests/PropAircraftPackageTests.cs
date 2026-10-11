using System.Numerics;
using System.Text;
using System.Text.Json;
using WingSim.Aircraft.Packages;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Package integrity of the propeller aircraft (P-3C, E-2D): the model has every node the animations drive and the
/// published overall dimensions; every animation, HUD and light variable exists on the bus; the cockpit and start
/// sections the host needs are present.
/// </summary>
public sealed class PropAircraftPackageTests(ITestOutputHelper output)
{
    // Published overall dimensions, metres: length, span, height (model with the struts fully extended: the P-3C
    // height is measured to the fin tip from the tyre bottom, the E-2D to the small fairing on top of the rotodome
    // (rotodome surface 5.92 m); the published E-2D
    // 5.58 m is reached at the static strut compression, see E2DFlightTests.SitsAtThePublishedHeight).
    [Theory]
    [InlineData("p3c", 35.61, 30.37, 10.27)]
    [InlineData("e2d", 17.60, 24.56, 6.13)]
    public void ModelHasThePublishedDimensions(string id, double length, double span, double height)
    {
        var (min, max) = ModelBounds(id);
        var size = max - min;
        output.WriteLine($"{id}: length {size.Z:0.000} m (published {length}), span {size.X:0.000} ({span}), height {size.Y:0.000} ({height})");
        Assert.InRange(size.Z, length * 0.99, length * 1.01);
        Assert.InRange(size.X, span * 0.99, span * 1.01);
        Assert.InRange(size.Y, height * 0.985, height * 1.015);
    }

    [Theory]
    [InlineData("p3c", 4)]
    [InlineData("e2d", 2)]
    public void PackageWiresEveryAnimationHudAndLightVariable(string id, int engines)
    {
        using var sim = new PackageHarness(id);
        var bus = sim.Aircraft.Instance.Variables;
        Assert.True(bus.IsFrozen);
        var nodes = NodeNames(id);
        foreach (var binding in sim.Package.Animations.Bindings)
        {
            foreach (string node in binding.TargetNodes)
                Assert.True(nodes.Contains(node), $"{id}: animations.json drives missing node '{node}'");
        }
        foreach (string variable in sim.Package.AnimationVariables())
            Assert.True(bus.TryResolve(variable, out _), $"{id}: animation variable '{variable}' is not on the bus");
        var manifest = sim.Package.Manifest;
        Assert.Equal(engines, manifest.Cockpit?.Engines);
        Assert.NotNull(manifest.Cameras?.CockpitEye);
        Assert.NotNull(manifest.StartConditions?.Cruise?.Kcas);
        Assert.NotNull(manifest.Hud);
        foreach (var item in manifest.Hud!)
        {
            for (int n = 1; n <= engines; n++)
                Assert.True(bus.TryResolve(item.Var.Replace("{n}", n.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), out _), $"{id}: HUD variable {item.Var}");
        }
        for (int n = 1; n <= engines; n++)
        {
            Assert.True(bus.TryResolve($"controls.throttle.{n}", out _));
            Assert.True(bus.TryResolve($"engines.{n}.prop_rpm", out _));
        }
        Assert.True(sim.Package.Lights.Lights.Count > 8, $"{id}: lights");
        foreach (string variable in sim.Package.Lights.Variables)
            Assert.True(bus.TryResolve(variable, out _), $"{id}: light variable {variable}");
    }

    private static string GlbPath(string id) => Path.Combine(AppContext.BaseDirectory, "data", "aircraft", id, "model", "model.glb");

    private static (JsonElement Json, byte[] Bin) Glb(string id)
    {
        using var file = File.OpenRead(GlbPath(id));
        using var reader = new BinaryReader(file);
        reader.ReadBytes(12);
        int length = reader.ReadInt32();
        reader.ReadInt32();
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(reader.ReadBytes(length)));
        int binLength = reader.ReadInt32();
        reader.ReadInt32();
        return (doc.RootElement.Clone(), reader.ReadBytes(binLength));
    }

    private static HashSet<string> NodeNames(string id) =>
        Glb(id).Json.GetProperty("nodes").EnumerateArray()
            .Select(n => n.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "").ToHashSet(StringComparer.Ordinal);

    /// <summary>Exact bounds of every mesh vertex in the rest pose, glTF axes (X = left wing, Y = up, Z = aft).</summary>
    private static (Vector3 Min, Vector3 Max) ModelBounds(string id)
    {
        var (gltf, bin) = Glb(id);
        var nodes = gltf.GetProperty("nodes");
        var meshes = gltf.GetProperty("meshes");
        var accessors = gltf.GetProperty("accessors");
        var views = gltf.GetProperty("bufferViews");
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var roots = gltf.GetProperty("scenes")[0].GetProperty("nodes").EnumerateArray().Select(n => n.GetInt32());
        var stack = new Stack<(int Node, Matrix4x4 Parent)>(roots.Select(r => (r, Matrix4x4.Identity)));
        while (stack.Count > 0)
        {
            var (index, parent) = stack.Pop();
            var node = nodes[index];
            var world = Local(node) * parent;
            if (node.TryGetProperty("mesh", out var meshIndex))
            {
                foreach (var primitive in meshes[meshIndex.GetInt32()].GetProperty("primitives").EnumerateArray())
                {
                    var accessor = accessors[primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32()];
                    var view = views[accessor.GetProperty("bufferView").GetInt32()];
                    int offset = (view.TryGetProperty("byteOffset", out var vo) ? vo.GetInt32() : 0)
                                 + (accessor.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
                    int stride = view.TryGetProperty("byteStride", out var st) ? st.GetInt32() : 12;
                    int count = accessor.GetProperty("count").GetInt32();
                    for (int v = 0; v < count; v++)
                    {
                        int o = offset + v * stride;
                        var p = Vector3.Transform(new Vector3(BitConverter.ToSingle(bin, o), BitConverter.ToSingle(bin, o + 4), BitConverter.ToSingle(bin, o + 8)), world);
                        min = Vector3.Min(min, p);
                        max = Vector3.Max(max, p);
                    }
                }
            }
            if (node.TryGetProperty("children", out var children))
            {
                foreach (var child in children.EnumerateArray())
                    stack.Push((child.GetInt32(), world));
            }
        }
        return (min, max);
    }

    private static Matrix4x4 Local(JsonElement node)
    {
        if (node.TryGetProperty("matrix", out var m))
        {
            var v = m.EnumerateArray().Select(x => (float)x.GetDouble()).ToArray();
            return new Matrix4x4(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);
        }
        var t = node.TryGetProperty("translation", out var tr) ? Vec(tr) : Vector3.Zero;
        var r = node.TryGetProperty("rotation", out var rot)
            ? new Quaternion((float)rot[0].GetDouble(), (float)rot[1].GetDouble(), (float)rot[2].GetDouble(), (float)rot[3].GetDouble())
            : Quaternion.Identity;
        var s = node.TryGetProperty("scale", out var sc) ? Vec(sc) : Vector3.One;
        return Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
    }

    private static Vector3 Vec(JsonElement a) => new((float)a[0].GetDouble(), (float)a[1].GetDouble(), (float)a[2].GetDouble());
}
