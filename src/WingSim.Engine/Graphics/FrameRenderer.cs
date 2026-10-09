using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Post;

namespace WingSim.Engine.Graphics;

/// <summary>The world content drawn into the HDR scene by <see cref="FrameRenderer"/>.</summary>
public interface IFrameScene
{
    /// <summary>Opaque geometry. Colour + linear-depth targets are bound (Model.fx techniques write both).</summary>
    void DrawOpaque(RenderContext ctx);

    /// <summary>Planar shadows (multiplicative, stencil-guarded). Colour target only.</summary>
    void DrawShadows(RenderContext ctx);

    /// <summary>Glass and other premultiplied transparents, after clouds. Colour target only.</summary>
    void DrawTransparent(RenderContext ctx);
}

/// <summary>What a volumetric renderer receives each frame (see <see cref="IVolumetricRenderer"/>).</summary>
/// <param name="Context">Camera, matrices and pre-exposed lighting (sun, ambient, sky tables, PreExposure).</param>
/// <param name="LinearDepth">R32F view depth of the opaque scene in metres (1e9 = sky); not bound while the hook runs.</param>
/// <param name="Width">Scene width in pixels.</param>
/// <param name="Height">Scene height in pixels.</param>
/// <param name="DeltaTime">Frame time, s (temporal reprojection).</param>
public readonly record struct VolumetricFrameInputs(RenderContext Context, Texture2D LinearDepth, int Width, int Height, float DeltaTime);

/// <summary>
/// Hook for the volumetric cloud renderer (workstream E, <c>Graphics/Clouds</c>). The frame calls
/// <see cref="Render"/> after the opaque scene and its shadows exist (so the linear depth is complete),
/// then rebinds the HDR colour target and calls <see cref="Composite"/>; transparents, the lens-flare
/// visibility test (which therefore sees cloud occlusion), bloom and exposure come afterwards.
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
}

/// <summary>
/// The frame graph. Every pass renders into the HDR scene in photometric units with pre-exposure; the
/// only display transform is the final post pass:
/// <code>
/// 1 Sky          MRT colour+depth  sky-view tables + solar disc            (SkyRenderer)
/// 2 Celestial    colour, additive  stars (BSC5) + Moon                      (CelestialRenderer)
/// 3 Opaque       MRT colour+depth  ground, runway, aircraft                 (IFrameScene.DrawOpaque)
/// 4 Shadows      MRT, multiply     planar shadow removes direct sun only    (IFrameScene.DrawShadows)
/// 5 Volumetrics  hook              clouds render + composite                (IVolumetricRenderer)
/// 6 Transparent  MRT, premult.     glass                                    (IFrameScene.DrawTransparent)
/// 7 Lens flare   visibility 1×1 + glare/ghost sprites into the scene         (LensFlare)
/// 8 Post         bloom → GPU exposure → tonemap/WB/sRGB/dither → FXAA → back buffer (PostProcessor)
/// </code>
/// The HUD (SpriteBatch) is drawn by the caller afterwards, in display space.
/// </summary>
public sealed class FrameRenderer : IDisposable
{
    private readonly GraphicsDevice _device;
    private readonly FullScreenTriangle _triangle;
    private readonly HdrTargets _targets;
    private readonly SkyRenderer _sky;
    private readonly CelestialRenderer _celestial;
    private readonly LensFlare _flare;
    private readonly PostProcessor _post;

    /// <param name="device">Graphics device.</param>
    /// <param name="loadEffect">Loads a compiled effect by name relative to Content/Shaders (e.g. "Sky").</param>
    public FrameRenderer(GraphicsDevice device, Func<string, Effect> loadEffect)
    {
        _device = device;
        _triangle = new FullScreenTriangle(device);
        _targets = new HdrTargets(device);
        _sky = new SkyRenderer(device, loadEffect("Sky"), _triangle);
        _celestial = new CelestialRenderer(device, loadEffect("Celestial"));
        _flare = new LensFlare(device, loadEffect("PostLensFlare"), _triangle);
        _post = new PostProcessor(device, _triangle, loadEffect("PostBloom"), loadEffect("PostExposure"), loadEffect("PostFinal"));
    }

    public PostSettings Settings { get; } = new();

    /// <summary>Volumetric cloud renderer hook (null = clear sky).</summary>
    public IVolumetricRenderer? Volumetrics { get; set; }

    public HdrTargets Targets => _targets;

    /// <summary>Adopt the metered exposure instantly on the next frame (start-up, time jumps, camera cuts).</summary>
    public void SnapExposure() => _post.SnapExposure();

    /// <summary>Renders one frame of <paramref name="scene"/> to <paramref name="output"/> (null = back buffer).</summary>
    public void Render(RenderContext ctx, IFrameScene scene, float dt, RenderTarget2D? output = null)
    {
        int width = output?.Width ?? _device.PresentationParameters.BackBufferWidth;
        int height = output?.Height ?? _device.PresentationParameters.BackBufferHeight;
        _targets.EnsureSize(width, height);
        ctx.ViewportSize = new Point(width, height);

        // 1. Sky (also initialises the linear depth to "sky").
        _targets.BindSceneAndDepth();
        _device.Clear(ClearOptions.Target | ClearOptions.DepthBuffer | ClearOptions.Stencil, Vector4.Zero, 1f, 0);
        _sky.Draw(ctx);

        // 2. Stars and Moon (behind everything; geometry drawn later covers them).
        _targets.BindScene();
        _celestial.Draw(ctx);

        // 3. Opaque geometry.
        _targets.BindSceneAndDepth();
        scene.DrawOpaque(ctx);

        // 4. Planar shadows (depth-tested against the aircraft: keep the MRT and its depth buffer bound).
        scene.DrawShadows(ctx);

        // 5. Volumetric clouds hook.
        if (Volumetrics is { } volumetrics)
        {
            var inputs = new VolumetricFrameInputs(ctx, _targets.LinearDepth, width, height, dt);
            volumetrics.Render(inputs);
            _targets.BindScene();
            volumetrics.Composite(inputs);
            _device.BlendState = BlendState.Opaque;
            _device.DepthStencilState = DepthStencilState.Default;
            _device.RasterizerState = RasterizerState.CullCounterClockwise;
        }

        // 6. Transparents (depth-tested; their blend states leave the linear depth untouched).
        _targets.BindSceneAndDepth();
        scene.DrawTransparent(ctx);

        // 7. Lens flare (measures sun visibility from the finished scene, draws into it).
        _flare.Render(ctx, _targets, Settings, dt);

        // 8. Post → display.
        _post.Process(ctx, _targets, Settings, dt, output);
    }

    public void Dispose()
    {
        _triangle.Dispose();
        _targets.Dispose();
        _celestial.Dispose();
        _flare.Dispose();
        _post.Dispose();
    }
}
