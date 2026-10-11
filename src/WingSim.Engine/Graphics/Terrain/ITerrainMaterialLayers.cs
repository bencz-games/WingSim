using Microsoft.Xna.Framework.Graphics;
using WingSim.World.Terrain;

namespace WingSim.Engine.Graphics.Terrain;

/// <summary>
/// Hook for workstream W2 (imagery, land cover, water): per-tile texture layers for the globe terrain.
/// <para>
/// Shader side: <c>Content/Shaders/TerrainMaterial.fxh</c> holds the one material function,
/// <c>TerrainSurface EvaluateTerrainMaterial(TerrainMaterialInput input)</c>; its input carries the
/// camera-relative position, the geometric normal, the water depth and <c>TileUv</c> (0..1 across the data
/// tile, north-west origin, the same footprint as <see cref="TileId"/> bounds), so a layer stored per tile
/// (an imagery tile, a land-class raster) is sampled with <c>TileUv</c> directly. Until W2 the function is the
/// procedural land cover of workstream R3 plus a basic ocean.
/// </para>
/// <para>
/// C# side: an implementation binds its textures for each drawn tile. Sampler registers are scarce in
/// ps_3_0 (s6–s10 are taken by the lighting; see GroundCommon.fxh), so a layer set should replace the
/// procedural detail textures rather than add to them.
/// </para>
/// </summary>
public interface ITerrainMaterialLayers
{
    /// <summary>Once per frame and pass, before any tile: per-frame parameters.</summary>
    void BeginPass(Effect effect, RenderContext context);

    /// <summary>Before the draw calls of one tile: bind that tile's layers (or a coarser ancestor's, with a uv transform).</summary>
    void BindTile(Effect effect, TileId tile);
}
