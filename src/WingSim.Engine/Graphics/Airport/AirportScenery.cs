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
public sealed class AirportScenery : IDisposable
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

    public AirportScenery(GraphicsDevice device, RenderSpace space, PavementRenderer pavement, AirportLightRenderer lights, ModelRenderer models)
    {
        _device = device;
        _space = space;
        _pavement = pavement;
        _lights = lights;
        _models = models;
        _materials = new BuildingMaterials(device);
    }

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
    }

    private void Upload(AirportCpuData data)
    {
        if (_airports.Any(a => ReferenceEquals(a.Airport, data.Airport)))
            return;
        _airports.Add(AirportGpu.Create(_device, data, _space, m => _materials[m]));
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

    /// <summary>Range within which apron floodlights shade surfaces, m (beyond it they are pavement light and sprites only).</summary>
    public const float FloodlightRange = 3000;

    /// <summary>
    /// Shading lobe of a floodlight mast for the local-light loop: I(c) = I₁·e^{k(1−c)} up to the 70° cut-off
    /// (c = cos γ from the nadir), the exponential nearest the batwing I₀/cos²γ of <see cref="ApronFloodlighting"/>
    /// (equal at the nadir and the cut-off), scaled to the same flux Φ = 2π I₁ (e^{k(1−cos γc)} − 1)/k.
    /// </summary>
    private static readonly float BatwingK = (float)(Math.Log(1 / Math.Pow(Math.Cos(ApronFloodlighting.CutoffAngle), 2)) / (1 - Math.Cos(ApronFloodlighting.CutoffAngle)));

    private static readonly float BatwingIntensity = (float)(ApronFloodlighting.LuminousFlux * BatwingK
        / (2 * Math.PI * (Math.Exp(BatwingK * (1 - Math.Cos(ApronFloodlighting.CutoffAngle))) - 1)));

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
        float cosCutoff = (float)Math.Cos(ApronFloodlighting.CutoffAngle);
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
                var colour = FloodColour * BatwingIntensity;
                frame.Add(new LocalLight
                {
                    Position = new System.Numerics.Vector3(p.X, p.Y, p.Z), Axis = new System.Numerics.Vector3(down.X, down.Y, down.Z),
                    Color = new System.Numerics.Vector3(colour.X, colour.Y, colour.Z),
                    CoreSharpness = -BatwingK, CoreWeight = 1, SpillSharpness = 0, SpillWeight = 0,
                    CosCutoff = cosCutoff, CutoffFade = 20, SourceRadius = 1.2f, Flux = (float)ApronFloodlighting.LuminousFlux,
                    ClipPlane = new System.Numerics.Vector4(0, 0, 0, 1), Floodlight = true,
                });
            }
        }
    }

    /// <summary>Mean albedo of the floodlit apron (concrete and asphalt), for its bounce light.</summary>
    private const double ApronAlbedo = 0.25;

    /// <summary>
    /// Radiance (cd/m², linear, not pre-exposed) of the floodlit pavement below the camera, ρ·E/π, fading out by
    /// 500 m above it: the lower hemisphere of the environment light at night, so walls facing away from the
    /// masts, aircraft undersides and the masts themselves catch the light the apron throws back.
    /// </summary>
    public Vector3 FloodlitGroundRadiance(RenderContext ctx)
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
            double fade = Math.Clamp(1 - camera.Y / 500.0, 0, 1);
            if (fade <= 0)
                continue;
            double e = airport.Airport.Layout.Floodlighting.Illuminance(new PlanPoint(camera.X, -camera.Z));
            best = Math.Max(best, e * fade);
        }
        return FloodColour * (float)(ApronAlbedo * best / Math.PI);
    }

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
    }
}
