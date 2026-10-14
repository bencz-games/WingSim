using System.Text.Json;
using WingSim.Packages;

namespace WingSim.FlightDynamics.Executive;

/// <summary>
/// Maps <c>"type"</c> strings in <c>flight_model.json</c> to component factories. Built-in types are
/// registered by default; engine extensions (rotors, envelopes…) register their own.
/// </summary>
public sealed class ComponentRegistry
{
    private readonly Dictionary<string, Func<JsonElement, FlightComponent>> _factories = new(StringComparer.Ordinal);

    public static ComponentRegistry CreateDefault()
    {
        var r = new ComponentRegistry();
        var ctx = FlightModelJsonContext.Default;
        r.Register("aero.surface", e => new Aerodynamics.AeroSurfaceComponent(Read(e, ctx.AeroSurfaceDefinition)));
        r.Register("aero.body", e => new Aerodynamics.AeroBodyComponent(Read(e, ctx.AeroBodyDefinition)));
        r.Register("propulsion.turbofan", e => new Propulsion.TurbofanComponent(Read(e, ctx.TurbofanDefinition)));
        r.Register("propulsion.propeller", e => new Propulsion.PropellerComponent(Read(e, ctx.PropellerDefinition)));
        r.Register("propulsion.turboshaft", e => new Propulsion.TurboshaftComponent(Read(e, ctx.TurboshaftDefinition)));
        r.Register("propulsion.piston", e => new Propulsion.PistonComponent(Read(e, ctx.PistonDefinition)));
        r.Register("gear.strut", e => new GroundReactions.LandingGearComponent(Read(e, ctx.LandingGearDefinition)));
        r.Register("contact.points", e => new GroundReactions.ContactPointsComponent(Read(e, ctx.ContactPointsDefinition)));
        r.Register("structure.beam", e => new Structures.StructureBeamComponent(Read(e, ctx.StructureBeamDefinition)));
        r.Register("sensor.pitot_static", e => new Sensors.PitotStaticComponent(Read(e, ctx.PitotStaticDefinition)));
        r.Register("sensor.aoa_vane", e => new Sensors.AoaVaneComponent(Read(e, ctx.AoaVaneDefinition)));
        r.Register("sensor.tat_probe", e => new Sensors.TatProbeComponent(Read(e, ctx.TatProbeDefinition)));
        r.Register("sensor.inertial_unit", e => new Sensors.InertialUnitComponent(Read(e, ctx.InertialUnitDefinition)));
        r.Register("sensor.radio_altimeter", e => new Sensors.RadioAltimeterComponent(Read(e, ctx.RadioAltimeterDefinition)));
        r.Register("sensor.standby_compass", e => new Sensors.StandbyCompassComponent(Read(e, ctx.StandbyCompassDefinition)));
        r.Register("sensor.magnetometer", e => new Sensors.MagnetometerComponent(Read(e, ctx.MagnetometerDefinition)));
        r.Register("sensor.nav_receiver", e => new Sensors.NavReceiverComponent(Read(e, ctx.NavReceiverDefinition)));
        return r;
    }

    public IEnumerable<string> Types => _factories.Keys;

    public void Register(string type, Func<JsonElement, FlightComponent> factory) => _factories[type] = factory;

    public FlightComponent Create(JsonElement element)
    {
        if (!element.TryGetProperty("type", out var typeProperty) || typeProperty.GetString() is not { } type)
            throw new PackageException("flight_model.json: every component needs a \"type\".");
        if (!_factories.TryGetValue(type, out var factory))
            throw new PackageException($"flight_model.json: unknown component type '{type}'. Known: {string.Join(", ", _factories.Keys)}.");
        return factory(element);
    }

    private static T Read<T>(JsonElement element, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
    {
        try
        {
            return element.Deserialize(info) ?? throw new PackageException("flight_model.json: empty component.");
        }
        catch (JsonException ex)
        {
            throw new PackageException($"flight_model.json: {ex.Message}", ex);
        }
    }
}
