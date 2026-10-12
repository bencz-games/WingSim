using System.Buffers.Binary;
using System.IO.Compression;
using WingSim.World.Terrain;

namespace WingSim.World.City;

/// <summary>
/// The <c>.wsc</c> city tile format: a 40-byte header (magic <c>WSC1</c>, version, level, x, y, counts) and a Brotli
/// stream of varints. Footprint points are fixed-point 1e-7° (the OSM database precision, ~1 cm), each a zigzag
/// delta from the previous point, so a typical rectangular house costs ~12 bytes before compression. Heights are
/// stored in decimetres, colours as sRGB bytes. Everything is little-endian and exact: decode(encode(t)) == t up to
/// that quantisation (tested).
/// </summary>
public static class CityTileCodec
{
    private const uint Magic = 0x31435357; // "WSC1"
    private const ushort Version = 1;
    private const int HeaderSize = 40;

    /// <summary>Fixed-point degrees of a coordinate (1e-7°).</summary>
    public static int ToFixed(double degrees) => (int)Math.Round(degrees * 1e7);

    public static byte[] Encode(CityTile tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        using var body = new MemoryStream();
        var w = new VarintWriter(body);
        long previousId = 0;
        foreach (var b in tile.Buildings)
        {
            w.Signed(b.OsmId - previousId);
            previousId = b.OsmId;
            w.Unsigned((ulong)b.RingCount);
            w.Unsigned(Decimetres(b.Height));
            w.Unsigned(Decimetres(b.MinHeight));
            w.Unsigned(Decimetres(b.RoofHeight));
            w.Byte(b.Levels);
            w.Byte((byte)b.Class);
            w.Byte((byte)b.Roof);
            w.Byte((byte)b.Material);
            w.Unsigned((ulong)b.Flags);
            w.Rgb(b.WallColour);
            w.Rgb(b.RoofColour);
        }
        for (int r = 0; r < tile.RingCount; r++)
            w.Unsigned((ulong)(tile.RingStarts[r + 1] - tile.RingStarts[r]));
        foreach (var br in tile.Bridges)
        {
            w.Signed(br.OsmId - previousId);
            previousId = br.OsmId;
            w.Unsigned((ulong)br.PointCount);
            w.Unsigned(Decimetres(br.Width));
            w.Signed(br.Layer);
            w.Byte((byte)br.Kind);
            w.Byte(br.Continues);
        }
        // Points: building rings first (in ring order), then the bridges' centre lines.
        int lat = ToFixed(tile.Id.North), lon = ToFixed(tile.Id.West);
        for (int k = 0; k < tile.PointCount; k++)
        {
            int la = ToFixed(tile.Latitudes[k]), lo = ToFixed(tile.Longitudes[k]);
            w.Signed(la - lat);
            w.Signed(lo - lon);
            lat = la;
            lon = lo;
        }

        using var output = new MemoryStream();
        Span<byte> header = stackalloc byte[HeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(header, Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], Version);
        header[6] = (byte)tile.Id.Level;
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], tile.Id.X);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], tile.Id.Y);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], tile.Buildings.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header[20..], tile.RingCount);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], tile.PointCount);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], tile.Bridges.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header[32..], (int)body.Length);
        output.Write(header);
        using (var brotli = new BrotliStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            brotli.Write(body.GetBuffer(), 0, (int)body.Length);
        return output.ToArray();
    }

    public static CityTile Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic)
            throw new InvalidDataException("Not a WingSim city tile (.wsc).");
        if (BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) != Version)
            throw new InvalidDataException("Unsupported city tile version.");
        var id = new TileId(data[6], BinaryPrimitives.ReadInt32LittleEndian(data[8..]), BinaryPrimitives.ReadInt32LittleEndian(data[12..]));
        int buildingCount = BinaryPrimitives.ReadInt32LittleEndian(data[16..]);
        int ringCount = BinaryPrimitives.ReadInt32LittleEndian(data[20..]);
        int pointCount = BinaryPrimitives.ReadInt32LittleEndian(data[24..]);
        int bridgeCount = BinaryPrimitives.ReadInt32LittleEndian(data[28..]);
        int bodyLength = BinaryPrimitives.ReadInt32LittleEndian(data[32..]);
        if (buildingCount < 0 || ringCount < 0 || pointCount < 0 || bridgeCount < 0 || bodyLength < 0)
            throw new InvalidDataException("Corrupt city tile header.");
        var body = new byte[bodyLength];
        if (!BrotliDecoder.TryDecompress(data[HeaderSize..], body, out int written) || written != bodyLength)
            throw new InvalidDataException("Corrupt city tile body.");

        var r = new VarintReader(body);
        var buildings = new CityBuilding[buildingCount];
        long previousId = 0;
        int ring = 0;
        for (int i = 0; i < buildingCount; i++)
        {
            ref var b = ref buildings[i];
            b.OsmId = previousId += r.Signed();
            b.FirstRing = ring;
            b.RingCount = (int)r.Unsigned();
            ring += b.RingCount;
            b.Height = r.Unsigned() / 10f;
            b.MinHeight = r.Unsigned() / 10f;
            b.RoofHeight = r.Unsigned() / 10f;
            b.Levels = r.Byte();
            b.Class = (BuildingClass)r.Byte();
            b.Roof = (RoofShape)r.Byte();
            b.Material = (FacadeMaterial)r.Byte();
            b.Flags = (BuildingTraits)r.Unsigned();
            b.WallColour = r.Rgb();
            b.RoofColour = r.Rgb();
        }
        if (ring != ringCount)
            throw new InvalidDataException("City tile ring count mismatch.");
        var ringStarts = new int[ringCount + 1];
        for (int k = 0; k < ringCount; k++)
            ringStarts[k + 1] = ringStarts[k] + (int)r.Unsigned();
        var bridges = new CityBridge[bridgeCount];
        int point = ringStarts[ringCount];
        for (int i = 0; i < bridgeCount; i++)
        {
            ref var br = ref bridges[i];
            br.OsmId = previousId += r.Signed();
            br.FirstPoint = point;
            br.PointCount = (int)r.Unsigned();
            point += br.PointCount;
            br.Width = r.Unsigned() / 10f;
            br.Layer = (sbyte)r.Signed();
            br.Kind = (BridgeKind)r.Byte();
            br.Continues = r.Byte();
        }
        if (point != pointCount)
            throw new InvalidDataException("City tile point count mismatch.");
        var lats = new double[pointCount];
        var lons = new double[pointCount];
        long lat = ToFixed(id.North), lon = ToFixed(id.West);
        for (int k = 0; k < pointCount; k++)
        {
            lat += r.Signed();
            lon += r.Signed();
            lats[k] = lat * 1e-7;
            lons[k] = lon * 1e-7;
        }
        return new CityTile(id, buildings, ringStarts, lats, lons, bridges);
    }

    private static ulong Decimetres(float metres) => (ulong)Math.Round(Math.Clamp(metres, 0, 6000) * 10);

    private sealed class VarintWriter(Stream s)
    {
        public void Unsigned(ulong v)
        {
            while (v >= 0x80)
            {
                s.WriteByte((byte)(v | 0x80));
                v >>= 7;
            }
            s.WriteByte((byte)v);
        }

        public void Signed(long v) => Unsigned((ulong)((v << 1) ^ (v >> 63)));

        public void Byte(byte b) => s.WriteByte(b);

        public void Rgb(int c)
        {
            s.WriteByte((byte)(c >> 16));
            s.WriteByte((byte)(c >> 8));
            s.WriteByte((byte)c);
        }
    }

    private ref struct VarintReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _pos;

        public ulong Unsigned()
        {
            ulong result = 0;
            int shift = 0;
            while (true)
            {
                if (_pos >= _data.Length)
                    throw new InvalidDataException("Truncated city tile.");
                byte b = _data[_pos++];
                result |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80)
                    return result;
                shift += 7;
            }
        }

        public long Signed()
        {
            ulong v = Unsigned();
            return (long)(v >> 1) ^ -(long)(v & 1);
        }

        public byte Byte() => _pos < _data.Length ? _data[_pos++] : throw new InvalidDataException("Truncated city tile.");

        public int Rgb() => (Byte() << 16) | (Byte() << 8) | Byte();
    }
}
