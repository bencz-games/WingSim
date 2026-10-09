using WingSim.Aircraft.FlightModel;
using WingSim.Core.Mathematics;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.Aircraft.Aerodynamics;

public sealed class AeroSurfaceDefinition
{
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Also generate the left-hand (y &lt; 0) copy. Device variables may contain <c>{side}</c>.</summary>
    public bool Mirror { get; set; }

    /// <summary>"horizontal" (span coordinate = |y|) or "vertical" (span coordinate = height, −z).</summary>
    public string Orientation { get; set; } = "horizontal";

    public AirfoilDefinition Airfoil { get; set; } = new();

    /// <summary>Root to tip; leading-edge points of the right-hand side.</summary>
    public List<SectionDefinition> Sections { get; set; } = [];

    /// <summary>Target strip width along the span, m.</summary>
    public double StripLength { get; set; } = 0.8;

    public double OswaldEfficiency { get; set; } = 0.85;

    /// <summary>Overrides the geometric aspect ratio (e.g. a fin end-plated by the fuselage and stabiliser).</summary>
    public double? AspectRatio { get; set; }

    public List<DeviceDefinition> Devices { get; set; } = [];
    public DownwashDefinition? Downwash { get; set; }
}

public sealed class SectionDefinition
{
    public double[] Le { get; set; } = [0, 0, 0];
    public double Chord { get; set; }

    /// <summary>Incidence (twist) relative to the body X axis, degrees, positive leading edge up.</summary>
    public double Incidence { get; set; }
}

public sealed class DeviceDefinition
{
    /// <summary>flap | plain | spoiler | slat | incidence</summary>
    public string Kind { get; set; } = "plain";

    /// <summary>Span range covered (|y| for horizontal surfaces, height −z for vertical ones), m.</summary>
    public double From { get; set; }
    public double To { get; set; }

    public string Var { get; set; } = "";
    public double Scale { get; set; } = 1.0;

    public double ChordFraction { get; set; } = 0.25;

    /// <summary>Fowler flaps: chord growth c'/c − 1 at full aft travel.</summary>
    public double FowlerExtension { get; set; }

    /// <summary>Without a schedule, Fowler travel grows linearly up to this deflection (degrees).</summary>
    public double MaxDeflection { get; set; } = 40;

    /// <summary>
    /// Fraction of the Fowler travel as a function of flap deflection: [[deg, fraction], …].
    /// Real flaps move mostly aft in the first detents and mostly rotate in the last ones.
    /// </summary>
    public List<double[]>? FowlerSchedule { get; set; }

    /// <summary>Leading-edge devices: CLmax increment at full deployment (variable 0..100 %).</summary>
    public double ClMax { get; set; } = 0.6;
}

public sealed class DownwashDefinition
{
    /// <summary>Surface whose lift produces the downwash (e.g. "wing").</summary>
    public string Source { get; set; } = "";

    /// <summary>Multiplier on the classic ε = 2·CL/(π·AR).</summary>
    public double Factor { get; set; } = 1.0;
}

/// <summary>
/// Lifting surface computed by strip theory. Each strip sees its own local airflow (rigid-body rotation,
/// downwash), so damping, dihedral effect, adverse yaw, asymmetric stall and spins emerge from geometry.
/// Simple sweep theory: only the velocity component normal to the swept span axis generates lift.
/// </summary>
public sealed class AeroSurfaceComponent : FlightComponent
{
    private readonly AeroSurfaceDefinition _def;

    // Strip geometry (structure of arrays).
    private Vec3d[] _pos = [];        // quarter-chord point, datum
    private Vec3d[] _chord = [];      // unit chord direction normal to the span (forward)
    private Vec3d[] _up = [];         // unit normal, positive-lift side
    private Vec3d[] _span = [];       // chord × up (both sides consistent)
    private double[] _area = [], _chordLength = [], _incidence = [], _sweepCos = [], _liftDist = [], _spanCoord = [];
    private bool[] _left = [];

    // Device bindings per strip (indices into _devices, -1 = none).
    private int[] _teDevice = [], _spoiler = [], _leDevice = [], _incDevice = [];
    private readonly List<(DeviceDefinition Def, VarHandle Left, VarHandle Right)> _devices = [];
    private LookupTable1D?[] _fowlerSchedules = [];
    private double[] _deviceLeft = [], _deviceRight = [];

