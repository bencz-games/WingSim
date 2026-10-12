using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Models;
using WingSim.World.Airports;
using WingSim.World.Airports.Geometry;
using static WingSim.Engine.Graphics.Airport.ProceduralTexture;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>
/// Layout of the taxiway sign atlas: one row per <see cref="SignKind"/> (mandatory: white on red; location: yellow
/// on black with a yellow border; direction: black on yellow), one 0.4 m × 0.8 m cell per character (32 × 64 px, a
/// 0.4 m inscription in the middle), plus a blank cell and the panel ends (half cells carrying the location sign's
/// side borders). Rows are padded with their background so mips do not bleed one scheme into the next.
/// </summary>
public static class SignAtlas
{
    public const int CellPixels = 32, CellHeightPixels = 64, RowPixels = 96, PadPixels = 16;

    /// <summary>Cell width and face height, m.</summary>
    public const double CellMetres = 0.4, FaceHeight = 0.8;

    /// <summary>The characters with a cell, in order (the arrows are <see cref="AirportFurniture.ArrowLeft"/> etc.).</summary>
    public const string Characters = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-/.";

    public static readonly int Blank = Characters.Length, EndLeft = Characters.Length + 1, EndRight = Characters.Length + 2, Columns = Characters.Length + 3;
    public static int Width => Columns * CellPixels;
    public static int Height => 3 * RowPixels;

    public enum Half
    {
        None,
        Left,
        Right,
    }

    public static int CellOf(char c)
    {
        int i = Characters.IndexOf(char.ToUpperInvariant(c), StringComparison.Ordinal);
        return i < 0 ? Blank : i;
    }

    /// <summary>Texture rectangle of a cell (u0, v0 top, u1, v1 bottom).</summary>
    public static Vector4 Uv(int row, int cell, Half half)
    {
        float u0 = cell * CellPixels + (half == Half.Right ? CellPixels / 2 : 0);
        float u1 = cell * CellPixels + (half == Half.Left ? CellPixels / 2 : CellPixels);
        float v0 = row * RowPixels + PadPixels, v1 = v0 + CellHeightPixels;
        return new Vector4(u0 / Width, v0 / Height, u1 / Width, v1 / Height);
    }

    /// <summary>Arrow strokes in the font's 1 × 2 glyph box (they reach 0.2 beyond it on either side).</summary>
    private static readonly Dictionary<char, (double X, double Y)[][]> Arrows = new()
    {
        [AirportFurniture.ArrowLeft] = [[(1.2, 1), (-0.2, 1)], [(0.45, 1.65), (-0.2, 1), (0.45, 0.35)]],
        [AirportFurniture.ArrowRight] = [[(-0.2, 1), (1.2, 1)], [(0.55, 1.65), (1.2, 1), (0.55, 0.35)]],
        [AirportFurniture.ArrowAhead] = [[(0.5, 0), (0.5, 2)], [(-0.15, 1.35), (0.5, 2), (1.15, 1.35)]],
        [AirportFurniture.ArrowAheadLeft] = [[(1.1, 0.1), (-0.1, 1.9)], [(0.75, 1.9), (-0.1, 1.9), (-0.1, 1.05)]],
        [AirportFurniture.ArrowAheadRight] = [[(-0.1, 0.1), (1.1, 1.9)], [(0.25, 1.9), (1.1, 1.9), (1.1, 1.05)]],
        ['/'] = [[(0.1, 0), (0.9, 2)]],
        ['.'] = [[(0.5, 0.1), (0.5, 0.12)]],
    };

    private static (double X, double Y)[][]? Strokes(char c) =>
        Arrows.TryGetValue(c, out var a) ? a : StrokeFont.Glyphs.TryGetValue(c, out var g) ? g : null;

    /// <summary>Background and inscription colours (linear) of a row.</summary>
    public static (Vector3 Background, Vector3 Ink) Scheme(int row) => row switch
    {
        (int)SignKind.Mandatory => (Srgb(196, 18, 32), Srgb(240, 240, 236)),
        (int)SignKind.Location => (Srgb(18, 18, 18), Srgb(252, 196, 0)),
        _ => (Srgb(252, 196, 0), Srgb(18, 18, 18)),
    };

