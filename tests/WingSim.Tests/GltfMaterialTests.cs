using System.IO.Compression;
using System.Numerics;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;
using WingSim.Engine.Graphics.Models;

namespace WingSim.Tests;

/// <summary>
/// glTF material and texture loading without a GPU: material extraction (all metallic-roughness slots,
/// alpha modes, KHR_texture_transform, KHR_materials_emissive_strength), package overrides with suffix
/// resolution and channel packing, mip chains (sRGB-correct averaging, Toksvig variance) and tangents.
/// The KC-46 asset ships the full slot set with authored tangents, which also validate the generator.
/// </summary>
public class GltfMaterialTests
{
    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WingSim.sln")))
            dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("repository root"), relative);
    }

    private static readonly string Kc46 = RepoFile("assets/aircraft/kc46-a/boeing_kc-46a_pegasus.glb");
    private static readonly string E3 = RepoFile("assets/aircraft/e-3a_sentry/boeing_e-3a_sentry_awacs.glb");

    /// <summary>
    /// The source models live in <c>assets/</c>, which is not versioned (owner's decision, 2026-10-14): the tests that
    /// read them run where the source art is present (the owner's machine) and pass vacuously on a fresh clone, like
    /// the A320 re-import in <c>FgImportTests</c>.
    /// </summary>
    private static ModelRoot? LoadSource(string path) => File.Exists(path) ? ModelRoot.Load(path) : null;

    // ---- Material extraction ---------------------------------------------------------------------

    [Fact]
    public void Kc46MaterialsHaveEveryMetallicRoughnessSlot()
    {
        var root = LoadSource(Kc46);
        if (root is null)
            return;
        var materials = root.LogicalMaterials.Select(GltfMaterialReader.Read).ToList();
        Assert.Equal(7, materials.Count);

        var hull = materials[0];
        Assert.Equal(MaterialAlphaMode.Opaque, hull.AlphaMode);
        Assert.True(hull.DoubleSided);
        Assert.Equal(TextureKind.SrgbColor, hull.BaseColorTexture!.Value.Kind);
        Assert.Equal(TextureKind.Linear, hull.MetallicRoughnessTexture!.Value.Kind);
        Assert.Equal(TextureKind.Normal, hull.NormalTexture!.Value.Kind);
        // ORM packing: occlusion is the metallic-roughness image.
        Assert.Equal(hull.MetallicRoughnessTexture.Value.Source, hull.OcclusionTexture!.Value.Source);
        Assert.Equal(1f, hull.MetallicFactor);
        Assert.Equal(1f, hull.RoughnessFactor);
        Assert.Equal(TextureWrap.Repeat, hull.BaseColorTexture.Value.WrapU);
        Assert.True(hull.BaseColorTexture.Value.Transform.IsIdentity);
        Assert.Null(hull.EmissiveTexture);

        Assert.Equal(0.9f, materials[5].OcclusionStrength, 5);

        var lights = materials[6];
        Assert.Equal(MaterialAlphaMode.Blend, lights.AlphaMode);
        Assert.Equal(Vector3.One, lights.EmissiveFactor);
        Assert.Equal(TextureKind.SrgbColor, lights.EmissiveTexture!.Value.Kind);
        Assert.All(materials.SelectMany(m => m.Textures()), t => Assert.Equal(0, t.TexCoord));
    }

    [Fact]
    public void E3GlassIsBlendedWithItsOpacityAndRoughness()
    {
        var root = LoadSource(E3);
        if (root is null)
            return;
        var glass = root.LogicalMaterials.Select(GltfMaterialReader.Read).Single(m => m.Name == "glass");
        Assert.Equal(MaterialAlphaMode.Blend, glass.AlphaMode);
        Assert.Equal(0.555f, glass.BaseColorFactor.W, 4);
        Assert.Equal(0.2f, glass.RoughnessFactor, 4);
        Assert.Equal(0f, glass.MetallicFactor);
        Assert.NotNull(glass.BaseColorTexture);
        Assert.Null(glass.NormalTexture);
    }

    [Fact]
    public void TextureTransformEmissiveStrengthMaskAndWrapModesAreRead()
    {
        var model = ModelRoot.CreateModel();
        var image = model.UseImage(new MemoryImage(TestPng.Encode(2, 2, (x, y) => (255, 0, 0, 255))));
        var material = model.CreateMaterial("decal");
        material.InitializePBRMetallicRoughness();
        material.Alpha = AlphaMode.MASK;
        material.AlphaCutoff = 0.3f;
        var baseColor = material.FindChannel("BaseColor")!.Value;
        baseColor.SetTexture(0, image, null, TextureWrapMode.CLAMP_TO_EDGE, TextureWrapMode.MIRRORED_REPEAT,
            TextureMipMapFilter.LINEAR_MIPMAP_LINEAR, TextureInterpolationFilter.NEAREST);
        baseColor.SetTransform(new Vector2(0.25f, 0.5f), new Vector2(2f, 3f), 0.5f, 1);
        var emissive = material.FindChannel("Emissive")!.Value;
        emissive.SetTexture(0, image);
        emissive.Parameters.Single(p => p.Name == "RGB").Value = new Vector3(1f, 0.5f, 0.25f);
        emissive.SetFactor("EmissiveStrength", 4f);

        var d = GltfMaterialReader.Read(material);
        Assert.Equal(MaterialAlphaMode.Mask, d.AlphaMode);
        Assert.Equal(0.3f, d.AlphaCutoff, 5);
        var t = d.BaseColorTexture!.Value;
        Assert.Equal(TextureWrap.ClampToEdge, t.WrapU);
        Assert.Equal(TextureWrap.MirroredRepeat, t.WrapV);
        Assert.True(t.Nearest);
        Assert.Equal(1, t.TexCoord); // KHR_texture_transform texCoord override
        Assert.Equal(new UvTransform(new Vector2(0.25f, 0.5f), new Vector2(2f, 3f), 0.5f), t.Transform);
        Assert.Equal(new Vector3(4f, 2f, 1f), d.EmissiveFactor);
    }

    [Fact]
    public void UvTransformMatchesTheExtensionMatrix()
    {
        // KHR_texture_transform: T · R · S with R = [[cos, sin], [−sin, cos]] (column vectors).
        var t = new UvTransform(new Vector2(0.1f, -0.2f), new Vector2(2f, 0.5f), MathF.PI / 6);
        var uv = new Vector2(0.3f, 0.7f);
        float c = MathF.Cos(t.Rotation), s = MathF.Sin(t.Rotation);
        var scaled = uv * t.Scale;
        var expected = new Vector2(c * scaled.X + s * scaled.Y, -s * scaled.X + c * scaled.Y) + t.Offset;
        var actual = t.Apply(uv);
        Assert.Equal(expected.X, actual.X, 5);
        Assert.Equal(expected.Y, actual.Y, 5);
        Assert.Equal(uv, UvTransform.Identity.Apply(uv));
    }

    // ---- Package overrides -----------------------------------------------------------------------

    [Theory]
    [InlineData("albedo", OverrideSlot.BaseColor)]
    [InlineData("BaseColor", OverrideSlot.BaseColor)]
    [InlineData("diff", OverrideSlot.BaseColor)]
    [InlineData("n", OverrideSlot.Normal)]
    [InlineData("NormalGL", OverrideSlot.Normal)]
    [InlineData("normaldx", OverrideSlot.NormalDirectX)]
    [InlineData("r", OverrideSlot.Roughness)]
    [InlineData("rough", OverrideSlot.Roughness)]
    [InlineData("M", OverrideSlot.Metallic)]
    [InlineData("ao", OverrideSlot.Occlusion)]
    [InlineData("orm", OverrideSlot.Orm)]
    [InlineData("ARM", OverrideSlot.Orm)]
    [InlineData("e", OverrideSlot.Emissive)]
    [InlineData("h", OverrideSlot.Height)]
    [InlineData("displacement", OverrideSlot.Height)]
    [InlineData("opacity", OverrideSlot.Opacity)]
    public void SuffixesNameTheirSlots(string suffix, OverrideSlot slot) => Assert.Equal(slot, MaterialOverrides.SlotForSuffix(suffix));

    [Fact]
    public void UnknownSuffixesAreIgnored() => Assert.Null(MaterialOverrides.SlotForSuffix("spec"));

    [Fact]
    public void SeparateMapsAreResolvedBySuffixAndPackedIntoOrm()
    {
        using var dir = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(dir.Path, "tex"));
        void Write(string name, int w, int h, Func<int, int, (byte, byte, byte, byte)> pixel) =>
            File.WriteAllBytes(Path.Combine(dir.Path, "tex", name), TestPng.Encode(w, h, pixel));
        Write("skin_Albedo.png", 4, 4, (x, y) => (200, 100, 50, 255));
        Write("skin_opacity.png", 4, 4, (x, y) => ((byte)(x < 2 ? 0 : 255), 0, 0, 255));
        Write("skin_r.png", 4, 4, (x, y) => (64, 64, 64, 255));
        Write("skin_m.png", 2, 2, (x, y) => (255, 255, 255, 255)); // smaller: resampled to 4×4
        Write("skin_ao.png", 4, 4, (x, y) => (128, 128, 128, 255));
        Write("skin_normaldx.png", 4, 4, (x, y) => (128, 64, 255, 255));
        Write("skin_h.png", 4, 4, (x, y) => (10, 10, 10, 255));
        Write("skin_spec.png", 4, 4, (x, y) => (0, 0, 0, 255)); // unknown suffix
        Write("other_r.png", 4, 4, (x, y) => (0, 0, 0, 255));   // other base name

        var resolved = MaterialOverrides.Resolve(dir.Path, "tex/skin");
        Assert.Equal(7, resolved.Count);
        Assert.EndsWith("skin_Albedo.png", resolved[OverrideSlot.BaseColor]);

        var gltf = new MaterialDescription { Name = "skin", MetallicFactor = 0f, RoughnessFactor = 0.3f, BaseColorFactor = new Vector4(0.5f, 0.5f, 0.5f, 1f) };
        var o = new MaterialOverride { Textures = "tex/skin", Parallax = new ParallaxDocument { Scale = 0.02f, Steps = 8 } };
        var d = MaterialOverrides.Apply(gltf, o, dir.Path);

        // Loose textures define their slot: factors reset to 1.
        Assert.Equal(Vector4.One, d.BaseColorFactor);
        Assert.Equal(1f, d.MetallicFactor);
        Assert.Equal(1f, d.RoughnessFactor);
        Assert.Equal(MaterialAlphaMode.Mask, d.AlphaMode); // opacity turns an opaque material into MASK
        Assert.Equal(d.MetallicRoughnessTexture, d.OcclusionTexture);
        Assert.True(d.NormalTexture!.Value.Source.FlipGreen);
        Assert.Equal(0.02f, d.ParallaxScale);
        Assert.Equal(8, d.ParallaxSteps);

        var orm = TextureComposer.Compose(d.MetallicRoughnessTexture!.Value.Source, _ => throw new InvalidOperationException());
        Assert.Equal((4, 4), (orm.Width, orm.Height));
        Assert.Equal(new byte[] { 128, 64, 255, 255 }, orm.Rgba[..4]); // AO, roughness, metallic, untouched alpha

        var albedo = TextureComposer.Compose(d.BaseColorTexture!.Value.Source, _ => throw new InvalidOperationException());
        Assert.Equal(new byte[] { 200, 100, 50, 0 }, albedo.Rgba[..4]);      // x = 0: transparent
        Assert.Equal(255, albedo.Rgba[(3 * 4) + 3]);                          // x = 3: opaque

        var normal = TextureComposer.Compose(d.NormalTexture.Value.Source, _ => throw new InvalidOperationException());
        Assert.Equal(255 - 64, normal.Rgba[1]); // DirectX green flipped to OpenGL
    }

    [Fact]
    public void ExplicitFilesAndFactorsWinOverResolvedOnes()
    {
        using var dir = new TempDirectory();
        File.WriteAllBytes(Path.Combine(dir.Path, "a_n.png"), TestPng.Encode(1, 1, (x, y) => (128, 128, 255, 255)));
        File.WriteAllBytes(Path.Combine(dir.Path, "custom.png"), TestPng.Encode(1, 1, (x, y) => (128, 128, 255, 255)));
        var o = new MaterialOverride
        {
            Textures = "a",
            Normal = "custom.png",
            NormalScale = 0.5f,
            RoughnessFactor = 0.7f,
            AlphaMode = "blend",
            EmissiveFactor = [1f, 1f, 1f],
            EmissiveStrength = 3f,
        };
        var d = MaterialOverrides.Apply(new MaterialDescription { Name = "a" }, o, dir.Path);
        Assert.EndsWith("custom.png", d.NormalTexture!.Value.Source.File);
        Assert.False(d.NormalTexture.Value.Source.FlipGreen);
        Assert.Equal(0.5f, d.NormalScale);
        Assert.Equal(0.7f, d.RoughnessFactor);
        Assert.Equal(MaterialAlphaMode.Blend, d.AlphaMode);
        Assert.Equal(new Vector3(3f), d.EmissiveFactor);
    }

    [Fact]
    public void MaterialsJsonIsReadNextToTheModel()
    {
        using var dir = new TempDirectory();
        File.WriteAllText(Path.Combine(dir.Path, "materials.json"), """
            {
              // comments and trailing commas are allowed
              "materials": {
                "paint_ffffff": { "textures": "textures/fuselage", "transform": { "scale": [4, 4], "rotation": 90 },
                                  "parallax": { "scale": 0.01 }, },
              },
            }
            """);
        var doc = MaterialOverrides.LoadFor(Path.Combine(dir.Path, "model.glb"));
        var o = Assert.Single(doc!.Materials);
        Assert.Equal("paint_ffffff", o.Key);
        Assert.Equal("textures/fuselage", o.Value.Textures);
        Assert.Equal([4f, 4f], o.Value.Transform!.Scale!);
        Assert.Null(MaterialOverrides.LoadFor(Path.Combine(dir.Path, "sub", "model.glb")));
    }

    // ---- Mip chains ------------------------------------------------------------------------------

    [Fact]
    public void ColourMipsAverageInLinearLight()
    {
        // Black/white checker: the 1×1 mip is 50 % linear reflectance, i.e. sRGB 188, not 128.
        var top = new MipLevel(2, 2, TestPng.Pixels(2, 2, (x, y) => (x + y) % 2 == 0 ? ((byte)0, (byte)0, (byte)0, (byte)255) : ((byte)255, (byte)255, (byte)255, (byte)255)));
        var srgb = MipChainBuilder.Build(top, TextureKind.SrgbColor);
        Assert.Equal(2, srgb.Length);
        Assert.Equal(188, srgb[1].Rgba[0]);
        var linear = MipChainBuilder.Build(top, TextureKind.Linear);
        Assert.Equal(128, linear[1].Rgba[0]);
    }

    [Fact]
    public void SrgbTransferFunctionIsExactAndInvertible()
    {
        Assert.Equal(0.5f / 12.92f * 0.04045f / 0.5f, MipChainBuilder.SrgbToLinear(0.04045f) * 1f, 6);
        Assert.Equal(0.21404f, MipChainBuilder.SrgbToLinear(0.5f), 4); // IEC 61966-2-1
        for (float c = 0; c <= 1f; c += 0.05f)
            Assert.Equal(c, MipChainBuilder.LinearToSrgb(MipChainBuilder.SrgbToLinear(c)), 5);
    }

    [Fact]
    public void NormalMipsStoreDirectionAndToksvigVariance()
    {
        // Two columns tilted ±45° about Y: the mean points straight up and is shorter than 1.
        float h = MathF.Sqrt(0.5f);
        byte Enc(float v) => (byte)MathF.Round((v * 0.5f + 0.5f) * 255f);
        var top = new MipLevel(2, 1, TestPng.Pixels(2, 1, (x, y) => (Enc(x == 0 ? -h : h), Enc(0), Enc(h), 255)));
        var chain = MipChainBuilder.Build(top, TextureKind.Normal);
        Assert.Equal(0, chain[0].Rgba[3]); // full resolution: no variance
        var mip = chain[1].Rgba;
        Assert.InRange(mip[0], 127, 129);
        Assert.InRange(mip[2], 254, 255);
        float expected = MipChainBuilder.NormalVariance(h) / MipChainBuilder.NormalVarianceRange * 255f;
        Assert.InRange(mip[3], expected - 3, expected + 3);
        Assert.True(mip[3] > 0);
    }

    [Fact]
    public void NormalVarianceGrowsAsNormalsDisagree()
    {
        Assert.Equal(0f, MipChainBuilder.NormalVariance(1f));
        Assert.True(MipChainBuilder.NormalVariance(0.99f) < MipChainBuilder.NormalVariance(0.9f));
        Assert.Equal(MipChainBuilder.NormalVarianceRange, MipChainBuilder.NormalVariance(0f));
        // Large κ: α² widening ≈ 2/κ ≈ (1 − r) for r → 1 (κ ≈ 1 / (1 − r)).
        Assert.Equal(2f * (1f - 0.999f) / 1f, MipChainBuilder.NormalVariance(0.999f), 3);
    }

    [Fact]
    public void LevelCountMatchesMonogame()
    {
        Assert.Equal(1, MipChainBuilder.LevelCount(1, 1));
        Assert.Equal(12, MipChainBuilder.LevelCount(2048, 1024));
        Assert.Equal(10, MipChainBuilder.LevelCount(1000, 3)); // 1000 → 500 → … → 1
    }

    // ---- Tangents --------------------------------------------------------------------------------

    [Fact]
    public void TangentFollowsUAndSignFollowsUvOrientation()
    {
        // Quad in the XY plane facing +Z, u along +X, glTF v down the image along −Y.
        Vector3[] p = [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0)];
        Vector3[] n = [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ];
        Vector2[] uv = [new(0, 1), new(1, 1), new(1, 0), new(0, 0)];
        int[] idx = [0, 1, 2, 0, 2, 3];
        var r = TangentGenerator.Generate(p, n, uv, idx);
        Assert.Equal(4, r.Tangents.Length);
        foreach (var t in r.Tangents)
        {
            Assert.Equal(1f, t.X, 5);
            Assert.Equal(1f, t.W); // bitangent = N × T = +Y = towards the top of the image
        }

        // Mirrored UVs (u reversed) flip the tangent and the handedness.
        Vector2[] mirrored = [new(1, 1), new(0, 1), new(0, 0), new(1, 0)];
        var m = TangentGenerator.Generate(p, n, mirrored, idx);
        Assert.All(m.Tangents, t => { Assert.Equal(-1f, t.X, 5); Assert.Equal(-1f, t.W); });
    }

    [Fact]
    public void VerticesSharedByMirroredChartsAreSplit()
    {
        // Two quads sharing the edge x = 1; the right one mirrors u (a symmetric skin seam).
        Vector3[] p = [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0), new(2, 0, 0), new(2, 1, 0)];
        var n = Enumerable.Repeat(Vector3.UnitZ, 6).ToArray();
        Vector2[] uv = [new(0, 1), new(1, 1), new(1, 0), new(0, 0), new(0, 1), new(0, 0)];
        int[] idx = [0, 1, 2, 0, 2, 3, 1, 4, 5, 1, 5, 2];
        var r = TangentGenerator.Generate(p, n, uv, idx);
        Assert.Equal(8, r.Tangents.Length); // the two seam vertices get a mirrored copy
        Assert.Equal(1, r.SourceVertex[6]);
        Assert.Equal(2, r.SourceVertex[7]);
        for (int k = 0; k < 6; k++)
            Assert.Equal(1f, r.Tangents[r.Indices[k]].W);
        for (int k = 6; k < 12; k++)
            Assert.Equal(-1f, r.Tangents[r.Indices[k]].W);
    }

    [Fact]
    public void GeneratedTangentsMatchTheKc46AuthoredTangentDirections()
    {
        var root = LoadSource(Kc46);
        if (root is null)
            return;
        int compared = 0, agree = 0, signAgree = 0;
        foreach (var prim in root.LogicalMeshes.SelectMany(m => m.Primitives))
        {
            var authored = GltfGeometryReader.Read(prim, normalMapTexCoord: 0);
            Assert.Equal(TangentSource.Authored, authored.TangentSource);
            var generated = TangentGenerator.Generate(authored.Positions, authored.Normals, authored.TexCoords0, authored.Indices);
            for (int k = 0; k < generated.Indices.Length; k++)
            {
                var a = authored.Tangents[authored.Indices[k]];
                var g = generated.Tangents[generated.Indices[k]];
                compared++;
                if (Vector3.Dot(new Vector3(a.X, a.Y, a.Z), new Vector3(g.X, g.Y, g.Z)) > MathF.Cos(15f * MathF.PI / 180f))
                    agree++;
                if (a.W == g.W)
                    signAgree++;
            }
        }
        Assert.True(compared > 10_000);
        Assert.True(agree > 0.95 * compared, $"tangent within 15° on {agree}/{compared} corners");
        // The handedness is consistently the opposite: this asset stores MikkTSpace's w computed on the raw
        // glTF UVs, without the negation glTF's v-down convention needs (glTF-Transform's mikktspace notes
        // the same flip). The generator follows the specification; authored tangents are used as given.
        Assert.True(signAgree < 0.05 * compared, $"handedness agrees on {signAgree}/{compared} corners");
    }

    [Fact]
    public void PrimitivesWithoutNormalMapsGetAValidArbitraryFrame()
    {
        var root = LoadSource(E3);
        if (root is null)
            return;
        var prim = root.LogicalMeshes[0].Primitives[0];
        var g = GltfGeometryReader.Read(prim, normalMapTexCoord: -1);
        Assert.Equal(TangentSource.Arbitrary, g.TangentSource);
        for (int i = 0; i < g.VertexCount; i++)
        {
            var t = new Vector3(g.Tangents[i].X, g.Tangents[i].Y, g.Tangents[i].Z);
            Assert.Equal(1f, t.Length(), 3);
            Assert.True(MathF.Abs(Vector3.Dot(t, g.Normals[i])) < 1e-3f);
        }

        var mapped = GltfGeometryReader.Read(prim, normalMapTexCoord: 0);
        Assert.Equal(TangentSource.Generated, mapped.TangentSource);
        Assert.True(mapped.VertexCount >= g.VertexCount);
        Assert.Equal(g.Indices.Length, mapped.Indices.Length);
    }
}

