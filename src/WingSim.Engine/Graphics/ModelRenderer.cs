using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Models;

namespace WingSim.Engine.Graphics;

/// <summary>Which output the opaque draw calls of <see cref="ModelRenderer"/> produce.</summary>
public enum ModelPass
{
    /// <summary>Lit HDR colour + linear depth (the scene).</summary>
    Shaded,

    /// <summary>Half-resolution view depth + normal for GTAO (Lighting.fxh, MakePrepassOutput).</summary>
    DepthPrepass,
}

/// <summary>
/// Draws posed models with <c>Model.fx</c> into the HDR scene: opaque primitives (colour + linear depth
/// targets bound), premultiplied glass (depth read, linear depth preserved), and for the lighting passes
/// the sun shadow casters and the AO depth pre-pass (<see cref="Pass"/>). Effect parameters are cached once; models draw from their material-sorted draw lists so consecutive
/// primitives share textures and states, and nothing is allocated per frame.
/// </summary>
public sealed class ModelRenderer : IDisposable
{
    private const int MaxBones = 32;

    /// <summary>Sampler registers of the material textures (Material.fxh: s0..s5).</summary>
    private const int MaterialSamplerSlots = 6;

    /// <summary>Premultiplied "over": the glass reflection is not attenuated by its own coverage.</summary>
    private static readonly BlendState GlassBlend = KeepLinearDepth(new BlendState
    {
        Name = "Glass",
        IndependentBlendEnable = true,
        ColorSourceBlend = Blend.One,
        ColorDestinationBlend = Blend.InverseSourceAlpha,
        AlphaSourceBlend = Blend.One,
        AlphaDestinationBlend = Blend.InverseSourceAlpha,
    });

    /// <summary>
    /// Glass is depth-tested, so it draws with the colour + linear-depth MRT still bound (on DesktopGL,
    /// rebinding the colour target alone loses the depth test against the opaque pass). Its pixel shader
    /// only writes COLOR0; target 1 blends Zero/One so the linear depth is left untouched (GL has no
    /// per-target write mask in MonoGame).
    /// </summary>
    private static BlendState KeepLinearDepth(BlendState state)
    {
        state[1].ColorSourceBlend = state[1].AlphaSourceBlend = Blend.Zero;
        state[1].ColorDestinationBlend = state[1].AlphaDestinationBlend = Blend.One;
        return state;
    }

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly EffectParameter? _iblMap, _iblParams;
    private Lighting.LightingState? _lighting;
    private readonly EffectTechnique _flat, _static, _skinned, _glassStatic, _glassSkinned;
    private readonly EffectTechnique _casterStatic, _casterSkinned, _prepassFlat, _prepassStatic, _prepassSkinned;
    private readonly EffectTechnique _motionStatic, _motionSkinned;
    private readonly EffectParameter? _prevWorld, _prevViewProj, _motionBones, _clipJitter, _motionSceneDepth;
    private readonly Vector4[] _motionBoneColumns = new Vector4[MaxBones * 3 * 2];
    private readonly EffectParameter? _shadowViewProj;
    private readonly EffectParameter? _world, _viewProj, _bones;
    private readonly Matrix[] _palette = new Matrix[MaxBones];
    // SM 6.0 library (Vulkan): the motion pass reads Bones and PreviousBones (two palettes, no column packing), and the
    // UV transforms are two arrays; the DesktopGL shader has MotionBones and numbered UvU0…/UvV0…. Each build finds its form.
    private readonly EffectParameter? _previousBones, _uvU, _uvV;
    private readonly Matrix[] _previousPalette = new Matrix[MaxBones];
    // Written whole after the six slots are bound: MonoGame uploads an array parameter only when the array itself is
    // set (EffectParameter.Elements[i].SetValue leaves the parent's state key untouched, so the cbuffer never sees it).
    private readonly Vector4[] _uvUValues = new Vector4[MaterialSamplerSlots], _uvVValues = new Vector4[MaterialSamplerSlots];

