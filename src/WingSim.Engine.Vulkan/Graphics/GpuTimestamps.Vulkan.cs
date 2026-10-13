using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics;

/// <summary>
/// GPU timestamps of the Vulkan build: <c>vkCmdWriteTimestamp</c> in MonoGame's own frame command buffer, through the
/// <c>MGG_TimestampPool_*</c> exports that WingSim's runtime fork adds (native/mgruntime). The official runtime package
/// has no such exports, and <see cref="TryCreate"/> then returns null. Replaces <c>GpuTimestamps.OpenGL.cs</c>.
/// </summary>
internal sealed unsafe class GpuTimestamps : IDisposable
{
    private readonly nint _device;   // MGG_GraphicsDevice*
    private readonly nint _pool;     // VkQueryPool
    private readonly double _nanosecondsPerTick;
    private readonly delegate* unmanaged<nint, nint, void> _destroy;
    private readonly delegate* unmanaged<nint, nint, uint, uint, byte> _reset;
    private readonly delegate* unmanaged<nint, nint, uint, void> _write;
    private readonly delegate* unmanaged<nint, nint, uint, uint, ulong*, byte> _read;

    private GpuTimestamps(nint library, nint device, int count)
    {
        _device = device;
        _destroy = (delegate* unmanaged<nint, nint, void>)NativeLibrary.GetExport(library, "MGG_TimestampPool_Destroy");
        _reset = (delegate* unmanaged<nint, nint, uint, uint, byte>)NativeLibrary.GetExport(library, "MGG_TimestampPool_Reset");
        _write = (delegate* unmanaged<nint, nint, uint, void>)NativeLibrary.GetExport(library, "MGG_TimestampPool_Write");
        _read = (delegate* unmanaged<nint, nint, uint, uint, ulong*, byte>)NativeLibrary.GetExport(library, "MGG_TimestampPool_Read");
        var create = (delegate* unmanaged<nint, uint, nint>)NativeLibrary.GetExport(library, "MGG_TimestampPool_Create");
        var period = (delegate* unmanaged<nint, float>)NativeLibrary.GetExport(library, "MGG_TimestampPool_GetPeriod");
        _pool = create(device, (uint)count);
        _nanosecondsPerTick = period(device);
    }

    /// <summary><paramref name="count"/> timestamps on <paramref name="device"/>, or null on a runtime without the exports.</summary>
    public static GpuTimestamps? TryCreate(GraphicsDevice device, int count)
    {
        if (!NativeLibrary.TryLoad("mgruntime", typeof(GraphicsDevice).Assembly, null, out var library)
            || !NativeLibrary.TryGetExport(library, "MGG_TimestampPool_Create", out _))
            return null;
        // MonoGame keeps the native device pointer internal (GraphicsDevice.Handle, an MGG_GraphicsDevice*).
        var field = typeof(GraphicsDevice).GetField("Handle", BindingFlags.NonPublic | BindingFlags.Instance);
        if (field?.GetValue(device) is not { } boxed)
            return null;
        var handle = (nint)Pointer.Unbox(boxed);
        var stamps = new GpuTimestamps(library, handle, count);
        return stamps._pool == 0 ? null : stamps;
    }

    /// <summary>
    /// Resets timestamps [first, first + count) for this frame. False inside a render pass (Vulkan forbids the reset
    /// there): the frame then goes untimed.
    /// </summary>
    public bool Reset(int first, int count) => _reset(_device, _pool, (uint)first, (uint)count) != 0;

    /// <summary>Records timestamp <paramref name="index"/> at this point of the frame's command buffer.</summary>
    public void Write(int index) => _write(_device, _pool, (uint)index);

    /// <summary>Timestamp <paramref name="index"/> in nanoseconds, without waiting; false if not available yet.</summary>
    public bool TryRead(int index, out ulong nanoseconds)
    {
        ulong ticks;
        bool ok = _read(_device, _pool, (uint)index, 1, &ticks) != 0;
        nanoseconds = ok ? (ulong)(ticks * _nanosecondsPerTick) : 0;
        return ok;
    }

    public void Dispose() => _destroy(_device, _pool);
}
