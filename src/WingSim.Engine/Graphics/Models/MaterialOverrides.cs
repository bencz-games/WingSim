using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WingSim.Engine.Graphics.Models;

/// <summary>
/// <c>model/materials.json</c> of an aircraft package: per glTF material, loose texture files and factor
/// overrides, so modders can retexture a model without re-exporting the .glb (the MSFS workflow). Format
/// in docs/AIRCRAFT_PACKAGES.md.
/// </summary>
public sealed class MaterialOverridesDocument
{
    /// <summary>glTF material name → override.</summary>
    public Dictionary<string, MaterialOverride> Materials { get; set; } = [];
}

/// <summary>One material's overrides. Paths are relative to the materials.json directory.</summary>
public sealed class MaterialOverride
{
    /// <summary>
    /// Folder plus base name (e.g. <c>textures/fuselage</c>): every <c>fuselage_&lt;suffix&gt;.png|jpg</c> in
    /// that folder fills the slot its suffix names (see <see cref="MaterialOverrides.SlotForSuffix"/>).
    /// </summary>
    public string? Textures { get; set; }

    // Explicit files per slot (win over the suffix-resolved ones).
    public string? BaseColor { get; set; }
    public string? Normal { get; set; }

    /// <summary>
    /// <c>opengl</c> (default, +Y up) or <c>directx</c> (+Y down: green is flipped) for <see cref="Normal"/>, or for
    /// the glTF's embedded normal map when no loose one is given.
    /// </summary>
    public string? NormalConvention { get; set; }
    public string? Roughness { get; set; }
    public string? Metallic { get; set; }
    public string? Occlusion { get; set; }

    /// <summary>Packed occlusion (R), roughness (G), metallic (B).</summary>
    public string? Orm { get; set; }
    public string? Emissive { get; set; }
    public string? Height { get; set; }
    public string? Opacity { get; set; }

    /// <summary>UV set of the override textures (default 0).</summary>
    public int? TexCoord { get; set; }
    public TransformDocument? Transform { get; set; }

    public float[]? BaseColorFactor { get; set; }
    public float? MetallicFactor { get; set; }
    public float? RoughnessFactor { get; set; }
    public float[]? EmissiveFactor { get; set; }
    public float? EmissiveStrength { get; set; }
    public float? NormalScale { get; set; }
    public float? OcclusionStrength { get; set; }

    /// <summary><c>OPAQUE</c>, <c>MASK</c> or <c>BLEND</c>.</summary>
    public string? AlphaMode { get; set; }
    public float? AlphaCutoff { get; set; }
    public bool? DoubleSided { get; set; }
    public ParallaxDocument? Parallax { get; set; }
}

/// <summary>KHR_texture_transform for the override textures (rotation in degrees).</summary>
public sealed class TransformDocument
{
    public float[]? Offset { get; set; }
    public float[]? Scale { get; set; }
    public float Rotation { get; set; }
}

/// <summary>Parallax occlusion mapping, enabled only when a height map is present.</summary>
public sealed class ParallaxDocument
{
    /// <summary>Depth of the relief in UV units.</summary>
    public float Scale { get; set; } = 0.01f;
    public int Steps { get; set; } = 12;
}

/// <summary>Texture slots a loose file can fill.</summary>
public enum OverrideSlot
{
    BaseColor,
    Normal,
    NormalDirectX,
    Roughness,
    Metallic,
    Occlusion,
    Orm,
    Emissive,
    Height,
    Opacity,
}

/// <summary>Loads <see cref="MaterialOverridesDocument"/>s and applies them to glTF materials.</summary>
public static class MaterialOverrides
{
    /// <summary>File name looked up next to the model.</summary>
    public const string FileName = "materials.json";

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg"];

