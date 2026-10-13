using WingSim.Core.Mathematics;

namespace WingSim.FlightDynamics.Structures;

/// <summary>
/// A point mass rigidly attached to the beam (engine + pylon, landing gear, winglet), in beam coordinates.
/// </summary>
/// <param name="Mass">kg.</param>
/// <param name="Arc">Position along the elastic axis from the root, m (beyond the tip = rigid extension).</param>
/// <param name="Forward">Offset ahead of the elastic axis, perpendicular to it in the wing plane, m.</param>
/// <param name="Below">Offset below the wing plane, m (only adds torsional inertia).</param>
/// <param name="PitchInertia">Own moment of inertia about an axis parallel to the elastic axis, kg·m².</param>
public readonly record struct BeamPointMass(double Mass, double Arc, double Forward, double Below, double PitchInertia);

/// <summary>
/// Cantilever Euler–Bernoulli bending + Saint-Venant torsion finite-element beam, clamped at the root
/// node (side of body). Degrees of freedom per node: deflection <c>w</c> (up), slope <c>θ = dw/ds</c>
/// along the elastic axis and twist <c>φ</c> (leading edge up). Cubic Hermite elements for bending and
/// linear elements for torsion, both with consistent mass matrices (Przemieniecki, <i>Theory of Matrix
/// Structural Analysis</i>, ch. 5 and 11). Point masses with a chordwise offset couple bending and
/// torsion through <c>w_point = w + d·φ</c>, which is what gives the engine-pitch mode.
/// <para>
/// The stiffness matrix never changes, so its Cholesky factor is computed once; the mass matrix is
/// re-assembled and the generalised eigenproblem <c>K·φ = ω²·M·φ</c> re-solved when the fuel changes.
/// All buffers are allocated in the constructor: <see cref="AssembleMass"/>, <see cref="SolveModes"/>
/// and every per-step method are allocation-free.
/// </para>
/// Vectors passed to this class are "full" (all nodes, root included, <see cref="Dofs"/> long); the
/// root degrees of freedom of displacement vectors are always zero.
/// </summary>
public sealed class BeamFiniteElementModel
{
    /// <summary>w, θ, φ.</summary>
    public const int DofsPerNode = 3;

    private readonly int _elements, _dofs, _free;
    private readonly double[] _nodeArc, _length, _ei, _gj, _structuralMass, _chord, _extraMass;
    private readonly double _gyrationRatio;
    private readonly BeamPointMass[] _points;

    private readonly double[] _k, _m, _chordMatrix;           // full dofs×dofs
    private readonly double[] _kFactor;                       // Cholesky of the free stiffness block
    private readonly double[] _mFactor, _generalised, _eigenVectors, _eigenValues, _column;
    private readonly double[] _modes;                         // free×free, mode k at [k·free ..]
    private readonly double[] _omega;
    private readonly int[] _order;

