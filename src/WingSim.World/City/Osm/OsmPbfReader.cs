using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace WingSim.World.City.Osm;

/// <summary>Where one data blob of an <c>.osm.pbf</c> file lies (header already skipped).</summary>
/// <param name="Offset">Byte offset of the <c>Blob</c> message.</param>
/// <param name="Size">Its length, bytes.</param>
/// <param name="IsData">True for <c>OSMData</c>, false for the <c>OSMHeader</c>.</param>
public readonly record struct PbfBlobRef(long Offset, int Size, bool IsData);

/// <summary>A way of a decoded block: tags as indices into <see cref="PbfBlock.Strings"/>, node references resolved from deltas.</summary>
public sealed class PbfWay
{
    public long Id { get; init; }
    public int[] Keys { get; init; } = [];
    public int[] Values { get; init; } = [];
    public long[] Refs { get; init; } = [];
}

/// <summary>Member types of a relation (OSM PBF <c>MemberType</c>).</summary>
public enum PbfMemberType : byte
{
    Node = 0,
    Way = 1,
    Relation = 2,
}

/// <summary>A relation of a decoded block.</summary>
public sealed class PbfRelation
{
    public long Id { get; init; }
    public int[] Keys { get; init; } = [];
    public int[] Values { get; init; } = [];
    public long[] MemberIds { get; init; } = [];
    public PbfMemberType[] MemberTypes { get; init; } = [];
    public int[] MemberRoles { get; init; } = [];
}

/// <summary>
/// One decoded <c>PrimitiveBlock</c>: its string table, its nodes (dense or plain, in file order) with fixed-point
/// coordinates (1e-7°, the OSM database precision) and tags as pairs of string indices, its ways and relations.
/// </summary>
public sealed class PbfBlock
{
    public string[] Strings { get; internal set; } = [];
    public List<long> NodeIds { get; } = [];
    public List<int> NodeLat { get; } = [];
    public List<int> NodeLon { get; } = [];

    /// <summary>Start of each node's tags in <see cref="NodeTags"/> (one more entry than nodes).</summary>
    public List<int> NodeTagStart { get; } = [0];

    /// <summary>Key, value string indices of the nodes' tags, flattened.</summary>
    public List<int> NodeTags { get; } = [];
    public List<PbfWay> Ways { get; } = [];
    public List<PbfRelation> Relations { get; } = [];

    /// <summary>The value of tag <paramref name="key"/> among (<paramref name="keys"/>, <paramref name="values"/>), or null.</summary>
    public string? Tag(int[] keys, int[] values, string key)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(values);
        for (int i = 0; i < keys.Length; i++)
        {
            if (Strings[keys[i]] == key)
                return Strings[values[i]];
        }
        return null;
    }

    /// <summary>The tags of a way or relation as a dictionary.</summary>
    public Dictionary<string, string> Tags(int[] keys, int[] values)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(values);
        var d = new Dictionary<string, string>(keys.Length, StringComparer.Ordinal);
        for (int i = 0; i < keys.Length; i++)
            d[Strings[keys[i]]] = Strings[values[i]];
        return d;
    }
}

/// <summary>
/// Reader of OpenStreetMap PBF extracts (the format of planet.osm.pbf and of the Geofabrik / openstreetmap.fr
/// regional extracts; https://wiki.openstreetmap.org/wiki/PBF_Format): a sequence of length-prefixed
/// <c>BlobHeader</c> + <c>Blob</c> pairs, each blob a zlib-compressed protobuf <c>PrimitiveBlock</c>. Written
/// here instead of taking a dependency: the subset needed (dense nodes, ways, relations, zlib blobs) is a few
/// hundred lines of protobuf wire decoding. Blocks are independent, so callers decode them in parallel
/// (<see cref="ForEachBlock"/>). Offline tool code (worldgen): it allocates freely.
/// </summary>
public static class OsmPbfReader
{
    /// <summary>Lists the blobs of a file (reads only the small headers).</summary>
    public static List<PbfBlobRef> Index(string path)
    {
        var list = new List<PbfBlobRef>();
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        Span<byte> lengthBytes = stackalloc byte[4];
        var header = new byte[64 * 1024];
        while (true)
        {
            if (file.ReadAtLeast(lengthBytes, 4, throwOnEndOfStream: false) < 4)
                break;
            int headerLength = BinaryPrimitives.ReadInt32BigEndian(lengthBytes);
            if (headerLength <= 0 || headerLength > header.Length)
                throw new InvalidDataException($"Bad PBF blob header length {headerLength} at {file.Position - 4}.");
            file.ReadExactly(header, 0, headerLength);
            string type = "";
            int dataSize = 0;
            var r = new ProtoReader(header.AsSpan(0, headerLength));
            while (r.Next(out int field, out int wire))
            {
                if (field == 1 && wire == 2)
                    type = Encoding.UTF8.GetString(r.Bytes());
                else if (field == 3 && wire == 0)
                    dataSize = (int)r.Varint();
                else
                    r.Skip(wire);
            }
            list.Add(new PbfBlobRef(file.Position, dataSize, type == "OSMData"));
            file.Seek(dataSize, SeekOrigin.Current);
        }
        return list;
    }

