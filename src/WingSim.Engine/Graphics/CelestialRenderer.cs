using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Environment.Celestial;

namespace WingSim.Engine.Graphics;

/// <summary>
/// The night sky in physical units: the 9 096 stars of the Yale Bright Star Catalogue as photometric
/// point sprites (static vertex buffer in J2000 coordinates, rotated to the sky of the moment by one
/// matrix: precession + sidereal time) and the Moon as a Lommel–Seeliger disc with its real phase,
/// size and earthshine, both additive. The stars are drawn after the sky, before opaque geometry
/// (<see cref="Draw"/>); the Moon after the cloud composite, at the far plane and depth-tested
/// (<see cref="DrawMoon"/>), times the clouds' exact transmittance towards it (research 14 N1 decision 11).
/// </summary>
public sealed class CelestialRenderer : IDisposable
{
    /// <summary>Standard deviation of the stellar point-spread footprint, pixels (≈ 1.5 px FWHM).</summary>
    public const float StarSigmaPixels = 0.65f;

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly EffectTechnique _starsTechnique, _moonTechnique;
    private readonly EffectParameter? _viewProj, _celestial, _refraction, _refractionHorizon, _opticalDepth, _screen, _pixelSolidAngle, _pixelAngle, _sigma, _time, _scintillation;
    private readonly EffectParameter? _moonRight, _moonUp, _moonDisc, _earthshine, _bodyOpticalDepth;
    private readonly VertexBuffer _stars, _moon;
    private readonly IndexBuffer _starIndices, _moonIndices;
    private readonly int _starCount;

    public CelestialRenderer(GraphicsDevice device, Effect celestialEffect)
    {
        _device = device;
        _effect = celestialEffect;
        _uniforms = new SceneUniforms(celestialEffect);
        _starsTechnique = celestialEffect.Techniques["Stars"];
        _moonTechnique = celestialEffect.Techniques["Moon"];
        var p = celestialEffect.Parameters;
        _viewProj = p["ViewProj"];
        _celestial = p["CelestialToRender"];
        _refraction = p["StarRefraction"];
        _refractionHorizon = p["StarRefractionHorizon"];
        _opticalDepth = p["StarOpticalDepth"];
        _screen = p["ScreenSize"];
        _pixelSolidAngle = p["PixelSolidAngle"];
        _pixelAngle = p["PixelAngle"];
        _sigma = p["StarSigma"];
        _time = p["Time"];
        _scintillation = p["Scintillation"];
        _moonRight = p["MoonRight"];
        _moonUp = p["MoonUp"];
        _moonDisc = p["MoonDiscRadiance"];
        _earthshine = p["EarthshineRadiance"];
        _bodyOpticalDepth = p["BodyOpticalDepthTexture"];

        // Stars: one quad each, flux and colour baked into the vertices.
        var catalogue = BrightStarCatalog.Stars;
        _starCount = catalogue.Count;
        var vertices = new StarVertex[_starCount * 4];
        var indices = new ushort[_starCount * 6];
        var random = new Random(1991);
        for (int i = 0; i < _starCount; i++)
        {
            var s = catalogue[i];
            var d = Sidereal.EquatorialDirection(s.RightAscension, s.Declination);
            var colour = Colorimetry.BlackbodyColor(Colorimetry.ColorIndexToTemperature(s.ColorIndexBV)) * s.Illuminance;
            var flux = new Vector4((float)colour.R, (float)colour.G, (float)colour.B, (float)random.NextDouble());
            var direction = new Vector3((float)d.X, (float)d.Y, (float)d.Z);
            vertices[i * 4] = new StarVertex(direction, new Vector2(-1, -1), flux);
            vertices[i * 4 + 1] = new StarVertex(direction, new Vector2(1, -1), flux);
            vertices[i * 4 + 2] = new StarVertex(direction, new Vector2(1, 1), flux);
            vertices[i * 4 + 3] = new StarVertex(direction, new Vector2(-1, 1), flux);
            int b = i * 4;
            indices[i * 6] = (ushort)b;
            indices[i * 6 + 1] = (ushort)(b + 1);
            indices[i * 6 + 2] = (ushort)(b + 2);
            indices[i * 6 + 3] = (ushort)b;
            indices[i * 6 + 4] = (ushort)(b + 2);
            indices[i * 6 + 5] = (ushort)(b + 3);
        }
        _stars = new VertexBuffer(device, StarVertex.Declaration, vertices.Length, BufferUsage.WriteOnly);
        _stars.SetData(vertices);
        _starIndices = new IndexBuffer(device, IndexElementSize.SixteenBits, indices.Length, BufferUsage.WriteOnly);
        _starIndices.SetData(indices);

        _moon = new VertexBuffer(device, VertexPosition.VertexDeclaration, 4, BufferUsage.WriteOnly);
        _moon.SetData(new VertexPosition[]
        {
            new(new Vector3(-1, -1, 0)), new(new Vector3(1, -1, 0)), new(new Vector3(1, 1, 0)), new(new Vector3(-1, 1, 0)),
        });
        _moonIndices = new IndexBuffer(device, IndexElementSize.SixteenBits, 6, BufferUsage.WriteOnly);
        _moonIndices.SetData(new ushort[] { 0, 1, 2, 0, 2, 3 });
    }