    /// <param name="nodeArc">Arc coordinate of each node along the elastic axis, root first (0), m.</param>
    /// <param name="bendingStiffness">EI per element, N·m².</param>
    /// <param name="torsionStiffness">GJ per element, N·m².</param>
    /// <param name="massPerLength">Structural mass per element, kg/m.</param>
    /// <param name="chord">Mean chord per element, m (torsional inertia and aerodynamic damping).</param>
    /// <param name="gyrationRatio">Torsional radius of gyration as a fraction of the chord.</param>
    /// <param name="points">Point masses.</param>
    public BeamFiniteElementModel(ReadOnlySpan<double> nodeArc, ReadOnlySpan<double> bendingStiffness,
        ReadOnlySpan<double> torsionStiffness, ReadOnlySpan<double> massPerLength, ReadOnlySpan<double> chord,
        double gyrationRatio, ReadOnlySpan<BeamPointMass> points)
    {
        _elements = nodeArc.Length - 1;
        if (_elements < 1 || bendingStiffness.Length != _elements || torsionStiffness.Length != _elements
            || massPerLength.Length != _elements || chord.Length != _elements)
            throw new ArgumentException("Beam property arrays must have one value per element (nodes − 1).");

        _dofs = (_elements + 1) * DofsPerNode;
        _free = _elements * DofsPerNode;
        _nodeArc = nodeArc.ToArray();
        _length = new double[_elements];
        for (int e = 0; e < _elements; e++)
        {
            _length[e] = _nodeArc[e + 1] - _nodeArc[e];
            if (!(_length[e] > 0) || !(bendingStiffness[e] > 0) || !(torsionStiffness[e] > 0) || massPerLength[e] < 0)
                throw new ArgumentException($"Beam element {e}: lengths and stiffnesses must be positive.");
        }
        _ei = bendingStiffness.ToArray();
        _gj = torsionStiffness.ToArray();
        _structuralMass = massPerLength.ToArray();
        _chord = chord.ToArray();
        _extraMass = new double[_elements];
        _gyrationRatio = gyrationRatio;
        _points = points.ToArray();

        _k = new double[_dofs * _dofs];
        _m = new double[_dofs * _dofs];
        _chordMatrix = new double[_dofs * _dofs];
        _kFactor = new double[_free * _free];
        _mFactor = new double[_free * _free];
        _generalised = new double[_free * _free];
        _eigenVectors = new double[_free * _free];
        _eigenValues = new double[_free];
        _column = new double[_free];
        _modes = new double[_free * _free];
        _omega = new double[_free];
        _order = new int[_free];

        AssembleStiffness();
        AssembleChordMatrix();
        AssembleMass();
        SolveModes();
    }

    public int Elements => _elements;

    /// <summary>All degrees of freedom, root node included.</summary>
    public int Dofs => _dofs;

    /// <summary>Unconstrained degrees of freedom (= number of modes available).</summary>
    public int FreeDofs => _free;

    public double TotalArc => _nodeArc[_elements];

    public double NodeArc(int node) => _nodeArc[node];

    public double ElementLength(int element) => _length[element];

    /// <summary>Natural angular frequency of mode <paramref name="k"/> (ascending), rad/s.</summary>
    public double AngularFrequency(int k) => _omega[k];

    /// <summary>Natural frequency of mode <paramref name="k"/> (ascending), Hz.</summary>
    public double Frequency(int k) => _omega[k] / (2 * Math.PI);

    /// <summary>Mass-normalised mode shape (<c>φᵀMφ = 1</c>) over the free degrees of freedom.</summary>
    public ReadOnlySpan<double> Mode(int k) => _modes.AsSpan(k * _free, _free);

    /// <summary>Total mass carried by the beam (distributed + point masses), kg.</summary>
    public double TotalMass
    {
        get
        {
            double m = 0;
            for (int e = 0; e < _elements; e++)
                m += (_structuralMass[e] + _extraMass[e]) * _length[e];
            foreach (var p in _points)
                m += p.Mass;
            return m;
        }
    }

    /// <summary>Non-structural mass per element (fuel), kg/m. Call <see cref="AssembleMass"/> afterwards.</summary>
    public void SetExtraMass(ReadOnlySpan<double> massPerLength) => massPerLength.CopyTo(_extraMass);

    /// <summary>Assembles the consistent mass matrix (allocation-free).</summary>
    public void AssembleMass()
    {
        Array.Clear(_m);
        Span<double> nw = stackalloc double[6];
        Span<double> nphi = stackalloc double[6];
        for (int e = 0; e < _elements; e++)
        {
            double l = _length[e];
            double m = _structuralMass[e] + _extraMass[e];
            double c = m * l / 420.0;
            AddBending(_m, e, c * 156, c * 22 * l, c * 54, c * -13 * l, c * 4 * l * l, c * 13 * l, c * -3 * l * l);
            double r = _gyrationRatio * _chord[e];
            double it = m * r * r * l / 6.0;
            AddTorsion(_m, e, 2 * it, it);
        }

        foreach (var p in _points)
        {
            int e = Shape(p.Arc, nw, nphi);
            int b = e * DofsPerNode;
            for (int i = 0; i < 6; i++)
            {
                double ai = nw[i] + p.Forward * nphi[i];
                for (int j = 0; j < 6; j++)
                {
                    double aj = nw[j] + p.Forward * nphi[j];
                    _m[(b + i) * _dofs + b + j] += p.Mass * ai * aj
                        + (p.Mass * p.Below * p.Below + p.PitchInertia) * nphi[i] * nphi[j];
                }
            }
        }
    }

