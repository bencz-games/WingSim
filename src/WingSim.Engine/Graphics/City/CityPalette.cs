using WingSim.World.City;

namespace WingSim.Engine.Graphics.City;

/// <summary>
/// Albedos and facade styles of buildings whose colour or material OSM does not give. Values are sRGB of the mean
/// diffuse reflectance (linear albedo in brackets) and stay inside the ranges measured for the materials: painted
/// plaster 0.4–0.75 (white paint ≈ 0.75, ASTER/USGS spectral libraries), weathered concrete 0.25–0.4, brick 0.2–0.3,
/// ceramic tile roofs 0.2–0.35 (red-dominant, Levinson et al. 2007, "Cool roof" LBNL measurements), concrete slabs
/// 0.2–0.35, metal sheet 0.3–0.55 (weathered galvanised), white membranes 0.6–0.75, asphalt 0.08–0.12. A building
/// picks one entry by its seed, so a street is varied but stable from frame to frame and run to run.
/// </summary>
public static class CityPalette
{
    // Mostly whites, off-whites and greige (the painted render of Brazilian and most Mediterranean-climate cities),
    // a quarter muted pastels.
    private static readonly int[] Plaster =
    [
        0xF2EFE8, 0xEBE7DD, 0xE3DED2, 0xD9D2C4, 0xCFC8BA, 0xE6DCC2, 0xD8CDB4, 0xC9C4BA, 0xE2D6BE, 0xE0CFA8, 0xD9C2B2, 0xC4CCD0,
    ];
    private static readonly int[] Concrete = [0xAEABA2, 0x96938B, 0xBBB5A8, 0xA59E92, 0x8C8984];
    private static readonly int[] Brick = [0x965244, 0xA55F45, 0x8A4A3A];
    private static readonly int[] GlassSpandrel = [0x3C4B5A, 0x5A6E78, 0x465F5A, 0x2E3640, 0x6E7A82];
    private static readonly int[] Metal = [0xB4B9BC, 0x96A0AA, 0xC8C8C2, 0x8E969A];
    private static readonly int[] Stone = [0xBEB4A0, 0xAAA091, 0xC8BEA8];
    private static readonly int[] Wood = [0x825F41, 0x9A7452];

    private static readonly int[] TileRoofs = [0xA5553C, 0x964B37, 0xAF6446, 0x8C4632, 0x9A5A40];
    private static readonly int[] SlabRoofs = [0x9B9891, 0x82807A, 0x64625C, 0xA8A49A, 0x8E8A80];
    private static readonly int[] FibreCement = [0x969691, 0x8A8E8E, 0xA0A09A];
    private static readonly int[] LargeFlatRoofs = [0xAAAAA5, 0x8C8C87, 0xD7D7D2, 0x9C9A92, 0x787772];
    private static readonly int[] MetalRoofs = [0xAFB2B4, 0x969B9E, 0xBEBEB9, 0x8C9296];

    /// <summary>Asphalt of bridge decks.</summary>
    public const int Asphalt = 0x4A4A48;

    /// <summary>Weathered concrete of bridge sides and piers.</summary>
    public const int BridgeConcrete = 0xA09C94;

    private static int Pick(int[] palette, ulong seed) => palette[(int)(seed % (ulong)palette.Length)];

    /// <summary>Wall albedo (sRGB 0xRRGGBB): the tagged colour, else by material.</summary>
    public static int WallColour(in CityBuilding b, ulong seed)
    {
        if ((b.Flags & BuildingTraits.WallColourTagged) != 0)
            return b.WallColour;
        return b.Material switch
        {
            FacadeMaterial.Concrete => Pick(Concrete, seed),
            FacadeMaterial.Brick => Pick(Brick, seed),
            FacadeMaterial.Glass => Pick(GlassSpandrel, seed),
            FacadeMaterial.Metal => Pick(Metal, seed),
            FacadeMaterial.Stone => Pick(Stone, seed),
            FacadeMaterial.Wood => Pick(Wood, seed),
            _ => Pick(Plaster, seed),
        };
    }

    /// <summary>Roof albedo (sRGB 0xRRGGBB): the tagged colour, else by roof shape, class and size.</summary>
    public static int RoofColour(in CityBuilding b, double area, ulong seed)
    {
        if ((b.Flags & BuildingTraits.RoofColourTagged) != 0)
            return b.RoofColour;
        ulong s = seed >> 8;
        if (b.Roof != RoofShape.Flat)
            return b.Class == BuildingClass.Industrial ? Pick(MetalRoofs, s) : s % 5 == 0 ? Pick(FibreCement, s >> 4) : Pick(TileRoofs, s);
        return b.Class switch
        {
            BuildingClass.Industrial => Pick(MetalRoofs, s),
            BuildingClass.Garage or BuildingClass.Stadium => Pick(LargeFlatRoofs, s),
            BuildingClass.Tower => Pick(Concrete, s),
            _ when area > 600 => Pick(LargeFlatRoofs, s),
            _ when s % 4 == 0 => Pick(FibreCement, s >> 4),
            _ => Pick(SlabRoofs, s),
        };
    }

    /// <summary>The facade style of a building (City.fx window grid) and whether its ground floor has shop fronts.</summary>
    public static (FacadeStyle Style, bool Shops) Style(in CityBuilding b, ulong seed)
    {
        bool tall = b.Height > 25;
        var style = b.Class switch
        {
            BuildingClass.Garage or BuildingClass.Stadium or BuildingClass.Tower => FacadeStyle.Blank,
            BuildingClass.Industrial => FacadeStyle.Industrial,
            BuildingClass.Religious => FacadeStyle.Tall,
            BuildingClass.House => FacadeStyle.House,
            _ when b.Material == FacadeMaterial.Glass => FacadeStyle.Curtain,
            BuildingClass.Commercial or BuildingClass.Civic => tall || seed % 3 == 0 ? FacadeStyle.Ribbon : FacadeStyle.Punched,
            BuildingClass.Apartments => FacadeStyle.Apartment,
            _ when b.Material == FacadeMaterial.Stone => FacadeStyle.Tall,
            _ when tall => (seed & 3) == 0 ? FacadeStyle.Ribbon : FacadeStyle.Apartment,
            _ when b.Height < 7.5 => FacadeStyle.House,
            _ => FacadeStyle.Punched,
        };
        // Shop fronts: commercial buildings, and a share of the mid-rise mixed-use blocks of Brazilian centres.
        bool shops = style != FacadeStyle.Blank && style != FacadeStyle.Industrial
            && (b.Class == BuildingClass.Commercial || (b.Class == BuildingClass.Generic && b.Height is > 9 and < 60 && (seed >> 20) % 3 == 0));
        return (style, shops);
    }

    /// <summary>Night occupancy class (City.fx): 0 residential, 1 offices and shops, 2 industrial/civic (few lights), 3 none.</summary>
    public static byte Occupancy(BuildingClass cls) => cls switch
    {
        BuildingClass.Commercial => 1,
        BuildingClass.Industrial or BuildingClass.Civic or BuildingClass.Religious => 2,
        BuildingClass.Garage or BuildingClass.Stadium or BuildingClass.Tower => 3,
        _ => 0,
    };
}
