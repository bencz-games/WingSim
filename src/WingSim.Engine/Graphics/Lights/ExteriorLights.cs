using Microsoft.Xna.Framework;
using WingSim.Aircraft.Lighting;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Models;
using WingSim.Sdk.Variables;
using NumVector3 = System.Numerics.Vector3;

namespace WingSim.Engine.Graphics.Lights;

/// <summary>
/// Runtime of a package's exterior lights on one posed model: each frame it reads the switch variables,
/// runs the flash patterns, follows the lamps' nodes (gear strut, flexing wing bones, trimming stabilizer)
/// and publishes every lit lamp to the <see cref="FrameLights"/> twice: as a <see cref="LocalLight"/> that
/// lights the airframe and the runway (two-lobe fit of its distribution) and as a <see cref="LightSprite"/>
/// carrying the exact intensity towards the camera. Lamps with a lens mesh make it glow with the same
/// luminance. Compiled once (handles, node indices, rest-pose inverses); a frame allocates nothing.
/// </summary>
public sealed class ExteriorLights
{
    /// <summary>Largest pre-exposed luminance given to a lens mesh (fp16 scene; the sprite carries the rest).</summary>
    private const float MaxLensRadiance = 30_000f;

    private readonly ModelInstance _instance;
    private readonly VariableBus _bus;
    private readonly ExteriorLight[] _lights;
    private readonly VarHandle[] _vars;
    private readonly int[] _nodes;              // -1 = airframe
    private readonly Matrix[] _inverseRest;     // per light: rest model → node local
    private readonly Vector3[] _position, _axis, _right, _down, _lobeAxis; // glTF model space, rest pose
    private readonly Vector3[] _planePoint, _planeNormal;                  // shadow plane (normal zero = none)
    private readonly int[] _lens;               // index into the instance's emissive additions, or -1
    private readonly EmissiveAddition[] _additions;

    /// <param name="lights">The package's compiled lights.</param>
    /// <param name="instance">The posed model the lights are mounted on.</param>
    /// <param name="bus">Variable bus of the aircraft (switches, script outputs).</param>
    /// <param name="log">Receives warnings about nodes or lens materials the model does not have.</param>
    public ExteriorLights(ExteriorLightSet lights, ModelInstance instance, VariableBus bus, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(lights);
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(bus);
        _instance = instance;
        _bus = bus;
        _lights = [.. lights.Lights];
        int n = _lights.Length;
        _vars = new VarHandle[n];
        _nodes = new int[n];
        _inverseRest = new Matrix[n];
        _position = new Vector3[n];
        _axis = new Vector3[n];
        _right = new Vector3[n];
        _down = new Vector3[n];
        _lobeAxis = new Vector3[n];
        _planePoint = new Vector3[n];
        _planeNormal = new Vector3[n];
        _lens = new int[n];

        var data = instance.Data;
        var restWorld = RestWorld(data);
        var lensKeys = new List<(int Node, int Material)>();
        for (int i = 0; i < n; i++)
        {
            var light = _lights[i];
            _vars[i] = bus.Resolve(light.Variable);
            _position[i] = ToModel(light.Position);
            _axis[i] = ToModel(light.Axis);
            _right[i] = ToModel(light.Right);
            _down[i] = ToModel(light.Down);
            var lobe = light.Distribution.Lobe.Axis;
            _lobeAxis[i] = _axis[i] * (float)lobe.X + _right[i] * (float)lobe.Y + _down[i] * (float)lobe.Z;
            if (light.ShadowPlane is { } plane)
            {
                _planePoint[i] = ToModel(plane.Point);
                _planeNormal[i] = ToModel(plane.Normal);
            }

            _nodes[i] = light.Node is null ? -1 : data.FindNode(light.Node);
            if (light.Node is not null && _nodes[i] < 0)
                log?.Invoke($"lights: '{light.Name}' is mounted on node '{light.Node}', which the model does not have (using the airframe).");
            _inverseRest[i] = _nodes[i] >= 0 ? Matrix.Invert(restWorld[_nodes[i]]) : Matrix.Identity;

            _lens[i] = -1;
            if (light.LensMaterial is { } material)
            {
                int node = light.LensNode is null ? -1 : data.FindNode(light.LensNode);
                int mat = FindMaterial(data, material);
                if (node < 0 || mat < 0)
                {
                    log?.Invoke($"lights: lens of '{light.Name}' (material '{material}' on node '{light.LensNode}') not found in the model.");
                    continue;
                }
                int key = lensKeys.IndexOf((node, mat));
                if (key < 0)
                {
                    key = lensKeys.Count;
                    lensKeys.Add((node, mat));
                }
                _lens[i] = key;
            }
        }
        _additions = new EmissiveAddition[lensKeys.Count];
        for (int k = 0; k < lensKeys.Count; k++)
            _additions[k] = new EmissiveAddition { Node = lensKeys[k].Node, Material = lensKeys[k].Material };
        instance.EmissiveAdditions = _additions;
    }

    /// <summary>Number of lamps lit in the last <see cref="Update"/>.</summary>
    public int LitCount { get; private set; }