    /// <summary>The atlas texel at (x, f) ∈ [0, 1)² (f from the bottom up), for <see cref="ProceduralTexture"/>.</summary>
    public static Vector3 Texel(double x, double f)
    {
        double px = x * Width, py = (1 - f) * Height; // from the top
        int row = Math.Clamp((int)(py / RowPixels), 0, 2);
        int col = Math.Clamp((int)(px / CellPixels), 0, Columns - 1);
        double cx = px - col * CellPixels, cy = py - row * RowPixels - PadPixels; // cy from the cell's top
        var (background, ink) = Scheme(row);
        if (cy < 0 || cy >= CellHeightPixels)
            return background;
        if (row == (int)SignKind.Location)
        {
            // Yellow border 0.05 m wide, 0.03 m in from the edges (80 px/m).
            bool horizontal = cy is >= 2.4 and < 6.4 || cy is >= 57.6 and < 61.6;
            bool inside = cy is >= 2.4 and < 61.6;
            if ((horizontal && (col != EndLeft || cx >= 2.4) && (col != EndRight || cx < 29.6))
                || (inside && col == EndLeft && cx is >= 2.4 and < 6.4)
                || (inside && col == EndRight && cx is >= 25.6 and < 29.6))
                return ink;
        }
        if (col >= Characters.Length || Strokes(Characters[col]) is not { } strokes)
            return background;
        // Glyph box: 1 unit = 20 px across, 16 px up; baseline 48 px from the cell's top; strokes 4.6 px (57 mm) wide.
        const double sx = 20, sy = 16, x0 = 6, baseline = 48, halfWidth = 2.3;
        foreach (var stroke in strokes)
        {
            for (int i = 1; i < stroke.Length; i++)
            {
                double ax = x0 + stroke[i - 1].X * sx, ay = baseline - stroke[i - 1].Y * sy;
                double bx = x0 + stroke[i].X * sx, by = baseline - stroke[i].Y * sy;
                if (Distance(cx, cy, ax, ay, bx, by) <= halfWidth)
                    return ink;
            }
        }
        return background;
    }

    private static double Distance(double px, double py, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay;
        double l2 = dx * dx + dy * dy;
        double t = l2 > 1e-12 ? Math.Clamp(((px - ax) * dx + (py - ay) * dy) / l2, 0, 1) : 0;
        double ex = px - (ax + t * dx), ey = py - (ay + t * dy);
        return Math.Sqrt(ex * ex + ey * ey);
    }
}

/// <summary>
/// PBR materials of the airport furniture. Signs are internally lit at night to the Annex 14 5.4.1.7 b) average
/// luminances for night operations (red ≥ 10 cd/m², yellow ≥ 50, white ≥ 100: the face texture × 100 cd/m² gives
/// red ≈ 11, yellow ≈ 57, white 100; the 30/150/300 of a) apply below 800 m RVR, and at clear-night adaptation they
/// burn the inscription out); the fence mesh is an alpha-tested chain-link pattern (60 mm diamonds, 3 mm wire) whose mips
/// keep its coverage; the jet bridge panels have a window band 1.0–1.8 m above the tunnel floor.
/// </summary>
public sealed class FurnitureMaterials : IDisposable
{
    /// <summary>Sign face luminance factor at night, cd/m² (white inscription).</summary>
    public const float SignLuminance = 100;

    /// <summary>Wind cone luminance factor at night (lit from above, Annex 14 5.1.1.4), cd/m².</summary>
    public const float WindsockLuminance = 12;

    private readonly List<Texture2D> _textures = [];
    private readonly Dictionary<FurnitureMaterial, ModelMaterial> _day = [];
    private readonly Dictionary<FurnitureMaterial, ModelMaterial> _night = [];

