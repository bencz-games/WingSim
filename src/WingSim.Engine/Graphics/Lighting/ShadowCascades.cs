using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// Shadow maps of the dominant light (the sun, or the Moon when it is brighter):
/// <list type="bullet">
/// <item>a focus cascade fitted to the aircraft's bounding sphere (2048², ≈2 cm texels), which gives the
/// self-shadowing (wing on fuselage, nacelle on wing, gear in its wells) and, because every receiver of
/// the aircraft's shadow lies on a light ray through the aircraft, also its whole shadow on the ground,
/// however long at sunset. It follows the aircraft unsnapped, so the self-shadow never crawls;</item>
/// <item>three view cascades (practical splits, sphere-fitted, texel-snapped) for every other caster.</item>
/// </list>
/// Depth is stored as colour in R32F targets with their own depth buffer: MonoGame's API (the fork's included) has no
/// sampled depth texture, so there is no hardware comparison filtering; PCSS needs the raw depths for its blocker search
/// anyway, and the view cascades' PCF reads the same colour depth. A sampled D32 view with comparison samplers in the
/// fork is the path to cheaper PCF (FECHA 5.1). Filtering (PCSS for the focus, PCF for the view cascades) is in
/// Lighting/Shading.hlsli.
/// </summary>
public sealed class ShadowCascades : IDisposable
{
    private readonly GraphicsDevice _device;
    private readonly LightingSettings _settings;
    private readonly double[] _splits = new double[LightingState.ViewCascadeCount + 1];
    private readonly Matrix[] _viewProjections = new Matrix[LightingState.ViewCascadeCount];
    private readonly BoundingSphere[] _viewBounds = new BoundingSphere[LightingState.ViewCascadeCount];
    private RenderTarget2D? _focusMap, _viewMap;
    private Matrix _focusViewProjection;
    private BoundingSphere _focusBounds;
    private bool _enabled, _focusEnabled;

    public ShadowCascades(GraphicsDevice device, LightingSettings settings)
    {
        _device = device;
        _settings = settings;
    }

    /// <summary>
    /// Fits the cascades for this frame and writes the shader rows into <paramref name="state"/>.
    /// <paramref name="focus"/> null = no focus object (view cascades only).
    /// </summary>
    public void Prepare(RenderContext ctx, LightingFocus? focus, LightingState state)
    {
        EnsureTargets();
        state.FocusMap = _focusMap;
        state.ViewMap = _viewMap;

        // The shadow light: whichever of the sun and the Moon lights the scene more.
        bool sunDominates = Luminance(ctx.SunColor) >= Luminance(ctx.MoonColor);
        var light = Vector3.Normalize(sunDominates ? ctx.SunDirection : ctx.MoonDirection);
        state.ShadowLightDirection = light;
        _enabled = _settings.Shadows && light.Y > 0.01f;
        var l = new Vec3d(light.X, light.Y, light.Z);
        var (right, up) = ShadowMath.LightBasis(l);
        float tanSun = MathF.Tan(sunDominates ? ctx.SunAngularRadius : ctx.MoonAngularRadius);
        state.CsmSettings = new Vector4(tanSun, 0f, _settings.MaxFilterTexels, 0f);

        // ---- Focus cascade: tight around the aircraft, depth range down to the ground and its long
        // evening shadow.
        _focusEnabled = _enabled && focus is not null;
        if (focus is { } f)
        {
            double radius = f.Radius;
            double back = radius + 1;
            double height = Math.Max(0, f.Center.Y - f.GroundHeight);
            double reach = Math.Clamp((height + radius) / Math.Max(light.Y, 0.03), 50, 4000);
            double range = back + radius + reach;
            var center = new Vec3d(f.Center.X, f.Center.Y, f.Center.Z);
            Fit(center, radius, back, range, l, right, up, _settings.FocusMapSize,
                out _focusViewProjection, out var u, out var v, out var z, out var p);
            state.FocusU = u;
            state.FocusV = v;
            state.FocusZ = z;
            state.FocusParams = new Vector4(p.X, p.Y, p.Z, _focusEnabled ? 1f : 0f);
            _focusBounds = new BoundingSphere(f.Center, f.Radius);
            state.GroundBounce = new Vector4(f.GroundHeight, _focusEnabled ? 1f : 0f, 0f, 0f);
        }
        else
        {
            state.FocusParams = Vector4.Zero;
            state.GroundBounce = Vector4.Zero;
        }
        state.GroundShadowFactor = ctx.ShadowFactor;

        // ---- View cascades: practical splits of [near, ShadowDistance], each a sphere snapped to texels.
        float tanY = MathF.Tan(ctx.FieldOfView * 0.5f);
        float tanX = tanY * ctx.AspectRatio;
        double far = Math.Min(_settings.ShadowDistance, ctx.FarPlane);
        ShadowMath.PracticalSplits(Math.Max(ctx.NearPlane, 0.05), far, LightingState.ViewCascadeCount, _settings.SplitLambda, _splits);
        var view = ctx.View;
        var forward = new Vec3d(-view.M13, -view.M23, -view.M33);
        var cameraWorld = ctx.CameraPosition;
        for (int i = 0; i < LightingState.ViewCascadeCount; i++)
        {
            var (along, radius) = ShadowMath.FrustumSliceSphere(tanX, tanY, _splits[i], _splits[i + 1]);
            double texel = 2 * radius / _settings.ViewMapSize;
            // Snap in world space (double), in the camera-independent light basis.
            var world = ShadowMath.SnapToTexel(cameraWorld + forward * along, right, up, texel);
            var center = world - cameraWorld;
            double back = radius + _settings.CasterReach;
            Fit(center, radius, back, back + radius, l, right, up, _settings.ViewMapSize,
                out _viewProjections[i], out var u, out var v, out var z, out var p);
            state.ViewU[i] = u;
            state.ViewV[i] = v;
            state.ViewZ[i] = z;
            // Slightly shorter than the split so the PCF kernel never samples outside its tile's sphere.
            state.ViewParams[i] = new Vector4(p.X, p.Y, p.Z, (float)(_splits[i + 1] * 0.98));
            _viewBounds[i] = new BoundingSphere(center.ToVector3(), (float)radius);
        }
    }

