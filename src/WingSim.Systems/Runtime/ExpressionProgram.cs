using WingSim.Core.Mathematics;
using WingSim.Sdk.Variables;
using WingSim.Systems.Document;

namespace WingSim.Systems.Runtime;

/// <summary>Operations of the expression bytecode. An operation is followed by its immediate operands in the code.</summary>
internal enum ExprOp
{
    Return,
    Const,          // k
    Var,            // bus index
    NegVar,         // bus index
    Sum,            // n
    Product,        // n
    Difference,     // n
    Min,            // n
    Max,            // n
    Avg,            // n
    Quotient,
    Pow,
    Atan2,
    Fmod,
    IntMod,
    RoundMultiple,
    Lt,
    Le,
    Gt,
    Ge,
    Eq,
    Ne,
    Abs,
    Sin,
    Cos,
    Tan,
    Asin,
    Acos,
    Atan,
    Exp,
    Floor,
    Ceil,
    Sqrt,
    Ln,
    Log10,
    Log2,
    Sign,
    ToRadians,
    ToDegrees,
    Fraction,
    Integer,
    Round,
    Not,
    Jump,           // target
    JumpIfFalse,    // target (pops; JSBSim GetBinary)
    JumpIfTrue,     // target (pops)
    Pop,
    Switch,         // n (index + n values on the stack)
    Interpolate1D,  // n
    Table,          // table index
    FgInterp,       // interp index (pops input)
    FgDiv,
    FgMod,
    FgSqrt,
    FgLog,
    FgLog10,
    Sqr,
    Sinh,
    Cosh,
    Tanh,
    Clip,           // k(min), k(max) (pops input)
    FgCompare,      // kind, hasPrecision (pops left, right[, precision])
    VarBool,        // bus index
    BoolNot,
    Random,         // rng slot, k(a), k(b), gaussian
    CmpVarConst,    // cmp, var, negate, k → 0/1
    CmpVarVar,      // cmp, var, negate, var2, negate2 → 0/1
    CmpVarConstJump, // cmp, var, negate, k, jump-when (0/1), target
    CmpVarVarJump,  // cmp, var, negate, var2, negate2, jump-when, target
}

/// <summary>JSBSim's comparisons (<c>FGCondition</c>), fused into the compare opcodes.</summary>
internal enum JsbCompare
{
    Eq,
    Ne,
    Lt,
    Le,
    Gt,
    Ge,
}

/// <summary>
/// The compiled expressions and conditions of a systems graph: a flat <c>int</c> code array with immediate operands, a
/// constant pool, the tables, and one evaluation stack sized at compile time (research 14 A2 §3.2: no trees of objects
/// and no delegates per node). Operations reproduce JSBSim's <c>FGFunction</c> and FlightGear's <c>SGExpression</c>
/// arithmetic, operation by operation, so the same inputs give the same bits.
/// </summary>
internal sealed class ExpressionProgram
{
    private readonly List<int> _code = [];
    private readonly List<double> _constants = [];
    private readonly List<CompiledTable> _tables = [];
    private readonly List<FgInterpTable> _interps = [];
    private readonly List<ulong> _rngSeeds = [];
    private int[] _codeArray = [];
    private double[] _k = [];
    private CompiledTable[] _tableArray = [];
    private FgInterpTable[] _interpArray = [];
    private ulong[] _rng = [];
    private double[] _stack = [];
    private double[] _keys = new double[8];
    private int _depth, _maxDepth;

    /// <summary>JSBSim's binary threshold (<c>GetBinary</c>): |x| below it is false.</summary>
    private const double BinaryEpsilon = 1e-9;

    public int CodeLength => _code.Count;

    // ---- emission ---------------------------------------------------------------------------------------------------

    /// <summary>Starts an expression; returns its entry point.</summary>
    public int Begin()
    {
        _depth = 0;
        return _code.Count;
    }

    /// <summary>Ends an expression (its value is on the stack).</summary>
    public void End()
    {
        _code.Add((int)ExprOp.Return);
        if (_depth != 1)
            throw new InvalidOperationException($"Expression leaves {_depth} values on the stack.");
    }

