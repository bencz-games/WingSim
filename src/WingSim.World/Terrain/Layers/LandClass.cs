using WingSim.Physics.Contact;

namespace WingSim.World.Terrain.Layers;

/// <summary>
/// Land-cover classes of the surface layer (docs/WORLD_DATA.md §7), the eleven classes of ESA WorldCover 2021
/// (10 m, CC-BY 4.0) in a compact index. They drive the terrain material (roughness, specular, detail texture,
/// snow), the water surface, the gear's surface type, and later vegetation and buildings.
/// </summary>
public enum LandClass : byte
{
    /// <summary>No land-cover data (outside the baked area, or open ocean).</summary>
    None = 0,
    /// <summary>WorldCover 10: tree cover.</summary>
    Tree = 1,
    /// <summary>WorldCover 20: shrubland.</summary>
    Shrub = 2,
    /// <summary>WorldCover 30: grassland.</summary>
    Grass = 3,
    /// <summary>WorldCover 40: cropland.</summary>
    Crop = 4,
    /// <summary>WorldCover 50: built-up.</summary>
    BuiltUp = 5,
    /// <summary>WorldCover 60: bare / sparse vegetation.</summary>
    Bare = 6,
    /// <summary>WorldCover 70: snow and ice.</summary>
    SnowIce = 7,
    /// <summary>WorldCover 80: permanent water bodies.</summary>
    Water = 8,
    /// <summary>WorldCover 90: herbaceous wetland.</summary>
    Wetland = 9,
    /// <summary>WorldCover 95: mangroves.</summary>
    Mangrove = 10,
    /// <summary>WorldCover 100: moss and lichen.</summary>
    Moss = 11,
}

/// <summary>Conversions between WorldCover codes, <see cref="LandClass"/> and the physics surface types.</summary>
public static class LandClasses
{
    /// <summary>Number of classes including <see cref="LandClass.None"/>.</summary>
    public const int Count = 12;

    /// <summary>The class of a WorldCover map value (10, 20, … 100); unknown values and 0 (no data) give <see cref="LandClass.None"/>.</summary>
    public static LandClass FromWorldCover(int code) => code switch
    {
        10 => LandClass.Tree,
        20 => LandClass.Shrub,
        30 => LandClass.Grass,
        40 => LandClass.Crop,
        50 => LandClass.BuiltUp,
        60 => LandClass.Bare,
        70 => LandClass.SnowIce,
        80 => LandClass.Water,
        90 => LandClass.Wetland,
        95 => LandClass.Mangrove,
        100 => LandClass.Moss,
        _ => LandClass.None,
    };

    /// <summary>
    /// What the landing gear rolls on, for a class (water is decided by the water layer, not here): soft
    /// ground for vegetated classes, dirt for bare ground, grass where nothing is known.
    /// </summary>
    public static SurfaceType ToSurfaceType(LandClass landClass) => landClass switch
    {
        LandClass.Water => SurfaceType.Water,
        LandClass.Bare or LandClass.Moss or LandClass.SnowIce => SurfaceType.Dirt,
        LandClass.BuiltUp => SurfaceType.Concrete,
        _ => SurfaceType.Grass,
    };
}