/// <summary>Minimal RGBA8 PNG encoder for test fixtures (stored deflate via zlib).</summary>
internal static class TestPng
{
    public static byte[] Pixels(int w, int h, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        var data = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var (r, g, b, a) = pixel(x, y);
                int o = (y * w + x) * 4;
                data[o] = r; data[o + 1] = g; data[o + 2] = b; data[o + 3] = a;
            }
        }
        return data;
    }

    public static byte[] Encode(int w, int h, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        var rgba = Pixels(w, h, pixel);
        var raw = new byte[h * (1 + w * 4)];
        for (int y = 0; y < h; y++)
            Array.Copy(rgba, y * w * 4, raw, y * (1 + w * 4) + 1, w * 4); // filter byte 0
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(raw);

        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var header = new byte[13];
        WriteBigEndian(header, 0, (uint)w);
        WriteBigEndian(header, 4, (uint)h);
        header[8] = 8; // bit depth
        header[9] = 6; // RGBA
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        WriteBigEndian(len, 0, (uint)data.Length);
        s.Write(len);
        var typed = new byte[4 + data.Length];
        System.Text.Encoding.ASCII.GetBytes(type, typed);
        data.CopyTo(typed, 4);
        s.Write(typed);
        var crc = new byte[4];
        WriteBigEndian(crc, 0, Crc32(typed));
        s.Write(crc);
    }

    private static void WriteBigEndian(byte[] b, int o, uint v)
    {
        b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }
}

/// <summary>A temporary directory deleted on dispose.</summary>
internal sealed class TempDirectory : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("wingsim-test-").FullName;

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
