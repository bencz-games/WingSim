using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WingSim.Systems.Document;

/// <summary>
/// Reading and writing of the systems documents. Writing is deterministic (property order fixed by the types, numbers in
/// shortest round-trip form, nested expressions, conditions and tables on one line each), so two imports of the same
/// source give byte-identical files and a re-import diffs line by line.
/// </summary>
public static class SystemJson
{
    private static readonly JsonWriterOptions CompactWriter = new() { Indented = false, SkipValidation = false };

    /// <summary>Reads a systems document.</summary>
    /// <param name="path">File.</param>
    /// <returns>The document.</returns>
    public static SystemDocument ReadDocument(string path)
    {
        using var stream = File.OpenRead(path);
        var doc = JsonSerializer.Deserialize(stream, SystemJsonContext.Default.SystemDocument)
                  ?? throw new InvalidDataException($"{path}: empty document.");
        if (!string.Equals(doc.Schema, SystemDocument.SchemaId, StringComparison.Ordinal))
            throw new InvalidDataException($"{path}: schema '{doc.Schema}', expected '{SystemDocument.SchemaId}'.");
        return doc;
    }

    /// <summary>Reads a systems interface document.</summary>
    /// <param name="path">File.</param>
    /// <returns>The document.</returns>
    public static SystemInterfaceDocument ReadInterface(string path)
    {
        using var stream = File.OpenRead(path);
        var doc = JsonSerializer.Deserialize(stream, SystemJsonContext.Default.SystemInterfaceDocument)
                  ?? throw new InvalidDataException($"{path}: empty document.");
        if (!string.Equals(doc.Schema, SystemInterfaceDocument.SchemaId, StringComparison.Ordinal))
            throw new InvalidDataException($"{path}: schema '{doc.Schema}', expected '{SystemInterfaceDocument.SchemaId}'.");
        return doc;
    }

    /// <summary>Parses a systems document from text (tests, tools).</summary>
    /// <param name="json">JSON text.</param>
    /// <returns>The document.</returns>
    public static SystemDocument ParseDocument(string json) =>
        JsonSerializer.Deserialize(json, SystemJsonContext.Default.SystemDocument) ?? throw new InvalidDataException("Empty document.");

    /// <summary>Serialises a systems document (deterministic, LF line ends, final newline).</summary>
    /// <param name="document">Document.</param>
    /// <returns>JSON text.</returns>
    public static string Write(SystemDocument document) =>
        Normalise(JsonSerializer.Serialize(document, SystemJsonContext.Default.SystemDocument));

    /// <summary>Serialises an interface document (deterministic, LF line ends, final newline).</summary>
    /// <param name="document">Document.</param>
    /// <returns>JSON text.</returns>
    public static string Write(SystemInterfaceDocument document) =>
        Normalise(JsonSerializer.Serialize(document, SystemJsonContext.Default.SystemInterfaceDocument));

    private static string Normalise(string json) => json.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";

    // ---- compact writers ------------------------------------------------------------------------------------------

    /// <summary>Writes one value compactly (on one line) inside an indented writer: tables and records stay readable.</summary>
    /// <param name="writer">The (indented) writer.</param>
    /// <param name="write">Writes the value to a compact writer.</param>
    public static void WriteRawLine(Utf8JsonWriter writer, Action<Utf8JsonWriter> write) => WriteRaw(writer, write);

