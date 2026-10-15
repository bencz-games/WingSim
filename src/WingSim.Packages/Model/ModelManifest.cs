namespace WingSim.Packages.Model;

/// <summary>
/// <c>model/model.json</c> (schema <c>wingsim.model/1</c>, research 14 E1 §3.1): the aircraft's 3D model as a list of
/// glTF parts instead of one file, so engine variants share one airframe and the flight deck (the largest block of
/// geometry) is drawn only when the camera is in or near it. Every part is in the same model space (nose datum); a part
/// attached to a node of an earlier part follows that node's motion relative to its rest pose (engines on their wing
/// bone). A package whose <c>model</c> is a <c>.glb</c> keeps working: it is one part.
/// </summary>
public sealed class ModelManifestDocument
{
    /// <summary>The schema identifier.</summary>
    public const string SchemaId = "wingsim.model/1";

    /// <summary>Schema identifier.</summary>
    public string Schema { get; set; } = SchemaId;

    /// <summary>Parts in load order; an attachment names a node of an earlier part.</summary>
    public List<ModelPartDefinition> Parts { get; set; } = [];

    /// <summary>Variant groups: a part with <see cref="ModelPartDefinition.Variant"/> takes its glb from the chosen option.</summary>
    public Dictionary<string, ModelVariantGroup> Variants { get; set; } = [];

    /// <summary>
    /// GPU block compression of the parts' textures at load (<c>"bc"</c>: BC1 for opaque colour, BC3 for colour with
    /// alpha and for normal maps), or <c>"none"</c>. The package keeps small PNG/JPEG images; VRAM holds compressed ones.
    /// </summary>
    public string TextureCompression { get; set; } = "none";
}

/// <summary>One glTF part of a <see cref="ModelManifestDocument"/>.</summary>
public sealed class ModelPartDefinition
{
    /// <summary>Part identifier (unique), used by animation bindings (<c>part</c>) and the cockpit document.</summary>
    public string Id { get; set; } = "";

    /// <summary>The part's glb, relative to the manifest; null when <see cref="Variant"/> picks it.</summary>
    public string? Glb { get; set; }

    /// <summary>Variant group whose chosen option gives the glb and its animations.</summary>
    public string? Variant { get; set; }

    /// <summary>
    /// Node of this part → node of an earlier part it rides (e.g. <c>engine_L</c> → <c>wing_L_04</c>). The node leaves
    /// its parent in the part (a grouping root), keeps its modelled position and follows the target's motion from the
    /// target's rest pose.
    /// </summary>
    public Dictionary<string, string>? Attach { get; set; }

    /// <summary>When the part is drawn; null = always.</summary>
    public ModelPartVisibility? Visible { get; set; }

    /// <summary>Animation bindings of this part (same format as <c>animations.json</c>), relative to the manifest.</summary>
    public string? Animations { get; set; }

    /// <summary>
    /// Draw the part's rigid nodes batched: one draw per material, node transforms from a per-frame palette (the flight
    /// deck's 800 switches, the airframe's gear linkage). Required for the cockpit draw-call budget.
    /// </summary>
    public bool Batch { get; set; }

    /// <summary>
    /// The part's surfaces are inside the pressure hull (the flight deck): local lights outside it do not reach them
    /// through the skin, so they receive only the lamps with a shadow map, whose hull casts and whose glass lets light in.
    /// </summary>
    public bool Interior { get; set; }
}

/// <summary>A choice of glb for the parts of one variant group (e.g. the engine type).</summary>
public sealed class ModelVariantGroup
{
    /// <summary>Option used when the package does not choose one (<c>package.json</c> <c>modelVariants</c>).</summary>
    public string Default { get; set; } = "";

    /// <summary>Option name → its glb and animations.</summary>
    public Dictionary<string, ModelVariantOption> Options { get; set; } = [];
}

/// <summary>One option of a <see cref="ModelVariantGroup"/>.</summary>
public sealed class ModelVariantOption
{
    /// <summary>The glb, relative to the manifest.</summary>
    public string Glb { get; set; } = "";

    /// <summary>The option's animation bindings, relative to the manifest (optional).</summary>
    public string? Animations { get; set; }

    /// <summary>What the option is (shown in tools and reports).</summary>
    public string? Description { get; set; }
}

/// <summary>When a part is drawn.</summary>
public sealed class ModelPartVisibility
{
    /// <summary>
    /// Drawn only when the camera is within this distance (m) of the part's bounding box: the flight deck from the
    /// cockpit and from just outside the windows, never from a chase or tower view. The renderer also hides the part
    /// in shadow and reflection passes when it is hidden.
    /// </summary>
    public double CameraWithin { get; set; }

    /// <summary>
    /// Drawn only when the camera is farther than this (m) from the part's bounding box: a far LOD that takes over where a
    /// detailed part's <see cref="CameraWithin"/> ends (the flight deck seen through the windows from outside). 0 = no
    /// near limit.
    /// </summary>
    public double CameraBeyond { get; set; }
}

/// <summary>A part with its variant resolved: absolute paths, ready for the loaders.</summary>
/// <param name="Id">Part identifier.</param>
/// <param name="GlbPath">Absolute glb path.</param>
/// <param name="Attach">Node of this part (it leaves its parent) → target node of an earlier part (empty: none).</param>
/// <param name="CameraWithin">Visibility radius (m) or null for always drawn.</param>
/// <param name="Animations">The part's bindings (empty document when it has none).</param>
/// <param name="AnimationsPath">Absolute path of the part's animation file, or null.</param>
/// <param name="Batch">Draw the rigid nodes batched (one draw per material).</param>
/// <param name="Variant">"group=option" when a variant chose the glb, else null.</param>
/// <param name="CameraBeyond">Near limit (m) of the part's visibility, or null for none (a far LOD).</param>
/// <param name="Interior">Surfaces inside the pressure hull (<see cref="ModelPartDefinition.Interior"/>).</param>
public sealed record ResolvedModelPart(string Id, string GlbPath, IReadOnlyDictionary<string, string> Attach, double? CameraWithin,
    AnimationDocument Animations, string? AnimationsPath, bool Batch, string? Variant, double? CameraBeyond = null, bool Interior = false);