    /// <summary>
    /// Decodes every data blob on <paramref name="threads"/> threads and passes it to <paramref name="visit"/>
    /// (called concurrently, in no particular order) with the blob's index in <paramref name="blobs"/>.
    /// </summary>
    public static void ForEachBlock(string path, IReadOnlyList<PbfBlobRef> blobs, Action<int, PbfBlock> visit, int threads)
    {
        ArgumentNullException.ThrowIfNull(blobs);
        ArgumentNullException.ThrowIfNull(visit);
        Parallel.For(0, blobs.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) }, () =>
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16), (i, _, file) =>
        {
            var blob = blobs[i];
            if (!blob.IsData)
                return file;
            var raw = new byte[blob.Size];
            file.Seek(blob.Offset, SeekOrigin.Begin);
            file.ReadExactly(raw);
            visit(i, DecodeBlock(Inflate(raw)));
            return file;
        }, file => file.Dispose());
    }

    /// <summary>The uncompressed payload of a <c>Blob</c> message (raw or zlib).</summary>
    public static byte[] Inflate(ReadOnlySpan<byte> blob)
    {
        var r = new ProtoReader(blob);
        int rawSize = 0;
        ReadOnlySpan<byte> raw = default, zlib = default;
        while (r.Next(out int field, out int wire))
        {
            switch (field)
            {
                case 1 when wire == 2: raw = r.Bytes(); break;
                case 2 when wire == 0: rawSize = (int)r.Varint(); break;
                case 3 when wire == 2: zlib = r.Bytes(); break;
                case 4 or 6 or 7: throw new NotSupportedException("PBF blob compression other than zlib (lzma, lz4, zstd) is not supported.");
                default: r.Skip(wire); break;
            }
        }
        if (!raw.IsEmpty)
            return raw.ToArray();
        var output = new byte[rawSize];
        using var input = new MemoryStream(zlib.ToArray(), writable: false);
        using var z = new ZLibStream(input, CompressionMode.Decompress);
        z.ReadExactly(output);
        return output;
    }

    /// <summary>Decodes a <c>PrimitiveBlock</c>.</summary>
    public static PbfBlock DecodeBlock(ReadOnlySpan<byte> data)
    {
        var block = new PbfBlock();
        long granularity = 100, latOffset = 0, lonOffset = 0;
        var groups = new List<(int Start, int Length)>();
        var r = new ProtoReader(data);
        while (r.Next(out int field, out int wire))
        {
            switch (field)
            {
                case 1 when wire == 2:
                    block.Strings = ReadStrings(r.Bytes());
                    break;
                case 2 when wire == 2:
                    var g = r.Bytes();
                    // Remember where the group is; decode once granularity and offsets are known (they may follow).
                    groups.Add((r.Position - g.Length, g.Length));
                    break;
                case 17 when wire == 0: granularity = (long)r.Varint(); break;
                case 19 when wire == 0: latOffset = (long)r.Varint(); break;
                case 20 when wire == 0: lonOffset = (long)r.Varint(); break;
                default: r.Skip(wire); break;
            }
        }
        foreach (var (start, length) in groups)
            DecodeGroup(data.Slice(start, length), block, granularity, latOffset, lonOffset);
        return block;
    }

    private static string[] ReadStrings(ReadOnlySpan<byte> table)
    {
        var list = new List<string>();
        var r = new ProtoReader(table);
        while (r.Next(out int field, out int wire))
        {
            if (field == 1 && wire == 2)
                list.Add(Encoding.UTF8.GetString(r.Bytes()));
            else
                r.Skip(wire);
        }
        return [.. list];
    }

    /// <summary>Fixed-point 1e-7° from a PBF coordinate (nanodegrees = offset + granularity · value).</summary>
    private static int Fixed(long value, long granularity, long offset) => (int)Math.Round((offset + granularity * value) / 100.0);

    private static void DecodeGroup(ReadOnlySpan<byte> group, PbfBlock block, long granularity, long latOffset, long lonOffset)
    {
        var r = new ProtoReader(group);
        while (r.Next(out int field, out int wire))
        {
            switch (field)
            {
                case 1 when wire == 2: DecodeNode(r.Bytes(), block, granularity, latOffset, lonOffset); break;
                case 2 when wire == 2: DecodeDense(r.Bytes(), block, granularity, latOffset, lonOffset); break;
                case 3 when wire == 2: block.Ways.Add(DecodeWay(r.Bytes())); break;
                case 4 when wire == 2: block.Relations.Add(DecodeRelation(r.Bytes())); break;
                default: r.Skip(wire); break;
            }
        }
    }

    private static void DecodeNode(ReadOnlySpan<byte> m, PbfBlock block, long granularity, long latOffset, long lonOffset)
    {
        long id = 0, lat = 0, lon = 0;
        int[] keys = [], values = [];
        var r = new ProtoReader(m);
        while (r.Next(out int field, out int wire))
        {
            switch (field)
            {
                case 1 when wire == 0: id = r.SignedVarint(); break;
                case 2 when wire == 2: keys = ReadPackedUInt32(r.Bytes()); break;
                case 3 when wire == 2: values = ReadPackedUInt32(r.Bytes()); break;
                case 8 when wire == 0: lat = r.SignedVarint(); break;
                case 9 when wire == 0: lon = r.SignedVarint(); break;
                default: r.Skip(wire); break;
            }
        }
        block.NodeIds.Add(id);
        block.NodeLat.Add(Fixed(lat, granularity, latOffset));
        block.NodeLon.Add(Fixed(lon, granularity, lonOffset));
        for (int i = 0; i < Math.Min(keys.Length, values.Length); i++)
        {
            block.NodeTags.Add(keys[i]);
            block.NodeTags.Add(values[i]);
        }
        block.NodeTagStart.Add(block.NodeTags.Count);
    }

    private static void DecodeDense(ReadOnlySpan<byte> m, PbfBlock block, long granularity, long latOffset, long lonOffset)
    {
        ReadOnlySpan<byte> ids = default, lats = default, lons = default, keyVals = default;
        var r = new ProtoReader(m);
        while (r.Next(out int field, out int wire))
        {
            switch (field)
            {
                case 1 when wire == 2: ids = r.Bytes(); break;
                case 8 when wire == 2: lats = r.Bytes(); break;
                case 9 when wire == 2: lons = r.Bytes(); break;
                case 10 when wire == 2: keyVals = r.Bytes(); break;
                default: r.Skip(wire); break;
            }
        }
        var ri = new ProtoReader(ids);
        var rl = new ProtoReader(lats);
        var ro = new ProtoReader(lons);
        var rk = new ProtoReader(keyVals);
        long id = 0, lat = 0, lon = 0;
        while (!ri.End)
        {
            id += ri.SignedVarint();
            lat += rl.SignedVarint();
            lon += ro.SignedVarint();
            block.NodeIds.Add(id);
            block.NodeLat.Add(Fixed(lat, granularity, latOffset));
            block.NodeLon.Add(Fixed(lon, granularity, lonOffset));
            // keys_vals: k, v, k, v, …, 0 per node (absent entirely when no node in the block has tags).
            while (!rk.End)
            {
                int k = (int)rk.Varint();
                if (k == 0)
                    break;
                int v = (int)rk.Varint();
                block.NodeTags.Add(k);
                block.NodeTags.Add(v);
            }
            block.NodeTagStart.Add(block.NodeTags.Count);
        }
    }

    private static PbfWay DecodeWay(ReadOnlySpan<byte> m)
    {
        long id = 0;
        int[] keys = [], values = [];
        long[] refs = [];
        var r = new ProtoReader(m);
        while (r.Next(out int field, out int wire))
        {
            switch (field)
            {
                case 1 when wire == 0: id = (long)r.Varint(); break;
                case 2 when wire == 2: keys = ReadPackedUInt32(r.Bytes()); break;
                case 3 when wire == 2: values = ReadPackedUInt32(r.Bytes()); break;
                case 8 when wire == 2: refs = ReadDeltaSigned(r.Bytes()); break;
                default: r.Skip(wire); break;
            }
        }
        return new PbfWay { Id = id, Keys = keys, Values = values, Refs = refs };
    }

    private static PbfRelation DecodeRelation(ReadOnlySpan<byte> m)
    {
        long id = 0;
        int[] keys = [], values = [], roles = [];
        long[] members = [];
        PbfMemberType[] types = [];
        var r = new ProtoReader(m);
        while (r.Next(out int field, out int wire))
        {
            switch (field)
            {
                case 1 when wire == 0: id = (long)r.Varint(); break;
                case 2 when wire == 2: keys = ReadPackedUInt32(r.Bytes()); break;
                case 3 when wire == 2: values = ReadPackedUInt32(r.Bytes()); break;
                case 8 when wire == 2: roles = ReadPackedUInt32(r.Bytes()); break;
                case 9 when wire == 2: members = ReadDeltaSigned(r.Bytes()); break;
                case 10 when wire == 2:
                    var t = ReadPackedUInt32(r.Bytes());
                    types = new PbfMemberType[t.Length];
                    for (int i = 0; i < t.Length; i++)
                        types[i] = (PbfMemberType)t[i];
                    break;
                default: r.Skip(wire); break;
            }
        }
        return new PbfRelation { Id = id, Keys = keys, Values = values, MemberIds = members, MemberTypes = types, MemberRoles = roles };
    }

    private static int[] ReadPackedUInt32(ReadOnlySpan<byte> packed)
    {
        var list = new List<int>(packed.Length);
        var r = new ProtoReader(packed);
        while (!r.End)
            list.Add((int)r.Varint());
        return [.. list];
    }

    private static long[] ReadDeltaSigned(ReadOnlySpan<byte> packed)
    {
        var list = new List<long>(packed.Length / 2);
        var r = new ProtoReader(packed);
        long value = 0;
        while (!r.End)
        {
            value += r.SignedVarint();
            list.Add(value);
        }
        return [.. list];
    }
}

