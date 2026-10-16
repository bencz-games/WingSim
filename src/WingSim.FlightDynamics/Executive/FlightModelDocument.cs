using System.Text.Json.Serialization;
using System.Text.Json;
using WingSim.FlightDynamics.MassBalance;

namespace WingSim.FlightDynamics.Executive;

/// <summary>
/// <c>flight_model.json</c>. Positions are metres in body axes (X forward, Y right, Z down) measured from
/// the model datum (nose tip on the fuselage centre line), i.e. aft stations have negative X.
/// Angles are degrees. Components are polymorphic on their <c>type</c> and resolved by the
/// <see cref="ComponentRegistry"/>, so new component kinds never change this document class.
/// </summary>
public sealed class FlightModelDocument
{
    public ReferenceGeometry Reference { get; set; } = new();
    public MassDefinition Mass { get; set; } = new();
    public List<JsonElement> Components { get; set; } = [];
}

public sealed class ReferenceGeometry
{
    public double WingArea { get; set; }
    public double Span { get; set; }
    public double Chord { get; set; }
}

public sealed class MassDefinition
{
    public double EmptyMass { get; set; }
    public double[] EmptyCg { get; set; } = [0, 0, 0];

    /// <summary>Ixx, Iyy, Izz, Ixz about the empty CG, kg·m².</summary>
    public double[] EmptyInertia { get; set; } = [1, 1, 1, 0];

    public List<PointMassDefinition> Payload { get; set; } = [];
    public List<TankDefinition> Tanks { get; set; } = [];

    /// <summary>Crossfeed valve (bool variable): joins the engine feed manifolds. Empty: no crossfeed.</summary>
    public string CrossfeedVar { get; set; } = "";

    /// <summary>
    /// The boost pumps of the feed lines can fail: the mass model registers <c>failures.fuel.pump.&lt;name&gt;</c> for each
    /// pump variable (name = its last segment, <c>controls.fuel.pump.l_fwd</c> → <c>l_fwd</c>) and a failed pump no longer
    /// pressurises its line. For packages whose pump variables are the cockpit switches (737); a package with a fuel
    /// system script that publishes the pumps' running state already includes their failures (A320) and leaves it off.
    /// </summary>
    public bool PumpFailures { get; set; }

    /// <summary>
    /// The mean aerodynamic chord the load sheet refers the CG to. Null: the CG is published in metres only; set: also
    /// as <c>mass.cg_pct_mac</c> = 100·(LEMAC − x_cg)/MAC (aft stations have negative x).
    /// </summary>
    public MeanAerodynamicChordDefinition? Mac { get; set; }

    /// <summary>Certified weight limits the load sheet checks (MTOW, MLW, MZFW, maximum taxi), kg. Null: not declared.</summary>
    public WeightLimitsDefinition? Limits { get; set; }

    /// <summary>The approved CG envelope in % MAC by gross mass (needs <see cref="Mac"/>). Null: not declared.</summary>
    public CgEnvelopeDefinition? CgEnvelope { get; set; }

    /// <summary>
    /// The manufacturer's standard fill order: groups of tank names filled one after the other, the tanks of a group
    /// evenly (737: both mains, then the centre). Empty: by reverse burn priority. Tanks not named are filled last.
    /// </summary>
    public List<List<string>> FillOrder { get; set; } = [];

    /// <summary>Lateral fuel balance: the tank pairs the manufacturer limits the imbalance of, with the limit.</summary>
    public List<FuelImbalanceDefinition> Imbalance { get; set; } = [];
}

/// <summary>Certified weight limits (type certificate / AFM), kg; 0 = not declared.</summary>
public sealed class WeightLimitsDefinition
{
    /// <summary>Maximum taxi (ramp) mass.</summary>
    public double MaxTaxi { get; set; }

    /// <summary>Maximum take-off mass (MTOW).</summary>
    public double MaxTakeoff { get; set; }

    /// <summary>Maximum landing mass (MLW).</summary>
    public double MaxLanding { get; set; }

    /// <summary>Maximum zero-fuel mass (MZFW).</summary>
    public double MaxZeroFuel { get; set; }
}

/// <summary>
/// The approved CG envelope: forward and aft limits in % MAC as piecewise-linear functions of the gross mass, each a
/// list of <c>[mass kg, % MAC]</c> points (ascending mass). The envelope covers the masses between its first and last
/// points.
/// </summary>
public sealed class CgEnvelopeDefinition
{
    /// <summary>Forward limit, <c>[mass kg, % MAC]</c>.</summary>
    public double[][] Forward { get; set; } = [];

