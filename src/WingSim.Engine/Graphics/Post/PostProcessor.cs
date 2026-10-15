using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Environment.Celestial;

namespace WingSim.Engine.Graphics.Post;

/// <summary>
/// HDR → display chain, all on the GPU and without read-back stalls:
/// <list type="number">
/// <item>bloom pyramid (dual filter, 6 levels, Karis average on the first);</item>
/// <item>auto exposure: centre-weighted log luminance of bloom level 3 → 64×32 → … → 1×1, then a 1×1
/// EV100 adaptation step (ping-pong) whose target blends in the incident-light reading by day;</item>
/// <item>bloom upsample (each level alpha-blended into the next larger one);</item>
/// <item>tonemap pass: [CAS sharpening after TAA] exposure/PreExposure, white balance, mesopic shift,
/// display transform (<see cref="DisplayTransform"/>), sRGB, dither → RGBA8 (or straight to the output with TAA or no AA);</item>
/// <item>FXAA or SMAA → back buffer (or the given target).</item>
/// </list>
/// The input is the HDR scene at the output resolution: after the TAA resolve and the render-scale
/// resampling, so bloom and the exposure meter see the stable image.
/// </summary>
public sealed class PostProcessor : IDisposable
{
    public const int BloomLevels = 6;
    private const int MeterLevel = 2; // 1/8 resolution feeds the exposure meter

    /// <summary>Meter/adapt iterations on a snap (start-up, time jumps): converges the night highlight cap.</summary>
    private const int SnapIterations = 6;

    /// <summary>Share of each wider level when folding the pyramid: larger = wider, softer veil.</summary>
    private const float BloomSpread = 0.6f;

    private readonly GraphicsDevice _device;
    private readonly FullScreenTriangle _triangle;
    private readonly Effect _bloom, _exposure, _final;
    private readonly EffectTechnique _downKaris, _down, _up, _logLuminance, _reduce, _adapt, _tonemap, _fxaa;
    private readonly EffectParameter? _bloomSource, _bloomTexel, _bloomWeight;
    private readonly EffectParameter? _expSource, _expPrevious, _expTexel, _expPreExposure, _expAspect, _expDt, _expSnap, _expTauUp, _expTauDown, _expMin, _expMax, _expDirect, _expDiffuse, _expIncident, _expFixed, _expCloudParams, _expMeterRadius;
    private readonly EffectParameter? _finScene, _finBloom, _finExposure, _finLdr, _finWb, _finPreExposure, _finBloomStrength, _finBloomNorm, _finBias, _finTonemapper, _finLook, _finDebug, _finScreen, _finFrame, _finSharpness;
    private readonly Smaa _smaa;
    private readonly RenderTarget2D[] _bloomChain = new RenderTarget2D[BloomLevels];
    private readonly RenderTarget2D?[] _meterChain = new RenderTarget2D?[MeterLevel + 1]; // CaptureMeterSource
    private readonly RenderTarget2D[] _meter = new RenderTarget2D[4];   // 64×32, 16×8, 4×2, 1×1
    private readonly RenderTarget2D[] _adapted = new RenderTarget2D[2];
    private RenderTarget2D? _ldr;
    private int _width, _height, _adaptIndex, _frame;
    private bool _snap = true;