    private double _areaTotal, _spanTotal, _aspectRatio, _finiteSlope, _inducedFactor;
    private Vec3d _centroid;
    private VariableBus _bus = null!;

    // Downwash.
    private AeroSurfaceComponent? _downwashSource;
    private double _epsilon, _epsilonTarget, _downwashLag;

    // Outputs (recorded at the first RK stage).
    private double _lift, _liftLeft, _liftRight, _cl, _stalledFraction;
    private VarHandle _outLift, _outCl, _outStall, _outLiftG, _outLiftLeft, _outLiftRight;
    private double[] _stripNormalForce = [];

    public AeroSurfaceComponent(AeroSurfaceDefinition def) : base(def.Name)
    {
        _def = def;
        BuildStrips();
    }

    public double Area => _areaTotal;
    public double Span => _spanTotal;
    public double AspectRatioValue => _aspectRatio;
    public Vec3d Centroid => _centroid;

    /// <summary>Last lift coefficient based on this surface's area (used by downstream surfaces).</summary>
    public double LiftCoefficient => _cl;

    /// <summary>Normal force of each strip at the last first-stage evaluation (structure input).</summary>
    public ReadOnlySpan<double> StripNormalForces => _stripNormalForce;
    public ReadOnlySpan<double> StripSpanCoordinates => _spanCoord;
    public ReadOnlySpan<bool> StripIsLeft => _left;

