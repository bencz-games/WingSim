using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Models;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>
/// PBR materials of the extruded airport buildings, with small procedural facade textures (generated once per
/// scenery, mipmapped in linear light) mapped in metres by <see cref="BuildingMesh"/>:
/// <list type="bullet">
/// <item>terminal: 6 m bays of storey-high glass (dark, smooth dielectric that mirrors the sky) between light
/// spandrel panels, aluminium mullions every 1.5 m, warm lit interiors at night (≈ 40 cd/m² behind the
/// glass: a few per cent of a sunlit facade, the dominant light after dusk);</item>
/// <item>hangar: trapezoidal metal cladding, ribs every 0.25 m as a normal map;</item>
/// <item>industrial: sheet panels with a band of high windows; residential: plaster with storey windows,
/// some lit at night; concrete (tower, parking): panels with joints;</item>
/// <item>roofs: flat colours from the OSM roof colour or the class's usual roof; jet bridges and masts: metal.</item>
/// </list>
/// Albedos are mid values of the materials (ASTER/USGS spectral libraries: light concrete 0.35–0.45, galvanised
/// steel 0.55–0.65, white membrane 0.75–0.85, terracotta 0.25–0.35).
/// </summary>
public sealed class BuildingMaterials : IDisposable
{
    private readonly List<Texture2D> _textures = [];
    private readonly Dictionary<BuildingMaterial, ModelMaterial> _materials = [];

