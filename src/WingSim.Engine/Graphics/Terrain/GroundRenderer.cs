using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Airport;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Terrain;

/// <summary>
/// Draws the ground with <c>Ground.fx</c>: the curved-earth terrain (a camera-centred polar grid out to
/// 190 km, procedural land cover + CC0 photoscan detail) and the airport pavements of an
/// <see cref="AirportLayout"/>. Both are opaque and write colour + linear depth (MRT bound), like the
/// Model.fx techniques.
/// <para>
/// Precision: the terrain mesh is camera-relative, and world-anchored patterns receive the camera
/// position wrapped in double precision to the shader's pattern periods (16 384 m for detail,
/// 262 144 m for land cover), so the ground is stable and sharp anywhere on the planet. The pavement
/// mesh is anchored at the airport plan origin (a few km at most: float is exact enough).
/// </para>
/// </summary>
public sealed class GroundRenderer : IDisposable
{
    /// <summary>Outer radius of the terrain grid, m (beyond the far plane the sky takes over).</summary>
    public const float TerrainRadius = 190_000f;

    private const int Rings = 120, Segments = 128;
    private const double DetailWrap = 16_384, MacroWrap = 262_144;
    private const int MaxPaved = 24;

    // Mean linear colour of the terrain detail textures (tools/textures/prepare_ground_textures.py output):
    // the shader multiplies the land-cover colour by texture / mean.
    private static readonly Vector3 GrassMean = new(0.0748f, 0.0945f, 0.0204f);
    private static readonly Vector3 GrassDirtMean = new(0.1216f, 0.1134f, 0.0423f);
    private static readonly Vector3 SoilMean = new(0.173f, 0.123f, 0.0731f);

    private static readonly SamplerState Anisotropic = new()
    {
        Name = "GroundAnisotropic",
        Filter = TextureFilter.Anisotropic,
        MaxAnisotropy = 8,
        AddressU = TextureAddressMode.Wrap,
        AddressV = TextureAddressMode.Wrap,
        AddressW = TextureAddressMode.Wrap,
    };

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly EffectTechnique _terrain, _pavement;
    private readonly VertexBuffer _terrainVertices, _pavementVertices;
    private readonly IndexBuffer _terrainIndices, _pavementIndices;
    private readonly int _terrainTriangles, _pavementTriangles;
    private readonly AirportLayout _layout;
    private readonly Vec3d _planOrigin;
    private readonly Vector4[] _pavedBox = new Vector4[MaxPaved], _pavedHalf = new Vector4[MaxPaved];
    private readonly (Vec3d Centre, Vector2 Axis, Vector2 Half)[] _paved;
    private readonly (Vec3d Centre, Vector2 Axis, Vector2 Half) _airportBox, _stripBox;

    private readonly EffectParameter _viewProj, _pixelAngle, _cameraAnchor, _invRadius, _detailOrigin, _macroOrigin;
    private readonly EffectParameter? _airportBoxP, _airportHalfP, _stripBoxP, _stripHalfP, _pavedBoxP, _pavedHalfP, _pavedCountP;
    private readonly EffectParameter? _anchorOffset, _wetness;