/// <summary>Protocol-buffer wire-format reader over a span (varints, zigzag, length-delimited fields).</summary>
public ref struct ProtoReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private int _pos;

    public readonly int Position => _pos;
    public readonly bool End => _pos >= _data.Length;

    /// <summary>Reads the next field key; false at the end.</summary>
    public bool Next(out int field, out int wire)
    {
        if (_pos >= _data.Length)
        {
            field = wire = 0;
            return false;
        }
        ulong key = Varint();
        field = (int)(key >> 3);
        wire = (int)(key & 7);
        return true;
    }

    public ulong Varint()
    {
        ulong result = 0;
        int shift = 0;
        while (true)
        {
            if (_pos >= _data.Length)
                throw new InvalidDataException("Truncated protobuf varint.");
            byte b = _data[_pos++];
            result |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80)
                return result;
            shift += 7;
            if (shift > 63)
                throw new InvalidDataException("Protobuf varint too long.");
        }
    }

    /// <summary>A zigzag-encoded <c>sint64</c>.</summary>
    public long SignedVarint()
    {
        ulong v = Varint();
        return (long)(v >> 1) ^ -(long)(v & 1);
    }

    public ReadOnlySpan<byte> Bytes()
    {
        int length = (int)Varint();
        if (length < 0 || _pos + length > _data.Length)
            throw new InvalidDataException("Truncated protobuf field.");
        var s = _data.Slice(_pos, length);
        _pos += length;
        return s;
    }

    public void Skip(int wire)
    {
        switch (wire)
        {
            case 0: Varint(); break;
            case 1: _pos += 8; break;
            case 2: Bytes(); break;
            case 5: _pos += 4; break;
            default: throw new InvalidDataException($"Unsupported protobuf wire type {wire}.");
        }
    }
}