    public BuildingMaterials(GraphicsDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var sampler = MaterialSamplers.Get(TextureWrap.Repeat, TextureWrap.Repeat, false);
        MaterialTexture Tex(Texture2D t, double tileWidth, double tileHeight) =>
            new(t, sampler, 0) { TransformU = new Vector3((float)(1 / tileWidth), 0, 0), TransformV = new Vector3(0, (float)(1 / tileHeight), 0) };

        // Terminal: 24 m × 4.5 m tile (four 6 m bays, mullions every 1.5 m).
        const double tw = 24, th = 4.5;
        var rnd = new Random(7);
        var lit = Enumerable.Range(0, 16).Select(_ => rnd.NextDouble() < 0.85).ToArray();
        bool TerminalGlass(double x, double f) => f is >= 0.22 and < 0.92 && Frac(x * tw / 1.5) * 1.5 > 0.08;
        _materials[BuildingMaterial.Terminal] = new ModelMaterial
        {
            Name = "airport-terminal", Roughness = 1, Metallic = 1, DoubleSided = true,
            Emissive = new Vector3((float)(ApronFloodlighting.WindowLuminance / 0.62)), // texture luminance ≈ 0.62 (2 700 K interiors)
            BaseColorTexture = Tex(Create(device, 512, 128, true, (x, f) => TerminalGlass(x, f) ? Srgb(22, 30, 38)
                : f is >= 0.22 and < 0.92 ? Srgb(150, 155, 160) : Srgb(200, 203, 205)), tw, th),
            MetallicRoughnessTexture = Tex(Create(device, 512, 128, false, (x, f) => TerminalGlass(x, f) ? new Vector3(1, 0.06f, 0)
                : f is >= 0.22 and < 0.92 ? new Vector3(1, 0.35f, 0) : new Vector3(1, 0.55f, 0)), tw, th),
            EmissiveTexture = Tex(Create(device, 512, 128, true, (x, f) => TerminalGlass(x, f) && lit[(int)(x * 4) % 16]
                ? Srgb(255, 196, 128) : Vector3.Zero), tw, th),
        };

        // Hangar: corrugated cladding, 1 m × 8 m tile, ribs every 0.25 m.
        _materials[BuildingMaterial.Hangar] = new ModelMaterial
        {
            Name = "airport-hangar", Roughness = 0.55f, Metallic = 0, DoubleSided = true,
            BaseColorTexture = Tex(Create(device, 64, 256, true, (_, f) => f < 1 / 8.0 ? Srgb(120, 124, 128) : Srgb(190, 194, 198)), 1, 8),
            NormalTexture = Tex(Create(device, 64, 4, false, (x, _) =>
            {
                double slope = 0.45 * Math.Sin(2 * Math.PI * x * 4);
                double len = Math.Sqrt(1 + slope * slope);
                return new Vector3((float)(-slope / len * 0.5 + 0.5), 0.5f, (float)(1 / len * 0.5 + 0.5));
            }), 1, 8),
        };

        // Industrial: 16 m × 8 m tile, sheet panels and a band of 2 m windows every 4 m at 4.4–5.4 m.
        bool IndustrialWindow(double x, double f) => f is >= 0.55 and < 0.68 && Frac(x * 4) < 0.5;
        var litIndustrial = Enumerable.Range(0, 4).Select(_ => rnd.NextDouble() < 0.25).ToArray();
        _materials[BuildingMaterial.Industrial] = new ModelMaterial
        {
            Name = "airport-industrial", Roughness = 1, Metallic = 1, DoubleSided = true,
            Emissive = new Vector3(30),
            BaseColorTexture = Tex(Create(device, 256, 128, true, (x, f) => IndustrialWindow(x, f) ? Srgb(40, 48, 55)
                : Frac(x * 16 / 1.0) < 0.04 ? Srgb(150, 148, 142) : Srgb(178, 176, 170)), 16, 8),
            MetallicRoughnessTexture = Tex(Create(device, 256, 128, false, (x, f) => IndustrialWindow(x, f) ? new Vector3(1, 0.08f, 0)
                : new Vector3(1, 0.6f, 0.1f)), 16, 8),
            EmissiveTexture = Tex(Create(device, 256, 128, true, (x, f) => IndustrialWindow(x, f) && litIndustrial[(int)(x * 4) % 4]
                ? Srgb(240, 235, 220) : Vector3.Zero), 16, 8),
        };

        // Residential: 12 m × 6 m tile (two storeys of 3 m, a 1.2 m × 1.4 m window per 3 m bay).
        bool ResidentialWindow(double x, double f)
        {
            double inStorey = Frac(f * 2);
            return Math.Abs(Frac(x * 4) - 0.5) < 0.2 && inStorey is >= 0.3 and < 0.77;
        }
        var litHomes = Enumerable.Range(0, 8).Select(_ => rnd.NextDouble() < 0.4).ToArray();
        _materials[BuildingMaterial.Residential] = new ModelMaterial
        {
            Name = "airport-residential", Roughness = 1, Metallic = 1, DoubleSided = true,
            Emissive = new Vector3(35),
            BaseColorTexture = Tex(Create(device, 256, 128, true, (x, f) => ResidentialWindow(x, f) ? Srgb(35, 40, 45) : Srgb(205, 190, 170)), 12, 6),
            MetallicRoughnessTexture = Tex(Create(device, 256, 128, false, (x, f) => ResidentialWindow(x, f) ? new Vector3(1, 0.08f, 0)
                : new Vector3(1, 0.9f, 0)), 12, 6),
            EmissiveTexture = Tex(Create(device, 256, 128, true, (x, f) => ResidentialWindow(x, f) && litHomes[((int)(x * 4) + 4 * (int)(f * 2)) % 8]
                ? Srgb(255, 200, 140) : Vector3.Zero), 12, 6),
        };

        // Concrete (tower, parking): 6 m × 3 m panels with 3 cm joints.
        _materials[BuildingMaterial.Concrete] = new ModelMaterial
        {
            Name = "airport-concrete", Roughness = 0.85f, Metallic = 0, DoubleSided = true,
            BaseColorTexture = Tex(Create(device, 256, 128, true, (x, f) =>
                Frac(x * 2) < 0.01 || f < 0.01 ? Srgb(110, 108, 104) : Srgb(165, 162, 155)), 6, 3),
        };

        _materials[BuildingMaterial.JetBridge] = new ModelMaterial
        {
            Name = "airport-jetbridge", BaseColor = new Vector4(0.55f, 0.56f, 0.58f, 1), Metallic = 0, Roughness = 0.45f, DoubleSided = true,
        };

        // Roofs are seen edge-on from the ground: smooth or metallic finishes mirror the bright horizon sky there
        // and draw a 1–2 px white line on every building, so all roofs are rough dielectrics (painted sheet,
        // membrane, gravel, tiles), and the façades are dielectric too (painted cladding and panels, not bare metal).
        ModelMaterial Roof(string name, int r, int g, int b, float roughness) => new()
        {
            Name = name, BaseColor = new Vector4(Srgb(r, g, b), 1), Roughness = roughness, Metallic = 0, DoubleSided = true,
        };
        _materials[BuildingMaterial.RoofLight] = Roof("airport-roof-light", 160, 160, 155, 0.85f);
        _materials[BuildingMaterial.RoofDark] = Roof("airport-roof-dark", 60, 60, 62, 0.8f);
        _materials[BuildingMaterial.RoofWhite] = Roof("airport-roof-white", 225, 225, 220, 0.85f);
        _materials[BuildingMaterial.RoofTerracotta] = Roof("airport-roof-terracotta", 160, 85, 60, 0.85f);
        _materials[BuildingMaterial.RoofGreen] = Roof("airport-roof-green", 80, 110, 80, 0.85f);
        _materials[BuildingMaterial.RoofBlue] = Roof("airport-roof-blue", 70, 90, 130, 0.8f);
        _materials[BuildingMaterial.RoofMetal] = Roof("airport-roof-metal", 185, 188, 192, 0.8f);
    }

