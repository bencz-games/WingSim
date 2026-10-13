using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.Engine.UI.Rendering;
using WingSim.Game.Menus;

namespace WingSim.Game;

/// <summary>
/// Aircraft thumbnails for the menus: the package's image or a cached capture, packed into one atlas so the aircraft
/// list draws every thumbnail without breaking the UI batch; an aircraft with neither gets a capture of the live
/// preview, cached for the next start. GPU work (file loads, the read-back of a capture) only happens at the frame's
/// work point (<see cref="ProcessPending"/>), never while the UI draws.
/// </summary>
public sealed class ThumbnailService(GraphicsDevice device, IReadOnlyList<AircraftEntry> aircraft, string cacheDirectory) : IDisposable
{
    /// <summary>Thumbnail slot size in the image atlas, pixels (16:9).</summary>
    private const int ThumbWidth = 384, ThumbHeight = 216, ThumbColumns = 5, ThumbRows = 5;

    private readonly Dictionary<string, Rectangle?> _thumbnails = new(StringComparer.Ordinal);
    private readonly HashSet<string> _thumbnailLoads = new(StringComparer.Ordinal);
    private (string Id, Rectangle Crop)? _thumbnailReadback;
    private string? _thumbnailPending;
    private float _thumbnailDelay;
    private Texture2D? _thumbAtlas;
    private int _thumbSlotsUsed;

    /// <summary>A capture's read-back waits for the next work point (<see cref="ProcessPending"/>).</summary>
    public bool ReadbackPending => _thumbnailReadback is not null;

    private string ThumbnailCachePath(string id) => Path.Combine(cacheDirectory, "thumbnails", id + ".png");

    /// <summary>
    /// The thumbnail of an aircraft, or null while it is not in the atlas yet. Called while the UI draws, so it
    /// never touches the GPU: a miss is queued and loaded at the frame's GPU work point (<see cref="ProcessPending"/>).
    /// </summary>
    public UiImage? Find(string aircraftId)
    {
        if (_thumbnails.TryGetValue(aircraftId, out var slot))
            return slot is { } s ? new UiImage(_thumbAtlas!, s) : null;
        _thumbnailLoads.Add(aircraftId);
        return null;
    }