    public FurnitureMaterials(GraphicsDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var clamp = MaterialSamplers.Get(TextureWrap.ClampToEdge, TextureWrap.ClampToEdge, false);
        var repeat = MaterialSamplers.Get(TextureWrap.Repeat, TextureWrap.Repeat, false);
        Texture2D Keep(Texture2D t)
        {
            _textures.Add(t);
            return t;
        }

        var atlas = new MaterialTexture(Keep(Create(device, SignAtlas.Width, SignAtlas.Height, true, SignAtlas.Texel)), clamp, 0);
        var sign = new ModelMaterial { Name = "furniture-sign", Roughness = 0.45f, Metallic = 0, BaseColorTexture = atlas };
        _day[FurnitureMaterial.SignFace] = sign;
        _night[FurnitureMaterial.SignFace] = new ModelMaterial
        {
            Name = "furniture-sign-lit", Roughness = 0.45f, Metallic = 0, BaseColorTexture = atlas, EmissiveTexture = atlas,
            Emissive = new Vector3(SignLuminance),
        };

        ModelMaterial Plain(string name, Vector3 colour, float roughness, bool doubleSided = false) => new()
        {
            Name = name, BaseColor = new Vector4(colour, 1), Roughness = roughness, Metallic = 0, DoubleSided = doubleSided,
        };
        _day[FurnitureMaterial.SignCabinet] = Plain("furniture-cabinet", Srgb(48, 50, 52), 0.6f);
        _day[FurnitureMaterial.Galvanised] = Plain("furniture-galvanised", Srgb(160, 164, 168), 0.5f);
        _day[FurnitureMaterial.WhitePaint] = Plain("furniture-white", Srgb(225, 225, 220), 0.55f);
        _day[FurnitureMaterial.Shelter] = Plain("furniture-shelter", Srgb(205, 200, 185), 0.7f);
        _day[FurnitureMaterial.BridgeDark] = Plain("furniture-bridge-dark", Srgb(40, 40, 42), 0.8f);

        // Chain link: 0.48 m tile of 60 mm diamonds (two wire families at ±45°), wire 3 mm.
        const double tile = 0.48, pitch = 0.06, wire = 0.003;
        _day[FurnitureMaterial.ChainLink] = new ModelMaterial
        {
            Name = "furniture-chainlink", Roughness = 0.5f, Metallic = 0, DoubleSided = true, AlphaMode = MaterialAlphaMode.Mask, AlphaCutoff = 0.5f,
            BaseColorTexture = new MaterialTexture(Keep(Create(device, 256, 256, true, (x, f) =>
            {
                double a = Frac((x + f) * tile / pitch), b = Frac((x - f) * tile / pitch);
                double half = wire * 0.5 * Math.Sqrt(2) / pitch; // half the wire across, in units of the diagonal coordinate
                bool on = Math.Min(a, 1 - a) < half || Math.Min(b, 1 - b) < half;
                return new Vector4(Srgb(150, 155, 160), on ? 1 : 0);
            }, alphaCutoff: 0.5f)), repeat, 0)
            {
                TransformU = new Vector3((float)(1 / tile), 0, 0), TransformV = new Vector3(0, (float)(1 / tile), 0),
            },
        };

        // Jet bridge: 4 m × 3 m tile; ribs every 0.25 m, window band 1.0–1.8 m above the floor in 1 m frames.
        bool Window(double x, double f) => f * 3 is >= 1.0 and < 1.8 && Frac(x * 4) > 0.06;
        _day[FurnitureMaterial.BridgeBody] = new ModelMaterial
        {
            Name = "furniture-bridge", Roughness = 1, Metallic = 1,
            BaseColorTexture = new MaterialTexture(Keep(Create(device, 256, 192, true, (x, f) => Window(x, f) ? Srgb(28, 34, 40)
                : Frac(x * 16) < 0.12 ? Srgb(168, 171, 174) : Srgb(196, 199, 201))), repeat, 0)
            {
                TransformU = new Vector3(0.25f, 0, 0), TransformV = new Vector3(0, 1 / 3f, 0),
            },
            MetallicRoughnessTexture = new MaterialTexture(Keep(Create(device, 64, 192, false, (x, f) => Window(x, f) ? new Vector3(1, 0.08f, 0)
                : new Vector3(1, 0.5f, 0))), repeat, 0)
            {
                TransformU = new Vector3(0.25f, 0, 0), TransformV = new Vector3(0, 1 / 3f, 0),
            },
        };

        // Wind cone: five bands, the first and last orange.
        var bands = new MaterialTexture(Keep(Create(device, 64, 4, true, (x, _) => (int)(x * 5) % 2 == 0 ? Srgb(238, 92, 20) : Srgb(238, 238, 232))), clamp, 0);
        _day[FurnitureMaterial.Windsock] = new ModelMaterial { Name = "furniture-windsock", Roughness = 0.85f, DoubleSided = true, BaseColorTexture = bands };
        _night[FurnitureMaterial.Windsock] = new ModelMaterial
        {
            Name = "furniture-windsock-lit", Roughness = 0.85f, DoubleSided = true, BaseColorTexture = bands, EmissiveTexture = bands,
            Emissive = new Vector3(WindsockLuminance),
        };
    }

    /// <summary>A material; <paramref name="lit"/>: the night version where it has one (signs, wind cone).</summary>
    public ModelMaterial Get(FurnitureMaterial material, bool lit) => lit && _night.TryGetValue(material, out var m) ? m : _day[material];

    public void Dispose()
    {
        foreach (var t in _textures)
            t.Dispose();
        _textures.Clear();
    }
}
