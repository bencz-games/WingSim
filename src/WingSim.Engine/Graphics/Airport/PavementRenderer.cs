using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Terrain;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>
/// The paved surfaces of an <see cref="AirportLayout"/> (<c>Pavement.fx</c>): one static mesh
/// (<see cref="PavementMesh"/>), one draw call. Markings, wear and wetness are evaluated in the pixel
/// shader from the per-vertex element coordinates. Opaque; writes colour + linear depth.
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
    private readonly VertexBuffer _vertices;
    private readonly Texture2D _noise;
    private readonly IndexBuffer _indices;
    private readonly int _asphaltTriangles, _concreteStart, _concreteTriangles;
    private readonly EffectTechnique _asphalt, _concrete, _prepass;
    private readonly Vec3d _planOrigin;
    private readonly EffectParameter? _viewProj, _pixelAngle, _anchorOffset, _wetness;

    /// <param name="device">Graphics device.</param>
    /// <param name="pavementEffect">Compiled Pavement.fx.</param>
    /// <param name="loadTexture">Loads a texture by name relative to Content/Textures/Ground (e.g. "asphalt_albedo").</param>
    /// <param name="layout">Airport layout.</param>
    /// <param name="planOrigin">Render position of the layout's plan origin.</param>
    public PavementRenderer(GraphicsDevice device, Effect pavementEffect, Func<string, Texture2D> loadTexture, AirportLayout layout, Vec3d planOrigin)
    {
        _device = device;
        _effect = pavementEffect;
        _planOrigin = planOrigin;
        _uniforms = new SceneUniforms(pavementEffect);
        var p = pavementEffect.Parameters;
        _viewProj = p["ViewProj"];
        _pixelAngle = p["PixelAngleGround"];
        _anchorOffset = p["AnchorOffset"];
        _wetness = p["Wetness"];
        foreach (var (parameter, texture) in new[]
                 {
                     ("AsphaltAlbedoTexture", "asphalt_albedo"), ("AsphaltNormalTexture", "asphalt_n"), ("AsphaltOrhTexture", "asphalt_orh"),
                     ("AsphaltCracksTexture", "asphalt_cracks"),
                     ("ConcreteAlbedoTexture", "concrete_albedo"), ("ConcreteNormalTexture", "concrete_n"), ("ConcreteOrhTexture", "concrete_orh"),
                 })
            GroundTextures.Bind(pavementEffect, loadTexture, parameter, texture);

        p["Unity"]?.SetValue(1f); // see Pavement.fx: keeps the two surface evaluations apart
        _noise = GroundTextures.CreateNoise(device);
        p["NoiseTexture"]?.SetValue(_noise);
        _asphalt = pavementEffect.Techniques["Asphalt"];
        _concrete = pavementEffect.Techniques["Concrete"];
        _prepass = pavementEffect.Techniques["Prepass"];
        var (vertices, indices, concreteStart) = PavementMesh.Build(layout);
        _vertices = new VertexBuffer(device, PavementVertex.Declaration, vertices.Length, BufferUsage.WriteOnly);
        _vertices.SetData(vertices);
        _indices = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, indices.Length, BufferUsage.WriteOnly);
        _indices.SetData(indices);
        _asphaltTriangles = concreteStart / 3;
        _concreteStart = concreteStart;
        _concreteTriangles = (indices.Length - concreteStart) / 3;
    }

    /// <summary>Wetness of the pavements, 0 dry … 1 standing water (from the runway condition).</summary>
    public float Wetness { get; set; }

    /// <summary>Draws the pavements (MRT colour + linear depth must be bound), marking them in the stencil: draw before the terrain.</summary>
    public void Draw(RenderContext ctx)
    {
        Setup(ctx);
        _device.DepthStencilState = MarkStencil;
        Draw(_asphalt, 0, _asphaltTriangles);
        Draw(_concrete, _concreteStart, _concreteTriangles);
        GroundTextures.End(_device);
        _device.DepthStencilState = DepthStencilState.Default;
    }

    /// <summary>Depth/normal pre-pass for GTAO (pre-pass targets bound by the frame).</summary>
    public void DrawPrepass(RenderContext ctx)
    {
        Setup(ctx);
        Draw(_prepass, 0, _asphaltTriangles + _concreteTriangles);
        GroundTextures.End(_device);
    }

    private void Setup(RenderContext ctx)
    {
        _uniforms.Apply(ctx);
        _viewProj?.SetValue(ctx.ViewProjection);
        _pixelAngle?.SetValue(ctx.PixelAngle);
        _anchorOffset?.SetValue(ctx.Relative(_planOrigin));
        _wetness?.SetValue(Wetness);

        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = RasterizerState.CullNone;
        GroundTextures.Begin(_device);
        _device.SetVertexBuffer(_vertices);
        _device.Indices = _indices;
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
        _vertices.Dispose();
        _noise.Dispose();
        _indices.Dispose();
    }
}
