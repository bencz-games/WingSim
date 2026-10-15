using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Lights;
using WingSim.Engine.Graphics.Post;
using WingSim.Environment.Celestial;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>Vertex of an airport light sprite (one quad per emitter, AirportLights.fx).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct AirportLightVertex(Vector3 position, Vector4 corner, Vector4 colour, Vector4 beam, Vector4 spread, float slot) : IVertexType
{
    public static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 0),
        new VertexElement(28, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1),
        new VertexElement(44, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 2),
        new VertexElement(60, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 3),
        new VertexElement(76, VertexElementFormat.Single, VertexElementUsage.TextureCoordinate, 4));

    public readonly Vector3 Position = position;
    public readonly Vector4 Corner = corner;
    public readonly Vector4 Colour = colour;
    public readonly Vector4 Beam = beam;
    public readonly Vector4 Spread = spread;

    /// <summary>Index of the light in its airport: its slot in the lamps' occlusion history, after the airport's base.</summary>
    public readonly float Slot = slot;

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;
}

/// <summary>
/// Aeronautical ground lights (<see cref="AirportLightingGenerator"/>) as photometric point sprites
/// (<c>AirportLights.fx</c>): one static vertex buffer and one draw call per airport. Each sprite carries
/// its colour, peak intensity (cd) and beam; the vertex shader evaluates the beam towards the eye (in the
/// airport's plan axes), the inverse-square law and the atmospheric transmittance, and spreads the resulting
/// illuminance over a normalised Gaussian footprint, so the lights bloom through the post chain by their
/// physical brightness, and distant airports show as the patterns of their lights.
/// <para>
/// Drawn additively into the HDR image after the anti-aliasing resolve, unjittered (<see cref="DrawResolved"/>), dimmed by
/// the clouds and the weather medium in front of them. Each light is hidden as much as its occlusion history says
/// (<see cref="LampVisibility"/>, updated by <see cref="DrawVisibility"/> against this frame's opaque depth), so lights
/// beside a silhouette or over ground seen at a grazing angle do not blink with the TAA jitter. Their reflections in a
/// wet pavement are drawn with the opaque scene (<see cref="DrawMirror"/>).
/// </para>
/// </summary>
public sealed class AirportLightRenderer
{
    /// <summary>
    /// Lift of the fittings above the height field: above the highest pavement layer (runways sit up to
    /// ~8 cm above the flattened terrain, see PavementMesh), so inset lights are not buried in the runway.
    /// </summary>
    public const double InsetLift = 0.09;

    /// <summary>Height of a lens over the pavement's surface beyond its own <c>Height</c>, m (InsetLift less the ~8 cm runway step).</summary>
    private const double MirrorPlaneOffset = 0.01;

    /// <summary>Whose optics make the lights' halos (as the aircraft's lamps, <see cref="LightSpriteRenderer.Glare"/>).</summary>
    public LightGlare Glare { get; set; }

    /// <summary>User exposure compensation, stops (sizes the halos with the display exposure).</summary>
    public float ExposureBias { get; set; }

    /// <summary>Wetness of the pavements from the weather (0 dry … 1 standing water); an airport's condition can add to it.</summary>
    public float Wetness { get; set; }

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly EffectParameter? _viewProj, _screen, _pixelSolidAngle, _pixelAngle, _time, _brightness, _depth;
    private readonly EffectParameter? _planToRender;
    private readonly EffectParameter? _envProbe, _envMapSize, _envNear, _mirror, _glareScale, _glareCore, _glareDisplay;
    private readonly EffectParameter? _slotBase;
    private readonly EffectTechnique _environment, _mirrorTechnique, _resolved, _visibility;

    public AirportLightRenderer(GraphicsDevice device, Effect lightsEffect)
    {
        _device = device;
        _effect = lightsEffect;
        _uniforms = new SceneUniforms(lightsEffect);
        var p = lightsEffect.Parameters;
        _viewProj = p["ViewProj"];
        _planToRender = p["PlanToRender"];
        _screen = p["ScreenSize"];
        _pixelSolidAngle = p["PixelSolidAngle"];
        _pixelAngle = p["PixelAngle"];
        _time = p["Time"];
        _brightness = p["Brightness"];
        _depth = p["SceneDepthTexture"];
        _envProbe = p["EnvProbe"];
        _envMapSize = p["EnvMapSize"];
        _envNear = p["EnvNearRadius"];
        _slotBase = p["LampSlotBase"];
        _environment = lightsEffect.Techniques["Environment"];
        _mirrorTechnique = lightsEffect.Techniques["Mirror"];
        _resolved = lightsEffect.Techniques["ResolvedLights"];
        _visibility = lightsEffect.Techniques["Visibility"];
        _mirror = p["Mirror"];
        _glareScale = p["GlareScale"];
        _glareCore = p["GlareCoreShare"];
        _glareDisplay = p["GlareDisplay"];
    }

