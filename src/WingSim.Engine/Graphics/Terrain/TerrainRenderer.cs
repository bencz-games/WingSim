using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Airport;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Terrain;

/// <summary>
/// The curved-earth terrain (<c>Ground.fx</c>): a camera-centred polar grid out to 190 km, bent onto the
/// ellipsoid in the vertex shader, shaded with procedural land cover at macro scale (airport grounds,
/// farmland, forest) and CC0 photoscan detail (grass, grass/soil) near the camera. Opaque; writes colour + linear depth.
/// <para>
/// Precision: the mesh is camera-relative, and world-anchored patterns receive the camera position
/// wrapped in double precision to the shader's pattern periods (16 384 m for detail, 262 144 m for land
/// cover), so the ground is stable and sharp anywhere on the planet. Until streamed DEM tiles exist
/// (docs/WORLD_DATA.md) the surface is the ellipsoid at field elevation, the same as the physics ground.
/// </para>
/// </summary>
public sealed class TerrainRenderer : IDisposable
{
    /// <summary>Outer radius of the grid, m (beyond the far plane the sky takes over).</summary>
    public const float Radius = 190_000f;

    private const int Rings = 120, Segments = 128;
    private const double DetailWrap = 16_384, MacroWrap = 262_144;

    // Mean linear colour of the detail textures (tools/textures/prepare_ground_textures.py prints them):
    // the shader multiplies the land-cover colour by texture / mean, so near and far agree.
    private static readonly Vector3 GrassMean = new(0.0748f, 0.0945f, 0.0204f);
    private static readonly Vector3 GrassDirtMean = new(0.1216f, 0.1134f, 0.0423f);

    /// <summary>Skips pixels the pavement already covers (its layer pre-pass leaves a non-zero stencil, see <see cref="PavementRenderer.StencilOf"/>).</summary>
    private static readonly DepthStencilState SkipPavement = new()
    {
        Name = "TerrainSkipPavement",
        DepthBufferEnable = true,
        DepthBufferWriteEnable = true,
        StencilEnable = true,
        StencilFunction = CompareFunction.Equal,
        ReferenceStencil = 0,
    };

    /// <summary>
    /// Land-cover albedos, linear Rec.709 (Ground.fx <c>Palette(i)</c>): visible-band values of south-east
    /// Brazilian land cover seen from the air (pasture, sugar cane, harvested straw, red latosol, eucalyptus),
    /// then the airport grass (green, dry), worn verge soil and dirt tracks.
    /// <para>
    /// Green vegetation is calibrated to the visible reflectance of leaves (chlorophyll: ~0.04 blue, a
    /// 0.10–0.15 peak at 550 nm, ~0.05 red; the 0.20–0.25 often quoted for grass is the broadband shortwave
    /// albedo, raised by the near infrared the renderer does not see) and checked against the ColorChecker
    /// "foliage" patch (linear 0.095, 0.150, 0.056; Y = 0.13): in the <c>--tonemap measurement</c> view from
    /// above, mown grass reads Y ≈ 0.11 with G/R ≈ 1.6 and G/B ≈ 2.5 (it read 0.095 and an olive-grey
    /// 1.3 / 1.7 before; colour-science calibration).
    /// </para>
    /// </summary>
    public static readonly Vector3[] Palette =
    [
        new(0.072f, 0.108f, 0.032f), // 0 pasture
        new(0.050f, 0.104f, 0.026f), // 1 sugar cane
        new(0.128f, 0.112f, 0.070f), // 2 harvested straw
        new(0.098f, 0.066f, 0.043f), // 3 bare red soil
        new(0.024f, 0.046f, 0.016f), // 4 forest canopy
        new(0.072f, 0.119f, 0.027f), // 5 mown airport grass
        new(0.105f, 0.096f, 0.054f), // 6 dry grass
        new(0.100f, 0.088f, 0.055f), // 7 worn verge
        new(0.140f, 0.105f, 0.070f), // 8 dirt track
    ];

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly DynamicVertexBuffer _vertices;
    private readonly VertexPosition[] _grid;          // camera-relative grid; y = airport ground height, rewritten per frame
    private Vec3d _heightsCamera = new(double.NaN, 0, 0);
    private AirportGpu? _heightsAirport;
    private readonly IndexBuffer _indices;
    private readonly int _triangles;
    private readonly Texture2D _noise, _palette, _noAirportMap;
    private readonly EffectTechnique _shaded, _prepass;
    private readonly EffectParameter? _viewProj, _pixelAngle, _cameraAnchor, _detailOrigin, _macroOrigin, _mapPlacement, _mapAxes, _runwayAxisP,
        _curvature, _mapTexture;
    private AirportGpu? _airport;
    private Vec3d _origin;
    private GroundCurvature _curvatureRadii;

