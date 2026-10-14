using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WingSim.Systems.Document;

/// <summary>
/// A JSBSim parameter (<c>FGParameterValue</c>): a constant or a variable (a leading <c>-</c> negates the variable).
/// JSON: a number or a string.
/// </summary>
[JsonConverter(typeof(ParamConverter))]
public readonly partial record struct Param
{
    /// <summary>A constant.</summary>
    /// <param name="value">The value.</param>
    public Param(double value)
    {
        Constant = value;
        Var = null;
    }

    /// <summary>A variable (optionally <c>-name</c>).</summary>
    /// <param name="variable">The variable name.</param>
    public Param(string variable)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(variable);
        Var = variable;
        Constant = 0;
    }

    /// <summary>The constant (when <see cref="Var"/> is null).</summary>
    public double Constant { get; }

    /// <summary>The variable name, with an optional leading <c>-</c>; null for a constant.</summary>
    public string? Var { get; }

    /// <summary>True for a variable.</summary>
    public bool IsVariable => Var is not null;

    /// <summary>Parses JSBSim's text: a number, or a property name.</summary>
    /// <param name="text">Text.</param>
    /// <returns>The parameter.</returns>
    public static Param Parse(string text)
    {
        text = text.Trim();
        return TryParseNumber(text, out double v) ? new Param(v) : new Param(text);
    }

    /// <summary>
    /// Parses a number as JSBSim's <c>atof_locale_c</c> accepts it (<c>[+-]digits[.digits][e±digits]</c>, period
    /// decimal point; <c>inf</c> or <c>nan</c> are property names there, so they are here).
    /// </summary>
    /// <param name="text">Text.</param>
    /// <param name="value">The number.</param>
    /// <returns>Whether the text is a number.</returns>
    public static bool TryParseNumber(string text, out double value)
    {
        value = 0;
        return text is not null && JsbsimNumber().IsMatch(text) &&
               double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    [GeneratedRegex(@"^\s*[+-]?(\d+(\.\d*)?|\.\d+)([eE][+-]?\d+)?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex JsbsimNumber();

    /// <inheritdoc/>
    public override string ToString() => Var ?? Constant.ToString("R", CultureInfo.InvariantCulture);
}

/// <summary>
/// An expression: a JSBSim <c>&lt;function&gt;</c> or a FlightGear <c>&lt;expression&gt;</c>, compiled to bytecode by
/// the runtime. JSON forms: a number (constant), a string (variable, <c>-name</c> negated), an array
/// <c>["op", arg…]</c> (operation), <c>{"table": …}</c> (JSBSim table on variables), <c>{"interp": …}</c>
/// (FlightGear <c>&lt;table&gt;</c> of an expression) or <c>{"random": …}</c>/<c>{"urandom": …}</c>.
/// Operation names: the JSBSim ones (<c>product</c>, <c>sum</c>, <c>difference</c>, <c>quotient</c>, <c>ifthen</c>…)
/// and, where FlightGear's arithmetic differs, <c>fg_*</c> ones (<c>fg_div</c>, <c>fg_mod</c>, <c>fg_sqrt</c>…).
/// </summary>
[JsonConverter(typeof(ExprConverter))]
public sealed class Expr
{
    /// <summary>Operation name (null for a constant, variable, table or random leaf).</summary>
    public string? Op { get; set; }

    /// <summary>Arguments of <see cref="Op"/>.</summary>
    public List<Expr> Args { get; set; } = [];

    /// <summary>Constant leaf value.</summary>
    public double? Constant { get; set; }

    /// <summary>Variable leaf (optionally <c>-name</c>).</summary>
    public string? Var { get; set; }

    /// <summary>JSBSim table leaf.</summary>
    public TableSpec? Table { get; set; }

    /// <summary>FlightGear interpolation table of an input expression.</summary>
    public InterpSpec? Interp { get; set; }

    /// <summary>Random leaf.</summary>
    public RandomSpec? Random { get; set; }

    /// <summary>A constant.</summary>
    /// <param name="value">Value.</param>
    /// <returns>The expression.</returns>
    public static Expr Const(double value) => new() { Constant = value };

    /// <summary>A variable.</summary>
    /// <param name="name">Name (optionally <c>-name</c>).</param>
    /// <returns>The expression.</returns>
    public static Expr Variable(string name) => new() { Var = name };

    /// <summary>An operation.</summary>
    /// <param name="op">Operation name.</param>
    /// <param name="args">Arguments.</param>
    /// <returns>The expression.</returns>
    public static Expr Operation(string op, params IEnumerable<Expr> args) => new() { Op = op, Args = [.. args] };
}

/// <summary>
/// A JSBSim table (<c>FGTable</c>): 1D (<see cref="Columns"/> absent), 2D, or nested (3D and more, <see cref="Tables"/>
/// at <see cref="Breakpoints"/> of the last axis). Lookup variables in <see cref="Axes"/>: row, column, table, axis4…
/// </summary>
[JsonConverter(typeof(TableSpecConverter))]
public sealed class TableSpec
{
    /// <summary>Lookup variables (row first); only on the outermost table.</summary>
    public List<string>? Axes { get; set; }

    /// <summary>Row breakpoints.</summary>
    public List<double>? Rows { get; set; }

    /// <summary>Column breakpoints (2D).</summary>
    public List<double>? Columns { get; set; }

    /// <summary>Values: one per row (1D) or row-major (2D).</summary>
    public List<double>? Values { get; set; }

    /// <summary>Breakpoints of the outermost key (nested tables).</summary>
    public List<double>? Breakpoints { get; set; }

    /// <summary>Sub-tables at <see cref="Breakpoints"/>.</summary>
    public List<TableSpec>? Tables { get; set; }
}

/// <summary>
/// FlightGear's interpolation table (<c>SGInterpTable</c>): <see cref="X"/> → <see cref="Y"/>, held at the ends, of an
/// input expression; <see cref="Nearest"/> picks the closest entry instead of interpolating.
/// </summary>
public sealed class InterpSpec
{
    /// <summary>The input.</summary>
    public Expr Input { get; set; } = new();

    /// <summary>Independent values, increasing.</summary>
    public List<double> X { get; set; } = [];

    /// <summary>Dependent values.</summary>
    public List<double> Y { get; set; } = [];

    /// <summary>Nearest-entry mode.</summary>
    public bool? Nearest { get; set; }
}

/// <summary>A random source (JSBSim <c>&lt;random&gt;</c> Gaussian, <c>&lt;urandom&gt;</c> uniform), seeded deterministically.</summary>
public sealed class RandomSpec
{
    /// <summary>Gaussian (true) or uniform (false).</summary>
    public bool Gaussian { get; set; }

    /// <summary>Mean (Gaussian) or lower bound (uniform).</summary>
    public double A { get; set; }

    /// <summary>Standard deviation (Gaussian) or upper bound (uniform).</summary>
    public double B { get; set; }

    /// <summary>Seed (0 = derived from the graph's seed and the block).</summary>
    public ulong Seed { get; set; }
}

/// <summary>
/// A FlightGear input value (<c>simgear::Value</c>): a constant, a variable or an expression, then
/// <c>scale</c>, <c>offset</c>, <c>min</c>, <c>max</c>, <c>period</c> and <c>abs</c>, enabled by an optional
/// condition. JSON: a number, a string (variable) or an object.
/// </summary>
[JsonConverter(typeof(FgValueConverter))]
public sealed class FgValue
{
    /// <summary>Constant value (used when there is neither a variable nor an expression).</summary>
    public double Value { get; set; }

    /// <summary>Variable.</summary>
    public string? Var { get; set; }

    /// <summary>Expression.</summary>
    public Expr? Expression { get; set; }

    /// <summary>Multiplier.</summary>
    public FgValue? Scale { get; set; }

    /// <summary>Offset added after the scale.</summary>
    public FgValue? Offset { get; set; }

    /// <summary>Lower clamp.</summary>
    public FgValue? Min { get; set; }

    /// <summary>Upper clamp.</summary>
    public FgValue? Max { get; set; }

    /// <summary>Periodic normalisation.</summary>
    public FgPeriod? Period { get; set; }

    /// <summary>Absolute value at the end.</summary>
    public bool? Abs { get; set; }

    /// <summary>The value is used only while this condition holds (else the next in the list).</summary>
    public FgCondition? Condition { get; set; }

    /// <summary>True when only <see cref="Value"/> is set.</summary>
    [JsonIgnore]
    public bool IsPlainConstant => Var is null && Expression is null && Scale is null && Offset is null && Min is null &&
                                   Max is null && Period is null && Abs is null && Condition is null;

    /// <summary>True when only <see cref="Var"/> is set.</summary>
    [JsonIgnore]
    public bool IsPlainVariable => Var is not null && Value == 0 && Expression is null && Scale is null && Offset is null &&
                                   Min is null && Max is null && Period is null && Abs is null && Condition is null;
}

/// <summary>
/// A FlightGear condition (<c>SGCondition</c>): <c>and</c>, <c>or</c>, <c>not</c>, a boolean variable, a comparison
/// (<c>lt</c>, <c>le</c>, <c>gt</c>, <c>ge</c>, <c>eq</c>, <c>ne</c>; FlightGear's <c>less-than</c>…<c>not-equals</c>)
/// with an optional precision, or a constant <c>true</c>/<c>false</c>.
/// JSON: <c>{"and": [...]}</c>, <c>{"not": c}</c>, <c>{"var": "x"}</c>, <c>{"eq": [a, b, precision?]}</c>,
/// <c>true</c>, <c>false</c>; operands are numbers, variables (strings) or <c>{"expression": …}</c>.
/// </summary>
[JsonConverter(typeof(FgConditionConverter))]
public sealed class FgCondition
{
    /// <summary><c>and</c>, <c>or</c>, <c>not</c>, <c>var</c>, <c>lt</c>, <c>le</c>, <c>gt</c>, <c>ge</c>, <c>eq</c>, <c>ne</c>, <c>true</c>, <c>false</c>.</summary>
    public string Kind { get; set; } = "and";

    /// <summary>Members of and/or/not.</summary>
    public List<FgCondition> Children { get; set; } = [];

    /// <summary>Variable of a <c>var</c> condition.</summary>
    public string? Var { get; set; }

    /// <summary>Comparison operands: left, right and optional precision.</summary>
    public List<Expr> Operands { get; set; } = [];
}