    public PostProcessor(GraphicsDevice device, FullScreenTriangle triangle, Effect bloom, Effect exposure, Effect final, Effect smaa)
    {
        _device = device;
        _triangle = triangle;
        _bloom = bloom;
        _exposure = exposure;
        _final = final;
        _downKaris = bloom.Techniques["DownsampleKaris"];
        _down = bloom.Techniques["Downsample"];
        _up = bloom.Techniques["Upsample"];
        _logLuminance = exposure.Techniques["LogLuminance"];
        _reduce = exposure.Techniques["Reduce"];
        _adapt = exposure.Techniques["Adapt"];
        _tonemap = final.Techniques["Tonemap"];
        _fxaa = final.Techniques["Fxaa"];

        var b = bloom.Parameters;
        _bloomSource = b["Source"];
        _bloomTexel = b["SourceTexel"];
        _bloomWeight = b["Weight"];
        var e = exposure.Parameters;
        _expSource = e["Source"];
        _expPrevious = e["Previous"];
        _expTexel = e["SourceTexel"];
        _expPreExposure = e["PreExposure"];
        _expAspect = e["AspectRatio"];
        _expDt = e["DeltaTime"];
        _expSnap = e["Snap"];
        _expTauUp = e["TauBrighter"];
        _expTauDown = e["TauDarker"];
        _expMin = e["MinEv"];
        _expMax = e["MaxEv"];
        _expDirect = e["DirectIlluminance"];
        _expDiffuse = e["DiffuseIlluminance"];
        _expIncident = e["IncidentWeight"];
        _expFixed = e["FixedEv"];
        _expCloudParams = e["CloudShadowParams"];
        _expMeterRadius = e["MeterRadius"];
        var f = final.Parameters;
        _finScene = f["Scene"];
        _finBloom = f["Bloom"];
        _finExposure = f["Exposure"];
        _finLdr = f["Ldr"];
        _finWb = f["WhiteBalance"];
        _finPreExposure = f["PreExposure"];
        _finBloomStrength = f["BloomStrength"];
        _finBloomNorm = f["BloomNormalization"];
        _finBias = f["ExposureBias"];
        _finTonemapper = f["Tonemapper"];
        _finLook = f["LookParams"];
        _finDebug = f["DebugEv"];
        _finScreen = f["ScreenSize"];
        _finFrame = f["FrameIndex"];
        _finSharpness = f["Sharpness"];
        _smaa = new Smaa(device, triangle, smaa);

        int w = 64, h = 32;
        for (int i = 0; i < _meter.Length; i++)
        {
            _meter[i] = new RenderTarget2D(device, w, h, false, SurfaceFormat.HalfVector4, DepthFormat.None);
            w = Math.Max(1, w / 4);
            h = Math.Max(1, h / 4);
        }
        for (int i = 0; i < 2; i++)
            _adapted[i] = new RenderTarget2D(device, 1, 1, false, SurfaceFormat.Vector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
    }

    /// <summary>Times the FXAA/SMAA step when set (see <see cref="GpuProfiler"/>).</summary>
    public GpuProfiler? Profiler { get; set; }

    /// <summary>
    /// The scene of this frame was already sharpened (FSR 1's RCAS after its upscale): the tonemap pass skips its own
    /// contrast-adaptive sharpening, which would otherwise sharpen twice.
    /// </summary>
    public bool SceneSharpened { get; set; }

    /// <summary>The adapted EV100 texture (1×1, R32F) of the last frame.</summary>
    public Texture2D AdaptedEv => _adapted[_adaptIndex];

    /// <summary>Makes the next frame adopt the metered exposure instantly (start-up, time jumps, camera cuts).</summary>
    public void SnapExposure() => _snap = true;

    /// <summary>
    /// Adaptation time constant used in both directions instead of the settings' while set, s: a host showing the result
    /// of an edit (the flight set-up's time and weather) settles the exposure within about a second without snapping it
    /// to each frame, which would follow every flash of the aircraft's strobes.
    /// </summary>
    public float? AdaptationOverride { get; set; }

    /// <summary><see cref="SnapExposure"/>, and the dither pattern restarts from its first frame.</summary>
    public void RestartSequences()
    {
        _snap = true;
        _frame = 0;
    }

    private bool _bloomCaptured, _meterCaptured;

    /// <summary>
    /// Takes the exposure meter's input from <paramref name="rawScene"/>, the jittered frame before the TAA resolve,
    /// down to the meter's 1/8 resolution (same filters as the bloom chain). The resolve keeps a lamp lens a few
    /// pixels across at a fraction of its luminance (the history clip cuts what one jittered frame shows at full
    /// brightness), and at night the meter's lit-level reading follows those few pixels: with TAA it read 2.3 EV
    /// darker than the same frame without, exposed the night 5× too bright and washed it olive (the skyglow and the
    /// lamp-lit haze lifted to mid-grey). The raw frame carries the lamps' full energy whatever the anti-aliasing.
    /// <paramref name="outputWidth"/> × <paramref name="outputHeight"/> is the post chain's size.
    /// </summary>
    public void CaptureMeterSource(Texture2D rawScene, int outputWidth, int outputHeight)
    {
        ArgumentNullException.ThrowIfNull(rawScene);
        EnsureSize(outputWidth, outputHeight);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        Texture2D source = rawScene;
        for (int i = 0; i <= MeterLevel; i++)
        {
            var target = _meterChain[i]!;
            _device.SetRenderTarget(target);
            _bloom.CurrentTechnique = i == 0 ? _downKaris : _down;
            _bloomSource?.SetValue(source);
            _bloomTexel?.SetValue(new Vector2(1f / source.Width, 1f / source.Height));
            _triangle.Draw(_bloom);
            source = target;
        }
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = RasterizerState.CullCounterClockwise;
        _meterCaptured = true;
    }

    /// <summary>
    /// Takes the bloom chain's first level (and with it the exposure meter's input) from
    /// <paramref name="scene"/> now, before the light sprites are drawn into it: the sprites carry their own
    /// glare (the CIE 146 point-spread function of Lights/Glare.fxh), and blooming them again put a second,
    /// wider ball of light around every close lamp. The next <see cref="Process"/> continues the chain from
    /// this level. <paramref name="outputWidth"/> × <paramref name="outputHeight"/> is the post chain's size.
    /// </summary>
    public void CaptureBloomSource(Texture2D scene, int outputWidth, int outputHeight)
    {
        ArgumentNullException.ThrowIfNull(scene);
        EnsureSize(outputWidth, outputHeight);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.SetRenderTarget(_bloomChain[0]);
        _bloom.CurrentTechnique = _downKaris;
        _bloomSource?.SetValue(scene);
        _bloomTexel?.SetValue(new Vector2(1f / scene.Width, 1f / scene.Height));
        _triangle.Draw(_bloom);
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = RasterizerState.CullCounterClockwise;
        _bloomCaptured = true;
    }

    /// <summary>
    /// Runs the chain on <paramref name="scene"/> (HDR, pre-exposed, output resolution) and writes the
    /// display image to <paramref name="output"/> (null = back buffer).
    /// </summary>
    public void Process(RenderContext ctx, Texture2D scene, PostSettings settings, float dt, RenderTarget2D? output)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(settings);
        EnsureSize(scene.Width, scene.Height);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;

        // 1. Bloom downsample chain (its first level already taken without the light sprites, if captured).
        Texture2D source = scene;
        int firstLevel = 0;
        if (_bloomCaptured)
        {
            source = _bloomChain[0];
            firstLevel = 1;
            _bloomCaptured = false;
        }
        for (int i = firstLevel; i < BloomLevels; i++)
        {
            _device.SetRenderTarget(_bloomChain[i]);
            _bloom.CurrentTechnique = i == 0 ? _downKaris : _down;
            _bloomSource?.SetValue(source);
            _bloomTexel?.SetValue(new Vector2(1f / source.Width, 1f / source.Height));
            _triangle.Draw(_bloom);
            source = _bloomChain[i];
        }

        // 2. Exposure metering and adaptation. The log pass caps night highlights relative to the last
        // adapted value, so it reads the previous adaptation too; a snap therefore iterates a few times
        // to reach the fixed point instead of adopting a value metered against a stale adaptation.
        _expPreExposure?.SetValue(ctx.PreExposure);
        _expAspect?.SetValue(ctx.AspectRatio);
        _expDt?.SetValue(dt);
        _expTauUp?.SetValue(AdaptationOverride ?? settings.AdaptationBrighter);
        _expTauDown?.SetValue(AdaptationOverride ?? settings.AdaptationDarker);
        _expMin?.SetValue((float)Photometry.MinEv100);
        _expMax?.SetValue((float)Photometry.MaxEv100);
        _expSnap?.SetValue(_snap ? 1f : 0f);
        _expDirect?.SetValue(ctx.DirectHorizontalIlluminance);
        _expDiffuse?.SetValue(ctx.DiffuseHorizontalIlluminance);
        // At low sun the horizontal incident reading stops describing the frame (sky glow, grazing light):
        // hand over to the reflected reading between 20° and 5° of solar elevation.
        float sunElevation = MathF.Asin(Math.Clamp(ctx.SunDirection.Y, -1f, 1f)) * (180f / MathF.PI);
        float lowSun = Math.Clamp((sunElevation - 5f) / 15f, 0f, 1f);
        _expIncident?.SetValue(Math.Clamp(settings.IncidentMetering, 0f, 1f) * lowSun * lowSun * (3f - 2f * lowSun));
        _expFixed?.SetValue(settings.FixedEv100 ?? -1000f);
        // The incident reading averages the cloud shadows over about the ground the meter sees: five times
        // the camera's height above it (the ground under the lighting focus; MSL height without one).
        float aboveGround = ctx.Lighting is { } lit && lit.GroundBounce != Vector4.Zero ? -lit.GroundBounce.X : ctx.CameraAltitude;
        _expMeterRadius?.SetValue(Math.Clamp(5f * aboveGround, 200f, 8000f));
        if (ctx.Lighting?.CloudShadows is { } clouds)
            clouds.ApplyShadowParameters(_exposure);
        else
            _expCloudParams?.SetValue(Vector4.Zero);
        int meterPasses = _snap ? SnapIterations : 1;
        for (int pass = 0; pass < meterPasses; pass++)
        {
            _expPrevious?.SetValue(_adapted[_adaptIndex]);
            source = _meterCaptured ? _meterChain[MeterLevel]! : _bloomChain[MeterLevel];
            for (int i = 0; i < _meter.Length; i++)
            {
                var target = _meter[i];
                _device.SetRenderTarget(target);
                _exposure.CurrentTechnique = i == 0 ? _logLuminance : _reduce;
                _expSource?.SetValue(source);
                // Log pass: taps a quarter destination texel apart; reduce passes: one source texel.
                _expTexel?.SetValue(i == 0
                    ? new Vector2(0.5f / target.Width, 0.5f / target.Height)
                    : new Vector2(1f / source.Width, 1f / source.Height));
                _triangle.Draw(_exposure);
                source = target;
            }
            int next = 1 - _adaptIndex;
            _device.SetRenderTarget(_adapted[next]);
            _exposure.CurrentTechnique = _adapt;
            _expSource?.SetValue(_meter[^1]);
            _triangle.Draw(_exposure);
            _adaptIndex = next;
        }
        _snap = false;
        _meterCaptured = false;

        // 3. Bloom upsample: each level blended into the next larger one (convex combination).
        _device.BlendState = BlendState.NonPremultiplied;
        _bloom.CurrentTechnique = _up;
        _bloomWeight?.SetValue(BloomSpread);
        for (int i = BloomLevels - 1; i > 0; i--)
        {
            _device.SetRenderTarget(_bloomChain[i - 1]);
            _bloomSource?.SetValue(_bloomChain[i]);
            _bloomTexel?.SetValue(new Vector2(1f / _bloomChain[i].Width, 1f / _bloomChain[i].Height));
            _triangle.Draw(_bloom);
        }
        _device.BlendState = BlendState.Opaque;

        // 4. Tonemap into 8 bits (luma in alpha for FXAA); straight to the output when no filter follows.
        var aa = settings.AntiAliasing;
        bool postFilter = aa is AntiAliasingMode.Fxaa or AntiAliasingMode.Smaa;
        _device.SetRenderTarget(postFilter ? _ldr : output);
        _final.CurrentTechnique = _tonemap;
        _finScene?.SetValue(scene);
        _finSharpness?.SetValue(aa == AntiAliasingMode.Taa && !SceneSharpened ? settings.TaaSharpness : 0f);
        _finBloom?.SetValue(_bloomChain[0]);
        _finExposure?.SetValue(_adapted[_adaptIndex]);
        var wb = WhiteBalanceMatrix(ctx, settings.WhiteBalance);
        _finWb?.SetValue(wb);
        _finPreExposure?.SetValue(ctx.PreExposure);
        _finBloomStrength?.SetValue(settings.BloomStrength);
        _finBloomNorm?.SetValue(1f);
        _finBias?.SetValue(settings.ExposureBias);
        _finTonemapper?.SetValue((float)settings.Tonemapper);
        var look = settings.LookParameters;
        _finLook?.SetValue(new Vector4((float)look.Contrast, (float)look.Shoulder, (float)look.PathToWhite, (float)look.Saturation));
        _finDebug?.SetValue(settings.DebugEv ? 1f : 0f);
        _finScreen?.SetValue(new Vector2(_width, _height));
        _finFrame?.SetValue((float)(_frame++ % 64));
        _triangle.Draw(_final);

        // 5. FXAA or SMAA on the tonemapped image.
        if (postFilter)
            Profiler?.Begin(GpuSection.PostAntiAliasing);
        if (aa == AntiAliasingMode.Fxaa)
        {
            _device.SetRenderTarget(output);
            _final.CurrentTechnique = _fxaa;
            _finLdr?.SetValue(_ldr);
            _triangle.Draw(_final);
        }
        else if (aa == AntiAliasingMode.Smaa)
        {
            _smaa.Apply(_ldr!, output);
        }
        if (postFilter)
            Profiler?.End(GpuSection.PostAntiAliasing);
        _device.DepthStencilState = DepthStencilState.Default;
    }

