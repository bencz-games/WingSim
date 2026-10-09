using Microsoft.Xna.Framework;
using WingSim.Aircraft.Packages;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Models;
using WingSim.Sdk.Variables;

namespace WingSim.Engine.Animation;

/// <summary>
/// Evaluates a package's <c>animations.json</c> against the variable bus and poses a <see cref="ModelInstance"/>.
/// Bindings are compiled once into flat arrays (node indices, variable handles, parent-space vectors), so
/// a frame is a tight loop with no allocation and no string lookups.
/// </summary>
public sealed class PackageAnimator
{
    private enum Kind : byte { Rotate, Spin, Translate, Keyframes, BeamBend, BeamTwist }

    private readonly struct Compiled
    {
        public Kind Kind { get; init; }
        public int Node { get; init; }
        public VarHandle Var { get; init; }
        public float Scale { get; init; }
        public float Offset { get; init; }
        public Vector3 ParentAxis { get; init; }        // translate: unit direction in the parent's space
        public float MaxStep { get; init; }              // spin: max visible radians per frame (0 = no cap)
        public int KeyStart { get; init; }
        public int KeyCount { get; init; }
    }

    private readonly ModelInstance _instance;
    private readonly VariableBus _bus;
    private readonly Compiled[] _bindings;
    private readonly float[] _keyAt;
    private readonly float[] _keyRotate;
    private readonly Vector3[] _keyTranslate;          // parent space
    private readonly float[] _spinAngle;
    private readonly int[] _animatedNodes;
    private readonly Quaternion[] _rotation;
    private readonly Vector3[] _translation;

    public PackageAnimator(ModelInstance instance, AnimationDocument document, VariableBus bus)
    {
        _instance = instance;
        _bus = bus;
        var data = instance.Data;
        int nodeCount = data.Nodes.Count;

        // Rest pose model-space transforms, to express body-axis translations in each parent's space.
        instance.ResetPose();
        instance.UpdateTransforms();
        var restWorld = instance.World.ToArray();

        var compiled = new List<Compiled>();
        var keyAt = new List<float>();
        var keyRotate = new List<float>();
        var keyTranslate = new List<Vector3>();

        foreach (var binding in document.Bindings)
        {
            var nodes = binding.TargetNodes.Select(n => Resolve(data, n)).ToArray();
            if (binding.Beam is { } beam)
            {
                for (int i = 0; i < nodes.Length; i++)
                {
                    compiled.Add(new Compiled { Kind = Kind.BeamBend, Node = nodes[i], Var = bus.Resolve(BeamBehaviour.VariableFor(beam.Bend, i + 1)), Scale = 1 });
                    if (beam.Twist is not null)
                        compiled.Add(new Compiled { Kind = Kind.BeamTwist, Node = nodes[i], Var = bus.Resolve(BeamBehaviour.VariableFor(beam.Twist, i + 1)), Scale = 1 });
                }
                continue;
            }

            foreach (int node in nodes)
            {
                if (binding.Rotate is { } r)
                {
                    compiled.Add(new Compiled { Kind = Kind.Rotate, Node = node, Var = bus.Resolve(r.Var), Scale = (float)r.Scale, Offset = (float)r.Offset });
                }
                else if (binding.Spin is { } s)
                {
                    float maxStep = s.Blades > 0 ? 0.4f * MathHelper.TwoPi / s.Blades : 0f;
                    compiled.Add(new Compiled { Kind = Kind.Spin, Node = node, Var = bus.Resolve(s.Var), Scale = (float)s.Scale, MaxStep = maxStep });
                }
                else if (binding.Translate is { } t)
                {
                    var axis = ToParentSpace(restWorld, data.Nodes[node].Parent, Frames.BodyToModel(t.Axis[0], t.Axis[1], t.Axis[2]));
                    compiled.Add(new Compiled { Kind = Kind.Translate, Node = node, Var = bus.Resolve(t.Var), Scale = (float)t.Scale, ParentAxis = axis });
                }
                else if (binding.Keyframes is { } k)
                {
                    int start = keyAt.Count;
                    foreach (var key in k.Keys)
                    {
                        keyAt.Add((float)key.At);
                        keyRotate.Add(MathHelper.ToRadians((float)key.Rotate));
                        keyTranslate.Add(ToParentSpace(restWorld, data.Nodes[node].Parent,
                            Frames.BodyToModel(key.Translate[0], key.Translate[1], key.Translate[2])));
                    }
                    compiled.Add(new Compiled { Kind = Kind.Keyframes, Node = node, Var = bus.Resolve(k.Var), KeyStart = start, KeyCount = k.Keys.Count });
                }
            }
        }

        _bindings = compiled.ToArray();
        _keyAt = keyAt.ToArray();
        _keyRotate = keyRotate.ToArray();
        _keyTranslate = keyTranslate.ToArray();
        _spinAngle = new float[_bindings.Length];
        _animatedNodes = _bindings.Select(b => b.Node).Distinct().ToArray();
        _rotation = new Quaternion[nodeCount];
        _translation = new Vector3[nodeCount];
    }

