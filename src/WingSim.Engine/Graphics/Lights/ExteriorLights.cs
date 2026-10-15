using Microsoft.Xna.Framework;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Models;
using WingSim.Packages.Lighting;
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
/// <para>
/// The pools the spot lamps (landing, turnoff, taxi) throw on the ground light the airframe back from below: the
/// light reaching the ground is integrated over each beam (<see cref="BeamSamples"/> directions weighted by the
/// exact distribution), and the pools of all lamps become one <see cref="LocalLight.GroundBounce"/> light at their
/// flux-weighted centre, re-emitting ρ·Φ upwards with the Lambertian-like lobe of the floodlit apron
/// (<see cref="FloodlightLobe"/>), its source radius the pools' spread. Without it the airframe was a black
/// silhouette above its own landing-light pool.
/// </para>
/// </summary>
public sealed class ExteriorLights
{
    /// <summary>Largest pre-exposed luminance given to a lens mesh (fp16 scene; the sprite carries the rest).</summary>
    private const float MaxLensRadiance = 30_000f;

    /// <summary>Directions per spot beam for the light it puts on the ground (rings × spokes).</summary>
    public const int BeamSamples = BeamRings * BeamSpokes;

    private const int BeamRings = 8, BeamSpokes = 8;

    /// <summary>Albedo of the ground under the aircraft's lamps (runway and taxiway asphalt or concrete, 0.1–0.35).</summary>
    public const float GroundAlbedo = (float)FloodlightLobe.ApronAlbedo;

    /// <summary>Farthest ground a beam's pool is taken from, m (beyond, its light back is negligible).</summary>
    private const float PoolReach = 1_500f;

    private readonly Vector3[][] _beamDirections;   // per spot light: sample directions in its (axis, right, down) frame
    private readonly float[][] _beamWeights;        // relative intensity × solid angle, sr

    private readonly ModelInstance _instance;
    private readonly VariableBus _bus;
    private readonly ExteriorLight[] _lights;
    private readonly VarHandle[] _vars;
    private readonly int[] _nodes;              // -1 = airframe
    private readonly Matrix[] _inverseRest;     // per light: rest model → node local
    private readonly Vector3[] _position, _axis, _right, _down, _lobeAxis; // glTF model space, rest pose
    private readonly Vector3[] _planePoint, _planeNormal;                  // shadow plane (normal zero = none)
    private readonly int[][] _lens;             // indices into the instance's emissive additions
    private readonly EmissiveAddition[] _additions;
    private readonly Vector3[] _lensGlow;       // authored emissive of light-keyed lenses (their "on" look)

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
        _lens = new int[n][];

        var data = instance.Data;
        var restWorld = RestWorld(data);
        var lensKeys = new List<(int Node, int Material)>();
        var found = new List<int>();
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

