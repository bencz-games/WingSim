using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Models;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>
/// Everything the GPU needs for one airport, prepared on a worker thread (no device calls): pavement mesh,
/// runway marking atlas with its mips, light sprites, extruded buildings per material, and the terrain
/// ground map. <see cref="AirportGpu.Create"/> uploads it on the main thread.
/// </summary>
public sealed class AirportCpuData
{
    public required LoadedAirport Airport { get; init; }
    public PavementVertex[] PavementVertices { get; init; } = [];
    public int[] PavementIndices { get; init; } = [];
    public PavementMesh.Range[] PavementRanges { get; init; } = [];
    public List<(int Width, int Height, byte[] Data)>? MarkingAtlas { get; init; }
    public AirportLightVertex[] LightVertices { get; init; } = [];
    public int LightCount { get; init; }
    public List<(BuildingMaterial Material, VertexModel[] Vertices, int[] Indices)> Buildings { get; init; } = [];
    public AirportGroundMap? GroundMap { get; init; }

    /// <summary>Lamp rings of the apron floodlight masts, in the airport's plan render axes (east, up, −north), m.</summary>
    public Vector3[] FloodlightLamps { get; init; } = [];

    /// <summary>Builds the data; <paramref name="full"/> = pavement, buildings and ground map, else lights only.</summary>
    public static AirportCpuData Build(LoadedAirport airport)
    {
        var layout = airport.Layout;
        bool full = airport.Detail == AirportDetail.Full;
        var (lightVertices, count) = AirportLightRenderer.BuildVertices(layout, airport.Lights);
        if (!full)
            return new AirportCpuData { Airport = airport, LightVertices = lightVertices, LightCount = count };
        var (vertices, indices) = PavementMesh.Build(layout, out var ranges);
        return new AirportCpuData
        {
            Airport = airport,
            PavementVertices = vertices,
            PavementIndices = indices,
            PavementRanges = ranges,
            MarkingAtlas = layout.Runways.Count > 0 ? RunwayMarkingAtlas.BuildMips(layout) : null,
            LightVertices = lightVertices,
            LightCount = count,
            Buildings = BuildingMesh.Build(airport),
            FloodlightLamps = [.. layout.Floodlighting.Masts.Select(m => new Vector3((float)m.Position.East,
                (float)(layout.HeightOffset(m.Position) - layout.Curvature.Drop(m.Position.East, m.Position.North) + m.Height),
                (float)-m.Position.North))],
            GroundMap = AirportGroundMap.Build(airport),
        };
    }
}

/// <summary>
/// One airport's GPU resources and its placement in render space: the airport's plan axes are its own
/// local tangent frame, which is rotated relative to the render anchor's frame by the curvature between
/// them (0.2° at 20 km), so every airport draws through its own plan → render matrix.
/// </summary>
public sealed class AirportGpu : IDisposable
{
    private AirportGpu(AirportCpuData data) => Data = data;

    public AirportCpuData Data { get; }
    public LoadedAirport Airport => Data.Airport;

    public VertexBuffer? PavementVertices { get; private set; }
    public IndexBuffer? PavementIndices { get; private set; }
    public Texture2D? MarkingAtlas { get; private set; }
    public VertexBuffer? LightVertices { get; private set; }
    public IndexBuffer? LightIndices { get; private set; }
    public List<(ModelMaterial Material, VertexBuffer Vertices, IndexBuffer Indices, int Triangles)> Buildings { get; } = [];
    public Texture2D? GroundMap { get; private set; }

    /// <summary>Signs, windsocks, ILS, approach structures, fences, jet bridges: built after the airport (on a worker), null until then.</summary>
    public FurnitureGpu? Furniture { get; internal set; }

    private Lights.LampVisibility? _lampOwner;

    /// <summary>First slot of this airport's lights in the lamps' occlusion history (<see cref="EnsureLampSlots"/>), or −1.</summary>
    public int LampSlotBase { get; private set; } = -1;

    /// <summary>Claims one occlusion-history slot per light in <paramref name="visibility"/> (once; released by <see cref="Dispose"/>).</summary>
    public int EnsureLampSlots(Lights.LampVisibility visibility)
    {
        ArgumentNullException.ThrowIfNull(visibility);
        if (_lampOwner == visibility || Data.LightCount == 0)
            return LampSlotBase;
        _lampOwner?.Release(LampSlotBase, Data.LightCount);
        LampSlotBase = visibility.Allocate(Data.LightCount);
        _lampOwner = visibility;
        return LampSlotBase;
    }

    /// <summary>Render-space position of the plan origin (double).</summary>
    public Vec3d PlanOrigin { get; private set; }

    /// <summary>Rotation from the plan's render axes (east, up, −north at the airport) to render space.</summary>
    public Matrix PlanRotation { get; private set; } = Matrix.Identity;

    /// <summary>Plan → camera-relative render transform for this frame.</summary>
    public Matrix PlanToRender(RenderContext ctx)
    {
        var m = PlanRotation;
        m.Translation = ctx.Relative(PlanOrigin);
        return m;
    }