    public void EmitConst(double value)
    {
        _code.Add((int)ExprOp.Const);
        _code.Add(AddConstant(value));
        Push(1);
    }

    public void EmitVar(int busIndex, bool negate)
    {
        _code.Add((int)(negate ? ExprOp.NegVar : ExprOp.Var));
        _code.Add(busIndex);
        Push(1);
    }

    public void EmitVarBool(int busIndex)
    {
        _code.Add((int)ExprOp.VarBool);
        _code.Add(busIndex);
        Push(1);
    }

    public void EmitNary(ExprOp op, int count)
    {
        _code.Add((int)op);
        _code.Add(count);
        Push(1 - count);
    }

    public void EmitBinary(ExprOp op)
    {
        _code.Add((int)op);
        Push(-1);
    }

    public void EmitUnary(ExprOp op) => _code.Add((int)op);

    public void EmitPop()
    {
        _code.Add((int)ExprOp.Pop);
        Push(-1);
    }

    /// <summary>Emits a jump with an unresolved target; returns the slot to patch.</summary>
    public int EmitJump(ExprOp op)
    {
        _code.Add((int)op);
        _code.Add(-1);
        if (op != ExprOp.Jump)
            Push(-1);
        return _code.Count - 1;
    }

    /// <summary>Patches a jump slot to the current position.</summary>
    public void Patch(int slot) => _code[slot] = _code.Count;

    /// <summary>The stack depth tracked by the emitter (branches restore it explicitly).</summary>
    public int Depth
    {
        get => _depth;
        set => _depth = value;
    }

    /// <summary>A JSBSim leaf comparison pushing 0/1 (one dispatch instead of three).</summary>
    public void EmitCompareLeaf(JsbCompare cmp, int left, bool negateLeft, int right, bool negateRight, bool rightIsVar, double constant)
    {
        if (rightIsVar)
        {
            _code.Add((int)ExprOp.CmpVarVar);
            _code.Add((int)cmp);
            _code.Add(left);
            _code.Add(negateLeft ? 1 : 0);
            _code.Add(right);
            _code.Add(negateRight ? 1 : 0);
        }
        else
        {
            _code.Add((int)ExprOp.CmpVarConst);
            _code.Add((int)cmp);
            _code.Add(left);
            _code.Add(negateLeft ? 1 : 0);
            _code.Add(AddConstant(constant));
        }
        Push(1);
    }

    /// <summary>A JSBSim leaf comparison that jumps when its result equals <paramref name="jumpWhen"/>; returns the slot to patch.</summary>
    public int EmitCompareLeafJump(JsbCompare cmp, int left, bool negateLeft, int right, bool negateRight, bool rightIsVar, double constant, bool jumpWhen)
    {
        if (rightIsVar)
        {
            _code.Add((int)ExprOp.CmpVarVarJump);
            _code.Add((int)cmp);
            _code.Add(left);
            _code.Add(negateLeft ? 1 : 0);
            _code.Add(right);
            _code.Add(negateRight ? 1 : 0);
        }
        else
        {
            _code.Add((int)ExprOp.CmpVarConstJump);
            _code.Add((int)cmp);
            _code.Add(left);
            _code.Add(negateLeft ? 1 : 0);
            _code.Add(AddConstant(constant));
        }
        _code.Add(jumpWhen ? 1 : 0);
        _code.Add(-1);
        return _code.Count - 1;
    }

    public void EmitTable(CompiledTable table)
    {
        _code.Add((int)ExprOp.Table);
        _code.Add(_tables.Count);
        _tables.Add(table);
        if (table.Axes.Length > _keys.Length)
            _keys = new double[table.Axes.Length];
        Push(1);
    }

    public void EmitInterp(FgInterpTable table)
    {
        _code.Add((int)ExprOp.FgInterp);
        _code.Add(_interps.Count);
        _interps.Add(table);
    }

    public void EmitClip(double min, double max)
    {
        _code.Add((int)ExprOp.Clip);
        _code.Add(AddConstant(min));
        _code.Add(AddConstant(max));
    }

    public void EmitCompare(FgCompareKind kind, bool precision)
    {
        _code.Add((int)ExprOp.FgCompare);
        _code.Add((int)kind);
        _code.Add(precision ? 1 : 0);
        Push(precision ? -2 : -1);
    }