            // Lens primitives: by wingsim_light key (every material carrying it) or by material name.
            found.Clear();
            if (light.LensLight is not null || light.LensMaterial is not null)
            {
                int node = light.LensNode is null ? -1 : data.FindNode(light.LensNode);
                for (int m = 0; m < data.Materials.Count; m++)
                {
                    var material = data.Materials[m];
                    bool match = light.LensLight is { } key
                        ? string.Equals(material.LightKey, key, StringComparison.Ordinal)
                        : string.Equals(material.Name, light.LensMaterial, StringComparison.Ordinal);
                    if (!match)
                        continue;
                    int entry = lensKeys.IndexOf((node, m));
                    if (entry < 0)
                    {
                        entry = lensKeys.Count;
                        lensKeys.Add((node, m));
                    }
                    found.Add(entry);
                }
                if (found.Count == 0 || (light.LensNode is not null && node < 0))
                {
                    log?.Invoke($"lights: lens of '{light.Name}' ({light.LensLight ?? light.LensMaterial} on {light.LensNode ?? "any node"}) not found in the model.");
                    found.Clear();
                }
            }
            _lens[i] = [.. found];
        }
        _additions = new EmissiveAddition[lensKeys.Count];
        for (int k = 0; k < lensKeys.Count; k++)
        {
            var material = data.Materials[lensKeys[k].Material];
            _additions[k] = new EmissiveAddition
            {
                Node = lensKeys[k].Node,
                Material = lensKeys[k].Material,
                // A light-keyed lens's authored glow is the lamp itself: dark when the lamp is off.
                Replace = material.LightKey is not null,
            };
        }
        _lensGlow = new Vector3[lensKeys.Count];
        for (int k = 0; k < lensKeys.Count; k++)
        {
            var material = data.Materials[lensKeys[k].Material];
            _lensGlow[k] = material.LightKey is not null ? material.Emissive : Vector3.Zero;
        }
        instance.EmissiveAdditions = _additions;

        _beamDirections = new Vector3[n][];
        _beamWeights = new float[n][];
        for (int i = 0; i < n; i++)
        {
            if (_lights[i].Kind != ExteriorLightKind.Spot)
            {
                _beamDirections[i] = [];
                _beamWeights[i] = [];
                continue;
            }
            (_beamDirections[i], _beamWeights[i]) = SampleBeam(_lights[i].Distribution);
        }
    }

    /// <summary>
    /// Directions over a beam out to where it falls under 1 % of its peak (or its cut-off), equal steps in the polar
    /// angle × <see cref="BeamSpokes"/> azimuths, each weighted by the distribution times its solid angle: Σ w = the beam's
    /// flux per candela of peak (the 1 % tail aside).
    /// </summary>
    internal static (Vector3[] Directions, float[] Weights) SampleBeam(AngularDistribution distribution)
    {
        double edge = 0;
        for (double a = 0; a < Math.PI; a += 0.25 * Math.PI / 180)
        {
            edge = a;
            if (distribution.Factor(new Vec3d(Math.Cos(a), Math.Sin(a), 0)) < 0.01)
                break;
        }
        var directions = new Vector3[BeamSamples];
        var weights = new float[BeamSamples];
        double step = edge / BeamRings;
        for (int r = 0; r < BeamRings; r++)
        {
            double t0 = r * step, t1 = (r + 1) * step, t = 0.5 * (t0 + t1);
            double ring = 2 * Math.PI * (Math.Cos(t0) - Math.Cos(t1)) / BeamSpokes;
            for (int k = 0; k < BeamSpokes; k++)
            {
                double phi = 2 * Math.PI * (k + 0.5 * (r & 1)) / BeamSpokes;
                var local = new Vec3d(Math.Cos(t), Math.Sin(t) * Math.Cos(phi), Math.Sin(t) * Math.Sin(phi));
                directions[r * BeamSpokes + k] = new Vector3((float)local.X, (float)local.Y, (float)local.Z);
                weights[r * BeamSpokes + k] = (float)(distribution.Factor(local) * ring);
            }
        }
        return (directions, weights);
    }

    /// <summary>Number of lamps lit in the last <see cref="Update"/>.</summary>
    public int LitCount { get; private set; }

    /// <summary>
    /// Camera-relative render height (y) of the ground under the aircraft, m, for the lamps' pools on it; null =
    /// unknown (no bounce light). Set before <see cref="Update"/>.
    /// </summary>
    public float? GroundHeight { get; set; }

    /// <summary>Luminous flux the lamps put on the ground in the last <see cref="Update"/>, lm.</summary>
    public float GroundFlux { get; private set; }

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
        // The pools on the ground: flux (luminance-weighted, lm), Σ flux·position, Σ flux·|position|², Σ colour·flux.
        float poolFlux = 0;
        var poolCentre = Vector3.Zero;
        float poolSquares = 0;
        var poolColour = Vector3.Zero;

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
                CastsShadows = light.Kind == ExteriorLightKind.Spot,
            });
            if (toward > 0)
            {
                frame.Add(new LightSprite
                {
                    Position = new NumVector3(p.X, p.Y, p.Z),
                    Intensity = peak * (float)toward,
                    Radius = (float)light.Radius,
                    Slot = i,   // the lamp's index in the package: stable whatever else is lit
                });
            }
            // Lens: the authored glow (light-keyed lenses) scaled by switch and flash, plus the luminance
            // of the lamp seen through it from the camera, I(θ) / projected area.
            if (GroundHeight is { } ground && _beamWeights[i].Length > 0)
            {
                // Light this beam puts on the ground, and where.
                var directions = _beamDirections[i];
                var weights = _beamWeights[i];
                float peakLuminance = (float)(scale * colour.Luminance);
                for (int k = 0; k < directions.Length; k++)
                {
                    var d = directions[k];
                    var dir = axis * d.X + right * d.Y + down * d.Z;
                    if (dir.Y > -0.01f)
                        continue;
                    float t = (ground - p.Y) / dir.Y;
                    if (!(t > 0) || t > PoolReach)
                        continue;
                    var hit = p + dir * t;
                    if (clip.X * hit.X + clip.Y * hit.Y + clip.Z * hit.Z + clip.W < 0)
                        continue;   // behind the lamp's shadow plane
                    float flux = peakLuminance * weights[k];
                    poolFlux += flux;
                    poolCentre += hit * flux;
                    poolSquares += hit.LengthSquared() * flux;
                }
                poolColour += new Vector3((float)colour.R, (float)colour.G, (float)colour.B) * (float)(scale * colour.Luminance);
            }
            float area = MathF.PI * (float)(light.Radius * light.Radius);
            var direct = new Vector3(peak.X, peak.Y, peak.Z) * (float)(toward / area);
            foreach (int entry in _lens[i])
            {
                ref var addition = ref _additions[entry];
                var glow = _lensGlow[entry] * (float)(power * level) + direct;
                addition.Luminance = Vector3.Min(addition.Luminance + glow, new Vector3(lensLimit));
            }
        }
        LitCount = lit;
        GroundFlux = poolFlux;
        if (poolFlux > 0 && GroundHeight is { } groundY)
        {
            // One bounce light for all the pools: at their flux-weighted centre, just above the ground, as large as their spread.
            var centre = poolCentre / poolFlux;
            float spread = MathF.Sqrt(MathF.Max(poolSquares / poolFlux - centre.LengthSquared(), 0f));
            float bounce = GroundAlbedo * poolFlux;
            var tint = poolColour / MathF.Max(0.2126f * poolColour.X + 0.7152f * poolColour.Y + 0.0722f * poolColour.Z, 1e-6f);
            var bouncePeak = tint * (bounce * (FloodlightLobe.BounceIntensity / (float)FloodlightLobe.BounceFlux));
            frame.Add(new LocalLight
            {
                Position = new NumVector3(centre.X, groundY + 0.3f, centre.Z),
                Axis = NumVector3.UnitY,
                Color = new NumVector3(bouncePeak.X, bouncePeak.Y, bouncePeak.Z),
                CoreSharpness = 1, CoreWeight = 1, SpillSharpness = 0, SpillWeight = 0,
                CosCutoff = 0, CutoffFade = 4,
                SourceRadius = MathF.Max(spread, 2f),
                Flux = bounce,
                ClipPlane = new System.Numerics.Vector4(0, 0, 0, 1),
                Floodlight = true,
                GroundBounce = true,
            });
        }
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

}
