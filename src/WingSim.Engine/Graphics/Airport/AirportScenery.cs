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
public sealed class AirportScenery : IDisposable, WingSim.Engine.Graphics.Lighting.IEnvironmentLights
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

    /// <inheritdoc />
    public void DrawEnvironmentLights(RenderContext ctx, Vector3 probe, int mapSize) =>
        _lights.DrawEnvironment(ctx, probe, mapSize, LightBrightness, _airports);

    /// <summary>Aeronautical ground lights of every airport (binds the colour target alone).</summary>
    public void DrawLights(RenderContext ctx, HdrTargets targets, float brightness) => _lights.Draw(ctx, targets, brightness, _airports);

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
