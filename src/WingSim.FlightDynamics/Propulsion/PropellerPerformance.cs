using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using WingSim.Core.Mathematics;

namespace WingSim.FlightDynamics.Propulsion;

/// <summary>Propeller loads at one operating point, in the four-quadrant normalisation of <see cref="PropellerPerformance"/>.</summary>
public readonly record struct PropellerCoefficients(double Thrust, double Torque, double OffsetMoment, double InPlaneForce);

/// <summary>
/// Propeller performance maps built from the blade geometry by blade-element/momentum theory (BEMT) and
/// stored as tables over (advance angle ψ, blade angle β, helical tip Mach number).
/// <para>
/// Normalisation: the "four-quadrant" form of marine propeller data (e.g. the Wageningen B-series), which stays
/// finite for a stopped, feathered or windmilling propeller where the classical J = V/(nD) does not. With
/// W = √(V² + (0.75ΩR)²) and ψ = atan2(V, 0.75ΩR): C_T* = T/(ρW²A), C_Q* = Q/(ρW²AR). Static thrust is ψ = 0,
/// a stopped propeller ψ = 90°.
/// </para>
/// <para>
/// Each annulus solves the axial and swirl momentum balance against the blade-element forces (Glauert; McCormick
/// §6.3) with Prandtl tip and hub losses, Buhl's empirical thrust for the turbulent-wake state (NREL/TP-500-36834,
/// 2005) and a monotone bisection on the axial induced velocity, so static, propulsive, windmilling and reverse
/// conditions all converge. Sections: thin-airfoil lift with the Prandtl–Glauert slope correction, a smooth
/// blend to flat-plate flow past the stall (Cl = Cd90·sinα·cosα, Cd = Cd90·sin²α, the post-stall model of
/// Viterna &amp; Corrigan) and Lock's fourth-power drag rise above the Korn critical Mach number.
/// </para>
/// <para>
/// In-plane loads (P-factor, propeller normal force) come from a quasi-steady azimuthal analysis with the induced
/// velocities frozen (Ribner, NACA Report 819, 1945, gives the full theory): an in-plane velocity component V_p
/// adds V_p·sinψ to the tangential speed of each blade element, so the thrust centre moves to the advancing
/// side and a force opposes V_p. Both are linear in V_p and stored as derivatives.
/// </para>
/// Tables are built once per blade design and process (load time, parallel) and shared; lookups are trilinear
/// and allocation-free.
/// </summary>
public sealed class PropellerPerformance
{
    private const double PsiMin = -10, PsiMax = 90, PsiStep = 2.5;
    private const double BetaStep = 2.0;
    private static readonly double[] TipMach = [0.3, 0.5, 0.6, 0.7, 0.8, 0.9, 1.0, 1.1];
    private static readonly ConcurrentDictionary<string, Lazy<PropellerPerformance>> Cache = new(StringComparer.Ordinal);

    private readonly double[] _data;   // [mach][beta][psi][4]
    private readonly int _nPsi, _nBeta, _nMach;
    private readonly double _betaMin;

    private PropellerPerformance(PropellerDefinition def)
    {
        var blade = new BladeModel(def);
        _betaMin = Math.Floor((def.Pitch.Reverse - 6) / BetaStep) * BetaStep;
        double betaMax = Math.Ceiling((Math.Max(def.Pitch.Feather, def.Pitch.Fixed) + 6) / BetaStep) * BetaStep;
        _nBeta = (int)Math.Round((betaMax - _betaMin) / BetaStep) + 1;
        _nPsi = (int)Math.Round((PsiMax - PsiMin) / PsiStep) + 1;
        _nMach = TipMach.Length;
        _data = new double[_nMach * _nBeta * _nPsi * 4];
        Parallel.For(0, _nMach * _nBeta, row =>
        {
            int m = row / _nBeta, b = row % _nBeta;
            double beta = (_betaMin + b * BetaStep) * MathUtil.DegToRad;
            for (int p = 0; p < _nPsi; p++)
            {
                double psi = (PsiMin + p * PsiStep) * MathUtil.DegToRad;
                var c = blade.Solve(psi, beta, TipMach[m]);
                int k = ((row * _nPsi) + p) * 4;
                _data[k] = c.Thrust;
                _data[k + 1] = c.Torque;
                _data[k + 2] = c.OffsetMoment;
                _data[k + 3] = c.InPlaneForce;
            }
        });
        BetaMin = _betaMin;
        BetaMax = betaMax;
    }