    internal void ResolveDownwashSource(IEnumerable<FlightComponent> components)
    {
        if (_def.Downwash is null)
            return;
        _downwashSource = components.OfType<AeroSurfaceComponent>().FirstOrDefault(c => c.Name == _def.Downwash.Source)
            ?? throw new Packages.PackageException($"aero.surface '{Name}': downwash source '{_def.Downwash.Source}' not found.");
    }

    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        foreach (var d in _def.Devices)
        {
            VarHandle Resolve(string side) => bus.Register(d.Var.Replace("{side}", side, StringComparison.Ordinal),
                d.Kind is "slat" ? "%" : "deg");
            _devices.Add((d, _def.Mirror ? Resolve("L") : VarHandle.Invalid, Resolve("R")));
        }
        _deviceLeft = new double[_devices.Count];
        _deviceRight = new double[_devices.Count];
        _fowlerSchedules = _devices.Select(d => d.Def.FowlerSchedule is { Count: >= 2 } fs
            ? new LookupTable1D(fs.Select(k => k[0]).ToArray(), fs.Select(k => k[1]).ToArray())
            : null).ToArray();
        AssignDevices();
        _outLift = bus.Register($"aero.{Name}.lift_n", "N", 0, Name);
        _outCl = bus.Register($"aero.{Name}.cl", "", 0, Name);
        _outStall = bus.Register($"aero.{Name}.stalled", "ratio", 0, Name, "Fraction of strips with separated flow");
        _outLiftG = bus.Register($"aero.{Name}.lift_g", "g", 0, Name, "Lift as a load factor");
        if (_def.Mirror)
        {
            _outLiftLeft = bus.Register($"aero.{Name}.L.lift_n", "N", 0, Name);
            _outLiftRight = bus.Register($"aero.{Name}.R.lift_n", "N", 0, Name);
        }
    }

    public override void PreStep(StepContext env, in RigidBodyState state)
    {
        for (int i = 0; i < _devices.Count; i++)
        {
            var (d, l, r) = _devices[i];
            double scale = d.Kind == "slat" ? d.Scale / 100.0 : d.Scale * MathUtil.DegToRad;
            _deviceRight[i] = _bus[r] * scale;
            _deviceLeft[i] = l.IsValid ? _bus[l] * scale : _deviceRight[i];
        }

        // Ground effect (Wieselsberger/McCormick): reduces induced drag and raises the lift slope.
        double h = HeightOfCentroid(env, state);
        double phi = 1.0;
        if (_def.Orientation == "horizontal" && h > 0 && h < 3 * _spanTotal)
        {
            double x = 16 * h / _spanTotal;
            phi = x * x / (1 + x * x);
        }
        double arEffective = Math.Min(_aspectRatio / Math.Max(phi, 0.25), 4 * _aspectRatio);
        _finiteSlope = AirfoilModel.FiniteSpanSlope(_def.Airfoil.LiftSlope, arEffective);
        _inducedFactor = phi / (Math.PI * _def.OswaldEfficiency * _aspectRatio);

        // Downwash with transport lag (the source of the classic Cmα̇ damping).
        if (_downwashSource is not null)
        {
            double speed = Math.Max(env.TrueAirspeed, 1.0);
            double distance = Math.Abs(_downwashSource.Centroid.X - _centroid.X);
            _epsilonTarget = _def.Downwash!.Factor * 2 * _downwashSource.LiftCoefficient / (Math.PI * _downwashSource.AspectRatioValue) * phi;
            _downwashLag = distance / speed;
            _epsilon = MathUtil.FirstOrderLag(_epsilon, _epsilonTarget, _downwashLag, env.Dt);
        }
    }

    public override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage)
    {
        var air = ctx.Step.Air;
        double rho = air.Density;
        double invSound = 1.0 / air.SpeedOfSound;
        double freeSpeed = ctx.AirVelocityBody.Length;
        double qFree = 0.5 * rho * freeSpeed * freeSpeed;
        double mach = freeSpeed * invSound;
        double liftL = 0, liftR = 0, normalSum = 0;
        int stalled = 0;

        var force = Vec3d.Zero;
        var moment = Vec3d.Zero;
        for (int i = 0; i < _pos.Length; i++)
        {
            var r = ctx.FromCg(_pos[i]);
            var v = ctx.AirVelocityBody + Vec3d.Cross(ctx.AngularRateBody, r);
            if (_epsilon != 0)
                v += _up[i] * (freeSpeed * _epsilon);

            var span = _span[i];
            var vp = v - span * Vec3d.Dot(v, span);
            double vp2 = vp.LengthSquared;
            if (vp2 < 1e-4)
                continue;
            double vpLen = Math.Sqrt(vp2);

            var dev = DevicesFor(i);
            double incidence = _incidence[i] + (_incDevice[i] >= 0 ? DeviceValue(_incDevice[i], i) : 0);
            double alpha = Math.Atan2(-Vec3d.Dot(vp, _up[i]), Vec3d.Dot(vp, _chord[i])) + incidence;

            var c = AirfoilModel.Evaluate(_def.Airfoil, alpha, mach, _finiteSlope, _liftDist[i], _sweepCos[i], _inducedFactor, dev);
            double qa = 0.5 * rho * vp2 * _area[i];
            var liftDir = Vec3d.Cross(span, vp) / vpLen;
            var dragDir = vp * (-1.0 / vpLen);
            var f = liftDir * (qa * c.Cl) + dragDir * (qa * c.Cd);

            force += f;
            moment += Vec3d.Cross(r, f) + span * (qa * _chordLength[i] * c.Cm);

            if (isFirstStage)
            {
                double normal = Vec3d.Dot(f, _up[i]);
                _stripNormalForce[i] = normal;
                normalSum += normal;
                if (_left[i]) liftL += normal; else liftR += normal;
                if (c.Stalled) stalled++;
            }
        }

        loads.Force += force;
        loads.Moment += moment;

        if (isFirstStage)
        {
            _lift = normalSum;
            _liftLeft = liftL;
            _liftRight = liftR;
            _cl = qFree > 1.0 ? normalSum / (qFree * _areaTotal) : 0;
            _stalledFraction = _pos.Length > 0 ? stalled / (double)_pos.Length : 0;
        }
    }

    public override void PostStep(StepContext env, in RigidBodyState state)
    {
        _bus[_outLift] = _lift;
        _bus[_outCl] = _cl;
        _bus[_outStall] = _stalledFraction;
        _bus[_outLiftG] = _lift / (env.Mass * Core.Units.Units.StandardGravity);
        if (_def.Mirror)
        {
            _bus[_outLiftLeft] = _liftLeft;
            _bus[_outLiftRight] = _liftRight;
        }
    }

    private double DeviceValue(int device, int strip) => _left[strip] ? _deviceLeft[device] : _deviceRight[device];

    private DeviceState DevicesFor(int i)
    {
        var s = new DeviceState { FlapChordFraction = 0.25 };
        if (_teDevice[i] >= 0)
        {
            var d = _devices[_teDevice[i]].Def;
            double delta = DeviceValue(_teDevice[i], i);
            s.Flap = delta;
            s.FlapChordFraction = d.ChordFraction;
            s.PlainFlap = d.Kind == "plain";
            if (d.FowlerExtension > 0)
            {
                double fraction = _fowlerSchedules[_teDevice[i]] is { } table
                    ? table.Evaluate(delta * MathUtil.RadToDeg)
                    : Math.Clamp(delta / (d.MaxDeflection * MathUtil.DegToRad), 0, 1);
                s.FowlerExtension = d.FowlerExtension * fraction;
            }
        }
        if (_spoiler[i] >= 0)
            s.Spoiler = DeviceValue(_spoiler[i], i);
        if (_leDevice[i] >= 0)
        {
            s.LeadingEdge = Math.Clamp(DeviceValue(_leDevice[i], i), 0, 1);
            s.LeadingEdgeClMax = _devices[_leDevice[i]].Def.ClMax;
        }
        return s;
    }

    private double HeightOfCentroid(StepContext env, in RigidBodyState state)
    {
        var offsetEcef = state.BodyToEcef.Rotate(_centroid - env.Cg);
        var offsetNed = env.NedToEcef.InverseRotate(offsetEcef);
        return env.HeightAboveGround - offsetNed.Z;
    }

    // ------------------------------------------------------------------------------------------
    // Geometry
    // ------------------------------------------------------------------------------------------
    private void BuildStrips()
    {
        var sections = _def.Sections;
        if (sections.Count < 2)
            throw new Packages.PackageException($"aero.surface '{Name}': needs at least two sections.");
        bool vertical = _def.Orientation == "vertical";

        var pos = new List<Vec3d>();
        var chord = new List<Vec3d>();
        var up = new List<Vec3d>();
        var area = new List<double>();
        var chordLen = new List<double>();
        var inc = new List<double>();
        var spanCoord = new List<double>();

        for (int k = 0; k + 1 < sections.Count; k++)
        {
            var a = sections[k];
            var b = sections[k + 1];
            var leA = Vec(a.Le);
            var leB = Vec(b.Le);
            var qcA = leA - new Vec3d(a.Chord * 0.25, 0, 0);
            var qcB = leB - new Vec3d(b.Chord * 0.25, 0, 0);
            double panelSpan = (qcB - qcA).Length;
            int n = Math.Max(1, (int)Math.Ceiling(panelSpan / _def.StripLength));
            var spanOut = (qcB - qcA).Normalized();
            for (int j = 0; j < n; j++)
            {
                double t0 = j / (double)n, t1 = (j + 1) / (double)n, tm = 0.5 * (t0 + t1);
                var p0 = Vec3d.Lerp(qcA, qcB, t0);
                var p1 = Vec3d.Lerp(qcA, qcB, t1);
                double c = MathUtil.Lerp(a.Chord, b.Chord, tm);
                var chordN = (Vec3d.UnitX - spanOut * Vec3d.Dot(Vec3d.UnitX, spanOut)).Normalized();
                var normal = Vec3d.Cross(spanOut, chordN).Normalized(); // right side: points up (−Z); fin: −Y
                pos.Add(Vec3d.Lerp(p0, p1, 0.5));
                chord.Add(chordN);
                up.Add(normal);
                area.Add(c * (p1 - p0).Length);
                chordLen.Add(c);
                inc.Add(MathUtil.Lerp(a.Incidence, b.Incidence, tm) * MathUtil.DegToRad);
                var mid = Vec3d.Lerp(p0, p1, 0.5);
                spanCoord.Add(vertical ? -mid.Z : Math.Abs(mid.Y));
            }
        }

        int half = pos.Count;
        _areaTotal = area.Sum() * (_def.Mirror ? 2 : 1);
        var rootQc = Vec(sections[0].Le) - new Vec3d(sections[0].Chord * 0.25, 0, 0);
        var tipQc = Vec(sections[^1].Le) - new Vec3d(sections[^1].Chord * 0.25, 0, 0);
        double semiSpan = vertical ? Math.Abs(tipQc.Z - rootQc.Z) : Math.Abs(tipQc.Y - rootQc.Y);
        // Mirrored surfaces span both sides; a single fin acts like half a wing reflected in the fuselage.
        _spanTotal = _def.Mirror ? 2 * (Math.Abs(tipQc.Y)) : 2 * semiSpan;
        double geometricAr = _spanTotal * _spanTotal / (_def.Mirror ? _areaTotal : 2 * _areaTotal);
        _aspectRatio = _def.AspectRatio ?? geometricAr;

        // Schrenk lift distribution: average of planform and elliptic chord, normalised to unit mean.
        var dist = new double[half];
        double halfArea = area.Sum();
        double rootCoord = spanCoord.Min(), tipCoord = spanCoord.Max() + 1e-6;
        double ellipticRootChord = 4 * halfArea / (Math.PI * Math.Max(tipCoord - rootCoord, 1e-3));
        double weighted = 0, plain = 0;
        for (int i = 0; i < half; i++)
        {
            double eta = Math.Clamp((spanCoord[i] - rootCoord) / (tipCoord - rootCoord), 0, 0.999);
            double schrenk = 0.5 * (chordLen[i] + ellipticRootChord * Math.Sqrt(1 - eta * eta));
            dist[i] = schrenk / chordLen[i];
            weighted += dist[i] * area[i];
            plain += area[i];
        }
        for (int i = 0; i < half; i++)
            dist[i] *= plain / weighted;

        int count = _def.Mirror ? 2 * half : half;
        _pos = new Vec3d[count];
        _chord = new Vec3d[count];
        _up = new Vec3d[count];
        _span = new Vec3d[count];
        _area = new double[count];
        _chordLength = new double[count];
        _incidence = new double[count];
        _sweepCos = new double[count];
        _liftDist = new double[count];
        _spanCoord = new double[count];
        _left = new bool[count];
        _stripNormalForce = new double[count];
        for (int s = 0; s < count; s++)
        {
            int i = s % half;
            bool left = s >= half;
            static Vec3d Mirror(Vec3d v) => new(v.X, -v.Y, v.Z);
            _pos[s] = left ? Mirror(pos[i]) : pos[i];
            _chord[s] = left ? Mirror(chord[i]) : chord[i];
            _up[s] = left ? Mirror(up[i]) : up[i];
            _span[s] = Vec3d.Cross(_chord[s], _up[s]);
            _area[s] = area[i];
            _chordLength[s] = chordLen[i];
            _incidence[s] = inc[i];
            _sweepCos[s] = Math.Sqrt(Math.Max(0, 1 - _span[s].X * _span[s].X));
            _liftDist[s] = dist[i];
            _spanCoord[s] = spanCoord[i];
            _left[s] = left;
        }

        var centroid = Vec3d.Zero;
        double total = 0;
        for (int s = 0; s < count; s++)
        {
            centroid += _pos[s] * _area[s];
            total += _area[s];
        }
        _centroid = centroid / total;
    }

    private void AssignDevices()
    {
        int n = _pos.Length;
        _teDevice = Enumerable.Repeat(-1, n).ToArray();
        _spoiler = Enumerable.Repeat(-1, n).ToArray();
        _leDevice = Enumerable.Repeat(-1, n).ToArray();
        _incDevice = Enumerable.Repeat(-1, n).ToArray();
        for (int d = 0; d < _devices.Count; d++)
        {
            var def = _devices[d].Def;
            for (int s = 0; s < n; s++)
            {
                if (_spanCoord[s] < def.From || _spanCoord[s] > def.To)
                    continue;
                switch (def.Kind)
                {
                    case "flap" or "plain": _teDevice[s] = d; break;
                    case "spoiler": _spoiler[s] = d; break;
                    case "slat": _leDevice[s] = d; break;
                    case "incidence": _incDevice[s] = d; break;
                    default: throw new Packages.PackageException($"aero.surface '{Name}': unknown device kind '{def.Kind}'.");
                }
            }
        }
    }
}
