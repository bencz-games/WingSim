using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Xna.Framework.Graphics;
using StbTrueTypeSharp;

namespace WingSim.Engine.UI.Text;

/// <summary>
/// The UI's fonts as one signed-distance-field atlas: three text weights and an icon font, each in its own
/// channel of a single RGBA texture, so every piece of UI text and every icon is drawn from one texture
/// binding (one batch). SDF glyphs are rasterised once at <see cref="EmPixels"/> per em with stb_truetype's
/// exact curve distances and stay sharp from small labels to large titles at any display scaling (Green,
/// "Improved Alpha-Tested Magnification for Vector Textures and Special Effects", SIGGRAPH 2007).
/// </summary>
/// <remarks>
/// Generation runs in parallel over the glyphs (≈0.2 s); the result is cached in the user cache folder keyed by
/// a hash of the font files and the generator settings, so later launches only decompress it.
/// </remarks>
public sealed class SdfFontSet : IDisposable
{
    /// <summary>Atlas pixels per em.</summary>
    public const float EmPixels = 48;

    /// <summary>Distance-field spread on each side of the outline, atlas pixels.</summary>
    public const int Spread = 6;

    /// <summary>Atlas texels per unit of normalised distance: d_px = (sample − 0.5)·<see cref="DistanceRange"/>.</summary>
    public const float DistanceRange = 255f / PixelDistScale;

    private const float PixelDistScale = 128f / Spread;
    private const int AtlasWidth = 1024;
    private const int CacheVersion = 3;

    private readonly SdfFont[] _fonts;

    private SdfFontSet(Texture2D atlas, SdfFont[] fonts)
    {
        Atlas = atlas;
        _fonts = fonts;
    }

    /// <summary>RGBA atlas: R regular, G semibold, B bold, A icons.</summary>
    public Texture2D Atlas { get; }

    public SdfFont this[FontFace face] => _fonts[(int)face];

    /// <summary>Text code points: ASCII, Latin-1 and the typographic and aviation symbols the UI uses.</summary>
    private static int[] TextCharset()
    {
        var list = new List<int>();
        for (int c = 0x20; c <= 0x7E; c++) list.Add(c);
        for (int c = 0xA0; c <= 0xFF; c++) list.Add(c);
        list.AddRange([0x2009, 0x2013, 0x2014, 0x2018, 0x2019, 0x201C, 0x201D, 0x2022, 0x2026, 0x2032, 0x2033, 0x2039, 0x203A,
            0x20AC, 0x2122, 0x2190, 0x2191, 0x2192, 0x2193, 0x2212, 0x2248, 0x2264, 0x2265, 0x2713, 0x25B2, 0x25BC, 0x25CF]);
        return [.. list];
    }

    /// <summary>
    /// Loads (or generates and caches) the atlas from <c>Inter-Regular.ttf</c>, <c>Inter-SemiBold.ttf</c>,
    /// <c>Inter-Bold.ttf</c> and <c>MaterialIcons-Regular.ttf</c> under <paramref name="fontDirectory"/>
    /// (searched recursively), with the icon code points given.
    /// </summary>
    public static SdfFontSet Load(GraphicsDevice device, string fontDirectory, IReadOnlyCollection<int> iconCodepoints,
        string? cacheDirectory, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(iconCodepoints);
        string[] files =
        [
            Find(fontDirectory, "Inter-Regular.ttf"), Find(fontDirectory, "Inter-SemiBold.ttf"),
            Find(fontDirectory, "Inter-Bold.ttf"), Find(fontDirectory, "MaterialIcons-Regular.ttf"),
        ];
        var data = files.Select(File.ReadAllBytes).ToArray();
        var icons = iconCodepoints.Distinct().Order().ToArray();
        string key = CacheKey(data, icons);
        string? cachePath = cacheDirectory is null ? null : Path.Combine(cacheDirectory, $"ui-font-{key}.bin");

        Built? built = null;
        if (cachePath is not null && File.Exists(cachePath))
        {
            try
            {
                built = ReadCache(cachePath);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException)
            {
                log?.Invoke($"UI font cache '{cachePath}' unreadable ({ex.Message}); regenerating.");
            }
        }
        if (built is null)
        {
            var text = TextCharset();
            var faces = new FaceData[4];
            Parallel.For(0, 4, f => faces[f] = Rasterize(data[f], f == 3 ? icons : text, f == 3));
            built = Pack(faces);
            if (cachePath is not null)
            {
                try
                {
                    Directory.CreateDirectory(cacheDirectory!);
                    WriteCache(cachePath, built);
                }
                catch (IOException ex)
                {
                    log?.Invoke($"UI font cache not written: {ex.Message}");
                }
            }
        }

        var texture = new Texture2D(device, AtlasWidth, built.Height, false, SurfaceFormat.Color);
        texture.SetData(built.Pixels);
        var fonts = new SdfFont[4];
        for (int f = 0; f < 4; f++)
        {
            var m = built.Faces[f];
            fonts[f] = new SdfFont((FontFace)f, m.Ascent, m.Descent, m.LineGap, m.CapHeight, m.Glyphs, m.Kerning);
        }
        return new SdfFontSet(texture, fonts);
    }

