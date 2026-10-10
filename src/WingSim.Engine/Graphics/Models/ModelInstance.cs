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

    public ModelInstance(ModelData data)
    {
        Data = data;
        _local = new Matrix[data.Nodes.Count];
        _world = new Matrix[data.Nodes.Count];
        _palettes = data.Skins.Select(s => new Matrix[s.Joints.Length]).ToArray();
        _previousWorld = new Matrix[data.Nodes.Count];
        _previousPalettes = data.Skins.Select(s => new Matrix[s.Joints.Length]).ToArray();
        ResetPose();
        UpdateTransforms();
        CapturePreviousPose();
    }

    public ModelData Data { get; }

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

    /// <summary>Resolves the hierarchy and rebuilds skin palettes (row-vector: v * IBM * JointWorld).</summary>
    public void UpdateTransforms()
    {
        foreach (int i in Data.TraversalOrder)
        {
            int parent = Data.Nodes[i].Parent;
            _world[i] = parent >= 0 ? _local[i] * _world[parent] : _local[i];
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
