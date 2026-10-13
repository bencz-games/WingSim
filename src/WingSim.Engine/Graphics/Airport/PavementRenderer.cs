using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Terrain;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>
/// The paved surfaces of the loaded airports (<c>Pavement.fx</c>): one static mesh per airport
/// (<see cref="PavementMesh"/>), six draw calls (one per shader variant, the skirts' two flat ones included). Markings, wear and wetness are
/// evaluated in the pixel shader from the per-vertex piece coordinates. Opaque; writes colour + linear depth.
/// </summary>
public sealed class PavementRenderer : IDisposable
{
    /// <summary>Highest stencil value a pavement layer uses (layer + 1; runways are layer 14 and up, one per runway).</summary>
    public const int MaxStencilLayer = 254;

    /// <summary>
    /// Layer pre-pass states, per stencil value: depth test and write (the log depth with the layer bias), and the
    /// piece's layer + 1 into the stencil where it wins. Every paved pixel then holds a non-zero stencil, which the
    /// terrain (drawn afterwards, testing "= 0") also uses to skip the pixels the pavement covers.
    /// </summary>
    private static readonly DepthStencilState?[] MarkLayer = new DepthStencilState?[MaxStencilLayer + 1];

    /// <summary>Shading pass states, per stencil value: depth test and write off, only the pixels holding that layer.</summary>
    private static readonly DepthStencilState?[] ShadeLayer = new DepthStencilState?[MaxStencilLayer + 1];

    private static DepthStencilState Mark(int value) => MarkLayer[value] ??= new DepthStencilState
    {
        Name = "PavementMarkLayer" + value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        DepthBufferEnable = true,
        DepthBufferWriteEnable = true,
        StencilEnable = true,
        StencilFunction = CompareFunction.Always,
        StencilPass = StencilOperation.Replace,
        ReferenceStencil = value,
    };

    private static DepthStencilState Shade(int value) => ShadeLayer[value] ??= new DepthStencilState
    {
        Name = "PavementShadeLayer" + value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        DepthBufferEnable = false,
        DepthBufferWriteEnable = false,
        StencilEnable = true,
        StencilFunction = CompareFunction.Equal,
        StencilPass = StencilOperation.Keep,
        StencilFail = StencilOperation.Keep,
        ReferenceStencil = value,
    };

    /// <summary>Stencil value of a pavement layer.</summary>
    public static int StencilOf(int layer) => Math.Clamp(layer + 1, 1, MaxStencilLayer);

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly Texture2D _noise;
    private readonly EffectTechnique[] _techniques;