    /// <summary>Range of blade angles covered by the tables, degrees.</summary>
    public double BetaMin { get; }
    public double BetaMax { get; }

    /// <summary>The (shared) performance map of a propeller design.</summary>
    public static PropellerPerformance For(PropellerDefinition def)
    {
        ArgumentNullException.ThrowIfNull(def);
        return Cache.GetOrAdd(Key(def), _ => new Lazy<PropellerPerformance>(() => new PropellerPerformance(def))).Value;
    }

    /// <summary>
    /// Normalised loads at advance angle <paramref name="psiRad"/>, blade angle <paramref name="betaDeg"/> and helical
    /// tip Mach number <paramref name="tipMach"/> (trilinear; clamped to the table).
    /// </summary>
    public PropellerCoefficients Evaluate(double psiRad, double betaDeg, double tipMach)
    {
        double fp = Math.Clamp((psiRad * MathUtil.RadToDeg - PsiMin) / PsiStep, 0, _nPsi - 1.000001);
        double fb = Math.Clamp((betaDeg - _betaMin) / BetaStep, 0, _nBeta - 1.000001);
        int ip = (int)fp, ib = (int)fb;
        double tp = fp - ip, tb = fb - ib;
        int im = 0;
        double tm;
        if (tipMach <= TipMach[0])
        {
            tm = 0;
        }
        else if (tipMach >= TipMach[^1])
        {
            im = _nMach - 2;
            tm = 1;
        }
        else
        {
            while (tipMach > TipMach[im + 1])
                im++;
            tm = (tipMach - TipMach[im]) / (TipMach[im + 1] - TipMach[im]);
        }
        Span<double> r = stackalloc double[4];
        r.Clear();
        for (int dm = 0; dm < 2; dm++)
        {
            double wm = dm == 0 ? 1 - tm : tm;
            if (wm == 0)
                continue;
            for (int db = 0; db < 2; db++)
            {
                double wb = wm * (db == 0 ? 1 - tb : tb);
                int baseIndex = (((im + dm) * _nBeta + ib + db) * _nPsi + ip) * 4;
                double w0 = wb * (1 - tp), w1 = wb * tp;
                for (int k = 0; k < 4; k++)
                    r[k] += w0 * _data[baseIndex + k] + w1 * _data[baseIndex + 4 + k];
            }
        }
        return new PropellerCoefficients(r[0], r[1], r[2], r[3]);
    }

    /// <summary>
    /// Lowest blade angle in [<paramref name="betaMinDeg"/>, <paramref name="betaMaxDeg"/>] at which the torque
    /// coefficient reaches <paramref name="torqueCoefficient"/> (the steady governed blade angle); the nearest
    /// limit when it cannot be reached.
    /// </summary>
    public double BetaForTorque(double psiRad, double tipMach, double torqueCoefficient, double betaMinDeg, double betaMaxDeg)
    {
        double lo = betaMinDeg;
        double qlo = Evaluate(psiRad, lo, tipMach).Torque;
        if (qlo >= torqueCoefficient)
            return lo;
        // Scan upwards on the table grid for the first crossing, then bisect inside the bracket.
        double step = BetaStep * 0.5;
        for (double hi = lo + step; hi <= betaMaxDeg + 1e-9; hi += step)
        {
            double qhi = Evaluate(psiRad, hi, tipMach).Torque;
            if (qhi >= torqueCoefficient)
            {
                double a = hi - step, b = hi;
                for (int i = 0; i < 40; i++)
                {
                    double mid = 0.5 * (a + b);
                    if (Evaluate(psiRad, mid, tipMach).Torque >= torqueCoefficient) b = mid; else a = mid;
                }
                return 0.5 * (a + b);
            }
        }
        return betaMaxDeg;
    }