    /// <summary>
    /// White-balance matrix of the final pass (linear sRGB → linear sRGB, row-vector convention) for the
    /// policy <paramref name="mode"/>: see <see cref="WhiteBalanceMode"/>.
    /// </summary>
    public static Matrix WhiteBalanceMatrix(RenderContext ctx, WhiteBalanceMode mode)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var wb = mode switch
        {
            WhiteBalanceMode.Adaptive => Colorimetry.WhiteBalance(ctx.SceneIlluminant,
                Math.Max(0.3 + 0.3 * WingSim.Core.Mathematics.MathUtil.SmoothStep(0, 20 * WingSim.Core.Mathematics.MathUtil.DegToRad, Math.Asin(Math.Clamp(ctx.SunDirection.Y, -1f, 1f))),
                    0.8 * Math.Clamp(ctx.LampAdaptation, 0f, 1f))),
            WhiteBalanceMode.Illuminant => Colorimetry.WhiteBalance(ctx.SceneIlluminant, 1),
            // Daylight camera; under a floodlit apron (photopic lamp light) it re-balances towards the lamps by
            // 0.8 × LampAdaptation, as a camera's auto white balance or the adapted eye does: concrete reads grey.
            _ => Colorimetry.WhiteBalance(LampMix(ctx.DaylightIlluminant, ctx.SceneIlluminant, 0.8 * Math.Clamp(ctx.LampAdaptation, 0f, 1f)), 1),
        };
        return new Matrix(
            (float)wb.M11, (float)wb.M21, (float)wb.M31, 0,
            (float)wb.M12, (float)wb.M22, (float)wb.M32, 0,
            (float)wb.M13, (float)wb.M23, (float)wb.M33, 0,
            0, 0, 0, 1);
    }

    /// <summary>Chromaticity a share <paramref name="t"/> of the way from <paramref name="a"/> to <paramref name="b"/> (CIE xy, linear: small steps).</summary>
    private static (double X, double Y) LampMix((double X, double Y) a, (double X, double Y) b, double t) =>
        (a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private void EnsureSize(int width, int height)
    {
        if (width == _width && height == _height && _ldr is not null)
            return;
        _width = width;
        _height = height;
        _ldr?.Dispose();
        _ldr = new RenderTarget2D(_device, width, height, false, SurfaceFormat.Color, DepthFormat.None);
        int w = width, h = height;
        for (int i = 0; i < BloomLevels; i++)
        {
            w = Math.Max(1, w / 2);
            h = Math.Max(1, h / 2);
            _bloomChain[i]?.Dispose();
            _bloomChain[i] = new RenderTarget2D(_device, w, h, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
            if (i <= MeterLevel)
            {
                _meterChain[i]?.Dispose();
                _meterChain[i] = new RenderTarget2D(_device, w, h, false, SurfaceFormat.HalfVector4, DepthFormat.None);
            }
        }
        _snap = true;
    }

    public void Dispose()
    {
        _smaa.Dispose();
        _ldr?.Dispose();
        foreach (var t in _bloomChain)
            t?.Dispose();
        foreach (var t in _meterChain)
            t?.Dispose();
        foreach (var t in _meter)
            t.Dispose();
        foreach (var t in _adapted)
            t.Dispose();
    }
}
