using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StbImageSharp;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Ocean;
using WingSim.World.Terrain;
using WingSim.World.Terrain.Layers;

namespace WingSim.Engine.Graphics.Terrain;

/// <summary>
/// The W2 layers of the globe terrain on the GPU (docs/WORLD_DATA.md §8): satellite imagery (BC1, 1024² with
/// mips), the surface layer (RGBA8 512² with mips: water distance, land class, sea, night lights), the packed
/// detail textures for close range and the animated ocean waves; and the per-frame water, light and material
/// parameters in the palette texture.
/// <para>
/// Streaming: <see cref="BindTile"/> asks for the tile's own layers and binds the finest ancestor already on the
/// GPU meanwhile (uv scaled in the vertex shader), so a tile is never without imagery once any ancestor has
/// some. A worker thread decodes JPEG and compresses BC1 (≈ 30 ms a tile); the main thread uploads within a
/// byte budget per frame and evicts the least recently used textures beyond the caps, recycling them. Files
/// that do not exist are remembered, so the lookup walks straight to what exists. Nothing on the per-frame
/// path allocates once the tiles in view are resident.
/// </para>
/// </summary>
public sealed class TerrainLayerTextures : ITerrainMaterialLayers, IDisposable
{
    private enum Kind { Imagery, Surface }

    private sealed class Entry
    {
        public Texture2D? Texture;
        public long LastUsed;
        public float TexelMetres;
        public float Flags;     // surface: 1 has water, 2 has lights
        public int Size;        // texels per side
    }

    private sealed class Prepared
    {
        public TileId Id;
        public int Size;
        public Kind Kind;
        public byte[][] Levels = [];
        public float Flags;
    }

    /// <summary>Luminance of the ground per unit of VIIRS day/night-band radiance, cd m⁻² per nW cm⁻² sr⁻¹ (<see cref="NightLightField.LuminancePerRadiance"/>).</summary>
    public const double NightLightLuminance = NightLightField.LuminancePerRadiance;

    /// <summary>Spacing of the night lamp points seen from a distance, m (one street lamp every ~25 m).</summary>
    public const float LampCellMetres = 25f;

    private readonly GraphicsDevice _device;
    private readonly string _dataDirectory;
    private readonly bool _dxt;
    private readonly Dictionary<TileId, Entry>[] _resident = [new(), new()];
    private readonly HashSet<TileId>[] _absent = [new(), new()];
    private readonly HashSet<TileId>[] _queued = [new(), new()];
    private readonly PriorityQueue<(TileId Id, Kind Kind), double> _jobs = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<Prepared> _prepared = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<(TileId, Kind)> _missing = new();
    private readonly Queue<Prepared> _uploads = new();
    // Textures to reuse: imagery, 512² surface, 1024² surface (level 11, SurfaceTile.FineSize).
    private readonly Stack<Texture2D>[] _free = [new(), new(), new()];
    private readonly Stack<Entry> _freeEntries = new();
    private readonly List<(TileId Id, long LastUsed)> _evictScratch = [];
    private readonly object _jobLock = new();
    private readonly Thread[] _workers;
    private readonly Texture2D _dryLand, _detailGrass, _detailSoil;
    private readonly OceanWaves _waves;
    private readonly EffectParameter?[] _parameters = new EffectParameter?[8];
    private Effect? _boundEffect;
    private EffectParameter? _frameParameter;
    private volatile bool _stop;
    private long _frame;
    private int _uploadBytes;

    /// <param name="device">Graphics device.</param>
    /// <param name="dataDirectory">World data directory (<c>imagery/</c> and <c>surface/</c>).</param>
    /// <param name="loadGroundTexture">Loads Content/Textures/Ground/&lt;name&gt; (the R3 photo textures packed into detail maps).</param>
    /// <param name="oceanEffect">Compiled OceanWaves.fx (GPU wave synthesis).</param>
    public TerrainLayerTextures(GraphicsDevice device, string dataDirectory, Func<string, Texture2D> loadGroundTexture, Effect oceanEffect)
    {
        ArgumentNullException.ThrowIfNull(loadGroundTexture);
        _device = device;
        _dataDirectory = dataDirectory;
        _dxt = SupportsDxt(device);
        _dryLand = new Texture2D(device, 1, 1, false, SurfaceFormat.Color);
        _dryLand.SetData([new Color(0, 0, 0, 0)]);
        (_detailGrass, _detailSoil) = DetailTextures.Create(device, loadGroundTexture);
        _waves = new OceanWaves(device, oceanEffect);
        _workers = new Thread[2];
        for (int i = 0; i < _workers.Length; i++)
        {
            _workers[i] = new Thread(WorkerLoop) { IsBackground = true, Name = $"Terrain layers {i}", Priority = ThreadPriority.BelowNormal };
            _workers[i].Start();
        }
    }

