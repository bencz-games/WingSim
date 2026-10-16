using WingSim.Core.Mathematics;
using WingSim.Sdk.Variables;
using WingSim.Systems.Document;

namespace WingSim.Systems.Runtime;

public sealed partial class SystemGraph
{
    /// <summary>Builds the flat program from the documents (load time; allocates freely).</summary>
    private sealed class Builder(VariableBus bus, ExpressionProgram program, ulong seed)
    {
        public readonly List<Block> Blocks = [];
        public readonly List<ChannelRun> Channels = [];
        public readonly List<DocumentRun> Docs = [];
        public readonly List<int> Outs = [];
        public readonly List<int> InVar = [];
        public readonly List<double> InSign = [];
        public readonly List<int> PVar = [];
        public readonly List<double> PSign = [];
        public readonly List<double> PConst = [];
        public readonly List<double> State = [];
        public readonly List<ulong> Rng = [];
        public readonly SortedSet<string> Missing = new(StringComparer.Ordinal);
        public readonly SideData Side = new();
        public string Context = "";

        /// <summary>Variables the block being compiled reads (its outputs excluded), when recording.</summary>
        public List<int>? Reads;

        /// <summary>The block being compiled draws random numbers (never memoised).</summary>
        public bool UsesRandom;

        public (int Index, double Sign) Resolve(string name)
        {
            bool negate = name.Length > 1 && name[0] == '-';
            string n = negate ? name[1..] : name;
            if (bus.TryResolve(n, out var h))
            {
                Reads?.Add(h.Index);
                return (h.Index, negate ? -1.0 : 1.0);
            }
            Missing.Add(n);
            return (0, 1.0);
        }

        public int ResolveUnsigned(string name) => Resolve(name).Index;

        public int Param(Param? p, double fallback = 0)
        {
            int slot = PVar.Count;
            if (p is { IsVariable: true } v)
            {
                var (index, sign) = Resolve(v.Var!);
                PVar.Add(index);
                PSign.Add(sign);
                PConst.Add(0);
            }
            else
            {
                PVar.Add(-1);
                PSign.Add(1);
                PConst.Add(p?.Constant ?? fallback);
            }
            return slot;
        }

        public int ConstParam(double value) => Param(new Param(value));

        public int AllocState(int count, double initial = 0)
        {
            int at = State.Count;
            for (int i = 0; i < count; i++)
                State.Add(initial);
            return at;
        }

        public int AllocRng()
        {
            Rng.Add(seed ^ ((ulong)(Rng.Count + 1) * 0x9E37_79B9_7F4A_7C15UL));
            return Rng.Count - 1;
        }

        public (int First, int Count) AddOutputs(BlockSpec b)
        {
            int first = Outs.Count;
            var reads = Reads;
            Reads = null;   // an output is not an input of its block
            if (b.Out is { } outs)
                foreach (string o in outs)
                    Outs.Add(ResolveUnsigned(o));
            Reads = reads;
            return (first, Outs.Count - first);
        }

        public (int First, int Count) AddInputs(IEnumerable<string>? inputs)
        {
            int first = InVar.Count;
            if (inputs is not null)
            {
                foreach (string i in inputs)
                {
                    var (index, sign) = Resolve(i);
                    InVar.Add(index);
                    InSign.Add(sign);
                }
            }
            return (first, InVar.Count - first);
        }

        // ---- expressions ----------------------------------------------------------------------------------------------

        public int CompileExpression(Expr e)
        {
            int entry = program.Begin();
            Emit(e);
            program.End();
            return entry;
        }

        public int CompileJsbCondition(JsbCondition c)
        {
            int entry = program.Begin();
            EmitJsbCondition(c);
            program.End();
            return entry;
        }

        public int CompileFgCondition(FgCondition c)
        {
            int entry = program.Begin();
            EmitFgCondition(c);
            program.End();
            return entry;
        }

