namespace WingSim.Core.Mathematics;

/// <summary>
/// Row × column lookup table with clamped bilinear interpolation, evaluated with exactly the arithmetic of JSBSim's
/// <c>FGTable</c> (<c>references/jsbsim/src/math/FGTable.cpp</c>, <c>GetValue(double)</c> and
/// <c>GetValue(double, double)</c>), so a table imported from a JSBSim system file gives the same bits as JSBSim and a
/// switch comparing its output for equality takes the same branch. A table with a single column is JSBSim's 1D table
/// (<see cref="Evaluate(double)"/>). Breakpoints must be strictly increasing. Immutable, allocation-free.
/// </summary>
/// <remarks>
/// The interval search returns the first breakpoint at or above the key, as JSBSim's linear scan does, so a key on an
/// interior breakpoint interpolates on the segment below it with a factor of 1 (which can differ from the tabulated
/// value in the last bit; JSBSim does the same). Outside the breakpoints the end values are held.
/// </remarks>
public sealed class LookupTable2D
{
    private readonly double[] _rows;
    private readonly double[] _columns;
    private readonly double[] _values;

    /// <summary>Creates the table.</summary>
    /// <param name="rows">Row breakpoints (at least one; two or more for interpolation along rows).</param>
    /// <param name="columns">Column breakpoints (one for a 1D table).</param>
    /// <param name="values">Values, row-major: <c>values[r * columns.Length + c]</c>.</param>
    public LookupTable2D(ReadOnlySpan<double> rows, ReadOnlySpan<double> columns, ReadOnlySpan<double> values)
    {
        if (rows.Length < 1 || columns.Length < 1)
            throw new ArgumentException("A table needs at least one row and one column.");
        if (values.Length != rows.Length * columns.Length)
            throw new ArgumentException($"A {rows.Length}×{columns.Length} table needs {rows.Length * columns.Length} values, not {values.Length}.");
        if (columns.Length == 1 && rows.Length < 2)
            throw new ArgumentException("A 1D table needs at least two rows.");
        for (int i = 1; i < rows.Length; i++)
            if (rows[i] <= rows[i - 1])
                throw new ArgumentException("Table row breakpoints must be strictly increasing.");
        for (int i = 1; i < columns.Length; i++)
            if (columns[i] <= columns[i - 1])
                throw new ArgumentException("Table column breakpoints must be strictly increasing.");
        _rows = rows.ToArray();
        _columns = columns.ToArray();
        _values = values.ToArray();
    }

    /// <summary>Creates a 1D table (one column).</summary>
    /// <param name="x">Breakpoints.</param>
    /// <param name="y">Values.</param>
    /// <returns>The table.</returns>
    public static LookupTable2D OneDimensional(ReadOnlySpan<double> x, ReadOnlySpan<double> y) => new(x, [0.0], y);

    /// <summary>Number of row breakpoints.</summary>
    public int RowCount => _rows.Length;

    /// <summary>Number of column breakpoints (1 for a 1D table).</summary>
    public int ColumnCount => _columns.Length;

    /// <summary>True for a single-column (1D) table.</summary>
    public bool IsOneDimensional => _columns.Length == 1;

    /// <summary>Row breakpoints.</summary>
    public ReadOnlySpan<double> Rows => _rows;

    /// <summary>Column breakpoints.</summary>
    public ReadOnlySpan<double> Columns => _columns;

    /// <summary>Values, row-major.</summary>
    public ReadOnlySpan<double> Values => _values;

    /// <summary>1D lookup on the first column (JSBSim <c>FGTable::GetValue(double)</c>).</summary>
    /// <param name="key">Row key.</param>
    /// <returns>Interpolated value, end values held outside the breakpoints.</returns>
    public double Evaluate(double key)
    {
        int n = _rows.Length;
        int stride = _columns.Length;
        if (key <= _rows[0])
            return _values[0];
        if (key >= _rows[n - 1])
            return _values[(n - 1) * stride];
        int r = FirstAtOrAbove(_rows, key, 1);
        double x0 = _rows[r - 1];
        double span = _rows[r] - x0;
        double factor = (key - x0) / span;
        double y0 = _values[(r - 1) * stride];
        return factor * (_values[r * stride] - y0) + y0;
    }

    /// <summary>2D lookup (JSBSim <c>FGTable::GetValue(double, double)</c>); a 1D table ignores the column key.</summary>
    /// <param name="rowKey">Row key.</param>
    /// <param name="columnKey">Column key.</param>
    /// <returns>Interpolated value, clamped to the table's edges.</returns>
    public double Evaluate(double rowKey, double columnKey)
    {
        int nCols = _columns.Length;
        if (nCols == 1)
            return Evaluate(rowKey);
        // JSBSim scans c = 2..nCols (1-based) while the column key is above; 0-based: c = 1..nCols-1.
        int c = 1;
        while (_columns[c] < columnKey && c < nCols - 1)
            c++;
        double x0 = _columns[c - 1];
        double span = _columns[c] - x0;
        double cFactor = Math.Clamp((columnKey - x0) / span, 0.0, 1.0);
        int nRows = _rows.Length;
        if (nRows == 1)
        {
            double y0 = _values[c - 1];
            return cFactor * (_values[c] - y0) + y0;
        }
        int r = 1;
        while (_rows[r] < rowKey && r < nRows - 1)
            r++;
        x0 = _rows[r - 1];
        span = _rows[r] - x0;
        double rFactor = Math.Clamp((rowKey - x0) / span, 0.0, 1.0);
        int lo = (r - 1) * nCols, hi = r * nCols;
        double col1 = rFactor * _values[hi + c - 1] + (1.0 - rFactor) * _values[lo + c - 1];
        double col2 = rFactor * _values[hi + c] + (1.0 - rFactor) * _values[lo + c];
        return cFactor * (col2 - col1) + col1;
    }

