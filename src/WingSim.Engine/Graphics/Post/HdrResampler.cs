using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Post;

/// <summary>
/// Render scale: filters the HDR scene from the render resolution to the output resolution
/// (<c>PostResample.fx</c>), separably (horizontal, then vertical, through an intermediate RGBA16F
/// target). It runs after the AA resolve and before bloom, exposure and tonemapping, so supersampling
/// (scale &gt; 1) gives SSAA on top of TAA/SMAA/FXAA and the post chain works at the display size.
/// </summary>
public sealed class HdrResampler : IDisposable
{
    private readonly GraphicsDevice _device;
    private readonly FullScreenTriangle _triangle;
    private readonly Effect _effect;
    private readonly EffectParameter? _source, _sourceSize, _axis, _kernel;
    private readonly EffectTechnique _down, _up;
    private readonly EffectTechnique? _copy;
    private RenderTarget2D? _horizontal, _output;

    public HdrResampler(GraphicsDevice device, FullScreenTriangle triangle, Effect resampleEffect)
    {
        _device = device;
        _triangle = triangle;
        _effect = resampleEffect;
        var p = resampleEffect.Parameters;
        _source = p["Source"];
        _sourceSize = p["SourceSize"];
        _axis = p["Axis"];
        _kernel = p["KernelParams"];
        _down = resampleEffect.Techniques["Resample"];
        _up = resampleEffect.Techniques["Upsample"];
        _copy = resampleEffect.Techniques["Copy"];   // the SM 6.0 library only
    }

    /// <summary>Whether <see cref="Copy"/> is available (the effect has a <c>Copy</c> technique).</summary>
    public bool CanCopy => _copy is not null;

    /// <summary>Copies <paramref name="source"/> texel for texel into <paramref name="target"/> (same size; binds it).</summary>
    public void Copy(Texture2D source, RenderTarget2D target)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (_copy is null)
            throw new InvalidOperationException("The resample effect has no Copy technique.");
        _device.SetRenderTarget(target);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _source?.SetValue(source);
        _effect.CurrentTechnique = _copy;
        _triangle.Draw(_effect);
        _device.DepthStencilState = DepthStencilState.Default;
    }

    /// <summary>Resamples <paramref name="source"/> to <paramref name="width"/>×<paramref name="height"/> and returns the result.</summary>
    public RenderTarget2D Resample(Texture2D source, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(source);
        EnsureSize(source.Height, width, height);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;

        Pass(source, _horizontal!, Vector2.UnitX, source.Width / (float)width);
        Pass(_horizontal!, _output!, Vector2.UnitY, source.Height / (float)height);
        _device.DepthStencilState = DepthStencilState.Default;
        return _output!;
    }

    private void Pass(Texture2D source, RenderTarget2D target, Vector2 axis, float scale)
    {
        // Downsampling stretches the kernel over the source footprint (anti-aliased reduction); upsampling
        // interpolates with the sharper Catmull-Rom.
        bool down = scale > 1.0001f;
        _device.SetRenderTarget(target);
        _source?.SetValue(source);
        _sourceSize?.SetValue(new Vector4(1f / source.Width, 1f / source.Height, source.Width, source.Height));
        _axis?.SetValue(axis);
        _kernel?.SetValue(down ? new Vector4(MathF.Min(scale, 2f), 1f / 3f, 1f / 3f, 0f) : new Vector4(1f, 1f / 3f, 1f / 3f, 0f));
        _effect.CurrentTechnique = down ? _down : _up;
        _triangle.Draw(_effect);
    }

    private void EnsureSize(int sourceHeight, int width, int height)
    {
        if (_output is not null && _output.Width == width && _output.Height == height && _horizontal!.Height == sourceHeight)
            return;
        ReleaseTargets();
        _horizontal = new RenderTarget2D(_device, width, sourceHeight, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        _output = new RenderTarget2D(_device, width, height, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
    }

    public void Dispose() => ReleaseTargets();

    private void ReleaseTargets()
    {
        _horizontal?.Dispose();
        _output?.Dispose();
        _horizontal = _output = null;
    }
}