    public ModelMaterial this[BuildingMaterial material] => _materials[material];

    private static double Frac(double x) => x - Math.Floor(x);

    /// <summary>Linear colour of an sRGB byte triple.</summary>
    private static Vector3 Srgb(int r, int g, int b) => new(Linear(r), Linear(g), Linear(b));

    private static float Linear(int c)
    {
        double x = c / 255.0;
        return (float)(x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4));
    }

    private static byte Encode(float linear, bool srgb)
    {
        double x = Math.Clamp(linear, 0, 1);
        if (srgb)
            x = x <= 0.0031308 ? x * 12.92 : 1.055 * Math.Pow(x, 1 / 2.4) - 0.055;
        return (byte)Math.Round(x * 255);
    }

    /// <summary>
    /// A repeating texture from a function of (x, f) ∈ [0, 1)² (f from the bottom of the tile up), 4× supersampled
    /// and mipmapped by box filtering in linear light. <paramref name="srgb"/>: the values are linear colours stored
    /// sRGB-encoded (base colour, emissive); otherwise data stored as is (metallic-roughness, normals).
    /// </summary>
    private Texture2D Create(GraphicsDevice device, int width, int height, bool srgb, Func<double, double, Vector3> texel)
    {
        var level = new Vector3[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var sum = Vector3.Zero;
                for (int sy = 0; sy < 2; sy++)
                {
                    for (int sx = 0; sx < 2; sx++)
                        sum += texel((x + 0.25 + 0.5 * sx) / width, 1 - (y + 0.25 + 0.5 * sy) / height);
                }
                level[y * width + x] = sum * 0.25f;
            }
        }
        var texture = new Texture2D(device, width, height, true, SurfaceFormat.Color);
        int w = width, h = height;
        for (int mip = 0; mip < texture.LevelCount; mip++)
        {
            var bytes = new Color[w * h];
            for (int i = 0; i < bytes.Length; i++)
            {
                var c = level[i];
                bytes[i] = new Color(Encode(c.X, srgb), Encode(c.Y, srgb), Encode(c.Z, srgb), (byte)255);
            }
            texture.SetData(mip, null, bytes, 0, bytes.Length);
            if (mip == texture.LevelCount - 1)
                break;
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var next = new Vector3[nw * nh];
            for (int y = 0; y < nh; y++)
            {
                for (int x = 0; x < nw; x++)
                {
                    int x0 = Math.Min(2 * x, w - 1), x1 = Math.Min(2 * x + 1, w - 1);
                    int y0 = Math.Min(2 * y, h - 1), y1 = Math.Min(2 * y + 1, h - 1);
                    next[y * nw + x] = (level[y0 * w + x0] + level[y0 * w + x1] + level[y1 * w + x0] + level[y1 * w + x1]) * 0.25f;
                }
            }
            level = next;
            w = nw;
            h = nh;
        }
        _textures.Add(texture);
        return texture;
    }

    public void Dispose()
    {
        foreach (var t in _textures)
            t.Dispose();
        _textures.Clear();
    }
}