    /// <param name="device">Graphics device.</param>
    /// <param name="groundEffect">Compiled Ground.fx.</param>
    /// <param name="loadTexture">Loads a texture by name relative to Content/Textures/Ground (e.g. "grass_albedo").</param>
    /// <param name="origin">Render position of the curvature origin while no airport is set (the render anchor).</param>
    /// <param name="curvature">Curvature there.</param>
    public TerrainRenderer(GraphicsDevice device, Effect groundEffect, Func<string, Texture2D> loadTexture, Vec3d origin, GroundCurvature curvature)
    {
        _device = device;
        _effect = groundEffect;
        _origin = origin;
        _curvatureRadii = curvature;
        _uniforms = new SceneUniforms(groundEffect);
        _shaded = groundEffect.Techniques["Terrain"];
        _prepass = groundEffect.Techniques["TerrainPrepass"];
        var p = groundEffect.Parameters;
        _viewProj = p["ViewProj"];
        _pixelAngle = p["PixelAngleGround"];
        _cameraAnchor = p["CameraAnchor"];
        _detailOrigin = p["TerrainDetailOrigin"];
        _macroOrigin = p["TerrainMacroOrigin"];
        _mapPlacement = p["AirportMapPlacement"];
        _mapAxes = p["AirportMapAxes"];
        _runwayAxisP = p["RunwayAxis"];
        _curvature = p["CurvatureInvRadius"];
        _mapTexture = p["AirportMapTexture"];

        p["GrassMean"]?.SetValue(GrassMean);
        p["GrassDirtMean"]?.SetValue(GrassDirtMean);
        foreach (var (parameter, texture) in new[]
                 {
                     ("GrassAlbedoTexture", "grass_albedo"), ("GrassNormalTexture", "grass_n"), ("GrassOrhTexture", "grass_orh"),
                     ("GrassDirtAlbedoTexture", "grassdirt_albedo"), ("GrassDirtOrhTexture", "grassdirt_orh"),
                 })
            GroundTextures.Bind(groundEffect, loadTexture, parameter, texture);

        _palette = new Texture2D(device, 16, 1, false, SurfaceFormat.Vector4);
        var palette = new Vector4[16];
        for (int k = 0; k < Palette.Length; k++)
            palette[k] = new Vector4(Palette[k], 1);
        _palette.SetData(palette);
        p["PaletteTexture"]?.SetValue(_palette);
        p["LandPalette"]?.SetValue(palette);   // SM 6.0 library: the palette as constants (no texture read)
        _noise = GroundTextures.CreateNoise(device);
        p["NoiseTexture"]?.SetValue(_noise);

        // Without an airport: a map that says "far from everything" and no height offset.
        _noAirportMap = new Texture2D(device, 1, 1, false, SurfaceFormat.Color);
        _noAirportMap.SetData([Color.White]);

        (_grid, _indices, _triangles) = BuildGrid(device);
        _vertices = new DynamicVertexBuffer(device, VertexPosition.VertexDeclaration, _grid.Length, BufferUsage.WriteOnly);
        _vertices.SetData(_grid);
    }

    /// <summary>The airport whose grounds, verges and height field shape the terrain (null: plain ellipsoid at the origin height).</summary>
    public AirportGpu? Airport => _airport;