    /// <summary>Aft limit, <c>[mass kg, % MAC]</c>.</summary>
    public double[][] Aft { get; set; } = [];
}

/// <summary>
/// A pair of tank groups whose lateral imbalance the manufacturer limits (737: main 1 against main 2, 453 kg; A320: the
/// inner tanks with a limit that depends on the fuel in the heavier one, and the outer tanks).
/// </summary>
public sealed class FuelImbalanceDefinition
{
    /// <summary>Name of the pair (bus: <c>fuel.imbalance.&lt;name&gt;.*</c>).</summary>
    public string Name { get; set; } = "";

    /// <summary>Tanks on the left side.</summary>
    public string[] Left { get; set; } = [];

    /// <summary>Tanks on the right side.</summary>
    public string[] Right { get; set; } = [];

    /// <summary>
    /// Maximum imbalance in flight and for landing, kg, as <c>[fuel in the heavier side kg, maximum imbalance kg]</c>
    /// points (linear between them, constant beyond). One point: a constant limit.
    /// </summary>
    public double[][] Limit { get; set; } = [];

    /// <summary>Maximum imbalance for take-off, same form (empty: <see cref="Limit"/>).</summary>
    public double[][] TakeoffLimit { get; set; } = [];
}

/// <summary>Reference mean aerodynamic chord of the load and trim sheet (the manufacturer's, not the strip model's).</summary>
public sealed class MeanAerodynamicChordDefinition
{
    /// <summary>Body x of the leading edge of the MAC, m (datum: nose tip; aft is negative).</summary>
    public double Lemac { get; set; }

    /// <summary>Length of the MAC, m.</summary>
    public double Length { get; set; }
}

public sealed class PointMassDefinition
{
    public string Name { get; set; } = "";
    public double Mass { get; set; }
    public double[] Position { get; set; } = [0, 0, 0];
}

public sealed class TankDefinition
{
    public string Name { get; set; } = "";

    /// <summary>The manufacturer's name of the tank for the load sheet ("Main tank 1", "Left outer"); empty: from <see cref="Name"/>.</summary>
    public string Label { get; set; } = "";
    public double Capacity { get; set; }
    public double Initial { get; set; }
    public double[] Position { get; set; } = [0, 0, 0];

    /// <summary>Lower numbers are burned first (centre tank before wing tanks on airliners).</summary>
    public int Priority { get; set; }

    /// <summary>Trapped fuel below the pump inlets, kg: part of the tank content that never reaches an engine.</summary>
    public double Unusable { get; set; }

    /// <summary>Engines this tank can feed (see <see cref="MassModel"/>). None: the tank feeds no engine directly.</summary>
    public List<TankFeedDefinition> Feeds { get; set; } = [];
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(FlightModelDocument))]
[JsonSerializable(typeof(Aerodynamics.AeroSurfaceDefinition))]
[JsonSerializable(typeof(Aerodynamics.AeroBodyDefinition))]
[JsonSerializable(typeof(Propulsion.TurbofanDefinition))]
[JsonSerializable(typeof(Propulsion.PropellerDefinition))]
[JsonSerializable(typeof(Propulsion.TurboshaftDefinition))]
[JsonSerializable(typeof(Propulsion.PistonDefinition))]
[JsonSerializable(typeof(GroundReactions.LandingGearDefinition))]
[JsonSerializable(typeof(GroundReactions.ContactPointsDefinition))]
[JsonSerializable(typeof(Structures.StructureBeamDefinition))]
[JsonSerializable(typeof(Sensors.PitotStaticDefinition))]
[JsonSerializable(typeof(Sensors.AoaVaneDefinition))]
[JsonSerializable(typeof(Sensors.TatProbeDefinition))]
[JsonSerializable(typeof(Sensors.InertialUnitDefinition))]
[JsonSerializable(typeof(Sensors.RadioAltimeterDefinition))]
[JsonSerializable(typeof(Sensors.StandbyCompassDefinition))]
[JsonSerializable(typeof(Sensors.MagnetometerDefinition))]
[JsonSerializable(typeof(Sensors.NavReceiverDefinition))]
internal sealed partial class FlightModelJsonContext : JsonSerializerContext;
