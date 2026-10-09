using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Models;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Draws posed models with <c>Model.fx</c> into the HDR scene: opaque primitives (colour + linear depth
/// targets bound), premultiplied glass (depth read, linear depth preserved) and multiplicative planar shadows.
/// Effect parameters are cached once.
/// </summary>
public sealed class ModelRenderer
{
    private const int MaxBones = 32;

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
    private readonly EffectTechnique _static, _skinned, _glassStatic, _glassSkinned, _shadowStatic, _shadowSkinned;
    private readonly EffectParameter _gridAmount, _gridOrigin, _shadowFactor;
    private readonly EffectParameter _world, _viewProj, _bones, _baseColor, _metallic, _roughness, _emissive;
    private readonly Matrix[] _palette = new Matrix[MaxBones];

    public ModelRenderer(GraphicsDevice device, Effect modelEffect)
    {
        _device = device;
        _effect = modelEffect;
        _uniforms = new SceneUniforms(modelEffect);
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
    }

    /// <summary>Uploads per-frame constants (camera, lights, sky tables, exposure).</summary>
    public void BeginFrame(RenderContext ctx)
    {
        _viewProj.SetValue(ctx.ViewProjection);
        _uniforms.Apply(ctx);
        _shadowFactor.SetValue(ctx.ShadowFactor);
        _gridAmount.SetValue(0f);
    }

    /// <summary>Opaque primitives of <paramref name="instance"/> (model → camera-relative render space).</summary>
    public void DrawOpaque(ModelInstance instance, Matrix modelToRender)
    {
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        // glTF front faces are counter-clockwise; MonoGame/XNA treats clockwise as front, so cull clockwise.
        _device.RasterizerState = RasterizerState.CullClockwise;
        DrawPass(instance, modelToRender, transparent: false);
    }

    /// <summary>Glass and other blended primitives, premultiplied, depth-tested without writes.</summary>
    public void DrawTransparent(ModelInstance instance, Matrix modelToRender)
    {
        _device.BlendState = GlassBlend;
        _device.DepthStencilState = DepthStencilState.DepthRead;
        _device.RasterizerState = RasterizerState.CullNone;
        DrawPass(instance, modelToRender, transparent: true);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }

    /// <summary>
    /// Planar shadow: the posed model flattened onto a ground plane by <paramref name="shadowMatrix"/>,
    /// multiplied into the lit ground so that only the direct sunlight is removed (the sky light stays).
    /// The stencil buffer ensures overlapping parts darken the ground only once.
    /// </summary>
    public void DrawShadow(ModelInstance instance, Matrix modelToRender, Matrix shadowMatrix)
    {
        _device.BlendState = ShadowBlend;
        _device.DepthStencilState = ShadowStencil;
        _device.RasterizerState = RasterizerState.CullNone;
        var data = instance.Data;
        var world = instance.World;
        for (int n = 0; n < data.Nodes.Count; n++)
        {
            var node = data.Nodes[n];
            if (node.Mesh < 0)
                continue;
            bool skinned = node.Skin >= 0;
            if (skinned)
            {
                var palette = instance.SkinPalette(node.Skin);
                palette[..Math.Min(palette.Length, MaxBones)].CopyTo(_palette);
                _bones.SetValue(_palette);
                _world.SetValue(modelToRender * shadowMatrix);
            }
            else
            {
                _world.SetValue(world[n] * modelToRender * shadowMatrix);
            }
            var primitives = data.Meshes[node.Mesh].Primitives;
            for (int k = 0; k < primitives.Count; k++)
            {
                var prim = primitives[k];
                if (data.Materials[prim.Material].AlphaBlend)
                    continue;
                _effect.CurrentTechnique = prim.Skinned && skinned ? _shadowSkinned : _shadowStatic;
                _device.SetVertexBuffer(prim.Vertices);
                _device.Indices = prim.Indices;
                foreach (var pass in _effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, prim.PrimitiveCount);
                }
            }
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

    /// <summary>Draws a single static opaque primitive set (ground, debug meshes) with an explicit material.</summary>
    public void DrawPrimitive(VertexBuffer vertices, IndexBuffer indices, int primitiveCount, Matrix world, ModelMaterial material)
    {
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = RasterizerState.CullNone;
        _effect.CurrentTechnique = _static;
        _world.SetValue(world);
        SetMaterial(material);
        _device.SetVertexBuffer(vertices);
        _device.Indices = indices;
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, primitiveCount);
        }
    }

    private void DrawPass(ModelInstance instance, Matrix modelToRender, bool transparent)
    {
        var data = instance.Data;
        var world = instance.World;
        for (int n = 0; n < data.Nodes.Count; n++)
        {
            var node = data.Nodes[n];
            if (node.Mesh < 0)
                continue;
            bool skinned = node.Skin >= 0;
            var primitives = data.Meshes[node.Mesh].Primitives;
            bool any = false;
            for (int k = 0; k < primitives.Count; k++)
                any |= data.Materials[primitives[k].Material].AlphaBlend == transparent;
            if (!any)
                continue;
            if (skinned)
            {
                var palette = instance.SkinPalette(node.Skin);
                int count = Math.Min(palette.Length, MaxBones);
                palette[..count].CopyTo(_palette);
                _bones.SetValue(_palette);
                _world.SetValue(modelToRender);       // skinned vertices are already in model space
            }
            else
            {
                _world.SetValue(world[n] * modelToRender);
            }

            for (int k = 0; k < primitives.Count; k++)
            {
                var prim = primitives[k];
                var material = data.Materials[prim.Material];
                if (material.AlphaBlend != transparent)
                    continue;
                bool skin = prim.Skinned && skinned;
                _effect.CurrentTechnique = transparent ? (skin ? _glassSkinned : _glassStatic) : (skin ? _skinned : _static);
                SetMaterial(material);
                _device.SetVertexBuffer(prim.Vertices);
                _device.Indices = prim.Indices;
                foreach (var pass in _effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, prim.PrimitiveCount);
                }
            }
        }
    }

    private void SetMaterial(ModelMaterial m)
    {
        _baseColor.SetValue(m.BaseColor);
        _metallic.SetValue(m.Metallic);
        _roughness.SetValue(m.Roughness);
        _emissive.SetValue(m.Emissive);
    }
}
