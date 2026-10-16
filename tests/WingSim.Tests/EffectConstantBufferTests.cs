using System.Text;
using Xunit;

namespace WingSim.Tests;

/// <summary>
/// MonoGame uploads a matrix uniform as all its rows even when the shader compiler kept fewer registers for it
/// (a float4x4 of which a shader reads three columns), overwriting the next uniform in the constant buffer:
/// PostFinal's WhiteBalance wrote into PreExposure and Terrain's TileToCamera into MorphRange. This reads the
/// compiled effects (MGFX inside the .xnb files the Game build produced) and checks, for every constant
/// buffer, that what <c>ConstantBuffer.SetParameter</c> writes for each parameter fits before the next one.
/// </summary>
public sealed class EffectConstantBufferTests
{
    private sealed record Parameter(int Class, int Type, string Name, int Rows, int Columns, List<Parameter> Elements);

    public static IEnumerable<object[]> Effects()
    {
        // Same configuration as the test build (bin/Debug or bin/Release).
        string config = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent!.Name;
        string dir = ShaderSources.CompiledEffects(config);
        if (!Directory.Exists(dir))
            yield break;
        foreach (var file in Directory.EnumerateFiles(dir, "*.xnb").Order(StringComparer.Ordinal))
            yield return [Path.GetFileName(file), file];
    }

    [Theory]
    [MemberData(nameof(Effects))]
    public void NoParameterOverflowsItsRegisters(string name, string path)
    {
        var problems = Check(File.ReadAllBytes(path));
        Assert.True(problems.Count == 0, name + ":\n" + string.Join('\n', problems));
    }

    [Fact]
    public void CompiledEffectsArePresent()
    {
        // The Game project is part of the solution build; without its content this check would pass vacuously.
        Assert.NotEmpty(Effects());
    }

    private static List<string> Check(byte[] xnb)
    {
        using var reader = new BinaryReader(new MemoryStream(xnb), Encoding.UTF8);
        reader.BaseStream.Position = 10; // "XNBd", version, flags, file size
        int readers = Read7Bit(reader);
        for (int i = 0; i < readers; i++)
        {
            reader.ReadString();
            reader.ReadInt32();
        }
        Read7Bit(reader); // shared resources
        Read7Bit(reader); // type id
        int length = reader.ReadInt32();
        long start = reader.BaseStream.Position;
        reader.BaseStream.Position = start + 4; // MGFX header: signature, version, profile, effect key
        int version = reader.ReadByte();
        reader.BaseStream.Position = start + 10;

        var buffers = new List<(string Name, int Size, int[] Parameters, int[] Offsets)>();
        int bufferCount = reader.ReadInt32();
        for (int b = 0; b < bufferCount; b++)
        {
            string cbName = reader.ReadString();
            int size = reader.ReadInt16();
            int count = reader.ReadInt32();
            var parameters = new int[count];
            var offsets = new int[count];
            for (int k = 0; k < count; k++)
            {
                parameters[k] = reader.ReadInt32();
                offsets[k] = reader.ReadUInt16();
            }
            buffers.Add((cbName, size, parameters, offsets));
        }
        int shaders = reader.ReadInt32();
        for (int s = 0; s < shaders; s++)
            SkipShader(reader, version);
        var all = ReadParameters(reader);
        Assert.True(reader.BaseStream.Position <= start + length, "MGFX parse overran the effect");

        var problems = new List<string>();
        foreach (var (cbName, size, parameters, offsets) in buffers)
        {
            var order = Enumerable.Range(0, parameters.Length).OrderBy(k => offsets[k]).ToArray();
            for (int j = 0; j < order.Length; j++)
            {
                int k = order[j];
                var p = all[parameters[k]];
                int end = offsets[k] + WrittenBytes(p);
                int limit = j + 1 < order.Length ? offsets[order[j + 1]] : size;
                if (end > limit)
                {
                    string next = j + 1 < order.Length ? all[parameters[order[j + 1]]].Name : "the end of the buffer";
                    problems.Add($"{cbName}: {p.Name} ({p.Rows}x{p.Columns}) writes {end - limit} bytes into {next}");
                }
            }
        }
        return problems;
    }

    /// <summary>Bytes MonoGame's ConstantBuffer.SetParameter writes for a parameter (registers are 16 bytes).</summary>
    private static int WrittenBytes(Parameter p)
    {
        if (p.Elements.Count > 0)
            return p.Elements.Sum(e => WrittenRows(e) * 16);
        bool matrix = p.Class == 3;
        int rows = matrix ? p.Columns : p.Rows, columns = matrix ? p.Rows : p.Columns;
        return rows == 1 || (rows == 4 && columns == 4) ? rows * columns * 4 : 16 * (rows - 1) + columns * 4;
    }

    private static int WrittenRows(Parameter p) => p.Elements.Count > 0 ? p.Elements.Sum(WrittenRows) : p.Class == 3 ? p.Columns : p.Rows;

    private static List<Parameter> ReadParameters(BinaryReader r)
    {
        int count = r.ReadInt32();
        var list = new List<Parameter>(count);
        for (int i = 0; i < count; i++)
        {
            int cls = r.ReadByte(), type = r.ReadByte();
            string name = r.ReadString();
            r.ReadString(); // semantic
            r.ReadInt32();  // annotations
            int rows = r.ReadByte(), columns = r.ReadByte();
            var elements = ReadParameters(r);
            var members = ReadParameters(r);
            if (elements.Count == 0 && members.Count == 0 && type is 1 or 2 or 3)
                r.BaseStream.Position += 4L * rows * columns;
            list.Add(new Parameter(cls, type, name, rows, columns, elements));
        }
        return list;
    }

    private static void SkipShader(BinaryReader r, int version)
    {
        r.ReadByte(); // MGFX 10, 11: is-vertex flag; 12: the stage (vertex, pixel, compute)
        if (version > 10)
        {
            // MGFX 11 (MonoGame 3.8.5+) names the source file and entry point of each shader, for compile errors.
            r.ReadString();
            r.ReadString();
        }
        int code = r.ReadInt32(); // (Position += Read…() would read Position before the length)
        r.BaseStream.Position += code;
        int samplers = r.ReadByte();
        for (int i = 0; i < samplers; i++)
        {
            r.BaseStream.Position += 3;
            if (r.ReadBoolean())
                r.BaseStream.Position += 3 + 4 + 1 + 4 + 4 + 4;
            r.ReadString();
            r.ReadByte();
        }
        int cbuffers = r.ReadByte();
        r.BaseStream.Position += cbuffers;
        int attributes = r.ReadByte();
        for (int i = 0; i < attributes; i++)
        {
            r.ReadString();
            r.BaseStream.Position += 1 + 1 + 2;
        }
        if (version >= 12)
        {
            // MGFX 12 (WingSim's MonoGame fork, monogame/issues/007): the storage resources (kind, slot, stride, format,
            // name, parameter), the thread group size and the requirements.
            int storage = r.ReadByte();
            for (int i = 0; i < storage; i++)
            {
                r.BaseStream.Position += 1 + 1 + 4 + 4;
                r.ReadString();
                r.ReadInt32();
            }
            r.BaseStream.Position += 3 * 4 + 4;
        }
    }

    private static int Read7Bit(BinaryReader r)
    {
        int result = 0, shift = 0;
        byte b;
        do
        {
            b = r.ReadByte();
            result |= (b & 0x7F) << shift;
            shift += 7;
        }
        while ((b & 0x80) != 0);
        return result;
    }
}