    /// <summary>
    /// Classical coefficients at advance ratio J and blade angle β: C_T = T/(ρn²D⁴), C_P = P/(ρn³D⁵) and
    /// η = J·C_T/C_P (for validation against published propeller charts).
    /// </summary>
    public (double Ct, double Cp, double Efficiency) Classical(double advanceRatio, double betaDeg, double tipMach)
    {
        // J = V/(nD) = π·(V/ΩR) → tanψ = V/(0.75ΩR) = J/(0.75π).
        double psi = Math.Atan2(advanceRatio, 0.75 * Math.PI);
        var c = Evaluate(psi, betaDeg, tipMach);
        // W² = (0.75ΩR)²(1 + tan²ψ), ΩR = πnD → W²/(n²D²) = (0.75π)²·(1 + tan²ψ); A = πD²/4.
        double w2 = 0.75 * Math.PI * 0.75 * Math.PI * (1 + Math.Tan(psi) * Math.Tan(psi));
        double ct = c.Thrust * w2 * Math.PI / 4;
        double cq = c.Torque * w2 * Math.PI / 8;           // R = D/2
        double cp = 2 * Math.PI * cq;
        return (ct, cp, cp > 1e-9 ? advanceRatio * ct / cp : 0);
    }

    private static string Key(PropellerDefinition d)
    {
        var b = d.Blade;
        var s = new StringBuilder();
        void Add(double v) => s.Append(v.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        void Table(List<double[]>? t)
        {
            s.Append('[');
            if (t is not null)
                foreach (var row in t) foreach (double v in row) Add(v);
            s.Append(']');
        }
        s.Append(d.Blades).Append(';');
        Add(d.HubRatio); Add(d.Pitch.Reverse); Add(d.Pitch.Feather); Add(d.Pitch.Fixed);
        Add(b.ReferenceStation); Add(b.ActivityFactor); Add(b.DesignPitchRatio);
        Table(b.Chord); Table(b.Twist); Table(b.Thickness);
        var c = b.Section;
        Add(c.LiftSlope); Add(c.DesignLift); Add(c.ClMax); Add(c.Cd0); Add(c.CdLift); Add(c.Cd90); Add(c.KornFactor);
        return s.ToString();
    }

    /// <summary>The blade-element/momentum solver (load time only).</summary>
    private sealed class BladeModel
    {
        private const int Elements = 20;
        private readonly int _blades;
        private readonly double[] _x = new double[Elements];      // r/R at element centres
        private readonly double[] _dx = new double[Elements];     // element widths, fraction of R
        private readonly double[] _chord = new double[Elements];  // c/R
        private readonly double[] _twist = new double[Elements];  // rad, relative to the reference station
        private readonly double[] _thick = new double[Elements];
        private readonly double _hub;
        private readonly PropellerSectionDefinition _section;
        private readonly double _alphaZero;

        public BladeModel(PropellerDefinition def)
        {
            if (def.Blades < 1 || def.Diameter <= 0)
                throw new Packages.PackageException($"propulsion.propeller '{def.Name}': needs a diameter and at least one blade.");
            var b = def.Blade;
            _blades = def.Blades;
            _hub = Math.Clamp(def.HubRatio, 0.05, 0.6);
            _section = b.Section;
            _alphaZero = -b.Section.DesignLift / (2 * Math.PI);
            // Cosine spacing: finer towards the tip, where the loading and the tip loss change fastest.
            for (int i = 0; i < Elements; i++)
            {
                double a0 = _hub + (1 - _hub) * (1 - Math.Cos(0.5 * Math.PI * i / Elements));
                double a1 = _hub + (1 - _hub) * (1 - Math.Cos(0.5 * Math.PI * (i + 1) / Elements));
                _x[i] = 0.5 * (a0 + a1);
                _dx[i] = a1 - a0;
            }

            var thickness = Lookup(b.Thickness) ?? throw new Packages.PackageException($"propulsion.propeller '{def.Name}': blade thickness table needs two points.");
            var chord = Lookup(b.Chord);
            var twist = Lookup(b.Twist);
            double shapeIntegral = 0;
            for (int i = 0; i < Elements; i++)
            {
                double x = _x[i];
                _thick[i] = thickness.Evaluate(x);
                _chord[i] = chord is not null ? 2 * chord.Evaluate(x) : PaddleShape(x); // c/D → c/R
                _twist[i] = twist is not null
                    ? twist.Evaluate(x) * MathUtil.DegToRad
                    : Math.Atan(b.DesignPitchRatio / (Math.PI * x)) - Math.Atan(b.DesignPitchRatio / (Math.PI * b.ReferenceStation));
                if (x >= 0.15)
                    shapeIntegral += 0.5 * _chord[i] * x * x * x * _dx[i]; // c/D · x³ dx
            }
            if (chord is null)
            {
                // AF = (10⁵/16)∫ (c/D) x³ dx: scale the paddle shape to the requested activity factor.
                double af = 1e5 / 16 * shapeIntegral;
                double scale = b.ActivityFactor / af;
                for (int i = 0; i < Elements; i++)
                    _chord[i] *= scale;
            }
        }

        /// <summary>Typical paddle planform (c/R), widest near 0.6 R, rounded tip; scaled afterwards.</summary>
        private static double PaddleShape(double x) => 0.16 * (0.7 + 0.6 * x - 0.55 * x * x) * Math.Sqrt(Math.Max(0, 1.02 - x * x)) / 0.85;

        private static LookupTable1D? Lookup(List<double[]>? rows) =>
            rows is { Count: >= 2 } ? new LookupTable1D(rows.Select(r => r[0]).ToArray(), rows.Select(r => r[1]).ToArray()) : null;

        /// <summary>
        /// Loads at (ψ, β, tip Mach) normalised by ρ = 1, W₀.₇₅ = 1, R = 1: the returned values are C_T*, C_Q* and
        /// the in-plane derivatives per unit in-plane velocity (moment / (ρWAR), force / (ρWA)).
        /// </summary>
        public PropellerCoefficients Solve(double psi, double beta, double tipMach)
        {
            const double w75 = 1.0;
            double v = w75 * Math.Sin(psi);
            double omega = w75 * Math.Cos(psi) / 0.75;       // ΩR with R = 1
            if (Math.Abs(omega) < 1e-9) omega = 0;
            double tipSpeed = Math.Sqrt(v * v + omega * omega);
            double sound = tipSpeed / Math.Max(tipMach, 1e-3);

            double thrust = 0, torque = 0, moment = 0, force = 0;
            for (int i = 0; i < Elements; i++)
            {
                double x = _x[i];
                double theta = beta + _twist[i];
                SolveElement(x, _chord[i], theta, _thick[i], v, omega, sound, out double va, out double vt, out double dT, out double dQ);
                thrust += dT * _dx[i];
                torque += dQ * _dx[i];

                // Frozen-inflow sensitivity to the tangential speed (in-plane velocity of the advancing blade).
                double ua = v + va, ut = omega * x - vt;
                double h = 1e-3 * Math.Max(1.0, Math.Sqrt(ua * ua + ut * ut));
                BladeForces(x, _chord[i], theta, _thick[i], ua, ut + h, sound, out double tP, out double qP);
                BladeForces(x, _chord[i], theta, _thick[i], ua, ut - h, sound, out double tM, out double qM);
                double gT = (tP - tM) / (2 * h);
                double gF = (qP - qM) / (2 * h) / x;      // torque per radius = in-plane force per span
                moment += 0.5 * gT * x * _dx[i];
                force += 0.5 * gF * _dx[i];
            }
            double area = Math.PI;                             // πR², R = 1
            return new PropellerCoefficients(thrust / area, torque / area, moment / area, force / area);
        }

        /// <summary>
        /// One annulus: bisection on the axial induced velocity between the blade-element thrust and the
        /// momentum thrust (Buhl's turbulent-wake curve when the wake would reverse), then the swirl from the
        /// angular-momentum balance; a few outer passes couple the two. Per unit radius, ρ = 1.
        /// </summary>
        private void SolveElement(double x, double c, double theta, double tc, double v, double omega, double sound,
            out double va, out double vt, out double dT, out double dQ)
        {
            vt = 0;
            va = 0;
            dT = dQ = 0;
            double scale = Math.Abs(v) + omega * x + 1e-6;
            for (int outer = 0; outer < 5; outer++)
            {
                double lo = -2 * scale - 0.5, hi = 2 * scale + 0.5;
                double ut = omega * x - vt;
                for (int k = 0; k < 44; k++)
                {
                    double mid = 0.5 * (lo + hi);
                    BladeForces(x, c, theta, tc, v + mid, ut, sound, out double tBe, out _);
                    double f = tBe - MomentumThrust(x, v, mid, ut);
                    if (f > 0) lo = mid; else hi = mid;
                }
                va = 0.5 * (lo + hi);
                BladeForces(x, c, theta, tc, v + va, ut, sound, out dT, out dQ);
                if (omega <= 0)
                    break;
                double ua = v + va;
                double phi = Math.Atan2(ua, ut);
                double loss = Math.Max(TipHubLoss(x, phi), 1e-3);
                double through = Math.Max(Math.Abs(ua), 0.05 * omega * x + 1e-3);
                // dQ = 4πρr²·F·(V + vₐ)·v_t (angular momentum of the far-wake swirl 2v_t), R = 1.
                double vtNew = Math.Clamp(dQ / (4 * Math.PI * x * x * loss * through), -0.4 * omega * x, 0.4 * omega * x);
                vt = 0.5 * (vt + vtNew);
            }
        }

        /// <summary>Momentum thrust per unit radius of the annulus for axial induced velocity <paramref name="va"/> (ρ = 1, R = 1).</summary>
        private double MomentumThrust(double x, double v, double va, double ut)
        {
            double phi = Math.Atan2(v + va, Math.Max(ut, 1e-9));
            double loss = Math.Max(TipHubLoss(x, phi), 1e-3);
            if (v > 1e-9 && va < -0.4 * v)
            {
                // Turbulent-wake state (wind-turbine axial induction a = −vₐ/V > 0.4): Buhl's empirical C_T, which
                // matches 4aF(1 − a) at a = 0.4 and stays monotone; thrust on the propeller is its negative.
                double a = -va / v;
                double ctw = 8.0 / 9.0 + (4 * loss - 40.0 / 9.0) * a + (50.0 / 9.0 - 4 * loss) * a * a;
                return -ctw * 0.5 * v * v * 2 * Math.PI * x;
            }
            return 4 * Math.PI * x * loss * Math.Abs(v + va) * va;
        }

        /// <summary>Prandtl tip and hub loss factor F for inflow angle φ.</summary>
        private double TipHubLoss(double x, double phi)
        {
            double s = Math.Max(Math.Abs(Math.Sin(phi)), 1e-3);
            double fTip = _blades * (1 - x) / (2 * x * s);
            double fHub = _blades * (x - _hub) / (2 * _hub * s);
            double tip = 2 / Math.PI * Math.Acos(Math.Exp(-Math.Max(fTip, 0)));
            double hub = 2 / Math.PI * Math.Acos(Math.Exp(-Math.Max(fHub, 0)));
            return tip * hub;
        }

        /// <summary>Blade-element thrust and torque per unit radius, all blades (ρ = 1, R = 1).</summary>
        private void BladeForces(double x, double c, double theta, double tc, double ua, double ut, double sound,
            out double dT, out double dQ)
        {
            double w2 = ua * ua + ut * ut;
            if (w2 < 1e-18)
            {
                dT = dQ = 0;
                return;
            }
            double phi = Math.Atan2(ua, ut);
            double alpha = MathUtil.WrapPi(theta - phi);
            Section(alpha, Math.Sqrt(w2) / sound, tc, c / x, out double cl, out double cd);
            double q = 0.5 * w2 * _blades * c;
            double cos = Math.Cos(phi), sin = Math.Sin(phi);
            dT = q * (cl * cos - cd * sin);
            dQ = q * (cl * sin + cd * cos) * x;
        }

        /// <summary>
        /// 360° section polar: linear lift up to the stall, then the Viterna–Corrigan post-stall extrapolation
        /// (Viterna & Corrigan, NASA CP-2230, 1982 — the standard for rotating blades, which keep their lift past
        /// the 2D stall) to 90°, a flat plate beyond; both signs of the angle of attack.
        /// </summary>
        private void Section(double alpha, double mach, double tc, double chordOverRadius, out double cl, out double cd)
        {
            var s = _section;
            double m = Math.Min(mach, 0.8);
            double slope = s.LiftSlope / Math.Sqrt(1 - m * m);
            double a = MathUtil.WrapPi(alpha - _alphaZero);          // angle from zero lift
            double sign = a < 0 ? -1 : 1;
            double abs = Math.Abs(a);
            double clStall = sign > 0 ? s.ClMax : 0.8 * s.ClMax + s.DesignLift; // cambered: lower negative stall
            double aStall = clStall / slope;
            // Profile drag grows with thickness (Hoerner's form factor 1 + 2t/c + 60(t/c)⁴, normalised to a 10 %
            // section): the thick shanks of a propeller blade cost efficiency at high advance ratios.
            double cd0 = s.Cd0 * (1 + 2 * tc + 60 * tc * tc * tc * tc) / 1.206;
            if (abs <= aStall)
            {
                cl = slope * a;
                cd = cd0 + s.CdLift * (cl - s.DesignLift) * (cl - s.DesignLift);
            }
            else
            {
                double cdMax = s.Cd90;
                double cdStall = cd0 + s.CdLift * (sign * clStall - s.DesignLift) * (sign * clStall - s.DesignLift);
                double ss = Math.Sin(aStall), cs = Math.Cos(aStall);
                double a1 = 0.5 * cdMax, b1 = cdMax;
                double a2 = (clStall - cdMax * ss * cs) * ss / (cs * cs);
                double b2 = (cdStall - cdMax * ss * ss) / cs;
                double x = abs <= 0.5 * Math.PI ? abs : Math.PI - abs;   // beyond 90°: the section works backwards
                double sx = Math.Max(Math.Sin(x), 1e-6), cx = Math.Cos(x);
                double clPost = a1 * Math.Sin(2 * x) + a2 * cx * cx / sx;
                double cdPost = b1 * sx * sx + b2 * cx;
                if (abs > 0.5 * Math.PI)
                {
                    // Trailing edge first: a flat plate (no suction peak), blended in over 90–110°.
                    double plateCl = cdMax * Math.Sin(x) * Math.Cos(x);
                    double w = MathUtil.SmoothStep(0.5 * Math.PI, 0.5 * Math.PI + 0.35, abs);
                    clPost = -((1 - w) * clPost + w * plateCl);
                    cdPost = (1 - w) * cdPost + w * (cd0 + cdMax * Math.Sin(x) * Math.Sin(x));
                }
                // Rotational augmentation (stall delay) of the rotating blade: Snel's correction recovers
                // 3·(c/r)² of the lift lost to separation (Snel, Houwink & Bosschers, ECN-C--93-052, 1994).
                double snel = Math.Min(3 * chordOverRadius * chordOverRadius, 0.6);
                if (abs < 0.5 * Math.PI)
                    clPost += snel * Math.Max(0, slope * Math.Min(abs, 0.5) - clPost) * Math.Cos(abs);
                cl = sign * clPost;
                cd = Math.Max(cdPost, cd0);
            }

            // Compressibility: Korn drag divergence, Lock's 4th-power rise above M_crit = M_dd − (0.1/80)^⅓,
            // and the lift loss of shock-induced separation past M_dd.
            double mdd = s.KornFactor - Math.Abs(cl) / 10 - tc;
            double mcrit = mdd - 0.1077;
            if (mach > mcrit)
            {
                double dm = Math.Min(mach - mcrit, 0.35);
                cd += 20 * dm * dm * dm * dm;
                if (mach > mdd)
                    cl *= Math.Max(0.5, 1 - 1.5 * (mach - mdd));
            }
        }
    }
}