    /// <summary>Uploads <paramref name="data"/> (main thread).</summary>
    public static AirportGpu Create(GraphicsDevice device, AirportCpuData data, RenderSpace space, Func<BuildingMaterial, ModelMaterial> materials)
    {
        var gpu = new AirportGpu(data);
        gpu.Place(space);
        if (data.PavementVertices.Length > 0)
        {
            gpu.PavementVertices = new VertexBuffer(device, PavementVertex.Declaration, data.PavementVertices.Length, BufferUsage.WriteOnly);
            gpu.PavementVertices.SetData(data.PavementVertices);
            gpu.PavementIndices = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, data.PavementIndices.Length, BufferUsage.WriteOnly);
            gpu.PavementIndices.SetData(data.PavementIndices);
        }
        if (data.MarkingAtlas is { } atlas)
            gpu.MarkingAtlas = RunwayMarkingAtlas.Upload(device, atlas);
        if (data.LightCount > 0)
        {
            gpu.LightVertices = new VertexBuffer(device, AirportLightVertex.Declaration, data.LightVertices.Length, BufferUsage.WriteOnly);
            gpu.LightVertices.SetData(data.LightVertices);
            var indices = new int[data.LightCount * 6];
            for (int i = 0; i < data.LightCount; i++)
            {
                int b = i * 4;
                indices[i * 6] = b;
                indices[i * 6 + 1] = b + 1;
                indices[i * 6 + 2] = b + 2;
                indices[i * 6 + 3] = b;
                indices[i * 6 + 4] = b + 2;
                indices[i * 6 + 5] = b + 3;
            }
            gpu.LightIndices = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, indices.Length, BufferUsage.WriteOnly);
            gpu.LightIndices.SetData(indices);
        }
        foreach (var (material, vertices, indices) in data.Buildings)
        {
            if (indices.Length == 0)
                continue;
            var vb = new VertexBuffer(device, VertexModel.Declaration, vertices.Length, BufferUsage.WriteOnly);
            vb.SetData(vertices);
            var ib = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, indices.Length, BufferUsage.WriteOnly);
            ib.SetData(indices);
            gpu.Buildings.Add((materials(material), vb, ib, indices.Length / 3));
        }
        if (data.GroundMap is { } map)
        {
            gpu.GroundMap = new Texture2D(device, AirportGroundMap.Size, AirportGroundMap.Size, false, SurfaceFormat.Color);
            gpu.GroundMap.SetData(map.Rgba);
        }
        return gpu;
    }

    /// <summary>Recomputes the placement (after the render anchor moved).</summary>
    public void Place(RenderSpace space)
    {
        var frame = Airport.Layout.Frame;
        PlanOrigin = space.ToRender(frame.OriginEcef);
        // Images of the plan's render axes (x = east, y = up, z = south) in render space.
        var east = space.DirectionToRender(frame.EnuToEcef * Vec3d.UnitX);
        var up = space.DirectionToRender(frame.EnuToEcef * Vec3d.UnitZ);
        var south = space.DirectionToRender(frame.EnuToEcef * -Vec3d.UnitY);
        PlanRotation = new Matrix(east.X, east.Y, east.Z, 0, up.X, up.Y, up.Z, 0, south.X, south.Y, south.Z, 0, 0, 0, 0, 1);
    }

    /// <summary>
    /// Uniforms of the terrain shaders' airport map (Ground.fx, Terrain.fx) for this frame: placement
    /// (camera-relative xz of the map centre, 1 / size, unpaved surface), the map's axes in render xz, and
    /// the main runway's centre line (point, axis) for the mowing stripes. False without a ground map.
    /// </summary>
    public bool TryMapUniforms(RenderContext ctx, out Vector4 placement, out Vector4 axes, out Vector4 runwayAxis)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (Data.GroundMap is not { } m)
        {
            placement = new Vector4(0, 0, 1e-9f, 0);
            axes = new Vector4(1, 0, 0, 1);
            runwayAxis = new Vector4(1e9f, 1e9f, 1, 0);
            return false;
        }
        var centre = ctx.Relative(PlanToRenderPosition(m.Centre, 0));
        var rot = PlanRotation;
        placement = new Vector4(centre.X, centre.Z, (float)(1 / m.Extent), m.UnpavedKind);
        axes = new Vector4(rot.M11, rot.M13, rot.M31, rot.M33); // plan east, plan south in render xz
        var runway = ctx.Relative(PlanToRenderPosition(m.RunwayPoint, 0));
        var axis = Vector3.TransformNormal(new Vector3((float)Math.Sin(m.RunwayHeading), 0, (float)-Math.Cos(m.RunwayHeading)), rot);
        runwayAxis = new Vector4(runway.X, runway.Z, axis.X, axis.Z);
        return true;
    }

    /// <summary>Render-space (double) position of a plan point at a height above the field elevation.</summary>
    public Vec3d PlanToRenderPosition(PlanPoint p, double height)
    {
        var local = Vector3.TransformNormal(new Vector3((float)p.East, (float)height, (float)-p.North), PlanRotation);
        return PlanOrigin + new Vec3d(local.X, local.Y, local.Z);
    }

    public void Dispose()
    {
        PavementVertices?.Dispose();
        PavementIndices?.Dispose();
        MarkingAtlas?.Dispose();
        LightVertices?.Dispose();
        LightIndices?.Dispose();
        _lampOwner?.Release(LampSlotBase, Data.LightCount);
        _lampOwner = null;
        LampSlotBase = -1;
        foreach (var b in Buildings)
        {
            b.Vertices.Dispose();
            b.Indices.Dispose();
        }
        GroundMap?.Dispose();
        Furniture?.Dispose();
        Furniture = null;
    }
}
