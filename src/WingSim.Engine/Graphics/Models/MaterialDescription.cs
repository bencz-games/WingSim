using System.Numerics;
using SharpGLTF.Schema2;

namespace WingSim.Engine.Graphics.Models;

/// <summary>How a material's alpha is interpreted (glTF 2.0 <c>alphaMode</c>).</summary>
public enum MaterialAlphaMode
{
    /// <summary>Alpha ignored, the surface is fully opaque.</summary>
    Opaque,

    /// <summary>Alpha-tested against the cutoff: cut-outs (grilles, decals with holes) that still cast shadows.</summary>
    Mask,

    /// <summary>Blended: drawn in the transparent (glass) pass, after the opaque scene.</summary>
    Blend,
}

/// <summary>
/// How a texture's texels are stored, which decides how its mip chain is filtered: colour data is
/// averaged in linear light (sRGB decoded), data maps are averaged as they are, and normal maps keep the
/// length of the averaged normal as a roughness term (see <see cref="MipChainBuilder"/>).
/// </summary>
public enum TextureKind
{
    /// <summary>sRGB-encoded colour (baseColor, emissive). Decoded to linear in the shader.</summary>
    SrgbColor,

    /// <summary>Linear data (occlusion-roughness-metallic, height).</summary>
    Linear,

    /// <summary>Tangent-space normal map (RGB = XYZ·0.5+0.5, OpenGL convention: +Y up).</summary>
    Normal,
}

/// <summary>glTF wrap modes (sampler <c>wrapS</c>/<c>wrapT</c>).</summary>
public enum TextureWrap
{
    Repeat,
    ClampToEdge,
    MirroredRepeat,
}

/// <summary>
/// Where a texture's pixels come from: a glTF image and/or loose files of the package, combined channel by
/// channel at load time. The base (glTF image or <see cref="File"/>, white when neither) supplies all four
/// channels; each channel file then replaces one channel with its red (grey) value. That is how separate
/// AO/roughness/metallic maps become one ORM texture (one sample in the shader) and how an opacity map
/// becomes the base colour's alpha. Value equality makes it the cache key for decoded textures.
/// </summary>
public sealed record TextureSource
{
    /// <summary>Logical glTF image index, or −1.</summary>
    public int GltfImage { get; init; } = -1;

    /// <summary>Image file (absolute path) used as the base instead of a glTF image.</summary>
    public string? File { get; init; }
    public string? RedFile { get; init; }
    public string? GreenFile { get; init; }
    public string? BlueFile { get; init; }
    public string? AlphaFile { get; init; }

    /// <summary>DirectX-convention normal map (+Y down): the green channel is inverted on load.</summary>
    public bool FlipGreen { get; init; }

    public static TextureSource FromGltf(int image) => new() { GltfImage = image };

    public static TextureSource FromFile(string path) => new() { File = path };

    public override string ToString()
    {
        var parts = new List<string>();
        if (GltfImage >= 0) parts.Add($"glTF image {GltfImage}");
        if (File is not null) parts.Add(Path.GetFileName(File));
        if (RedFile is not null) parts.Add("R=" + Path.GetFileName(RedFile));
        if (GreenFile is not null) parts.Add("G=" + Path.GetFileName(GreenFile));
        if (BlueFile is not null) parts.Add("B=" + Path.GetFileName(BlueFile));
        if (AlphaFile is not null) parts.Add("A=" + Path.GetFileName(AlphaFile));
        if (FlipGreen) parts.Add("flip G");
        return string.Join(", ", parts);
    }
}

/// <summary>
/// KHR_texture_transform: uv' = T(offset) · R(rotation) · S(scale) · uv, with the extension's rotation
/// sense (counter-clockwise in UV space, i.e. clockwise on the image whose v points down).
/// </summary>
public readonly record struct UvTransform(Vector2 Offset, Vector2 Scale, float Rotation)
{
    public static UvTransform Identity => new(Vector2.Zero, Vector2.One, 0f);

    public bool IsIdentity => Offset == Vector2.Zero && Scale == Vector2.One && Rotation == 0f;

    /// <summary>The two rows of the 2×3 matrix: u' = dot(U, (u, v, 1)), v' = dot(V, (u, v, 1)).</summary>
    public (Vector3 U, Vector3 V) Rows()
    {
        float c = MathF.Cos(Rotation), s = MathF.Sin(Rotation);
        return (new Vector3(c * Scale.X, s * Scale.Y, Offset.X), new Vector3(-s * Scale.X, c * Scale.Y, Offset.Y));
    }

    public Vector2 Apply(Vector2 uv)
    {
        var (u, v) = Rows();
        return new Vector2(u.X * uv.X + u.Y * uv.Y + u.Z, v.X * uv.X + v.Y * uv.Y + v.Z);
    }
}

