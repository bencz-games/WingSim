using System.Text.Json;
using System.Text.Json.Serialization;
using WingSim.Systems.Naming;

namespace WingSim.FgImport;

/// <summary>
/// A package's map from FlightGear/JSBSim properties to WingSim variables (<c>import/fg-property-map.json</c>, schema
/// <c>wingsim.fg-property-map/1</c>; research 14 A2 §3.4): everything that crosses between the imported systems and
/// the physics or the cockpit controls.
/// <list type="bullet">
/// <item><see cref="Inputs"/>: the FlightGear property is computed from a WingSim variable: <c>fg = wingsim · scale + offset</c>;</item>
/// <item><see cref="Outputs"/>: a WingSim variable is computed from the FlightGear property: <c>wingsim = fg · scale + offset</c>;</item>
/// <item><see cref="Constants"/>: a property nothing produces in WingSim, held at a declared value (with the reason);</item>
/// <item><see cref="PhysicsPrefixes"/>: JSBSim subtrees that belong to the physics; a graph that writes them is reported;</item>
/// <item><see cref="Renames"/>: properties whose mechanical bus name is a WingSim variable of another producer (the
/// A320's <c>/engines/engine[n]/state</c> would be <c>engines.N.state</c>, the turbofan's state), named apart.</item>
/// </list>
/// Paths are absolute FlightGear paths; JSBSim's relative ones are written under <c>/fdm/jsbsim/</c>.
/// </summary>
public sealed class PropertyMapDocument
{
    /// <summary>The schema identifier.</summary>
    public const string SchemaId = "wingsim.fg-property-map/1";

    /// <summary>Schema identifier.</summary>
    public string Schema { get; set; } = SchemaId;

    /// <summary>Free-form description.</summary>
    public string? Description { get; set; }

    /// <summary>Properties computed from WingSim variables.</summary>
    public List<PropertyMapEntry> Inputs { get; set; } = [];

    /// <summary>WingSim variables computed from properties.</summary>
    public List<PropertyMapEntry> Outputs { get; set; } = [];

    /// <summary>Properties held constant.</summary>
    public List<PropertyConstant> Constants { get; set; } = [];

    /// <summary>JSBSim subtrees owned by the physics.</summary>
    public List<string> PhysicsPrefixes { get; set; } = [];

    /// <summary>
    /// Properties named apart from the mechanical rule (<see cref="FgPropertyPath"/>): their rule name is a variable another
    /// WingSim producer registers, and a graph output there would overwrite it every step (the runtime refuses such a
    /// graph, <c>SystemGraph.Register</c>).
    /// </summary>
    public List<PropertyRename> Renames { get; set; } = [];

    /// <summary>String properties carried as numbers: each string's code (the graph compares codes where FlightGear compared strings).</summary>
    public List<PropertyEnumeration> Enumerations { get; set; } = [];

    /// <summary>
    /// The 3D model's properties read from WingSim variables (<c>fg = wingsim · scale + offset</c>; <c>{side}</c> in the
    /// variable is the node's side, L or R). Not used by the systems import: the model converter
    /// (<c>tools/blender/fgconvert/assemble.py</c>) binds the FlightGear model's animations through them, so the surfaces,
    /// flaps, slats and gear doors move with the WingSim flight controls and gear, not with the graph's own copies.
    /// </summary>
    public List<PropertyMapEntry> Model { get; set; } = [];

    /// <summary>Reads a map.</summary>
    /// <param name="path">File.</param>
    /// <returns>The map.</returns>
    public static PropertyMapDocument Read(string path)
    {
        using var stream = File.OpenRead(path);
        var map = JsonSerializer.Deserialize(stream, PropertyMapJson.Default.PropertyMapDocument) ?? throw new InvalidDataException($"{path}: empty.");
        if (map.Schema != SchemaId)
            throw new InvalidDataException($"{path}: schema '{map.Schema}', expected '{SchemaId}'.");
        return map;
    }

    /// <summary>Canonical path of an entry's property.</summary>
    /// <param name="fg">Path as written in the map.</param>
    /// <returns>Canonical path.</returns>
    public static string Canonical(string fg) => FgPropertyPath.Parse(fg, false).Canonical;
}

/// <summary>An affine link between a property and a WingSim variable.</summary>
public sealed class PropertyMapEntry
{
    /// <summary>The FlightGear property.</summary>
    public string Fg { get; set; } = "";

    /// <summary>The WingSim variable.</summary>
    public string WingSim { get; set; } = "";

    /// <summary>Multiplier.</summary>
    public double Scale { get; set; } = 1;

    /// <summary>Offset.</summary>
    public double Offset { get; set; }

    /// <summary>Why, and the conversion in words.</summary>
    public string? Note { get; set; }
}

/// <summary>A string property carried on the bus as a number.</summary>
public sealed class PropertyEnumeration
{
    /// <summary>The FlightGear property.</summary>
    public string Fg { get; set; } = "";

    /// <summary>The strings and their codes (0 for the empty string).</summary>
    public Dictionary<string, double> Values { get; set; } = [];

    /// <summary>The string FlightGear initialises the node with (its code is the pending input's initial value).</summary>
    public string? Initial { get; set; }

    /// <summary>Where the list of strings comes from.</summary>
    public string? Note { get; set; }
}

/// <summary>A property named apart from the mechanical rule.</summary>
public sealed class PropertyRename
{
    /// <summary>The FlightGear property.</summary>
    public string Fg { get; set; } = "";

    /// <summary>Its bus name.</summary>
    public string Var { get; set; } = "";

    /// <summary>The WingSim variable its rule name collides with, and why it is a different signal.</summary>
    public string? Note { get; set; }
}

/// <summary>A property held at a constant.</summary>
public sealed class PropertyConstant
{
    /// <summary>The FlightGear property.</summary>
    public string Fg { get; set; } = "";

    /// <summary>Its value.</summary>
    public double Value { get; set; }

    /// <summary>Why it is constant.</summary>
    public string? Note { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(PropertyMapDocument))]
internal sealed partial class PropertyMapJson : JsonSerializerContext;