    /// <summary>Diagnostics (failed tiles).</summary>
    public Action<string>? Log { get; set; }

    /// <summary>Resident imagery tiles per level and the wave field state (diagnostics).</summary>
    public string ResidentLevels()
    {
        string waves = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"; waves: wind {_waves.Wind:0.0} m/s, rms slope {Math.Sqrt(_waves.SlopeVariance):0.000}");
        var counts = new int[TileId.MaxLevel + 1];
        foreach (var id in _resident[0].Keys)
            counts[id.Level]++;
        return string.Join(' ', counts.Select((c, l) => c > 0 ? $"L{l}:{c}" : "").Where(x => x.Length > 0)) + waves;
    }

    /// <summary>True when imagery is uploaded as BC1 (S3TC available), false for RGBA8.</summary>
    public bool CompressedImagery => _dxt;

    /// <summary>Resident GPU textures (imagery, surface) and their caps.</summary>
    public int ImageryCount => _resident[0].Count;
    public int SurfaceCount => _resident[1].Count;
    public int MaxImagery { get; set; } = 192;
    public int MaxSurface { get; set; } = 160;

    /// <summary>Bytes uploaded per frame at most.</summary>
    public int UploadBudgetBytes { get; set; } = 3 << 20;

    /// <summary>True when nothing is queued, decoding or waiting for upload.</summary>
    public bool Idle
    {
        get
        {
            lock (_jobLock)
            {
                if (_jobs.Count > 0 || _queued[0].Count > 0 || _queued[1].Count > 0)
                    return false;
            }
            return _prepared.IsEmpty && _uploads.Count == 0;
        }
    }

    /// <summary>Debug view of the layered shader: 0 off, 1 water/sea/surface, 2 land class, 3 shore distance, 4 imagery albedo, 5 wave slopes, 6 wave uv.</summary>
    /// <summary>
    /// The street lights are on (civil twilight and night): the terrain draws with its night shader variant, which
    /// carries the lamp code; the day variant leaves it out to keep the register count (and the cost) down.
    /// </summary>
    public bool StreetLightsOn { get; private set; }

    public int DebugView { get; set; } = int.TryParse(System.Environment.GetEnvironmentVariable("WINGSIM_LAYER_DEBUG"), out int v) ? v : 0;

    /// <summary>Surface wind at 10 m, m/s, towards east and north (set by the game from the weather each frame).</summary>
    public Vector2 Wind { get; set; } = new(3, 4);

    /// <summary>Camera latitude, degrees (wave patch size and nothing else).</summary>
    public double Latitude { get; set; }

    /// <summary>Time for the water animation, s.</summary>
    public double Time { get; set; }

    /// <summary>GPU bytes resident (approximate).</summary>
    public long GpuBytes
    {
        get
        {
            long bytes = _resident[0].Count * (long)(_dxt ? 699_064 : 5_592_404);
            foreach (var entry in _resident[1].Values)
                bytes += entry.Size * (long)entry.Size * 16 / 3;   // RGBA8 with mips
            return bytes;
        }
    }

    public void BeginFrame(RenderContext context, Span<Vector4> parameters)
    {
        ArgumentNullException.ThrowIfNull(context);
        _frame++;
        // Arrivals from the workers.
        while (_missing.TryDequeue(out var miss))
        {
            _absent[(int)miss.Item2].Add(miss.Item1);
            lock (_jobLock)
                _queued[(int)miss.Item2].Remove(miss.Item1);
        }
        while (_prepared.TryDequeue(out var p))
            _uploads.Enqueue(p);
        _uploadBytes = 0;
        while (_uploads.Count > 0 && _uploadBytes < UploadBudgetBytes)
            Upload(_uploads.Dequeue());
        Evict(Kind.Imagery, MaxImagery);
        Evict(Kind.Surface, MaxSurface);

        WriteParameters(context, parameters);
        var wind = Wind;
        double speed = wind.Length();
        // Render space: x east, z south; the wind blows towards (east, north) → (x, −z).
        _waves.Update(Time, speed, speed > 1e-3 ? wind.X / speed : 1, speed > 1e-3 ? -wind.Y / speed : 0, Latitude);
    }

    public void BeginPass(Effect effect, RenderContext context)
    {
        ArgumentNullException.ThrowIfNull(effect);
        if (!ReferenceEquals(effect, _boundEffect))
        {
            _boundEffect = effect;
            var p = effect.Parameters;
            _parameters[0] = p["ImageryTexture"];
            _parameters[1] = p["SurfaceTexture"];
            _parameters[2] = p["ImageryTransform"];
            _parameters[3] = p["SurfaceTransform"];
            _parameters[4] = p["DetailGrassTexture"];
            _parameters[5] = p["DetailSoilTexture"];
            _parameters[6] = p["WaveTexture"];
            _parameters[7] = p["LayerInfo"];
            _frameParameter = p["LayerFrame"];
        }
        _parameters[4]?.SetValue(_detailGrass);
        _parameters[5]?.SetValue(_detailSoil);
        _parameters[6]?.SetValue(_waves.Texture);
        // Values that change every frame go to the vertex shader (an effect parameter costs nothing), not into the
        // palette: a texture re-uploaded every frame costs a staged copy on the graphics queue (FECHA 6.1).
        _frameParameter?.SetValue(new Vector4((float)(Time % 3600.0), 0, 0, 0));
    }

    public bool BindTile(Effect effect, TileId tile)
    {
        var imagery = Find(Kind.Imagery, tile, out var imageryId);
        var surface = Find(Kind.Surface, tile, out var surfaceId);
        if (imagery is null)
            return false;
        var (s, u, v) = TerrainLayers.UvToAncestor(tile, imageryId);
        _parameters[0]?.SetValue(imagery.Texture);
        _parameters[2]?.SetValue(new Vector4(s, u, v, 1));
        float flags = 0, surfaceTexel = 1e4f;
        if (surface is not null)
        {
            (s, u, v) = TerrainLayers.UvToAncestor(tile, surfaceId);
            _parameters[1]?.SetValue(surface.Texture);
            _parameters[3]?.SetValue(new Vector4(s, u, v, surface.Size));   // w: texels per side (512, 1024 at level 11)
            flags = surface.Flags;
            surfaceTexel = surface.TexelMetres;
        }
        else
        {
            _parameters[1]?.SetValue(_dryLand);
            _parameters[3]?.SetValue(new Vector4(1, 0, 0, SurfaceTile.DefaultSize));
        }
        // Texel sizes for anti-aliasing (shoreline, detail fade); flags: has water, has lights.
        _parameters[7]?.SetValue(new Vector4(imagery.TexelMetres, surfaceTexel, (flags % 2) >= 1 ? 1 : 0, flags >= 2 ? 1 : 0));
        return true;
    }

    /// <summary>
    /// The finest resident layer at or above <paramref name="tile"/>, asking for the tile's own (and for the levels in
    /// between, coarse first) when missing.
    /// </summary>
    private Entry? Find(Kind kind, TileId tile, out TileId found)
    {
        var resident = _resident[(int)kind];
        var absent = _absent[(int)kind];
        found = tile;
        for (var id = tile; id.Level >= 0; id = id.Parent)
        {
            if (resident.TryGetValue(id, out var entry))
            {
                entry.LastUsed = _frame;
                found = id;
                // Wanted finer levels below the one found.
                for (var want = tile; want.Level > id.Level; want = want.Parent)
                {
                    if (!absent.Contains(want))
                        Request(kind, want);
                }
                return entry;
            }
            if (id.Level == 0)
                break;
        }
        for (var want = tile; ; want = want.Parent)
        {
            if (!absent.Contains(want))
                Request(kind, want);
            if (want.Level == 0)
                break;
        }
        return null;
    }

    private void Request(Kind kind, TileId id)
    {
        lock (_jobLock)
        {
            if (!_queued[(int)kind].Add(id))
                return;
            _jobs.Enqueue((id, kind), id.Level + (kind == Kind.Surface ? 0.5 : 0));
            Monitor.Pulse(_jobLock);
        }
    }

    private void Upload(Prepared p)
    {
        var resident = _resident[(int)p.Kind];
        int size = p.Kind == Kind.Imagery ? TerrainLayers.ImagerySize : p.Size;
        var format = p.Kind == Kind.Surface ? SurfaceFormat.Color : _dxt ? SurfaceFormat.Dxt1 : SurfaceFormat.Color;
        var pool = _free[Pool(p.Kind, size)];
        var texture = pool.Count > 0 ? pool.Pop() : new Texture2D(_device, size, size, true, format);
        int levels = Math.Min(texture.LevelCount, p.Levels.Length);
        for (int l = 0; l < levels; l++)
        {
            texture.SetData(l, null, p.Levels[l], 0, p.Levels[l].Length);
            _uploadBytes += p.Levels[l].Length;
        }
        if (!resident.TryGetValue(p.Id, out var entry))
        {
            entry = _freeEntries.Count > 0 ? _freeEntries.Pop() : new Entry();
            resident.Add(p.Id, entry);
        }
        else if (entry.Texture is { } old)
        {
            _free[Pool(p.Kind, old.Width)].Push(old);
        }
        entry.Texture = texture;
        entry.LastUsed = _frame;
        entry.TexelMetres = (float)(p.Id.Span / size * TileId.MetresPerDegree);
        entry.Size = size;
        entry.Flags = p.Flags;
        lock (_jobLock)
            _queued[(int)p.Kind].Remove(p.Id);
    }

    private static int Pool(Kind kind, int size) => kind == Kind.Imagery ? 0 : size == SurfaceTile.FineSize ? 2 : 1;

    private void Evict(Kind kind, int cap)
    {
        var resident = _resident[(int)kind];
        if (resident.Count <= cap)
            return;
        _evictScratch.Clear();
        foreach (var (id, entry) in resident)
        {
            if (entry.LastUsed < _frame - 2 && id.Level > 4)
                _evictScratch.Add((id, entry.LastUsed));
        }
        _evictScratch.Sort(static (a, b) => a.LastUsed.CompareTo(b.LastUsed));
        int excess = resident.Count - cap * 9 / 10;
        for (int k = 0; k < _evictScratch.Count && k < excess; k++)
        {
            var id = _evictScratch[k].Id;
            var entry = resident[id];
            if (entry.Texture is { } texture)
                _free[Pool(kind, texture.Width)].Push(texture);
            entry.Texture = null;
            resident.Remove(id);
            _freeEntries.Push(entry);
        }
    }

    private void WorkerLoop()
    {
        while (!_stop)
        {
            (TileId Id, Kind Kind) job;
            lock (_jobLock)
            {
                if (!_jobs.TryDequeue(out job, out _))
                {
                    Monitor.Wait(_jobLock, 50);
                    continue;
                }
            }
            Prepared? prepared = null;
            try
            {
                prepared = job.Kind == Kind.Imagery ? PrepareImagery(job.Id) : PrepareSurface(job.Id);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                Log?.Invoke($"Terrain layers: {job.Kind} {job.Id} failed: {e.Message}");
                prepared = null;
            }
            if (prepared is null)
                _missing.Enqueue(job);
            else
                _prepared.Enqueue(prepared);
        }
    }

    private Prepared? PrepareImagery(TileId id)
    {
        string path = TerrainLayers.ImageryPath(_dataDirectory, id);
        if (!File.Exists(path))
            return null;
        var image = ImageResult.FromMemory(File.ReadAllBytes(path), ColorComponents.RedGreenBlueAlpha);
        if (image.Width != TerrainLayers.ImagerySize || image.Height != TerrainLayers.ImagerySize)
            throw new InvalidDataException($"Imagery tile {id} is {image.Width}×{image.Height}.");
        int levels = TextureCompression.MipCount(image.Width);
        var output = new byte[levels][];
        var rgba = image.Data;
        int size = image.Width;
        for (int l = 0; l < levels; l++)
        {
            output[l] = _dxt ? TextureCompression.CompressBc1(rgba, size) : rgba;
            if (size > 1)
            {
                rgba = TextureCompression.Downsample(rgba, size);
                size /= 2;
            }
        }
        return new Prepared { Id = id, Kind = Kind.Imagery, Levels = output };
    }

    private Prepared? PrepareSurface(TileId id)
    {
        string path = TerrainLayers.SurfacePath(_dataDirectory, id);
        if (!File.Exists(path))
            return null;
        var tile = SurfaceTileCodec.Decode(File.ReadAllBytes(path));
        int levels = TextureCompression.MipCount(tile.Size);
        var output = new byte[levels][];
        var rgba = tile.Rgba;
        int size = tile.Size;
        for (int l = 0; l < levels; l++)
        {
            output[l] = rgba;
            if (size > 1)
            {
                rgba = DownsampleSurface(rgba, size, l == 0);
                size /= 2;
            }
        }
        return new Prepared { Id = id, Kind = Kind.Surface, Levels = output, Size = tile.Size, Flags = (tile.HasWater ? 1 : 0) + (tile.HasLights ? 2 : 0) };
    }

    /// <summary>
    /// Surface mips: the shore and street distances are averaged; the class (with its sea flag) is the top-left
    /// texel (it is read at texel centres of level 0 only); the lights are averaged as radiance, not as their
    /// logarithmic code, so a distant city keeps its mean brightness. Level 0 of a tile with streets stores the
    /// radiance of the road surface (<see cref="SurfaceTile.RoadCoverage"/>): the first mip turns it into the area
    /// mean (<paramref name="fromStreetSurface"/>), the ones after average means.
    /// </summary>
    public static byte[] DownsampleSurface(byte[] rgba, int size, bool fromStreetSurface)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        int half = size / 2;
        var output = new byte[half * half * 4];
        for (int j = 0; j < half; j++)
        {
            for (int i = 0; i < half; i++)
            {
                int a = ((2 * j) * size + 2 * i) * 4, b = a + 4, c = a + size * 4, d = c + 4;
                int o = (j * half + i) * 4;
                output[o] = (byte)((rgba[a] + rgba[b] + rgba[c] + rgba[d] + 2) >> 2);
                output[o + 1] = rgba[a + 1];
                output[o + 2] = (byte)((rgba[a + 2] + rgba[b + 2] + rgba[c + 2] + rgba[d + 2] + 2) >> 2);
                double light = 0;
                foreach (int t in (ReadOnlySpan<int>)[a, b, c, d])
                    light += SurfaceTile.DecodeLight(rgba[t + 3]) * (fromStreetSurface ? SurfaceTile.RoadCoverage(rgba[t + 2]) : 1.0);
                output[o + 3] = SurfaceTile.EncodeLight(light / 4);
            }
        }
        return output;
    }

    /// <summary>
    /// Palette texels from <see cref="ITerrainMaterialLayers.FirstParameter"/> (<paramref name="p"/> starts there; layout mirrored in TerrainLayers.fxh):
    /// water and wind, the slope statistics, pattern scales, night lights, water optics and the land-class materials.
    /// </summary>
    private void WriteParameters(RenderContext context, Span<Vector4> p)
    {
        const int b = 0; // the span starts at ITerrainMaterialLayers.FirstParameter
        var wind = Wind;
        double u = wind.Length();
        double omega0 = OceanSpectrum.Omega0(u);
        // x = β (ω0² / (g k))²: the shader needs ω0⁴ β / g² as one number (∞ in calm air → no resolved waves).
        double xCoefficient = double.IsInfinity(omega0) ? 1e30 : OceanSpectrum.Beta * Math.Pow(omega0, 4) / (OceanSpectrum.Gravity * OceanSpectrum.Gravity);
        double dirX = u > 1e-3 ? wind.X / u : 1, dirZ = u > 1e-3 ? -wind.Y / u : 0;
        p[b + 0] = new Vector4((float)dirX, (float)dirZ, (float)u, 0);
        p[b + 1] = new Vector4((float)OceanSpectrum.CoxMunkSlopeVariance(u), (float)OceanSpectrum.InlandSlopeVariance(u),
            (float)Math.Min(xCoefficient, 1e30), (float)OceanSpectrum.WhitecapCoverage(u));
        p[b + 2] = new Vector4(1f / 2048, 1f / 1024,
            (float)_waves.NyquistB, (float)(OceanSpectrum.Alpha / 4));
        // Street lights come on through civil twilight (the same curve as the skyglow sources of NightLightField).
        float sunElevation = MathF.Asin(Math.Clamp(context.SunDirection.Y, -1f, 1f)) * 180 / MathF.PI;
        float night = MathF.Round((float)NightLightField.LightsOn(sunElevation) * 64) / 64; // steps: the palette re-uploads only on change
        StreetLightsOn = night > 0;
        p[b + 3] = new Vector4((float)NightLightLuminance * night, night, DebugView,
            (float)(1 / Math.Max(0.05, Math.Cos(Math.Round(Latitude, 1) * Math.PI / 180)))); // Mercator m per ground m; latitude in 0.1° steps (the palette re-uploads only on change)
        // Water optics (linear): water-leaving reflectance of deep clear ocean (π·R_rs at 665/560/490 nm),
        // diffuse attenuation K_d of Jerlov type I–II water (1/m), sand seabed albedo.
        p[b + 4] = new Vector4(0.0012f, 0.0065f, 0.018f, 0.30f);
        p[b + 5] = new Vector4(0.42f, 0.070f, 0.030f, 0);
        // Near field (TerrainLayeredPS.fxh): within 6–20 imagery texels of the camera the imagery fades to its
        // low-frequency tint (the imagery 8 texels wide); aerodrome grass takes over where a texel spans more than
        // 1–3 pixels (pixel/texel 0.3–1). Rec.709 luminance; grass dryness offset.
        p[b + 6] = new Vector4(6f, 20f, 0.3f, 8f / TerrainLayers.ImagerySize);
        p[b + 7] = new Vector4(0.2126f, 0.7152f, 0.0722f, 1.2f);
        // Night lamps (TerrainLayeredPS.fxh): high-pressure sodium ~2000 K (xy 0.52, 0.42) and 4000 K LED (xy 0.380,
        // 0.377), unit luminance in linear Rec.709; one lamp per 25 m cell (larger cells for larger pixels) carrying
        // the cell's light; lamp points from 2–5 m pixels on, the area mean beyond 150–300 m pixels.
        p[b + 20] = new Vector4(2.40f, 0.68f, 0.02f, LampCellMetres);
        p[b + 21] = new Vector4(1.414f, 0.924f, 0.533f, LampCellMetres * LampCellMetres);
        p[b + 22] = new Vector4(2f, 5f, 150f, 300f);
        // LED share by district = saturate(noise · 2 − 0.8) (about a third LED, two thirds sodium: São Paulo's mix in
        // the composite's years), and the lamp pool: 6 m radius, π·6² m².
        p[b + 23] = new Vector4(2f, 0.8f, 6f, MathF.PI * 36f);
        // Aerodrome grounds: feathered over 80 m; the mown-grass material for pixels under 1 m, gone by 2 m (the
        // imagery beyond); the pavement guard within 30 m of the pavement edge.
        p[b + 24] = new Vector4(1f / 80f, 1f, 2f, 30f);
        // Land classes: roughness, detail kind (0 grass, 1 soil, 2 canopy, 3 none), detail strength, macro variation.
        for (int c = 0; c < LandClasses.Count; c++)
            p[b + 8 + c] = ClassMaterial((LandClass)c);
    }

    private static Vector4 ClassMaterial(LandClass c) => c switch
    {
        LandClass.Tree => new Vector4(0.95f, 2, 0.0f, 0.18f),
        LandClass.Shrub => new Vector4(0.92f, 0, 0.6f, 0.12f),
        LandClass.Grass => new Vector4(0.90f, 0, 0.9f, 0.10f),
        LandClass.Crop => new Vector4(0.90f, 1, 0.8f, 0.12f),
        LandClass.BuiltUp => new Vector4(0.75f, 1, 0.4f, 0.20f),
        LandClass.Bare => new Vector4(0.88f, 1, 0.9f, 0.10f),
        LandClass.SnowIce => new Vector4(0.45f, 3, 0.0f, 0.04f),
        LandClass.Water => new Vector4(0.08f, 3, 0.0f, 0.0f),
        LandClass.Wetland => new Vector4(0.35f, 0, 0.6f, 0.10f),
        LandClass.Mangrove => new Vector4(0.80f, 2, 0.0f, 0.12f),
        LandClass.Moss => new Vector4(0.90f, 1, 0.7f, 0.08f),
        _ => new Vector4(0.90f, 0, 0.7f, 0.10f),
    };

    private static bool SupportsDxt(GraphicsDevice device)
    {
        try
        {
            using var probe = new Texture2D(device, 4, 4, false, SurfaceFormat.Dxt1);
            probe.SetData(new byte[8]);
            return true;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _stop = true;
        lock (_jobLock)
            Monitor.PulseAll(_jobLock);
        foreach (var worker in _workers)
            worker.Join(TimeSpan.FromSeconds(2));
        foreach (var resident in _resident)
        {
            foreach (var entry in resident.Values)
                entry.Texture?.Dispose();
            resident.Clear();
        }
        foreach (var stack in _free)
        {
            while (stack.Count > 0)
                stack.Pop().Dispose();
        }
        _dryLand.Dispose();
        _detailGrass.Dispose();
        _detailSoil.Dispose();
        _waves.Dispose();
    }
}
