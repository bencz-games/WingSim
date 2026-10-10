using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Post;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// The lighting passes that run before the HDR scene (see <see cref="FrameRenderer"/>): environment
/// (IBL) update, sun shadow maps, and the AO pre-pass + GTAO. It owns the per-frame
/// <see cref="LightingState"/> that <see cref="SceneUniforms"/> uploads into every lit effect.
/// </summary>
public sealed class SceneLighting : IDisposable
{
    private readonly ShadowCascades _shadows;
    private readonly EnvironmentLighting _environment;
    private readonly AmbientOcclusion _ao;

    public SceneLighting(GraphicsDevice device, FullScreenTriangle triangle, Effect iblEffect, Effect aoEffect)
    {
        _shadows = new ShadowCascades(device, Settings);
        _environment = new EnvironmentLighting(device, iblEffect, triangle, Settings);
        _ao = new AmbientOcclusion(device, aoEffect, triangle, Settings);
    }

    public LightingSettings Settings { get; } = new();

    public LightingState State { get; } = new();

    /// <summary>
    /// Fits the shadow cascades, refreshes the environment if the sky changed and publishes the frame's
    /// <see cref="LightingState"/> in <c>ctx.Lighting</c>. Must run before any scene effect uploads its
    /// per-frame uniforms.
    /// </summary>
    public void Prepare(RenderContext ctx, IFrameScene scene, IVolumetricRenderer? clouds, int width, int height)
    {
        var state = State;
        var vp = ctx.ViewProjection;
        state.ScreenRowX = new Vector4(vp.M11, vp.M21, vp.M31, vp.M41);
        state.ScreenRowY = new Vector4(vp.M12, vp.M22, vp.M32, vp.M42);
        state.ScreenRowW = new Vector4(vp.M14, vp.M24, vp.M34, vp.M44);
        state.ScreenSize = new Vector2(width, height);
        state.CloudShadows = clouds;
        state.Debug = (float)Settings.Debug;

        var focus = scene.GetLightingFocus(ctx);
        _shadows.Prepare(ctx, focus, state);
        _environment.Prepare(ctx, focus, state);
        _ao.Prepare(width, height, state);
        ctx.Lighting = state;
    }

    /// <summary>
    /// Renders the shadow maps (switches render targets). Runs before <see cref="IFrameScene.BeginFrame"/>
    /// so the uniforms uploaded there already know whether the view cascades received any caster.
    /// </summary>
    public void RenderShadows(RenderContext ctx, IFrameScene scene) => _shadows.Render(ctx, scene, State);

    /// <summary>Depth/normal pre-pass and GTAO (switches render targets); after <see cref="IFrameScene.BeginFrame"/>.</summary>
    public void RenderAmbientOcclusion(RenderContext ctx, IFrameScene scene) => _ao.Render(ctx, scene);

    public void Dispose()
    {
        _shadows.Dispose();
        _environment.Dispose();
        _ao.Dispose();
    }
}
