using Microsoft.Xna.Framework;

namespace WingSim.Engine.Graphics.Models;

/// <summary>
/// Per-instance pose of a <see cref="ModelData"/>: animated local transforms, resolved model-space
/// transforms and skin palettes. All arrays are allocated once; updating a pose allocates nothing.
/// </summary>
public sealed class ModelInstance
{
    private readonly Matrix[] _local;
    private readonly Matrix[] _world;
    private readonly Matrix[][] _palettes;
    private readonly Matrix[] _previousWorld;
    private readonly Matrix[][] _previousPalettes;
    private readonly bool[] _hidden;
    private readonly bool[] _drawn;
    private readonly bool[] _partHidden;
    private readonly int[] _nodePart;

    public ModelInstance(ModelData data)
    {
        Data = data;
        _local = new Matrix[data.Nodes.Count];
        _world = new Matrix[data.Nodes.Count];
        _hidden = new bool[data.Nodes.Count];
        _drawn = new bool[data.Nodes.Count];
        _partHidden = new bool[Math.Max(1, data.Parts.Count)];
        _nodePart = new int[data.Nodes.Count];
        for (int n = 0; n < _nodePart.Length; n++)
            _nodePart[n] = data.PartOf(n);
        _palettes = data.Skins.Select(s => new Matrix[s.Joints.Length]).ToArray();
        _previousWorld = new Matrix[data.Nodes.Count];
        _previousPalettes = data.Skins.Select(s => new Matrix[s.Joints.Length]).ToArray();
        ResetPose();
        UpdateTransforms();
        CapturePreviousPose();
    }

    public ModelData Data { get; }

    /// <summary>
    /// Incremented whenever the pose, the drawn flags or the previous pose change (renderers cache per-pose data, such as
    /// the batch palettes, and rebuild it when this moves).
    /// </summary>
    public int PoseVersion { get; private set; }

    /// <summary>Local transform of each node (start from rest, then animate).</summary>
    public Span<Matrix> Local => _local;

    /// <summary>Model-space transform of each node, valid after <see cref="UpdateTransforms"/>.</summary>
    public ReadOnlySpan<Matrix> World => _world;

    public ReadOnlySpan<Matrix> SkinPalette(int skin) => _palettes[skin];

    /// <summary>
    /// <see cref="World"/> as it was when <see cref="CapturePreviousPose"/> last ran, i.e. in the previous
    /// rendered frame (motion vectors for TAA: control surfaces, gear).
    /// </summary>
    public ReadOnlySpan<Matrix> PreviousWorld => _previousWorld;

    /// <summary>The skin palette of the previous rendered frame (wing flex motion vectors).</summary>
    public ReadOnlySpan<Matrix> PreviousSkinPalette(int skin) => _previousPalettes[skin];

    /// <summary>
    /// Remembers the current pose as "previous". Call once per rendered frame, after drawing it (not per
    /// <see cref="UpdateTransforms"/>, which may run several times or not at all between frames).
    /// </summary>
    public void CapturePreviousPose()
    {
        PoseVersion++;
        _world.CopyTo(_previousWorld, 0);
        for (int s = 0; s < _palettes.Length; s++)
            _palettes[s].CopyTo(_previousPalettes[s], 0);
    }

    /// <summary>
    /// Extra emitted luminance for individual primitives, keyed by (node, material): a light's lens glows
    /// while the lamp is on. Owned and updated by the caller (e.g. ExteriorLights); empty = none.
    /// </summary>
    public EmissiveAddition[] EmissiveAdditions { get; set; } = [];

    public void ResetPose()
    {
        for (int i = 0; i < _local.Length; i++)
            _local[i] = Data.Nodes[i].RestLocal;
    }

    /// <summary>
    /// Per-node visibility switches (animation <c>visible</c> bindings): a hidden node and its whole subtree are not
    /// drawn. Applied by <see cref="UpdateTransforms"/>.
    /// </summary>
    public Span<bool> Hidden => _hidden;

    /// <summary>Whether a node is drawn this frame (itself, its ancestors and its part visible), after <see cref="UpdateTransforms"/>.</summary>
    public bool IsDrawn(int node) => _drawn[node];

    /// <summary>Whether a model part (<see cref="ModelData.Parts"/>) is drawn (the flight deck only near the cockpit).</summary>
    public bool IsPartVisible(int part) => !_partHidden[part];

    /// <summary>
    /// What the parts inside the hull see of the outdoors (<see cref="CabinVisibility"/>), null until rendered or when the
    /// model has no interior parts: their environment light then comes through the windows only.
    /// </summary>
    public CabinVisibility? Cabin { get; set; }

    /// <summary>Shows or hides a whole part; applied by <see cref="UpdateTransforms"/>.</summary>
    public void SetPartVisible(int part, bool visible) => _partHidden[part] = !visible;

    /// <summary>
    /// Shows each part with a <see cref="ModelPart.CameraWithin"/> rule only while the camera (model space) is within that
    /// distance of the part's rest bounds, and beyond its <see cref="ModelPart.CameraBeyond"/> (a far LOD that takes over
    /// where the detailed part stops).
    /// </summary>
    public void UpdatePartVisibility(Vector3 cameraModel)
    {
        for (int p = 0; p < Data.Parts.Count; p++)
        {
            var part = Data.Parts[p];
            if (part.CameraWithin is not { } within)
                continue;
            var b = part.RestBounds;
            var nearest = Vector3.Clamp(cameraModel, b.Min, b.Max);
            float distance = Vector3.Distance(nearest, cameraModel);
            _partHidden[p] = distance > within || distance <= (part.CameraBeyond ?? -1);
        }
        UpdateVisibility();
    }

    /// <summary>Recomputes the drawn flags alone (after a visibility change; <see cref="UpdateTransforms"/> also does it).</summary>
    public void UpdateVisibility()
    {
        PoseVersion++;
        foreach (int i in Data.TraversalOrder)
        {
            int parent = Data.Nodes[i].Parent;
            _drawn[i] = !_hidden[i] && !_partHidden[_nodePart[i]] && (parent < 0 || _drawn[parent]);
        }
    }

    /// <summary>Resolves the hierarchy, the drawn flags and the skin palettes (row-vector: v * IBM * JointWorld).</summary>
    public void UpdateTransforms()
    {
        PoseVersion++;
        foreach (int i in Data.TraversalOrder)
        {
            int parent = Data.Nodes[i].Parent;
            _world[i] = parent >= 0 ? _local[i] * _world[parent] : _local[i];
            _drawn[i] = !_hidden[i] && !_partHidden[_nodePart[i]] && (parent < 0 || _drawn[parent]);
        }
        for (int s = 0; s < _palettes.Length; s++)
        {
            var skin = Data.Skins[s];
            var palette = _palettes[s];
            for (int j = 0; j < skin.Joints.Length; j++)
                palette[j] = skin.InverseBindMatrices[j] * _world[skin.Joints[j]];
        }
    }
}

/// <summary>
/// Luminance added to the emissive of the primitives of <see cref="Material"/> on <see cref="Node"/> (−1 =
/// on every node), or replacing it when <see cref="Replace"/> is set (a lens whose authored glow belongs
/// to a light that is switched or flashing).
/// </summary>
public struct EmissiveAddition
{
    public int Node { get; set; }
    public int Material { get; set; }
    public bool Replace { get; set; }

    /// <summary>Linear Rec.709 luminance, cd/m² (not pre-exposed).</summary>
    public Vector3 Luminance { get; set; }
}
