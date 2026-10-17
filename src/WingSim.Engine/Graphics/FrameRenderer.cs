using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Lighting;
using WingSim.Engine.Graphics.Lights;
using WingSim.Engine.Graphics.Post;

namespace WingSim.Engine.Graphics;

/// <summary>The world content drawn into the HDR scene by <see cref="FrameRenderer"/>.</summary>
public interface IFrameScene
{
    /// <summary>
    /// The object the lighting concentrates on (focus shadow cascade, IBL probe), or null. Called first
    /// in the frame; positions are camera-relative for this frame's <see cref="RenderContext"/>.
    /// </summary>
    LightingFocus? GetLightingFocus(RenderContext ctx);

    /// <summary>
    /// Uploads per-frame constants into the scene's effects (through <see cref="SceneUniforms"/>). Called
    /// once lighting is prepared (<c>ctx.Lighting</c> is set) and the shadow maps are drawn, before any
    /// other pass.
    /// </summary>
    void BeginFrame(RenderContext ctx);

    /// <summary>
    /// Shadow casters for one shadow map (target and viewport bound, see <see cref="ShadowCasterPass"/>).
    /// Called before <see cref="BeginFrame"/>: casters need only their world transform and the pass matrix.
    /// Returns whether anything was drawn.
    /// </summary>
    bool DrawShadowCasters(RenderContext ctx, in ShadowCasterPass pass);

    /// <summary>
    /// The opaque geometry again, at half resolution, writing view depth (COLOR0, R32F) and the
    /// render-space normal (COLOR1, RGBA8) for GTAO: <c>MakePrepassOutput</c> in Lighting.fxh.
    /// </summary>
    void DrawDepthPrepass(RenderContext ctx);

    /// <summary>Opaque geometry. Colour + linear-depth targets are bound (Model.fx techniques write both).</summary>
    void DrawOpaque(RenderContext ctx);

    /// <summary>Glass and other premultiplied transparents, after clouds. Colour target only.</summary>
    void DrawTransparent(RenderContext ctx);

    /// <summary>
    /// Motion vectors of moving objects for TAA (e.g. <see cref="ModelRenderer.DrawMotionVectors"/>), after
    /// the opaque pass, with <see cref="HdrTargets.Motion"/> and its own depth buffer bound and cleared
    /// (<see cref="HdrTargets.BeginMotionVectors"/>): depth-test among the moving objects, and reject
    /// fragments that <paramref name="sceneDepth"/> (linear view depth) shows hidden. Static geometry needs
    /// nothing: the resolve reprojects it from depth.
    /// </summary>
    void DrawMotionVectors(RenderContext ctx, Texture2D sceneDepth)
    {
    }
}

/// <summary>
/// Light sources drawn over the HDR scene after the TAA resolve (after the opaque scene without TAA), unjittered (the
/// airport's lights): the reconstruction filter would soften their sub-pixel cores. They are composited after the clouds
/// and the weather medium, so they apply those transmittances themselves
/// (<see cref="IVolumetricRenderer.ApplyTransmittanceParameters"/>), and they are hidden by the opaque depth (the frame's
/// linear depth by then holds the clouds' depth) through their occlusion history (<see cref="LampVisibility"/>).
/// </summary>
public interface IResolvedLightSource
{
    /// <summary>
    /// Updates the sources' occlusion history (<paramref name="visibility"/>'s atlas is bound) against
    /// <paramref name="opaqueDepth"/>, for a target of <paramref name="width"/> × <paramref name="height"/> (the image
    /// <see cref="DrawResolved"/> then draws into).
    /// </summary>
    void DrawVisibility(RenderContext ctx, LampVisibility visibility, int width, int height, Texture2D opaqueDepth, Action<Effect> applyTransmittance);

    /// <summary>
    /// Draws into the bound <paramref name="target"/> (pre-exposed radiance, additive). <paramref name="applyTransmittance"/>
    /// sets the clouds' and the medium's transmittance parameters on an effect.
    /// </summary>
    void DrawResolved(RenderContext ctx, RenderTarget2D target, Texture2D opaqueDepth, Action<Effect> applyTransmittance, LampVisibility visibility);
}

/// <summary>What a volumetric renderer receives each frame (see <see cref="IVolumetricRenderer"/>).</summary>
/// <param name="Context">Camera, matrices and pre-exposed lighting (sun, ambient, sky tables, PreExposure).</param>
/// <param name="LinearDepth">R32F view depth of the opaque scene in metres (1e9 = sky); not bound while the hook runs.</param>
/// <param name="Width">Scene width in pixels.</param>
/// <param name="Height">Scene height in pixels.</param>
/// <param name="DeltaTime">Frame time, s (temporal reprojection).</param>
public readonly record struct VolumetricFrameInputs(RenderContext Context, Texture2D LinearDepth, int Width, int Height, float DeltaTime)
{
    /// <summary>
    /// The TAA's motion target (screen motion of moving objects, <see cref="HdrTargets.NoMotion"/> elsewhere), or null
    /// without TAA: the clouds write their own motion (camera and wind) where they hide the scene.
    /// </summary>
    public RenderTarget2D? Motion { get; init; }

    /// <summary>
    /// The HDR scene colour the composite blends onto (bound when <see cref="IVolumetricRenderer.Composite"/> runs), so
    /// a renderer can bind it together with <see cref="Motion"/> and write both in one pass.
    /// </summary>
    public RenderTarget2D? SceneColor { get; init; }
}

