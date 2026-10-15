using System.Buffers.Binary;

namespace WingSim.Environment.Weather.Field.Grib2;

/// <summary>
/// Reader of GRIB edition 2 messages (WMO Manual on Codes, WMO-No. 306, Vol. I.2, FM 92 GRIB): sections 0–8, several
/// fields per message (repeated sections 2–7), grid template 3.0 (regular latitude/longitude), product templates 4.0,
/// 4.1, 4.8 and 4.11 (their common header), data templates 5.0, 5.2, 5.3 and 5.42, bitmaps (section 6, indicator 0 or
/// 254). Written for WingSim with no third-party code: no native library to build and ship on Linux, Windows and macOS
/// (x64 and ARM64), and full control of speed and allocation (research 14 B1 §0). Anything else is rejected with
/// <see cref="NotSupportedException"/> naming the template.
/// </summary>
/// <remarks>
/// Signed integers in GRIB2 are sign-and-magnitude (the most significant bit is the sign), not two's complement.
/// The reader validates lengths and the end marker <c>7777</c>; it never reads outside the buffer.
/// </remarks>
public static class Grib2Reader
{
    /// <summary>Every field of every message in <paramref name="data"/> (GRIB1 or other bytes between messages are skipped).</summary>
    public static List<Grib2Field> ReadFields(ReadOnlyMemory<byte> data)
    {
        var fields = new List<Grib2Field>();
        var span = data.Span;
        int offset = 0;
        while (offset + 16 <= span.Length)
        {
            int start = span[offset..].IndexOf("GRIB"u8);
            if (start < 0)
                break;
            offset += start;
            if (offset + 16 > span.Length)
                break;
            int edition = span[offset + 7];
            if (edition != 2)
                throw new NotSupportedException($"GRIB edition {edition} is not supported (only GRIB2).");
            ulong total = BinaryPrimitives.ReadUInt64BigEndian(span.Slice(offset + 8, 8));
            if (total < 16 + 4 || (ulong)offset + total > (ulong)span.Length)
                throw new InvalidDataException($"GRIB2 message at byte {offset} claims {total} bytes; {span.Length - offset} remain.");
            ReadMessage(data.Slice(offset, (int)total), span[offset + 6], fields);
            offset += (int)total;
        }
        return fields;
    }

