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
    /// The mean aerodynamic chord the load sheet refers the CG to. Null: the CG is published in metres only; set: also
    /// as <c>mass.cg_pct_mac</c> = 100·(LEMAC − x_cg)/MAC (aft stations have negative x).
    /// </summary>
    public MeanAerodynamicChordDefinition? Mac { get; set; }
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