    // ---- Material inputs (Material.fxh) ----
    private readonly EffectParameter? _baseColor, _metallic, _roughness, _emissive, _normalScale, _occlusionStrength;
    private readonly EffectParameter? _alphaCutoff, _doubleSided, _occlusionInMr, _parallax, _clearCoat;
    private readonly EffectParameter? _baseColorMap, _metallicRoughnessMap, _normalMap, _occlusionMap, _emissiveMap, _heightMap;
    private readonly EffectParameter?[] _uvRowU = new EffectParameter?[MaterialSamplerSlots], _uvRowV = new EffectParameter?[MaterialSamplerSlots];
    private readonly Texture2D _white, _flatNormal;
    private readonly SamplerState[] _samplers = new SamplerState[MaterialSamplerSlots];
    private ModelMaterial? _material;
    private bool _emissiveAdded; // the Emissive parameter holds a lens glow, not _material's own value

    public ModelRenderer(GraphicsDevice device, Effect modelEffect)
    {
        _device = device;
        _effect = modelEffect;
        _uniforms = new SceneUniforms(modelEffect);
        _iblMap = modelEffect.Parameters["IblSpecularMap"];
        _iblParams = modelEffect.Parameters["IblParams"];
        _flat = modelEffect.Techniques["Flat"];
        _static = modelEffect.Techniques["Static"];
        _skinned = modelEffect.Techniques["Skinned"];
        _glassStatic = modelEffect.Techniques["GlassStatic"];
        _glassSkinned = modelEffect.Techniques["GlassSkinned"];
        _casterStatic = modelEffect.Techniques["ShadowCasterStatic"];
        _casterSkinned = modelEffect.Techniques["ShadowCasterSkinned"];
        _prepassFlat = modelEffect.Techniques["PrepassFlat"];
        _prepassStatic = modelEffect.Techniques["PrepassStatic"];
        _prepassSkinned = modelEffect.Techniques["PrepassSkinned"];
        _motionStatic = modelEffect.Techniques["MotionStatic"];
        _motionSkinned = modelEffect.Techniques["MotionSkinned"];
        var p = modelEffect.Parameters;
        _shadowViewProj = p["ShadowViewProj"];
        _world = p["World"];
        _viewProj = p["ViewProj"];
        _bones = p["Bones"];
        _prevWorld = p["PrevWorld"];
        _prevViewProj = p["PrevViewProj"];
        _motionBones = p["MotionBones"];
        _clipJitter = p["ClipJitter"];
        _motionSceneDepth = p["MotionSceneDepth"];
        _baseColor = p["BaseColor"];
        _metallic = p["Metallic"];
        _roughness = p["Roughness"];
        _emissive = p["Emissive"];
        _normalScale = p["NormalScale"];
        _occlusionStrength = p["OcclusionStrength"];
        _alphaCutoff = p["AlphaCutoff"];
        _doubleSided = p["DoubleSided"];
        _occlusionInMr = p["OcclusionInMr"];
        _parallax = p["Parallax"];
        _clearCoat = p["ClearCoat"];
        _heightMap = p["HeightMap"];
        for (int slot = 0; slot < MaterialSamplerSlots; slot++)
        {
            _uvRowU[slot] = p["UvU" + slot];
            _uvRowV[slot] = p["UvV" + slot];
        }
        _previousBones = p["PreviousBones"];
        _uvU = p["UvU"];
        _uvV = p["UvV"];
        _baseColorMap = p["BaseColorMap"];
        _metallicRoughnessMap = p["MetallicRoughnessMap"];
        _normalMap = p["NormalMap"];
        _occlusionMap = p["OcclusionMap"];
        _emissiveMap = p["EmissiveMap"];

        // Neutral 1×1 textures for empty slots: white (factors pass through) and a flat normal whose
        // alpha (normal variance) is zero.
        _white = new Texture2D(device, 1, 1, false, SurfaceFormat.Color) { Name = "Material white" };
        _white.SetData([Color.White]);
        _flatNormal = new Texture2D(device, 1, 1, false, SurfaceFormat.Color) { Name = "Material flat normal" };
        _flatNormal.SetData([new Color(128, 128, 255, 0)]);
        // Depth-only passes can draw before any material was bound (shadow maps come first in the frame).
        Array.Fill(_samplers, MaterialSamplers.Default);
    }

    public void Dispose()
    {
        _white.Dispose();
        _flatNormal.Dispose();
    }

    /// <summary>
    /// Output of <see cref="DrawOpaque"/> and <see cref="DrawPrimitive"/>: the lit scene, or the AO depth
    /// pre-pass (so a scene can run its ordinary opaque draw list for both).
    /// </summary>
    public ModelPass Pass { get; set; } = ModelPass.Shaded;