    /// <summary>Sprite vertices of an airport's lights (4 per light), positioned on its height field (worker thread).</summary>
    public static (AirportLightVertex[] Vertices, int Count) BuildVertices(AirportLayout layout, IReadOnlyList<AirportLight> lights)
    {
        int count = lights.Count;
        var vertices = new AirportLightVertex[count * 4];
        for (int i = 0; i < count; i++)
        {
            var l = lights[i];
            double y = layout.HeightOffset(l.Position) - layout.Curvature.Drop(l.Position.East, l.Position.North) + InsetLift + l.Height;
            var position = new Vector3((float)l.Position.East, (float)y, (float)-l.Position.North);
            var c = ColourOf(l.Colour) * (float)l.Intensity;
            var colour = new Vector4(c, (float)l.OmniFraction);
            var beam = new Vector4((float)Math.Sin(l.BeamHeading), (float)-Math.Cos(l.BeamHeading), (float)l.BeamElevation, (float)l.PapiTransition);
            var spread = new Vector4((float)(1 / (l.HalfAngleHorizontal * l.HalfAngleHorizontal)),
                (float)(1 / (l.HalfAngleVertical * l.HalfAngleVertical)), (float)l.FlashPeriod,
                // w: 1 = floodlight (on/off, seen from below); else −(lens height above the pavement's water film), for the wet mirror
                l.Function == LightFunction.ApronFloodlight ? 1 : -(float)(l.Height + MirrorPlaneOffset));
            float lens = LensRadius(l.Function);
            for (int k = 0; k < 4; k++)
            {
                var corner = new Vector2(k is 1 or 2 ? 1 : -1, k >= 2 ? 1 : -1);
                vertices[i * 4 + k] = new AirportLightVertex(position, new Vector4(corner, lens, (float)l.FlashOffset), colour, beam, spread, i);
            }
        }
        return (vertices, count);
    }

    /// <summary>
    /// Linear Rec.709 colour of each aviation colour, normalised to luminance 1 (so the stored value
    /// times the intensity in cd is photometrically right). Chromaticities inside the ICAO Annex 14
    /// Appendix 1 boundaries: variable white ≈ 3 300 K (halogen at its night step), aviation yellow (0.56, 0.43),
    /// green (0.17, 0.60), red (0.69, 0.30), blue (0.14, 0.08); out-of-gamut parts are clipped to sRGB.
    /// </summary>
    public static Vector3 ColourOf(AviationColour colour)
    {
        var rgb = colour switch
        {
            AviationColour.White => Colorimetry.BlackbodyColor(3300),
            AviationColour.Yellow => Colorimetry.ChromaticityToLinearSrgb(0.56, 0.43),
            AviationColour.Green => Colorimetry.ChromaticityToLinearSrgb(0.17, 0.60),
            AviationColour.Red => Colorimetry.ChromaticityToLinearSrgb(0.69, 0.30),
            AviationColour.Floodlight => Colorimetry.BlackbodyColor(4000),
            _ => Colorimetry.ChromaticityToLinearSrgb(0.14, 0.08),
        };
        var v = new Vector3((float)Math.Max(rgb.R, 0), (float)Math.Max(rgb.G, 0), (float)Math.Max(rgb.B, 0));
        float luminance = 0.2126f * v.X + 0.7152f * v.Y + 0.0722f * v.Z;
        return v / Math.Max(luminance, 1e-6f);
    }

    /// <summary>Radius of the lens (or lamp group) of a fitting, m: sets the sprite size once it is resolved.</summary>
    private static float LensRadius(LightFunction f) => f switch
    {
        LightFunction.Papi => 0.3f,
        LightFunction.Approach or LightFunction.ApproachSideRow or LightFunction.SequencedFlasher => 0.15f,
        LightFunction.RunwayEdge or LightFunction.TaxiwayEdge or LightFunction.RunwayGuard => 0.1f,
        LightFunction.ApronFloodlight => 0.3f, // one projector glass, 0.6 m × 0.36 m (drawn as a rectangle once resolved)
        _ => 0.08f,
    };

