using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Executive;
using WingSim.Sdk.Scripting;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Sensors;

/// <summary>
/// The pitot-static system (<c>"type": "sensor.pitot_static"</c>, research 14 A4 §2): what the pressure transducers
/// (the ADMs of an Airbus, the ADCs of a Boeing, the standby instruments) actually see.
/// <list type="bullet">
/// <item><b>Pitot probes</b>: the freestream total pressure (isentropic, Rayleigh above Mach 1; JSBSim
/// <c>FGAuxiliary::PitotTotalPressure</c>) scaled by the probe's angular recovery η(θ), 1 up to the probe's insensitive
/// angle and falling to the static pressure at 90° (Gracey, NACA TR-1303, 1957); a drain hole venting the head chamber
/// to the local static pressure; the line to the transducer as a Poiseuille resistance and a volume.</item>
/// <item><b>Static sources</b>: the ports of each source (usually a cross-connected pair, one on each side of the
/// fuselage) read p∞ + q_c·C_p with the <b>position error</b> C_p = a₀ + a_CL·C_L + a_α·α + a_M·M² + a_β2·β² ± a_β·β + Σ
/// configuration terms (the ± sideslip term cancels in the pair's mean, the residual is the FlightGear
/// <c>error-factor</c>); the hydrostatic difference between the port and the CG is included.</item>
/// <item><b>Blockages</b> (A1 failures <c>failures.pitot.&lt;id&gt;.inlet_blocked|drain_blocked</c>, <c>failures.static.&lt;id&gt;.port_blocked</c>):
/// a pitot with its inlet blocked and the drain open bleeds down to the static pressure (IAS → 0); with the drain
/// blocked too, the pressure is trapped and the airspeed indicator becomes an altimeter (IAS rises in a climb); a
/// blocked static source freezes the altimeter and the VSI and makes the IAS read low in a climb, high in a descent.</item>
/// </list>
/// Outputs <c>pitot.&lt;id&gt;.pressure_pa</c> and <c>static.&lt;id&gt;.pressure_pa</c> (at the transducer). The flight
/// is untouched: nothing here feeds back into the loads.
/// </summary>
public sealed class PitotStaticComponent : SensorComponent
{
    private readonly PitotStaticDefinition _def;
    private readonly Probe[] _probes;
    private readonly Source[] _sources;
    private VariableBus _bus = null!;
    private VarHandle _liftCoefficient;
    private bool _initialised;

    private sealed class Probe
    {
        public required PitotProbeDefinition Def;
        public Vec3d Position, Axis;
        public double InletArea, DrainArea, LineDiameter, LineLength, Volume, InsensitiveAngle;
        public VarHandle Out;
        public VarRef InletBlocked, DrainBlocked;
        public double Pressure;
    }

    private sealed class Source
    {
        public required StaticSourceDefinition Def;
        public Vec3d[] Ports = [];
        public double[] Sides = [];
        public double LineDiameter, LineLength, Volume;
        public VarHandle Out;
        public VarRef Blocked;
        public VarHandle[] TermVars = [];
        public double Pressure;
    }

    /// <summary>Builds the system from its definition.</summary>
    /// <param name="definition">The <c>sensor.pitot_static</c> entry of <c>flight_model.json</c>.</param>
    public PitotStaticComponent(PitotStaticDefinition definition) : base(definition.Name)
    {
        _def = definition;
        _probes = definition.Probes.Select(p => new Probe
        {
            Def = p,
            Position = Vec(p.Position),
            Axis = Unit(p.Axis, Vec3d.UnitX),
            InletArea = Area(p.InletDiameterMm),
            DrainArea = Area(p.DrainDiameterMm),
            LineDiameter = p.Line.DiameterMm * 1e-3,
            LineLength = p.Line.LengthM,
            Volume = p.Line.VolumeCm3 * 1e-6,
            InsensitiveAngle = p.InsensitiveAngleDeg * MathUtil.DegToRad,
        }).ToArray();
        _sources = definition.StaticSources.Select(s => new Source
        {
            Def = s,
            Ports = s.Ports.Select(p => Vec(p.Position)).ToArray(),
            Sides = s.Ports.Select(p => p.Side ?? Math.Sign(p.Position[1])).ToArray(),
            LineDiameter = s.Line.DiameterMm * 1e-3,
            LineLength = s.Line.LengthM,
            Volume = s.Line.VolumeCm3 * 1e-6,
        }).ToArray();
        if (_sources.Any(s => s.Ports.Length == 0))
            throw new Packages.PackageException($"{Name}: every static source needs at least one port.");
    }

    private static double Area(double diameterMm) => Math.PI * 0.25 * diameterMm * diameterMm * 1e-6;

    /// <summary>The definition this system was built from.</summary>
    public PitotStaticDefinition Definition => _def;

