using WingSim.Sdk.Variables;
using WingSim.Systems.Document;

namespace WingSim.Systems.Runtime;

public sealed partial class SystemGraph
{
    /// <summary>
    /// Expressions and FlightGear conditions compiled on a frozen bus outside a graph, with the graph's bytecode and
    /// arithmetic: what other FlightGear-derived data (the package sounds, research 14 E2) evaluates per frame, so a
    /// condition means exactly what it means in a systems file. Compile everything, then <see cref="Seal"/>; evaluation
    /// is allocation-free.
    /// </summary>
    public sealed class ExpressionSet
    {
        private readonly VariableBus _bus;
        private readonly ExpressionProgram _program = new();
        private readonly Builder _builder;
        private double[] _storage = [];
        private bool _sealed;

        /// <summary>Starts a set on <paramref name="bus"/> (variables are resolved as each item is compiled).</summary>
        /// <param name="bus">The aircraft's bus.</param>
        /// <param name="seed">Seed of the random sources an expression may hold.</param>
        public ExpressionSet(VariableBus bus, ulong seed = 0x5EED_50DE_0000_0001UL)
        {
            ArgumentNullException.ThrowIfNull(bus);
            _bus = bus;
            _builder = new Builder(bus, _program, seed);
        }

        /// <summary>Variables named by the compiled items that the bus does not hold (they read slot 0 meanwhile).</summary>
        public IReadOnlySet<string> Missing => _builder.Missing;

        /// <summary>Compiles an expression; returns its entry point.</summary>
        /// <param name="expression">The expression.</param>
        /// <param name="context">Where it comes from (error messages).</param>
        /// <returns>The entry.</returns>
        public int Add(Expr expression, string context = "")
        {
            ArgumentNullException.ThrowIfNull(expression);
            EnsureOpen();
            _builder.Context = context;
            return _builder.CompileExpression(expression);
        }

        /// <summary>Compiles a FlightGear condition (1 = true, 0 = false); returns its entry point.</summary>
        /// <param name="condition">The condition.</param>
        /// <param name="context">Where it comes from (error messages).</param>
        /// <returns>The entry.</returns>
        public int Add(FgCondition condition, string context = "")
        {
            ArgumentNullException.ThrowIfNull(condition);
            EnsureOpen();
            _builder.Context = context;
            return _builder.CompileFgCondition(condition);
        }

        /// <summary>Ends compilation; the bus must be frozen.</summary>
        public void Seal()
        {
            _program.Seal();
            _storage = _bus.FrozenStorage;
            _sealed = true;
        }

        /// <summary>Evaluates the item at <paramref name="entry"/> on the bus's current values. Allocation-free.</summary>
        /// <param name="entry">Entry point from <c>Add</c>.</param>
        /// <returns>The value (conditions: 1 or 0).</returns>
        public double Evaluate(int entry) => _program.Evaluate(entry, _storage);

        private void EnsureOpen()
        {
            if (_sealed)
                throw new InvalidOperationException("The expression set is sealed.");
        }
    }
}
