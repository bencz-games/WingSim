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
public readonly struct AirportLightVertex(Vector3 position, Vector4 corner, Vector4 colour, Vector4 beam, Vector4 spread) : IVertexType
{
    public static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 0),
        new VertexElement(28, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1),
        new VertexElement(44, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 2),
        new VertexElement(60, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 3));

    public readonly Vector3 Position = position;
    public readonly Vector4 Corner = corner;
    public readonly Vector4 Colour = colour;
    public readonly Vector4 Beam = beam;
    public readonly Vector4 Spread = spread;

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
/// Drawn additively into the HDR colour target after the opaque pass (and its planar shadows), before
/// the volumetric clouds, which therefore dim them. Occlusion is tested in the pixel shader against the
/// linear-depth target at the light's centre pixel, so only the colour target is bound while drawing.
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
    private readonly EffectParameter? _viewProj, _planToRenderX, _planToRenderY, _planToRenderZ, _screen, _pixelSolidAngle, _pixelAngle, _time, _brightness, _depth;
    private readonly EffectParameter? _planToRender;
    private readonly EffectParameter? _envProbe, _envMapSize, _envNear, _mirror, _glareScale, _glareCore, _glareDisplay;
    private readonly EffectTechnique _sprites, _environment, _mirrorTechnique;
    private readonly EffectTechnique? _resolved;   // the SM 6.0 library only

    public AirportLightRenderer(GraphicsDevice device, Effect lightsEffect)
    {
        _device = device;
        _effect = lightsEffect;
        _uniforms = new SceneUniforms(lightsEffect);
        var p = lightsEffect.Parameters;
        _viewProj = p["ViewProj"];
        _planToRenderX = p["PlanToRenderX"];
        _planToRenderY = p["PlanToRenderY"];
        _planToRenderZ = p["PlanToRenderZ"];
        _planToRender = p["PlanToRender"];   // SM 6.0 library: the matrix itself (DesktopGL: three columns)
        _screen = p["ScreenSize"];
        _pixelSolidAngle = p["PixelSolidAngle"];
        _pixelAngle = p["PixelAngle"];
        _time = p["Time"];
        _brightness = p["Brightness"];
        _depth = p["SceneDepthTexture"];
        _envProbe = p["EnvProbe"];
        _envMapSize = p["EnvMapSize"];
        _envNear = p["EnvNearRadius"];
        _sprites = lightsEffect.Techniques["Lights"];
        _environment = lightsEffect.Techniques["Environment"];
        _mirrorTechnique = lightsEffect.Techniques["Mirror"];
        _resolved = lightsEffect.Techniques["ResolvedLights"];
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
                vertices[i * 4 + k] = new AirportLightVertex(position, new Vector4(corner, lens, (float)l.FlashOffset), colour, beam, spread);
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
        _time?.SetValue(ctx.Time);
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
            _planToRenderX?.SetValue(new Vector4(plan.M11, plan.M21, plan.M31, plan.M41));
            _planToRenderY?.SetValue(new Vector4(plan.M12, plan.M22, plan.M32, plan.M42));
            _planToRenderZ?.SetValue(new Vector4(plan.M13, plan.M23, plan.M33, plan.M43));
            _planToRender?.SetValue(plan);
            _device.SetVertexBuffer(airport.LightVertices);
            _device.Indices = airport.LightIndices;
            foreach (var pass in _effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, airport.Data.LightCount * 2);
            }
        }
        _effect.CurrentTechnique = _sprites;
    }

    /// <summary>Whether the lights can be drawn after the TAA resolve (<see cref="DrawResolved"/>).</summary>
    public bool CanDrawResolved => _resolved is not null;

    /// <summary>
    /// Draws the lights of <paramref name="airports"/> additively into the scene colour (binds it; the caller
    /// rebinds what it needs), and their reflections in a wet pavement. <paramref name="brightness"/> is the lighting
    /// panel step (0 = off). The sprites are left out when this frame draws them after the resolve
    /// (<see cref="RenderContext.LightsAfterResolve"/>, <see cref="DrawResolved"/>).
    /// </summary>
    public void Draw(RenderContext ctx, HdrTargets targets, float brightness, IReadOnlyList<AirportGpu> airports)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(targets);
        if (brightness <= 0 || airports.Count == 0)
            return;
        targets.BindScene();
        bool sprites = !(ctx.LightsAfterResolve && _resolved is not null);
        DrawLights(ctx, sprites ? _sprites : null, ctx.ViewProjection, ctx.ViewportSize.X, ctx.ViewportSize.Y, targets.LinearDepth,
            brightness, airports, mirror: true);
    }

    /// <summary>
    /// The sprites after the TAA resolve, into the bound <paramref name="target"/> with the unjittered projection, their
    /// occlusion tested against <paramref name="opaqueDepth"/>; <paramref name="applyTransmittance"/> sets the clouds'
    /// and the weather medium's transmittance (composited before the resolve, so not over these lights).
    /// </summary>
    public void DrawResolved(RenderContext ctx, RenderTarget2D target, Texture2D opaqueDepth, float brightness,
        IReadOnlyList<AirportGpu> airports, Action<Effect> applyTransmittance)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(applyTransmittance);
        if (_resolved is null || brightness <= 0 || airports.Count == 0)
            return;
        var p = _effect.Parameters;
        p["FogParams"]?.SetValue(new Vector4(0, -1e6f, 1, 0));
        p["PrecipParams"]?.SetValue(new Vector4(0, -1e6f, 0, 0));
        p["CloudTransmittanceParams"]?.SetValue(Vector4.Zero);
        applyTransmittance(_effect);
        DrawLights(ctx, _resolved, ctx.UnjitteredViewProjection, target.Width, target.Height, opaqueDepth, brightness, airports, mirror: false);
    }

    private void DrawLights(RenderContext ctx, EffectTechnique? technique, Matrix viewProjection, int width, int height, Texture2D depth,
        float brightness, IReadOnlyList<AirportGpu> airports, bool mirror)
    {
        _uniforms.Apply(ctx);
        _viewProj?.SetValue(viewProjection);
        _screen?.SetValue(new Vector2(width, height));
        // The target may be the TAA's upsampled output (render scale < 1): angles per pixel of that target.
        float pixelAngle = ctx.PixelAngle * ctx.ViewportSize.X / width;
        _pixelSolidAngle?.SetValue(pixelAngle * pixelAngle);
        _pixelAngle?.SetValue(pixelAngle);
        _time?.SetValue(ctx.Time);
        _brightness?.SetValue(brightness);
        _depth?.SetValue(depth);
        float glareScale = (float)LightSpriteMath.GlareScale(Glare);
        _glareScale?.SetValue(glareScale);
        _glareCore?.SetValue((float)(1 - glareScale * LightSpriteMath.GlareShare));
        _glareDisplay?.SetValue((float)LightSpriteMath.DisplayScale(Math.Max(ctx.EstimatedEv100, LightSpriteMath.GlareBoundEv100), ctx.PreExposure, ExposureBias));

        _device.BlendState = BlendState.Additive;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        for (int a = 0; a < airports.Count; a++)
        {
            var airport = airports[a];
            if (airport.LightVertices is null || airport.LightIndices is null)
                continue;
            var plan = airport.PlanToRender(ctx); // columns of the row-vector matrix: PlanToRender{X,Y,Z}
            _planToRenderX?.SetValue(new Vector4(plan.M11, plan.M21, plan.M31, plan.M41));
            _planToRenderY?.SetValue(new Vector4(plan.M12, plan.M22, plan.M32, plan.M42));
            _planToRenderZ?.SetValue(new Vector4(plan.M13, plan.M23, plan.M33, plan.M43));
            _planToRender?.SetValue(plan);
            _device.SetVertexBuffer(airport.LightVertices);
            _device.Indices = airport.LightIndices;
            if (technique is not null)
            {
                _effect.CurrentTechnique = technique;
                foreach (var pass in _effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, airport.Data.LightCount * 2);
                }
            }
            // On a wet airport every light is seen again in the water film.
            float wet = Math.Min(Math.Max(Wetness, (float)airport.Airport.Condition.Wetness), 1f);
            if (mirror && wet > 0.02f)
            {
                _effect.CurrentTechnique = _mirrorTechnique;
                _mirror?.SetValue(wet);
                foreach (var pass in _effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, airport.Data.LightCount * 2);
                }
            }
        }
        // Unbind the depth and cloud textures: they are render targets again in the next passes.
        for (int i = 0; i < 4; i++)
            _device.Textures[i] = null;
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }
}
