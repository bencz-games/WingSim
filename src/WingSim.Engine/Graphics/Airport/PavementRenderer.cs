using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Terrain;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>
/// The paved surfaces of the loaded airports (<c>Pavement.fx</c>): one static mesh per airport
/// (<see cref="PavementMesh"/>), four draw calls (one per shader variant). Markings, wear and wetness are
/// evaluated in the pixel shader from the per-vertex piece coordinates. Opaque; writes colour + linear depth.
/// </summary>
public sealed class PavementRenderer : IDisposable
{
    /// <summary>
    /// Marks paved pixels in the stencil (1) so the terrain, drawn afterwards, skips them: both shaders write
    /// their depth (logarithmic), which defeats early depth rejection, and the hidden terrain under the
    /// runway would otherwise be shaded in full.
    /// </summary>
    public static readonly DepthStencilState MarkStencil = new()
    {
        Name = "PavementMarkStencil",
        DepthBufferEnable = true,
        DepthBufferWriteEnable = true,
        StencilEnable = true,
        StencilFunction = CompareFunction.Always,
        StencilPass = StencilOperation.Replace,
        ReferenceStencil = 1,
    };

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly Texture2D _noise;
    private readonly EffectTechnique[] _techniques;
    private readonly EffectTechnique _prepass;
    private readonly EffectParameter? _viewProj, _pixelAngle, _planToRenderX, _planToRenderY, _planToRenderZ, _lighting, _atlas, _atlasBlocks;

    /// <param name="device">Graphics device.</param>
    /// <param name="pavementEffect">Compiled Pavement.fx.</param>
    /// <param name="loadTexture">Loads a texture by name relative to Content/Textures/Ground (e.g. "asphalt_albedo").</param>
    public PavementRenderer(GraphicsDevice device, Effect pavementEffect, Func<string, Texture2D> loadTexture)
    {
        _device = device;
        _effect = pavementEffect;
        _uniforms = new SceneUniforms(pavementEffect);
        var p = pavementEffect.Parameters;
        _viewProj = p["ViewProj"];
        _pixelAngle = p["PixelAngleGround"];
        _planToRenderX = p["PlanToRenderX"];
        _planToRenderY = p["PlanToRenderY"];
        _planToRenderZ = p["PlanToRenderZ"];
        _lighting = p["PavementLighting"];
        _atlas = p["MarkingAtlasTexture"];
        _atlasBlocks = p["MarkingAtlasBlocks"];
        foreach (var (parameter, texture) in new[]
                 {
                     ("AsphaltAlbedoTexture", "asphalt_albedo"), ("AsphaltNormalTexture", "asphalt_n"), ("AsphaltOrhTexture", "asphalt_orh"),
                     ("ConcreteAlbedoTexture", "concrete_albedo"), ("ConcreteNormalTexture", "concrete_n"), ("ConcreteOrhTexture", "concrete_orh"),
                 })
            GroundTextures.Bind(pavementEffect, loadTexture, parameter, texture);
        p["Unity"]?.SetValue(1f); // see Pavement.fx: keeps the two surface evaluations apart
        _noise = GroundTextures.CreateNoise(device);
        p["NoiseTexture"]?.SetValue(_noise);
        _techniques =
        [
            pavementEffect.Techniques["RunwayAsphalt"], pavementEffect.Techniques["RunwayConcrete"],
            pavementEffect.Techniques["OtherAsphalt"], pavementEffect.Techniques["OtherConcrete"],
        ];
        _prepass = pavementEffect.Techniques["Prepass"];
    }

    /// <summary>Wetness of every pavement from the weather (0 dry … 1 standing water); an airport's own condition can only add to it.</summary>
    public float Wetness { get; set; }

    /// <summary>Apron floodlights: 0 off, 1 on (they are switched with the aerodrome lighting, not dimmed).</summary>
    public float Floodlights { get; set; }