    public void EmitRandom(bool gaussian, double a, double b, ulong seed)
    {
        _code.Add((int)ExprOp.Random);
        _code.Add(_rngSeeds.Count);
        _code.Add(AddConstant(a));
        _code.Add(AddConstant(b));
        _code.Add(gaussian ? 1 : 0);
        _rngSeeds.Add(seed == 0 ? 0x9E37_79B9_7F4A_7C15UL ^ (ulong)_rngSeeds.Count * 0xBF58_476D_1CE4_E5B9UL : seed);
        Push(1);
    }

    private int AddConstant(double value)
    {
        _constants.Add(value);
        return _constants.Count - 1;
    }

    private void Push(int delta)
    {
        _depth += delta;
        if (_depth > _maxDepth)
            _maxDepth = _depth;
    }

    /// <summary>Freezes the program into arrays (after the last emission).</summary>
    public void Seal()
    {
        _codeArray = [.. _code];
        _k = [.. _constants];
        _tableArray = [.. _tables];
        _interpArray = [.. _interps];
        _rng = [.. _rngSeeds];
        _stack = new double[Math.Max(16, _maxDepth + 4)];
    }

    /// <summary>Restarts every random source from its seed (a reset is a new flight with the same draws).</summary>
    public void ResetRandom()
    {
        for (int i = 0; i < _rng.Length; i++)
            _rng[i] = _rngSeeds[i];
    }

    // ---- evaluation ---------------------------------------------------------------------------------------------------

