using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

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
/// A city mesh vertex, 32 bytes: position in the tile frame (x east, y up, z south about the tile centre on the
/// ellipsoid, m); normal (xyz) and <see cref="CitySurface"/> (w); facade coordinates (u along the wall, v above the
/// building's ground, m; plan metres on roofs and decks); sRGB albedo and facade style; and per-building data
/// (x random seed, y storey height in decimetres, z night occupancy class, w unused).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct CityVertex(Vector3 position, Color normal, Vector2 facade, Color albedo, Color building) : IVertexType
{
    public static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Color, VertexElementUsage.Normal, 0),
        new VertexElement(16, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0),
        new VertexElement(24, VertexElementFormat.Color, VertexElementUsage.Color, 0),
        new VertexElement(28, VertexElementFormat.Color, VertexElementUsage.Color, 1));

    public const int SizeInBytes = 32;

    public Vector3 Position { get; } = position;
    public Color Normal { get; } = normal;
    public Vector2 Facade { get; } = facade;
    public Color Albedo { get; } = albedo;
    public Color Building { get; } = building;

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;

    /// <summary>Packs a unit normal and the surface kind.</summary>
    public static Color PackNormal(Vector3 n, CitySurface surface) =>
        new((byte)Math.Clamp(MathF.Round(n.X * 127.5f + 127.5f), 0, 255), (byte)Math.Clamp(MathF.Round(n.Y * 127.5f + 127.5f), 0, 255),
            (byte)Math.Clamp(MathF.Round(n.Z * 127.5f + 127.5f), 0, 255), (byte)surface);
}
