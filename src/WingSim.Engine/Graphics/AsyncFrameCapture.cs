using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics;

/// <summary>
/// The presented frames, read back without synchronising: the runtime fork's <c>MGG_FrameCapture_*</c> exports
/// (native/mgruntime) copy each presented image into a host buffer inside the frame's own command buffer and hand it over
/// once the runtime has waited for that frame anyway. Unlike <c>GetData</c>, which submits and waits for the frame being
/// recorded, this leaves the frames in flight overlapping as in normal play, so races between the CPU and frames still
/// on the GPU show up in what is captured. <see cref="TryCreate"/> returns null on a runtime without the exports.
/// </summary>
public sealed unsafe class AsyncFrameCapture : IDisposable
{
    private readonly nint _device; // MGG_GraphicsDevice*
    private readonly delegate* unmanaged<nint, int, int, byte> _start;
    private readonly delegate* unmanaged<nint, void> _stop;
    private readonly delegate* unmanaged<nint, byte*, int, int*, int*, ulong*, byte*, byte> _pop;
    private readonly delegate* unmanaged<nint, ulong> _dropped;
    private bool _running;

    private AsyncFrameCapture(nint library, nint device)
    {
        _device = device;
        _start = (delegate* unmanaged<nint, int, int, byte>)NativeLibrary.GetExport(library, "MGG_FrameCapture_Start");
        _stop = (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(library, "MGG_FrameCapture_Stop");
        _pop = (delegate* unmanaged<nint, byte*, int, int*, int*, ulong*, byte*, byte>)NativeLibrary.GetExport(library, "MGG_FrameCapture_Pop");
        _dropped = (delegate* unmanaged<nint, ulong>)NativeLibrary.GetExport(library, "MGG_FrameCapture_Dropped");
    }

    /// <summary>The capture on <paramref name="device"/>, or null on a runtime without the exports.</summary>
    public static AsyncFrameCapture? TryCreate(GraphicsDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (!NativeLibrary.TryLoad("mgruntime", typeof(GraphicsDevice).Assembly, null, out var library)
            || !NativeLibrary.TryGetExport(library, "MGG_FrameCapture_Start", out _))
            return null;
        // MonoGame keeps the native device pointer internal (GraphicsDevice.Handle, an MGG_GraphicsDevice*).
        var field = typeof(GraphicsDevice).GetField("Handle", BindingFlags.NonPublic | BindingFlags.Instance);
        if (field?.GetValue(device) is not { } boxed)
            return null;
        return new AsyncFrameCapture(library, (nint)Pointer.Unbox(boxed));
    }

    /// <summary>Frames the runtime had to drop because <c>maxQueued</c> of them were waiting to be read.</summary>
    public ulong Dropped => _dropped(_device);

    /// <summary>
    /// Starts copying every presented frame, downscaled by <paramref name="downscale"/>, keeping at most
    /// <paramref name="maxQueued"/> unread. False if the swapchain cannot be read (no swapchain, no blit support).
    /// </summary>
    public bool Start(int downscale, int maxQueued)
    {
        _running = _start(_device, downscale, maxQueued) != 0;
        return _running;
    }

    /// <summary>
    /// The oldest captured frame not read yet, RGBA8 into <paramref name="buffer"/> (resized as needed): false when
    /// none is ready. <paramref name="drawn"/> is false when nothing was drawn into the image presented that frame.
    /// </summary>
    public bool TryPop(ref byte[] buffer, out int width, out int height, out ulong frame, out bool drawn)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        int w = 0, h = 0;
        ulong f = 0;
        byte d = 0;
        fixed (byte* p = buffer)
        {
            if (_pop(_device, p, buffer.Length, &w, &h, &f, &d) != 0)
            {
                (width, height, frame, drawn) = (w, h, f, d != 0);
                return true;
            }
        }
        (width, height, frame, drawn) = (w, h, f, d != 0);
        if (w <= 0 || h <= 0 || w * h * 4 <= buffer.Length)
            return false;
        buffer = new byte[w * h * 4];
        return TryPop(ref buffer, out width, out height, out frame, out drawn);
    }

    /// <summary>Stops capturing and frees the runtime's buffers (waits for the GPU once).</summary>
    public void Stop()
    {
        if (!_running)
            return;
        _running = false;
        _stop(_device);
    }

    public void Dispose() => Stop();
}