    /// <summary>
    /// Sets the airport the terrain is shaped around (the nearest one): its ground map and height field, and
    /// its plan origin as the curvature origin, so the grass plane meets that airport's pavement.
    /// </summary>
    public void SetAirport(AirportGpu? airport)
    {
        _airport = airport is { GroundMap: not null } ? airport : null;
        if (_airport is not null)
        {
            _origin = _airport.PlanOrigin;
            _curvatureRadii = _airport.Airport.Layout.Curvature;
        }
    }

    /// <summary>Moves the curvature origin while no airport is set (e.g. to the render anchor at a new height).</summary>
    public void SetOrigin(Vec3d origin, GroundCurvature curvature)
    {
        if (_airport is not null)
            return;
        _origin = origin;
        _curvatureRadii = curvature;
    }

    /// <summary>Height of the terrain surface at a render position (the ellipsoid seen from the curvature origin), m.</summary>
    public double SurfaceY(Vec3d renderPosition)
    {
        var d = renderPosition - _origin;
        return _origin.Y - _curvatureRadii.Drop(d.X, -d.Z);
    }

    /// <summary>Draws the terrain (MRT colour + linear depth must be bound), after the pavement.</summary>
    public void Draw(RenderContext ctx) => Draw(ctx, _shaded, SkipPavement);

    /// <summary>Depth/normal pre-pass for GTAO (pre-pass targets bound by the frame).</summary>
    public void DrawPrepass(RenderContext ctx) => Draw(ctx, _prepass, DepthStencilState.Default);