    /// <summary>
    /// Solves <c>K·φ = ω²·M·φ</c> on the free degrees of freedom: Cholesky of M, Jacobi on
    /// <c>L⁻¹·K·L⁻ᵀ</c>, back-transformation. Modes are sorted by frequency, mass-normalised, and signed
    /// so that their largest component is positive (deterministic orientation).
    /// </summary>
    public void SolveModes()
    {
        int f = _free;
        int o = DofsPerNode;
        for (int i = 0; i < f; i++)
        {
            for (int j = 0; j < f; j++)
                _mFactor[i * f + j] = _m[(i + o) * _dofs + j + o];
        }
        if (!DenseLinearAlgebra.Cholesky(_mFactor, f))
            throw new InvalidOperationException("Beam mass matrix is not positive definite.");

        // Y = L⁻¹·K (column by column), then C = L⁻¹·Yᵀ = L⁻¹·K·L⁻ᵀ (K symmetric).
        for (int j = 0; j < f; j++)
        {
            for (int i = 0; i < f; i++)
                _column[i] = _k[(i + o) * _dofs + j + o];
            DenseLinearAlgebra.ForwardSubstitute(_mFactor, f, _column);
            for (int i = 0; i < f; i++)
                _eigenVectors[j * f + i] = _column[i]; // Yᵀ stored row-major (row j = column j of Y)
        }
        for (int j = 0; j < f; j++)
        {
            for (int i = 0; i < f; i++)
                _column[i] = _eigenVectors[i * f + j];
            DenseLinearAlgebra.ForwardSubstitute(_mFactor, f, _column);
            for (int i = 0; i < f; i++)
                _generalised[i * f + j] = _column[i];
        }
        // Symmetrise round-off before the rotations.
        for (int i = 0; i < f; i++)
        {
            for (int j = i + 1; j < f; j++)
            {
                double s = 0.5 * (_generalised[i * f + j] + _generalised[j * f + i]);
                _generalised[i * f + j] = s;
                _generalised[j * f + i] = s;
            }
        }

        DenseLinearAlgebra.JacobiEigen(_generalised, f, _eigenVectors, _eigenValues);

        // Ascending order (selection sort on indices: n is small and this stays allocation-free).
        for (int i = 0; i < f; i++)
            _order[i] = i;
        for (int i = 0; i < f; i++)
        {
            int best = i;
            for (int j = i + 1; j < f; j++)
            {
                if (_eigenValues[_order[j]] < _eigenValues[_order[best]])
                    best = j;
            }
            (_order[i], _order[best]) = (_order[best], _order[i]);
        }

        for (int k = 0; k < f; k++)
        {
            int src = _order[k];
            for (int i = 0; i < f; i++)
                _column[i] = _eigenVectors[i * f + src];
            DenseLinearAlgebra.BackSubstituteTransposed(_mFactor, f, _column);
            int largest = 0;
            for (int i = 1; i < f; i++)
            {
                if (Math.Abs(_column[i]) > Math.Abs(_column[largest]))
                    largest = i;
            }
            double sign = _column[largest] < 0 ? -1 : 1;
            for (int i = 0; i < f; i++)
                _modes[k * f + i] = sign * _column[i];
            _omega[k] = Math.Sqrt(Math.Max(_eigenValues[src], 0));
        }
    }

    /// <summary><c>y = M·x</c> on full vectors (the rigid-body inertia load uses the root rows as well).</summary>
    public void MultiplyMass(ReadOnlySpan<double> x, Span<double> y) => Multiply(_m, x, y);

    /// <summary><c>y = K·x</c> on full vectors.</summary>
    public void MultiplyStiffness(ReadOnlySpan<double> x, Span<double> y) => Multiply(_k, x, y);