    /// <summary>Reads <c>materials.json</c> next to <paramref name="modelPath"/>; null when there is none.</summary>
    public static MaterialOverridesDocument? LoadFor(string modelPath)
    {
        var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(modelPath))!, FileName);
        if (!System.IO.File.Exists(path))
            return null;
        using var stream = System.IO.File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, MaterialOverridesJsonContext.Default.MaterialOverridesDocument)
               ?? throw new InvalidDataException($"{path}: empty document.");
    }

    /// <summary>The slot a file-name suffix (text after the last <c>_</c>, without extension) names, case-insensitive.</summary>
    public static OverrideSlot? SlotForSuffix(string suffix) => suffix.ToLowerInvariant() switch
    {
        "albedo" or "basecolor" or "color" or "diff" => OverrideSlot.BaseColor,
        "n" or "normal" or "normalgl" => OverrideSlot.Normal,
        "normaldx" => OverrideSlot.NormalDirectX,
        "r" or "rough" or "roughness" => OverrideSlot.Roughness,
        "m" or "metal" or "metallic" => OverrideSlot.Metallic,
        "ao" or "occlusion" => OverrideSlot.Occlusion,
        "orm" or "arm" => OverrideSlot.Orm,
        "e" or "emissive" => OverrideSlot.Emissive,
        "h" or "height" or "disp" or "displacement" => OverrideSlot.Height,
        "opacity" or "alpha" => OverrideSlot.Opacity,
        _ => null,
    };

    /// <summary>
    /// Finds <c>&lt;base&gt;_&lt;suffix&gt;.png|jpg|jpeg</c> files for <paramref name="folderAndBase"/>
    /// (e.g. <c>textures/fuselage</c>, relative to <paramref name="directory"/>). When two files name the
    /// same slot the first in ordinal order wins and the other is reported through <paramref name="warn"/>.
    /// </summary>
    public static Dictionary<OverrideSlot, string> Resolve(string directory, string folderAndBase, Action<string>? warn = null)
    {
        var result = new Dictionary<OverrideSlot, string>();
        var full = Path.GetFullPath(Path.Combine(directory, folderAndBase));
        var folder = Path.GetDirectoryName(full)!;
        var prefix = Path.GetFileName(full) + "_";
        if (!Directory.Exists(folder))
        {
            warn?.Invoke($"texture folder '{folder}' does not exist");
            return result;
        }
        var files = Directory.GetFiles(folder);
        Array.Sort(files, StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (!ImageExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
                continue;
            var name = Path.GetFileNameWithoutExtension(file);
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            if (SlotForSuffix(name[prefix.Length..]) is not { } slot)
                continue;
            if (!result.TryAdd(slot, file))
                warn?.Invoke($"'{Path.GetFileName(file)}' ignored: '{Path.GetFileName(result[slot])}' already fills {slot}");
        }
        return result;
    }

    /// <summary>
    /// Applies an override to a glTF material. A loose texture defines its slot's value: the matching glTF
    /// factor resets to 1 (as exporters write it for textured slots) unless the override sets the factor.
    /// Separate occlusion / roughness / metallic maps replace the R / G / B channels of the metallic-roughness
    /// texture (glTF image or <c>_orm</c> file), which then also serves as the occlusion texture; an
    /// opacity map replaces the base colour's alpha (and turns an opaque material into MASK).
    /// </summary>
    public static MaterialDescription Apply(MaterialDescription d, MaterialOverride o, string directory, Action<string>? warn = null)
    {
        var files = o.Textures is { } baseName ? Resolve(directory, baseName, warn) : [];
        void Explicit(OverrideSlot slot, string? path)
        {
            if (path is null)
                return;
            var full = Path.GetFullPath(Path.Combine(directory, path));
            if (!System.IO.File.Exists(full))
                warn?.Invoke($"'{path}' does not exist");
            files[slot] = full;
        }
        Explicit(OverrideSlot.BaseColor, o.BaseColor);
        if (o.Normal is not null)
        {
            files.Remove(OverrideSlot.Normal);
            files.Remove(OverrideSlot.NormalDirectX);
            bool dx = string.Equals(o.NormalConvention, "directx", StringComparison.OrdinalIgnoreCase);
            Explicit(dx ? OverrideSlot.NormalDirectX : OverrideSlot.Normal, o.Normal);
        }
        Explicit(OverrideSlot.Roughness, o.Roughness);
        Explicit(OverrideSlot.Metallic, o.Metallic);
        Explicit(OverrideSlot.Occlusion, o.Occlusion);
        Explicit(OverrideSlot.Orm, o.Orm);
        Explicit(OverrideSlot.Emissive, o.Emissive);
        Explicit(OverrideSlot.Height, o.Height);
        Explicit(OverrideSlot.Opacity, o.Opacity);

        int texCoord = Math.Clamp(o.TexCoord ?? 0, 0, 1);
        var transform = o.Transform is { } t
            ? new UvTransform(Vec2(t.Offset, Vector2.Zero), Vec2(t.Scale, Vector2.One), t.Rotation * MathF.PI / 180f)
            : UvTransform.Identity;
        TextureReference Package(TextureSource source, TextureKind kind) => TextureReference.Package(source, kind, texCoord, transform);
        string? File(OverrideSlot slot) => files.TryGetValue(slot, out var f) ? f : null;

        var r = d;

        // Base colour (+ opacity in alpha).
        string? albedo = File(OverrideSlot.BaseColor), opacity = File(OverrideSlot.Opacity);
        if (albedo is not null || opacity is not null)
        {
            var source = albedo is not null
                ? TextureSource.FromFile(albedo)
                : d.BaseColorTexture?.Source ?? new TextureSource();
            source = source with { AlphaFile = opacity };
            var factor = d.BaseColorFactor;
            if (albedo is not null) factor = new Vector4(1, 1, 1, factor.W);
            if (opacity is not null) factor.W = 1;
            r = r with
            {
                BaseColorTexture = albedo is null && d.BaseColorTexture is { } gltf ? gltf with { Source = source } : Package(source, TextureKind.SrgbColor),
                BaseColorFactor = factor,
                AlphaMode = opacity is not null && d.AlphaMode == MaterialAlphaMode.Opaque ? MaterialAlphaMode.Mask : d.AlphaMode,
            };
        }

        // Occlusion-roughness-metallic, packed into one texture.
        string? orm = File(OverrideSlot.Orm), rough = File(OverrideSlot.Roughness), metal = File(OverrideSlot.Metallic), ao = File(OverrideSlot.Occlusion);
        if (orm is not null || rough is not null || metal is not null || ao is not null)
        {
            var baseSource = orm is not null ? TextureSource.FromFile(orm) : d.MetallicRoughnessTexture?.Source ?? new TextureSource();
            var source = baseSource with
            {
                RedFile = ao ?? baseSource.RedFile,
                GreenFile = rough ?? baseSource.GreenFile,
                BlueFile = metal ?? baseSource.BlueFile,
            };
            var packed = orm is null && d.MetallicRoughnessTexture is { } gltfMr ? gltfMr with { Source = source } : Package(source, TextureKind.Linear);
            r = r with
            {
                MetallicRoughnessTexture = packed,
                MetallicFactor = orm is not null || metal is not null ? 1f : d.MetallicFactor,
                RoughnessFactor = orm is not null || rough is not null ? 1f : d.RoughnessFactor,
                OcclusionTexture = orm is not null || ao is not null ? packed : d.OcclusionTexture,
            };
        }

        if (File(OverrideSlot.Normal) is { } n)
            r = r with { NormalTexture = Package(TextureSource.FromFile(n), TextureKind.Normal), NormalScale = 1f };
        else if (File(OverrideSlot.NormalDirectX) is { } ndx)
            r = r with { NormalTexture = Package(TextureSource.FromFile(ndx) with { FlipGreen = true }, TextureKind.Normal), NormalScale = 1f };
        else if (o.NormalConvention is not null && d.NormalTexture is { } embedded)
        {
            // No loose normal map: the convention applies to the glTF's own (fixes assets whose normal map
            // and tangent handedness disagree).
            bool dx = string.Equals(o.NormalConvention, "directx", StringComparison.OrdinalIgnoreCase);
            r = r with { NormalTexture = embedded with { Source = embedded.Source with { FlipGreen = dx } } };
        }

        if (File(OverrideSlot.Emissive) is { } e)
            r = r with { EmissiveTexture = Package(TextureSource.FromFile(e), TextureKind.SrgbColor), EmissiveFactor = Vector3.One };

        if (File(OverrideSlot.Height) is { } h)
            r = r with { HeightTexture = Package(TextureSource.FromFile(h), TextureKind.Linear) };

        // Factor overrides last: they multiply whatever texture fills the slot.
        if (o.BaseColorFactor is { Length: >= 3 } bc)
            r = r with { BaseColorFactor = new Vector4(bc[0], bc[1], bc[2], bc.Length > 3 ? bc[3] : 1f) };
        if (o.MetallicFactor is { } mf) r = r with { MetallicFactor = mf };
        if (o.RoughnessFactor is { } rf) r = r with { RoughnessFactor = rf };
        if (o.EmissiveFactor is { Length: >= 3 } ef) r = r with { EmissiveFactor = new Vector3(ef[0], ef[1], ef[2]) };
        if (o.EmissiveStrength is { } es) r = r with { EmissiveFactor = r.EmissiveFactor * es };
        if (o.NormalScale is { } ns) r = r with { NormalScale = ns };
        if (o.OcclusionStrength is { } os) r = r with { OcclusionStrength = os };
        if (o.AlphaCutoff is { } ac) r = r with { AlphaCutoff = ac };
        if (o.DoubleSided is { } ds) r = r with { DoubleSided = ds };
        if (o.AlphaMode is { } am)
        {
            r = r with
            {
                AlphaMode = am.ToUpperInvariant() switch
                {
                    "MASK" => MaterialAlphaMode.Mask,
                    "BLEND" => MaterialAlphaMode.Blend,
                    "OPAQUE" => MaterialAlphaMode.Opaque,
                    _ => throw new InvalidDataException($"material '{d.Name}': unknown alphaMode '{am}'"),
                },
            };
        }
        if (o.Parallax is { } p)
        {
            if (r.HeightTexture is null)
                warn?.Invoke($"material '{d.Name}': parallax without a height map is ignored");
            else
                r = r with { ParallaxScale = p.Scale, ParallaxSteps = Math.Clamp(p.Steps, 2, 64) };
        }
        return r;
    }

    private static Vector2 Vec2(float[]? v, Vector2 fallback) => v is { Length: >= 2 } ? new Vector2(v[0], v[1]) : fallback;
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(MaterialOverridesDocument))]
internal sealed partial class MaterialOverridesJsonContext : JsonSerializerContext;
