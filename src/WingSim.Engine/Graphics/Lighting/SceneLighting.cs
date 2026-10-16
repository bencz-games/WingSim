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
    private readonly LocalLightGrid _grid;
    private readonly int[] _localOrder = new int[Lights.LocalLightBudget.MaxLights];
    private int _localOrderCount;

    public SceneLighting(GraphicsDevice device, FullScreenTriangle triangle, Effect iblEffect, Effect aoEffect, Effect lightCullEffect)
    {
        _shadows = new ShadowCascades(device, Settings);
        _environment = new EnvironmentLighting(device, iblEffect, triangle, Settings);
        _ao = new AmbientOcclusion(device, aoEffect, triangle, Settings);
        _localShadows = new LocalShadows(device, Settings);
        _grid = new LocalLightGrid(device, lightCullEffect, triangle);
    }

    /// <summary>The tiled culling of the local lights (statistics for captures and tests).</summary>
    public LocalLightGrid LocalLightGrid => _grid;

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
    public void Prepare(RenderContext ctx, IFrameScene scene, IVolumetricRenderer? clouds, int width, int height, Lights.FrameLights? lights = null,
                        IVolumetricRenderer? medium = null)
    {
        var state = State;
        var vp = ctx.ViewProjection;
        state.ScreenRowX = new Vector4(vp.M11, vp.M21, vp.M31, vp.M41);
        state.ScreenRowY = new Vector4(vp.M12, vp.M22, vp.M32, vp.M42);
        state.ScreenRowW = new Vector4(vp.M14, vp.M24, vp.M34, vp.M44);
        state.ScreenSize = new Vector2(width, height);
        state.CloudShadows = clouds;
        state.Medium = medium;
        state.Debug = (float)Settings.Debug;

        var focus = scene.GetLightingFocus(ctx);
        _shadows.Prepare(ctx, focus, state);
        _environment.Prepare(ctx, focus, state, lights is null ? default : lights.Lights);
        _ao.Prepare(width, height, state);
        int candidates = SelectLocalLights(ctx, lights, state);
        _grid.Prepare(state, candidates, width, height);
        state.LocalLightData = _grid.Texture;
        state.LocalLightGrid = _grid.Parameters;
        _localShadows.Prepare(ctx, focus, lights is null ? default : lights.Lights, _localOrder.AsSpan(0, _localOrderCount), state);
        ctx.Lighting = state;
    }

    /// <summary>
    /// The table of local lights for <c>ShadeSurface</c> (pre-exposed), in shader order, best first in each group; returns
    /// how many lights could have been chosen.
    /// </summary>
    private int SelectLocalLights(RenderContext ctx, Lights.FrameLights? lights, LightingState state)
    {
        state.LocalLightCount = 0;
        state.LocalLightCountExceptFloodlights = 0;
        state.LocalLightCountExceptBounces = 0;
        _localOrderCount = 0;
        if (lights is null || !Settings.LocalLights)
            return 0;
        float ambient = ctx.DirectHorizontalIlluminance + ctx.DiffuseHorizontalIlluminance;
        Span<int> selected = stackalloc int[Lights.LocalLightBudget.MaxLights];
        var all = lights.Lights;
        int count = Lights.LocalLightBudget.SelectTable(all, selected, Lights.LocalLightBudget.MinimumVisibleIntensity(ambient),
            out int beforeFloodlights, out int beforeBounces, out int candidates);
        state.LocalLightCountExceptFloodlights = beforeFloodlights;
        state.LocalLightCountExceptBounces = beforeBounces;
        float exposure = ctx.PreExposure;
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
        return candidates;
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

    /// <summary>The local lights' tiled culling against the pre-pass depth (switches render targets); after <see cref="RenderAmbientOcclusion"/>.</summary>
    public void RenderLightCulling(RenderContext ctx) => _grid.Render(ctx, _ao.PrepassDepth!);

    /// <summary>See <see cref="EnvironmentLighting.ReadElevationProfile"/> (diagnostics only).</summary>
    public void ReadEnvironmentProfile(ReadOnlySpan<float> elevationsDeg, Span<double> luminance, Microsoft.Xna.Framework.Vector3 towards = default) =>
        _environment.ReadElevationProfile(elevationsDeg, luminance, towards);

    public void Dispose()
    {
        _shadows.Dispose();
        _environment.Dispose();
        _ao.Dispose();
        _localShadows.Dispose();
        _grid.Dispose();
    }
}