    /// <summary>Index of the first breakpoint at or above <paramref name="key"/>, searching from <paramref name="start"/>.</summary>
    private static int FirstAtOrAbove(double[] breakpoints, double key, int start)
    {
        // Lower bound by bisection: the same interval as JSBSim's linear scan, in O(log n).
        int lo = start, hi = breakpoints.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (breakpoints[mid] < key)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }
}

/// <summary>
/// A table of three or more dimensions as JSBSim nests them: 2D (or lower-dimension nested) sub-tables at breakpoints of
/// the outermost key (<c>&lt;tableData breakPoint="…"&gt;</c>), interpolated linearly between the two bracketing
/// sub-tables and held at the ends (<c>FGTable::GetValue(const double*)</c>, bit-exact). Immutable, allocation-free.
/// </summary>
public sealed class LookupTableNd
{
    private readonly double[] _breakpoints;
    private readonly LookupTable2D[]? _leaves;
    private readonly LookupTableNd[]? _children;

    /// <summary>A 3D table: 2D sub-tables at the breakpoints of the third key.</summary>
    /// <param name="breakpoints">Breakpoints of the outermost key, strictly increasing.</param>
    /// <param name="tables">One 2D table per breakpoint.</param>
    public LookupTableNd(ReadOnlySpan<double> breakpoints, IReadOnlyList<LookupTable2D> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        Validate(breakpoints, tables.Count);
        _breakpoints = breakpoints.ToArray();
        _leaves = [.. tables];
        Dimensions = 3;
    }

    /// <summary>A table of four or more dimensions: (N−1)-dimensional sub-tables at the breakpoints of the N-th key.</summary>
    /// <param name="breakpoints">Breakpoints of the outermost key, strictly increasing.</param>
    /// <param name="tables">One sub-table per breakpoint, all of the same dimension.</param>
    public LookupTableNd(ReadOnlySpan<double> breakpoints, IReadOnlyList<LookupTableNd> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        Validate(breakpoints, tables.Count);
        int inner = tables[0].Dimensions;
        foreach (var t in tables)
            if (t.Dimensions != inner)
                throw new ArgumentException("Nested tables must all have the same dimension.");
        _breakpoints = breakpoints.ToArray();
        _children = [.. tables];
        Dimensions = inner + 1;
    }

    /// <summary>Number of keys.</summary>
    public int Dimensions { get; }

    /// <summary>Breakpoints of the outermost key.</summary>
    public ReadOnlySpan<double> Breakpoints => _breakpoints;

    /// <summary>The 2D sub-tables of a 3D table (null otherwise).</summary>
    public IReadOnlyList<LookupTable2D>? Leaves => _leaves;

    /// <summary>The sub-tables of a table of four or more dimensions (null otherwise).</summary>
    public IReadOnlyList<LookupTableNd>? Children => _children;

    /// <summary>Interpolated value; <paramref name="keys"/> = row, column, table, … (at least <see cref="Dimensions"/>).</summary>
    /// <param name="keys">Lookup keys, innermost first.</param>
    /// <returns>Interpolated value.</returns>
    public double Evaluate(ReadOnlySpan<double> keys)
    {
        double outer = keys[Dimensions - 1];
        int n = _breakpoints.Length;
        if (outer <= _breakpoints[0])
            return Sub(0, keys);
        if (outer >= _breakpoints[n - 1])
            return Sub(n - 1, keys);
        int r = 1;
        while (_breakpoints[r] < outer)
            r++;
        double x0 = _breakpoints[r - 1];
        double span = _breakpoints[r] - x0;
        double factor = (outer - x0) / span;
        double y0 = Sub(r - 1, keys);
        return factor * (Sub(r, keys) - y0) + y0;
    }

    private double Sub(int index, ReadOnlySpan<double> keys) =>
        _leaves is not null ? _leaves[index].Evaluate(keys[0], keys[1]) : _children![index].Evaluate(keys);

    private static void Validate(ReadOnlySpan<double> breakpoints, int tables)
    {
        if (breakpoints.Length < 1 || breakpoints.Length != tables)
            throw new ArgumentException("A nested table needs one sub-table per breakpoint.");
        for (int i = 1; i < breakpoints.Length; i++)
            if (breakpoints[i] <= breakpoints[i - 1])
                throw new ArgumentException("Nested table breakpoints must be strictly increasing.");
    }
}