    /// <param name="device">Graphics device.</param>
    /// <param name="groundEffect">Compiled Ground.fx.</param>
    /// <param name="loadTexture">Loads a texture by name relative to Content/Textures/Ground (e.g. "asphalt_albedo").</param>
    /// <param name="layout">Airport layout (pavements, boundary for the airport grass).</param>
    /// <param name="planOrigin">Render position of the layout's plan origin.</param>
    public GroundRenderer(GraphicsDevice device, Effect groundEffect, Func<string, Texture2D> loadTexture, AirportLayout layout, Vec3d planOrigin)
    {
        _device = device;
        _effect = groundEffect;
        _layout = layout;
        _planOrigin = planOrigin;
        _uniforms = new SceneUniforms(groundEffect);
        _terrain = groundEffect.Techniques["Terrain"];
        _pavement = groundEffect.Techniques["Pavement"];
        var p = groundEffect.Parameters;
        _viewProj = p["ViewProj"];
        _pixelAngle = p["PixelAngleGround"];
        _cameraAnchor = p["CameraAnchor"];
        _invRadius = p["CurvatureInvRadius"];
        _detailOrigin = p["TerrainDetailOrigin"];
        _macroOrigin = p["TerrainMacroOrigin"];
        _airportBoxP = p["AirportBox"];
        _airportHalfP = p["AirportHalf"];
        _stripBoxP = p["RunwayStripBox"];
        _stripHalfP = p["RunwayStripHalf"];
        _pavedBoxP = p["PavedBox"];
        _pavedHalfP = p["PavedHalf"];
        _pavedCountP = p["PavedCount"];
        _anchorOffset = p["AnchorOffset"];
        _wetness = p["Wetness"];

        p["GrassMean"]?.SetValue(GrassMean);
        p["GrassDirtMean"]?.SetValue(GrassDirtMean);
        p["SoilMean"]?.SetValue(SoilMean);
        _invRadius.SetValue(new Vector2((float)(1 / layout.Curvature.PrimeVertical), (float)(1 / layout.Curvature.Meridional)));
        BindTextures(p, loadTexture);

        (_terrainVertices, _terrainIndices, _terrainTriangles) = BuildTerrain(device);
        var (vertices, indices) = PavementMesh.Build(layout);
        _pavementVertices = new VertexBuffer(device, PavementVertex.Declaration, vertices.Length, BufferUsage.WriteOnly);
        _pavementVertices.SetData(vertices);
        _pavementIndices = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, indices.Length, BufferUsage.WriteOnly);
        _pavementIndices.SetData(indices);
        _pavementTriangles = indices.Length / 3;