    /// <summary>Evaluates the expression at <paramref name="entry"/>. Allocation-free.</summary>
    public double Evaluate(int entry, double[] v)
    {
        int[] code = _codeArray;
        double[] k = _k;
        double[] s = _stack;
        int sp = 0;
        int pc = entry;
        while (true)
        {
            var op = (ExprOp)code[pc++];
            switch (op)
            {
                case ExprOp.Return:
                    return s[sp - 1];
                case ExprOp.Const:
                    s[sp++] = k[code[pc++]];
                    break;
                case ExprOp.Var:
                    s[sp++] = v[code[pc++]];
                    break;
                case ExprOp.NegVar:
                    s[sp++] = v[code[pc++]] * -1.0;
                    break;
                case ExprOp.VarBool:
                    s[sp++] = v[code[pc++]] != 0 ? 1.0 : 0.0;
                    break;
                case ExprOp.Sum:
                {
                    int n = code[pc++];
                    int b = sp - n;
                    double t = 0.0;
                    for (int i = b; i < sp; i++)
                        t += s[i];
                    sp = b;
                    s[sp++] = t;
                    break;
                }
                case ExprOp.Product:
                {
                    int n = code[pc++];
                    int b = sp - n;
                    double t = 1.0;
                    for (int i = b; i < sp; i++)
                        t *= s[i];
                    sp = b;
                    s[sp++] = t;
                    break;
                }
                case ExprOp.Difference:
                {
                    int n = code[pc++];
                    int b = sp - n;
                    double t = s[b];
                    for (int i = b + 1; i < sp; i++)
                        t -= s[i];
                    sp = b;
                    s[sp++] = t;
                    break;
                }
                case ExprOp.Min:
                {
                    int n = code[pc++];
                    int b = sp - n;
                    double t = double.PositiveInfinity;
                    for (int i = b; i < sp; i++)
                        if (s[i] < t)
                            t = s[i];
                    sp = b;
                    s[sp++] = t;
                    break;
                }
                case ExprOp.Max:
                {
                    int n = code[pc++];
                    int b = sp - n;
                    double t = double.NegativeInfinity;
                    for (int i = b; i < sp; i++)
                        if (s[i] > t)
                            t = s[i];
                    sp = b;
                    s[sp++] = t;
                    break;
                }
                case ExprOp.Avg:
                {
                    int n = code[pc++];
                    int b = sp - n;
                    double t = 0.0;
                    for (int i = b; i < sp; i++)
                        t += s[i];
                    sp = b;
                    s[sp++] = t / n;
                    break;
                }
                case ExprOp.Quotient:
                {
                    double y = s[--sp];
                    s[sp - 1] = y != 0.0 ? s[sp - 1] / y : double.PositiveInfinity;
                    break;
                }
                case ExprOp.Pow:
                {
                    double y = s[--sp];
                    s[sp - 1] = Math.Pow(s[sp - 1], y);
                    break;
                }
                case ExprOp.Atan2:
                {
                    double y = s[--sp];
                    s[sp - 1] = Math.Atan2(s[sp - 1], y);
                    break;
                }
                case ExprOp.Fmod:
                {
                    double y = s[--sp];
                    s[sp - 1] = y != 0.0 ? s[sp - 1] % y : double.PositiveInfinity;
                    break;
                }
                case ExprOp.IntMod:
                {
                    int y = (int)s[--sp];
                    int x = (int)s[sp - 1];
                    // JSBSim: static_cast<int>(a) % static_cast<int>(b); a zero divisor is undefined there, 0 here.
                    s[sp - 1] = y != 0 ? x % y : 0.0;
                    break;
                }
                case ExprOp.RoundMultiple:
                {
                    double m = s[--sp];
                    s[sp - 1] = Math.Round(s[sp - 1] / m, MidpointRounding.AwayFromZero) * m;
                    break;
                }
                case ExprOp.Lt:
                {
                    double y = s[--sp];
                    s[sp - 1] = s[sp - 1] < y ? 1.0 : 0.0;
                    break;
                }
                case ExprOp.Le:
                {
                    double y = s[--sp];
                    s[sp - 1] = s[sp - 1] <= y ? 1.0 : 0.0;
                    break;
                }
                case ExprOp.Gt:
                {
                    double y = s[--sp];
                    s[sp - 1] = s[sp - 1] > y ? 1.0 : 0.0;
                    break;
                }
                case ExprOp.Ge:
                {
                    double y = s[--sp];
                    s[sp - 1] = s[sp - 1] >= y ? 1.0 : 0.0;
                    break;
                }
                case ExprOp.Eq:
                {
                    double y = s[--sp];
                    s[sp - 1] = s[sp - 1] == y ? 1.0 : 0.0;
                    break;
                }
                case ExprOp.Ne:
                {
                    double y = s[--sp];
                    s[sp - 1] = s[sp - 1] != y ? 1.0 : 0.0;
                    break;
                }
                case ExprOp.Abs:
                    s[sp - 1] = Math.Abs(s[sp - 1]);
                    break;
                case ExprOp.Sin:
                    s[sp - 1] = Math.Sin(s[sp - 1]);
                    break;
                case ExprOp.Cos:
                    s[sp - 1] = Math.Cos(s[sp - 1]);
                    break;
                case ExprOp.Tan:
                    s[sp - 1] = Math.Tan(s[sp - 1]);
                    break;
                case ExprOp.Asin:
                    s[sp - 1] = Math.Asin(s[sp - 1]);
                    break;
                case ExprOp.Acos:
                    s[sp - 1] = Math.Acos(s[sp - 1]);
                    break;
                case ExprOp.Atan:
                    s[sp - 1] = Math.Atan(s[sp - 1]);
                    break;
                case ExprOp.Exp:
                    s[sp - 1] = Math.Exp(s[sp - 1]);
                    break;
                case ExprOp.Floor:
                    s[sp - 1] = Math.Floor(s[sp - 1]);
                    break;
                case ExprOp.Ceil:
                    s[sp - 1] = Math.Ceiling(s[sp - 1]);
                    break;
                case ExprOp.Sqrt:
                {
                    double x = s[sp - 1];
                    s[sp - 1] = x >= 0.0 ? Math.Sqrt(x) : double.NegativeInfinity;
                    break;
                }
                case ExprOp.Ln:
                {
                    double x = s[sp - 1];
                    s[sp - 1] = x > 0.0 ? Math.Log(x) : double.NegativeInfinity;
                    break;
                }
                case ExprOp.Log10:
                {
                    double x = s[sp - 1];
                    s[sp - 1] = x > 0.0 ? Math.Log10(x) : double.NegativeInfinity;
                    break;
                }
                case ExprOp.Log2:
                {
                    double x = s[sp - 1];
                    s[sp - 1] = x > 0.0 ? Math.Log10(x) * (1.0 / Math.Log10(2.0)) : double.NegativeInfinity;
                    break;
                }
                case ExprOp.Sign:
                    s[sp - 1] = s[sp - 1] < 0.0 ? -1.0 : 1.0;
                    break;
                case ExprOp.ToRadians:
                    s[sp - 1] = s[sp - 1] * Math.PI / 180.0;
                    break;
                case ExprOp.ToDegrees:
                    s[sp - 1] = s[sp - 1] * 180.0 / Math.PI;
                    break;
                case ExprOp.Fraction:
                {
                    double x = s[sp - 1];
                    s[sp - 1] = x - Math.Truncate(x);
                    break;
                }
                case ExprOp.Integer:
                    s[sp - 1] = Math.Truncate(s[sp - 1]);
                    break;
                case ExprOp.Round:
                    s[sp - 1] = Math.Round(s[sp - 1], MidpointRounding.AwayFromZero);
                    break;
                case ExprOp.Not:
                    s[sp - 1] = Math.Abs(s[sp - 1]) < BinaryEpsilon ? 1.0 : 0.0;
                    break;
                case ExprOp.BoolNot:
                    s[sp - 1] = s[sp - 1] != 0 ? 0.0 : 1.0;
                    break;
                case ExprOp.Jump:
                    pc = code[pc];
                    break;
                case ExprOp.JumpIfFalse:
                {
                    int target = code[pc++];
                    if (Math.Abs(s[--sp]) < BinaryEpsilon)
                        pc = target;
                    break;
                }
                case ExprOp.JumpIfTrue:
                {
                    int target = code[pc++];
                    if (Math.Abs(s[--sp]) >= BinaryEpsilon)
                        pc = target;
                    break;
                }
                case ExprOp.Pop:
                    sp--;
                    break;
                case ExprOp.Switch:
                {
                    int n = code[pc++];
                    int b = sp - n - 1;
                    double index = s[b];
                    // JSBSim throws on a negative or out-of-range index; the last value is held here instead.
                    int i = index < 0.0 ? 0 : (int)(index + 0.5);
                    if (i >= n)
                        i = n - 1;
                    double selected = s[b + 1 + i];
                    sp = b;
                    s[sp++] = selected;
                    break;
                }
                case ExprOp.Interpolate1D:
                {
                    int n = code[pc++];
                    int b = sp - n;
                    s[b] = Interpolate1D(s, b, n);
                    sp = b + 1;
                    break;
                }
                case ExprOp.Table:
                {
                    var t = _tableArray[code[pc++]];
                    s[sp++] = t.Evaluate(v, _keys);
                    break;
                }
                case ExprOp.FgInterp:
                    s[sp - 1] = _interpArray[code[pc++]].Evaluate(s[sp - 1]);
                    break;
                case ExprOp.FgDiv:
                {
                    double y = s[--sp];
                    s[sp - 1] = s[sp - 1] / y;
                    break;
                }
                case ExprOp.FgMod:
                {
                    double y = s[--sp];
                    s[sp - 1] = s[sp - 1] % y;
                    break;
                }
                case ExprOp.FgSqrt:
                    s[sp - 1] = Math.Sqrt(s[sp - 1]);
                    break;
                case ExprOp.FgLog:
                    s[sp - 1] = Math.Log(s[sp - 1]);
                    break;
                case ExprOp.FgLog10:
                    s[sp - 1] = Math.Log10(s[sp - 1]);
                    break;
                case ExprOp.Sqr:
                    s[sp - 1] = s[sp - 1] * s[sp - 1];
                    break;
                case ExprOp.Sinh:
                    s[sp - 1] = Math.Sinh(s[sp - 1]);
                    break;
                case ExprOp.Cosh:
                    s[sp - 1] = Math.Cosh(s[sp - 1]);
                    break;
                case ExprOp.Tanh:
                    s[sp - 1] = Math.Tanh(s[sp - 1]);
                    break;
                case ExprOp.Clip:
                {
                    double lo = k[code[pc++]], hi = k[code[pc++]];
                    double x = s[sp - 1];
                    s[sp - 1] = x < lo ? lo : x > hi ? hi : x;
                    break;
                }
                case ExprOp.FgCompare:
                {
                    var kind = (FgCompareKind)code[pc++];
                    bool hasPrecision = code[pc++] != 0;
                    double e = hasPrecision ? Math.Abs(s[--sp] / 2.0) : 0.0;
                    double right = s[--sp];
                    double left = s[sp - 1];
                    s[sp - 1] = FgCompare(kind, left, right, e) ? 1.0 : 0.0;
                    break;
                }
                case ExprOp.Random:
                {
                    int slot = code[pc++];
                    double a = k[code[pc++]], b = k[code[pc++]];
                    bool gaussian = code[pc++] != 0;
                    s[sp++] = gaussian ? NextGaussian(ref _rng[slot]) * b + a : NextUniform(ref _rng[slot]) * 0.5 * (b - a) + 0.5 * (b + a);
                    break;
                }
                case ExprOp.CmpVarConst:
                {
                    var cmp = (JsbCompare)code[pc];
                    double a = code[pc + 2] != 0 ? v[code[pc + 1]] * -1.0 : v[code[pc + 1]];
                    s[sp++] = Compare(cmp, a, k[code[pc + 3]]) ? 1.0 : 0.0;
                    pc += 4;
                    break;
                }
                case ExprOp.CmpVarVar:
                {
                    var cmp = (JsbCompare)code[pc];
                    double a = code[pc + 2] != 0 ? v[code[pc + 1]] * -1.0 : v[code[pc + 1]];
                    double b = code[pc + 4] != 0 ? v[code[pc + 3]] * -1.0 : v[code[pc + 3]];
                    s[sp++] = Compare(cmp, a, b) ? 1.0 : 0.0;
                    pc += 5;
                    break;
                }
                case ExprOp.CmpVarConstJump:
                {
                    var cmp = (JsbCompare)code[pc];
                    double a = code[pc + 2] != 0 ? v[code[pc + 1]] * -1.0 : v[code[pc + 1]];
                    bool result = Compare(cmp, a, k[code[pc + 3]]);
                    pc = result == (code[pc + 4] != 0) ? code[pc + 5] : pc + 6;
                    break;
                }
                case ExprOp.CmpVarVarJump:
                {
                    var cmp = (JsbCompare)code[pc];
                    double a = code[pc + 2] != 0 ? v[code[pc + 1]] * -1.0 : v[code[pc + 1]];
                    double b = code[pc + 4] != 0 ? v[code[pc + 3]] * -1.0 : v[code[pc + 3]];
                    bool result = Compare(cmp, a, b);
                    pc = result == (code[pc + 5] != 0) ? code[pc + 6] : pc + 7;
                    break;
                }
                default:
                    throw new InvalidOperationException($"Bad opcode {op} at {pc - 1}.");
            }
        }
    }