        private void Emit(Expr e)
        {
            if (e.Constant is { } c)
            {
                program.EmitConst(c);
                return;
            }
            if (e.Var is { } v)
            {
                var (index, sign) = Resolve(v);
                program.EmitVar(index, sign < 0);
                return;
            }
            if (e.Table is { } t)
            {
                program.EmitTable(CompileTable(t));
                return;
            }
            if (e.Interp is { } interp)
            {
                Emit(interp.Input);
                var (x, y) = SortedUnique(interp.X, interp.Y);
                program.EmitInterp(new FgInterpTable(x, y, interp.Nearest == true));
                return;
            }
            if (e.Random is { } r)
            {
                UsesRandom = true;
                program.EmitRandom(r.Gaussian, r.A, r.B, r.Seed != 0 ? r.Seed : seed ^ (ulong)program.CodeLength * 0xD6E8_FEB8_6659_FD93UL);
                return;
            }
            string op = e.Op ?? throw new InvalidDataException($"{Context}: empty expression.");
            var args = e.Args;
            switch (op)
            {
                case "sum":
                    Nary(ExprOp.Sum, args);
                    return;
                case "product":
                    Nary(ExprOp.Product, args);
                    return;
                case "difference":
                    Nary(ExprOp.Difference, args);
                    return;
                case "min":
                    Nary(ExprOp.Min, args);
                    return;
                case "max":
                    Nary(ExprOp.Max, args);
                    return;
                case "avg":
                    Nary(ExprOp.Avg, args);
                    return;
                case "interpolate1d":
                    if (args.Count < 5 || args.Count % 2 == 0)
                        throw new InvalidDataException($"{Context}: interpolate1d needs an odd number (≥ 5) of arguments.");
                    foreach (var a in args)
                        Emit(a);
                    program.EmitNary(ExprOp.Interpolate1D, args.Count);
                    return;
                case "switch":
                {
                    if (args.Count < 2)
                        throw new InvalidDataException($"{Context}: switch needs an index and at least one value.");
                    foreach (var a in args)
                        Emit(a);
                    // The index and the values are replaced by the selected value.
                    program.EmitNary(ExprOp.Switch, args.Count - 1);
                    program.Depth -= 1;
                    return;
                }
                case "ifthen":
                {
                    Arity(args, 3, op);
                    int d0 = program.Depth;
                    Emit(args[0]);
                    int toElse = program.EmitJump(ExprOp.JumpIfFalse);
                    Emit(args[1]);
                    int toEnd = program.EmitJump(ExprOp.Jump);
                    program.Patch(toElse);
                    program.Depth = d0;
                    Emit(args[2]);
                    program.Patch(toEnd);
                    return;
                }
                case "and":
                case "or":
                    ShortCircuit(args, op == "or");
                    return;
                case "clip":
                    Arity(args, 3, op);
                    Emit(args[0]);
                    program.EmitClip(args[1].Constant ?? double.NegativeInfinity, args[2].Constant ?? double.PositiveInfinity);
                    return;
                case "roundmultiple":
                    if (args.Count == 1)
                    {
                        Emit(args[0]);
                        program.EmitUnary(ExprOp.Round);
                        return;
                    }
                    Binary(ExprOp.RoundMultiple, args, op);
                    return;
            }
            if (BinaryOps.TryGetValue(op, out var binary))
            {
                Binary(binary, args, op);
                return;
            }
            if (UnaryOps.TryGetValue(op, out var unary))
            {
                Arity(args, 1, op);
                Emit(args[0]);
                program.EmitUnary(unary);
                return;
            }
            throw new InvalidDataException($"{Context}: unsupported operation '{op}'.");
        }

        private void Nary(ExprOp op, List<Expr> args)
        {
            if (args.Count == 0)
                throw new InvalidDataException($"{Context}: {op} without arguments.");
            foreach (var a in args)
                Emit(a);
            // JSBSim and SimGear return a lone argument unchanged (a no-op, not 0 + x).
            if (args.Count > 1)
                program.EmitNary(op, args.Count);
        }

        private void Binary(ExprOp op, List<Expr> args, string name)
        {
            Arity(args, 2, name);
            Emit(args[0]);
            Emit(args[1]);
            program.EmitBinary(op);
        }

        private void Arity(List<Expr> args, int n, string name)
        {
            if (args.Count != n)
                throw new InvalidDataException($"{Context}: '{name}' takes {n} argument(s), not {args.Count}.");
        }

        private void ShortCircuit(List<Expr> args, bool or)
        {
            int d0 = program.Depth;
            var exits = new List<int>();
            foreach (var a in args)
            {
                Emit(a);
                exits.Add(program.EmitJump(or ? ExprOp.JumpIfTrue : ExprOp.JumpIfFalse));
            }
            program.EmitConst(or ? 0.0 : 1.0);
            int toEnd = program.EmitJump(ExprOp.Jump);
            foreach (int x in exits)
                program.Patch(x);
            program.Depth = d0;
            program.EmitConst(or ? 1.0 : 0.0);
            program.Patch(toEnd);
        }