    /// <summary>
    /// Renders the casters into the maps. When no view cascade received casters, the shaders are told
    /// to skip their lookups.
    /// </summary>
    public void Render(RenderContext ctx, IFrameScene scene, LightingState state)
    {
        if (_focusEnabled)
        {
            _device.SetRenderTarget(_focusMap);
            _device.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Vector4.One, 1f, 0);
            scene.DrawShadowCasters(ctx, new ShadowCasterPass(ShadowCascadeKind.Focus, 0, _focusViewProjection, _focusBounds));
        }

        bool any = false;
        if (_enabled && _settings.ViewCascades)
        {
            _device.SetRenderTarget(_viewMap);
            _device.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Vector4.One, 1f, 0);
            int size = _settings.ViewMapSize;
            for (int i = 0; i < LightingState.ViewCascadeCount; i++)
            {
                _device.Viewport = new Viewport(i * size, 0, size, size);
                any |= scene.DrawShadowCasters(ctx, new ShadowCasterPass(ShadowCascadeKind.View, i, _viewProjections[i], _viewBounds[i]));
            }
        }
        var s = state.CsmSettings;
        state.CsmSettings = new Vector4(s.X, any ? 1f : 0f, s.Z, s.W);
    }

    /// <summary>
    /// Orthographic fit of a sphere (camera-relative <paramref name="center"/>, <paramref name="radius"/>)
    /// along the light: near plane <paramref name="back"/> metres towards the light from the centre,
    /// depth range <paramref name="range"/>. Produces the raster transform and the shader rows that map a
    /// camera-relative position to (u, v, depth 0..1) consistently with it.
    /// </summary>
    internal static void Fit(Vec3d center, double radius, double back, double range, Vec3d light, Vec3d right, Vec3d up, int size,
                             out Matrix viewProjection, out Vector4 rowU, out Vector4 rowV, out Vector4 rowZ, out Vector3 parameters)
    {
        var eye = center + light * back;
        var view = Matrix.CreateLookAt(eye.ToVector3(), center.ToVector3(), up.ToVector3());
        var projection = Matrix.CreateOrthographic((float)(2 * radius), (float)(2 * radius), 0f, (float)range);
        viewProjection = view * projection;
        var rows = ShadowMath.LightRows(center, radius, back, range, light, right, up);
        rowU = Row(rows.U, rows.U0);
        rowV = Row(rows.V, rows.V0);
        rowZ = Row(rows.Z, rows.Z0);
        parameters = new Vector3((float)(2 * radius / size), (float)range, 1f / size);
    }

    private static Vector4 Row(Vec3d axis, double offset) => new((float)axis.X, (float)axis.Y, (float)axis.Z, (float)offset);

    private void EnsureTargets()
    {
        int focus = _settings.FocusMapSize, tile = _settings.ViewMapSize;
        if (_focusMap is null || _focusMap.Width != focus)
        {
            _focusMap?.Dispose();
            _focusMap = new RenderTarget2D(_device, focus, focus, false, SurfaceFormat.Single, DepthFormat.Depth24, 0, RenderTargetUsage.PreserveContents);
        }
        if (_viewMap is null || _viewMap.Height != tile)
        {
            _viewMap?.Dispose();
            _viewMap = new RenderTarget2D(_device, tile * LightingState.ViewCascadeCount, tile, false, SurfaceFormat.Single, DepthFormat.Depth24, 0, RenderTargetUsage.PreserveContents);
        }
    }

    private static float Luminance(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

    public void Dispose()
    {
        _focusMap?.Dispose();
        _viewMap?.Dispose();
    }
}