    /// <summary>FGCondition::Evaluate's comparisons (IEEE: any comparison with NaN is false except ne).</summary>
    private static bool Compare(JsbCompare cmp, double a, double b) => cmp switch
    {
        JsbCompare.Eq => a == b,
        JsbCompare.Ne => a != b,
        JsbCompare.Lt => a < b,
        JsbCompare.Le => a <= b,
        JsbCompare.Gt => a > b,
        _ => a >= b,
    };

    /// <summary>JSBSim <c>interpolate1d</c>: x, then (x, y) pairs; held at the ends; bisection like JSBSim's.</summary>
    private static double Interpolate1D(double[] s, int b, int n)
    {
        double x = s[b];
        double xmin = s[b + 1];
        double ymin = s[b + 2];
        if (x <= xmin)
            return ymin;
        double xmax = s[b + n - 2];
        double ymax = s[b + n - 1];
        if (x >= xmax)
            return ymax;
        int nmin = 0;
        int nmax = (n - 3) / 2;
        while (nmax - nmin > 1)
        {
            int m = (nmax - nmin) / 2 + nmin;
            double xm = s[b + 2 * m + 1];
            double ym = s[b + 2 * m + 2];
            if (x < xm)
            {
                xmax = xm;
                ymax = ym;
                nmax = m;
            }
            else if (x > xm)
            {
                xmin = xm;
                ymin = ym;
                nmin = m;
            }
            else
            {
                return ym;
            }
        }
        return ymin + (x - xmin) * (ymax - ymin) / (xmax - xmin);
    }

