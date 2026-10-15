using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Lights;
using WingSim.Engine.Graphics.Models;
using WingSim.Engine.Graphics.Post;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>
/// The rendered side of airport streaming: follows the loaded airports (<see cref="Add"/>/<see cref="Remove"/>,
/// usually wired to <see cref="AirportStreamer"/>'s events), prepares their GPU data on worker tasks
/// (<see cref="AirportCpuData.Build"/>: meshes, atlas, ground map) and uploads at most one airport per
/// frame in <see cref="Update"/>, so loading never stalls the frame; then draws pavements, buildings and
/// lights of every airport with one shared renderer each.
/// </summary>
public sealed class AirportScenery : IDisposable, WingSim.Engine.Graphics.Lighting.IEnvironmentLights, IResolvedLightSource
{
    private readonly GraphicsDevice _device;
    private readonly RenderSpace _space;
    private readonly PavementRenderer _pavement;
    private readonly AirportLightRenderer _lights;
    private readonly ModelRenderer _models;
    private readonly ConcurrentQueue<AirportCpuData> _ready = new();
    private readonly HashSet<LoadedAirport> _wanted = [];
    private readonly List<AirportGpu> _airports = [];
    private readonly BuildingMaterials _materials;
    private readonly FurnitureRenderer _furniture;
    private readonly ConcurrentQueue<FurnitureMeshData> _readyFurniture = new();
    private readonly int[] _nearAirport = new int[NearCandidates], _nearLight = new int[NearCandidates];
    private readonly float[] _nearIlluminance = new float[NearCandidates];
    private readonly Vector3[] _clusterPosition = new Vector3[MaxNearLights];
    private readonly int[] _clusterLead = new int[MaxNearLights], _clusterAirport = new int[MaxNearLights];
    private readonly float[] _clusterCandela = new float[MaxNearLights];

    public AirportScenery(GraphicsDevice device, RenderSpace space, PavementRenderer pavement, AirportLightRenderer lights, ModelRenderer models)
    {
        _device = device;
        _space = space;
        _pavement = pavement;
        _lights = lights;
        _models = models;
        _materials = new BuildingMaterials(device);
        _furniture = new FurnitureRenderer(device, models);
    }

    /// <summary>
    /// Natural terrain height (ellipsoidal, m) at a latitude/longitude in degrees, null where none is loaded: the
    /// ground the furniture beyond the flattened airport stands on. Set before airports are added; called on workers.
    /// </summary>
    public Func<double, double, double?>? TerrainHeight { get; set; }

    /// <summary>The furniture renderer (lit signs, wind, draw statistics).</summary>
    public FurnitureRenderer Furniture => _furniture;

    /// <summary>Airports with GPU resources, in load order.</summary>
    public IReadOnlyList<AirportGpu> Airports => _airports;

    /// <summary>Loads waiting for their upload.</summary>
    public int Pending => _wanted.Count - _airports.Count;

    /// <summary>
    /// Schedules an airport's GPU data (worker task); <paramref name="immediately"/> uploads now (start airport),
    /// from <paramref name="prebuilt"/> when its CPU half was already built on a loader thread.
    /// </summary>
    public void Add(LoadedAirport airport, bool immediately = false, AirportCpuData? prebuilt = null)
    {
        ArgumentNullException.ThrowIfNull(airport);
        _wanted.Add(airport);
        if (immediately)
        {
            Upload(prebuilt is not null && ReferenceEquals(prebuilt.Airport, airport) ? prebuilt : AirportCpuData.Build(airport));
            return;
        }
        _ = Task.Run(() =>
        {
            var data = AirportCpuData.Build(airport);
            _ready.Enqueue(data);
        });
    }

