using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Models;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Draws posed models with <c>Model.fx</c> into the HDR scene: opaque primitives (colour + linear depth
/// targets bound), premultiplied glass (depth read, linear depth preserved) and multiplicative planar shadows.
/// Effect parameters are cached once; models draw from their material-sorted draw lists so consecutive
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

    /// <summary>dst · src: the shadow pass multiplies the lit ground by the shadow factor.</summary>
    private static readonly BlendState ShadowBlend = KeepLinearDepth(new BlendState
    {
        Name = "PlanarShadow",
        IndependentBlendEnable = true,
        ColorSourceBlend = Blend.Zero,
        ColorDestinationBlend = Blend.SourceColor,
        AlphaSourceBlend = Blend.Zero,
        AlphaDestinationBlend = Blend.One,
    });

    /// <summary>
    /// Shadows and glass are depth-tested, so they draw with the colour + linear-depth MRT still bound (on
    /// DesktopGL, rebinding the colour target alone loses the depth test against the opaque pass and the
    /// shadow shows through the aircraft). Their pixel shaders only write COLOR0; target 1 blends Zero/One
    /// so the linear depth is left untouched (GL has no per-target write mask in MonoGame).
    /// </summary>
    private static BlendState KeepLinearDepth(BlendState state)
    {
        state[1].ColorSourceBlend = state[1].AlphaSourceBlend = Blend.Zero;
        state[1].ColorDestinationBlend = state[1].AlphaDestinationBlend = Blend.One;
        return state;
    }

    /// <summary>Stencil: overlapping parts of the flattened model shade each ground pixel once.</summary>
    private static readonly DepthStencilState ShadowStencil = new()
    {
        DepthBufferEnable = true,
        DepthBufferWriteEnable = false,
        StencilEnable = true,
        StencilFunction = CompareFunction.Equal,
        ReferenceStencil = 0,
        StencilPass = StencilOperation.Increment,
    };

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly EffectTechnique _flat, _static, _skinned, _glassStatic, _glassSkinned, _shadowStatic, _shadowSkinned;
    private readonly EffectParameter _gridAmount, _gridOrigin, _shadowFactor;
    private readonly EffectParameter _world, _viewProj, _bones;
    private readonly Matrix[] _palette = new Matrix[MaxBones];

    // ---- Material inputs (Material.fxh) ----
    private readonly EffectParameter _baseColor, _metallic, _roughness, _emissive, _normalScale, _occlusionStrength;
    private readonly EffectParameter _alphaCutoff, _doubleSided, _occlusionInMr, _parallax;
    private readonly EffectParameter _baseColorMap, _metallicRoughnessMap, _normalMap, _occlusionMap, _emissiveMap, _heightMap;
    private readonly EffectParameter[] _uvRowU = new EffectParameter[MaterialSamplerSlots], _uvRowV = new EffectParameter[MaterialSamplerSlots];
    private readonly Texture2D _white, _flatNormal;
    private readonly SamplerState[] _samplers = new SamplerState[MaterialSamplerSlots];
    private ModelMaterial? _material;

    public ModelRenderer(GraphicsDevice device, Effect modelEffect)
    {
        _device = device;
        _effect = modelEffect;
        _uniforms = new SceneUniforms(modelEffect);
        _flat = modelEffect.Techniques["Flat"];
        _static = modelEffect.Techniques["Static"];
        _skinned = modelEffect.Techniques["Skinned"];
        _glassStatic = modelEffect.Techniques["GlassStatic"];
        _glassSkinned = modelEffect.Techniques["GlassSkinned"];
        _shadowStatic = modelEffect.Techniques["ShadowStatic"];
        _shadowSkinned = modelEffect.Techniques["ShadowSkinned"];
        var p = modelEffect.Parameters;
        _gridAmount = p["GridAmount"];
        _gridOrigin = p["GridOrigin"];
        _shadowFactor = p["ShadowFactor"];
        _world = p["World"];
        _viewProj = p["ViewProj"];
        _bones = p["Bones"];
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
        _heightMap = p["HeightMap"];
        for (int slot = 0; slot < MaterialSamplerSlots; slot++)
        {
            _uvRowU[slot] = p["UvU" + slot];
            _uvRowV[slot] = p["UvV" + slot];
        }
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
    }

    public void Dispose()
    {
        _white.Dispose();
        _flatNormal.Dispose();
    }

    /// <summary>Uploads per-frame constants (camera, lights, sky tables, exposure).</summary>
    public void BeginFrame(RenderContext ctx)
    {
        _viewProj.SetValue(ctx.ViewProjection);
        _uniforms.Apply(ctx);
        _shadowFactor.SetValue(ctx.ShadowFactor);
        _gridAmount.SetValue(0f);
        _material = null; // other effects may have rebound textures and samplers since the last frame
    }

    /// <summary>Opaque and alpha-tested primitives of <paramref name="instance"/> (model → camera-relative render space).</summary>
    public void DrawOpaque(ModelInstance instance, Matrix modelToRender)
    {
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        DrawList(instance, instance.Data.OpaqueDraws, modelToRender, transparent: false);
    }

    /// <summary>Glass and other blended primitives, premultiplied, depth-tested without writes.</summary>
    public void DrawTransparent(ModelInstance instance, Matrix modelToRender)
    {
        _device.BlendState = GlassBlend;
        _device.DepthStencilState = DepthStencilState.DepthRead;
        DrawList(instance, instance.Data.TransparentDraws, modelToRender, transparent: true);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }

    /// <summary>
    /// Planar shadow: the posed model flattened onto a ground plane by <paramref name="shadowMatrix"/>,
    /// multiplied into the lit ground so that only the direct sunlight is removed (the sky light stays).
    /// The stencil buffer ensures overlapping parts darken the ground only once. Blended primitives cast
    /// no shadow; alpha-tested ones cast their cut-out.
    /// </summary>
    public void DrawShadow(ModelInstance instance, Matrix modelToRender, Matrix shadowMatrix)
    {
        _device.BlendState = ShadowBlend;
        _device.DepthStencilState = ShadowStencil;
        _device.RasterizerState = RasterizerState.CullNone;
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
                _world.SetValue(modelToRender * shadowMatrix);
            }
            else
            {
                _world.SetValue(world[n] * modelToRender * shadowMatrix);
            }
            var material = data.Materials[prim.Material];
            if (!ReferenceEquals(material, _material))
                SetMaterial(material);
            _effect.CurrentTechnique = prim.Skinned && skinned ? _shadowSkinned : _shadowStatic;
            Draw(prim.Vertices, prim.Indices, prim.PrimitiveCount);
        }
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }

    /// <summary>Procedural ground detail for the next <see cref="DrawPrimitive"/> calls (0 disables).</summary>
    public void SetGroundDetail(float amount, Vector3 origin)
    {
        _gridAmount.SetValue(amount);
        _gridOrigin.SetValue(origin);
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
        _effect.CurrentTechnique = _flat;
        _world.SetValue(world);
        if (!ReferenceEquals(material, _material))
            SetMaterial(material);
        Draw(vertices, indices, primitiveCount);
    }

    private void DrawList(ModelInstance instance, ModelDrawItem[] draws, Matrix modelToRender, bool transparent)
    {
        var data = instance.Data;
        var world = instance.World;
        int uploadedSkin = -1;
        int cullNone = -1; // unknown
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
                _world.SetValue(modelToRender);       // skinned vertices are already in model space
            }
            else
            {
                _world.SetValue(world[n] * modelToRender);
            }

            var material = data.Materials[prim.Material];
            if (!ReferenceEquals(material, _material))
                SetMaterial(material);
            // glTF front faces are counter-clockwise; MonoGame/XNA treats clockwise as front, so cull
            // clockwise. Double-sided materials and glass (single-sided sheets seen from both sides) draw both.
            int wantCullNone = transparent || material.DoubleSided ? 1 : 0;
            if (cullNone != wantCullNone)
            {
                _device.RasterizerState = wantCullNone == 1 ? RasterizerState.CullNone : RasterizerState.CullClockwise;
                cullNone = wantCullNone;
            }
            bool skin = prim.Skinned && skinned;
            _effect.CurrentTechnique = transparent ? (skin ? _glassSkinned : _glassStatic) : (skin ? _skinned : _static);
            Draw(prim.Vertices, prim.Indices, prim.PrimitiveCount);
        }
    }

    private void UploadPalette(ModelInstance instance, int skin)
    {
        var palette = instance.SkinPalette(skin);
        palette[..Math.Min(palette.Length, MaxBones)].CopyTo(_palette);
        _bones.SetValue(_palette);
    }

    /// <summary>
    /// Applies the current technique and draws. The material samplers are set after <c>Apply</c>, which
    /// would otherwise restore the effect's own sampler states for those registers.
    /// </summary>
    private void Draw(VertexBuffer vertices, IndexBuffer indices, int primitiveCount)
    {
        _device.SetVertexBuffer(vertices);
        _device.Indices = indices;
        var passes = _effect.CurrentTechnique.Passes;
        for (int p = 0; p < passes.Count; p++)
        {
            passes[p].Apply();
            for (int slot = 0; slot < MaterialSamplerSlots; slot++)
                _device.SamplerStates[slot] = _samplers[slot];
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, primitiveCount);
        }
    }

    private void SetMaterial(ModelMaterial m)
    {
        _material = m;
        _baseColor.SetValue(m.BaseColor);
        _metallic.SetValue(m.Metallic);
        _roughness.SetValue(m.Roughness);
        _emissive.SetValue(m.Emissive);
        _normalScale.SetValue(m.NormalTexture is null ? 0f : m.NormalScale);
        _occlusionStrength.SetValue(m.OcclusionTexture is null ? 0f : m.OcclusionStrength);
        _occlusionInMr.SetValue(m.OcclusionInMetallicRoughness ? 1f : 0f);
        _alphaCutoff.SetValue(m.AlphaMode == MaterialAlphaMode.Mask ? m.AlphaCutoff : -1f);
        _doubleSided.SetValue(m.DoubleSided ? 1f : 0f);
        var height = m.HeightTexture?.Texture;
        _parallax.SetValue(height is null || m.ParallaxScale <= 0
            ? Vector4.Zero
            : new Vector4(m.ParallaxScale, m.ParallaxSteps, height.Width, height.Height));
        Bind(_baseColorMap, 0, m.BaseColorTexture, _white);
        Bind(_metallicRoughnessMap, 1, m.MetallicRoughnessTexture, _white);
        Bind(_normalMap, 2, m.NormalTexture, _flatNormal);
        Bind(_occlusionMap, 3, m.OcclusionTexture, _white);
        Bind(_emissiveMap, 4, m.EmissiveTexture, _white);
        Bind(_heightMap, 5, m.HeightTexture, _white);
    }

    /// <summary>Binds a slot's texture, its sampler (applied after the pass) and its UV set and transform.</summary>
    private void Bind(EffectParameter parameter, int slot, MaterialTexture? texture, Texture2D fallback)
    {
        parameter.SetValue(texture?.Texture ?? fallback);
        _samplers[slot] = texture?.Sampler ?? MaterialSamplers.Default;
        var u = texture?.TransformU ?? Vector3.UnitX;
        var v = texture?.TransformV ?? Vector3.UnitY;
        _uvRowU[slot].SetValue(new Vector4(u, texture?.TexCoord ?? 0));
        _uvRowV[slot].SetValue(new Vector4(v, 0f));
    }
}