    /// <summary>SimGear's <c>doComp</c> for doubles with FlightGear's reversed forms (<c>le</c> = not greater…).</summary>
    internal static bool FgCompare(FgCompareKind kind, double left, double right, double epsilon)
    {
        double d = left - right;
        int cmp = d < -epsilon ? -1 : d > epsilon ? 1 : 0;
        return kind switch
        {
            FgCompareKind.Lt => cmp == -1,
            FgCompareKind.Gt => cmp == 1,
            FgCompareKind.Eq => cmp == 0,
            FgCompareKind.Le => cmp != 1,
            FgCompareKind.Ge => cmp != -1,
            FgCompareKind.Ne => cmp != 0,
            _ => false,
        };
    }

    /// <summary>xorshift64* uniform in [-1, 1) (JSBSim's uniform generator spans [-1, 1]).</summary>
    internal static double NextUniform(ref ulong state)
    {
        state ^= state >> 12;
        state ^= state << 25;
        state ^= state >> 27;
        double u = ((state * 0x2545_F491_4F6C_DD1DUL) >> 11) * (1.0 / (1UL << 53));
        return 2.0 * u - 1.0;
    }

    /// <summary>Box–Muller standard normal on the xorshift stream.</summary>
    internal static double NextGaussian(ref ulong state)
    {
        double u1 = Math.Max(0.5 * (NextUniform(ref state) + 1.0), 1e-300);
        double u2 = 0.5 * (NextUniform(ref state) + 1.0);
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}

/// <summary>FlightGear comparison kinds.</summary>
internal enum FgCompareKind
{
    Lt,
    Le,
    Gt,
    Ge,
    Eq,
    Ne,
}

/// <summary>A JSBSim table bound to its lookup variables.</summary>
internal sealed class CompiledTable
{
    private readonly LookupTable2D? _flat;
    private readonly LookupTableNd? _nested;

