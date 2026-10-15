using System.Globalization;
using System.Numerics;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Post;
using XnaVector4 = Microsoft.Xna.Framework.Vector4;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// Tiled light culling (Forward+, Harada et al. 2012) for the local lights of <c>ShadeSurface</c>: per
/// <see cref="TileSize"/>-pixel screen tile, a bit mask of the frame's table (<see cref="LightingState"/>, every local light
/// that can be seen, in the shader's order: lamps, apron floodlights, pool bounces) that reach the tile's surfaces. A pixel
/// loops over its tile's lights only, so the cost follows the lights that can reach it, not how many there are: the A320
/// alone has 17 lamps, and with the airport's lights near it and the pools' bounce light the old global budget of 12
/// evicted the logo lamps as the camera moved and whenever a strobe flashed.
/// <para>
/// The culling runs on the GPU (Passes/LightCull.fx, one draw of a pixel per tile after the depth pre-pass; MonoGame has no
/// compute shaders) because depth is what makes it work: binned by screen rectangle alone, every light near the camera at
/// night reaches every tile. Opaque surfaces are those of the half-resolution pre-pass: the tile's depth range split into
/// 32 logarithmic slices, of which those holding a surface count (2.5D culling); glass, which the pre-pass does not hold,
/// may be anywhere from the camera to the farthest surface (a second mask). A light reaches a slice when the sphere where
/// its pre-exposed illuminance stays above the shader's cut-off (<see cref="IlluminanceCutoff"/>) meets it, the lit side of
/// its shadow plane meets the slice's bounding sphere and, for a spot lamp, so does its cone (Wronski 2017).
/// </para>
/// <para>
/// The table itself stays in the lit effects' constants (read with a tile-uniform index, the constant cache broadcasts it;
/// a texture read per pixel and light cost more than the shading, +2.4 ms in the A320's cockpit at night on the GTX 1050
/// Ti); the cull pass reads its own copy (<see cref="TexelsPerLight"/> texels per light). The masks are one RGBA32F texel per
/// tile, 24 exact bits per float: (opaque 0–23, opaque 24–39, glass 0–23, glass 24–39), 256 tiles per row. Allocation-free
/// per frame; the target is resized with the screen.
/// </para>
/// </summary>
public sealed class LocalLightGrid : IDisposable
{
    /// <summary>Tile edge, pixels of the render target.</summary>
    public const int TileSize = 32;

    /// <summary>Lights in the table (the frame's local lights, best first in each group): the bits of a mask.</summary>
    public const int MaxLights = Lights.LocalLightBudget.MaxLights;

    /// <summary>Mask bits per float (integers up to 2²⁴ are exact in fp32).</summary>
    public const int LightsPerWord = 24;

    /// <summary>Texels per light of the cull pass's table: (position m, reach² m²), (unit axis, cos cutoff), shadow plane.</summary>
    public const int TexelsPerLight = 3;

    /// <summary>Texture width, texels (tiles per row of the masks; lights' texels per row of the table).</summary>
    public const int Width = 256;

    /// <summary>Rows of the cull pass's table (LightCull.fx: TableRows).</summary>
    public const int TableRows = (MaxLights * TexelsPerLight + Width - 1) / Width;

    /// <summary>Pre-exposed illuminance below which the shader skips a light (Shading.hlsli, AddLocalLights); <see cref="Reach"/> follows it.</summary>
    public const float IlluminanceCutoff = 1e-4f;

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly FullScreenTriangle _triangle;
    private readonly EffectParameter? _view, _projection, _grid, _target, _table, _prepassDepth;
    private readonly Texture2D _tableTexture;
    private readonly XnaVector4[] _tableData = new XnaVector4[Width * TableRows];
    private RenderTarget2D? _masks;
    private int _rows, _tilesX, _tilesY, _width, _height;

