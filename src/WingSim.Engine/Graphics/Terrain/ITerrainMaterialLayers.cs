using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.World.Terrain;

namespace WingSim.Engine.Graphics.Terrain;

/// <summary>
/// Per-tile texture layers of the globe terrain (workstream W2: imagery, land cover, water, night lights).
/// <para>
/// Shader side: <c>Shaders/Terrain/TerrainMaterial.hlsli</c> holds the procedural material (tiles without
/// layers, technique <c>GlobeTerrain</c>) and <c>TerrainLayers.hlsli</c> the layered one (technique
/// <c>GlobeTerrainLayered</c>). They are separate pixel shaders on purpose: the effect stage has 16 texture slots, and
/// the procedural land cover's five photo textures with the lighting's leave no room for imagery, land class, water
/// and waves in the same shader; each also runs only its own path.
/// </para>
/// <para>
/// C# side: <see cref="BindTile"/> sets a tile's layer textures (its own, or a coarser ancestor's with a uv
/// transform in the vertex shader) and says whether the tile has layers at all; the renderer then draws it
/// with the layered technique. Per-frame values go into the palette texture (<see cref="BeginFrame"/>),
/// because the pixel shaders have no constant register to spare.
/// </para>
/// </summary>
public interface ITerrainMaterialLayers
{
    /// <summary>
    /// Once per frame on the main thread, before any pass: streaming housekeeping and the per-frame parameters,
    /// written into <paramref name="parameters"/> (palette texels <see cref="FirstParameter"/> onwards).
    /// </summary>
    void BeginFrame(RenderContext context, Span<Vector4> parameters);

    /// <summary>Once per pass, before any tile: textures shared by every tile (detail, waves).</summary>
    void BeginPass(Effect effect, RenderContext context);

    /// <summary>
    /// Before the draw calls of one tile: binds that tile's layers (or a coarser ancestor's). Returns true when
    /// the tile has layers and must be drawn with the layered technique.
    /// </summary>
    bool BindTile(Effect effect, TileId tile);

    /// <summary>True when nothing is waiting to load or upload (capture runs wait for it).</summary>
    bool Idle { get; }

    /// <summary>First palette texel available to the layers (the land-cover palette uses 0–15).</summary>
    public const int FirstParameter = 16;

    /// <summary>Palette texels in total (see <c>PALETTE_TEXELS</c> in Terrain.fx).</summary>
    public const int PaletteTexels = 64;
}