    /// <summary>
    /// Generalised aerodynamic plunge-damping coupling <c>φᵢᵀ·C·φⱼ</c> with
    /// <c>C = ∫ c(s)·N_wᵀN_w ds</c> (chord-weighted), so that the modal damping force is
    /// <c>−½ρV·a·Σⱼ Cᵢⱼ·q̇ⱼ</c>.
    /// </summary>
    public double ModalChordCoupling(int i, int j)
    {
        var a = Mode(i);
        var b = Mode(j);
        int o = DofsPerNode;
        double s = 0;
        for (int r = 0; r < _free; r++)
        {
            double row = 0;
            for (int c = 0; c < _free; c++)
                row += _chordMatrix[(r + o) * _dofs + c + o] * b[c];
            s += a[r] * row;
        }
        return s;
    }

    /// <summary>Static response <c>K·u = F</c> (free part of <paramref name="force"/>); the root of <paramref name="displacement"/> is zeroed.</summary>
    public void SolveStatic(ReadOnlySpan<double> force, Span<double> displacement)
    {
        int o = DofsPerNode;
        displacement[..o].Clear();
        var free = displacement.Slice(o, _free);
        force.Slice(o, _free).CopyTo(free);
        DenseLinearAlgebra.ForwardSubstitute(_kFactor, _free, free);
        DenseLinearAlgebra.BackSubstituteTransposed(_kFactor, _free, free);
    }

    /// <summary>
    /// Bending moment carried through the root (side of body), N·m, positive when the wing bends up:
    /// the reaction of the clamp, <c>−((K·u)_θ0 − F_θ0)</c>. Exact in static equilibrium; dynamically it
    /// neglects the (small) inertia of the root element's own elastic motion.
    /// </summary>
    public double RootMoment(ReadOnlySpan<double> displacement, ReadOnlySpan<double> force)
    {
        double ku = 0;
        for (int j = 0; j < 2 * DofsPerNode; j++)
            ku += _k[1 * _dofs + j] * displacement[j];
        return -(ku - force[1]);
    }

    /// <summary>Adds a concentrated upward force at arc <paramref name="arc"/>, applied <paramref name="forward"/> metres ahead of the elastic axis.</summary>
    public void AddPointLoad(Span<double> force, double arc, double value, double forward)
    {
        Span<double> nw = stackalloc double[6];
        Span<double> nphi = stackalloc double[6];
        int b = Shape(arc, nw, nphi) * DofsPerNode;
        for (int i = 0; i < 6; i++)
            force[b + i] += value * (nw[i] + forward * nphi[i]);
    }

    /// <summary>Adds a uniform upward load (N/m) and twisting moment (N·m/m, leading edge up) on one element (consistent nodal loads).</summary>
    public void AddDistributedLoad(Span<double> force, int element, double perLength, double torquePerLength)
    {
        double l = _length[element];
        int b = element * DofsPerNode;
        force[b] += perLength * l / 2;
        force[b + 1] += perLength * l * l / 12;
        force[b + 3] += perLength * l / 2;
        force[b + 4] -= perLength * l * l / 12;
        force[b + 2] += torquePerLength * l / 2;
        force[b + 5] += torquePerLength * l / 2;
    }

    /// <summary>Interpolates deflection, slope and twist of a full displacement vector at arc <paramref name="arc"/>.</summary>
    public void Sample(ReadOnlySpan<double> displacement, double arc, out double deflection, out double slope, out double twist)
    {
        Span<double> nw = stackalloc double[6];
        Span<double> nphi = stackalloc double[6];
        Span<double> ns = stackalloc double[6];
        int e = Shape(arc, nw, nphi, ns);
        int b = e * DofsPerNode;
        deflection = slope = twist = 0;
        for (int i = 0; i < 6; i++)
        {
            double u = displacement[b + i];
            deflection += nw[i] * u;
            slope += ns[i] * u;
            twist += nphi[i] * u;
        }
    }

