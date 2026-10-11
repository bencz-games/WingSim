using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Post;
using WingSim.Environment.Celestial;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>
/// Aeronautical ground lights (<see cref="AirportLightingGenerator"/>) as photometric point sprites
/// (<c>AirportLights.fx</c>): one static vertex buffer, one draw call. Each sprite carries its colour,
/// peak intensity (cd) and beam; the vertex shader evaluates the beam towards the eye, the inverse-square
/// law and the atmospheric transmittance, and spreads the resulting illuminance over a normalised
/// Gaussian footprint, so the lights bloom through the post chain by their physical brightness.
/// <para>
/// Drawn additively into the HDR colour target after the opaque pass (and its planar shadows), before
/// the volumetric clouds, which therefore dim them. Occlusion is tested in the pixel shader against the
/// linear-depth target at the light's centre pixel, so only the colour target is bound while drawing.
/// </para>
/// </summary>
public sealed class AirportLightRenderer : IDisposable
{
    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly VertexBuffer _vertices;
    private readonly IndexBuffer _indices;
    private readonly int _count;
    private Vec3d _planOrigin;

    /// <summary>Render position of the layout's plan origin; reset it when the render anchor moves (re-anchoring).</summary>
    public Vec3d PlanOrigin
    {
        get => _planOrigin;
        set => _planOrigin = value;
    }
    private readonly EffectParameter? _viewProj, _anchor, _screen, _pixelSolidAngle, _pixelAngle, _time, _brightness, _depth;

    /// <param name="device">Graphics device.</param>
    /// <param name="lightsEffect">Compiled AirportLights.fx.</param>
    /// <param name="layout">Airport layout (curvature).</param>
    /// <param name="lights">Generated lights.</param>
    /// <param name="planOrigin">Render position of the layout's plan origin.</param>
    public AirportLightRenderer(GraphicsDevice device, Effect lightsEffect, AirportLayout layout, IReadOnlyList<AirportLight> lights, Vec3d planOrigin)
    {
        _device = device;
        _effect = lightsEffect;
        _uniforms = new SceneUniforms(lightsEffect);
        _planOrigin = planOrigin;
        var p = lightsEffect.Parameters;
        _viewProj = p["ViewProj"];
        _anchor = p["AnchorOffset"];
        _screen = p["ScreenSize"];
        _pixelSolidAngle = p["PixelSolidAngle"];
        _pixelAngle = p["PixelAngle"];
        _time = p["Time"];
        _brightness = p["Brightness"];
        _depth = p["SceneDepthTexture"];

        _count = lights.Count;
        var vertices = new LightVertex[_count * 4];
        var indices = new int[_count * 6];
        for (int i = 0; i < _count; i++)
        {
            var l = lights[i];
            double y = -layout.Curvature.Drop(l.Position.East, l.Position.North) + l.Height;
            var position = new Vector3((float)l.Position.East, (float)y, (float)-l.Position.North);
            var c = ColourOf(l.Colour) * (float)l.Intensity;
            var colour = new Vector4(c, (float)l.OmniFraction);
            var beam = new Vector4((float)Math.Sin(l.BeamHeading), (float)-Math.Cos(l.BeamHeading), (float)l.BeamElevation, (float)l.PapiTransition);
            var spread = new Vector4((float)(1 / (l.HalfAngleHorizontal * l.HalfAngleHorizontal)),
                (float)(1 / (l.HalfAngleVertical * l.HalfAngleVertical)), (float)l.FlashPeriod, 0);
            float lens = LensRadius(l.Function);
            for (int k = 0; k < 4; k++)
            {
                var corner = new Vector2(k is 1 or 2 ? 1 : -1, k >= 2 ? 1 : -1);
                vertices[i * 4 + k] = new LightVertex(position, new Vector4(corner, lens, (float)l.FlashOffset), colour, beam, spread);
            }
            int b = i * 4;
            indices[i * 6] = b;
            indices[i * 6 + 1] = b + 1;
            indices[i * 6 + 2] = b + 2;
            indices[i * 6 + 3] = b;
            indices[i * 6 + 4] = b + 2;
            indices[i * 6 + 5] = b + 3;
        }
        _vertices = new VertexBuffer(device, LightVertex.Declaration, Math.Max(vertices.Length, 4), BufferUsage.WriteOnly);
        if (vertices.Length > 0)
            _vertices.SetData(vertices);
        _indices = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, Math.Max(indices.Length, 6), BufferUsage.WriteOnly);
        if (indices.Length > 0)
            _indices.SetData(indices);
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
        _ => 0.08f,
    };

    /// <summary>
    /// Draws the lights additively into the scene colour (binds it; the caller rebinds what it needs).
    /// <paramref name="brightness"/> is the lighting panel step (0 = off).
    /// </summary>
    public void Draw(RenderContext ctx, HdrTargets targets, float brightness)
    {
        if (brightness <= 0 || _count == 0)
            return;
        targets.BindScene();
        _uniforms.Apply(ctx);
        _viewProj?.SetValue(ctx.ViewProjection);
        _anchor?.SetValue(ctx.Relative(_planOrigin));
        _screen?.SetValue(new Vector2(ctx.ViewportSize.X, ctx.ViewportSize.Y));
        float pixelAngle = ctx.PixelAngle;
        _pixelSolidAngle?.SetValue(pixelAngle * pixelAngle);
        _pixelAngle?.SetValue(pixelAngle);
        _time?.SetValue(ctx.Time);
        _brightness?.SetValue(brightness);
        _depth?.SetValue(targets.LinearDepth);

        _device.BlendState = BlendState.Additive;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.SetVertexBuffer(_vertices);
        _device.Indices = _indices;
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, _count * 2);
        }
        // Unbind the depth texture: it is a render target again in the next passes.
        for (int i = 0; i < 4; i++)
            _device.Textures[i] = null;
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }

    public void Dispose()
    {
        _vertices.Dispose();
        _indices.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private readonly struct LightVertex(Vector3 position, Vector4 corner, Vector4 colour, Vector4 beam, Vector4 spread) : IVertexType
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
}
