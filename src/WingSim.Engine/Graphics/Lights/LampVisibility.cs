using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Post;

namespace WingSim.Engine.Graphics.Lights;

/// <summary>
/// The lamps' occlusion history (<c>Lighting/LampVisibility.hlsli</c>): one RGBA32F texel per lamp drawn after the
/// anti-aliasing resolve (the aircraft's lamp sprites, the airport's lights), holding the share of its sharp image the
/// scene depth left visible in each of the last <see cref="RingLength"/> frames. The lamps are drawn with the mean.
/// <para>
/// Why: the depth they are tested against was rasterised with the TAA jitter, one sample per pixel at a sub-pixel position
/// that changes every frame. A lamp smaller than a pixel beside a silhouette (runway lights behind the fin, the tail
/// light on the tail cone, distant lights over ground seen at a grazing angle) was hidden in some frames and not in
/// others, and blinked. The mean over one full jitter cycle (<see cref="TemporalMath.DefaultSampleCount"/> frames) is the
/// box-filtered coverage of the lens, as the TAA gives the scene's edges: exactly constant on a still view, a fade over
/// about a pixel of travel when an edge crosses a lamp.
/// </para>
/// <para>
/// Each frame: <see cref="BeginUpdate"/> binds this frame's atlas as the target with the previous one as the input; the
/// lamp renderers draw one texel-sized quad per lamp (their <c>Visibility</c> techniques); <see cref="EndUpdate"/>
/// unbinds it, and the lamps are drawn reading this frame's atlas. Slots: [0, <see cref="AircraftSlots"/>) for the
/// aircraft's sprites (<see cref="LightSprite.Slot"/>), ranges above for each airport (<see cref="Allocate"/>).
/// </para>
/// </summary>
public sealed class LampVisibility : IDisposable
{
    /// <summary>Texels per atlas row.</summary>
    public const int AtlasWidth = 256;

    /// <summary>Frames averaged: one cycle of the TAA jitter, so a still view averages the same samples every frame.</summary>
    public const int RingLength = TemporalMath.DefaultSampleCount;

    /// <summary>Slots reserved for the aircraft's lamp sprites (indexed by <see cref="LightSprite.Slot"/>).</summary>
    public const int AircraftSlots = LightSpriteRenderer.MaxSprites;

    /// <summary>Stamps wrap here (2^23: exact in a float channel; same as <c>LampStampWrap</c>).</summary>
    public const int StampWrap = 1 << 23;

    private readonly GraphicsDevice _device;
    private readonly RenderTarget2D?[] _atlas = new RenderTarget2D?[2];
    private readonly LampSlotAllocator _slots = new(AircraftSlots);
    private int _rows;
    private int _current;
    private int _stamp;
    private bool _clearPending = true;
    private Vector2 _jitter;
    private int _depthWidth, _previousStamp;

    /// <summary>Creates the history with room for the aircraft's sprites; airports grow it as they claim slots.</summary>
    public LampVisibility(GraphicsDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        _device = device;
    }

    /// <summary>Slots the atlas holds now (it grows at the next <see cref="BeginUpdate"/> when more are claimed).</summary>
    public int Capacity => _rows * AtlasWidth;

    /// <summary>
    /// Claims <paramref name="count"/> consecutive slots (an airport's lights) and returns the first. The atlas grows at the
    /// next frame's <see cref="BeginUpdate"/> when they do not fit (its history restarts; until then those lamps read as
    /// visible). Not per frame: once per airport loaded.
    /// </summary>
    public int Allocate(int count) => _slots.Allocate(count);

    /// <summary>Returns slots claimed by <see cref="Allocate"/> (an airport unloaded).</summary>
    public void Release(int start, int count) => _slots.Release(start, count);

    /// <summary>Forgets every lamp's history (camera cuts): the next frame starts each lamp from its own measurement.</summary>
    public void Invalidate() => _clearPending = true;

    /// <summary>
    /// Starts this frame's update: binds this frame's atlas (its viewport) as the target. <paramref name="ctx"/> gives the
    /// jitter; <paramref name="depthWidth"/> is the width of the depth the lamps are tested against (the render size).
    /// </summary>
    public void BeginUpdate(RenderContext ctx, int depthWidth)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        EnsureAtlas();
        int previousStamp = _stamp;
        _stamp = (_stamp + 1) % StampWrap;
        if (_clearPending)
        {
            // A stamp no texel carries: every lamp starts over.
            previousStamp = (_stamp + StampWrap / 2) % StampWrap;
            _clearPending = false;
        }
        _current ^= 1;
        _jitter = ctx.JitterPixels;
        _depthWidth = depthWidth;
        _previousStamp = previousStamp;
        _device.SetRenderTarget(_atlas[_current]);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
    }

    /// <summary>
    /// Sets the history parameters of an effect: <paramref name="update"/> = the visibility pass (reads the previous atlas);
    /// <paramref name="targetWidth"/> is the width of the image the lamps are placed in (the output size under TAAU).
    /// </summary>
    public void Apply(Effect effect, bool update, int targetWidth)
    {
        ArgumentNullException.ThrowIfNull(effect);
        var p = effect.Parameters;
        p["LampAtlas"]?.SetValue(new Vector4(AtlasWidth, _rows, _stamp, _stamp % RingLength));
        p["LampDepthMap"]?.SetValue(new Vector4(_jitter.X, _jitter.Y, _depthWidth / (float)Math.Max(targetWidth, 1), _previousStamp));
        p["LampHistory"]?.SetValue(update ? _atlas[_current ^ 1] : _atlas[_current]);
    }


    /// <summary>Ends the update: unbinds the atlas so the lamps can read it.</summary>
    public void EndUpdate() => _device.SetRenderTarget(null);

    private void EnsureAtlas()
    {
        // Whole rows, doubled until every claimed slot fits, within the largest 2D texture the device takes.
        int rows = Math.Max(_rows, AircraftSlots / AtlasWidth);
        while (rows * AtlasWidth < _slots.End)
            rows *= 2;
        if (rows > 16384)
            throw new InvalidOperationException($"Lamp occlusion history: {_slots.End} slots exceed the atlas's 16384 rows.");
        if (_atlas[0] is not null && rows == _rows)
            return;
        DisposeAtlas();
        _rows = rows;
        for (int i = 0; i < 2; i++)
        {
            _atlas[i] = new RenderTarget2D(_device, AtlasWidth, _rows, false, SurfaceFormat.Vector4, DepthFormat.None, 0,
                RenderTargetUsage.PreserveContents) { Name = $"Lamp visibility {i}" };
            // Stamp −1: no frame wrote these texels.
            _device.SetRenderTarget(_atlas[i]);
            _device.Clear(ClearOptions.Target, new Vector4(-1f), 1f, 0);
        }
        _clearPending = true;
    }

    private void DisposeAtlas()
    {
        for (int i = 0; i < 2; i++)
        {
            _atlas[i]?.Dispose();
            _atlas[i] = null;
        }
    }

    public void Dispose() => DisposeAtlas();
}
