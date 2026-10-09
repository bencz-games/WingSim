using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Models;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Draws posed models with <c>Model.fx</c>: opaque primitives first, then alpha-blended ones (glass)
/// with depth writes disabled. Effect parameters are cached once.
/// </summary>
public sealed class ModelRenderer
{
    private const int MaxBones = 32;

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly EffectTechnique _static;
    private readonly EffectTechnique _skinned;
    private readonly EffectTechnique _shadowStatic;
    private readonly EffectTechnique _shadowSkinned;
    private readonly EffectParameter _gridAmount, _gridOrigin, _shadowColor;
    private readonly EffectParameter _skyLut, _cameraAltitude, _fogDensity, _fogHeight;
    private readonly EffectParameter _world, _viewProj, _bones, _baseColor, _metallic, _roughness, _emissive;
    private readonly EffectParameter _sunDir, _sunColor, _skyAmbient, _groundAmbient, _exposure, _logDepth;
    private readonly Matrix[] _palette = new Matrix[MaxBones];

    public ModelRenderer(GraphicsDevice device, Effect modelEffect)
    {
        _device = device;
        _effect = modelEffect;
        _static = modelEffect.Techniques["Static"];
        _skinned = modelEffect.Techniques["Skinned"];
        _shadowStatic = modelEffect.Techniques["ShadowStatic"];
        _shadowSkinned = modelEffect.Techniques["ShadowSkinned"];
        var p = modelEffect.Parameters;
        _gridAmount = p["GridAmount"];
        _gridOrigin = p["GridOrigin"];
        _shadowColor = p["ShadowColor"];
        _skyLut = p["SkyLutTexture"];
        _cameraAltitude = p["CameraAltitude"];
        _fogDensity = p["FogDensity"];
        _fogHeight = p["FogHeight"];
        _world = p["World"];
        _viewProj = p["ViewProj"];
        _bones = p["Bones"];
        _baseColor = p["BaseColor"];
        _metallic = p["Metallic"];
        _roughness = p["Roughness"];
        _emissive = p["Emissive"];
        _sunDir = p["SunDirection"];
        _sunColor = p["SunColor"];
        _skyAmbient = p["SkyAmbient"];
        _groundAmbient = p["GroundAmbient"];
        _exposure = p["Exposure"];
        _logDepth = p["LogDepthFactor"];
    }

    /// <summary>Uploads per-frame constants (camera, sun, exposure).</summary>
    public void BeginFrame(RenderContext ctx)
    {
        _viewProj.SetValue(ctx.ViewProjection);
        _sunDir.SetValue(ctx.SunDirection);
        _sunColor.SetValue(ctx.SunColor);
        _skyAmbient.SetValue(ctx.SkyAmbient);
        _groundAmbient.SetValue(ctx.GroundAmbient);
        _exposure.SetValue(ctx.Exposure);
        _logDepth.SetValue(ctx.LogDepthFactor);
        _gridAmount.SetValue(0f);
        _skyLut.SetValue(ctx.SkyLut);
        _cameraAltitude.SetValue(ctx.CameraAltitude);
        _fogDensity.SetValue(ctx.FogDensity);
        _fogHeight.SetValue(ctx.FogHeight);
    }

    /// <summary>Draws <paramref name="instance"/> with <paramref name="modelToRender"/> (model → camera-relative render space).</summary>
    public void Draw(ModelInstance instance, Matrix modelToRender)
    {
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        // glTF front faces are counter-clockwise; MonoGame/XNA treats clockwise as front, so cull clockwise.
        _device.RasterizerState = RasterizerState.CullClockwise;
        DrawPass(instance, modelToRender, transparent: false);

        _device.BlendState = BlendState.NonPremultiplied;
        _device.DepthStencilState = DepthStencilState.DepthRead;
        DrawPass(instance, modelToRender, transparent: true);

        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }

    /// <summary>
    /// Planar shadow: the posed model flattened onto a ground plane by <paramref name="shadowMatrix"/>.
    /// The stencil buffer ensures overlapping parts darken the ground only once.
    /// </summary>
    public void DrawShadow(ModelInstance instance, Matrix modelToRender, Matrix shadowMatrix, Vector4 color)
    {
        _device.BlendState = BlendState.AlphaBlend;
        _device.DepthStencilState = ShadowStencil;
        _device.RasterizerState = RasterizerState.CullNone;
        _shadowColor.SetValue(color);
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
            foreach (var prim in data.Meshes[node.Mesh].Primitives)
            {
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

    private static readonly DepthStencilState ShadowStencil = new()
    {
        DepthBufferEnable = true,
        DepthBufferWriteEnable = false,
        StencilEnable = true,
        StencilFunction = CompareFunction.Equal,
        ReferenceStencil = 0,
        StencilPass = StencilOperation.Increment,
    };

    /// <summary>Procedural ground detail for the next <see cref="DrawPrimitive"/> calls (0 disables).</summary>
    public void SetGroundDetail(float amount, Vector3 origin)
    {
        _gridAmount.SetValue(amount);
        _gridOrigin.SetValue(origin);
    }

    /// <summary>Draws a single static primitive set (ground, debug meshes) with an explicit material.</summary>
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

            foreach (var prim in data.Meshes[node.Mesh].Primitives)
            {
                var material = data.Materials[prim.Material];
                if (material.AlphaBlend != transparent)
                    continue;
                _effect.CurrentTechnique = prim.Skinned && skinned ? _skinned : _static;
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