    /// <inheritdoc />
    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        _liftCoefficient = _def.LiftCoefficientVar.Length > 0
            ? bus.Register(_def.LiftCoefficientVar, "", 0)
            : VarHandle.Invalid;
        foreach (var p in _probes)
        {
            string id = p.Def.Id;
            p.Out = bus.Register($"pitot.{id}.pressure_pa", "Pa", 101325, Name, $"Total pressure at the {id} transducer");
            p.InletBlocked = RegisterFailure(bus, $"failures.pitot.{id}.inlet_blocked", $"Pitot {id}: inlet blocked (ice, insects, cover)");
            p.DrainBlocked = RegisterFailure(bus, $"failures.pitot.{id}.drain_blocked", $"Pitot {id}: drain hole blocked (water, ice)");
        }
        foreach (var s in _sources)
        {
            string id = s.Def.Id;
            s.Out = bus.Register($"static.{id}.pressure_pa", "Pa", 101325, Name, $"Static pressure at the {id} transducer");
            s.Blocked = RegisterFailure(bus, $"failures.static.{id}.port_blocked", $"Static source {id}: ports blocked (ice, tape)");
            s.TermVars = s.Def.PositionError.Terms.Select(t => bus.Register(t.Var, "", 0)).ToArray();
        }
    }

    /// <inheritdoc />
    public override void Repair() => _initialised = false;

    /// <summary>Angular recovery of a pitot probe: 1 inside the insensitive cone, then falling to 0 at 90° (Gracey).</summary>
    /// <param name="flowAngle">Angle between the probe axis and the local flow, rad.</param>
    /// <param name="insensitiveAngle">Half-angle within which the probe reads the full total pressure, rad.</param>
    /// <returns>η, 0–1 (the fraction of q_c the probe recovers).</returns>
    public static double AngularRecovery(double flowAngle, double insensitiveAngle)
    {
        double a = Math.Abs(flowAngle);
        if (a <= insensitiveAngle)
            return 1;
        double t = Math.Min(1, (a - insensitiveAngle) / (0.5 * Math.PI - insensitiveAngle));
        double c = Math.Cos(0.5 * Math.PI * t);
        return c * c;
    }

    /// <summary>Static-pressure position error of a source, Δp/q_c, for the current flight condition (one port side).</summary>
    /// <param name="error">The source's position error coefficients.</param>
    /// <param name="liftCoefficient">Aircraft lift coefficient.</param>
    /// <param name="alpha">Angle of attack, rad.</param>
    /// <param name="mach">Mach number.</param>
    /// <param name="beta">Sideslip, rad.</param>
    /// <param name="side">+1 right side, −1 left side, 0 on the centre line.</param>
    /// <returns>C_p referred to the impact pressure.</returns>
    public static double PositionError(PositionErrorDefinition error, double liftCoefficient, double alpha, double mach, double beta, double side) =>
        error.A0 + error.Cl * liftCoefficient + error.Alpha * alpha + error.Mach2 * mach * mach + error.Beta2 * beta * beta + side * error.Beta * beta;

    /// <inheritdoc />
    protected override void Measure(StepContext env, SensorFrame frame)
    {
        double qc = frame.ImpactPressure;
        double rho = frame.Density;
        double mu = frame.Viscosity;
        double dt = frame.Dt;
        double cl = _liftCoefficient.IsValid ? _bus[_liftCoefficient] : 0;
        // The lift coefficient means nothing at walking pace; keep the position error bounded.
        cl = Math.Clamp(cl, -1, 3.5);
        bool reset = !_initialised || dt <= 0;

        foreach (var p in _probes)
        {
            var local = frame.AirVelocityAt(p.Position);
            double speed = local.Length;
            double angle = speed > 1 ? Math.Acos(Math.Clamp(Vec3d.Dot(local, p.Axis) / speed, -1, 1)) : 0;
            double pStatic = frame.StaticPressureAt(p.Position);
            double tip = pStatic + qc * AngularRecovery(angle, p.InsensitiveAngle);
            double drain = pStatic + qc * p.Def.DrainPressureCoefficient;
            double inlet = p.InletBlocked.Value >= 0.5 ? 0 : p.InletArea;
            double drainArea = p.DrainBlocked.Value >= 0.5 ? 0 : p.DrainArea;
            double g = PneumaticLine.Conductance(p.LineDiameter, p.LineLength, mu);
            if (reset)
                p.Pressure = PneumaticLine.ChamberPressure(tip, inlet, drain, drainArea, tip, g, rho);
            double chamber = PneumaticLine.ChamberPressure(tip, inlet, drain, drainArea, p.Pressure, g, rho);
            if (dt > 0)
                p.Pressure = chamber + (p.Pressure - chamber) * Math.Exp(-dt / PneumaticLine.TimeConstant(p.Volume, g, p.Pressure));
            _bus[p.Out] = p.Pressure;
        }

        foreach (var s in _sources)
        {
            var e = s.Def.PositionError;
            double terms = 0;
            for (int i = 0; i < s.TermVars.Length; i++)
                terms += e.Terms[i].PerUnit * _bus[s.TermVars[i]];
            double sum = 0;
            for (int k = 0; k < s.Ports.Length; k++)
                sum += frame.StaticPressureAt(s.Ports[k])
                       + qc * (PositionError(e, cl, frame.Alpha, frame.Mach, frame.Beta, s.Sides[k]) + terms);
            double manifold = sum / s.Ports.Length;
            if (reset)
                s.Pressure = manifold;
            if (s.Blocked.Value < 0.5 && dt > 0)
            {
                double g = PneumaticLine.Conductance(s.LineDiameter, s.LineLength, mu);
                s.Pressure = manifold + (s.Pressure - manifold) * Math.Exp(-dt / PneumaticLine.TimeConstant(s.Volume, g, s.Pressure));
            }
            _bus[s.Out] = s.Pressure;
        }
        _initialised = true;
    }
}