    private static string Find(string directory, string name) =>
        Directory.EnumerateFiles(directory, name, SearchOption.AllDirectories).FirstOrDefault()
        ?? throw new FileNotFoundException($"UI font '{name}' not found under {directory}.");

    private static string CacheKey(byte[][] data, int[] icons)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var d in data)
            sha.AppendData(d);
        foreach (int i in icons)
            sha.AppendData(BitConverter.GetBytes(i));
        sha.AppendData(BitConverter.GetBytes(CacheVersion * 1000 + Spread * 10 + (int)EmPixels));
        return Convert.ToHexString(sha.GetHashAndReset())[..16].ToLowerInvariant();
    }

    // ---- Generation ---------------------------------------------------------------------------------------

    private sealed class FaceData
    {
        public float Ascent, Descent, LineGap, CapHeight;
        public List<(int Codepoint, float Advance, int XOff, int YOff, int W, int H, byte[]? Sdf)> Glyphs = [];
        public Dictionary<int, float> Kerning = [];
    }

    private sealed class FaceMetrics
    {
        public float Ascent, Descent, LineGap, CapHeight;
        public List<(int Codepoint, SdfGlyph Glyph)> Glyphs = [];
        public Dictionary<int, float> Kerning = [];
    }

    private sealed class Built
    {
        public int Height;
        public byte[] Pixels = [];
        public FaceMetrics[] Faces = [];
    }

    private static unsafe FaceData Rasterize(byte[] ttf, int[] codepoints, bool icons)
    {
        var info = StbTrueType.CreateFont(ttf, 0) ?? throw new InvalidDataException("Bad TrueType font.");
        float scale = StbTrueType.stbtt_ScaleForMappingEmToPixels(info, EmPixels);
        int ascent, descent, lineGap;
        StbTrueType.stbtt_GetFontVMetrics(info, &ascent, &descent, &lineGap);
        int x0, y0, x1, y1;
        float capHeight = StbTrueType.stbtt_GetCodepointBox(info, 'H', &x0, &y0, &x1, &y1) != 0 ? y1 * scale / EmPixels : 0.7f;
        var face = new FaceData
        {
            Ascent = ascent * scale / EmPixels,
            Descent = -descent * scale / EmPixels,
            LineGap = lineGap * scale / EmPixels,
            CapHeight = capHeight,
        };
        var present = codepoints.Where(cp => StbTrueType.stbtt_FindGlyphIndex(info, cp) != 0 || cp == ' ').ToArray();
        var results = new (int, float, int, int, int, int, byte[]?)[present.Length];
        // stb_truetype only reads the font data, so glyphs can be rasterised concurrently.
        Parallel.For(0, present.Length, i =>
        {
            int cp = present[i];
            int advance, lsb;
            StbTrueType.stbtt_GetCodepointHMetrics(info, cp, &advance, &lsb);
            int w, h, xo, yo;
            byte* sdf = StbTrueType.stbtt_GetCodepointSDF(info, scale, cp, Spread, 128, PixelDistScale, &w, &h, &xo, &yo);
            byte[]? pixels = null;
            if (sdf != null)
            {
                pixels = new byte[w * h];
                new ReadOnlySpan<byte>(sdf, w * h).CopyTo(pixels);
                StbTrueType.stbtt_FreeSDF(sdf, null);
            }
            else
            {
                w = h = xo = yo = 0;
            }
            results[i] = (cp, advance * scale / EmPixels, xo, yo, w, h, pixels);
        });
        face.Glyphs.AddRange(results);

        if (!icons)
        {
            // Kerning (kern table and GPOS pair adjustments) between every pair of the charset.
            var glyphIds = present.Select(cp => StbTrueType.stbtt_FindGlyphIndex(info, cp)).ToArray();
            for (int a = 0; a < present.Length; a++)
            {
                for (int b = 0; b < present.Length; b++)
                {
                    int k = StbTrueType.stbtt_GetGlyphKernAdvance(info, glyphIds[a], glyphIds[b]);
                    if (k != 0)
                        face.Kerning[(a << 16) | b] = k * scale / EmPixels;
                }
            }
        }
        return face;
    }

    /// <summary>Shelf-packs every face independently into its own channel of one atlas.</summary>
    private static Built Pack(FaceData[] faces)
    {
        var placements = new (int U, int V)[faces.Length][];
        int height = 0;
        for (int f = 0; f < faces.Length; f++)
        {
            var glyphs = faces[f].Glyphs;
            var order = Enumerable.Range(0, glyphs.Count).OrderByDescending(i => glyphs[i].H).ToArray();
            var place = new (int, int)[glyphs.Count];
            int x = 1, y = 1, shelf = 0;
            foreach (int i in order)
            {
                var g = glyphs[i];
                if (g.W == 0)
                    continue;
                if (x + g.W + 1 > AtlasWidth)
                {
                    x = 1;
                    y += shelf + 1;
                    shelf = 0;
                }
                place[i] = (x, y);
                x += g.W + 1;
                shelf = Math.Max(shelf, g.H);
            }
            placements[f] = place;
            height = Math.Max(height, y + shelf + 1);
        }
        height = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)height);

        var pixels = new byte[AtlasWidth * height * 4];
        var metrics = new FaceMetrics[faces.Length];
        for (int f = 0; f < faces.Length; f++)
        {
            var face = faces[f];
            var m = new FaceMetrics { Ascent = face.Ascent, Descent = face.Descent, LineGap = face.LineGap, CapHeight = face.CapHeight, Kerning = face.Kerning };
            for (int i = 0; i < face.Glyphs.Count; i++)
            {
                var g = face.Glyphs[i];
                var (u, v) = placements[f][i];
                if (g.Sdf is { } sdf)
                {
                    for (int row = 0; row < g.H; row++)
                    {
                        int dst = ((v + row) * AtlasWidth + u) * 4 + f;
                        for (int col = 0; col < g.W; col++)
                            pixels[dst + col * 4] = sdf[row * g.W + col];
                    }
                }
                m.Glyphs.Add((g.Codepoint, new SdfGlyph(g.Advance,
                    g.XOff / EmPixels, g.YOff / EmPixels, (g.XOff + g.W) / EmPixels, (g.YOff + g.H) / EmPixels,
                    (short)u, (short)v, (short)g.W, (short)g.H)));
            }
            metrics[f] = m;
        }
        return new Built { Height = height, Pixels = pixels, Faces = metrics };
    }

    // ---- Cache --------------------------------------------------------------------------------------------

    private static void WriteCache(string path, Built b)
    {
        string temp = path + ".tmp";
        using (var file = File.Create(temp))
        using (var zip = new DeflateStream(file, CompressionLevel.Fastest))
        using (var w = new BinaryWriter(zip))
        {
            w.Write(CacheVersion);
            w.Write(b.Height);
            w.Write(b.Pixels);
            foreach (var f in b.Faces)
            {
                w.Write(f.Ascent); w.Write(f.Descent); w.Write(f.LineGap); w.Write(f.CapHeight);
                w.Write(f.Glyphs.Count);
                foreach (var (cp, g) in f.Glyphs)
                {
                    w.Write(cp); w.Write(g.Advance); w.Write(g.X0); w.Write(g.Y0); w.Write(g.X1); w.Write(g.Y1);
                    w.Write(g.U); w.Write(g.V); w.Write(g.W); w.Write(g.H);
                }
                w.Write(f.Kerning.Count);
                foreach (var (k, v) in f.Kerning)
                {
                    w.Write(k);
                    w.Write(v);
                }
            }
        }
        File.Move(temp, path, overwrite: true);
    }

    private static Built ReadCache(string path)
    {
        using var file = File.OpenRead(path);
        using var zip = new DeflateStream(file, CompressionMode.Decompress);
        using var r = new BinaryReader(zip);
        if (r.ReadInt32() != CacheVersion)
            throw new InvalidDataException("version");
        var b = new Built { Height = r.ReadInt32() };
        b.Pixels = r.ReadBytes(AtlasWidth * b.Height * 4);
        if (b.Pixels.Length != AtlasWidth * b.Height * 4)
            throw new InvalidDataException("truncated");
        b.Faces = new FaceMetrics[4];
        for (int f = 0; f < 4; f++)
        {
            var m = new FaceMetrics { Ascent = r.ReadSingle(), Descent = r.ReadSingle(), LineGap = r.ReadSingle(), CapHeight = r.ReadSingle() };
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                int cp = r.ReadInt32();
                m.Glyphs.Add((cp, new SdfGlyph(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(),
                    r.ReadInt16(), r.ReadInt16(), r.ReadInt16(), r.ReadInt16())));
            }
            int k = r.ReadInt32();
            for (int i = 0; i < k; i++)
                m.Kerning[r.ReadInt32()] = r.ReadSingle();
            b.Faces[f] = m;
        }
        return b;
    }

    public void Dispose() => Atlas.Dispose();
}
