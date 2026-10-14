using System.Runtime.InteropServices;

namespace WingSim.Game;

/// <summary>
/// Sets an environment variable that native code reads with <c>getenv</c>. On Unix .NET keeps its own copy of the
/// environment, and <see cref="System.Environment.SetEnvironmentVariable(string, string)"/> never reaches the C library's,
/// so libc's <c>setenv</c> is called. On Windows the process environment block is set, which the runtime library's C
/// runtime copies when it loads; call this before the first MonoGame object exists.
/// </summary>
internal static partial class NativeEnvironment
{
    public static void Set(string name, string value)
    {
        System.Environment.SetEnvironmentVariable(name, value);
        if (!OperatingSystem.IsWindows())
            _ = SetEnv(name, value, 1);
    }

    [LibraryImport("libc", EntryPoint = "setenv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetEnv(string name, string value, int overwrite);
}
