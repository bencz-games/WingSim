using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Post;

/// <summary>
/// The TAA resolve (<c>PostTemporal.fx</c>): blends this frame's jittered HDR scene with the reprojected
/// history before bloom, exposure metering and tonemapping, so all of them see the stable image. Two
/// RGBA16F history buffers ping-pong (tonemapped colour + 1000/depth), with two R16F trust buffers (frames since the
/// pixel's history was last disturbed: the rest treatment of still pixels waits for a whole jitter cycle of it); the
/// pass also writes the resolved linear HDR image into <see cref="Resolved"/>, which the frame then draws its
/// screen-space overlays into (light sprites, lens flare) without them ever entering the history.
/// <para>
/// Velocity: moving objects write their own screen motion (<see cref="HdrTargets.Motion"/>); everything
/// else is reprojected from the linear depth with the camera motion (<see cref="TemporalMath.CurrentToPreviousClip"/>).
/// The chase camera follows a 70–250 m/s aircraft: the aircraft is nearly still on screen while the world
/// streams past, and both stay sharp because each has its own reprojection.
/// </para>
/// </summary>
public sealed class TemporalAntiAliasing : IDisposable
{
    /// <summary>Current-frame weight for a still pixel (≈ 1/α frames of history).</summary>
    public const float RestWeight = 0.04f;

    /// <summary>Current-frame weight when the pixel moves fast: less repeated resampling blur.</summary>
    public const float MovingWeight = 0.2f;

    /// <summary>Speed (pixels per frame) at which <see cref="MovingWeight"/> is reached.</summary>
    public const float MovingSpeed = 6f;

    /// <summary>Variance box half-width in standard deviations (Salvi 2016).</summary>
    public const float VarianceGamma = 1.5f;

    /// <summary>
    /// Variance box widening for still and slowly moving pixels (half of it at 1.5 px/frame, PostTemporal.fx):
    /// sub-pixel features keep their accumulated coverage instead of being clipped away in the jitter frames that
    /// miss them (flicker).
    /// </summary>
    public const float StillGammaScale = 4.5f;

    /// <summary>
    /// Gaussian reconstruction of the current frame, exp(−k d²) with σ = 0.4 px: narrower than the
    /// Blackman-Harris fit of Karis 2014 (k = 2.29), which looked soft at 1600×900.
    /// </summary>
    public const float FilterSharpness = 3.125f;

    /// <summary>Relative 1/depth difference that counts as another surface (disocclusion).</summary>
    public const float DepthTolerance = 0.1f;

    private readonly GraphicsDevice _device;
    private readonly FullScreenTriangle _triangle;
    private readonly Effect _effect;
    private readonly EffectParameter? _scene, _depth, _motion, _history, _trust, _texel, _outputSize, _jitterParams, _right, _up, _forward, _tan;
    private readonly EffectParameter? _prevClip, _blend, _clip;
    private readonly RenderTarget2D?[] _histories = new RenderTarget2D?[2];
    private readonly RenderTarget2D?[] _trusts = new RenderTarget2D?[2];
    private readonly RenderTargetBinding[][] _bindings = [new RenderTargetBinding[3], new RenderTargetBinding[3]];
    private RenderTarget2D? _resolved;
    private int _index;
    private bool _historyValid;
    private int _framesSinceReset; // frames accumulated since the last invalidation (cuts, teleports, resizes)

    public TemporalAntiAliasing(GraphicsDevice device, FullScreenTriangle triangle, Effect temporalEffect)
    {
        _device = device;
        _triangle = triangle;
        _effect = temporalEffect;
        var p = temporalEffect.Parameters;
        _scene = p["Scene"];
        _depth = p["SceneDepth"];
        _motion = p["Motion"];
        _history = p["History"];
        _trust = p["HistoryTrust"];
        _texel = p["TexelSize"];
        _outputSize = p["OutputSize"];
        _jitterParams = p["JitterParams"];
        _right = p["CameraRight"];
        _up = p["CameraUp"];
        _forward = p["CameraForward"];
        _tan = p["TanHalfFov"];
        _prevClip = p["CurrentToPreviousClip"];
        _blend = p["BlendParams"];
        _clip = p["ClipParams"];
    }

    /// <summary>The resolved linear HDR image of the last <see cref="Resolve"/> (output resolution when upsampling).</summary>
    public RenderTarget2D? Resolved => _resolved;

    /// <summary>Drops the history: the next frame starts from its own (filtered) samples.</summary>
    public void Invalidate() => _historyValid = false;