/// <summary>What a <see cref="ISceneCompute"/> receives each frame.</summary>
/// <param name="Context">Camera, matrices and pre-exposed lighting of the frame.</param>
/// <param name="LinearDepth">R32F view depth of the opaque scene in metres (1e9 = sky), complete; not bound while the hook runs.</param>
/// <param name="Width">Scene width in pixels (the size of <paramref name="LinearDepth"/>).</param>
/// <param name="Height">Scene height in pixels.</param>
public readonly record struct SceneComputeInputs(RenderContext Context, Texture2D LinearDepth, int Width, int Height);

/// <summary>
/// Hook for work on the finished opaque scene before the clouds: compute dispatches (the MonoGame fork's
/// <see cref="GraphicsDevice.Dispatch"/>) and the passes around them, in the frame's own command buffer, so they read what
/// the raster passes wrote just before and the passes after them read what they wrote (research 14 R2: the ray-traced
/// effects; today <see cref="Compute.ComputeProbe"/>, the check of that path). Null by default: the frame is then exactly
/// what it was before the hook existed.
/// </summary>
public interface ISceneCompute
{
    /// <summary>
    /// Runs after the opaque scene and its motion vectors. It may change render targets and any device state; the frame
    /// restores the blend, depth and rasterizer states and binds its own targets afterwards.
    /// </summary>
    void Run(in SceneComputeInputs inputs);
}

/// <summary>
/// Hook for the volumetric cloud renderer (workstream E, <c>Graphics/Clouds</c>). The frame calls
/// <see cref="Render"/> after the opaque scene exists (so the linear depth is complete), then rebinds
/// the HDR colour target and calls <see cref="Composite"/>; transparents, the lens-flare visibility test
/// (which therefore sees cloud occlusion), bloom and exposure come afterwards.
/// </summary>
public interface IVolumetricRenderer
{
    /// <summary>
    /// Renders into the renderer's own targets (e.g. ¼ resolution + temporal reprojection). It may change
    /// render targets and any device state; the frame restores what it needs afterwards.
    /// </summary>
    void Render(in VolumetricFrameInputs inputs);

    /// <summary>
    /// Composites onto the bound HDR scene colour (RGBA16F, pre-exposed radiance; depth/stencil attached
    /// but must not be written). Expected blend: premultiplied, dst = dst · T + L · PreExposure
    /// (ColorSourceBlend = One, ColorDestinationBlend = SourceAlpha with T in alpha, or InverseSourceAlpha with 1 − T).
    /// </summary>
    void Composite(in VolumetricFrameInputs inputs);

    /// <summary>
    /// Sets the <c>CloudShadow*</c> parameters of <c>Atmosphere/CloudShadow.hlsli</c> on a lit effect, so the scene
    /// shaders multiply the direct sun by the clouds' transmittance (the cascades of the previous frame).
    /// </summary>
    void ApplyShadowParameters(Effect effect);

    /// <summary>
    /// The optical depth from the camera towards the sun's and the Moon's discs, in slices (64 × 2, rows the sun and the
    /// Moon; <c>Atmosphere/BodyTransmittance.hlsli</c>), valid after this frame's <see cref="Render"/>, or null (no clouds:
    /// the frame uses 0).
    /// </summary>
    Texture2D? BodyOpticalDepth => null;

    /// <summary>
    /// Sets this renderer's share of the transmittance from the camera to a light source on an effect that draws
    /// after the anti-aliasing resolve, where the composite no longer covers it: the clouds' <c>CloudTransmittance*</c>
    /// (Atmosphere/CloudTransmittance.hlsli), the medium's <c>FogParams</c>/<c>PrecipParams</c> (Atmosphere/Medium.hlsli).
    /// Valid after this frame's <see cref="Render"/>; does nothing by default.
    /// </summary>
    void ApplyTransmittanceParameters(Effect effect)
    {
    }

    /// <summary>
    /// The column transport of the light under and inside the cloud layers (research 14 N1 §3.2), which the
    /// image-based lighting builds its environment and diffuse light from, or null without clouds.
    /// </summary>
    Clouds.CloudColumn? Column => null;