    /// <summary>Colour of the floodlights (≈ 4 000 K LED), linear Rec.709 at luminance 1.</summary>
    private static readonly Vector3 FloodColour = AirportLightRenderer.ColourOf(AviationColour.Floodlight);

    /// <summary>Draws the pavements (MRT colour + linear depth must be bound), marking them in the stencil: draw before the terrain.</summary>
    public void Draw(RenderContext ctx, IReadOnlyList<AirportGpu> airports)
    {
        bool begun = false;
        for (int a = 0; a < airports.Count; a++)
        {
            var airport = airports[a];
            if (airport.PavementVertices is null || airport.PavementIndices is null)
                continue;
            if (!begun)
            {
                Setup(ctx);
                begun = true;
            }
            Bind(ctx, airport);
            _device.DepthStencilState = MarkStencil;
            var ranges = airport.Data.PavementRanges;
            for (int k = 0; k < _techniques.Length; k++)
                Draw(_techniques[k], ranges[k].Start, ranges[k].Triangles);
        }
        if (begun)
        {
            GroundTextures.End(_device);
            _device.DepthStencilState = DepthStencilState.Default;
        }
    }

    /// <summary>Depth/normal pre-pass for GTAO (pre-pass targets bound by the frame).</summary>
    public void DrawPrepass(RenderContext ctx, IReadOnlyList<AirportGpu> airports)
    {
        bool begun = false;
        for (int a = 0; a < airports.Count; a++)
        {
            var airport = airports[a];
            if (airport.PavementVertices is null || airport.PavementIndices is null)
                continue;
            if (!begun)
            {
                Setup(ctx);
                begun = true;
            }
            Bind(ctx, airport);
            Draw(_prepass, 0, airport.PavementIndices.IndexCount / 3);
        }
        if (begun)
            GroundTextures.End(_device);
    }

    private void Setup(RenderContext ctx)
    {
        _uniforms.Apply(ctx);
        _viewProj?.SetValue(ctx.ViewProjection);
        _pixelAngle?.SetValue(ctx.PixelAngle);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = RasterizerState.CullNone;
        GroundTextures.Begin(_device);
    }

    private void Bind(RenderContext ctx, AirportGpu airport)
    {
        var plan = airport.PlanToRender(ctx); // columns of the row-vector matrix: PlanToRender{X,Y,Z}
        _planToRenderX?.SetValue(new Microsoft.Xna.Framework.Vector4(plan.M11, plan.M21, plan.M31, plan.M41));
        _planToRenderY?.SetValue(new Microsoft.Xna.Framework.Vector4(plan.M12, plan.M22, plan.M32, plan.M42));
        _planToRenderZ?.SetValue(new Microsoft.Xna.Framework.Vector4(plan.M13, plan.M23, plan.M33, plan.M43));
        // rgb: Lambertian radiance per lux of floodlight illuminance (colour · on · PreExposure / π); a: wetness
        // (0–1) + 2 × the local lights the pavement evaluates (the floodlights, listed last, are its vertex term).
        var flood = FloodColour * (Floodlights * ctx.PreExposure / MathF.PI);
        float wetness = Math.Min(Math.Max(Wetness, (float)airport.Airport.Condition.Wetness), 1);
        int localLights = ctx.Lighting?.LocalLightCountExceptFloodlights ?? 0;
        _lighting?.SetValue(new Vector4(flood, wetness + 2 * localLights));
        _atlas?.SetValue(airport.MarkingAtlas);
        _atlasBlocks?.SetValue((float)Math.Max(2, airport.Airport.Layout.Runways.Count * 2));
        _device.SetVertexBuffer(airport.PavementVertices);
        _device.Indices = airport.PavementIndices;
    }

    private void Draw(EffectTechnique technique, int startIndex, int triangles)
    {
        if (triangles == 0)
            return;
        _effect.CurrentTechnique = technique;
        foreach (var pass in technique.Passes)
        {
            pass.Apply();
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, startIndex, triangles);
        }
    }

    public void Dispose() => _noise.Dispose();
}