    /// <summary>Poses the instance from the current variable values. Call before <see cref="ModelInstance.UpdateTransforms"/>.</summary>
    public void Apply(double frameDt)
    {
        foreach (int n in _animatedNodes)
        {
            _rotation[n] = Quaternion.Identity;
            _translation[n] = Vector3.Zero;
        }

        for (int i = 0; i < _bindings.Length; i++)
        {
            ref readonly var b = ref _bindings[i];
            float value = (float)_bus[b.Var];
            switch (b.Kind)
            {
                case Kind.Rotate:
                    Rotate(b.Node, Vector3.UnitX, MathHelper.ToRadians(value * b.Scale + b.Offset));
                    break;
                case Kind.Spin:
                    float step = (float)(value * b.Scale / 60.0 * MathHelper.TwoPi * frameDt);
                    if (b.MaxStep > 0)
                        step = Math.Clamp(step, -b.MaxStep, b.MaxStep);
                    float angle = _spinAngle[i] + step;
                    _spinAngle[i] = MathHelper.WrapAngle(angle);
                    Rotate(b.Node, Vector3.UnitX, _spinAngle[i]);
                    break;
                case Kind.Translate:
                    _translation[b.Node] += b.ParentAxis * (value * b.Scale);
                    break;
                case Kind.Keyframes:
                    EvaluateKeys(b, value);
                    break;
                case Kind.BeamBend:
                    Rotate(b.Node, Vector3.UnitX, value);
                    break;
                case Kind.BeamTwist:
                    Rotate(b.Node, Vector3.UnitY, value);
                    break;
            }
        }

        var local = _instance.Local;
        var nodes = _instance.Data.Nodes;
        foreach (int n in _animatedNodes)
            local[n] = Matrix.CreateFromQuaternion(_rotation[n]) * nodes[n].RestLocal * Matrix.CreateTranslation(_translation[n]);
    }

    private void Rotate(int node, Vector3 axis, float radians) =>
        _rotation[node] = Quaternion.CreateFromAxisAngle(axis, radians) * _rotation[node];

    private void EvaluateKeys(in Compiled b, float value)
    {
        int first = b.KeyStart, last = b.KeyStart + b.KeyCount - 1;
        float rotate;
        Vector3 translate;
        if (value <= _keyAt[first])
        {
            rotate = _keyRotate[first];
            translate = _keyTranslate[first];
        }
        else if (value >= _keyAt[last])
        {
            rotate = _keyRotate[last];
            translate = _keyTranslate[last];
        }
        else
        {
            int k = first;
            while (value > _keyAt[k + 1])
                k++;
            float t = (value - _keyAt[k]) / (_keyAt[k + 1] - _keyAt[k]);
            rotate = MathHelper.Lerp(_keyRotate[k], _keyRotate[k + 1], t);
            translate = Vector3.Lerp(_keyTranslate[k], _keyTranslate[k + 1], t);
        }
        Rotate(b.Node, Vector3.UnitX, rotate);
        _translation[b.Node] += translate;
    }

    private static int Resolve(ModelData data, string name)
    {
        int index = data.FindNode(name);
        return index >= 0 ? index : throw new PackageException($"animations.json: model has no node named '{name}'.");
    }

    private static Vector3 ToParentSpace(Matrix[] restWorld, int parent, Vector3 modelVector) =>
        parent < 0 ? modelVector : Vector3.TransformNormal(modelVector, Matrix.Invert(restWorld[parent]));
}