    /// <summary>
    /// Splats the lights of <paramref name="airports"/> into the bound octahedral environment map (additive) as seen from
    /// <paramref name="probe"/> (camera-relative), except those within <paramref name="nearRadius"/> (local lights): each light's illuminance there over the solid angle of a texel, so
    /// the IBL prefilter turns them into reflections on the aircraft (EnvironmentLighting). Keeps target and viewport.
    /// </summary>
    public void DrawEnvironment(RenderContext ctx, Vector3 probe, int mapSize, float brightness, IReadOnlyList<AirportGpu> airports, float nearRadius)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(airports);
        if (brightness <= 0 || airports.Count == 0)
            return;
        _effect.CurrentTechnique = _environment;
        _uniforms.Apply(ctx);
        _time?.SetValue(ctx.FlashClock);
        _brightness?.SetValue(brightness);
        _envProbe?.SetValue(probe);
        _envMapSize?.SetValue((float)mapSize);
        _envNear?.SetValue(nearRadius);
        _device.BlendState = BlendState.Additive;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        for (int a = 0; a < airports.Count; a++)
        {
            var airport = airports[a];
            if (airport.LightVertices is null || airport.LightIndices is null)
                continue;
            var plan = airport.PlanToRender(ctx);
            _planToRender?.SetValue(plan);
            _device.SetVertexBuffer(airport.LightVertices);
            _device.Indices = airport.LightIndices;
            foreach (var pass in _effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, airport.Data.LightCount * 2);
            }
        }
    }

    /// <summary>
    /// The lights' reflections in a wet pavement (binds the scene colour; the caller rebinds what it needs): drawn with the
    /// opaque scene, jittered, where the TAA resolves them with the wet ground. <paramref name="brightness"/> is the
    /// lighting panel step (0 = off). The lights themselves are drawn after the resolve (<see cref="DrawResolved"/>).
    /// </summary>
    public void DrawMirror(RenderContext ctx, HdrTargets targets, float brightness, IReadOnlyList<AirportGpu> airports)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(targets);
        if (brightness <= 0 || airports.Count == 0 || !HasWetAirport(airports))
            return;
        targets.BindScene();
        SetSpriteParameters(ctx, ctx.ViewProjection, ctx.ViewportSize.X, ctx.ViewportSize.Y, targets.LinearDepth, brightness);
        _device.BlendState = BlendState.Additive;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _effect.CurrentTechnique = _mirrorTechnique;
        for (int a = 0; a < airports.Count; a++)
        {
            var airport = airports[a];
            float wet = Math.Min(Math.Max(Wetness, (float)airport.Airport.Condition.Wetness), 1f);
            if (wet <= MirrorWetness || !Bind(ctx, airport))
                continue;
            _mirror?.SetValue(wet);
            DrawQuads(airport);
        }
        EndDraw();
    }

    private bool HasWetAirport(IReadOnlyList<AirportGpu> airports)
    {
        for (int a = 0; a < airports.Count; a++)
        {
            if (Math.Max(Wetness, (float)airports[a].Airport.Condition.Wetness) > MirrorWetness)
                return true;
        }
        return false;
    }

    /// <summary>Wetness below which no mirror image is drawn.</summary>
    private const float MirrorWetness = 0.02f;

    /// <summary>
    /// The lights' occlusion pass (<see cref="LampVisibility"/>, its atlas bound by <see cref="LampVisibility.BeginUpdate"/>):
    /// one history texel per light, measured against <paramref name="opaqueDepth"/> (this frame's, jittered). Same
    /// parameters as <see cref="DrawResolved"/> into a target of <paramref name="width"/> × <paramref name="height"/>, so the
    /// lights it measures are the ones drawn.
    /// </summary>
    public void DrawVisibility(RenderContext ctx, LampVisibility visibility, int width, int height, Texture2D opaqueDepth, float brightness,
        IReadOnlyList<AirportGpu> airports, Action<Effect> applyTransmittance)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(visibility);
        ArgumentNullException.ThrowIfNull(applyTransmittance);
        if (brightness <= 0 || airports.Count == 0)
            return;
        SetTransmittance(applyTransmittance);
        SetSpriteParameters(ctx, ctx.UnjitteredViewProjection, width, height, opaqueDepth, brightness);
        visibility.Apply(_effect, update: true, width);
        _effect.CurrentTechnique = _visibility;
        for (int a = 0; a < airports.Count; a++)
        {
            var airport = airports[a];
            if (!Bind(ctx, airport))
                continue;
            _slotBase?.SetValue((float)airport.EnsureLampSlots(visibility));
            DrawQuads(airport);
        }
        EndDraw();
    }

    /// <summary>
    /// The lights, after the TAA resolve (or after the opaque scene without TAA), into the bound <paramref name="target"/> with
    /// the unjittered projection, hidden as much as their occlusion history says (<paramref name="visibility"/>, updated
    /// this frame by <see cref="DrawVisibility"/>); <paramref name="applyTransmittance"/> sets the clouds' and the weather
    /// medium's transmittance (composited before, so not over these lights).
    /// </summary>
    public void DrawResolved(RenderContext ctx, RenderTarget2D target, Texture2D opaqueDepth, float brightness,
        IReadOnlyList<AirportGpu> airports, Action<Effect> applyTransmittance, LampVisibility visibility)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(applyTransmittance);
        ArgumentNullException.ThrowIfNull(visibility);
        if (brightness <= 0 || airports.Count == 0)
            return;
        SetTransmittance(applyTransmittance);
        SetSpriteParameters(ctx, ctx.UnjitteredViewProjection, target.Width, target.Height, opaqueDepth, brightness);
        visibility.Apply(_effect, update: false, target.Width);
        _device.BlendState = BlendState.Additive;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _effect.CurrentTechnique = _resolved;
        for (int a = 0; a < airports.Count; a++)
        {
            var airport = airports[a];
            if (!Bind(ctx, airport))
                continue;
            _slotBase?.SetValue((float)airport.EnsureLampSlots(visibility));
            DrawQuads(airport);
        }
        EndDraw();
    }

    private void SetTransmittance(Action<Effect> applyTransmittance)
    {
        var p = _effect.Parameters;
        p["FogParams"]?.SetValue(new Vector4(0, -1e6f, 1, 0));
        p["PrecipParams"]?.SetValue(new Vector4(0, -1e6f, 0, 0));
        p["CloudTransmittanceParams"]?.SetValue(Vector4.Zero);
        applyTransmittance(_effect);
    }

    private void SetSpriteParameters(RenderContext ctx, Matrix viewProjection, int width, int height, Texture2D depth, float brightness)
    {
        _uniforms.Apply(ctx);
        _viewProj?.SetValue(viewProjection);
        _screen?.SetValue(new Vector2(width, height));
        // The target may be the TAA's upsampled output (render scale < 1): angles per pixel of that target.
        float pixelAngle = ctx.PixelAngle * ctx.ViewportSize.X / width;
        _pixelSolidAngle?.SetValue(pixelAngle * pixelAngle);
        _pixelAngle?.SetValue(pixelAngle);
        _time?.SetValue(ctx.FlashClock);
        _brightness?.SetValue(brightness);
        _depth?.SetValue(depth);
        float glareScale = (float)LightSpriteMath.GlareScale(Glare);
        _glareScale?.SetValue(glareScale);
        _glareCore?.SetValue((float)(1 - glareScale * LightSpriteMath.GlareShare));
        _glareDisplay?.SetValue((float)LightSpriteMath.DisplayScale(Math.Max(ctx.EstimatedEv100, LightSpriteMath.GlareBoundEv100), ctx.PreExposure, ExposureBias));
    }

    // Binds an airport's light buffers and placement; false when it has none.
    private bool Bind(RenderContext ctx, AirportGpu airport)
    {
        if (airport.LightVertices is null || airport.LightIndices is null)
            return false;
        _planToRender?.SetValue(airport.PlanToRender(ctx));
        _device.SetVertexBuffer(airport.LightVertices);
        _device.Indices = airport.LightIndices;
        return true;
    }

    private void DrawQuads(AirportGpu airport)
    {
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, airport.Data.LightCount * 2);
        }
    }

    private void EndDraw()
    {
        // Unbind the depth, cloud and history textures: they are render targets again in the next passes.
        for (int i = 0; i < 5; i++)
            _device.Textures[i] = null;
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }
}
