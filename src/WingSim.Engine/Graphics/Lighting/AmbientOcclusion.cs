using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Post;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// Half-resolution GTAO (Ao.fx). AO must darken only the indirect light, which the forward shaders
/// compute, so it has to exist before the opaque pass: a half-resolution depth + normal pre-pass of the
/// opaque scene feeds it (cheaper than a full-resolution one, and the AO is half resolution anyway).
/// The lit shaders upsample it with depth-aware weights (<c>ScreenAmbientOcclusion</c>). The pre-pass
/// has its own depth buffer, so the main pass keeps its ordinary depth test and never depends on
/// bit-identical depths between the two passes.
/// </summary>
public sealed class AmbientOcclusion : IDisposable
{
    private readonly GraphicsDevice _device;
    private readonly LightingSettings _settings;
    private readonly FullScreenTriangle _triangle;
    private readonly Effect _effect;
    private readonly EffectTechnique _gtao, _blur, _depthOnly;
    private readonly EffectParameter? _depthMap, _normalMap, _input, _size, _projection, _radius, _right, _up, _forward;
    private readonly RenderTargetBinding[] _prepassBinding = new RenderTargetBinding[2];
    private RenderTarget2D? _depth, _normal, _raw, _blurred;
    private int _width, _height;

    public AmbientOcclusion(GraphicsDevice device, Effect aoEffect, FullScreenTriangle triangle, LightingSettings settings)
    {
        _device = device;
        _settings = settings;
        _triangle = triangle;
        _effect = aoEffect;
        _gtao = aoEffect.Techniques["Gtao"];
        _blur = aoEffect.Techniques["Blur"];
        _depthOnly = aoEffect.Techniques["DepthOnly"];
        var p = aoEffect.Parameters;
        _depthMap = p["AoDepthMap"];
        _normalMap = p["AoNormalMap"];
        _input = p["AoInput"];
        _size = p["AoSize"];
        _projection = p["AoProjection"];
        _radius = p["AoRadius"];
        _right = p["AoCameraRight"];
        _up = p["AoCameraUp"];
        _forward = p["AoCameraForward"];
    }

    /// <summary>The pre-pass's half-resolution view depth (R32F, m; 1e9 where it saw sky), null before <see cref="Prepare"/>.</summary>
    public Texture2D? PrepassDepth => _depth;

    /// <summary>Allocates the half-resolution targets and publishes the AO map in <paramref name="state"/>.</summary>
    public void Prepare(int sceneWidth, int sceneHeight, LightingState state)
    {
        int w = Math.Max(1, sceneWidth / 2), h = Math.Max(1, sceneHeight / 2);
        if (w != _width || h != _height || _depth is null)
        {
            DisposeTargets();
            _width = w;
            _height = h;
            _depth = new RenderTarget2D(_device, w, h, false, SurfaceFormat.Single, DepthFormat.Depth24, 0, RenderTargetUsage.PreserveContents);
            _normal = new RenderTarget2D(_device, w, h, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
            _raw = new RenderTarget2D(_device, w, h, false, SurfaceFormat.Vector2, DepthFormat.None);
            _blurred = new RenderTarget2D(_device, w, h, false, SurfaceFormat.Vector2, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
            _prepassBinding[0] = new RenderTargetBinding(_depth);
            _prepassBinding[1] = new RenderTargetBinding(_normal);
        }
        state.AoMap = _blurred;
        state.AoParams = new Vector4(w, h, 1f / w, 1f / h);
        state.AoEnabled = _settings.AmbientOcclusion;
        state.PrepassDepth = true;
    }

    /// <summary>
    /// Depth/normal pre-pass of the opaque scene, then GTAO and the blur. With AO off the pre-pass still runs
    /// and only its depth is copied (no occlusion): the terrain's hidden-fragment test needs it.
    /// </summary>
    public void Render(RenderContext ctx, IFrameScene scene)
    {
        _device.SetRenderTargets(_prepassBinding);
        _device.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, new Vector4(1e9f, 0.5f, 1f, 1f), 1f, 0);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        scene.DrawDepthPrepass(ctx);
        _size?.SetValue(new Vector4(_width, _height, 1f / _width, 1f / _height));
        _depthMap?.SetValue(_depth);
        if (!_settings.AmbientOcclusion)
        {
            _device.BlendState = BlendState.Opaque;
            _device.DepthStencilState = DepthStencilState.None;
            _device.RasterizerState = RasterizerState.CullNone;
            _device.SetRenderTarget(_blurred);
            _effect.CurrentTechnique = _depthOnly;
            _triangle.Draw(_effect);
            _device.DepthStencilState = DepthStencilState.Default;
            return;
        }

        float tanY = MathF.Tan(ctx.FieldOfView * 0.5f);
        var v = ctx.View;
        _projection?.SetValue(new Vector4(tanY * ctx.AspectRatio, tanY, _height / (2f * tanY), 0f));
        _radius?.SetValue(new Vector4(_settings.AoRadius, 0.6f, _settings.AoMaxPixels, 0f));
        _right?.SetValue(new Vector3(v.M11, v.M21, v.M31));
        _up?.SetValue(new Vector3(v.M12, v.M22, v.M32));
        _forward?.SetValue(new Vector3(-v.M13, -v.M23, -v.M33));
        _normalMap?.SetValue(_normal);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;

        _device.SetRenderTarget(_raw);
        _effect.CurrentTechnique = _gtao;
        _triangle.Draw(_effect);

        _device.SetRenderTarget(_blurred);
        _input?.SetValue(_raw);
        _effect.CurrentTechnique = _blur;
        _triangle.Draw(_effect);
        _device.DepthStencilState = DepthStencilState.Default;
    }

    private void DisposeTargets()
    {
        _depth?.Dispose();
        _normal?.Dispose();
        _raw?.Dispose();
        _blurred?.Dispose();
    }

    public void Dispose() => DisposeTargets();
}