    internal static void WriteRaw(Utf8JsonWriter writer, Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var compact = new Utf8JsonWriter(buffer, CompactWriter))
            write(compact);
        writer.WriteRawValue(buffer.WrittenSpan);
    }

    internal static void WriteExpr(Utf8JsonWriter w, Expr e)
    {
        if (e.Constant is { } c)
        {
            w.WriteNumberValue(c);
        }
        else if (e.Var is { } v)
        {
            w.WriteStringValue(v);
        }
        else if (e.Op is { } op)
        {
            w.WriteStartArray();
            w.WriteStringValue(op);
            foreach (var a in e.Args)
                WriteExpr(w, a);
            w.WriteEndArray();
        }
        else if (e.Table is { } t)
        {
            w.WriteStartObject();
            w.WritePropertyName("table");
            WriteTable(w, t);
            w.WriteEndObject();
        }
        else if (e.Interp is { } i)
        {
            w.WriteStartObject();
            w.WritePropertyName("interp");
            w.WriteStartObject();
            w.WritePropertyName("input");
            WriteExpr(w, i.Input);
            WriteNumbers(w, "x", i.X);
            WriteNumbers(w, "y", i.Y);
            if (i.Nearest == true)
                w.WriteBoolean("nearest", true);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        else if (e.Random is { } r)
        {
            w.WriteStartObject();
            w.WritePropertyName(r.Gaussian ? "random" : "urandom");
            w.WriteStartObject();
            w.WriteNumber("a", r.A);
            w.WriteNumber("b", r.B);
            if (r.Seed != 0)
                w.WriteNumber("seed", r.Seed);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        else
        {
            throw new InvalidDataException("Empty expression.");
        }
    }

    internal static void WriteTable(Utf8JsonWriter w, TableSpec t)
    {
        w.WriteStartObject();
        if (t.Axes is { } axes)
        {
            w.WriteStartArray("axes");
            foreach (var a in axes)
                w.WriteStringValue(a);
            w.WriteEndArray();
        }
        if (t.Rows is { } rows)
            WriteNumbers(w, "rows", rows);
        if (t.Columns is { } cols)
            WriteNumbers(w, "columns", cols);
        if (t.Values is { } values)
            WriteNumbers(w, "values", values);
        if (t.Breakpoints is { } bps)
            WriteNumbers(w, "breakpoints", bps);
        if (t.Tables is { } subs)
        {
            w.WriteStartArray("tables");
            foreach (var s in subs)
                WriteTable(w, s);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    internal static void WriteNumbers(Utf8JsonWriter w, string name, List<double> values)
    {
        w.WriteStartArray(name);
        foreach (double v in values)
            w.WriteNumberValue(v);
        w.WriteEndArray();
    }

    internal static void WriteJsbCondition(Utf8JsonWriter w, JsbCondition c)
    {
        if (c.Text is { } text)
        {
            w.WriteStringValue(text);
            return;
        }
        w.WriteStartObject();
        w.WriteStartArray(c.Or ? "or" : "and");
        foreach (var child in c.Children)
            WriteJsbCondition(w, child);
        w.WriteEndArray();
        w.WriteEndObject();
    }

    internal static void WriteFgValue(Utf8JsonWriter w, FgValue v)
    {
        if (v.IsPlainConstant)
        {
            w.WriteNumberValue(v.Value);
            return;
        }
        if (v.IsPlainVariable)
        {
            w.WriteStringValue(v.Var);
            return;
        }
        w.WriteStartObject();
        if (v.Condition is { } cond)
        {
            w.WritePropertyName("condition");
            WriteFgCondition(w, cond);
        }
        if (v.Expression is { } e)
        {
            w.WritePropertyName("expression");
            WriteExpr(w, e);
        }
        else if (v.Var is { } var)
        {
            w.WriteString("var", var);
        }
        if (v.Value != 0 || (v.Var is null && v.Expression is null))
            w.WriteNumber("value", v.Value);
        WriteOptionalFgValue(w, "scale", v.Scale);
        WriteOptionalFgValue(w, "offset", v.Offset);
        WriteOptionalFgValue(w, "min", v.Min);
        WriteOptionalFgValue(w, "max", v.Max);
        if (v.Period is { } p)
        {
            w.WriteStartObject("period");
            WriteOptionalFgValue(w, "min", p.Min);
            WriteOptionalFgValue(w, "max", p.Max);
            w.WriteEndObject();
        }
        if (v.Abs == true)
            w.WriteBoolean("abs", true);
        w.WriteEndObject();
    }

    private static void WriteOptionalFgValue(Utf8JsonWriter w, string name, FgValue? v)
    {
        if (v is null)
            return;
        w.WritePropertyName(name);
        WriteFgValue(w, v);
    }

    internal static void WriteFgCondition(Utf8JsonWriter w, FgCondition c)
    {
        switch (c.Kind)
        {
            case "true":
                w.WriteBooleanValue(true);
                return;
            case "false":
                w.WriteBooleanValue(false);
                return;
        }
        w.WriteStartObject();
        switch (c.Kind)
        {
            case "and":
            case "or":
                w.WriteStartArray(c.Kind);
                foreach (var child in c.Children)
                    WriteFgCondition(w, child);
                w.WriteEndArray();
                break;
            case "not":
                w.WritePropertyName("not");
                WriteFgCondition(w, c.Children[0]);
                break;
            case "var":
                w.WriteString("var", c.Var);
                break;
            default:
                w.WriteStartArray(c.Kind);
                foreach (var o in c.Operands)
                    WriteExpr(w, o);
                w.WriteEndArray();
                break;
        }
        w.WriteEndObject();
    }

    // ---- readers --------------------------------------------------------------------------------------------------

    internal static Expr ReadExpr(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Number:
                return Expr.Const(e.GetDouble());
            case JsonValueKind.String:
                return Expr.Variable(e.GetString()!);
            case JsonValueKind.Array:
            {
                var list = new List<Expr>();
                string? op = null;
                foreach (var item in e.EnumerateArray())
                {
                    if (op is null)
                    {
                        op = item.ValueKind == JsonValueKind.String ? item.GetString() : throw new JsonException("An operation array must start with its name.");
                        continue;
                    }
                    list.Add(ReadExpr(item));
                }
                return new Expr { Op = op ?? throw new JsonException("Empty operation array."), Args = list };
            }
            case JsonValueKind.Object:
            {
                if (e.TryGetProperty("table", out var t))
                    return new Expr { Table = ReadTable(t) };
                if (e.TryGetProperty("interp", out var i))
                {
                    var spec = new InterpSpec
                    {
                        Input = ReadExpr(i.GetProperty("input")),
                        X = ReadNumbers(i.GetProperty("x")),
                        Y = ReadNumbers(i.GetProperty("y")),
                        Nearest = i.TryGetProperty("nearest", out var n) && n.GetBoolean() ? true : null,
                    };
                    return new Expr { Interp = spec };
                }
                bool gaussian = e.TryGetProperty("random", out var r);
                if (gaussian || e.TryGetProperty("urandom", out r))
                {
                    return new Expr
                    {
                        Random = new RandomSpec
                        {
                            Gaussian = gaussian,
                            A = r.GetProperty("a").GetDouble(),
                            B = r.GetProperty("b").GetDouble(),
                            Seed = r.TryGetProperty("seed", out var s) ? s.GetUInt64() : 0,
                        },
                    };
                }
                throw new JsonException($"Unknown expression object: {e.GetRawText()}");
            }
            default:
                throw new JsonException($"Invalid expression: {e.GetRawText()}");
        }
    }

    internal static TableSpec ReadTable(JsonElement e)
    {
        var t = new TableSpec();
        foreach (var p in e.EnumerateObject())
        {
            switch (p.Name)
            {
                case "axes":
                    t.Axes = [.. p.Value.EnumerateArray().Select(a => a.GetString()!)];
                    break;
                case "rows":
                    t.Rows = ReadNumbers(p.Value);
                    break;
                case "columns":
                    t.Columns = ReadNumbers(p.Value);
                    break;
                case "values":
                    t.Values = ReadNumbers(p.Value);
                    break;
                case "breakpoints":
                    t.Breakpoints = ReadNumbers(p.Value);
                    break;
                case "tables":
                    t.Tables = [.. p.Value.EnumerateArray().Select(ReadTable)];
                    break;
                default:
                    throw new JsonException($"Unknown table member '{p.Name}'.");
            }
        }
        return t;
    }

    internal static List<double> ReadNumbers(JsonElement e) => [.. e.EnumerateArray().Select(x => x.GetDouble())];

    internal static JsbCondition ReadJsbCondition(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.String)
            return new JsbCondition { Text = e.GetString() };
        if (e.ValueKind != JsonValueKind.Object)
            throw new JsonException($"Invalid condition: {e.GetRawText()}");
        bool or = e.TryGetProperty("or", out var list);
        if (!or && !e.TryGetProperty("and", out list))
            throw new JsonException($"A condition group needs 'and' or 'or': {e.GetRawText()}");
        return new JsbCondition { Or = or, Children = [.. list.EnumerateArray().Select(ReadJsbCondition)] };
    }

    internal static FgValue ReadFgValue(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Number:
                return new FgValue { Value = e.GetDouble() };
            case JsonValueKind.String:
                return new FgValue { Var = e.GetString() };
            case JsonValueKind.Object:
                var v = new FgValue();
                foreach (var p in e.EnumerateObject())
                {
                    switch (p.Name)
                    {
                        case "condition":
                            v.Condition = ReadFgCondition(p.Value);
                            break;
                        case "expression":
                            v.Expression = ReadExpr(p.Value);
                            break;
                        case "var":
                            v.Var = p.Value.GetString();
                            break;
                        case "value":
                            v.Value = p.Value.GetDouble();
                            break;
                        case "scale":
                            v.Scale = ReadFgValue(p.Value);
                            break;
                        case "offset":
                            v.Offset = ReadFgValue(p.Value);
                            break;
                        case "min":
                            v.Min = ReadFgValue(p.Value);
                            break;
                        case "max":
                            v.Max = ReadFgValue(p.Value);
                            break;
                        case "period":
                            v.Period = new FgPeriod
                            {
                                Min = ReadFgValue(p.Value.GetProperty("min")),
                                Max = ReadFgValue(p.Value.GetProperty("max")),
                            };
                            break;
                        case "abs":
                            v.Abs = p.Value.GetBoolean() ? true : null;
                            break;
                        default:
                            throw new JsonException($"Unknown value member '{p.Name}'.");
                    }
                }
                return v;
            default:
                throw new JsonException($"Invalid value: {e.GetRawText()}");
        }
    }

    internal static FgCondition ReadFgCondition(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.True:
                return new FgCondition { Kind = "true" };
            case JsonValueKind.False:
                return new FgCondition { Kind = "false" };
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                {
                    switch (p.Name)
                    {
                        case "and":
                        case "or":
                            return new FgCondition { Kind = p.Name, Children = [.. p.Value.EnumerateArray().Select(ReadFgCondition)] };
                        case "not":
                            return new FgCondition { Kind = "not", Children = [ReadFgCondition(p.Value)] };
                        case "var":
                            return new FgCondition { Kind = "var", Var = p.Value.GetString() };
                        case "lt" or "le" or "gt" or "ge" or "eq" or "ne":
                            return new FgCondition { Kind = p.Name, Operands = [.. p.Value.EnumerateArray().Select(ReadExpr)] };
                        default:
                            throw new JsonException($"Unknown condition '{p.Name}'.");
                    }
                }
                throw new JsonException("Empty condition object.");
            default:
                throw new JsonException($"Invalid condition: {e.GetRawText()}");
        }
    }
}