        _paved = BuildPavedBoxes(layout);
        (_airportBox, _stripBox) = BuildAirportBoxes(layout);
    }

    /// <summary>Runway wetness, 0 dry … 1 standing water (from the runway condition).</summary>
    public float Wetness { get; set; }

    /// <summary>Terrain height below the plan's tangent plane at a render position (curvature), m.</summary>
    public double SurfaceY(Vec3d renderPosition)
    {
        var d = renderPosition - _planOrigin;
        return _planOrigin.Y - _layout.Curvature.Drop(d.X, -d.Z);
    }

    /// <summary>Draws terrain and pavements (MRT colour + linear depth must be bound).</summary>
    public void Draw(RenderContext ctx)
    {
        _uniforms.Apply(ctx);
        _viewProj.SetValue(ctx.ViewProjection);
        _pixelAngle?.SetValue(ctx.PixelAngle);
        var cam = ctx.CameraPosition;
        var anchor = cam - _planOrigin;
        _cameraAnchor.SetValue(new Vector3((float)anchor.X, (float)anchor.Y, (float)anchor.Z));
        _detailOrigin.SetValue(new Vector2((float)Wrap(cam.X, DetailWrap), (float)Wrap(cam.Z, DetailWrap)));
        _macroOrigin.SetValue(new Vector2((float)Wrap(cam.X, MacroWrap), (float)Wrap(cam.Z, MacroWrap)));
        SetBox(_airportBoxP, _airportHalfP, _airportBox, ctx);
        SetBox(_stripBoxP, _stripHalfP, _stripBox, ctx);
        for (int i = 0; i < _paved.Length; i++)
        {
            var rel = ctx.Relative(_paved[i].Centre);
            _pavedBox[i] = new Vector4(rel.X, rel.Z, _paved[i].Axis.X, _paved[i].Axis.Y);
            _pavedHalf[i] = new Vector4(_paved[i].Half, 0, 0);
        }
        _pavedBoxP?.SetValue(_pavedBox);
        _pavedHalfP?.SetValue(_pavedHalf);
        _pavedCountP?.SetValue((float)_paved.Length);
        _anchorOffset?.SetValue(ctx.Relative(_planOrigin));
        _wetness?.SetValue(Wetness);
        _effect.Parameters["GroundDebug"]?.SetValue(float.Parse(System.Environment.GetEnvironmentVariable("WS_GDEBUG") ?? "0", System.Globalization.CultureInfo.InvariantCulture));

        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = RasterizerState.CullNone;
        for (int i = 0; i < 16; i++)
            _device.SamplerStates[i] = Anisotropic;

        Draw(_terrain, _terrainVertices, _terrainIndices, _terrainTriangles);
        Draw(_pavement, _pavementVertices, _pavementIndices, _pavementTriangles);

        for (int i = 0; i < 16; i++)
            _device.SamplerStates[i] = SamplerState.LinearWrap;
    }

    public void Dispose()
    {
        _terrainVertices.Dispose();
        _terrainIndices.Dispose();
        _pavementVertices.Dispose();
        _pavementIndices.Dispose();
    }

    private void Draw(EffectTechnique technique, VertexBuffer vertices, IndexBuffer indices, int triangles)
    {
        _effect.CurrentTechnique = technique;
        _device.SetVertexBuffer(vertices);
        _device.Indices = indices;
        foreach (var pass in technique.Passes)
        {
            pass.Apply();
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, triangles);
        }
    }

    private static void SetBox(EffectParameter? box, EffectParameter? half, (Vec3d Centre, Vector2 Axis, Vector2 Half) b, RenderContext ctx)
    {
        var rel = ctx.Relative(b.Centre);
        box?.SetValue(new Vector4(rel.X, rel.Z, b.Axis.X, b.Axis.Y));
        half?.SetValue(b.Half);
    }

    private static double Wrap(double x, double period) => x - period * Math.Floor(x / period);

    private static void BindTextures(EffectParameterCollection p, Func<string, Texture2D> load)
    {
        void Bind(string parameter, string texture) => p[parameter]?.SetValue(load(texture));
        Bind("AsphaltAlbedoTexture", "asphalt_albedo");
        Bind("AsphaltNormalTexture", "asphalt_n");
        Bind("AsphaltOrmTexture", "asphalt_orm");
        Bind("AsphaltHeightTexture", "asphalt_h");
        Bind("AsphaltCracksTexture", "asphalt_cracks");
        Bind("ConcreteAlbedoTexture", "concrete_albedo");
        Bind("ConcreteNormalTexture", "concrete_n");
        Bind("ConcreteOrmTexture", "concrete_orm");
        Bind("ConcreteHeightTexture", "concrete_h");
        Bind("GrassAlbedoTexture", "grass_albedo");
        Bind("GrassNormalTexture", "grass_n");
        Bind("GrassHeightTexture", "grass_h");
        Bind("GrassDirtAlbedoTexture", "grassdirt_albedo");
        Bind("GrassDirtNormalTexture", "grassdirt_n");
        Bind("GrassDirtHeightTexture", "grassdirt_h");
        Bind("SoilAlbedoTexture", "soil_albedo");
    }

    /// <summary>
    /// Polar grid centred on the camera: 128 spokes, rings growing geometrically from 1.5 m to
    /// <see cref="TerrainRadius"/> (cells stay roughly square and a few pixels wide on screen at any
    /// distance, so the curvature is interpolated smoothly).
    /// </summary>
    private static (VertexBuffer, IndexBuffer, int) BuildTerrain(GraphicsDevice device)
    {
        var vertices = new VertexPosition[1 + Rings * Segments];
        vertices[0] = new VertexPosition(Vector3.Zero);
        double growth = Math.Pow(TerrainRadius / 1.5, 1.0 / (Rings - 1));
        for (int r = 0; r < Rings; r++)
        {
            double radius = 1.5 * Math.Pow(growth, r);
            for (int s = 0; s < Segments; s++)
            {
                double a = 2 * Math.PI * s / Segments;
                vertices[1 + r * Segments + s] = new VertexPosition(new Vector3((float)(radius * Math.Cos(a)), 0, (float)(radius * Math.Sin(a))));
            }
        }
        var indices = new List<int>();
        for (int s = 0; s < Segments; s++)
            indices.AddRange([0, 1 + s, 1 + (s + 1) % Segments]);
        for (int r = 0; r < Rings - 1; r++)
        {
            for (int s = 0; s < Segments; s++)
            {
                int a = 1 + r * Segments + s, b = 1 + r * Segments + (s + 1) % Segments;
                int c = a + Segments, d = b + Segments;
                indices.AddRange([a, c, d, a, d, b]);
            }
        }
        var vb = new VertexBuffer(device, VertexPosition.VertexDeclaration, vertices.Length, BufferUsage.WriteOnly);
        vb.SetData(vertices);
        var ib = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, indices.Count, BufferUsage.WriteOnly);
        ib.SetData(indices.ToArray());
        return (vb, ib, indices.Count / 3);
    }

    private (Vec3d, Vector2, Vector2) RenderBox(PlanPoint centre, double heading, double halfLength, double halfWidth)
    {
        var axis = new Vector2((float)Math.Sin(heading), (float)-Math.Cos(heading));
        var c = _planOrigin + new Vec3d(centre.East, -_layout.Curvature.Drop(centre.East, centre.North), -centre.North);
        return (c, axis, new Vector2((float)halfLength, (float)halfWidth));
    }

    private (Vec3d, Vector2, Vector2)[] BuildPavedBoxes(AirportLayout layout)
    {
        int n = Math.Min(layout.Elements.Count, MaxPaved);
        var boxes = new (Vec3d, Vector2, Vector2)[n];
        for (int i = 0; i < n; i++)
        {
            var e = layout.Elements[i];
            boxes[i] = RenderBox(e.ToPlan((e.Start + e.End) * 0.5, 0), e.Heading, e.Length * 0.5, e.HalfWidth);
        }
        return boxes;
    }

    /// <summary>
    /// The airport grounds (mown grass): the pavements' bounding box in the main runway's axes plus 150 m;
    /// the runway strip (ICAO code 4 instrument: 140 m either side, 60 m beyond the ends) gets mowing stripes.
    /// </summary>
    private ((Vec3d, Vector2, Vector2), (Vec3d, Vector2, Vector2)) BuildAirportBoxes(AirportLayout layout)
    {
        var main = layout.Runways[0];
        var threshold = layout.ThresholdOf(main);
        double h = main.Runway.Heading, length = main.Runway.Length;
        var along = PlanPoint.FromHeading(h);
        var right = PlanPoint.RightOf(h);
        double minA = double.MaxValue, maxA = double.MinValue, minC = double.MaxValue, maxC = double.MinValue;
        foreach (var e in layout.Elements)
        {
            foreach (var (s, t) in new[] { (e.Start, -e.HalfWidth), (e.Start, e.HalfWidth), (e.End, -e.HalfWidth), (e.End, e.HalfWidth) })
            {
                var d = e.ToPlan(s, t) - threshold;
                double a = PlanPoint.Dot(d, along), c = PlanPoint.Dot(d, right);
                minA = Math.Min(minA, a); maxA = Math.Max(maxA, a);
                minC = Math.Min(minC, c); maxC = Math.Max(maxC, c);
            }
        }
        const double margin = 150;
        var centre = threshold + along * ((minA + maxA) * 0.5) + right * ((minC + maxC) * 0.5);
        var airport = RenderBox(centre, h, (maxA - minA) * 0.5 + margin, (maxC - minC) * 0.5 + margin);
        var strip = RenderBox(threshold + along * (length * 0.5), h, length * 0.5 + 60, 140);
        return (airport, strip);
    }
}
