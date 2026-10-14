using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Post;

/// <summary>
/// AMD FidelityFX Super Resolution 1 (<c>PostFsr.fx</c>, ported from ffx_fsr1.h, MIT): the spatial upscaler of render
/// scales below 1 when <see cref="PostSettings.Upscaler"/> selects it. EASU upsamples the anti-aliased HDR scene from the
/// render size to the output size along its edges, then RCAS sharpens it at the output size. Runs where the resampler
/// would (after the AA resolve and the overlays, before bloom and exposure); the tonemap pass then skips its own
/// sharpening (<see cref="PostProcessor.SceneSharpened"/>).
/// </summary>
public sealed class FsrUpscaler : IDisposable
{
    /// <summary>
    /// RCAS strength in stops below the strongest (FsrRcasCon: 0 = strongest, each stop halves it). AMD's sample uses
    /// 0.2, tuned for perceived crispness; against the 4 × 4 supersampled reference (aa-close view, 75 % and 67 %) 2 stops
    /// came closer: SMAA + FSR 1 ground error 3.41/3.63 levels vs 3.75/3.92 at 0.2 and 3.59/3.73 with Catmull-Rom.
    /// </summary>
    public const float RcasStops = 2f;

    private readonly GraphicsDevice _device;
    private readonly FullScreenTriangle _triangle;
    private readonly Effect _effect;
    private readonly EffectParameter? _source, _easuScale, _sourceSize, _sharpness;
    private readonly EffectTechnique _easu, _rcas;
    private RenderTarget2D? _upscaled, _output;

    public FsrUpscaler(GraphicsDevice device, FullScreenTriangle triangle, Effect fsrEffect)
    {
        ArgumentNullException.ThrowIfNull(fsrEffect);
        _device = device;
        _triangle = triangle;
        _effect = fsrEffect;
        var p = fsrEffect.Parameters;
        _source = p["Source"];
        _easuScale = p["EasuScale"];
        _sourceSize = p["SourceSize"];
        _sharpness = p["RcasSharpness"];
        _easu = fsrEffect.Techniques["Easu"];
        _rcas = fsrEffect.Techniques["Rcas"];
    }

    /// <summary>Upscales <paramref name="source"/> to <paramref name="width"/>×<paramref name="height"/> (EASU + RCAS) and returns the result.</summary>
    public RenderTarget2D Upscale(Texture2D source, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(source);
        EnsureSize(width, height);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;

        // FsrEasuCon: output pixel → input pixel position, and the input texel size for the gathers.
        float sx = source.Width / (float)width, sy = source.Height / (float)height;
        _device.SetRenderTarget(_upscaled);
        _source?.SetValue(source);
        _easuScale?.SetValue(new Vector4(sx, sy, 0.5f * sx - 0.5f, 0.5f * sy - 0.5f));
        _sourceSize?.SetValue(new Vector4(1f / source.Width, 1f / source.Height, source.Width, source.Height));
        _sharpness?.SetValue(MathF.Pow(2f, -RcasStops));
        _effect.CurrentTechnique = _easu;
        _triangle.Draw(_effect);

        _device.SetRenderTarget(_output);
        _source?.SetValue(_upscaled);
        _effect.CurrentTechnique = _rcas;
        _triangle.Draw(_effect);
        _device.DepthStencilState = DepthStencilState.Default;
        return _output!;
    }

    private void EnsureSize(int width, int height)
    {
        if (_output is not null && _output.Width == width && _output.Height == height)
            return;
        ReleaseTargets();
        _upscaled = new RenderTarget2D(_device, width, height, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        _output = new RenderTarget2D(_device, width, height, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
    }

    public void Dispose() => ReleaseTargets();

    private void ReleaseTargets()
    {
        _upscaled?.Dispose();
        _output?.Dispose();
        _upscaled = _output = null;
    }
}
