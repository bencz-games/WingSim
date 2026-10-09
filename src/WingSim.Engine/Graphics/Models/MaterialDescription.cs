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

    /// <summary>Linear data (metallic-roughness, occlusion).</summary>
    Linear,

    /// <summary>Tangent-space normal map (RGB = XYZ·0.5+0.5).</summary>
    Normal,
}

/// <summary>glTF wrap modes (sampler <c>wrapS</c>/<c>wrapT</c>).</summary>
public enum TextureWrap
{
    Repeat,
    ClampToEdge,
    MirroredRepeat,
}

/// <summary>A texture slot of a material: which image, how it is sampled and with which UV set.</summary>
/// <param name="Image">Logical image index in the glTF file.</param>
/// <param name="Kind">How the texels are encoded (decides colour space and mip filtering).</param>
/// <param name="TexCoord">UV set (0 = TEXCOORD_0, 1 = TEXCOORD_1).</param>
/// <param name="WrapU">Horizontal wrap mode.</param>
/// <param name="WrapV">Vertical wrap mode.</param>
/// <param name="Nearest">True when the glTF sampler asks for nearest (unfiltered) magnification.</param>
public readonly record struct TextureReference(int Image, TextureKind Kind, int TexCoord, TextureWrap WrapU, TextureWrap WrapV, bool Nearest);

/// <summary>
/// The metallic-roughness material of a glTF primitive, independent of the GPU: factors in glTF units and
/// the texture slots by image index. Kept free of MonoGame types so the extraction can be unit-tested and
/// so the GPU upload (<see cref="GltfModelLoader"/>) can share decoded images between materials.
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
    public MaterialAlphaMode AlphaMode { get; init; }
    public float AlphaCutoff { get; init; } = 0.5f;
    public bool DoubleSided { get; init; }

    public TextureReference? BaseColorTexture { get; init; }

    /// <summary>G = roughness, B = metallic.</summary>
    public TextureReference? MetallicRoughnessTexture { get; init; }
    public TextureReference? NormalTexture { get; init; }

    /// <summary>R = ambient occlusion (often the same image as the metallic-roughness map: ORM packing).</summary>
    public TextureReference? OcclusionTexture { get; init; }
    public TextureReference? EmissiveTexture { get; init; }

    /// <summary>True when a slot uses <c>KHR_texture_transform</c>, which the renderer does not apply yet.</summary>
    public bool HasTextureTransform { get; init; }

    /// <summary>The material glTF prescribes when a primitive has none.</summary>
    public static MaterialDescription Default { get; } = new() { Name = "default" };

    /// <summary>Every texture slot that is set, in a fixed order.</summary>
    public IEnumerable<TextureReference> Textures()
    {
        if (BaseColorTexture is { } a) yield return a;
        if (MetallicRoughnessTexture is { } b) yield return b;
        if (NormalTexture is { } c) yield return c;
        if (OcclusionTexture is { } d) yield return d;
        if (EmissiveTexture is { } e) yield return e;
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

        // SharpGLTF folds KHR_materials_emissive_strength into the "EmissiveStrength" factor (1 when absent).
        var emissiveColor = emissive?.Color ?? Vector4.Zero;
        float emissiveStrength = emissive is { } e && HasParameter(e, "EmissiveStrength") ? e.GetFactor("EmissiveStrength") : 1f;

        bool transform = false;
        TextureReference? Slot(MaterialChannel? channel, TextureKind kind)
        {
            if (channel is not { Texture: { } texture } c || texture.PrimaryImage is null)
                return null;
            transform |= c.TextureTransform is not null;
            var sampler = c.TextureSampler;
            return new TextureReference(
                texture.PrimaryImage.LogicalIndex,
                kind,
                c.TextureCoordinate,
                ToWrap(sampler?.WrapS ?? TextureWrapMode.REPEAT),
                ToWrap(sampler?.WrapT ?? TextureWrapMode.REPEAT),
                sampler?.MagFilter == TextureInterpolationFilter.NEAREST);
        }

        return new MaterialDescription
        {
            Name = m.Name ?? $"material{m.LogicalIndex}",
            BaseColorFactor = baseColor?.Color ?? Vector4.One,
            MetallicFactor = mr is { } mrc && HasParameter(mrc, "MetallicFactor") ? mrc.GetFactor("MetallicFactor") : 1f,
            RoughnessFactor = mr is { } mrr && HasParameter(mrr, "RoughnessFactor") ? mrr.GetFactor("RoughnessFactor") : 1f,
            EmissiveFactor = new Vector3(emissiveColor.X, emissiveColor.Y, emissiveColor.Z) * emissiveStrength,
            NormalScale = normal is { } n && HasParameter(n, "NormalScale") ? n.GetFactor("NormalScale") : 1f,
            OcclusionStrength = occlusion is { } o && HasParameter(o, "OcclusionStrength") ? o.GetFactor("OcclusionStrength") : 1f,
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
            HasTextureTransform = transform,
        };
    }

    private static bool HasParameter(MaterialChannel channel, string name)
    {
        foreach (var p in channel.Parameters)
        {
            if (p.Name == name)
                return true;
        }
        return false;
    }

    private static TextureWrap ToWrap(TextureWrapMode mode) => mode switch
    {
        TextureWrapMode.CLAMP_TO_EDGE => TextureWrap.ClampToEdge,
        TextureWrapMode.MIRRORED_REPEAT => TextureWrap.MirroredRepeat,
        _ => TextureWrap.Repeat,
    };
}