/// <summary>Number or variable name.</summary>
public sealed class ParamConverter : JsonConverter<Param>
{
    /// <inheritdoc/>
    public override Param Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.Number => new Param(reader.GetDouble()),
        JsonTokenType.String => new Param(reader.GetString()!),
        _ => throw new JsonException("A parameter is a number or a variable name."),
    };

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, Param value, JsonSerializerOptions options)
    {
        if (value.Var is { } v)
            writer.WriteStringValue(v);
        else
            writer.WriteNumberValue(value.Constant);
    }
}

/// <summary>Expression trees, one line each.</summary>
public sealed class ExprConverter : JsonConverter<Expr>
{
    /// <inheritdoc/>
    public override Expr Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        return SystemJson.ReadExpr(doc.RootElement);
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, Expr value, JsonSerializerOptions options) =>
        SystemJson.WriteRaw(writer, w => SystemJson.WriteExpr(w, value));
}

/// <summary>JSBSim conditions, one line each.</summary>
public sealed class JsbConditionConverter : JsonConverter<JsbCondition>
{
    /// <inheritdoc/>
    public override JsbCondition Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        return SystemJson.ReadJsbCondition(doc.RootElement);
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, JsbCondition value, JsonSerializerOptions options) =>
        SystemJson.WriteRaw(writer, w => SystemJson.WriteJsbCondition(w, value));
}