    /// <summary>The cloud layers drawn, or null.</summary>
    WingSim.Environment.Weather.CloudLayers? Layers => null;

    /// <summary>
    /// Lowers the frame's linear depth where this renderer hides the scene (its representative depth, so the TAA
    /// resolve reprojects its pixels with it). Called after every volumetric pass of the frame has read the opaque
    /// depth (the weather medium integrates up to it); may change the render target. Does nothing by default.
    /// </summary>
    void MergeDepth(in VolumetricFrameInputs inputs)
    {
    }

    /// <summary>
    /// Sets this renderer's weather medium field on an effect that integrates it itself (the image-based lighting's
    /// environment: <c>Atmosphere/WeatherField.hlsli</c>, MEDIUM_CONSTANTS and WEATHER_FIELD_CONSTANTS), as of the last
    /// frame. Does nothing by default.
    /// </summary>
    void ApplyMediumParameters(Effect effect)
    {
    }

    /// <summary>Changes when the medium field changes kind or strength (what <see cref="ApplyMediumParameters"/> sets); 0 by default.</summary>
    int MediumVersion => 0;

    /// <summary>Forgets the temporal history (camera cuts, teleports): the next frame starts from fresh samples.</summary>
    void InvalidateHistory()
    {
    }

    /// <summary>
    /// Forgets the history and restarts the per-frame sequences (jitter phases, frame counters) from zero: see
    /// <see cref="FrameRenderer.RestartTemporalSequences"/>.
    /// </summary>
    void RestartSequences() => InvalidateHistory();
}

/// <summary>
/// Something drawn over the resolved HDR scene after anti-aliasing, unjittered (precipitation particles,
/// smoke, windscreen rain): soft or fast-moving effects that must not enter the TAA history. The target is
/// bound; <paramref name="linearDepth"/> (view depth, m, clouds included) is for manual depth tests.
/// </summary>
public interface ISceneOverlay
{
    /// <summary>Draws into the bound <paramref name="target"/> (pre-exposed radiance).</summary>
    void Draw(RenderContext ctx, RenderTarget2D target, Texture2D linearDepth, float dt);
}

/// <summary>
/// The frame graph. Every pass renders into the HDR scene in photometric units with pre-exposure; the
/// only display transform is the final post pass:
/// <code>
/// 0 Lighting     IBL refresh (when the sky changed) · sun shadow maps · ½-res depth pre-pass + GTAO · local light
///                tiled culling against the pre-pass depth (SceneLighting, LocalLightGrid)
/// 1 Sky          MRT colour+depth  sky-view tables, skyglow                 (SkyRenderer)
/// 2 Celestial    colour, additive  stars (BSC5)                             (CelestialRenderer)
/// 3 Opaque       MRT colour+depth  ground, runway, aircraft: lit with the shadows, IBL, AO (IFrameScene.DrawOpaque)
///   Motion (TAA) MRT +motion       screen motion of moving objects          (IFrameScene.DrawMotionVectors)
///   Compute      hook              dispatches over the opaque scene; none by default (ISceneCompute)
/// 4 Volumetrics  hook              clouds render + composite                (IVolumetricRenderer)
///   Discs        colour, additive, depth-tested at the far plane: the solar disc and the Moon, times the clouds'
///                                  exact transmittance towards them         (SkyRenderer, CelestialRenderer)
///   Atmosphere   hook              fog, precipitation, god rays, light beams (IVolumetricRenderer, after the clouds,
///                                  over the opaque depth, seen through the clouds' transmittance function)
///   Depth merge  linear depth, min  the clouds' TAA depth                     (IVolumetricRenderer.MergeDepth)
/// 5 Transparent  MRT, premult.     glass                                    (IFrameScene.DrawTransparent)
/// 6 TAA resolve  history + resolved HDR (TAA only; TAAU to the output size below scale 1) (TemporalAntiAliasing)
/// 7 Light sources occlusion history lamp sprites' and airport lights' (LampVisibility, jittered depth, 8-frame mean)
///                additive         lamp sprites, unjittered                 (LightSpriteRenderer, FrameLights)
///                                  airport lights, through clouds           (IResolvedLightSource, opaque depth copy)
///   Overlays     weather particles, smoke, windscreen rain, unjittered      (ISceneOverlay)
///   Lens flare   visibility 1×1 + glare/ghost sprites                       (LensFlare)
/// 8 Render scale HDR resample to the output size (scale ≠ 1)                (HdrResampler)
///                or FSR 1 EASU + RCAS below scale 1 (PostSettings.Upscaler) (FsrUpscaler)
/// 9 Post         bloom → GPU exposure → [CAS] tonemap/WB/sRGB/dither → FXAA|SMAA → back buffer (PostProcessor)
/// </code>
/// With TAA every scene pass rasterises with a sub-pixel jittered projection (<see cref="RenderContext.Jitter"/>,
/// Halton 2,3 over <see cref="TemporalMath.DefaultSampleCount"/> frames); screen-space overlays drawn after the
/// resolve use <see cref="RenderContext.UnjitteredViewProjection"/>. Passes 0–7 run at the render resolution
/// (output × <see cref="PostSettings.RenderScale"/>), 9 at the output resolution.
/// The HUD (SpriteBatch) is drawn by the caller afterwards, in display space. Local lights (aircraft
/// exterior lights, later airport lighting) are filled into <see cref="Lights"/> before <see cref="Render"/>:
/// a budget of them lights every surface through <c>ShadeSurface</c>, and all of them are drawn as sprites.
/// </summary>
public sealed class FrameRenderer : IDisposable
{
    private readonly GraphicsDevice _device;
    private readonly FullScreenTriangle _triangle;
    private readonly HdrTargets _targets;
    private readonly SceneLighting _lighting;
    private readonly SkyRenderer _sky;
    private readonly CelestialRenderer _celestial;
    private readonly LensFlare _flare;
    private readonly PostProcessor _post;
    private readonly LightSpriteRenderer _sprites;
    private readonly TemporalAntiAliasing _taa;
    private readonly HdrResampler _resampler;
    private readonly FsrUpscaler _fsr;
    private readonly LampVisibility _visibility;
    private readonly TemporalFrameHistory _history = new();
    private readonly Texture2D _clearBodies;   // the discs' optical depth without clouds: 0
    private AntiAliasingMode _lastMode;