    /// <summary>Draws the stars into the bound HDR colour target (additive, no depth test).</summary>
    public void Draw(RenderContext ctx)
    {
        _uniforms.Apply(ctx);
        _viewProj?.SetValue(ctx.ViewProjection);
        _celestial?.SetValue(ctx.CelestialToRender);
        _refraction?.SetValue(ctx.StarRefraction);
        _refractionHorizon?.SetValue(ctx.StarRefractionHorizon);
        _opticalDepth?.SetValue(ctx.StarOpticalDepth);
        _screen?.SetValue(new Vector2(ctx.ViewportSize.X, ctx.ViewportSize.Y));
        float pixelAngle = ctx.PixelAngle;
        _pixelSolidAngle?.SetValue(pixelAngle * pixelAngle);
        _pixelAngle?.SetValue(pixelAngle);
        _sigma?.SetValue(StarSigmaPixels);
        _time?.SetValue(ctx.Time);
        // Scintillation grows with air mass and fades with altitude (less turbulent air above).
        _scintillation?.SetValue(0.12f * MathF.Exp(-MathF.Max(ctx.CameraAltitude, 0f) / 3000f));

        _device.BlendState = BlendState.Additive;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;

        _effect.CurrentTechnique = _starsTechnique;
        _device.SetVertexBuffer(_stars);
        _device.Indices = _starIndices;
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, _starCount * 2);
        }

        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }

    /// <summary>
    /// Adds the Moon to the bound HDR colour target where the opaque depth buffer still holds the far plane (the scene's
    /// depth buffer must be attached), times the clouds' transmittance from <paramref name="bodyOpticalDepth"/>
    /// (<see cref="IVolumetricRenderer.BodyOpticalDepth"/>). Call after <see cref="Draw"/> in the same frame (it reuses
    /// its constants).
    /// </summary>
    public void DrawMoon(RenderContext ctx, Texture2D bodyOpticalDepth)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        // Moon frame: "up" towards the celestial pole, both axes scaled to the apparent radius.
        var moonDir = ctx.MoonDirection;
        var north = new Vector3(ctx.CelestialToRender.M31, ctx.CelestialToRender.M32, ctx.CelestialToRender.M33);
        var right = Vector3.Cross(north, moonDir);
        if (right.LengthSquared() < 1e-8f)
            right = Vector3.Cross(Vector3.UnitX, moonDir);
        right = Vector3.Normalize(right);
        var up = Vector3.Normalize(Vector3.Cross(moonDir, right));
        float size = MathF.Tan(ctx.MoonAngularRadius);
        _moonRight?.SetValue(right * size);
        _moonUp?.SetValue(up * size);
        _moonDisc?.SetValue(ctx.MoonDiscRadiance);
        // Earthshine: ~1e-4 of the full-Moon radiance, strongest when the Moon is new (the Earth is full).
        float illuminated = 0.5f * (1f - Vector3.Dot(moonDir, ctx.SunDirection));
        _earthshine?.SetValue(ctx.MoonDiscRadiance * (1.5e-4f * (1f - illuminated)));
        _bodyOpticalDepth?.SetValue(bodyOpticalDepth);

        _device.BlendState = BlendState.Additive;
        _device.DepthStencilState = DepthStencilState.DepthRead;
        _device.RasterizerState = RasterizerState.CullNone;
        _effect.CurrentTechnique = _moonTechnique;
        _device.SetVertexBuffer(_moon);
        _device.Indices = _moonIndices;
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, 2);
        }

        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }

    public void Dispose()
    {
        _stars.Dispose();
        _starIndices.Dispose();
        _moon.Dispose();
        _moonIndices.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private readonly struct StarVertex(Vector3 direction, Vector2 corner, Vector4 flux) : IVertexType
    {
        public static readonly VertexDeclaration Declaration = new(
            new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
            new VertexElement(12, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0),
            new VertexElement(20, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1));

        public readonly Vector3 Direction = direction;
        public readonly Vector2 Corner = corner;
        public readonly Vector4 Flux = flux;

        VertexDeclaration IVertexType.VertexDeclaration => Declaration;
    }
}
