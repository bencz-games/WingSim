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

    /// <summary>Skips pixels the pavement already covers (<see cref="PavementRenderer.MarkStencil"/>).</summary>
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
    private readonly VertexBuffer _vertices;
    private readonly IndexBuffer _indices;
    private readonly int _triangles;
    private readonly Texture2D _airportMap, _noise, _palette;
    private readonly AirportLayout _layout;
    private readonly Vec3d _planOrigin, _mapCorner, _runwayPoint;
    private readonly Vector2 _runwayAxis;
    private readonly EffectTechnique _shaded, _prepass;
    private readonly EffectParameter? _viewProj, _pixelAngle, _cameraAnchor, _detailOrigin, _macroOrigin, _mapCornerP, _runwayAxisP;

    /// <param name="device">Graphics device.</param>
    /// <param name="groundEffect">Compiled Ground.fx.</param>
    /// <param name="loadTexture">Loads a texture by name relative to Content/Textures/Ground (e.g. "grass_albedo").</param>
    /// <param name="layout">Airport layout (curvature, airport grounds).</param>
    /// <param name="planOrigin">Render position of the layout's plan origin.</param>
    public TerrainRenderer(GraphicsDevice device, Effect groundEffect, Func<string, Texture2D> loadTexture, AirportLayout layout, Vec3d planOrigin)
    {
        _device = device;
        _effect = groundEffect;
        _layout = layout;
        _planOrigin = planOrigin;
        _uniforms = new SceneUniforms(groundEffect);
        _shaded = groundEffect.Techniques["Terrain"];
        _prepass = groundEffect.Techniques["TerrainPrepass"];
        var p = groundEffect.Parameters;
        _viewProj = p["ViewProj"];
        _pixelAngle = p["PixelAngleGround"];
        _cameraAnchor = p["CameraAnchor"];
        _detailOrigin = p["TerrainDetailOrigin"];
        _macroOrigin = p["TerrainMacroOrigin"];
        _mapCornerP = p["AirportMapCorner"];
        _runwayAxisP = p["RunwayAxis"];

        p["GrassMean"]?.SetValue(GrassMean);
        p["GrassDirtMean"]?.SetValue(GrassDirtMean);
        p["CurvatureInvRadius"]?.SetValue(new Vector2((float)(1 / layout.Curvature.PrimeVertical), (float)(1 / layout.Curvature.Meridional)));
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
        _noise = GroundTextures.CreateNoise(device);
        p["NoiseTexture"]?.SetValue(_noise);

        // Airport map: distance fields for verges, grounds and the runway strip.
        var map = AirportGroundMap.Build(layout);
        _airportMap = new Texture2D(device, AirportGroundMap.Size, AirportGroundMap.Size, false, SurfaceFormat.Color);
        _airportMap.SetData(map.Rgba);
        p["AirportMapTexture"]?.SetValue(_airportMap);
        p["AirportMapInvSize"]?.SetValue((float)(1 / map.Extent));
        // Render xz of the map's (min x, min z) corner: west edge, north edge (render z = −north).
        _mapCorner = planOrigin + new Vec3d(map.MinCorner.East, 0, -(map.MinCorner.North + map.Extent));
        var runway = layout.Runways[0];
        var threshold = layout.ThresholdOf(runway);
        _runwayPoint = planOrigin + new Vec3d(threshold.East, 0, -threshold.North);
        _runwayAxis = new Vector2((float)Math.Sin(runway.Runway.Heading), (float)-Math.Cos(runway.Runway.Heading));

        (_vertices, _indices, _triangles) = BuildGrid(device);
    }

    /// <summary>Height of the terrain surface at a render position (the ellipsoid seen from the plan), m.</summary>
    public double SurfaceY(Vec3d renderPosition)
    {
        var d = renderPosition - _planOrigin;
        return _planOrigin.Y - _layout.Curvature.Drop(d.X, -d.Z);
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
        var anchor = cam - _planOrigin;
        _cameraAnchor?.SetValue(new Vector3((float)anchor.X, (float)anchor.Y, (float)anchor.Z));
        _detailOrigin?.SetValue(new Vector2((float)Wrap(cam.X, DetailWrap), (float)Wrap(cam.Z, DetailWrap)));
        _macroOrigin?.SetValue(new Vector2((float)Wrap(cam.X, MacroWrap), (float)Wrap(cam.Z, MacroWrap)));
        var corner = ctx.Relative(_mapCorner);
        _mapCornerP?.SetValue(new Vector2(corner.X, corner.Z));
        var runway = ctx.Relative(_runwayPoint);
        _runwayAxisP?.SetValue(new Vector4(runway.X, runway.Z, _runwayAxis.X, _runwayAxis.Y));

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
        _airportMap.Dispose();
        _noise.Dispose();
        _palette.Dispose();
    }

    private static double Wrap(double x, double period) => x - period * Math.Floor(x / period);

    /// <summary>
    /// Polar grid centred on the camera: 128 spokes, rings growing geometrically from 1.5 m to
    /// <see cref="Radius"/>, so cells stay roughly square and similar in screen size at any distance and the
    /// curvature is interpolated smoothly (the chord always lies below the ellipsoid, never above the pavement).
    /// </summary>
    private static (VertexBuffer, IndexBuffer, int) BuildGrid(GraphicsDevice device)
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
        var vb = new VertexBuffer(device, VertexPosition.VertexDeclaration, vertices.Length, BufferUsage.WriteOnly);
        vb.SetData(vertices);
        var ib = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, indices.Count, BufferUsage.WriteOnly);
        ib.SetData(indices.ToArray());
        return (vb, ib, indices.Count / 3);
    }
}