    /// <summary>
    /// Publishes this frame's lit lamps. <paramref name="modelToRender"/> maps glTF model space to
    /// camera-relative render space (the same matrix the model is drawn with; call after the instance's
    /// transforms are updated). <paramref name="clock"/> is the flash clock, s; the flash level is
    /// averaged over the frame [clock − frameTime, clock] so short flashes keep their energy.
    /// </summary>
    public void Update(RenderContext ctx, FrameLights frame, Matrix modelToRender, double clock, double frameTime)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(frame);
        for (int k = 0; k < _additions.Length; k++)
            _additions[k].Luminance = Vector3.Zero;
        var world = _instance.World;
        double window = Math.Clamp(frameTime, 0, 0.1);
        float lensLimit = MaxLensRadiance / MathF.Max(ctx.PreExposure, 1e-30f);
        int lit = 0;

        for (int i = 0; i < _lights.Length; i++)
        {
            var light = _lights[i];
            double power = Math.Clamp(_bus[_vars[i]], 0, 1);
            if (power <= 0)
                continue;
            double level = light.Flash?.MeanLevel(clock - window, clock) ?? 1;
            if (level <= 0)
                continue;
            lit++;

            var m = _nodes[i] >= 0 ? _inverseRest[i] * world[_nodes[i]] * modelToRender : modelToRender;
            var p = Vector3.Transform(_position[i], m);
            var axis = Vector3.Normalize(Vector3.TransformNormal(_axis[i], m));
            var right = Vector3.Normalize(Vector3.TransformNormal(_right[i], m));
            var down = Vector3.Normalize(Vector3.TransformNormal(_down[i], m));
            var lobeAxis = Vector3.Normalize(Vector3.TransformNormal(_lobeAxis[i], m));

            // Shadow plane in camera-relative render space; the camera (origin) behind it does not see the lamp.
            var clip = new System.Numerics.Vector4(0, 0, 0, 1);
            if (_planeNormal[i] != Vector3.Zero)
            {
                var normal = Vector3.Normalize(Vector3.TransformNormal(_planeNormal[i], m));
                var point = Vector3.Transform(_planePoint[i], m);
                clip = new System.Numerics.Vector4(normal.X, normal.Y, normal.Z, -Vector3.Dot(normal, point));
            }

            // Intensity towards the camera (at the origin) from the exact distribution.
            float distance = p.Length();
            double toward = 0;
            if (distance > 1e-4f)
            {
                var toCamera = -p / distance;
                var local = new Vec3d(Vector3.Dot(toCamera, axis), Vector3.Dot(toCamera, right), Vector3.Dot(toCamera, down));
                toward = light.Distribution.Factor(local) * Math.Clamp(clip.W * 20, 0, 1);
            }

            double scale = light.Intensity * power * level;
            var colour = light.Color;
            var peak = new NumVector3((float)(colour.R * scale), (float)(colour.G * scale), (float)(colour.B * scale));
            var lobe = light.Distribution.Lobe;
            frame.Add(new LocalLight
            {
                Position = new NumVector3(p.X, p.Y, p.Z),
                Axis = new NumVector3(lobeAxis.X, lobeAxis.Y, lobeAxis.Z),
                Color = peak,
                CoreSharpness = (float)lobe.CoreSharpness,
                CoreWeight = (float)lobe.CoreWeight,
                SpillSharpness = (float)lobe.SpillSharpness,
                SpillWeight = (float)lobe.SpillWeight,
                CosCutoff = (float)lobe.CosCutoff,
                CutoffFade = (float)lobe.CutoffFade,
                SourceRadius = (float)light.Radius,
                Flux = (float)(light.Intensity * light.Distribution.SolidAngleIntegral * power * level),
                ClipPlane = clip,
            });
            if (toward > 0)
            {
                frame.Add(new LightSprite
                {
                    Position = new NumVector3(p.X, p.Y, p.Z),
                    Intensity = peak * (float)toward,
                    Radius = (float)light.Radius,
                });
                if (_lens[i] >= 0)
                {
                    // Luminance of the lens seen from the camera: I(θ) / projected area.
                    float area = MathF.PI * (float)(light.Radius * light.Radius);
                    var l = new Vector3(peak.X, peak.Y, peak.Z) * (float)(toward / area);
                    ref var addition = ref _additions[_lens[i]];
                    addition.Luminance = Vector3.Min(addition.Luminance + l, new Vector3(lensLimit));
                }
            }
        }
        LitCount = lit;
    }

    /// <summary>Body axes → glTF model axes (<see cref="Frames.BodyToModel"/>).</summary>
    private static Vector3 ToModel(Vec3d body) => Frames.BodyToModel(body.X, body.Y, body.Z);

    private static Matrix[] RestWorld(ModelData data)
    {
        var world = new Matrix[data.Nodes.Count];
        foreach (int i in data.TraversalOrder)
        {
            int parent = data.Nodes[i].Parent;
            world[i] = parent >= 0 ? data.Nodes[i].RestLocal * world[parent] : data.Nodes[i].RestLocal;
        }
        return world;
    }

    private static int FindMaterial(ModelData data, string name)
    {
        for (int i = 0; i < data.Materials.Count; i++)
        {
            if (string.Equals(data.Materials[i].Name, name, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }
}
