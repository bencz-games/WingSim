using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Executive;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Sensors;

/// <summary>
/// The standby magnetic compass (<c>"type": "sensor.standby_compass"</c>, research 14 A4 §4.3): a magnet-and-card float
/// on a pivot in a fluid-filled bowl.
/// <list type="bullet">
/// <item>The card is pendulous: it tilts toward the <b>apparent</b> vertical (the specific force), not the true one,
/// within the bowl's travel. In a coordinated turn it lies in the wings' plane; under acceleration it tips fore and aft.</item>
/// <item>The magnet aligns with the projection of the Earth's field (WMM2025 at the aircraft) on the tilted card plane.
/// With a strong vertical component (dip 60° in mid latitudes) that projection swings: the northerly turning error
/// (the card lags in turns through north, leads through south, in the northern hemisphere) and the acceleration error
/// (accelerating on an east or west heading shows a turn to the north) <b>emerge</b> from the geometry; at the magnetic
/// equator (no dip) they vanish. FAA-H-8083-25C, ch. 8.</item>
/// <item>The card swings as a damped second-order system about its pivot, driven by the bowl's rotation through the
/// fluid (ψ̈_c = ψ̈_bowl − ω_n²·sin(ψ_c − ψ_eq) − 2ζω_n·ψ̇_c).</item>
/// <item>Installation deviation A + B sin ψ + C cos ψ + D sin 2ψ + E cos 2ψ (the deviation card).</item>
/// </list>
/// Output <c>compass.standby_deg</c> (what the lubber line shows, magnetic).
/// </summary>
public sealed class StandbyCompassComponent : SensorComponent
{
    private readonly StandbyCompassDefinition _def;
    private VariableBus _bus = null!;
    private VarHandle _out;
    private Vec3d _cardDown = Vec3d.UnitZ;
    private double _reading, _rate, _bowlRate;
    private GeomagneticField _field;
    private double _fieldAge = double.PositiveInfinity;
    private bool _initialised;

    /// <summary>Builds the compass.</summary>
    /// <param name="definition">The <c>sensor.standby_compass</c> entry.</param>
    public StandbyCompassComponent(StandbyCompassDefinition definition) : base(definition.Name) => _def = definition;

    /// <summary>The card reading, rad (magnetic, before wrapping).</summary>
    public double Reading => _reading;

    /// <summary>The heading the card would settle at, given the current tilt and field, rad.</summary>
    public double Equilibrium { get; private set; }

    /// <inheritdoc />
    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        _out = bus.Register("compass.standby_deg", "deg", 0, Name, "Standby magnetic compass reading");
    }

    /// <inheritdoc />
    public override void Repair() => _initialised = false;

    /// <summary>Card heading in equilibrium for a field and a card attitude, rad.</summary>
    /// <param name="fieldBody">Earth's field in body axes (any unit).</param>
    /// <param name="cardDown">The card's "down" axis in body axes (unit).</param>
    /// <returns>Magnetic heading read at the lubber line, rad.</returns>
    public static double CardHeading(Vec3d fieldBody, Vec3d cardDown)
    {
        var inPlane = fieldBody - cardDown * Vec3d.Dot(fieldBody, cardDown);
        var nose = (Vec3d.UnitX - cardDown * cardDown.X).Normalized();
        var right = Vec3d.Cross(cardDown, nose);
        return Math.Atan2(-Vec3d.Dot(inPlane, right), Vec3d.Dot(inPlane, nose));
    }

    /// <inheritdoc />
    protected override void Measure(StepContext env, SensorFrame frame)
    {
        double dt = frame.Dt;
        _fieldAge += dt;
        if (_fieldAge >= 1.0 || !_initialised)
        {
            _field = WorldMagneticModel.Current.Field(frame.Geodetic, frame.DecimalYear);
            _fieldAge = 0;
        }
        var fieldBody = frame.BodyToNed.InverseRotate(new Vec3d(_field.North, _field.East, _field.Down));

        // Pendulous card: tilts toward −f within the bowl.
        var f = frame.SpecificForceBody;
        var apparentDown = f.LengthSquared > 1 ? -f.Normalized() : Vec3d.UnitZ;
        double maxTilt = _def.MaxTiltDeg * MathUtil.DegToRad;
        if (!_initialised || dt <= 0)
            _cardDown = apparentDown;
        else
            _cardDown = (_cardDown + (apparentDown - _cardDown) * (1 - Math.Exp(-dt / _def.TiltTimeConstant))).Normalized();
        double tilt = Math.Acos(Math.Clamp(_cardDown.Z, -1, 1));
        if (tilt > maxTilt)
        {
            var horizontal = new Vec3d(_cardDown.X, _cardDown.Y, 0).Normalized();
            _cardDown = horizontal * Math.Sin(maxTilt) + Vec3d.UnitZ * Math.Cos(maxTilt);
        }

        double psi = CardHeading(fieldBody, _cardDown);
        psi += Deviation(psi);
        Equilibrium = psi;
        // Rotation of the bowl (the airframe) about the card's axis, relative to the Earth's field.
        double bowlRate = Vec3d.Dot(frame.AngularRateBody, _cardDown);
        if (!_initialised || dt <= 0)
        {
            _reading = psi;
            _rate = 0;
            _bowlRate = bowlRate;
            _initialised = true;
        }
        else
        {
            double wn = 2 * Math.PI / _def.PeriodS;
            double bowlAccel = (bowlRate - _bowlRate) / dt;
            _bowlRate = bowlRate;
            double error = MathUtil.WrapPi(_reading - psi);
            double accel = bowlAccel - wn * wn * Math.Sin(error) - 2 * _def.Damping * wn * _rate;
            _rate += accel * dt;
            _reading += _rate * dt;
        }
        _bus[_out] = MathUtil.Wrap2Pi(_reading) * MathUtil.RadToDeg;
    }

    private double Deviation(double psi)
    {
        var c = _def.Deviation;
        if (c.Length < 5)
            return 0;
        return (c[0] + c[1] * Math.Sin(psi) + c[2] * Math.Cos(psi) + c[3] * Math.Sin(2 * psi) + c[4] * Math.Cos(2 * psi))
               * MathUtil.DegToRad;
    }
}