    /// <summary>
    /// Resolves <paramref name="targets"/> (jittered scene, linear depth, motion) against the history and
    /// returns the resolved image. <paramref name="currentToPreviousClip"/> maps this frame's
    /// camera-relative positions to the previous frame's clip space (unjittered);
    /// <paramref name="preExposureRatio"/> rescales the stored history to this frame's pre-exposure.
    /// </summary>
    /// <remarks>
    /// With <paramref name="outputWidth"/> × <paramref name="outputHeight"/> larger than the render size the resolve
    /// upsamples (TAAU): history and result are at the output size and the jittered render samples are gathered
    /// per output pixel, so a render scale below 1 needs no separate resampling and keeps sub-pixel detail stable.
    /// </remarks>
    public RenderTarget2D Resolve(RenderContext ctx, HdrTargets targets, Matrix currentToPreviousClip, float preExposureRatio,
                                  int outputWidth = 0, int outputHeight = 0)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(targets);
        bool upsample = outputWidth > targets.Width && outputHeight > targets.Height;
        int width = upsample ? outputWidth : targets.Width, height = upsample ? outputHeight : targets.Height;
        EnsureSize(width, height);
        int previous = _index;
        _index ^= 1;

        var view = ctx.View;
        float tanY = MathF.Tan(ctx.FieldOfView * 0.5f);
        var m = currentToPreviousClip;
        _scene?.SetValue(targets.SceneColor);
        _depth?.SetValue(targets.LinearDepth);
        _motion?.SetValue(targets.Motion);
        _history?.SetValue(_histories[previous]);
        _trust?.SetValue(_trusts[previous]);
        _texel?.SetValue(new Vector4(1f / targets.Width, 1f / targets.Height, targets.Width, targets.Height));
        _outputSize?.SetValue(new Vector4(1f / width, 1f / height, width, height));
        _jitterParams?.SetValue(new Vector4(ctx.JitterPixels.X, ctx.JitterPixels.Y, FilterSharpness, upsample ? 1f : 0f));
        _right?.SetValue(new Vector3(view.M11, view.M21, view.M31));
        _up?.SetValue(new Vector3(view.M12, view.M22, view.M32));
        _forward?.SetValue(new Vector3(-view.M13, -view.M23, -view.M33));
        _tan?.SetValue(new Vector2(tanY * ctx.AspectRatio, tanY));
        _prevClip?.SetValue(m);
        // Right after a cut the history holds one frame: average the next ones in at 1 / (n + 1) (a running mean of
        // the jittered frames) until the exponential weights take over, instead of creeping at 4 % from the first
        // frame's aliasing (≈ 25 frames to settle).
        _framesSinceReset = _historyValid ? _framesSinceReset + 1 : 0;
        float ramp = 1f / (_framesSinceReset + 1);
        _blend?.SetValue(new Vector4(MathF.Max(RestWeight, ramp), MathF.Max(MovingWeight, ramp), MovingSpeed, _historyValid ? 1f : 0f));
        _clip?.SetValue(new Vector4(VarianceGamma, float.IsFinite(preExposureRatio) ? preExposureRatio : 1f, DepthTolerance, StillGammaScale));

        _device.SetRenderTargets(_bindings[_index]);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _triangle.Draw(_effect);
        _device.DepthStencilState = DepthStencilState.Default;
        _historyValid = true;
        return _resolved!;
    }

    private void EnsureSize(int width, int height)
    {
        if (_resolved is not null && _resolved.Width == width && _resolved.Height == height)
            return;
        ReleaseTargets();
        for (int i = 0; i < 2; i++)
        {
            var history = new RenderTarget2D(_device, width, height, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
            _device.SetRenderTarget(history);
            _device.Clear(Color.Transparent); // no NaN/Inf from fresh memory in the first lookups
            _histories[i] = history;
            var trust = new RenderTarget2D(_device, width, height, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
            _device.SetRenderTarget(trust);
            _device.Clear(Color.Transparent); // no trust; the first resolve (history invalid) writes full trust
            _trusts[i] = trust;
        }
        _resolved = new RenderTarget2D(_device, width, height, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        for (int i = 0; i < 2; i++)
        {
            _bindings[i][0] = new RenderTargetBinding(_histories[i]);
            _bindings[i][1] = new RenderTargetBinding(_resolved);
            _bindings[i][2] = new RenderTargetBinding(_trusts[i]);
        }
        _historyValid = false;
    }

    public void Dispose() => ReleaseTargets();

    private void ReleaseTargets()
    {
        for (int i = 0; i < 2; i++)
        {
            _histories[i]?.Dispose();
            _histories[i] = null;
            _trusts[i]?.Dispose();
            _trusts[i] = null;
        }
        _resolved?.Dispose();
        _resolved = null;
    }
}