    public CompiledTable(LookupTable2D table, int[] axes, double[] signs)
    {
        _flat = table;
        Axes = axes;
        Signs = signs;
    }

    public CompiledTable(LookupTableNd table, int[] axes, double[] signs)
    {
        _nested = table;
        Axes = axes;
        Signs = signs;
    }

    /// <summary>Bus indices of the row, column, table… keys.</summary>
    public int[] Axes { get; }

    /// <summary>Sign of each key (JSBSim's <c>-property</c>).</summary>
    public double[] Signs { get; }

    public double Evaluate(double[] v, double[] keys)
    {
        if (_flat is { } flat)
        {
            double row = v[Axes[0]] * Signs[0];
            return flat.IsOneDimensional || Axes.Length < 2 ? flat.Evaluate(row) : flat.Evaluate(row, v[Axes[1]] * Signs[1]);
        }
        for (int i = 0; i < Axes.Length; i++)
            keys[i] = v[Axes[i]] * Signs[i];
        return _nested!.Evaluate(keys.AsSpan(0, Axes.Length));
    }
}

/// <summary>
/// FlightGear's <c>SGInterpTable</c> (<c>simgear/math/interpolater.cxx</c>): entries sorted by key (duplicates resolved by
/// the importer, last wins), held outside, linear in between with SimGear's operation order, or nearest entry.
/// </summary>
internal sealed class FgInterpTable(double[] x, double[] y, bool nearest)
{
    public double Evaluate(double v)
    {
        int n = x.Length;
        // upper_bound: the first key strictly above v.
        int up = 0;
        while (up < n && x[up] <= v)
            up++;
        if (up == 0)
            return y[0];
        if (up == n)
            return y[n - 1];
        int lo = up - 1;
        if (nearest)
            return v - x[lo] < x[up] - v ? y[lo] : y[up];
        return y[lo] + (y[up] - y[lo]) * (v - x[lo]) / (x[up] - x[lo]);
    }
}
