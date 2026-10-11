using System.Globalization;
using System.Text;

namespace WingSim.World.Airports.Database;

/// <summary>
/// Minimal RFC 4180 reader: comma separated, fields optionally in double quotes, a doubled quote inside a
/// quoted field is a literal quote, and quoted fields may span lines (OurAirports keywords and names do).
/// The first record is the header; fields are looked up by column name, so the reader survives column
/// additions in the source files.
/// </summary>
public sealed class CsvReader
{
    private readonly TextReader _reader;
    private readonly Dictionary<string, int> _columns = new(StringComparer.Ordinal);
    private readonly List<string> _fields = [];
    private readonly StringBuilder _field = new();

    public CsvReader(TextReader reader)
    {
        _reader = reader;
        if (!ReadRecord())
            throw new InvalidDataException("CSV file has no header.");
        for (int i = 0; i < _fields.Count; i++)
            _columns[_fields[i].Trim()] = i;
        _fields.Clear();
    }

    /// <summary>Column names of the header, in file order.</summary>
    public IEnumerable<string> Columns => _columns.OrderBy(c => c.Value).Select(c => c.Key);

    /// <summary>Index of a column, or −1 when the file does not have it.</summary>
    public int Column(string name) => _columns.TryGetValue(name, out int i) ? i : -1;

    /// <summary>Advances to the next record; false at the end of the file.</summary>
    public bool Read()
    {
        _fields.Clear();
        return ReadRecord();
    }

    /// <summary>Field <paramref name="column"/> of the current record ("" when missing).</summary>
    public string Get(int column) => column >= 0 && column < _fields.Count ? _fields[column] : "";

    /// <summary>Field by column name ("" when the column or the field is missing).</summary>
    public string Get(string name) => Get(Column(name));

    /// <summary>Field as a number (invariant culture), or NaN when empty or not a number.</summary>
    public double GetDouble(int column)
    {
        var s = Get(column);
        return s.Length > 0 && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
    }

    private bool ReadRecord()
    {
        int c = _reader.Read();
        if (c < 0)
            return false;
        // Skip blank lines between records.
        while (c is '\r' or '\n')
        {
            c = _reader.Read();
            if (c < 0)
                return false;
        }
        _field.Clear();
        bool quoted = false, wasQuoted = false;
        while (true)
        {
            if (quoted)
            {
                if (c < 0)
                    throw new InvalidDataException("Unterminated quoted CSV field.");
                if (c == '"')
                {
                    if (_reader.Peek() == '"')
                    {
                        _reader.Read();
                        _field.Append('"');
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    _field.Append((char)c);
                }
            }
            else if (c == '"' && _field.Length == 0 && !wasQuoted)
            {
                quoted = wasQuoted = true;
            }
            else if (c == ',')
            {
                _fields.Add(_field.ToString());
                _field.Clear();
                wasQuoted = false;
            }
            else if (c is '\n' or '\r' or < 0)
            {
                if (c == '\r' && _reader.Peek() == '\n')
                    _reader.Read();
                _fields.Add(_field.ToString());
                return true;
            }
            else
            {
                _field.Append((char)c);
            }
            c = _reader.Read();
        }
    }
}
