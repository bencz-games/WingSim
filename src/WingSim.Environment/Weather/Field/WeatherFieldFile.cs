using System.Text;

namespace WingSim.Environment.Weather.Field;

/// <summary>
/// WingSim's own binary form of a decoded <see cref="WeatherField"/> (<c>.wsf</c>, research 14 B1 §3.6): the cache of the
/// sources that download global messages and crop them (AWS, ECMWF), loaded without decoding GRIB2 again. Little-endian:
/// magic <c>WSF1</c>, metadata, grid, levels, times, then each variable's presence flag and <c>float</c> array (in memory
/// order; every platform WingSim supports, x64 and ARM64, is little-endian).
/// </summary>
public static class WeatherFieldFile
{
    private static readonly byte[] Magic = "WSF1"u8.ToArray();

    /// <summary>Writes <paramref name="field"/> to <paramref name="stream"/>.</summary>
    public static void Write(Stream stream, WeatherField field)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(field);
        using var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        w.Write(Magic);
        w.Write((int)field.Source);
        w.Write(field.Attribution);
        w.Write(field.Cycle.Ticks);
        w.Write(field.Times.Length);
        foreach (var t in field.Times)
            w.Write(t.Ticks);
        w.Write(field.SouthDeg);
        w.Write(field.WestDeg);
        w.Write(field.StepDeg);
        w.Write(field.Ni);
        w.Write(field.Nj);
        w.Write(field.LevelCount);
        foreach (double p in field.Pressures)
            w.Write(p);
        var (level, surface) = field.Arrays;
        foreach (var a in level)
            WriteArray(w, a);
        foreach (var a in surface)
            WriteArray(w, a);
    }

    /// <summary>Reads a field written by <see cref="Write"/>.</summary>
    /// <exception cref="InvalidDataException">Not a <c>.wsf</c> file, or truncated.</exception>
    public static WeatherField Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var r = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        try
        {
            if (!r.ReadBytes(4).AsSpan().SequenceEqual(Magic))
                throw new InvalidDataException("Not a WingSim weather field (.wsf).");
            var source = (WeatherFieldSource)r.ReadInt32();
            string attribution = r.ReadString();
            var cycle = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
            int nt = r.ReadInt32();
            var times = new DateTime[nt];
            for (int i = 0; i < nt; i++)
                times[i] = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
            double south = r.ReadDouble(), west = r.ReadDouble(), step = r.ReadDouble();
            int ni = r.ReadInt32(), nj = r.ReadInt32(), nk = r.ReadInt32();
            var pressures = new double[nk];
            for (int k = 0; k < nk; k++)
                pressures[k] = r.ReadDouble();
            var level = new float[]?[Enum.GetValues<FieldLevelVariable>().Length];
            for (int v = 0; v < level.Length; v++)
                level[v] = ReadArray(r, nt * nk * ni * nj);
            var surface = new float[]?[Enum.GetValues<FieldSurfaceVariable>().Length];
            for (int v = 0; v < surface.Length; v++)
                surface[v] = ReadArray(r, nt * ni * nj);
            return new WeatherField(source, attribution, cycle, times, south, west, step, ni, nj, pressures, level, surface);
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("Truncated weather field (.wsf).", ex);
        }
    }

    private static void WriteArray(BinaryWriter w, float[]? a)
    {
        w.Write(a is not null);
        if (a is null)
            return;
        w.Write(a.Length);
        w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(a.AsSpan()));
    }

    private static float[]? ReadArray(BinaryReader r, int expected)
    {
        if (!r.ReadBoolean())
            return null;
        int n = r.ReadInt32();
        if (n != expected)
            throw new InvalidDataException($"Weather field array of {n} values, expected {expected}.");
        var a = new float[n];
        var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(a.AsSpan());
        if (r.Read(bytes) != bytes.Length)
            throw new EndOfStreamException();
        return a;
    }
}