    /// <summary>Drops an airport (its GPU resources are released now, or its pending build discarded).</summary>
    public void Remove(LoadedAirport airport)
    {
        _wanted.Remove(airport);
        for (int i = _airports.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_airports[i].Airport, airport))
            {
                _airports[i].Dispose();
                _airports.RemoveAt(i);
            }
        }
    }

    /// <summary>Uploads finished builds within a small time budget (at least one per frame).</summary>
    public void Update()
    {
        var watch = Stopwatch.StartNew();
        while (_ready.TryDequeue(out var data))
        {
            if (_wanted.Contains(data.Airport))
                Upload(data);
            if (watch.Elapsed.TotalMilliseconds > 4)
                break;
        }
        while (watch.Elapsed.TotalMilliseconds < 4 && _readyFurniture.TryDequeue(out var furniture))
        {
            if (Find(furniture.Airport) is { } gpu && gpu.Furniture is null)
                gpu.Furniture = FurnitureGpu.Create(_device, furniture);
        }
    }

    private void Upload(AirportCpuData data)
    {
        if (_airports.Any(a => ReferenceEquals(a.Airport, data.Airport)))
            return;
        _airports.Add(AirportGpu.Create(_device, data, _space, m => _materials[m]));
        if (data.Airport.Detail != AirportDetail.Full)
            return;
        // The furniture follows on a worker, once the airport (and the terrain around it) is in.
        var airport = data.Airport;
        var terrain = TerrainHeight;
        _ = Task.Run(() => _readyFurniture.Enqueue(FurnitureMesh.Build(airport, terrain)));
    }

    /// <summary>The GPU resources of a loaded airport, or null while they are being prepared.</summary>
    public AirportGpu? Find(LoadedAirport airport)
    {
        foreach (var a in _airports)
        {
            if (ReferenceEquals(a.Airport, airport))
                return a;
        }
        return null;
    }

    /// <summary>Pavements of every airport (MRT colour + depth bound; marks the stencil the terrain skips): draw before the terrain.</summary>
    public void DrawPavement(RenderContext ctx) => _pavement.Draw(ctx, _airports);

    /// <summary>Pavement depth/normal pre-pass for GTAO.</summary>
    public void DrawPavementPrepass(RenderContext ctx) => _pavement.DrawPrepass(ctx, _airports);

    /// <summary>Extruded buildings (opaque, lit; or the GTAO pre-pass when the model renderer is in that pass).</summary>
    public void DrawBuildings(RenderContext ctx)
    {
        for (int a = 0; a < _airports.Count; a++)
        {
            var airport = _airports[a];
            if (airport.Buildings.Count == 0)
                continue;
            var world = airport.PlanToRender(ctx);
            foreach (var (material, vertices, indices, triangles) in airport.Buildings)
                _models.DrawPrimitiveTextured(vertices, indices, triangles, world, material);
        }
    }

    /// <summary>
    /// Airport furniture of every airport (opaque pass or GTAO pre-pass, like <see cref="DrawBuildings"/>): cells
    /// culled by distance per part class and by the frustum.
    /// </summary>
    public void DrawFurniture(RenderContext ctx)
    {
        _furniture.BeginPass(ctx);
        for (int a = 0; a < _airports.Count; a++)
            _furniture.Draw(ctx, _airports[a]);
    }

    /// <summary>Range within which apron floodlights shade surfaces, m (beyond it they are pavement light and sprites only).</summary>
    public const float FloodlightRange = 3000;

    private static readonly Vector3 FloodColour = AirportLightRenderer.ColourOf(AviationColour.Floodlight);

    /// <summary>
    /// Publishes the apron floodlights within <see cref="FloodlightRange"/> to the frame's local lights when they are
    /// on, so they light the aircraft, buildings and grass (the pavement has them per vertex). Allocation-free.
    /// </summary>
    public void AddFloodlights(RenderContext ctx, FrameLights frame, bool on)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(frame);
        if (!on)
            return;
        var mastColour = FloodColour * FloodlightLobe.Intensity;
        var bounceColour = FloodColour * FloodlightLobe.BounceIntensity;
        for (int a = 0; a < _airports.Count; a++)
        {
            var airport = _airports[a];
            var lamps = airport.Data.FloodlightLamps;
            if (lamps.Length == 0)
                continue;
            var m = airport.PlanToRender(ctx);
            var down = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitY, m));
            for (int i = 0; i < lamps.Length; i++)
            {
                var p = Vector3.Transform(lamps[i], m);
                if (p.LengthSquared() > FloodlightRange * FloodlightRange)
                    continue;
                var axis = new System.Numerics.Vector3(down.X, down.Y, down.Z);
                frame.Add(new LocalLight
                {
                    Position = new System.Numerics.Vector3(p.X, p.Y, p.Z), Axis = axis,
                    Color = new System.Numerics.Vector3(mastColour.X, mastColour.Y, mastColour.Z),
                    CoreSharpness = -FloodlightLobe.K, CoreWeight = 1, SpillSharpness = 0, SpillWeight = 0,
                    CosCutoff = FloodlightLobe.CosCutoff, CutoffFade = FloodlightLobe.CutoffFade, SourceRadius = 1.2f,
                    Flux = (float)ApronFloodlighting.LuminousFlux, ClipPlane = new System.Numerics.Vector4(0, 0, 0, 1), Floodlight = true,
                    CastsShadows = true,
                });
                // The pool under it, re-emitting upwards from just above the apron. A pool is a disc some 70 m
                // across, not a point: its representative point for what the camera sees is moved 20 m towards the
                // camera (Karis' representative point for area lights), so the mast's own pole, on the pool's axis,
                // and the faces turned to the viewer catch it as they would the disc.
                var ground = p + down * (float)(ApronFloodlighting.MastHeight - 0.5);
                var toCamera = -(ground - down * Vector3.Dot(ground, down));
                float horizontal = toCamera.Length();
                if (horizontal > 1e-3f)
                    ground += toCamera * (Math.Min(20f, horizontal) / horizontal);
                frame.Add(new LocalLight
                {
                    Position = new System.Numerics.Vector3(ground.X, ground.Y, ground.Z), Axis = -axis,
                    Color = new System.Numerics.Vector3(bounceColour.X, bounceColour.Y, bounceColour.Z),
                    CoreSharpness = 1, CoreWeight = 1, SpillSharpness = 0, SpillWeight = 0,
                    CosCutoff = 0, CutoffFade = 4, SourceRadius = FloodlightLobe.BounceRadius,
                    Flux = (float)FloodlightLobe.BounceFlux, ClipPlane = new System.Numerics.Vector4(0, 0, 0, 1), Floodlight = true, GroundBounce = true,
                });
            }
        }
    }

    /// <summary>
    /// Floodlight illuminance (lux) on the pavement right below the camera, fading out by 300 m above it: how much
    /// of the light around the viewer comes from the masts (white balance and adaptation, see the game).
    /// </summary>
    public double FloodlitIlluminanceBelowCamera(RenderContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        double best = 0;
        for (int a = 0; a < _airports.Count; a++)
        {
            var airport = _airports[a];
            if (airport.Data.FloodlightLamps.Length == 0)
                continue;
            var m = airport.PlanToRender(ctx);
            Matrix.Invert(ref m, out var inverse);
            var camera = Vector3.Transform(Vector3.Zero, inverse); // plan axes: east, up, −north
            double fade = Math.Clamp(1 - camera.Y / 300.0, 0, 1);
            if (fade > 0)
                best = Math.Max(best, fade * airport.Airport.Layout.Floodlighting.Illuminance(new PlanPoint(camera.X, -camera.Z)));
        }
        return best;
    }

    /// <summary>Brightness step of the aerodrome lighting this frame (0 = off), for the environment layer; set by the game.</summary>
    public float LightBrightness { get; set; }

    /// <summary>Distance from an airport's reference point within which its lights are reflected by the aircraft, m.</summary>
    public const float EnvironmentLightRange = 8_000;

    /// <inheritdoc />
    public bool HasEnvironmentLights(RenderContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (LightBrightness <= 0)
            return false;
        foreach (var a in _airports)
        {
            if (a.LightVertices is not null && a.Data.LightCount > 0
                && a.PlanToRender(ctx).Translation.LengthSquared() < EnvironmentLightRange * EnvironmentLightRange)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Radius around the aircraft (the IBL probe) within which aeronautical lights light it as local lights, with their
    /// beams, position and shadows, instead of through the environment layer, m. A light 15 m away is not "distant": as an
    /// environment texel its few lux spread over every surface of the airframe as a uniform tint.
    /// </summary>
    public const float NearLightRadius = 60;

    /// <summary>Most near light groups made local lights (a barrette or a few fittings each).</summary>
    public const int MaxNearLights = 4;

    /// <summary>Fittings within this distance of a group's brightest one join it (the lamps of a barrette), m.</summary>
    public const float NearClusterRadius = 4;

    private const int NearCandidates = 32;

    /// <summary>Illuminance (lux, luminance) the near lights published by the last <see cref="AddNearLights"/> deliver at the probe.</summary>
    public float NearIlluminance { get; private set; }

    /// <summary>
    /// Publishes the aeronautical lights within <see cref="NearLightRadius"/> of <paramref name="probe"/> (camera-relative:
    /// the aircraft) that light it most, grouped into at most <see cref="MaxNearLights"/> local lights: their beam is the
    /// fitting's (elliptical Gaussian → the round lobe of the same solid angle, omnidirectional floor as the spill), their
    /// intensity towards the aircraft the group's sum, nothing below the pavement. The environment layer leaves every light
    /// within the radius out. Allocation-free.
    /// </summary>
    public void AddNearLights(RenderContext ctx, FrameLights frame, Vector3 probe)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(frame);
        NearIlluminance = 0;
        if (LightBrightness <= 0)
            return;
        int n = 0;
        for (int a = 0; a < _airports.Count; a++)
        {
            var airport = _airports[a];
            var lights = airport.Airport.Lights;
            var vertices = airport.Data.LightVertices;
            if (vertices.Length < lights.Count * 4)
                continue;
            var m = airport.PlanToRender(ctx);
            if (m.Translation.LengthSquared() > EnvironmentLightRange * EnvironmentLightRange)
                continue;
            Matrix.Invert(ref m, out var inverse);
            var p = Vector3.Transform(probe, inverse);
            for (int i = 0; i < lights.Count; i++)
            {
                var l = lights[i];
                if (l.Function == LightFunction.ApronFloodlight || l.FlashPeriod > 0)
                    continue;
                var d = p - vertices[i * 4].Position;
                float d2 = d.LengthSquared();
                if (d2 > NearLightRadius * NearLightRadius || d2 < 1f)
                    continue;
                float dist = MathF.Sqrt(d2);
                double elevation = Math.Asin(Math.Clamp(d.Y / dist, -1f, 1f));
                if (elevation < -0.03)
                    continue;
                float e = (float)(l.IntensityToward(Math.Atan2(d.X, -d.Z), elevation) / d2);
                if (!(e > 1e-4f) || (n == NearCandidates && e <= _nearIlluminance[n - 1]))
                    continue;
                int j = n < NearCandidates ? n++ : n - 1;
                while (j > 0 && _nearIlluminance[j - 1] < e)
                {
                    _nearIlluminance[j] = _nearIlluminance[j - 1];
                    _nearAirport[j] = _nearAirport[j - 1];
                    _nearLight[j] = _nearLight[j - 1];
                    j--;
                }
                _nearIlluminance[j] = e;
                _nearAirport[j] = a;
                _nearLight[j] = i;
            }
        }

        // Groups: the brightest fittings lead; the others within NearClusterRadius of a leader add to it.
        int groups = 0;
        for (int c = 0; c < n; c++)
        {
            var airport = _airports[_nearAirport[c]];
            var position = airport.Data.LightVertices[_nearLight[c] * 4].Position;
            int g = 0;
            while (g < groups && !(_clusterAirport[g] == _nearAirport[c] && Vector3.DistanceSquared(_clusterPosition[g], position) < NearClusterRadius * NearClusterRadius))
                g++;
            if (g == groups)
            {
                if (groups == MaxNearLights)
                    continue;
                groups++;
                _clusterAirport[g] = _nearAirport[c];
                _clusterLead[g] = _nearLight[c];
                _clusterPosition[g] = position;
                _clusterCandela[g] = 0;
            }
            // Candela towards the aircraft: E·d² of this fitting.
            var m = airport.PlanToRender(ctx);
            var lens = Vector3.Transform(position, m);
            _clusterCandela[g] += _nearIlluminance[c] * Vector3.DistanceSquared(lens, probe);
        }

        for (int g = 0; g < groups; g++)
        {
            var airport = _airports[_clusterAirport[g]];
            var l = airport.Airport.Lights[_clusterLead[g]];
            var m = airport.PlanToRender(ctx);
            var lens = Vector3.Transform(_clusterPosition[g], m);
            // Beam axis in render space; the round lobe whose half maximum is the beam's mean half-angle.
            double ce = Math.Cos(l.BeamElevation);
            var axisPlan = new Vector3((float)(Math.Sin(l.BeamHeading) * ce), (float)Math.Sin(l.BeamElevation), (float)(-Math.Cos(l.BeamHeading) * ce));
            var axis = Vector3.Normalize(Vector3.TransformNormal(axisPlan, m));
            var (sharpness, omni) = NearLightLobe(l);
            double half = Math.Sqrt(l.HalfAngleHorizontal * l.HalfAngleVertical);
            // Peak so that the lobe gives the group's candela towards the aircraft.
            var toProbe = Vector3.Normalize(probe - lens);
            float c = Vector3.Dot(toProbe, axis);
            float lobe = (1 - omni) * MathF.Exp(sharpness * (c - 1)) + omni;
            float peak = _clusterCandela[g] * LightBrightness / MathF.Max(lobe, 1e-3f);
            NearIlluminance += _clusterCandela[g] * LightBrightness / Vector3.DistanceSquared(lens, probe);
            var colour = AirportLightRenderer.ColourOf(l.Colour) * peak;
            var up = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, m));
            frame.Add(new LocalLight
            {
                Position = new System.Numerics.Vector3(lens.X, lens.Y, lens.Z),
                Axis = new System.Numerics.Vector3(axis.X, axis.Y, axis.Z),
                Color = new System.Numerics.Vector3(colour.X, colour.Y, colour.Z),
                CoreSharpness = sharpness, CoreWeight = 1 - omni, SpillSharpness = 0, SpillWeight = omni,
                CosCutoff = -1, CutoffFade = 1, SourceRadius = 0.15f,
                Flux = peak * (float)(2 * Math.PI * (1 - Math.Cos(Math.Min(half, Math.PI)))),
                // The fitting lights nothing below the surface it stands on.
                ClipPlane = new System.Numerics.Vector4(up.X, up.Y, up.Z, -Vector3.Dot(up, lens) + 0.05f),
            });
        }
    }

    /// <summary>
    /// The round two-lobe form (Lighting.fxh) of a fitting's beam: core e^{a(c−1)} whose half maximum lies at the beam's
    /// mean half-angle √(θh·θv) (the same solid angle as the elliptical Gaussian), weighted 1 − omni, plus the
    /// omnidirectional floor as an isotropic spill.
    /// </summary>
    internal static (float Sharpness, float Omni) NearLightLobe(in AirportLight l)
    {
        double half = Math.Sqrt(l.HalfAngleHorizontal * l.HalfAngleVertical);
        float sharpness = half >= Math.PI ? 0f : (float)(Math.Log(2) / (1 - Math.Cos(Math.Min(half, 3.0))));
        return (sharpness, (float)l.OmniFraction);
    }

    /// <summary>
    /// Illuminance (lux, linear Rec.709, per channel; luminance = Y) the aeronautical lights deliver at a camera-relative
    /// point on a surface facing each of them, at the current brightness step: what the environment layer splats, summed
    /// on the CPU from the same beams (AirportLight.IntensityToward), without flashers and atmospheric extinction.
    /// Capture runs print it (night-lighting acceptance: single-digit lux at an aircraft, even near the approach lights).
    /// </summary>
    /// <param name="ctx">Render context (camera-relative frame).</param>
    /// <param name="point">Camera-relative point, m.</param>
    /// <param name="minDistance">Lights nearer than this are left out, m (the environment layer's part: <see cref="NearLightRadius"/>).</param>
    public Vector3 AeronauticalIlluminance(RenderContext ctx, Vector3 point, float minDistance = 2f)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var total = Vector3.Zero;
        if (LightBrightness <= 0)
            return total;
        foreach (var a in _airports)
        {
            var lights = a.Airport.Lights;
            var vertices = a.Data.LightVertices;
            if (vertices.Length < lights.Count * 4)
                continue;
            var m = a.PlanToRender(ctx);
            Matrix.Invert(ref m, out var inverse);
            var p = Vector3.Transform(point, inverse); // plan axes: east, up, −north
            for (int i = 0; i < lights.Count; i++)
            {
                var l = lights[i];
                if (l.Function == LightFunction.ApronFloodlight || l.FlashPeriod > 0)
                    continue;
                var d = p - vertices[i * 4].Position;
                float dist = d.Length();
                if (dist < minDistance)
                    continue;
                double azimuth = Math.Atan2(d.X, -d.Z), elevation = Math.Asin(Math.Clamp(d.Y / dist, -1f, 1f));
                double cd = l.IntensityToward(azimuth, elevation) * LightBrightness;
                if (elevation < -0.03)
                    continue; // below the fitting's horizon, as the shader
                total += AirportLightRenderer.ColourOf(l.Colour) * (float)(cd / (dist * dist));
            }
        }
        return total;
    }

    /// <inheritdoc />
    public void DrawEnvironmentLights(RenderContext ctx, Vector3 probe, int mapSize) =>
        _lights.DrawEnvironment(ctx, probe, mapSize, LightBrightness, _airports, NearLightRadius);

    /// <summary>
    /// The aeronautical ground lights' part of the opaque pass (binds the colour target alone): their reflections in a wet
    /// pavement, at this brightness. The lights themselves are drawn after the resolve (<see cref="DrawResolved"/>).
    /// </summary>
    public void DrawLights(RenderContext ctx, HdrTargets targets, float brightness)
    {
        _drawnBrightness = brightness;
        _lights.DrawMirror(ctx, targets, brightness, _airports);
    }

    private float _drawnBrightness;

    /// <inheritdoc />
    public void DrawVisibility(RenderContext ctx, LampVisibility visibility, int width, int height, Texture2D opaqueDepth, Action<Effect> applyTransmittance) =>
        _lights.DrawVisibility(ctx, visibility, width, height, opaqueDepth, _drawnBrightness, _airports, applyTransmittance);

    /// <inheritdoc />
    public void DrawResolved(RenderContext ctx, RenderTarget2D target, Texture2D opaqueDepth, Action<Effect> applyTransmittance, LampVisibility visibility) =>
        _lights.DrawResolved(ctx, target, opaqueDepth, _drawnBrightness, _airports, applyTransmittance, visibility);

    /// <summary>Re-places every airport after the render anchor moved.</summary>
    public void Replace()
    {
        foreach (var a in _airports)
            a.Place(_space);
    }

    /// <summary>Releases the airports' GPU data; the pavement and light renderers are shared and stay with their owner.</summary>
    public void Dispose()
    {
        foreach (var a in _airports)
            a.Dispose();
        _airports.Clear();
        _materials.Dispose();
        _furniture.Dispose();
    }
}