    private static void ReadMessage(ReadOnlyMemory<byte> message, int discipline, List<Grib2Field> fields)
    {
        var m = message.Span;
        if (!m[^4..].SequenceEqual("7777"u8))
            throw new InvalidDataException("GRIB2 message without its end section '7777'.");
        int p = 16;
        DateTime reference = default;
        Grib2Grid? grid = null;
        (Grib2Parameter Parameter, Grib2Level Level, TimeSpan Offset, int Template)? product = null;
        int dataTemplate = -1, packedPoints = 0;
        ReadOnlyMemory<byte> section5 = default, bitmap = default;
        while (p + 4 <= m.Length - 4)
        {
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(m.Slice(p, 4));
            if (length < 5 || p + length > m.Length - 4)
                throw new InvalidDataException($"GRIB2 section at byte {p} has an invalid length {length}.");
            var s = m.Slice(p, length);
            switch (s[4])
            {
                case 1:
                    reference = new DateTime(BinaryPrimitives.ReadUInt16BigEndian(s.Slice(12, 2)), s[14], s[15], s[16], s[17], s[18], DateTimeKind.Utc);
                    break;
                case 2:
                    break; // local use
                case 3:
                    grid = ReadGrid(s);
                    break;
                case 4:
                    product = ReadProduct(s, discipline);
                    break;
                case 5:
                    packedPoints = (int)BinaryPrimitives.ReadUInt32BigEndian(s.Slice(5, 4));
                    dataTemplate = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(9, 2));
                    if (!Grib2Unpacker.Supports(dataTemplate))
                        throw new NotSupportedException($"GRIB2 data representation template 5.{dataTemplate} is not supported.");
                    section5 = message.Slice(p, length);
                    break;
                case 6:
                    int indicator = s[5];
                    if (indicator == 0)
                        bitmap = message.Slice(p + 6, length - 6);
                    else if (indicator == 255)
                        bitmap = default;
                    else if (indicator != 254) // 254: the previously defined bitmap applies
                        throw new NotSupportedException($"GRIB2 predefined bitmap {indicator} is not supported.");
                    break;
                case 7:
                    if (grid is not { } g || product is not { } pr || dataTemplate < 0)
                        throw new InvalidDataException("GRIB2 data section before its grid, product or data representation.");
                    if (!bitmap.IsEmpty && bitmap.Length * 8 < g.Count)
                        throw new InvalidDataException("GRIB2 bitmap shorter than the grid.");
                    fields.Add(new Grib2Field(reference, pr.Offset, pr.Parameter, pr.Level, g, pr.Template, dataTemplate, packedPoints,
                        section5, bitmap, message.Slice(p + 5, length - 5)));
                    break;
                default:
                    throw new InvalidDataException($"GRIB2 section number {s[4]} at byte {p}.");
            }
            p += length;
        }
    }

    private static Grib2Grid ReadGrid(ReadOnlySpan<byte> s)
    {
        int template = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(12, 2));
        if (template != 0)
            throw new NotSupportedException($"GRIB2 grid definition template 3.{template} is not supported.");
        if (s[10] != 0)
            throw new NotSupportedException("GRIB2 grids with a list of points per row (quasi-regular) are not supported.");
        // Template 3.0 starts at octet 15 (index 14).
        int ni = (int)BinaryPrimitives.ReadUInt32BigEndian(s.Slice(30, 4));
        int nj = (int)BinaryPrimitives.ReadUInt32BigEndian(s.Slice(34, 4));
        uint basic = BinaryPrimitives.ReadUInt32BigEndian(s.Slice(38, 4));
        uint subdivisions = BinaryPrimitives.ReadUInt32BigEndian(s.Slice(42, 4));
        // Units: 10⁻⁶ ° unless a basic angle and subdivisions are given (code table 3.1 note).
        double unit = basic == 0 || basic == 0xFFFFFFFF || subdivisions == 0 || subdivisions == 0xFFFFFFFF ? 1e-6 : (double)basic / subdivisions;
        double la1 = SignedInt32(s.Slice(46, 4)) * unit;
        double lo1 = SignedInt32(s.Slice(50, 4)) * unit;
        double la2 = SignedInt32(s.Slice(55, 4)) * unit;
        double lo2 = SignedInt32(s.Slice(59, 4)) * unit;
        double di = BinaryPrimitives.ReadUInt32BigEndian(s.Slice(63, 4)) * unit;
        double dj = BinaryPrimitives.ReadUInt32BigEndian(s.Slice(67, 4)) * unit;
        int scan = s[71];
        if ((scan & 0x10) != 0)
            throw new NotSupportedException("GRIB2 boustrophedon scanning is not supported.");
        if (ni <= 0 || nj <= 0 || (long)ni * nj != BinaryPrimitives.ReadUInt32BigEndian(s.Slice(6, 4)))
            throw new InvalidDataException($"GRIB2 grid {ni}x{nj} does not match its number of points.");
        // Increments may be flagged missing (resolution flags bits 3/4): derive them from the corners.
        if ((s[54] & 0x20) == 0 || di == 0)
            di = ni > 1 ? Math.Abs(Wrap360(lo2 - lo1)) / (ni - 1) : 0;
        if ((s[54] & 0x10) == 0 || dj == 0)
            dj = nj > 1 ? Math.Abs(la2 - la1) / (nj - 1) : 0;
        return new Grib2Grid(ni, nj, la1, lo1, la2, lo2, di, dj, scan);
    }

    private static (Grib2Parameter, Grib2Level, TimeSpan, int) ReadProduct(ReadOnlySpan<byte> s, int discipline)
    {
        int template = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(7, 2));
        // 4.0 (analysis/forecast at a point in time), 4.1 (ensemble member), 4.8 (statistically processed), 4.11
        // (ensemble, statistically processed) share octets 10–34.
        if (template is not (0 or 1 or 8 or 11))
            throw new NotSupportedException($"GRIB2 product definition template 4.{template} is not supported.");
        var parameter = new Grib2Parameter(discipline, s[9], s[10]);
        int unit = s[17];
        double amount = BinaryPrimitives.ReadUInt32BigEndian(s.Slice(18, 4));
        var offset = TimeSpan.FromSeconds(amount * UnitSeconds(unit));
        int levelType = s[22];
        int factor = SignedInt8(s[23]);
        uint scaled = BinaryPrimitives.ReadUInt32BigEndian(s.Slice(24, 4));
        double value = s[23] == 0xFF && scaled == 0xFFFFFFFF
            ? double.NaN
            : SignedInt32(s.Slice(24, 4)) * Math.Pow(10, -factor);
        return (parameter, new Grib2Level(levelType, value), offset, template);
    }

    private static double UnitSeconds(int unit) => unit switch
    {
        0 => 60,
        1 => 3600,
        2 => 86400,
        10 => 3 * 3600,
        11 => 6 * 3600,
        12 => 12 * 3600,
        13 => 1,
        _ => throw new NotSupportedException($"GRIB2 time unit {unit} (code table 4.4) is not supported."),
    };

    /// <summary>A 32-bit sign-and-magnitude integer.</summary>
    internal static int SignedInt32(ReadOnlySpan<byte> b)
    {
        uint v = BinaryPrimitives.ReadUInt32BigEndian(b);
        int magnitude = (int)(v & 0x7FFFFFFF);
        return (v & 0x80000000) != 0 ? -magnitude : magnitude;
    }

    /// <summary>A 16-bit sign-and-magnitude integer.</summary>
    internal static int SignedInt16(ReadOnlySpan<byte> b)
    {
        int v = BinaryPrimitives.ReadUInt16BigEndian(b);
        int magnitude = v & 0x7FFF;
        return (v & 0x8000) != 0 ? -magnitude : magnitude;
    }

    private static int SignedInt8(byte b) => (b & 0x80) != 0 ? -(b & 0x7F) : b;

    private static double Wrap360(double d) => ((d % 360) + 360) % 360;
}