        private void EmitJsbCondition(JsbCondition c)
        {
            if (c.Text is { } text)
            {
                var leaf = Leaf(text);
                program.EmitCompareLeaf(leaf.Cmp, leaf.Left, leaf.NegLeft, leaf.Right, leaf.NegRight, leaf.RightIsVar, leaf.Constant);
                return;
            }
            if (c.Children.Count == 0)
                throw new InvalidDataException($"{Context}: empty condition group.");
            int d0 = program.Depth;
            var exits = new List<int>();
            foreach (var child in c.Children)
            {
                if (child.Text is { } childText)
                {
                    // A leaf in a group: compare and branch in one operation.
                    var leaf = Leaf(childText);
                    exits.Add(program.EmitCompareLeafJump(leaf.Cmp, leaf.Left, leaf.NegLeft, leaf.Right, leaf.NegRight, leaf.RightIsVar, leaf.Constant, c.Or));
                    continue;
                }
                EmitJsbCondition(child);
                exits.Add(program.EmitJump(c.Or ? ExprOp.JumpIfTrue : ExprOp.JumpIfFalse));
            }
            program.EmitConst(c.Or ? 0.0 : 1.0);
            int toEnd = program.EmitJump(ExprOp.Jump);
            foreach (int x in exits)
                program.Patch(x);
            program.Depth = d0;
            program.EmitConst(c.Or ? 1.0 : 0.0);
            program.Patch(toEnd);
        }

        private (JsbCompare Cmp, int Left, bool NegLeft, int Right, bool NegRight, bool RightIsVar, double Constant) Leaf(string text)
        {
            string[] parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3)
                throw new InvalidDataException($"{Context}: condition '{text}' must be 'property op value'.");
            var (li, ls) = Resolve(parts[0]);
            var cmp = parts[1] switch
            {
                "eq" or "EQ" or "==" => JsbCompare.Eq,
                "ne" or "NE" or "!=" => JsbCompare.Ne,
                "lt" or "LT" or "<" => JsbCompare.Lt,
                "le" or "LE" or "<=" => JsbCompare.Le,
                "gt" or "GT" or ">" => JsbCompare.Gt,
                "ge" or "GE" or ">=" => JsbCompare.Ge,
                _ => throw new InvalidDataException($"{Context}: unknown comparison '{parts[1]}' in '{text}'."),
            };
            var right = Document.Param.Parse(parts[2]);
            if (right.IsVariable)
            {
                var (ri, rs) = Resolve(right.Var!);
                return (cmp, li, ls < 0, ri, rs < 0, true, 0);
            }
            return (cmp, li, ls < 0, 0, false, false, right.Constant);
        }

        private void EmitFgCondition(FgCondition c)
        {
            switch (c.Kind)
            {
                case "true":
                    program.EmitConst(1.0);
                    return;
                case "false":
                    program.EmitConst(0.0);
                    return;
                case "var":
                    program.EmitVarBool(ResolveUnsigned(c.Var ?? throw new InvalidDataException($"{Context}: condition without variable.")));
                    return;
                case "not":
                    EmitFgCondition(c.Children[0]);
                    program.EmitUnary(ExprOp.BoolNot);
                    return;
                case "and":
                case "or":
                {
                    bool or = c.Kind == "or";
                    if (c.Children.Count == 0)
                    {
                        // An empty AND is true, an empty OR false (SimGear).
                        program.EmitConst(or ? 0.0 : 1.0);
                        return;
                    }
                    int d0 = program.Depth;
                    var exits = new List<int>();
                    foreach (var child in c.Children)
                    {
                        EmitFgCondition(child);
                        exits.Add(program.EmitJump(or ? ExprOp.JumpIfTrue : ExprOp.JumpIfFalse));
                    }
                    program.EmitConst(or ? 0.0 : 1.0);
                    int toEnd = program.EmitJump(ExprOp.Jump);
                    foreach (int x in exits)
                        program.Patch(x);
                    program.Depth = d0;
                    program.EmitConst(or ? 1.0 : 0.0);
                    program.Patch(toEnd);
                    return;
                }
                default:
                {
                    var kind = c.Kind switch
                    {
                        "lt" => FgCompareKind.Lt,
                        "le" => FgCompareKind.Le,
                        "gt" => FgCompareKind.Gt,
                        "ge" => FgCompareKind.Ge,
                        "eq" => FgCompareKind.Eq,
                        "ne" => FgCompareKind.Ne,
                        _ => throw new InvalidDataException($"{Context}: unknown condition '{c.Kind}'."),
                    };
                    if (c.Operands.Count is < 2 or > 3)
                        throw new InvalidDataException($"{Context}: a comparison takes two operands and an optional precision.");
                    foreach (var o in c.Operands)
                        Emit(o);
                    program.EmitCompare(kind, c.Operands.Count == 3);
                    return;
                }
            }
        }