    /// <summary>Uploads per-frame constants (camera, lights, sky tables, exposure, shadows, IBL, AO).</summary>
    public void BeginFrame(RenderContext ctx)
    {
        _viewProj?.SetValue(ctx.ViewProjection);
        _uniforms.Apply(ctx);
        _lighting = ctx.Lighting;
        _material = null; // other effects may have rebound textures and samplers since the last frame
    }

    /// <summary>
    /// The aircraft (a <see cref="ModelInstance"/>, whose bounding sphere the IBL probe is centred on) reflects the
    /// specular atlas with the night's local light layer (<see cref="Lighting.LightingState.IblSpecularLocal"/>); buildings and
    /// furniture keep the sky-only atlas, for the probe is not where they are.
    /// </summary>
    private void UseLocalEnvironment(bool local)
    {
        if (_lighting is not { IblSpecularLocal: { } localAtlas } state)
            return;
        _iblMap?.SetValue(local ? localAtlas : state.IblSpecular);
        _iblParams?.SetValue(local ? state.IblParamsLocal : state.IblParams);
    }

    /// <summary>Opaque and alpha-tested primitives of <paramref name="instance"/> (model → camera-relative render space).</summary>
    public void DrawOpaque(ModelInstance instance, Matrix modelToRender)
    {
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        UseLocalEnvironment(true);
        DrawList(instance, instance.Data.OpaqueDraws, modelToRender, transparent: false);
        UseLocalEnvironment(false);
    }

    /// <summary>Glass and other blended primitives, premultiplied, depth-tested without writes.</summary>
    public void DrawTransparent(ModelInstance instance, Matrix modelToRender)
    {
        _device.BlendState = GlassBlend;
        _device.DepthStencilState = DepthStencilState.DepthRead;
        UseLocalEnvironment(true);
        DrawList(instance, instance.Data.TransparentDraws, modelToRender, transparent: true);
        UseLocalEnvironment(false);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }

    /// <summary>
    /// Opaque primitives into a sun shadow map: light-space depth through <paramref name="lightViewProjection"/>
    /// (camera-relative render space → light clip). Both faces are rasterised: thin parts (winglets,
    /// flaps, gear doors) are often single sheets, and the normal-offset bias handles the acne. Blended
    /// primitives cast no shadow; alpha-tested ones cast their cut-out.
    /// </summary>
    public void DrawShadowCaster(ModelInstance instance, Matrix modelToRender, Matrix lightViewProjection)
    {
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = RasterizerState.CullNone;
        _shadowViewProj?.SetValue(lightViewProjection);
        BeginDepthOnly();
        var data = instance.Data;
        var world = instance.World;
        var draws = data.OpaqueDraws;
        int uploadedSkin = -1;
        for (int k = 0; k < draws.Length; k++)
        {
            var (n, prim) = draws[k];
            var node = data.Nodes[n];
            bool skinned = node.Skin >= 0;
            if (skinned)
            {
                if (node.Skin != uploadedSkin)
                {
                    UploadPalette(instance, node.Skin);
                    uploadedSkin = node.Skin;
                }
                _world?.SetValue(modelToRender);
            }
            else
            {
                _world?.SetValue(world[n] * modelToRender);
            }
            SetDepthOnlyMaterial(data.Materials[prim.Material]);
            _effect.CurrentTechnique = prim.Skinned && skinned ? _casterSkinned : _casterStatic;
            Draw(prim.Vertices, prim.Indices, prim.PrimitiveCount);
        }
    }