    /// <summary>Loads a thumbnail file into the atlas (main thread, outside any pass).</summary>
    public void Load(string aircraftId)
    {
        Rectangle? found = null;
        var entry = AircraftCatalog.Find(aircraft, aircraftId);
        foreach (var path in new[] { entry?.ThumbnailPath, ThumbnailCachePath(aircraftId) })
        {
            if (path is null || !File.Exists(path))
                continue;
            try
            {
                using var file = Texture2D.FromFile(device, path);
                var data = new Color[file.Width * file.Height];
                file.GetData(data);
                found = PutThumbnail(data, file.Width, file.Height);
                break;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
            {
                Console.WriteLine($"Thumbnail '{path}' unreadable: {ex.Message}");
            }
        }
        _thumbnails[aircraftId] = found;
    }

    /// <summary>
    /// Thumbnail GPU work at the frame's work point (Update, before any drawing): queued loads and the read-back of
    /// a preview capture requested by the last frame from <paramref name="scene"/> (needed only when
    /// <see cref="ReadbackPending"/>).
    /// </summary>
    public void ProcessPending(RenderTarget2D? scene)
    {
        if (_thumbnailLoads.Count > 0)
        {
            foreach (string pending in _thumbnailLoads)
                Load(pending);
            _thumbnailLoads.Clear();
        }
        if (_thumbnailReadback is not { } request || scene is null)
            return;
        _thumbnailReadback = null;
        var (id, crop) = request;
        var data = new Color[crop.Width * crop.Height];
        scene.GetData(0, crop, data, 0, data.Length);
        if (PutThumbnail(data, crop.Width, crop.Height) is not { } rect)
            return;
        _thumbnails[id] = rect;
        try
        {
            var slot = new Color[rect.Width * rect.Height];
            _thumbAtlas!.GetData(0, rect, slot, 0, slot.Length);
            using var texture = new Texture2D(device, rect.Width, rect.Height);
            texture.SetData(slot);
            string path = ThumbnailCachePath(id);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream = File.Create(path);
            texture.SaveAsPng(stream, rect.Width, rect.Height);
        }
        catch (IOException ex)
        {
            Console.WriteLine($"Thumbnail not cached: {ex.Message}");
        }
    }

    /// <summary>
    /// Copies an image into the next atlas slot, scaled to cover the 16:9 slot (box filter when shrinking).
    /// One atlas means the aircraft list draws every thumbnail without breaking the UI batch.
    /// </summary>
    private Rectangle? PutThumbnail(Color[] source, int sw, int sh)
    {
        if (_thumbSlotsUsed >= ThumbColumns * ThumbRows)
            return null;
        _thumbAtlas ??= new Texture2D(device, ThumbWidth * ThumbColumns, ThumbHeight * ThumbRows, false, SurfaceFormat.Color);
        int slot = _thumbSlotsUsed++;
        var rect = new Rectangle(slot % ThumbColumns * ThumbWidth, slot / ThumbColumns * ThumbHeight, ThumbWidth, ThumbHeight);
        // Cover: the source region with the slot's aspect ratio, centred.
        double aspect = ThumbWidth / (double)ThumbHeight;
        double cw = Math.Min(sw, sh * aspect);
        double cx = (sw - cw) * 0.5, cy = (sh - cw / aspect) * 0.5;
        double step = cw / ThumbWidth;
        int taps = Math.Max(1, (int)Math.Ceiling(step));
        var pixels = new Color[ThumbWidth * ThumbHeight];
        for (int j = 0; j < ThumbHeight; j++)
        {
            for (int i = 0; i < ThumbWidth; i++)
            {
                int r = 0, g = 0, b = 0, n = 0;
                for (int v = 0; v < taps; v++)
                {
                    int y = Math.Clamp((int)(cy + (j + (v + 0.5) / taps) * step), 0, sh - 1);
                    for (int u = 0; u < taps; u++)
                    {
                        int x = Math.Clamp((int)(cx + (i + (u + 0.5) / taps) * step), 0, sw - 1);
                        var c = source[y * sw + x];
                        r += c.R;
                        g += c.G;
                        b += c.B;
                        n++;
                    }
                }
                pixels[j * ThumbWidth + i] = new Color(r / n, g / n, b / n);
            }
        }
        _thumbAtlas.SetData(0, rect, pixels, 0, pixels.Length);
        return rect;
    }

    /// <summary>Asks for a capture of the preview of <paramref name="aircraftId"/> when it has neither a package nor a cached thumbnail.</summary>
    public void Request(string aircraftId)
    {
        if (!_thumbnails.ContainsKey(aircraftId))
            Load(aircraftId);
        if (_thumbnails[aircraftId] is not null)
            return;
        _thumbnailPending = aircraftId;
        _thumbnailDelay = 3f; // let the exposure, TAA and cloud history settle
    }

    /// <summary>
    /// Called after each preview frame of <paramref name="previewAircraftId"/>: true once the requested capture's
    /// settle time has passed, and then <see cref="Capture"/> takes it from this frame's image.
    /// </summary>
    public bool CaptureDue(string previewAircraftId, float dt)
    {
        if (_thumbnailPending is null)
            return false;
        if (previewAircraftId != _thumbnailPending)
        {
            _thumbnailPending = null;
            return false;
        }
        _thumbnailDelay -= dt;
        return _thumbnailDelay <= 0;
    }

    /// <summary>
    /// Chooses the crop of the preview aircraft (CG <paramref name="cgRender"/>, bounding radius <paramref name="radius"/>)
    /// in this frame's <paramref name="scene"/> image; the read-back runs at the next work point.
    /// </summary>
    public void Capture(RenderTarget2D scene, RenderContext render, Vec3d cgRender, float radius)
    {
        string id = _thumbnailPending!;
        _thumbnailPending = null;

        var rel = render.Relative(cgRender);
        var clip = Vector4.Transform(new Vector4(rel, 1), render.ViewProjection);
        if (clip.W <= 1)
            return;
        float sx = (clip.X / clip.W * 0.5f + 0.5f) * scene.Width;
        float sy = (0.5f - clip.Y / clip.W * 0.5f) * scene.Height;
        float pixels = radius / clip.W * scene.Height * 0.5f / MathF.Tan(render.FieldOfView * 0.5f);
        int w = (int)Math.Clamp(pixels * 1.5f, 64, scene.Width);
        int h = Math.Min(scene.Height, w * 9 / 16);
        int x = (int)Math.Clamp(sx - w * 0.5f, 0, scene.Width - w);
        int y = (int)Math.Clamp(sy - h * 0.5f, 0, scene.Height - h);
        _thumbnailReadback = (id, new Rectangle(x, y, w, h)); // read back before the next frame draws
    }

    /// <inheritdoc />
    public void Dispose() => _thumbAtlas?.Dispose();
}