        public CompiledTable CompileTable(TableSpec t)
        {
            var axes = t.Axes ?? throw new InvalidDataException($"{Context}: a table needs its lookup variables ('axes').");
            int[] idx = new int[axes.Count];
            double[] signs = new double[axes.Count];
            for (int i = 0; i < axes.Count; i++)
                (idx[i], signs[i]) = Resolve(axes[i]);
            try
            {
                if (t.Tables is not null)
                {
                    var nd = BuildNested(t);
                    if (nd.Dimensions != axes.Count)
                        throw new InvalidDataException($"{Context}: a {nd.Dimensions}D table has {axes.Count} lookup variables.");
                    var table = new CompiledTable(nd, idx, signs);
                    Side.TablesNd.Add(nd);
                    return table;
                }
                var flat = BuildFlat(t);
                Side.Tables2.Add(flat);
                return new CompiledTable(flat, idx, signs);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException($"{Context}: {ex.Message}", ex);
            }
        }

        private static LookupTable2D BuildFlat(TableSpec t)
        {
            var rows = t.Rows ?? throw new InvalidDataException("A table needs 'rows'.");
            var values = t.Values ?? throw new InvalidDataException("A table needs 'values'.");
            return t.Columns is { } cols
                ? new LookupTable2D([.. rows], [.. cols], [.. values])
                : LookupTable2D.OneDimensional([.. rows], [.. values]);
        }

        private static LookupTableNd BuildNested(TableSpec t)
        {
            var bps = t.Breakpoints ?? throw new InvalidDataException("A nested table needs 'breakpoints'.");
            var subs = t.Tables!;
            if (subs.All(s => s.Tables is null))
                return new LookupTableNd([.. bps], subs.Select(BuildFlat).ToList());
            return new LookupTableNd([.. bps], subs.Select(BuildNested).ToList());
        }

        private static (double[] X, double[] Y) SortedUnique(List<double> x, List<double> y)
        {
            if (x.Count != y.Count || x.Count == 0)
                throw new InvalidDataException("An interpolation table needs matching, non-empty x and y.");
            var map = new SortedDictionary<double, double>();
            for (int i = 0; i < x.Count; i++)
                map[x[i]] = y[i];
            return ([.. map.Keys], [.. map.Values]);
        }

        private static readonly Dictionary<string, ExprOp> BinaryOps = new(StringComparer.Ordinal)
        {
            ["quotient"] = ExprOp.Quotient,
            ["pow"] = ExprOp.Pow,
            ["atan2"] = ExprOp.Atan2,
            ["fmod"] = ExprOp.Fmod,
            ["mod"] = ExprOp.IntMod,
            ["lt"] = ExprOp.Lt,
            ["le"] = ExprOp.Le,
            ["gt"] = ExprOp.Gt,
            ["ge"] = ExprOp.Ge,
            ["eq"] = ExprOp.Eq,
            ["nq"] = ExprOp.Ne,
            ["fg_div"] = ExprOp.FgDiv,
            ["fg_mod"] = ExprOp.FgMod,
        };