    /// <summary>
    /// Screen motion of <paramref name="instance"/> for TAA (opaque and glass primitives), with the motion
    /// target bound (<see cref="Post.HdrTargets.BeginMotionVectors"/>); fragments behind
    /// <paramref name="sceneDepth"/> (the scene's linear depth) are rejected. <paramref name="previousModelToRender"/>
    /// is last frame's model → camera-relative transform, relative to last frame's camera; together with
    /// <see cref="ModelInstance.PreviousWorld"/>, the previous skin palettes and
    /// <see cref="RenderContext.PreviousViewProjection"/> it gives each vertex's previous clip position.
    /// </summary>
    public void DrawMotionVectors(ModelInstance instance, Matrix modelToRender, Matrix previousModelToRender, RenderContext ctx, Texture2D sceneDepth)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(ctx);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _prevViewProj?.SetValue(ctx.PreviousViewProjection);
        _clipJitter?.SetValue(ctx.Jitter);
        _motionSceneDepth?.SetValue(sceneDepth);
        BeginDepthOnly();
        DrawMotionList(instance, instance.Data.OpaqueDraws, modelToRender, previousModelToRender, transparent: false);
        DrawMotionList(instance, instance.Data.TransparentDraws, modelToRender, previousModelToRender, transparent: true);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }

    private void DrawMotionList(ModelInstance instance, ModelDrawItem[] draws, Matrix modelToRender, Matrix previousModelToRender, bool transparent)
    {
        var data = instance.Data;
        var world = instance.World;
        var previousWorld = instance.PreviousWorld;
        int uploadedSkin = -1;
        int cullNone = -1;
        for (int k = 0; k < draws.Length; k++)
        {
            var (n, prim) = draws[k];
            var node = data.Nodes[n];
            bool skinned = node.Skin >= 0;
            if (skinned)
            {
                if (node.Skin != uploadedSkin)
                {
                    UploadMotionPalettes(instance, node.Skin);
                    uploadedSkin = node.Skin;
                }
                _world?.SetValue(modelToRender);
                _prevWorld?.SetValue(previousModelToRender);
            }
            else
            {
                _world?.SetValue(world[n] * modelToRender);
                _prevWorld?.SetValue(previousWorld[n] * previousModelToRender);
            }
            var material = data.Materials[prim.Material];
            SetDepthOnlyMaterial(material);
            int wantCullNone = transparent || material.DoubleSided ? 1 : 0;
            if (cullNone != wantCullNone)
            {
                _device.RasterizerState = wantCullNone == 1 ? RasterizerState.CullNone : RasterizerState.CullClockwise;
                cullNone = wantCullNone;
            }
            _effect.CurrentTechnique = prim.Skinned && skinned ? _motionSkinned : _motionStatic;
            Draw(prim.Vertices, prim.Indices, prim.PrimitiveCount);
        }
    }

    /// <summary>
    /// This frame's and the previous frame's skin palettes as three columns per bone (affine matrices),
    /// in one array (Model.fx, MotionBones): fits the vs_3_0 constant budget with a single relatively
    /// addressed array.
    /// </summary>
    private void UploadMotionPalettes(ModelInstance instance, int skin)
    {
        PackColumns(instance.SkinPalette(skin), 0);
        PackColumns(instance.PreviousSkinPalette(skin), MaxBones * 3);
        _motionBones?.SetValue(_motionBoneColumns);
        if (_previousBones is not null)
        {
            UploadPalette(instance, skin);
            var previous = instance.PreviousSkinPalette(skin);
            previous[..Math.Min(previous.Length, MaxBones)].CopyTo(_previousPalette);
            _previousBones.SetValue(_previousPalette);
        }
    }

    private void PackColumns(ReadOnlySpan<Matrix> palette, int first)
    {
        int count = Math.Min(palette.Length, MaxBones);
        for (int j = 0; j < count; j++)
        {
            ref readonly var m = ref palette[j];
            _motionBoneColumns[first + 3 * j] = new Vector4(m.M11, m.M21, m.M31, m.M41);
            _motionBoneColumns[first + 3 * j + 1] = new Vector4(m.M12, m.M22, m.M32, m.M42);
            _motionBoneColumns[first + 3 * j + 2] = new Vector4(m.M13, m.M23, m.M33, m.M43);
        }
    }

    /// <summary>
    /// Draws a single opaque, untextured primitive set (ground, debug meshes: <see cref="VertexPositionNormalPacked"/>)
    /// with an explicit material.
    /// </summary>
    public void DrawPrimitive(VertexBuffer vertices, IndexBuffer indices, int primitiveCount, Matrix world, ModelMaterial material)
    {
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = RasterizerState.CullNone;
        _effect.CurrentTechnique = Pass == ModelPass.DepthPrepass ? _prepassFlat : _flat;
        _world?.SetValue(world);
        if (!ReferenceEquals(material, _material))
            SetMaterial(material);
        Draw(vertices, indices, primitiveCount);
    }

    /// <summary>
    /// Draws an opaque, textured primitive set built at run time (<see cref="VertexModel"/>: airport buildings) with
    /// an explicit material, through the Static technique (or its depth pre-pass).
    /// </summary>
    public void DrawPrimitiveTextured(VertexBuffer vertices, IndexBuffer indices, int primitiveCount, Matrix world, ModelMaterial material) =>
        DrawPrimitiveTextured(vertices, indices, 0, primitiveCount, world, material);

    /// <summary>
    /// <see cref="DrawPrimitiveTextured(VertexBuffer, IndexBuffer, int, Matrix, ModelMaterial)"/> of a range of the
    /// index buffer (batched airport furniture draws only the cells in view).
    /// </summary>
    public void DrawPrimitiveTextured(VertexBuffer vertices, IndexBuffer indices, int startIndex, int primitiveCount, Matrix world, ModelMaterial material)
    {
        ArgumentNullException.ThrowIfNull(material);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = material.DoubleSided ? RasterizerState.CullNone : RasterizerState.CullClockwise;
        _world?.SetValue(world);
        if (Pass == ModelPass.DepthPrepass)
        {
            _effect.CurrentTechnique = _prepassStatic;
            SetDepthOnlyMaterial(material);
        }
        else
        {
            _effect.CurrentTechnique = _static;
            if (!ReferenceEquals(material, _material))
                SetMaterial(material);
        }
        Draw(vertices, indices, primitiveCount, startIndex);
    }

    private void DrawList(ModelInstance instance, ModelDrawItem[] draws, Matrix modelToRender, bool transparent)
    {
        var data = instance.Data;
        var world = instance.World;
        int uploadedSkin = -1;
        int cullNone = -1; // unknown
        bool depthOnly = !transparent && Pass == ModelPass.DepthPrepass;
        if (depthOnly)
            BeginDepthOnly();
        EmissiveAddition[] additions = depthOnly ? [] : instance.EmissiveAdditions;
        for (int k = 0; k < draws.Length; k++)
        {
            var (n, prim) = draws[k];
            var node = data.Nodes[n];
            bool skinned = node.Skin >= 0;
            if (skinned)
            {
                if (node.Skin != uploadedSkin)
                {
                    UploadPalette(instance, node.Skin);
                    uploadedSkin = node.Skin;
                }
                _world?.SetValue(modelToRender);       // skinned vertices are already in model space
            }
            else
            {
                _world?.SetValue(world[n] * modelToRender);
            }

            var material = data.Materials[prim.Material];
            if (depthOnly)
                SetDepthOnlyMaterial(material);
            else if (!ReferenceEquals(material, _material))
                SetMaterial(material);
            if (additions.Length > 0)
                ApplyEmissiveAddition(additions, n, prim.Material, material);
            // glTF front faces are counter-clockwise; MonoGame/XNA treats clockwise as front, so cull
            // clockwise. Double-sided materials and glass (single-sided sheets seen from both sides) draw both.
            int wantCullNone = transparent || material.DoubleSided ? 1 : 0;
            if (cullNone != wantCullNone)
            {
                _device.RasterizerState = wantCullNone == 1 ? RasterizerState.CullNone : RasterizerState.CullClockwise;
                cullNone = wantCullNone;
            }
            bool skin = prim.Skinned && skinned;
            _effect.CurrentTechnique = transparent ? (skin ? _glassSkinned : _glassStatic)
                : Pass == ModelPass.DepthPrepass ? (skin ? _prepassSkinned : _prepassStatic)
                : (skin ? _skinned : _static);
            Draw(prim.Vertices, prim.Indices, prim.PrimitiveCount);
        }
    }

    /// <summary>
    /// Lens glow: adds the luminance of a lit lamp to this primitive's emissive (or replaces the authored
    /// glow of a light-keyed lens), and restores the material's own value on the next primitive that
    /// shares the (cached) material.
    /// </summary>
    private void ApplyEmissiveAddition(EmissiveAddition[] additions, int node, int materialIndex, ModelMaterial material)
    {
        var extra = Vector3.Zero;
        bool match = false, replace = false;
        for (int i = 0; i < additions.Length; i++)
        {
            ref readonly var a = ref additions[i];
            if ((a.Node == node || a.Node < 0) && a.Material == materialIndex)
            {
                extra += a.Luminance;
                match = true;
                replace |= a.Replace;
            }
        }
        if (match && (replace || extra != Vector3.Zero))
        {
            _emissive?.SetValue(replace ? extra : material.Emissive + extra);
            _emissiveAdded = true;
        }
        else if (_emissiveAdded)
        {
            _emissive?.SetValue(material.Emissive);
            _emissiveAdded = false;
        }
    }

    /// <summary>
    /// Depth-only passes (shadow casters, AO pre-pass) need a material only for alpha-tested cut-outs:
    /// every other primitive draws with the alpha test off and no texture rebinding, which keeps their
    /// CPU cost per draw call low. <see cref="_material"/> = null forces a full bind on the next lit draw.
    /// </summary>
    private void BeginDepthOnly()
    {
        _alphaCutoff?.SetValue(-1f);
        _material = null;
    }

    private void SetDepthOnlyMaterial(ModelMaterial m)
    {
        if (m.AlphaMode == MaterialAlphaMode.Mask)
        {
            if (!ReferenceEquals(m, _material))
                SetMaterial(m);
        }
        else if (_material is not null)
        {
            BeginDepthOnly();
        }
    }

    private void UploadPalette(ModelInstance instance, int skin)
    {
        var palette = instance.SkinPalette(skin);
        palette[..Math.Min(palette.Length, MaxBones)].CopyTo(_palette);
        _bones?.SetValue(_palette);
    }

    /// <summary>
    /// Applies the current technique and draws. The material samplers are set after <c>Apply</c>, which
    /// would otherwise restore the effect's own sampler states for those registers.
    /// </summary>
    private void Draw(VertexBuffer vertices, IndexBuffer indices, int primitiveCount, int startIndex = 0)
    {
        _device.SetVertexBuffer(vertices);
        _device.Indices = indices;
        var passes = _effect.CurrentTechnique.Passes;
        for (int p = 0; p < passes.Count; p++)
        {
            passes[p].Apply();
            for (int slot = 0; slot < MaterialSamplerSlots; slot++)
                _device.SamplerStates[slot] = _samplers[slot];
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, startIndex, primitiveCount);
        }
    }

    private void SetMaterial(ModelMaterial m)
    {
        _material = m;
        _emissiveAdded = false;
        _baseColor?.SetValue(m.BaseColor);
        _metallic?.SetValue(m.Metallic);
        _roughness?.SetValue(m.Roughness);
        _emissive?.SetValue(m.Emissive);
        _normalScale?.SetValue(m.NormalTexture is null ? 0f : m.NormalScale);
        _occlusionStrength?.SetValue(m.OcclusionTexture is null ? 0f : m.OcclusionStrength);
        _occlusionInMr?.SetValue(m.OcclusionInMetallicRoughness ? 1f : 0f);
        _alphaCutoff?.SetValue(m.AlphaMode == MaterialAlphaMode.Mask ? m.AlphaCutoff : -1f);
        _doubleSided?.SetValue(m.DoubleSided ? 1f : 0f);
        _clearCoat?.SetValue(new Vector2(m.ClearCoat, m.ClearCoatRoughness));
        var height = m.HeightTexture?.Texture;
        _parallax?.SetValue(height is null || m.ParallaxScale <= 0
            ? Vector4.Zero
            : new Vector4(m.ParallaxScale, m.ParallaxSteps, height.Width, height.Height));
        Bind(_baseColorMap, 0, m.BaseColorTexture, _white);
        Bind(_metallicRoughnessMap, 1, m.MetallicRoughnessTexture, _white);
        Bind(_normalMap, 2, m.NormalTexture, _flatNormal);
        Bind(_occlusionMap, 3, m.OcclusionTexture, _white);
        Bind(_emissiveMap, 4, m.EmissiveTexture, _white);
        Bind(_heightMap, 5, m.HeightTexture, _white);
        _uvU?.SetValue(_uvUValues);
        _uvV?.SetValue(_uvVValues);
    }

    /// <summary>Binds a slot's texture, its sampler (applied after the pass) and its UV set and transform.</summary>
    private void Bind(EffectParameter? parameter, int slot, MaterialTexture? texture, Texture2D fallback)
    {
        parameter?.SetValue(texture?.Texture ?? fallback);
        _samplers[slot] = texture?.Sampler ?? MaterialSamplers.Default;
        var u = texture?.TransformU ?? Vector3.UnitX;
        var v = texture?.TransformV ?? Vector3.UnitY;
        _uvRowU[slot]?.SetValue(new Vector4(u, texture?.TexCoord ?? 0));
        _uvRowV[slot]?.SetValue(new Vector4(v, 0f));
        _uvUValues[slot] = new Vector4(u, texture?.TexCoord ?? 0);
        _uvVValues[slot] = new Vector4(v, 0f);
    }
}