    /// <param name="device">Graphics device.</param>
    /// <param name="loadEffect">Loads a compiled effect by name relative to Content/Shaders (e.g. "Sky").</param>
    public FrameRenderer(GraphicsDevice device, Func<string, Effect> loadEffect)
    {
        _device = device;
        _triangle = new FullScreenTriangle(device);
        _targets = new HdrTargets(device);
        _lighting = new SceneLighting(device, _triangle, loadEffect("Ibl"), loadEffect("Ao"), loadEffect("LightCull"));
        _sky = new SkyRenderer(device, loadEffect("Sky"), _triangle);
        _celestial = new CelestialRenderer(device, loadEffect("Celestial"));
        _flare = new LensFlare(device, loadEffect("PostLensFlare"), _triangle);
        _post = new PostProcessor(device, _triangle, loadEffect("PostBloom"), loadEffect("PostExposure"), loadEffect("PostFinal"), loadEffect("PostSmaa"));
        _sprites = new LightSpriteRenderer(device, loadEffect("Lights"));
        _visibility = new LampVisibility(device);
        _taa = new TemporalAntiAliasing(device, _triangle, loadEffect("PostTemporal"));
        _resampler = new HdrResampler(device, _triangle, loadEffect("PostResample"));
        _fsr = new FsrUpscaler(device, _triangle, loadEffect("PostFsr"));
        _applyTransmittance = ApplyTransmittance;
        _clearBodies = new Texture2D(device, 64, 2, false, SurfaceFormat.Single);
        _clearBodies.SetData(new float[64 * 2]);
    }

    private readonly Action<Effect> _applyTransmittance;   // cached: no delegate allocation per frame

    // The clouds' and then the medium's share of the transmittance to a light source (IResolvedLightSource).
    private void ApplyTransmittance(Effect effect)
    {
        Volumetrics?.ApplyTransmittanceParameters(effect);
        Atmosphere?.ApplyTransmittanceParameters(effect);
    }

    public PostSettings Settings { get; } = new();

    /// <summary>The tiled culling of the local lights (statistics for capture reports).</summary>
    public LocalLightGrid LocalLightGrid => _lighting.LocalLightGrid;

    /// <summary>Shadow, IBL and AO switches.</summary>
    public LightingSettings Lighting => _lighting.Settings;

    /// <summary>GPU timestamp profiler (<c>--gpu-timing</c>); null = off.</summary>
    public GpuProfiler? Profiler { get; set; }

    /// <summary>Compute work over the finished opaque scene, before the clouds (null = none, the default).</summary>
    public ISceneCompute? SceneCompute { get; set; }

    /// <summary>Volumetric cloud renderer hook (null = clear sky).</summary>
    public IVolumetricRenderer? Volumetrics { get; set; }

    /// <summary>Weather medium after the clouds: fog, precipitation, crepuscular rays, light beams (null = none).</summary>
    public IVolumetricRenderer? Atmosphere { get; set; }

    /// <summary>Post-resolve overlays (precipitation particles, smoke, windscreen), drawn in order.</summary>
    public List<ISceneOverlay> Overlays { get; } = [];

    /// <summary>Light sources drawn after the TAA resolve, or after the opaque scene without TAA (the airport's lights), or null.</summary>
    public IResolvedLightSource? ResolvedLights { get; set; }

