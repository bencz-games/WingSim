using System.Text.Json.Serialization;

namespace WingSim.Aircraft.Packages;

/// <summary><c>package.json</c>: identity of the package and where its parts live.</summary>
public sealed class PackageManifest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Free-form category used by the UI: airliner, ga, helicopter, fighter, glider, balloon…</summary>
    public string Category { get; set; } = "";

    public string Version { get; set; } = "0.0.0";
    public string Credits { get; set; } = "CREDITS.md";
    public string Model { get; set; } = "model/model.glb";
    public string Variables { get; set; } = "variables.json";
    public string Animations { get; set; } = "animations.json";
    public string? FlightModel { get; set; }

    /// <summary>Exterior lights (<c>lights.json</c>, optional; see <see cref="Lighting.LightsDocument"/>).</summary>
    public string? Lights { get; set; }

    /// <summary>C# script files, compiled together, executed in this order.</summary>
    public List<string> Scripts { get; set; } = [];

    /// <summary>
    /// Cockpit set-up per start situation (<c>runway</c>, <c>approach</c>, <c>cruise</c>…): variable → value,
    /// applied before the aircraft is placed (so the trim sees the configuration) and again after. Lets each
    /// package start configured the way its crew would (take-off flaps, trim, RTO), without the host knowing
    /// the aircraft.
    /// </summary>
    public Dictionary<string, Dictionary<string, double>> StartStates { get; set; } = [];
}

/// <summary>One entry of <c>variables.json</c>.</summary>
public sealed class VariableDefinition
{
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public double Initial { get; set; }
    public string Description { get; set; } = "";
}

/// <summary><c>animations.json</c>: declarative bindings from variables to model nodes.</summary>
public sealed class AnimationDocument
{
    public List<AnimationBinding> Bindings { get; set; } = [];
}

/// <summary>
/// A binding drives one node (or a chain of bones for <see cref="Beam"/>). Exactly one of the
/// behaviour members must be set. Angles are degrees, translations metres in aircraft body axes
/// (X forward, Y right, Z down) so authors never need to know a node's local orientation.
/// </summary>
public sealed class AnimationBinding
{
    public string? Node { get; set; }
    public List<string>? Nodes { get; set; }

    public RotateBehaviour? Rotate { get; set; }
    public SpinBehaviour? Spin { get; set; }
    public TranslateBehaviour? Translate { get; set; }
    public KeyframeBehaviour? Keyframes { get; set; }
    public BeamBehaviour? Beam { get; set; }

    [JsonIgnore]
    public IEnumerable<string> TargetNodes => Node is not null ? [Node] : Nodes ?? [];
}

/// <summary>Rotation about the node's local X axis (its hinge): <c>angle = var * Scale + Offset</c>.</summary>
public sealed class RotateBehaviour
{
    public string Var { get; set; } = "";
    public double Scale { get; set; } = 1.0;
    public double Offset { get; set; }
}

/// <summary>Continuous rotation about local X at <c>var</c> revolutions per minute.</summary>
public sealed class SpinBehaviour
{
    public string Var { get; set; } = "";
    public double Scale { get; set; } = 1.0;

    /// <summary>
    /// Number of identical blades/spokes. When set, the visible step per rendered frame is capped below
    /// half the blade spacing so fast rotors never strobe (the "wagon wheel" effect) at any frame rate.
    /// </summary>
    public int Blades { get; set; }
}

/// <summary>Translation along a body-axis direction: <c>offset = Axis * (var * Scale)</c>.</summary>
public sealed class TranslateBehaviour
{
    public string Var { get; set; } = "";
    public double[] Axis { get; set; } = [0, 0, 1];
    public double Scale { get; set; } = 1.0;
}

/// <summary>Piecewise-linear pose as a function of one variable (Fowler flaps, slat tracks, gear doors).</summary>
public sealed class KeyframeBehaviour
{
    public string Var { get; set; } = "";
    public List<Keyframe> Keys { get; set; } = [];
}

public sealed class Keyframe
{
    /// <summary>Value of the driving variable at this key.</summary>
    public double At { get; set; }

    /// <summary>Rotation about local X, degrees.</summary>
    public double Rotate { get; set; }

    /// <summary>Translation in body axes (X fwd, Y right, Z down), metres.</summary>
    public double[] Translate { get; set; } = [0, 0, 0];
}

/// <summary>
/// Flexible beam (wing): bone <c>i</c> (1-based) bends about its local X by <c>Bend</c> and twists about
/// its local Y by <c>Twist</c>. Variable names contain <c>{i}</c>, replaced by the two-digit bone index.
/// Values are radians, relative to the previous bone (what a beam element's slope change is).
/// </summary>
public sealed class BeamBehaviour
{
    public string Bend { get; set; } = "";
    public string? Twist { get; set; }

    public static string VariableFor(string pattern, int index) =>
        pattern.Replace("{i}", index.ToString("00", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(PackageManifest))]
[JsonSerializable(typeof(List<VariableDefinition>))]
[JsonSerializable(typeof(AnimationDocument))]
[JsonSerializable(typeof(Lighting.LightsDocument))]
internal sealed partial class PackageJsonContext : JsonSerializerContext;