    /// <summary>A grid for <paramref name="device"/> culled by <paramref name="cullEffect"/> (LightCull.fx).</summary>
    public LocalLightGrid(GraphicsDevice device, Effect cullEffect, FullScreenTriangle triangle)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(cullEffect);
        ArgumentNullException.ThrowIfNull(triangle);
        _device = device;
        _effect = cullEffect;
        _triangle = triangle;
        var p = cullEffect.Parameters;
        _view = p["View"];
        _projection = p["Projection"];
        _grid = p["Grid"];
        _target = p["Target"];
        _table = p["Table"];
        _prepassDepth = p["PrepassDepth"];
        cullEffect.CurrentTechnique = cullEffect.Techniques["Cull"];
        _tableTexture = new Texture2D(device, Width, TableRows, false, SurfaceFormat.Vector4) { Name = "Local light cull table" };
    }

    /// <summary>The tiles' masks (after <see cref="Render"/>), null before the first <see cref="Prepare"/>.</summary>
    public Texture2D? Texture => _masks;

    /// <summary>(tiles across, tile size px, tiles down, texture rows): <c>LocalLightGrid</c> in the shader.</summary>
    public XnaVector4 Parameters => new(_tilesX, TileSize, _tilesY, _rows);

    /// <summary>Tiles across and down of the last <see cref="Prepare"/>.</summary>
    public (int X, int Y) Tiles => (_tilesX, _tilesY);

    /// <summary>Lights in the table of the last <see cref="Prepare"/>.</summary>
    public int Count { get; private set; }

    /// <summary>
    /// Lights that could be seen but were left out of the table: floodlights and pool bounces beyond their caps, lamps beyond
    /// <see cref="Lights.LocalLightBudget.MaxLamps"/>.
    /// </summary>
    public int Excluded { get; private set; }

    /// <summary>Mask rows for a render target of <paramref name="width"/> × <paramref name="height"/> pixels.</summary>
    public static int RowsFor(int width, int height)
    {
        int tiles = Math.Max(1, (width + TileSize - 1) / TileSize) * Math.Max(1, (height + TileSize - 1) / TileSize);
        return (tiles + Width - 1) / Width;
    }

    /// <summary>
    /// Uploads the cull pass's table from <paramref name="state"/>'s local lights (pre-exposed, in shader order;
    /// <paramref name="candidates"/> the lights the budget saw) and sizes the masks for a <paramref name="width"/> ×
    /// <paramref name="height"/> render.
    /// </summary>
    public void Prepare(LightingState state, int candidates, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(state);
        _width = width;
        _height = height;
        _tilesX = Math.Max(1, (width + TileSize - 1) / TileSize);
        _tilesY = Math.Max(1, (height + TileSize - 1) / TileSize);
        int rows = RowsFor(width, height);
        if (_masks is null || rows != _rows)
        {
            _masks?.Dispose();
            _rows = rows;
            _masks = new RenderTarget2D(_device, Width, _rows, false, SurfaceFormat.Vector4, DepthFormat.None) { Name = "Local light masks" };
        }
        int count = Math.Min(state.LocalLightCount, MaxLights);
        Count = count;
        Excluded = Math.Max(candidates - count, 0);
        for (int i = 0; i < count; i++)
        {
            int t = i * TexelsPerLight;
            var position = state.LocalLightPosition[i];
            var colour = state.LocalLightColor[i];
            var axis = state.LocalLightAxis[i];
            float reach = Reach(colour, state.LocalLightLobe[i], position.W);
            _tableData[t] = new XnaVector4(position.X, position.Y, position.Z, reach * reach);
            _tableData[t + 1] = new XnaVector4(axis.X, axis.Y, axis.Z, colour.W);
            _tableData[t + 2] = state.LocalLightClip[i];
        }
        if (count > 0)
            _tableTexture.SetData(_tableData);
    }

    /// <summary>
    /// The culling draw (switches the render target): the masks of every tile against <paramref name="prepassDepth"/> (the
    /// half-resolution pre-pass's view depth). Runs after the pre-pass and before any lit pass; with no light in the table
    /// the masks are left as they are (the shaders evaluate nothing then).
    /// </summary>
    public void Render(RenderContext ctx, Texture2D prepassDepth)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(prepassDepth);
        if (_masks is null || Count == 0)
            return;
        var projection = ctx.UnjitteredProjection;
        _view?.SetValue(ctx.View);
        _projection?.SetValue(new XnaVector4(projection.M11, projection.M22, ctx.NearPlane, ctx.FarPlane));
        _grid?.SetValue(new XnaVector4(_tilesX, _tilesY, TileSize, Count));
        _target?.SetValue(new XnaVector4(_width, _height, prepassDepth.Width, prepassDepth.Height));
        _table?.SetValue(_tableTexture);
        _prepassDepth?.SetValue(prepassDepth);
        _device.SetRenderTarget(_masks);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _triangle.Draw(_effect);
        _device.DepthStencilState = DepthStencilState.Default;
    }

    /// <summary>
    /// One line for capture reports: table size, lights per tile (mean and most, opaque and glass masks) read back from the
    /// GPU. Diagnostics only: it stalls for the read-back and allocates.
    /// </summary>
    public string Report()
    {
        if (_masks is null || Count == 0)
            return string.Create(CultureInfo.InvariantCulture, $"Local lights: {Count} in the table, {Excluded} beyond it");
        var texels = new XnaVector4[Width * _rows];
        _masks.GetData(texels);
        int tiles = _tilesX * _tilesY;
        long opaque = 0, glass = 0;
        int mostOpaque = 0, mostGlass = 0;
        for (int tile = 0; tile < tiles; tile++)
        {
            var m = texels[tile];
            int o = BitOperations.PopCount((uint)m.X) + BitOperations.PopCount((uint)m.Y);
            int g = BitOperations.PopCount((uint)m.Z) + BitOperations.PopCount((uint)m.W);
            opaque += o;
            glass += g;
            mostOpaque = Math.Max(mostOpaque, o);
            mostGlass = Math.Max(mostGlass, g);
        }
        return string.Create(CultureInfo.InvariantCulture,
            $"Local lights: {Count} in the table, {Excluded} beyond it; per tile ({_tilesX}x{_tilesY} of {TileSize} px) opaque {opaque / (double)tiles:0.00} mean, {mostOpaque} most; glass {glass / (double)tiles:0.00} mean, {mostGlass} most");
    }

    /// <summary>
    /// Distance from a light beyond which its pre-exposed illuminance stays below <see cref="IlluminanceCutoff"/> (luminance):
    /// its peak (<paramref name="colour"/> luminance × both lobe weights of <paramref name="lobe"/>, pre-exposed cd) over
    /// the squared distance, plus the source radius (inside it the shader clamps the distance to the radius).
    /// </summary>
    public static float Reach(XnaVector4 colour, XnaVector4 lobe, float sourceRadiusSquared)
    {
        float peak = (0.2126f * colour.X + 0.7152f * colour.Y + 0.0722f * colour.Z) * (lobe.X + lobe.Z);
        return MathF.Sqrt(MathF.Max(peak, 0f) / IlluminanceCutoff) + MathF.Sqrt(MathF.Max(sourceRadiusSquared, 0f));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _masks?.Dispose();
        _tableTexture.Dispose();
    }
}
