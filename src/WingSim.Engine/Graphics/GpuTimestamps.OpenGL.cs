using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics;

/// <summary>
/// GPU timestamps of the DesktopGL build: OpenGL timer queries (<c>glQueryCounter(GL_TIMESTAMP)</c>, GL 3.3). MonoGame
/// exposes no timer queries, so the entry points come from <c>SDL_GL_GetProcAddress</c> of the SDL2 library DesktopGL
/// already loaded. The Vulkan build replaces this file with <c>GpuTimestamps.Vulkan.cs</c> (same type, same members).
/// </summary>
internal sealed unsafe class GpuTimestamps : IDisposable
{
    private const uint GlTimestamp = 0x8E28;
    private const uint GlQueryResult = 0x8866;

    private readonly delegate* unmanaged<int, uint*, void> _deleteQueries;
    private readonly delegate* unmanaged<uint, uint, void> _queryCounter;
    private readonly delegate* unmanaged<uint, uint, ulong*, void> _getQueryObjectUi64;
    private readonly uint[] _queries;

    private GpuTimestamps(nint gen, nint delete, nint counter, nint get, int count)
    {
        _deleteQueries = (delegate* unmanaged<int, uint*, void>)delete;
        _queryCounter = (delegate* unmanaged<uint, uint, void>)counter;
        _getQueryObjectUi64 = (delegate* unmanaged<uint, uint, ulong*, void>)get;
        _queries = new uint[count];
        fixed (uint* q = _queries)
            ((delegate* unmanaged<int, uint*, void>)gen)(count, q);
    }

    /// <summary><paramref name="count"/> timestamps on the current GL context, or null without the entry points.</summary>
    public static GpuTimestamps? TryCreate(GraphicsDevice device, int count)
    {
        _ = device; // the GL context is current on this thread
        string[] names = ["libSDL2-2.0.so.0", "SDL2.dll", "libSDL2-2.0.0.dylib", "libSDL2.so"];
        foreach (var name in names)
        {
            if (!NativeLibrary.TryLoad(name, out var sdl))
                continue;
            if (!NativeLibrary.TryGetExport(sdl, "SDL_GL_GetProcAddress", out var getProcAddress))
                return null;
            var get = (delegate* unmanaged<byte*, nint>)getProcAddress;
            nint Proc(string function)
            {
                var bytes = Encoding.ASCII.GetBytes(function + "\0");
                fixed (byte* p = bytes)
                    return get(p);
            }
            nint gen = Proc("glGenQueries"), delete = Proc("glDeleteQueries"), counter = Proc("glQueryCounter"), result = Proc("glGetQueryObjectui64v");
            return gen == 0 || delete == 0 || counter == 0 || result == 0 ? null : new GpuTimestamps(gen, delete, counter, result, count);
        }
        return null;
    }

    /// <summary>Prepares timestamps [first, first + count) for this frame: GL queries need no reset, only a valid range.</summary>
    public bool Reset(int first, int count) => first >= 0 && count >= 0 && first + count <= _queries.Length;

    /// <summary>Records timestamp <paramref name="index"/> at this point of the command stream.</summary>
    public void Write(int index) => _queryCounter(_queries[index], GlTimestamp);

    /// <summary>
    /// Timestamp <paramref name="index"/> in nanoseconds. Called a few frames after <see cref="Write"/>; GL waits if the
    /// result is not there yet (it always is, frames later).
    /// </summary>
    public bool TryRead(int index, out ulong nanoseconds)
    {
        ulong value;
        _getQueryObjectUi64(_queries[index], GlQueryResult, &value);
        nanoseconds = value;
        return true;
    }

    public void Dispose()
    {
        fixed (uint* q = _queries)
            _deleteQueries(_queries.Length, q);
    }
}
