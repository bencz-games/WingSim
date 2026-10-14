using WingSim.FlightDynamics.Executive;
using WingSim.Sdk.Control;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Sensors;

/// <summary>
/// A total air temperature probe (<c>"type": "sensor.tat_probe"</c>, research 14 A4 §3): the air brought nearly to rest
/// in the probe warms by the kinetic temperature, recovered with the probe's factor r,
/// TAT_ind = SAT·(1 + r·(γ−1)/2·M²) (r ≈ 0.98 for a Rosemount 102-type probe), seen through the sensing element's
/// first-order lag. The ADR divides it back by (1 + 0.2·r_ADC·M²) to get the SAT. Failures through a <see cref="Sensor"/>
/// stage on <c>failures.tat.N</c>. Output <c>tat.N.temperature_k</c>.
/// (The sensor reading near 0 °C in ice crystals, Mason, Strapp &amp; Chow 2006, waits for the cloud water content of
/// the weather field.)
/// </summary>
public sealed class TatProbeComponent : SensorComponent
{
    private readonly TatProbeDefinition _def;
    private Sensor _element = null!;
    private VariableBus _bus = null!;
    private VarHandle _out;
    private bool _initialised;

    /// <summary>Builds the probe.</summary>
    /// <param name="definition">The <c>sensor.tat_probe</c> entry.</param>
    public TatProbeComponent(TatProbeDefinition definition) : base(definition.Name) => _def = definition;

    /// <inheritdoc />
    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        int n = _def.Index;
        _out = bus.Register($"tat.{n}.temperature_k", "K", 288.15, Name, "Total air temperature measured by the probe");
        _element = CreateSensorStage(bus, $"failures.tat.{n}", Seed(Name, (ulong)n), $"TAT probe {n} (SensorFailure)");
        _element.TimeConstant = _def.TimeConstant;
        _element.Minimum = 173.15;
        _element.Maximum = 373.15;
        _element.FailureBias = 20;
    }

    /// <inheritdoc />
    public override void Repair() => _initialised = false;

    /// <summary>The temperature the probe recovers, K.</summary>
    /// <param name="staticTemperature">SAT, K.</param>
    /// <param name="mach">Mach number.</param>
    /// <param name="recovery">Recovery factor.</param>
    /// <returns>Indicated TAT before the element's lag, K.</returns>
    public static double Recovered(double staticTemperature, double mach, double recovery) =>
        staticTemperature * (1 + recovery * 0.2 * mach * mach);

    /// <inheritdoc />
    protected override void Measure(StepContext env, SensorFrame frame)
    {
        double t = Recovered(frame.StaticTemperature, frame.Mach, _def.Recovery);
        if (!_initialised)
        {
            _element.Reset(t);
            _initialised = true;
        }
        _bus[_out] = _element.Update(t, frame.Dt);
    }
}