    /// <summary>
    /// <see cref="_techniques"/> compiled without the local shadow maps (Pavement.fx, <c>maps</c> = false): drawn in the
    /// frames that have none (by day, or no lamp or floodlight near), where that code only costs registers. The same
    /// image: with no map, the shader's local shadow terms are 1 and the floodlight shadow loss 0.
    /// </summary>
    private readonly EffectTechnique[] _techniquesNoMaps;
    private readonly EffectTechnique _prepass, _layerDepth;
    private readonly EffectParameter? _viewProj, _pixelAngle, _planToRenderX, _planToRenderY, _planToRenderZ, _lighting, _atlas, _atlasBlocks;
    // SM 6.0 library (Vulkan): the plan transform as a matrix and the lighting values unpacked; the DesktopGL shader has
    // the packed forms. Each build finds its own.
    private readonly EffectParameter? _planToRender, _floodlight, _wetness, _localLights;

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
        _planToRender = p["PlanToRender"];
        _floodlight = p["PavementFloodlight"];
        _wetness = p["PavementWetness"];
        _localLights = p["PavementLocalLights"];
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
            pavementEffect.Techniques["SkirtAsphalt"], pavementEffect.Techniques["SkirtConcrete"],
        ];
        _techniquesNoMaps =
        [
            pavementEffect.Techniques["RunwayAsphaltNoMaps"], pavementEffect.Techniques["RunwayConcreteNoMaps"],
            pavementEffect.Techniques["OtherAsphaltNoMaps"], pavementEffect.Techniques["OtherConcreteNoMaps"],
            _techniques[4], _techniques[5],
        ];
        _prepass = pavementEffect.Techniques["Prepass"];
        _layerDepth = pavementEffect.Techniques["LayerDepth"];
    }

    /// <summary>
    /// GPU budget of the pavement section, ms: the reference runway view (SBGR 10L, <c>--orbit 160,3,45</c>, High,
    /// 1600 × 900) on the reference GPU (GTX 1050 Ti). The capture report checks the measured mean against it.
    /// </summary>
    public const double BudgetMs = 2.2;

    /// <summary>
    /// Counts pixels per <see cref="PavementMesh.Variant"/> with occlusion queries (for captures and budget checks,
    /// <c>--gpu-timing</c>): <see cref="Visible"/> round the shaded draws (fragments that pass the depth test), and,
    /// through <see cref="CountFragments"/>, <see cref="Rasterized"/> — every fragment the variant's triangles cover,
    /// depth test off. Pavement.fx writes its (logarithmic) depth, so there is no early depth rejection: every
    /// rasterized fragment is shaded, hidden or not, and the rasterized count is the shading work.
    /// </summary>
    public bool CountPixels { get; set; }

    /// <summary>Mean fragments per frame that passed the depth test, per variant.</summary>
    public PixelCounter Visible { get; } = new();

    /// <summary>Mean fragments per frame rasterized (depth test off), per variant.</summary>
    public PixelCounter Rasterized { get; } = new();

    /// <summary>No colour written to any of the bound targets (pixel counting).</summary>
    private static readonly BlendState NoColour = new()
    {
        Name = "PavementCountOnly",
        ColorWriteChannels = ColorWriteChannels.None,
        ColorWriteChannels1 = ColorWriteChannels.None,
        ColorWriteChannels2 = ColorWriteChannels.None,
        ColorWriteChannels3 = ColorWriteChannels.None,
    };

    /// <summary>
    /// Occlusion queries per (airport slot, variant), read back a few frames late without stalling: a query still in
    /// flight is skipped that frame; a frame is closed when slot 0's first query comes back.
    /// </summary>
    public sealed class PixelCounter : IDisposable
    {
        public const int Airports = 4, Variants = 6;
        private readonly OcclusionQuery?[] _queries = new OcclusionQuery?[Airports * Variants];
        private readonly bool[] _pending = new bool[Airports * Variants];
        private readonly long[] _sum = new long[Variants];
        private readonly long[] _frame = new long[Variants];
        private int _frames;

        /// <summary>Mean pixels per frame of a variant since counting started.</summary>
        public double PerFrame(PavementMesh.Variant variant) => _frames > 0 ? (double)_sum[(int)variant] / _frames : 0;

        /// <summary>The query to wrap a draw of an airport slot and variant in, or null (in flight, or slot out of range).</summary>
        public OcclusionQuery? Next(GraphicsDevice device, int airport, int variant)
        {
            if (airport >= Airports || variant >= Variants)
                return null;
            int i = airport * Variants + variant;
            var q = _queries[i] ??= new OcclusionQuery(device);
            if (_pending[i])
            {
                if (!q.IsComplete)
                    return null;
                _frame[variant] += q.PixelCount;
                if (i == 0)
                {
                    for (int k = 0; k < Variants; k++)
                    {
                        _sum[k] += _frame[k];
                        _frame[k] = 0;
                    }
                    _frames++;
                }
            }
            _pending[i] = true;
            return q;
        }

        public void Dispose()
        {
            foreach (var q in _queries)
                q?.Dispose();
        }
    }

    /// <summary>
    /// Pixel counting pass (<see cref="CountPixels"/>): draws every variant again, depth test and colour writes off,
    /// through the cheap pre-pass shader, counting the fragments it covers. Call outside the timed pavement section.
    /// </summary>
    public void CountFragments(RenderContext ctx, IReadOnlyList<AirportGpu> airports)
    {
        ArgumentNullException.ThrowIfNull(airports);
        if (!CountPixels)
            return;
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
            _device.DepthStencilState = DepthStencilState.None;
            _device.BlendState = NoColour;
            int variant = -1;
            OcclusionQuery? query = null;
            foreach (var r in airport.Data.PavementRanges)
            {
                if ((int)r.Variant != variant)
                {
                    query?.End();
                    variant = (int)r.Variant;
                    query = Rasterized.Next(_device, a, variant);
                    query?.Begin();
                }
                Draw(_prepass, r.Start, r.Triangles);
            }
            query?.End();
        }
        if (begun)
        {
            GroundTextures.End(_device);
            _device.DepthStencilState = DepthStencilState.Default;
            _device.BlendState = BlendState.Opaque;
        }
    }

    /// <summary>Wetness of every pavement from the weather (0 dry … 1 standing water); an airport's own condition can only add to it.</summary>
    public float Wetness { get; set; }

    /// <summary>Apron floodlights: 0 off, 1 on (they are switched with the aerodrome lighting, not dimmed).</summary>
    public float Floodlights { get; set; }

    /// <summary>Colour of the floodlights (≈ 4 000 K LED), linear Rec.709 at luminance 1.</summary>
    private static readonly Vector3 FloodColour = AirportLightRenderer.ColourOf(AviationColour.Floodlight);

    /// <summary>
    /// Draws the pavements (MRT colour + linear depth must be bound), marking them in the stencil: draw before the
    /// terrain. Two passes per airport: the layer pre-pass (depth and the layer into the stencil, no colour, a
    /// trivial shader) and the shading pass, each layer only where it is the visible one (see Pavement.fx).
    /// </summary>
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
            var ranges = airport.Data.PavementRanges;
            _device.BlendState = NoColour;
            foreach (var r in ranges)
            {
                _device.DepthStencilState = Mark(StencilOf(r.Layer));
                Draw(_layerDepth, r.Start, r.Triangles);
            }
            _device.BlendState = BlendState.Opaque;
            var techniques = HasLocalShadowMap(ctx) ? _techniques : _techniquesNoMaps;
            int variant = -1;
            OcclusionQuery? query = null;
            foreach (var r in ranges)
            {
                if ((int)r.Variant != variant)
                {
                    // Ranges come by variant: one query spans all of a variant's layers.
                    query?.End();
                    variant = (int)r.Variant;
                    query = CountPixels ? Visible.Next(_device, a, variant) : null;
                    query?.Begin();
                }
                _device.DepthStencilState = Shade(StencilOf(r.Layer));
                Draw(techniques[variant], r.Start, r.Triangles);
            }
            query?.End();
        }
        if (begun)
        {
            GroundTextures.End(_device);
            _device.DepthStencilState = DepthStencilState.Default;
            _device.BlendState = BlendState.Opaque;
        }
    }

    /// <summary>Whether this frame has a local shadow map in use (LightingUniforms uploads −1 slots without a map).</summary>
    private static bool HasLocalShadowMap(RenderContext ctx) =>
        ctx.Lighting is { LocalShadowMap: not null } l && (l.LocalShadowLights.X >= 0 || l.LocalShadowLights.Y >= 0);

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
        _planToRender?.SetValue(plan);
        // rgb: Lambertian radiance per lux of floodlight illuminance (colour · on · PreExposure / π); a: wetness
        // (0–1) + 2 × the local lights the pavement evaluates (the floodlights, listed last, are its vertex term).
        var flood = FloodColour * (Floodlights * ctx.PreExposure / MathF.PI);
        float wetness = Math.Min(Math.Max(Wetness, (float)airport.Airport.Condition.Wetness), 1);
        int localLights = ctx.Lighting?.LocalLightCountExceptFloodlights ?? 0;
        _lighting?.SetValue(new Vector4(flood, wetness + 2 * localLights));
        _floodlight?.SetValue(flood);
        _wetness?.SetValue(wetness);
        _localLights?.SetValue((float)localLights);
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

    public void Dispose()
    {
        _noise.Dispose();
        Visible.Dispose();
        Rasterized.Dispose();
    }
}