        private static readonly Dictionary<string, ExprOp> UnaryOps = new(StringComparer.Ordinal)
        {
            ["abs"] = ExprOp.Abs,
            ["sin"] = ExprOp.Sin,
            ["cos"] = ExprOp.Cos,
            ["tan"] = ExprOp.Tan,
            ["asin"] = ExprOp.Asin,
            ["acos"] = ExprOp.Acos,
            ["atan"] = ExprOp.Atan,
            ["exp"] = ExprOp.Exp,
            ["floor"] = ExprOp.Floor,
            ["ceil"] = ExprOp.Ceil,
            ["sqrt"] = ExprOp.Sqrt,
            ["ln"] = ExprOp.Ln,
            ["log10"] = ExprOp.Log10,
            ["log2"] = ExprOp.Log2,
            ["sign"] = ExprOp.Sign,
            ["toradians"] = ExprOp.ToRadians,
            ["todegrees"] = ExprOp.ToDegrees,
            ["fraction"] = ExprOp.Fraction,
            ["integer"] = ExprOp.Integer,
            ["not"] = ExprOp.Not,
            ["fg_sqrt"] = ExprOp.FgSqrt,
            ["fg_log"] = ExprOp.FgLog,
            ["fg_log10"] = ExprOp.FgLog10,
            ["sqr"] = ExprOp.Sqr,
            ["sinh"] = ExprOp.Sinh,
            ["cosh"] = ExprOp.Cosh,
            ["tanh"] = ExprOp.Tanh,
        };
    }

    /// <summary>The operation names the expression compiler accepts (for the importer's coverage report).</summary>
    public static IReadOnlySet<string> SupportedOperations { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "sum", "product", "difference", "min", "max", "avg", "interpolate1d", "switch", "ifthen", "and", "or", "clip",
        "roundmultiple", "quotient", "pow", "atan2", "fmod", "mod", "lt", "le", "gt", "ge", "eq", "nq", "fg_div", "fg_mod",
        "abs", "sin", "cos", "tan", "asin", "acos", "atan", "exp", "floor", "ceil", "sqrt", "ln", "log10", "log2", "sign",
        "toradians", "todegrees", "fraction", "integer", "not", "fg_sqrt", "fg_log", "fg_log10", "sqr", "sinh", "cosh", "tanh",
    };

    private void Compile(VariableBus bus)
    {
        var b = new Builder(bus, _program, _options.Seed);
        var memo = new MemoBuilder();
        // Specials that JSBSim provides to its systems.
        _channelDtVar = bus.TryResolve(Naming.FgPropertyPath.ChannelDtVariable, out var h) ? h.Index : -1;
        _simTimeVar = bus.TryResolve(Naming.FgPropertyPath.SimTimeVariable, out h) ? h.Index : -1;
        _simDtVar = bus.TryResolve(Naming.FgPropertyPath.SimDtVariable, out h) ? h.Index : -1;

        foreach (var doc in _documents)
        {
            bool rules = string.Equals(doc.Kind, SystemDocument.FgRulesKind, StringComparison.Ordinal);
            if (!rules && !string.Equals(doc.Kind, SystemDocument.JsbsimKind, StringComparison.Ordinal))
                throw new InvalidDataException($"{doc.Name}: unknown kind '{doc.Kind}'.");
            if (doc.BaseRateHz <= 0)
                throw new InvalidDataException($"{doc.Name}: baseRateHz must be positive.");
            double ratio = _options.StepHz / doc.BaseRateHz;
            int steps = (int)Math.Round(ratio);
            if (steps < 1 || Math.Abs(ratio - steps) > 1e-9 * ratio)
                throw new InvalidDataException($"{doc.Name}: base rate {doc.BaseRateHz} Hz is not a whole divisor of the {_options.StepHz} Hz step.");
            double baseDt = 1.0 / doc.BaseRateHz;
            var run = new DocumentRun
            {
                IsRules = rules,
                StepsPerBaseFrame = steps,
                BaseDt = baseDt,
                FirstChannel = b.Channels.Count,
                ChannelCount = doc.Channels.Count,
            };
            foreach (var ch in doc.Channels)
            {
                int rate = Math.Max(1, ch.Execrate);
                var chRun = new ChannelRun
                {
                    FirstBlock = b.Blocks.Count,
                    BlockCount = ch.Blocks.Count,
                    Execrate = rate,
                    Counter = rate,
                    Enable = ch.Enable is { } en ? b.ResolveUnsigned(en) : -1,
                    // JSBSim: GetDt() · ChannelRate, i.e. (1/rate) · execrate.
                    Dt = baseDt * rate,
                };
                foreach (var block in ch.Blocks)
                {
                    b.Context = $"{doc.Name}/{ch.Name}/{block.Name ?? block.Op}";
                    b.Reads = [];
                    b.UsesRandom = false;
                    int stateBefore = b.State.Count;
                    var compiled = rules ? CompileRule(b, block, chRun.Dt) : CompileJsbsim(b, block, chRun.Dt);
                    var state = (First: stateBefore, Count: b.State.Count - stateBefore);
                    if (b.UsesRandom)
                        compiled.Memo = -1;
                    else if (!rules)
                        compiled.Memo = IsMemoisable(compiled) ? AddMemo(memo, b.Reads, JsbsimWrites(compiled, b), state) : -1;
                    else
                        compiled.Memo = IsMemoisableRule(compiled, b.Side.Rules[compiled.Aux]) ? AddMemo(memo, b.Reads, RuleWrites(compiled, b.Side.Rules[compiled.Aux]), state) : -1;
                    b.Reads = null;
                    b.Blocks.Add(compiled);
                }
                b.Channels.Add(chRun);
            }
            b.Docs.Add(run);
        }

        var inputs = new List<(int, int, double, double)>();
        foreach (var i in _interface.Inputs)
            inputs.Add((b.ResolveUnsigned(i.Var), b.ResolveUnsigned(i.WingSim), i.Scale, i.Offset));
        if (_interface.Types is { Count: > 0 } types)
        {
            _types = new byte[bus.Count];
            foreach (var t in types)
            {
                _types[b.ResolveUnsigned(t.Var)] = t.Type switch
                {
                    "int" => TypeInt,
                    "long" => TypeLong,
                    "bool" => TypeBool,
                    _ => throw new InvalidDataException($"interface: type '{t.Type}' of {t.Var} is not int, long or bool."),
                };
            }
        }
        var exports = new List<(int, int, double, double)>();
        foreach (var e in _interface.Exports)
            exports.Add((b.ResolveUnsigned(e.WingSim), b.ResolveUnsigned(e.Var), e.Scale, e.Offset));

        if (b.Missing.Count > 0)
        {
            throw new InvalidDataException(
                $"Systems graph: {b.Missing.Count} variable(s) read with no producer (no block, no interface input or pending " +
                $"entry, no other component): {string.Join(", ", b.Missing.Take(200))}{(b.Missing.Count > 200 ? ", …" : "")}");
        }

        _program.Seal();
        _values = [.. _valueBuilder];
        _blocks = [.. b.Blocks];
        _channels = [.. b.Channels];
        _docs = [.. b.Docs];
        _outs = [.. b.Outs];
        _inVar = [.. b.InVar];
        _inSign = [.. b.InSign];
        _pVar = [.. b.PVar];
        _pSign = [.. b.PSign];
        _pConst = [.. b.PConst];
        _stateInitial = [.. b.State];
        _state = [.. b.State];
        _rngInitial = [.. b.Rng];
        _rng = [.. b.Rng];
        _side = b.Side;
        _switches = [.. b.Side.Switches];
        _tables = [.. b.Side.Tables];
        _rules = [.. b.Side.Rules];
        _inputs = [.. inputs];
        _exports = [.. exports];
        _memoWriteFirst = [.. memo.WriteFirst];
        _memoWriteCount = [.. memo.WriteCount];
        _memoWrites = [.. memo.Writes];
        _memoWriteBits = new long[_memoWrites.Length];
        _memoStateFirst = [.. memo.StateFirst];
        _memoStateCount = [.. memo.StateCount];
        _memoStateSlot = [.. memo.StateSlot];
        _memoStateBits = new long[memo.StateTotal];
        _memoFixed = new bool[memo.First.Count];
        _dirty = new bool[memo.First.Count];
        BuildReaders(bus, b, memo);
    }

    /// <summary>
    /// The readers of every variable (for the marks of <see cref="Store"/>) and the watch list: the variables memoised
    /// blocks read that no block of the graph writes (written by the physics, the scripts, the cockpit, the interface's
    /// exports), compared once per step.
    /// </summary>
    private void BuildReaders(VariableBus bus, Builder b, MemoBuilder memo)
    {
        var lists = new List<int>[bus.Count];
        for (int m = 0; m < memo.First.Count; m++)
        {
            for (int k = memo.First[m]; k < memo.First[m] + memo.Count[m]; k++)
                (lists[memo.Vars[k]] ??= []).Add(m);
        }
        _readersFirst = new int[bus.Count + 1];
        var readers = new List<int>();
        for (int v = 0; v < bus.Count; v++)
        {
            _readersFirst[v] = readers.Count;
            if (lists[v] is { } l)
                readers.AddRange(l);
        }
        _readersFirst[bus.Count] = readers.Count;
        _readers = [.. readers];

        var written = new HashSet<int>(b.Outs);
        foreach (var block in b.Blocks)
        {
            if (block.Kind == BlockKind.Sensor && block.A2 >= 0)
                written.Add(block.A2);
        }
        foreach (var d in b.Side.Distributors)
            foreach (int[] targets in d.Targets)
                written.UnionWith(targets);
        foreach (var r in b.Side.Rules)
        {
            written.UnionWith(r.Outputs);
            written.UnionWith(r.DigitalVars);
        }
        foreach (var (target, _, _, _) in _inputs)
            written.Add(target);   // the interface's inputs are applied through Store
        foreach (int special in new[] { _channelDtVar, _simTimeVar, _simDtVar })
        {
            if (special >= 0)
                written.Add(special);
        }
        _watch = [.. Enumerable.Range(0, bus.Count).Where(v => lists[v] is not null && !written.Contains(v))];
        _watchBits = new long[_watch.Length];
    }

    private sealed class MemoBuilder
    {
        public readonly List<int> First = [];
        public readonly List<int> Count = [];
        public readonly List<int> Vars = [];
        public readonly List<int> WriteFirst = [];
        public readonly List<int> WriteCount = [];
        public readonly List<int> Writes = [];
        public readonly List<int> StateFirst = [];
        public readonly List<int> StateCount = [];
        public readonly List<int> StateSlot = [];
        public int StateTotal;
    }

    /// <summary>
    /// A FlightGear rule that is a pure function of what it reads: a gain or reciprocal filter (no filter state) or a
    /// logic element (no flip-flop), without the feedback a disabled analog component writes into its input.
    /// </summary>
    private static bool IsMemoisableRule(in Block block, FgRuleData data) => block.Rng < 0 && data.Interval == 0 && data.Buffer.Length == 0
        && !(data.FeedbackIfDisabled && (data.EnableCondition >= 0 || data.EnableVar >= 0));

    private static int[] RuleWrites(in Block block, FgRuleData data) =>
        block.Kind == BlockKind.FgLogic ? data.DigitalVars : data.Outputs;

    /// <summary>
    /// A JSBSim component whose output is a pure function of the variables it reads, with no state, delay, noise or
    /// integration: FGSwitch without a delay, FGFCSFunction, FGGain, FGSummer, FGDeadBand, FGAngles, FGWaypoint.
    /// </summary>
    private static bool IsMemoisable(in Block block) => block.OutCount > 0 && block.Delay == 0 && block.Rng < 0 && block.Kind is
        BlockKind.Switch or BlockKind.Function or BlockKind.PureGain or BlockKind.ScheduledGain or BlockKind.AeroScale or BlockKind.Summer
        or BlockKind.Deadband or BlockKind.Angle or BlockKind.WaypointHeading or BlockKind.WaypointDistance
        or BlockKind.Lag or BlockKind.LeadLag or BlockKind.Washout or BlockKind.SecondOrder or BlockKind.Pid or BlockKind.Actuator
        or BlockKind.Kinematic or BlockKind.LinearActuator or BlockKind.Sensor;

    /// <summary>What a JSBSim component writes: its outputs and, for a sensor, its quantisation count.</summary>
    private static int[] JsbsimWrites(in Block block, Builder b)
    {
        var writes = new List<int>();
        for (int o = block.Out; o < block.Out + block.OutCount; o++)
            writes.Add(b.Outs[o]);
        if (block.Kind == BlockKind.Sensor && block.A2 >= 0)
            writes.Add(block.A2);
        return [.. writes];
    }

    private static int AddMemo(MemoBuilder memo, List<int> reads, IEnumerable<int> writes, (int First, int Count) state)
    {
        var written = writes.Distinct().ToList();
        if (written.Count == 0)
            return -1;
        memo.StateFirst.Add(memo.StateTotal);
        memo.StateCount.Add(state.Count);
        memo.StateSlot.Add(state.First);
        memo.StateTotal += state.Count;
        memo.First.Add(memo.Vars.Count);
        int before = memo.Vars.Count;
        foreach (int v in reads.Distinct())
            memo.Vars.Add(v);
        memo.Count.Add(memo.Vars.Count - before);
        memo.WriteFirst.Add(memo.Writes.Count);
        memo.Writes.AddRange(written);
        memo.WriteCount.Add(written.Count);
        return memo.First.Count - 1;
    }
}