/// <summary>A texture slot of a material: which pixels, how they are sampled and with which UV set.</summary>
/// <param name="Source">Pixels (glTF image and/or package files).</param>
/// <param name="Kind">How the texels are encoded (decides colour space and mip filtering).</param>
/// <param name="TexCoord">UV set (0 = TEXCOORD_0, 1 = TEXCOORD_1), after any KHR_texture_transform override.</param>
/// <param name="WrapU">Horizontal wrap mode.</param>
/// <param name="WrapV">Vertical wrap mode.</param>
/// <param name="Nearest">True when the glTF sampler asks for nearest (unfiltered) magnification.</param>
/// <param name="Transform">UV transform applied before sampling.</param>
public readonly record struct TextureReference(TextureSource Source, TextureKind Kind, int TexCoord, TextureWrap WrapU, TextureWrap WrapV, bool Nearest, UvTransform Transform)
{
    /// <summary>A package texture: repeat wrap, filtered, given UV set and transform.</summary>
    public static TextureReference Package(TextureSource source, TextureKind kind, int texCoord, UvTransform transform) =>
        new(source, kind, texCoord, TextureWrap.Repeat, TextureWrap.Repeat, false, transform);
}

/// <summary>
/// The metallic-roughness material of a glTF primitive, independent of the GPU: factors in glTF units and
/// the texture slots by source. Kept free of MonoGame types so the extraction (and the package overrides,
/// <see cref="MaterialOverrides"/>) can be unit-tested and so the GPU upload (<see cref="GltfModelLoader"/>)
/// can share decoded images between materials.
/// </summary>
public sealed record MaterialDescription
{
    public required string Name { get; init; }

    /// <summary>Linear base colour factor (RGB) and opacity (A).</summary>
    public Vector4 BaseColorFactor { get; init; } = Vector4.One;
    public float MetallicFactor { get; init; } = 1f;
    public float RoughnessFactor { get; init; } = 1f;

    /// <summary>Linear emissive factor, already multiplied by <c>KHR_materials_emissive_strength</c>.</summary>
    public Vector3 EmissiveFactor { get; init; }
    public float NormalScale { get; init; } = 1f;
    public float OcclusionStrength { get; init; } = 1f;

    /// <summary>Clear-coat strength (KHR_materials_clearcoat, or the paint family default, see GltfMaterialReader).</summary>
    public float ClearCoatFactor { get; init; }

    /// <summary>Clear-coat perceptual roughness.</summary>
    public float ClearCoatRoughness { get; init; } = 0.03f;
    public MaterialAlphaMode AlphaMode { get; init; }
    public float AlphaCutoff { get; init; } = 0.5f;
    public bool DoubleSided { get; init; }

    public TextureReference? BaseColorTexture { get; init; }

    /// <summary>G = roughness, B = metallic (and R = occlusion when packed as ORM).</summary>
    public TextureReference? MetallicRoughnessTexture { get; init; }
    public TextureReference? NormalTexture { get; init; }

    /// <summary>R = ambient occlusion (often the same image as the metallic-roughness map: ORM packing).</summary>
    public TextureReference? OcclusionTexture { get; init; }
    public TextureReference? EmissiveTexture { get; init; }

    /// <summary>Height map (R, white = high) for parallax occlusion mapping; package overrides only.</summary>
    public TextureReference? HeightTexture { get; init; }

    /// <summary>Parallax depth in UV units (height 0 lies this far below height 1); 0 disables parallax.</summary>
    public float ParallaxScale { get; init; }

    /// <summary>Ray-march steps of the parallax search at normal incidence (more at grazing angles).</summary>
    public int ParallaxSteps { get; init; } = 12;

    /// <summary>The material glTF prescribes when a primitive has none.</summary>
    /// <summary>
    /// Light this material is the lens of (glTF material extras <c>wingsim_light</c>, e.g. <c>nav_left</c>,
    /// <c>beacon</c>): its emissive is then driven by the package's lights (lights.json) instead of being
    /// always on. Null for ordinary materials.
    /// </summary>
    public string? LightKey { get; init; }

    public static MaterialDescription Default { get; } = new() { Name = "default" };

    /// <summary>Every texture slot that is set, in a fixed order.</summary>
    public IEnumerable<TextureReference> Textures()
    {
        if (BaseColorTexture is { } a) yield return a;
        if (MetallicRoughnessTexture is { } b) yield return b;
        if (NormalTexture is { } c) yield return c;
        if (OcclusionTexture is { } d) yield return d;
        if (EmissiveTexture is { } e) yield return e;
        if (HeightTexture is { } f) yield return f;
    }
}