    /// <summary>
    /// Shape-function rows over the 6 DOFs (w, θ, φ of both nodes) of the element containing
    /// <paramref name="arc"/>. Beyond the tip the point is a rigid extension of the tip node.
    /// </summary>
    private int Shape(double arc, Span<double> nw, Span<double> nphi, Span<double> slope = default)
    {
        nw.Clear();
        nphi.Clear();
        if (!slope.IsEmpty)
            slope.Clear();
        if (arc >= _nodeArc[_elements])
        {
            int last = _elements - 1;
            double lever = arc - _nodeArc[_elements];
            nw[3] = 1;
            nw[4] = lever;
            nphi[5] = 1;
            if (!slope.IsEmpty)
                slope[4] = 1;
            return last;
        }

        int e = 0;
        while (e < _elements - 1 && arc > _nodeArc[e + 1])
            e++;
        double l = _length[e];
        double x = Math.Clamp((arc - _nodeArc[e]) / l, 0, 1);
        double x2 = x * x, x3 = x2 * x;
        nw[0] = 1 - 3 * x2 + 2 * x3;
        nw[1] = l * (x - 2 * x2 + x3);
        nw[3] = 3 * x2 - 2 * x3;
        nw[4] = l * (x3 - x2);
        nphi[2] = 1 - x;
        nphi[5] = x;
        if (!slope.IsEmpty)
        {
            slope[0] = (-6 * x + 6 * x2) / l;
            slope[1] = 1 - 4 * x + 3 * x2;
            slope[3] = (6 * x - 6 * x2) / l;
            slope[4] = 3 * x2 - 2 * x;
        }
        return e;
    }

    private void AssembleStiffness()
    {
        for (int e = 0; e < _elements; e++)
        {
            double l = _length[e];
            double c = _ei[e] / (l * l * l);
            AddBending(_k, e, c * 12, c * 6 * l, c * -12, c * 6 * l, c * 4 * l * l, c * -6 * l, c * 2 * l * l);
            double t = _gj[e] / l;
            AddTorsion(_k, e, t, -t);
        }

        int o = DofsPerNode;
        for (int i = 0; i < _free; i++)
        {
            for (int j = 0; j < _free; j++)
                _kFactor[i * _free + j] = _k[(i + o) * _dofs + j + o];
        }
        if (!DenseLinearAlgebra.Cholesky(_kFactor, _free))
            throw new InvalidOperationException("Beam stiffness matrix is not positive definite.");
    }

    private void AssembleChordMatrix()
    {
        for (int e = 0; e < _elements; e++)
        {
            double l = _length[e];
            double c = _chord[e] * l / 420.0;
            AddBending(_chordMatrix, e, c * 156, c * 22 * l, c * 54, c * -13 * l, c * 4 * l * l, c * 13 * l, c * -3 * l * l);
        }
    }

    /// <summary>
    /// Adds a symmetric 4×4 bending block on (w_a, θ_a, w_b, θ_b) given its distinct entries:
    /// [ww, wθ, wW, wΘ; ·, θθ, θW, θΘ; ·, ·, ww, −wθ; ·, ·, ·, θθ] (Hermite symmetry).
    /// </summary>
    private void AddBending(double[] target, int element, double ww, double wt, double wW, double wT, double tt, double tW, double tT)
    {
        int a = element * DofsPerNode;
        int b = a + DofsPerNode;
        Span<int> idx = [a, a + 1, b, b + 1];
        Span<double> block =
        [
            ww, wt, wW, wT,
            wt, tt, tW, tT,
            wW, tW, ww, -wt,
            wT, tT, -wt, tt,
        ];
        for (int i = 0; i < 4; i++)
        {
            for (int j = 0; j < 4; j++)
                target[idx[i] * _dofs + idx[j]] += block[i * 4 + j];
        }
    }

    private void AddTorsion(double[] target, int element, double diagonal, double offDiagonal)
    {
        int a = element * DofsPerNode + 2;
        int b = a + DofsPerNode;
        target[a * _dofs + a] += diagonal;
        target[b * _dofs + b] += diagonal;
        target[a * _dofs + b] += offDiagonal;
        target[b * _dofs + a] += offDiagonal;
    }

    private void Multiply(double[] matrix, ReadOnlySpan<double> x, Span<double> y)
    {
        for (int i = 0; i < _dofs; i++)
        {
            double s = 0;
            int row = i * _dofs;
            for (int j = 0; j < _dofs; j++)
                s += matrix[row + j] * x[j];
            y[i] = s;
        }
    }
}
