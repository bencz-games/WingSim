using Microsoft.Xna.Framework;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Models;
using WingSim.Packages;
using WingSim.Sdk.Variables;

namespace WingSim.Engine.Animation;

/// <summary>
/// Evaluates a package's animation bindings (<c>animations.json</c> and each model part's own file) against the
/// variable bus and poses a <see cref="ModelInstance"/>. Bindings are compiled once into flat arrays (node indices,
/// variable handles, parent-space vectors), so a frame is a tight loop with no allocation and no string lookups.
/// <para>
/// <c>visible</c> switches a node's subtree on and off; <c>lookAt</c> (FlightGear's locked-track: gear torque links,
/// side stays, door actuators) turns a node about its hinge to keep pointing at a point of another node, optionally as
/// the first link of a two-link chain closed by a slave node. Look-ats run after the other bindings, in file order,
/// each on the transforms the previous ones produced.
/// </para>
/// </summary>
public sealed class PackageAnimator
{
    private enum Kind : byte { Rotate, Spin, Translate, Keyframes, BeamBend, BeamTwist, Visible }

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
        public float Min { get; init; }                  // visible: shown while Min <= var <= Max
        public float Max { get; init; }
    }

    /// <summary>A compiled look-at: everything in the node's rest-local frame, so a frame needs only the target's motion.</summary>
    private readonly struct CompiledLookAt
    {
        public int Node { get; init; }
        public int Target { get; init; }
        public int Slave { get; init; }                  // -1: none
        public Vector3 TargetRestModel { get; init; }    // tracked point at rest, model space
        public Matrix TargetRestWorldInverse { get; init; }
        public Vector3 TrackLocal { get; init; }         // single link: track axis in the node's rest frame
        public bool TwoLink { get; init; }
        public Vector3 ElbowLocal { get; init; }         // two links: elbow and rest target in the node's rest frame
        public Vector3 TargetLocal { get; init; }
        public Vector3 SlaveTargetLocal { get; init; }   // rest target in the slave's rest frame
    }

    private readonly ModelInstance _instance;
    private readonly VariableBus _bus;
    private readonly Compiled[] _bindings;
    private readonly CompiledLookAt[] _lookAts;
    private readonly float[] _keyAt;
    private readonly float[] _keyRotate;
    private readonly Vector3[] _keyTranslate;          // parent space
    private readonly float[] _spinAngle;
    private readonly int[] _animatedNodes;
    private readonly Quaternion[] _rotation;
    private readonly Vector3[] _translation;

    /// <summary>Animator of one document whose node names are searched in every part (single-glb packages, tools).</summary>
    public PackageAnimator(ModelInstance instance, AnimationDocument document, VariableBus bus)
        : this(instance, [(document, null)], bus)
    {
    }

    /// <summary>
    /// Animator of several documents, each scoped to a model part (<paramref name="documents"/>: document and part id; a
    /// binding's own <c>part</c> wins; null searches every part).
    /// </summary>
    public PackageAnimator(ModelInstance instance, IEnumerable<(AnimationDocument Document, string? Part)> documents, VariableBus bus)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(bus);
        _instance = instance;
        _bus = bus;
        var data = instance.Data;
        int nodeCount = data.Nodes.Count;

        // Rest pose model-space transforms, to express body-axis translations in each parent's space.
        instance.ResetPose();
        instance.UpdateTransforms();
        var restWorld = instance.World.ToArray();

        var compiled = new List<Compiled>();
        var lookAts = new List<CompiledLookAt>();
        var keyAt = new List<float>();
        var keyRotate = new List<float>();
        var keyTranslate = new List<Vector3>();

        foreach (var (document, documentPart) in documents)
        {
            foreach (var binding in document.Bindings)
            {
                int part = PartIndex(data, binding.Part ?? documentPart);
                var nodes = binding.TargetNodes.Select(n => Resolve(data, n, part)).ToArray();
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
                    else if (binding.Visible is { } v)
                    {
                        compiled.Add(new Compiled
                        {
                            Kind = Kind.Visible, Node = node, Var = bus.Resolve(v.Var),
                            Min = (float)(v.Min ?? double.NegativeInfinity), Max = (float)(v.Max ?? double.PositiveInfinity),
                        });
                    }
                    else if (binding.LookAt is { } look)
                    {
                        lookAts.Add(CompileLookAt(data, restWorld, node, look, part));
                    }
                }
            }
        }

        _bindings = compiled.ToArray();
        _lookAts = lookAts.ToArray();
        _keyAt = keyAt.ToArray();
        _keyRotate = keyRotate.ToArray();
        _keyTranslate = keyTranslate.ToArray();
        _spinAngle = new float[_bindings.Length];
        _animatedNodes = _bindings.Where(b => b.Kind != Kind.Visible).Select(b => b.Node).Distinct().ToArray();
        _rotation = new Quaternion[nodeCount];
        _translation = new Vector3[nodeCount];
    }

    private static CompiledLookAt CompileLookAt(ModelData data, Matrix[] restWorld, int node, LookAtBehaviour look, int part)
    {
        int target = Resolve(data, look.Target, part);
        int slave = look.Slave is { } s ? Resolve(data, s, part) : -1;
        var inverse = Matrix.Invert(restWorld[node]);
        var targetModel = Frames.BodyToModel(look.TargetPoint[0], look.TargetPoint[1], look.TargetPoint[2]);
        var compiled = new CompiledLookAt
        {
            Node = node,
            Target = target,
            Slave = slave,
            TargetRestModel = targetModel,
            TargetRestWorldInverse = Matrix.Invert(restWorld[target]),
            TrackLocal = Vector3.TransformNormal(Frames.BodyToModel(look.TrackAxis[0], look.TrackAxis[1], look.TrackAxis[2]), inverse),
            TwoLink = look.Elbow is not null,
            TargetLocal = Vector3.Transform(targetModel, inverse),
            ElbowLocal = look.Elbow is { } e ? Vector3.Transform(Frames.BodyToModel(e[0], e[1], e[2]), inverse) : Vector3.Zero,
            SlaveTargetLocal = slave >= 0 ? Vector3.Transform(targetModel, Matrix.Invert(restWorld[slave])) : Vector3.Zero,
        };
        if (slave >= 0 && data.Nodes[slave].Parent != node)
            throw new PackageException($"animations: lookAt slave '{look.Slave}' must be a child of '{data.Nodes[node].Name}'.");
        return compiled;
    }

    /// <summary>Poses the instance from the current variable values. Call before <see cref="ModelInstance.UpdateTransforms"/>.</summary>
    public void Apply(double frameDt)
    {
        foreach (int n in _animatedNodes)
        {
            _rotation[n] = Quaternion.Identity;
            _translation[n] = Vector3.Zero;
        }

        var hidden = _instance.Hidden;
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
                case Kind.Visible:
                    hidden[b.Node] = !(value >= b.Min && value <= b.Max);
                    break;
            }
        }

        var local = _instance.Local;
        var nodes = _instance.Data.Nodes;
        foreach (int n in _animatedNodes)
            local[n] = Matrix.CreateFromQuaternion(_rotation[n]) * nodes[n].RestLocal * Matrix.CreateTranslation(_translation[n]);
        if (_lookAts.Length > 0)
            SolveLookAts();
    }

    /// <summary>Look-ats in order, each on the world transforms the bindings (and the previous look-ats) produced.</summary>
    private void SolveLookAts()
    {
        var local = _instance.Local;
        var nodes = _instance.Data.Nodes;
        _instance.UpdateTransforms();
        foreach (ref readonly var l in _lookAts.AsSpan())
        {
            var world = _instance.World;
            var p = Vector3.Transform(l.TargetRestModel, l.TargetRestWorldInverse * world[l.Target]);
            int parent = nodes[l.Node].Parent;
            var frame = parent >= 0 ? nodes[l.Node].RestLocal * world[parent] : nodes[l.Node].RestLocal;
            var q = Vector3.Transform(p, Matrix.Invert(frame));
            float theta;
            if (l.TwoLink)
            {
                var e = l.ElbowLocal;
                var p0 = l.TargetLocal;
                float l1 = MathF.Sqrt(e.Y * e.Y + e.Z * e.Z);
                float l2 = MathF.Sqrt((p0.Y - e.Y) * (p0.Y - e.Y) + (p0.Z - e.Z) * (p0.Z - e.Z));
                float d = MathF.Max(1e-6f, MathF.Sqrt(q.Y * q.Y + q.Z * q.Z));
                float c = Math.Clamp((l1 * l1 + d * d - l2 * l2) / (2 * l1 * d), -1f, 1f);
                float alpha = MathF.Acos(c);
                float bend = SignedAngle(p0.Y, p0.Z, e.Y, e.Z);   // rest angle from the target ray to the first link
                float link = MathF.Atan2(q.Z, q.Y) + (bend >= 0 ? alpha : -alpha);
                theta = link - MathF.Atan2(e.Z, e.Y);
            }
            else
            {
                theta = SignedAngle(l.TrackLocal.Y, l.TrackLocal.Z, q.Y, q.Z);
            }
            local[l.Node] = Matrix.CreateRotationX(theta) * nodes[l.Node].RestLocal;
            if (l.Slave >= 0)
            {
                _instance.UpdateTransforms();
                var sFrame = nodes[l.Slave].RestLocal * _instance.World[l.Node];
                var qs = Vector3.Transform(p, Matrix.Invert(sFrame));
                float phi = SignedAngle(l.SlaveTargetLocal.Y, l.SlaveTargetLocal.Z, qs.Y, qs.Z);
                local[l.Slave] = Matrix.CreateRotationX(phi) * nodes[l.Slave].RestLocal;
            }
            _instance.UpdateTransforms();
        }
    }

    /// <summary>Angle about +X taking the (y, z) direction a to b.</summary>
    private static float SignedAngle(float ay, float az, float by, float bz) => MathF.Atan2(ay * bz - az * by, ay * by + az * bz);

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

    private static int PartIndex(ModelData data, string? part)
    {
        if (part is null)
            return -1;
        for (int p = 0; p < data.Parts.Count; p++)
        {
            if (string.Equals(data.Parts[p].Id, part, StringComparison.Ordinal))
                return p;
        }
        throw new PackageException($"animations: model has no part named '{part}'.");
    }

    private static int Resolve(ModelData data, string name, int part)
    {
        int index = part >= 0 ? data.FindNode(name, part) : data.FindNode(name);
        return index >= 0 ? index : throw new PackageException($"animations.json: model has no node named '{name}'"
                                                              + (part >= 0 ? $" in part '{data.Parts[part].Id}'." : "."));
    }

    private static Vector3 ToParentSpace(Matrix[] restWorld, int parent, Vector3 modelVector) =>
        parent < 0 ? modelVector : Vector3.TransformNormal(modelVector, Matrix.Invert(restWorld[parent]));
}