/// <summary>Extracts <see cref="MaterialDescription"/>s from SharpGLTF materials (glTF 2.0 metallic-roughness).</summary>
public static class GltfMaterialReader
{
    public static MaterialDescription Read(Material m)
    {
        var baseColor = m.FindChannel("BaseColor");
        var mr = m.FindChannel("MetallicRoughness");
        var normal = m.FindChannel("Normal");
        var occlusion = m.FindChannel("Occlusion");
        var emissive = m.FindChannel("Emissive");
        var coat = m.FindChannel("ClearCoat");
        var coatRoughness = m.FindChannel("ClearCoatRoughness");
        var (familyCoat, familyCoatRoughness) = PaintCoat(m);

        // SharpGLTF folds KHR_materials_emissive_strength into the "EmissiveStrength" factor (1 when absent).
        var emissiveColor = emissive?.Color ?? Vector4.Zero;
        float emissiveStrength = Factor(emissive, "EmissiveStrength", 1f);

        return new MaterialDescription
        {
            Name = m.Name ?? $"material{m.LogicalIndex}",
            BaseColorFactor = baseColor?.Color ?? Vector4.One,
            MetallicFactor = Factor(mr, "MetallicFactor", 1f),
            RoughnessFactor = Factor(mr, "RoughnessFactor", 1f),
            EmissiveFactor = new Vector3(emissiveColor.X, emissiveColor.Y, emissiveColor.Z) * emissiveStrength,
            NormalScale = Factor(normal, "NormalScale", 1f),
            OcclusionStrength = Factor(occlusion, "OcclusionStrength", 1f),
            ClearCoatFactor = coat is not null ? Factor(coat, "ClearCoatFactor", 0f) : familyCoat,
            ClearCoatRoughness = coatRoughness is not null ? Factor(coatRoughness, "RoughnessFactor", 0f) : familyCoatRoughness,
            AlphaMode = m.Alpha switch
            {
                AlphaMode.MASK => MaterialAlphaMode.Mask,
                AlphaMode.BLEND => MaterialAlphaMode.Blend,
                _ => MaterialAlphaMode.Opaque,
            },
            AlphaCutoff = m.AlphaCutoff,
            DoubleSided = m.DoubleSided,
            BaseColorTexture = Slot(baseColor, TextureKind.SrgbColor),
            MetallicRoughnessTexture = Slot(mr, TextureKind.Linear),
            NormalTexture = Slot(normal, TextureKind.Normal),
            OcclusionTexture = Slot(occlusion, TextureKind.Linear),
            EmissiveTexture = Slot(emissive, TextureKind.SrgbColor),
            LightKey = LightKeyOf(m),
        };
    }

    /// <summary>
    /// Clear coat of WingSim's paint families (glTF extras <c>wingsim_family</c>) when the asset has no
    /// KHR_materials_clearcoat: aircraft paint is a pigmented base under a polyurethane clear coat (or a
    /// glossy topcoat that behaves like one). Gloss liveries get a full, smooth coat; satin a half-strength,
    /// rougher one, which is also the default for unclassified exterior "paint" (often semi-gloss military
    /// finishes). Other families have none.
    /// </summary>
    public static (float Factor, float Roughness) PaintCoat(Material m)
    {
        string? family = m.Extras is System.Text.Json.Nodes.JsonObject extras
                         && extras.TryGetPropertyValue("wingsim_family", out var node)
                         && node is System.Text.Json.Nodes.JsonValue value
                         && value.TryGetValue(out string? f)
            ? f
            : null;
        return family switch
        {
            "paint_gloss" => (1f, 0.03f),
            "paint_satin" or "paint" => (0.5f, 0.15f),
            _ => (0f, 0.03f),
        };
    }

    /// <summary>The <c>wingsim_light</c> string of the material's glTF extras, if any.</summary>
    private static string? LightKeyOf(Material m) =>
        m.Extras is System.Text.Json.Nodes.JsonObject extras
        && extras.TryGetPropertyValue("wingsim_light", out var node)
        && node is System.Text.Json.Nodes.JsonValue value
        && value.TryGetValue(out string? key)
        && !string.IsNullOrWhiteSpace(key)
            ? key
            : null;

    private static TextureReference? Slot(MaterialChannel? channel, TextureKind kind)
    {
        if (channel is not { Texture: { } texture } c || texture.PrimaryImage is null)
            return null;
        var sampler = c.TextureSampler;
        var transform = UvTransform.Identity;
        int texCoord = c.TextureCoordinate;
        if (c.TextureTransform is { } t)
        {
            transform = new UvTransform(t.Offset, t.Scale, t.Rotation);
            texCoord = t.TextureCoordinateOverride ?? texCoord;
        }
        return new TextureReference(
            TextureSource.FromGltf(texture.PrimaryImage.LogicalIndex),
            kind,
            texCoord,
            ToWrap(sampler?.WrapS ?? TextureWrapMode.REPEAT),
            ToWrap(sampler?.WrapT ?? TextureWrapMode.REPEAT),
            sampler?.MagFilter == TextureInterpolationFilter.NEAREST,
            transform);
    }

    private static float Factor(MaterialChannel? channel, string name, float fallback)
    {
        if (channel is not { } c)
            return fallback;
        foreach (var p in c.Parameters)
        {
            if (p.Name == name)
                return c.GetFactor(name);
        }
        return fallback;
    }

    private static TextureWrap ToWrap(TextureWrapMode mode) => mode switch
    {
        TextureWrapMode.CLAMP_TO_EDGE => TextureWrap.ClampToEdge,
        TextureWrapMode.MIRRORED_REPEAT => TextureWrap.MirroredRepeat,
        _ => TextureWrap.Repeat,
    };
}
