using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;

namespace WingSim.Engine.Graphics.City;

/// <summary>What a city vertex belongs to (CityVertex normal's w): picks the shading path in City.fx.</summary>
public enum CitySurface : byte
{
    /// <summary>Facade: window grid of the vertex's style.</summary>
    Wall = 0,
    /// <summary>Roof: rough dielectric with the roof albedo and stains.</summary>
    Roof = 1,
    /// <summary>Bridge deck top: asphalt.</summary>
    Deck = 2,
}

/// <summary>
/// Facade styles (CityVertex albedo's alpha, low 3 bits; bit 3 = shop fronts on the ground floor): the window grid
/// City.fx draws on a wall, by class, material and height.
/// </summary>
public enum FacadeStyle : byte
{
    /// <summary>Plaster with punched windows (1.2 × 1.3 m every 3 m).</summary>
    Punched = 0,
    /// <summary>Apartment tower: wide windows and balcony slabs.</summary>
    Apartment = 1,
    /// <summary>Office: horizontal ribbon windows with mullions.</summary>
    Ribbon = 2,
    /// <summary>Glass curtain wall: full-height glass, thin spandrels, mullions every 1.5 m.</summary>
    Curtain = 3,
    /// <summary>Industrial cladding with a strip of high windows.</summary>
    Industrial = 4,
    /// <summary>House: few small windows.</summary>
    House = 5,
    /// <summary>Stone, churches and civic buildings: tall narrow windows.</summary>
    Tall = 6,
    /// <summary>No windows (garages, towers, statues, stadium shells, bridges).</summary>
    Blank = 7,
}

/// <summary>
/// A vertex as the mesh builder makes it, in floats: tile-frame position (x east, y up, z south about the tile centre on
/// the ellipsoid, m), packed normal and surface, facade coordinates (m), sRGB albedo + style, per-building data. Packed
/// into a <see cref="CityVertex"/> for the GPU.
/// </summary>
public readonly record struct CityBuildVertex(Vector3 Position, Color Normal, Vector2 Facade, Color Albedo, Color Building);

/// <summary>
/// A city mesh vertex on the GPU, 24 bytes: position in 1/8 m (16-bit) relative to the tile centre lifted by the mesh's
/// base height (±4 km, enough for a tile and its bridges; 12.5 mm steps), normal (xyz) and <see cref="CitySurface"/>
/// (w), facade coordinates in 1/8 m (u along the wall, wrapped every <see cref="FacadeWrap"/> m at a corner; v above the
/// building's ground; plan metres on roofs and decks), sRGB albedo and facade style, and per-building data (x random seed,
/// y storey height in decimetres, z night occupancy class). A dense São Paulo tile is a few MB.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct CityVertex : IVertexType
{
    public static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Short4, VertexElementUsage.Position, 0),
        new VertexElement(8, VertexElementFormat.Color, VertexElementUsage.Normal, 0),
        new VertexElement(12, VertexElementFormat.Short2, VertexElementUsage.TextureCoordinate, 0),
        new VertexElement(16, VertexElementFormat.Color, VertexElementUsage.Color, 0),
        new VertexElement(20, VertexElementFormat.Color, VertexElementUsage.Color, 1));

    public const int SizeInBytes = 24;

    /// <summary>Position and facade units per metre.</summary>
    public const float UnitsPerMetre = 8;

    /// <summary>
    /// Facade u wraps at a corner every 2 040 m: a common multiple of every window bay City.fx draws (1.5, 3, 3.4, 4, 5 m
    /// and the shop-front double bays), so the pattern is continuous across the wrap.
    /// </summary>
    public const double FacadeWrap = 2040;

    public CityVertex(Short4 position, Color normal, Short2 facade, Color albedo, Color building)
    {
        PackedPosition = position;
        Normal = normal;
        PackedFacade = facade;
        Albedo = albedo;
        Building = building;
    }

    public Short4 PackedPosition { get; }
    public Color Normal { get; }
    public Short2 PackedFacade { get; }
    public Color Albedo { get; }
    public Color Building { get; }

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;

    /// <summary>Position relative to the mesh's base (tile centre lifted by the base height), m.</summary>
    public Vector3 Local
    {
        get
        {
            var v = PackedPosition.ToVector4();
            return new Vector3(v.X, v.Y, v.Z) / UnitsPerMetre;
        }
    }

    public Vector2 Facade => PackedFacade.ToVector2() / UnitsPerMetre;

    /// <summary>Packs a build vertex, its position relative to the base height (clamped to the 16-bit range).</summary>
    public static CityVertex Pack(in CityBuildVertex v, float baseHeight)
    {
        const float max = short.MaxValue / UnitsPerMetre;
        var p = v.Position - new Vector3(0, baseHeight, 0);
        p = Vector3.Clamp(p, new Vector3(-max), new Vector3(max));
        var f = Vector2.Clamp(v.Facade, new Vector2(-max), new Vector2(max));
        return new CityVertex(new Short4(p.X * UnitsPerMetre, p.Y * UnitsPerMetre, p.Z * UnitsPerMetre, 1), v.Normal,
            new Short2(f.X * UnitsPerMetre, f.Y * UnitsPerMetre), v.Albedo, v.Building);
    }

    /// <summary>Packs a unit normal and the surface kind.</summary>
    public static Color PackNormal(Vector3 n, CitySurface surface) =>
        new((byte)Math.Clamp(MathF.Round(n.X * 127.5f + 127.5f), 0, 255), (byte)Math.Clamp(MathF.Round(n.Y * 127.5f + 127.5f), 0, 255),
            (byte)Math.Clamp(MathF.Round(n.Z * 127.5f + 127.5f), 0, 255), (byte)surface);
}
