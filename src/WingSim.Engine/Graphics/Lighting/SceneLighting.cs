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
    private readonly LocalShadows _localShadows;
    private readonly int[] _localOrder = new int[Lights.LocalLightBudget.MaxLights];
    private int _localOrderCount;

    public SceneLighting(GraphicsDevice device, FullScreenTriangle triangle, Effect iblEffect, Effect aoEffect)
    {
        _shadows = new ShadowCascades(device, Settings);
        _environment = new EnvironmentLighting(device, iblEffect, triangle, Settings);
        _ao = new AmbientOcclusion(device, aoEffect, triangle, Settings);
        _localShadows = new LocalShadows(device, Settings);
    }

    public LightingSettings Settings { get; } = new();

    public LightingState State { get; } = new();

    /// <summary>The airport's lights for the IBL's night layer (reflections on the aircraft), or null.</summary>
    public IEnvironmentLights? EnvironmentLights
    {
        get => _environment.Lights;
        set => _environment.Lights = value;
    }

    /// <summary>
    /// Fits the shadow cascades, refreshes the environment if the sky changed and publishes the frame's
    /// <see cref="LightingState"/> in <c>ctx.Lighting</c>. Must run before any scene effect uploads its
    /// per-frame uniforms.
    /// </summary>
    public void Prepare(RenderContext ctx, IFrameScene scene, IVolumetricRenderer? clouds, int width, int height, Lights.FrameLights? lights = null)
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
        _environment.Prepare(ctx, focus, state, lights is null ? default : lights.Lights);
        _ao.Prepare(width, height, state);
        SelectLocalLights(ctx, lights, state);
        _localShadows.Prepare(ctx, focus, lights is null ? default : lights.Lights, _localOrder.AsSpan(0, _localOrderCount), state);
        ctx.Lighting = state;
    }

    /// <summary>The budget of local lights for <c>ShadeSurface</c> (pre-exposed), best first.</summary>
    private void SelectLocalLights(RenderContext ctx, Lights.FrameLights? lights, LightingState state)
    {
        state.LocalLightCount = 0;
        state.LocalLightCountExceptFloodlights = 0;
        state.LocalLightCountExceptBounces = 0;
        _localOrderCount = 0;
        if (lights is null || !Settings.LocalLights)
            return;
        Span<int> ranked = stackalloc int[Lights.LocalLightBudget.MaxLights];
        float ambient = ctx.DirectHorizontalIlluminance + ctx.DiffuseHorizontalIlluminance;
        int count = Lights.LocalLightBudget.Select(lights.Lights, ranked, Lights.LocalLightBudget.MinimumVisibleIntensity(ambient));
        float exposure = ctx.PreExposure;
        var all = lights.Lights;
        // Apron floodlights last: the pavement shades the leading lights only.
        Span<int> selected = stackalloc int[Lights.LocalLightBudget.MaxLights];
        state.LocalLightCountExceptFloodlights = Lights.LocalLightBudget.FloodlightsLast(all, ranked[..count], selected, out count, out int beforeBounces);
        state.LocalLightCountExceptBounces = beforeBounces;
        for (int i = 0; i < count; i++)
        {
            _localOrder[i] = selected[i];
            ref readonly var l = ref all[selected[i]];
            state.LocalLightPosition[i] = new Vector4(l.Position.X, l.Position.Y, l.Position.Z, l.SourceRadius * l.SourceRadius);
            state.LocalLightColor[i] = new Vector4(l.Color.X * exposure, l.Color.Y * exposure, l.Color.Z * exposure, l.CosCutoff);
            state.LocalLightAxis[i] = new Vector4(l.Axis.X, l.Axis.Y, l.Axis.Z, l.CoreSharpness);
            state.LocalLightLobe[i] = new Vector4(l.CoreWeight, l.SpillSharpness, l.SpillWeight, l.CutoffFade);
            var clip = l.ClipPlane;
            state.LocalLightClip[i] = new Vector4(clip.X, clip.Y, clip.Z, clip.W);
        }
        state.LocalLightCount = count;
        _localOrderCount = count;
    }

    /// <summary>
    /// Renders the shadow maps (switches render targets). Runs before <see cref="IFrameScene.BeginFrame"/>
    /// so the uniforms uploaded there already know whether the view cascades received any caster.
    /// </summary>
    public void RenderShadows(RenderContext ctx, IFrameScene scene)
    {
        _shadows.Render(ctx, scene, State);
        _localShadows.Render(ctx, scene);
    }

    /// <summary>Depth/normal pre-pass and GTAO (switches render targets); after <see cref="IFrameScene.BeginFrame"/>.</summary>
    public void RenderAmbientOcclusion(RenderContext ctx, IFrameScene scene) => _ao.Render(ctx, scene);

    public void Dispose()
    {
        _shadows.Dispose();
        _environment.Dispose();
        _ao.Dispose();
        _localShadows.Dispose();
    }
}