/// <summary>FlightGear values, one line each.</summary>
public sealed class FgValueConverter : JsonConverter<FgValue>
{
    /// <inheritdoc/>
    public override FgValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        return SystemJson.ReadFgValue(doc.RootElement);
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, FgValue value, JsonSerializerOptions options) =>
        SystemJson.WriteRaw(writer, w => SystemJson.WriteFgValue(w, value));
}

/// <summary>FlightGear conditions, one line each.</summary>
public sealed class FgConditionConverter : JsonConverter<FgCondition>
{
    /// <inheritdoc/>
    public override FgCondition Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        return SystemJson.ReadFgCondition(doc.RootElement);
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, FgCondition value, JsonSerializerOptions options) =>
        SystemJson.WriteRaw(writer, w => SystemJson.WriteFgCondition(w, value));
}

/// <summary>Tables, one line each.</summary>
public sealed class TableSpecConverter : JsonConverter<TableSpec>
{
    /// <inheritdoc/>
    public override TableSpec Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        return SystemJson.ReadTable(doc.RootElement);
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, TableSpec value, JsonSerializerOptions options) =>
        SystemJson.WriteRaw(writer, w => SystemJson.WriteTable(w, value));
}

/// <summary>A list of strings on one line.</summary>
public sealed class CompactStringListConverter : JsonConverter<List<string>>
{
    /// <inheritdoc/>
    public override List<string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        return [.. doc.RootElement.EnumerateArray().Select(e => e.GetString()!)];
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, List<string> value, JsonSerializerOptions options) =>
        SystemJson.WriteRaw(writer, w =>
        {
            w.WriteStartArray();
            foreach (var s in value)
                w.WriteStringValue(s);
            w.WriteEndArray();
        });
}

/// <summary>A list of numbers on one line.</summary>
public sealed class CompactDoubleListConverter : JsonConverter<List<double>>
{
    /// <inheritdoc/>
    public override List<double> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        return SystemJson.ReadNumbers(doc.RootElement);
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, List<double> value, JsonSerializerOptions options) =>
        SystemJson.WriteRaw(writer, w =>
        {
            w.WriteStartArray();
            foreach (double v in value)
                w.WriteNumberValue(v);
            w.WriteEndArray();
        });
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(SystemDocument))]
[JsonSerializable(typeof(SystemInterfaceDocument))]
internal sealed partial class SystemJsonContext : JsonSerializerContext;