    private void Draw(RenderContext ctx, EffectTechnique technique, DepthStencilState depthStencil)
    {
        _uniforms.Apply(ctx);
        _viewProj?.SetValue(ctx.ViewProjection);
        _pixelAngle?.SetValue(ctx.PixelAngle);
        var cam = ctx.CameraPosition;
        var anchor = cam - _origin;
        _cameraAnchor?.SetValue(new Vector3((float)anchor.X, (float)anchor.Y, (float)anchor.Z));
        _curvature?.SetValue(new Vector2((float)(1 / _curvatureRadii.PrimeVertical), (float)(1 / _curvatureRadii.Meridional)));
        _detailOrigin?.SetValue(new Vector2((float)Wrap(cam.X, DetailWrap), (float)Wrap(cam.Z, DetailWrap)));
        _macroOrigin?.SetValue(new Vector2((float)Wrap(cam.X, MacroWrap), (float)Wrap(cam.Z, MacroWrap)));
        UpdateHeights(cam);
        if (_airport is { GroundMap: { } map } a && a.Data.GroundMap is { } m)
        {
            // Map centre and axes in render space (the airport's plan is rotated against the render frame).
            var centre = ctx.Relative(a.PlanToRenderPosition(m.Centre, 0));
            var rot = a.PlanRotation;
            var u = new Vector2(rot.M11, rot.M13);    // plan east in render xz
            var v = new Vector2(rot.M31, rot.M33);    // plan south in render xz
            _mapPlacement?.SetValue(new Vector4(centre.X, centre.Z, (float)(1 / m.Extent), m.UnpavedKind));
            _mapAxes?.SetValue(new Vector4(u.X, u.Y, v.X, v.Y));
            var runway = ctx.Relative(a.PlanToRenderPosition(m.RunwayPoint, 0));
            var axis = Vector3.TransformNormal(new Vector3((float)Math.Sin(m.RunwayHeading), 0, (float)-Math.Cos(m.RunwayHeading)), rot);
            _runwayAxisP?.SetValue(new Vector4(runway.X, runway.Z, axis.X, axis.Z));
            _mapTexture?.SetValue(map);
        }
        else
        {
            _mapPlacement?.SetValue(new Vector4(0, 0, 1e-6f, 0));
            _mapAxes?.SetValue(new Vector4(1, 0, 0, 1));
            _runwayAxisP?.SetValue(new Vector4(0, 0, 1, 0));
            _mapTexture?.SetValue(_noAirportMap);
        }

        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = depthStencil;
        _device.RasterizerState = RasterizerState.CullNone;
        GroundTextures.Begin(_device);
        _device.SetVertexBuffer(_vertices);
        _device.Indices = _indices;
        _effect.CurrentTechnique = technique;
        foreach (var pass in technique.Passes)
        {
            pass.Apply();
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, _triangles);
        }
        GroundTextures.End(_device);
        _device.DepthStencilState = DepthStencilState.Default;
    }

    public void Dispose()
    {
        _vertices.Dispose();
        _indices.Dispose();
        _noAirportMap.Dispose();
        _noise.Dispose();
        _palette.Dispose();
    }

    private static double Wrap(double x, double period) => x - period * Math.Floor(x / period);

    /// <summary>
    /// Polar grid centred on the camera: 128 spokes, rings growing geometrically from 1.5 m to
    /// <see cref="Radius"/>, so cells stay roughly square and similar in screen size at any distance and the
    /// curvature is interpolated smoothly (the chord always lies below the ellipsoid, never above the pavement).
    /// </summary>
    /// <summary>
    /// Writes the airport ground's height (flattened runway profiles, blend ring) into the grid vertices for
    /// the camera's position: MojoShader has no vertex texture fetch, so the vertex shader reads it from the
    /// position's y instead of the height raster. ~15 000 bilinear samples, once per camera move; no allocation.
    /// </summary>
    private void UpdateHeights(Vec3d camera)
    {
        if (ReferenceEquals(_heightsAirport, _airport) && camera == _heightsCamera)
            return;
        bool hadAirport = _heightsAirport is not null;
        _heightsAirport = _airport;
        _heightsCamera = camera;
        if (_airport?.Data.GroundMap is not { } m)
        {
            if (hadAirport)
            {
                for (int i = 0; i < _grid.Length; i++)
                    _grid[i] = new VertexPosition(new Vector3(_grid[i].Position.X, 0, _grid[i].Position.Z));
                _vertices.SetData(_grid);
            }
            return;
        }
        var centre = _airport.PlanToRenderPosition(m.Centre, 0);
        var rot = _airport.PlanRotation;
        double ux = rot.M11, uz = rot.M13, vx = rot.M31, vz = rot.M33;
        double cx = camera.X - centre.X, cz = camera.Z - centre.Z;
        var heights = m.Heights;
        int n = AirportGroundMap.HeightSize;
        double scale = n / m.Extent;
        for (int i = 0; i < _grid.Length; i++)
        {
            var g = _grid[i].Position;
            double dx = cx + g.X, dz = cz + g.Z;
            double col = (dx * ux + dz * uz) * scale + n * 0.5 - 0.5;
            double row = (dx * vx + dz * vz) * scale + n * 0.5 - 0.5;
            float h = 0;
            if (col > -1 && row > -1 && col < n && row < n)
            {
                col = Math.Clamp(col, 0, n - 1.001);
                row = Math.Clamp(row, 0, n - 1.001);
                int c0 = (int)col, r0 = (int)row;
                double fc = col - c0, fr = row - r0;
                int k = r0 * n + c0;
                double a = heights[k] + (heights[k + 1] - heights[k]) * fc;
                double b = heights[k + n] + (heights[k + n + 1] - heights[k + n]) * fc;
                h = (float)(a + (b - a) * fr);
            }
            _grid[i] = new VertexPosition(new Vector3(g.X, h, g.Z));
        }
        _vertices.SetData(_grid);
    }

    private static (VertexPosition[], IndexBuffer, int) BuildGrid(GraphicsDevice device)
    {
        var vertices = new VertexPosition[1 + Rings * Segments];
        vertices[0] = new VertexPosition(Vector3.Zero);
        double growth = Math.Pow(Radius / 1.5, 1.0 / (Rings - 1));
        for (int r = 0; r < Rings; r++)
        {
            double radius = 1.5 * Math.Pow(growth, r);
            for (int s = 0; s < Segments; s++)
            {
                double a = 2 * Math.PI * s / Segments;
                vertices[1 + r * Segments + s] = new VertexPosition(new Vector3((float)(radius * Math.Cos(a)), 0, (float)(radius * Math.Sin(a))));
            }
        }
        var indices = new List<int>(Segments * 3 + (Rings - 1) * Segments * 6);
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
        var ib = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, indices.Count, BufferUsage.WriteOnly);
        ib.SetData(indices.ToArray());
        return (vertices, ib, indices.Count / 3);
    }
}
