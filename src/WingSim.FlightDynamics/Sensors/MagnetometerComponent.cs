using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Stochastic;
using WingSim.FlightDynamics.Executive;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Sensors;

/// <summary>
/// A three-axis magnetometer (<c>"type": "sensor.magnetometer"</c>): the Earth's field (WMM2025, refreshed at the
/// package's rate as JSBSim's <c>FGMagnetometer::updateInertialMag</c> does) rotated into body axes, distorted by the
/// airframe's soft iron and offset by its hard iron, plus noise. The raw field a flux valve or an AHRS's
/// magnetometer delivers; heading computation and compensation (the "swing") are avionics. Outputs
/// <c>magnetometer.N.bx_nt|by_nt|bz_nt</c>.
/// </summary>
public sealed class MagnetometerComponent : SensorComponent
{
    private readonly MagnetometerDefinition _def;
    private readonly Mat3d _softIron;
    private readonly Vec3d _hardIron;
    private readonly ulong _seed;
    private VariableBus _bus = null!;
    private VarHandle _bx, _by, _bz;
    private GeomagneticField _field;
    private double _fieldAge = double.PositiveInfinity;
    private ulong _counter;

    /// <summary>Builds the magnetometer.</summary>
    /// <param name="definition">The <c>sensor.magnetometer</c> entry.</param>
    public MagnetometerComponent(MagnetometerDefinition definition) : base(definition.Name)
    {
        _def = definition;
        var m = definition.SoftIron;
        _softIron = m.Length == 9 ? new Mat3d(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8]) : Mat3d.Identity;
        _hardIron = Vec(definition.HardIronNt);
        _seed = Seed(definition.Name, (ulong)definition.Index);
    }

    /// <inheritdoc />
    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        string p = $"magnetometer.{_def.Index}.";
        _bx = bus.Register(p + "bx_nt", "nT", 0, Name, "Magnetic field along body X");
        _by = bus.Register(p + "by_nt", "nT", 0, Name, "Magnetic field along body Y");
        _bz = bus.Register(p + "bz_nt", "nT", 0, Name, "Magnetic field along body Z");
    }

    /// <inheritdoc />
    public override void Repair()
    {
        _fieldAge = double.PositiveInfinity;
        _counter = 0;
    }

    /// <inheritdoc />
    protected override void Measure(StepContext env, SensorFrame frame)
    {
        _fieldAge += frame.Dt;
        if (_fieldAge >= 1.0 / Math.Max(_def.FieldRateHz, 1e-3))
        {
            _field = WorldMagneticModel.Current.Field(frame.Geodetic, frame.DecimalYear);
            _fieldAge = 0;
        }
        var body = frame.BodyToNed.InverseRotate(new Vec3d(_field.North, _field.East, _field.Down));
        var m = _softIron * body + _hardIron;
        ulong n = ++_counter;
        double s = _def.NoiseNt;
        _bus[_bx] = m.X + s * CounterRng.Normal(_seed, 0x4D, n, 0);
        _bus[_by] = m.Y + s * CounterRng.Normal(_seed, 0x4D, n, 1);
        _bus[_bz] = m.Z + s * CounterRng.Normal(_seed, 0x4D, n, 2);
    }
}
