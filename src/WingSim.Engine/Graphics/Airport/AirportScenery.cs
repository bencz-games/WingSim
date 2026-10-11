using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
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
    private readonly Dictionary<BuildingMaterial, ModelMaterial> _materials;

    public AirportScenery(GraphicsDevice device, RenderSpace space, PavementRenderer pavement, AirportLightRenderer lights, ModelRenderer models)
    {
        _device = device;
        _space = space;
        _pavement = pavement;
        _lights = lights;
        _models = models;
        _materials = BuildingMaterials();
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
                _models.DrawPrimitive(vertices, indices, triangles, world, material);
        }
    }

    /// <summary>Aeronautical ground lights of every airport (binds the colour target alone).</summary>
    public void DrawLights(RenderContext ctx, HdrTargets targets, float brightness) => _lights.Draw(ctx, targets, brightness, _airports);

    /// <summary>Re-places every airport after the render anchor moved.</summary>
    public void Replace()
    {
        foreach (var a in _airports)
            a.Place(_space);
    }

    /// <summary>
    /// Simple PBR materials of the building classes (linear base colour, metallic, roughness). Façades are
    /// dielectric: glass, paint, concrete and plaster are not metals, and the former metallic terminals and
    /// hangars, lit almost only by reflection, rendered as near-black blue boxes. Albedos after typical façade
    /// reflectances: concrete ≈ 0.35, light painted cladding ≈ 0.55–0.6, tinted curtain glass ≈ 0.25 (its
    /// sky reflection does the rest). Terminals and the tower emit a little (lit interiors behind glass):
    /// invisible by day, a soft glow at night.
    /// </summary>
    private static Dictionary<BuildingMaterial, ModelMaterial> BuildingMaterials() => new()
    {
        [BuildingMaterial.Terminal] = new ModelMaterial
        {
            Name = "airport-terminal", BaseColor = new Vector4(0.26f, 0.30f, 0.33f, 1), Metallic = 0, Roughness = 0.22f,
            Emissive = new Vector3(0.016f, 0.013f, 0.009f),
        },
        [BuildingMaterial.Hangar] = new ModelMaterial
        {
            Name = "airport-hangar", BaseColor = new Vector4(0.58f, 0.60f, 0.62f, 1), Metallic = 0, Roughness = 0.5f,
        },
        [BuildingMaterial.Concrete] = new ModelMaterial
        {
            Name = "airport-concrete", BaseColor = new Vector4(0.36f, 0.35f, 0.33f, 1), Metallic = 0, Roughness = 0.85f,
            Emissive = new Vector3(0.004f, 0.0035f, 0.0025f),
        },
        [BuildingMaterial.Residential] = new ModelMaterial
        {
            Name = "airport-residential", BaseColor = new Vector4(0.45f, 0.36f, 0.30f, 1), Metallic = 0, Roughness = 0.9f,
            Emissive = new Vector3(0.0015f, 0.0012f, 0.0008f),
        },
        [BuildingMaterial.Industrial] = new ModelMaterial
        {
            Name = "airport-industrial", BaseColor = new Vector4(0.45f, 0.45f, 0.44f, 1), Metallic = 0, Roughness = 0.7f,
        },
        [BuildingMaterial.JetBridge] = new ModelMaterial
        {
            Name = "airport-jetbridge", BaseColor = new Vector4(0.55f, 0.56f, 0.58f, 1), Metallic = 0, Roughness = 0.45f,
        },
        [BuildingMaterial.Roof] = new ModelMaterial
        {
            // Gravel ballast, membranes and concrete decks: rough, light grey (≈ 0.4).
            Name = "airport-roof", BaseColor = new Vector4(0.40f, 0.40f, 0.39f, 1), Metallic = 0, Roughness = 0.9f,
        },
    };

    /// <summary>Releases the airports' GPU data; the pavement and light renderers are shared and stay with their owner.</summary>
    public void Dispose()
    {
        foreach (var a in _airports)
            a.Dispose();
        _airports.Clear();
    }
}