    public HdrTargets Targets => _targets;

    /// <summary>
    /// Diagnostics (<c>--check-lamps</c>): keep copies of the HDR image (pre-exposed radiance, before bloom and the display
    /// transform) just before the light sources are drawn into it and just after (<see cref="LampLayer"/>), so their
    /// difference is exactly what the lamps added: not the scene, nor the lens flare and the overlays drawn later. Costs two
    /// full-screen copies per frame; off in normal play.
    /// </summary>
    public bool CaptureLampLayer { get; set; }

    /// <summary>The copies kept by <see cref="CaptureLampLayer"/> (before and after the lamps), or nulls.</summary>
    public (RenderTarget2D? Before, RenderTarget2D? After) LampLayer => (_lampLayer[0], _lampLayer[1]);

    private readonly RenderTarget2D?[] _lampLayer = new RenderTarget2D?[2];


    // CaptureLampLayer: copies the HDR image into the before (0) or after (1) target.
    private void CopyLampLayer(RenderTarget2D hdr, int which)
    {
        var copy = _lampLayer[which];
        if (copy is null || copy.Width != hdr.Width || copy.Height != hdr.Height)
        {
            copy?.Dispose();
            copy = _lampLayer[which] = new RenderTarget2D(_device, hdr.Width, hdr.Height, false, hdr.Format, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        }
        _resampler.Copy(hdr, copy);
    }

    /// <summary>This frame's local lights and light sprites; the scene fills it before <see cref="Render"/>.</summary>
    public FrameLights Lights { get; } = new();

    /// <summary>The airport's lights reflected by the aircraft at night (the IBL's local light layer), or null.</summary>
    public IEnvironmentLights? EnvironmentLights
    {
        get => _lighting.EnvironmentLights;
        set => _lighting.EnvironmentLights = value;
    }

    /// <summary>Whose optics make the lamps' halos: a camera lens (default) or the eye (<see cref="Lights.LightGlare"/>).</summary>
    public LightGlare LightGlare
    {
        get => _sprites.Glare;
        set => _sprites.Glare = value;
    }

    /// <summary>Adopt the metered exposure instantly on the next frame (start-up, time jumps, camera cuts).</summary>
    public void SnapExposure() => _post.SnapExposure();

    /// <summary>Overrides the exposure's adaptation time constant (both directions), s; null = the settings' (<see cref="PostProcessor.AdaptationOverride"/>).</summary>
    public float? AdaptationOverride
    {
        get => _post.AdaptationOverride;
        set => _post.AdaptationOverride = value;
    }

    /// <summary>
    /// Forgets the previous frame (camera cuts, teleports): TAA restarts from the current frame and motion
    /// vectors are zero for one frame.
    /// </summary>
    public void InvalidateHistory()
    {
        _history.Invalidate();
        _taa.Invalidate();
        _visibility.Invalidate();
        Volumetrics?.InvalidateHistory();
        Atmosphere?.InvalidateHistory();
    }

    /// <summary>
    /// <see cref="InvalidateHistory"/>, a fresh exposure, and every per-frame sequence (TAA jitter, cloud and fog
    /// jitter phases, dither frame) restarted from zero, so the next frame renders as the first frame of a run
    /// would. Capture runs call it once the terrain has streamed in: the frames rendered while it streams depend
    /// on the machine's load, and with them the jitter phase each counted frame got, so two identical runs
    /// differed on every edge and in the TAA's convergence.
    /// </summary>
    public void RestartTemporalSequences()
    {
        _history.Restart();
        _taa.Invalidate();
        _visibility.Invalidate();
        _post.RestartSequences();
        Volumetrics?.RestartSequences();
        Atmosphere?.RestartSequences();
    }

    /// <summary>
    /// The auto exposure's adapted EV100 (GPU meter) of the last frame. Reads a 1×1 texture back, which
    /// stalls the pipeline: diagnostics only (screenshot runs), never per frame.
    /// </summary>
    public float ReadAdaptedEv() => ReadMeter().X;

    /// <summary>
    /// The meter's last frame: X = adapted EV100, Y = reflected reading, Z = incident reading, W = their
    /// blend (the adaptation target). Reads back like <see cref="ReadAdaptedEv"/>: diagnostics only.
    /// </summary>
    public Vector4 ReadMeter()
    {
        var value = new Vector4[1];
        _post.AdaptedEv.GetData(value);
        return value[0];
    }

    /// <summary>
    /// The image-based lighting environment's mean luminance (cd/m², not pre-exposed) in elevation bands, the audit of what
    /// surfaces reflect (<see cref="Lighting.EnvironmentLighting.ReadElevationProfile"/>): reads the map back, diagnostics only.
    /// </summary>
    public void ReadEnvironmentProfile(ReadOnlySpan<float> elevationsDeg, Span<double> luminance, Vector3 towards = default) =>
        _lighting.ReadEnvironmentProfile(elevationsDeg, luminance, towards);

    /// <summary>Renders one frame of <paramref name="scene"/> to <paramref name="output"/> (null = back buffer).</summary>
    public void Render(RenderContext ctx, IFrameScene scene, float dt, RenderTarget2D? output = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(scene);
        int outputWidth = output?.Width ?? _device.PresentationParameters.BackBufferWidth;
        int outputHeight = output?.Height ?? _device.PresentationParameters.BackBufferHeight;
        float renderScale = Settings.RenderScale;
        int width = Math.Max(1, (int)MathF.Round(outputWidth * renderScale));
        int height = Math.Max(1, (int)MathF.Round(outputHeight * renderScale));
        var mode = Settings.AntiAliasing;
        bool taa = mode == AntiAliasingMode.Taa;
        // FSR 1 replaces both the TAA's own upsampling and the Catmull-Rom resample below render scale 1.
        bool fsr = width < outputWidth && Upscalers.Effective(Settings.Upscaler, mode) == Upscaler.Fsr1;
        if (_targets.EnsureSize(width, height) || mode != _lastMode)
            InvalidateHistory();
        _lastMode = mode;
        ctx.ViewportSize = new Point(width, height);
        BeginTemporalFrame(ctx, taa);
        var resolvedLights = ResolvedLights;
        var profiler = Profiler;
        profiler?.BeginFrame();
        profiler?.Begin(GpuSection.Frame);
        profiler?.Begin(GpuSection.Scene);

        // 0. Lighting: environment, shadow maps, ambient occlusion (before any lit pass).
        profiler?.Begin(GpuSection.LightingSetup);
        _lighting.Prepare(ctx, scene, Volumetrics, width, height, Lights, Atmosphere);
        profiler?.End(GpuSection.LightingSetup);
        profiler?.Begin(GpuSection.Shadows);
        _lighting.RenderShadows(ctx, scene);
        profiler?.End(GpuSection.Shadows);
        scene.BeginFrame(ctx);
        profiler?.Begin(GpuSection.AmbientOcclusion);
        _lighting.RenderAmbientOcclusion(ctx, scene);
        profiler?.End(GpuSection.AmbientOcclusion);
        profiler?.Begin(GpuSection.LightCulling);
        _lighting.RenderLightCulling(ctx);
        profiler?.End(GpuSection.LightCulling);

        // 1. Sky (also initialises the linear depth to "sky").
        profiler?.Begin(GpuSection.Sky);
        _targets.BindSceneAndDepth();
        _device.Clear(ClearOptions.Target | ClearOptions.DepthBuffer | ClearOptions.Stencil, Vector4.Zero, 1f, 0);
        _sky.Draw(ctx);

        // 2. Stars and Moon (behind everything; geometry drawn later covers them).
        _targets.BindScene();
        _celestial.Draw(ctx);
        profiler?.End(GpuSection.Sky);

        // 3. Opaque geometry.
        profiler?.Begin(GpuSection.Opaque);
        _targets.BindSceneAndDepth();
        scene.DrawOpaque(ctx);
        profiler?.End(GpuSection.Opaque);

        // 3b. Motion vectors of moving objects (static geometry is reprojected from depth in the resolve).
        if (taa)
        {
            profiler?.Begin(GpuSection.MotionVectors);
            _targets.BeginMotionVectors();
            scene.DrawMotionVectors(ctx, _targets.LinearDepth);
            profiler?.End(GpuSection.MotionVectors);
            _device.BlendState = BlendState.Opaque;
            _device.DepthStencilState = DepthStencilState.Default;
        }

        // 3b'. Compute over the opaque scene (the hook binds what it needs; the passes below bind their own targets).
        if (SceneCompute is { } sceneCompute)
        {
            profiler?.Begin(GpuSection.SceneCompute);
            sceneCompute.Run(new SceneComputeInputs(ctx, _targets.LinearDepth, width, height));
            _device.BlendState = BlendState.Opaque;
            _device.DepthStencilState = DepthStencilState.Default;
            _device.RasterizerState = RasterizerState.CullCounterClockwise;
            profiler?.End(GpuSection.SceneCompute);
        }

        // 3c. The opaque depth for the light sources drawn after the resolve (the clouds lower the linear depth next).
        if (resolvedLights is not null)
            _resampler.Copy(_targets.LinearDepth, _targets.EnsureOpaqueDepth());

        // 4. Volumetric clouds hook.
        if (Volumetrics is { } volumetrics)
        {
            profiler?.Begin(GpuSection.Clouds);
            var inputs = new VolumetricFrameInputs(ctx, _targets.LinearDepth, width, height, dt) { Motion = taa ? _targets.Motion : null, SceneColor = _targets.SceneColor };
            volumetrics.Render(inputs);
            _targets.BindScene();
            volumetrics.Composite(inputs);
            _device.BlendState = BlendState.Opaque;
            _device.DepthStencilState = DepthStencilState.Default;
            _device.RasterizerState = RasterizerState.CullCounterClockwise;
            profiler?.End(GpuSection.Clouds);
        }

        // 4'. The solar disc and the Moon over the sky pixels (the opaque depth buffer at the far plane), times the clouds'
        // exact transmittance towards them: through the composite's march they kept its 1 % floor (N1 decision 11).
        profiler?.Begin(GpuSection.Discs);
        _targets.BindScene();
        var bodies = Volumetrics?.BodyOpticalDepth ?? _clearBodies;
        _sky.DrawSunDisc(ctx, bodies);
        _celestial.DrawMoon(ctx, bodies);
        _device.RasterizerState = RasterizerState.CullCounterClockwise;
        profiler?.End(GpuSection.Discs);

        // 4b. Weather medium up to the opaque scene, each sample seen through the clouds' transmittance function (the
        // medium in front of a cloud veils it, the medium behind it is hidden in proportion to its opacity).
        if (Atmosphere is { } atmosphere)
        {
            profiler?.Begin(GpuSection.Atmosphere);
            var inputs = new VolumetricFrameInputs(ctx, _targets.LinearDepth, width, height, dt);
            atmosphere.Render(inputs);
            _targets.BindScene();
            atmosphere.Composite(inputs);
            _device.BlendState = BlendState.Opaque;
            _device.DepthStencilState = DepthStencilState.Default;
            _device.RasterizerState = RasterizerState.CullCounterClockwise;
            profiler?.End(GpuSection.Atmosphere);
        }

        // 4c. The clouds' TAA depth into the linear depth, now that nothing reads the opaque one (the resolve reprojects
        // cloud pixels with it; the lamps and the overlays test against it).
        if (Volumetrics is { } merging)
        {
            merging.MergeDepth(new VolumetricFrameInputs(ctx, _targets.LinearDepth, width, height, dt));
            _targets.BindScene();
            _device.BlendState = BlendState.Opaque;
            _device.DepthStencilState = DepthStencilState.Default;
            _device.RasterizerState = RasterizerState.CullCounterClockwise;
        }

        // 5. Transparents (depth-tested; their blend states leave the linear depth untouched).
        profiler?.Begin(GpuSection.Transparent);
        _targets.BindSceneAndDepth();
        scene.DrawTransparent(ctx);
        profiler?.End(GpuSection.Transparent);

        // 6. TAA resolve (HDR, before bloom and exposure, which then see the stable image).
        profiler?.End(GpuSection.Scene);
        RenderTarget2D hdr = _targets.SceneColor;
        if (taa)
        {
            // The exposure meter reads the jittered frame (see PostProcessor.CaptureMeterSource), the image the resolve
            // would otherwise rob of the lamps' energy; with the airport's lights drawn after the resolve it reads it
            // once they are added to it (below).
            if (resolvedLights is null)
                _post.CaptureMeterSource(_targets.SceneColor, outputWidth, outputHeight);
            profiler?.Begin(GpuSection.TaaResolve);
            var toPrevious = TemporalMath.CurrentToPreviousClip(ctx.PreviousViewProjection.ToNumerics(), ctx.CameraPosition, ctx.PreviousCameraPosition);
            // Below render scale 1 the resolve upsamples to the output itself (TAAU) unless FSR 1 upscales after it;
            // above 1 it resolves at the render size and the resampler filters down.
            hdr = width < outputWidth && !fsr
                ? _taa.Resolve(ctx, _targets, toPrevious, _history.PreExposureRatio(ctx.PreExposure), outputWidth, outputHeight)
                : _taa.Resolve(ctx, _targets, toPrevious, _history.PreExposureRatio(ctx.PreExposure));
            profiler?.End(GpuSection.TaaResolve);
        }

        // 7. Light sources (after the clouds: a lamp in front of a cloud must not be dimmed by it) and the
        // lens flare (measures sun visibility from the finished scene): unjittered overlays.
        profiler?.Begin(GpuSection.Overlays);
        // Their occlusion history first: this frame's jittered depth, one texel per lamp (LampVisibility).
        profiler?.Begin(GpuSection.LampVisibility);
        _sprites.ExposureBias = Settings.ExposureBias;
        _sprites.Prepare(ctx, Lights.Sprites, hdr.Width, hdr.Height);
        _visibility.BeginUpdate(ctx, width);
        _sprites.DrawVisibility(ctx, _visibility, _targets.LinearDepth);
        resolvedLights?.DrawVisibility(ctx, _visibility, hdr.Width, hdr.Height, _targets.OpaqueDepth!, _applyTransmittance);
        _visibility.EndUpdate();
        profiler?.End(GpuSection.LampVisibility);
        if (CaptureLampLayer)
            CopyLampLayer(hdr, 0);
        // The airport's lights next, so the exposure meter and the bloom see them as when they were part of the scene.
        // With TAA the meter reads the jittered frame (the resolve would rob the city's emissive lamps of their energy),
        // which the resolve no longer needs: the lights are added to it for the meter, then drawn into the resolved image.
        if (resolvedLights is not null)
        {
            _device.SetRenderTarget(hdr);
            resolvedLights.DrawResolved(ctx, hdr, _targets.OpaqueDepth!, _applyTransmittance, _visibility);
            if (taa)
            {
                _device.SetRenderTarget(_targets.SceneColor);
                resolvedLights.DrawResolved(ctx, _targets.SceneColor, _targets.OpaqueDepth!, _applyTransmittance, _visibility);
                _post.CaptureMeterSource(_targets.SceneColor, outputWidth, outputHeight);
            }
        }
        // Bloom and the exposure meter read the scene before the lamp sprites: those carry their own glare.
        _post.CaptureBloomSource(hdr, outputWidth, outputHeight);
        _device.SetRenderTarget(hdr);
        _sprites.Draw(ctx, _visibility, _targets.LinearDepth, _post.AdaptedEv);
        if (CaptureLampLayer)
        {
            CopyLampLayer(hdr, 1);
            _device.SetRenderTarget(hdr);
        }
        if (Overlays.Count > 0)
        {
            profiler?.Begin(GpuSection.WeatherOverlays);
            for (int i = 0; i < Overlays.Count; i++)
            {
                _device.SetRenderTarget(hdr);
                Overlays[i].Draw(ctx, hdr, _targets.LinearDepth, dt);
            }
            _device.SetRenderTarget(hdr);
            _device.BlendState = BlendState.Opaque;
            _device.DepthStencilState = DepthStencilState.Default;
            _device.RasterizerState = RasterizerState.CullCounterClockwise;
            profiler?.End(GpuSection.WeatherOverlays);
        }
        _flare.Render(ctx, hdr, Settings, dt);
        profiler?.End(GpuSection.Overlays);

        // 8. Render scale → output resolution (FSR 1 or the resampler).
        Texture2D display = hdr;
        bool sharpened = false;
        if (hdr.Width != outputWidth || hdr.Height != outputHeight)
        {
            profiler?.Begin(GpuSection.Resample);
            sharpened = fsr;
            display = fsr ? _fsr.Upscale(hdr, outputWidth, outputHeight) : _resampler.Resample(hdr, outputWidth, outputHeight);
            profiler?.End(GpuSection.Resample);
        }

        // 9. Post → display.
        profiler?.Begin(GpuSection.Post);
        _post.Profiler = profiler;
        _post.SceneSharpened = sharpened;
        _post.Process(ctx, display, Settings, dt, output);
        profiler?.End(GpuSection.Post);
        profiler?.End(GpuSection.Frame);
        _history.Commit(ctx.UnjitteredViewProjection.ToNumerics(), ctx.CameraPosition, ctx.PreExposure);
        ctx.Lighting = null;
        // Leave the output bound at its full size: below 100 % render scale the scene passes ran in a smaller
        // viewport, and whatever draws next (the UI, the menu backdrop) would otherwise be squeezed into it.
        _device.SetRenderTarget(output);
        _device.Viewport = new Viewport(0, 0, outputWidth, outputHeight);
    }

    /// <summary>
    /// Publishes the previous frame (motion vectors, reprojection) in <paramref name="ctx"/> and, with TAA,
    /// jitters this frame's projection. Without a valid previous frame the "previous" camera is the current
    /// one, so every motion vector is zero.
    /// </summary>
    private void BeginTemporalFrame(RenderContext ctx, bool taa)
    {
        ctx.HasPreviousFrame = _history.Valid;
        ctx.TemporalAntiAliasing = taa;
        ctx.PreviousViewProjection = _history.Valid ? _history.PreviousViewProjection : ctx.UnjitteredViewProjection;
        ctx.PreviousCameraPosition = _history.Valid ? _history.PreviousCamera : ctx.CameraPosition;
        if (taa)
        {
            var j = TemporalMath.JitterPixels(_history.Frame);
            ctx.SetJitter(new Vector2(j.X, j.Y));
        }
    }

    public void Dispose()
    {
        _triangle.Dispose();
        _targets.Dispose();
        _lighting.Dispose();
        _celestial.Dispose();
        _flare.Dispose();
        _post.Dispose();
        _sprites.Dispose();
        _visibility.Dispose();
        _lampLayer[0]?.Dispose();
        _lampLayer[1]?.Dispose();
        _taa.Dispose();
        _resampler.Dispose();
        _fsr.Dispose();
        _clearBodies.Dispose();
    }
}
