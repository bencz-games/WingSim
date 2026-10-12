using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Models;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>One airport's furniture buffers (one vertex/index buffer per material) and windsock pivots.</summary>
public sealed class FurnitureGpu : IDisposable
{
    private FurnitureGpu(FurnitureMeshData data) => Data = data;

    public FurnitureMeshData Data { get; }
    public List<(FurnitureMaterial Material, VertexBuffer Vertices, IndexBuffer Indices, FurnitureBatch[] Batches)> Meshes { get; } = [];

    /// <summary>Uploads the meshes (main thread).</summary>
    public static FurnitureGpu Create(GraphicsDevice device, FurnitureMeshData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var gpu = new FurnitureGpu(data);
        foreach (var (material, vertices, indices, batches) in data.Meshes)
        {
            if (indices.Length == 0)
                continue;
            var vb = new VertexBuffer(device, VertexModel.Declaration, vertices.Length, BufferUsage.WriteOnly);
            vb.SetData(vertices);
            var ib = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, indices.Length, BufferUsage.WriteOnly);
            ib.SetData(indices);
            gpu.Meshes.Add((material, vb, ib, batches));
        }
        return gpu;
    }

    public void Dispose()
    {
        foreach (var m in Meshes)
        {
            m.Vertices.Dispose();
            m.Indices.Dispose();
        }
        Meshes.Clear();
    }
}

/// <summary>
/// Draws the airport furniture: per material, the cells within their part's draw distance and in the view frustum
/// (consecutive visible cells merge into one draw), then the wind cones, each turned downwind and raised by the
/// surface wind (Annex 14 / FAA AC 150/5345-27: fully extended at 15 kt) with a little flutter. Allocation-free.
/// </summary>
public sealed class FurnitureRenderer : IDisposable
{
    /// <summary>Wind cones are drawn within this distance, m.</summary>
    public const float WindsockRange = 3000;

    /// <summary>Wind speed at which the cone stands out horizontally, kt.</summary>
    public const double FullExtensionKnots = 15;

    private readonly ModelRenderer _models;
    private readonly FurnitureMaterials _materials;
    private readonly VertexBuffer _coneVertices;
    private readonly IndexBuffer _coneIndices;
    private readonly int _coneTriangles;
    private Vector4 _left, _right, _bottom, _top;

    public FurnitureRenderer(GraphicsDevice device, ModelRenderer models)
    {
        ArgumentNullException.ThrowIfNull(device);
        _models = models;
        _materials = new FurnitureMaterials(device);
        var (v, i) = FurnitureMesh.WindsockCone();
        _coneVertices = new VertexBuffer(device, VertexModel.Declaration, v.Length, BufferUsage.WriteOnly);
        _coneVertices.SetData(v);
        _coneIndices = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, i.Length, BufferUsage.WriteOnly);
        _coneIndices.SetData(i);
        _coneTriangles = i.Length / 3;
    }

    /// <summary>Signs and wind cones lit (the aerodrome lighting is on).</summary>
    public bool Lit { get; set; }

    /// <summary>Surface wind: direction it blows from (true, rad) and speed, kt.</summary>
    public double WindFrom { get; set; }

    public double WindKnots { get; set; }

    /// <summary>Draw calls of the last pass (<see cref="BeginPass"/> to the next).</summary>
    public int Draws => _draws;

    /// <summary>Visible triangles of the last pass.</summary>
    public int Triangles => _triangles;

    private int _draws, _triangles;

    /// <summary>Call before each pass: takes the frustum planes of the context.</summary>
    public void BeginPass(RenderContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var m = ctx.ViewProjection;
        // Gribb–Hartmann side planes for row vectors (clip = v · M): column 4 ± columns 1 and 2.
        var c1 = new Vector4(m.M11, m.M21, m.M31, m.M41);
        var c2 = new Vector4(m.M12, m.M22, m.M32, m.M42);
        var c4 = new Vector4(m.M14, m.M24, m.M34, m.M44);
        _left = Normalise(c4 + c1);
        _right = Normalise(c4 - c1);
        _bottom = Normalise(c4 + c2);
        _top = Normalise(c4 - c2);
        _draws = _triangles = 0;

        static Vector4 Normalise(Vector4 p)
        {
            float l = new Vector3(p.X, p.Y, p.Z).Length();
            return l > 1e-12f ? p / l : p;
        }
    }

    private bool InFrustum(Vector3 c, float r) =>
        Distance(_left, c) >= -r && Distance(_right, c) >= -r && Distance(_bottom, c) >= -r && Distance(_top, c) >= -r;

    private static float Distance(Vector4 plane, Vector3 p) => plane.X * p.X + plane.Y * p.Y + plane.Z * p.Z + plane.W;

    /// <summary>Draws one airport's furniture (opaque pass or the depth pre-pass, whichever the model renderer is in).</summary>
    public void Draw(RenderContext ctx, AirportGpu airport)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(airport);
        if (airport.Furniture is not { } furniture)
            return;
        var world = airport.PlanToRender(ctx);
        Matrix.Invert(ref world, out var inverse);
        var camera = Vector3.Transform(Vector3.Zero, inverse); // in the plan's render axes
        var meshes = furniture.Meshes;
        for (int m = 0; m < meshes.Count; m++)
        {
            var (kind, vertices, indices, batches) = meshes[m];
            var material = _materials.Get(kind, Lit);
            int start = -1, triangles = 0;
            for (int b = 0; b < batches.Length; b++)
            {
                ref readonly var batch = ref batches[b];
                bool visible = Vector3.Distance(batch.Centre, camera) - batch.Radius < batch.MaxDistance
                               && InFrustum(Vector3.Transform(batch.Centre, world), batch.Radius);
                if (visible)
                {
                    if (start < 0)
                        start = batch.StartIndex;
                    triangles += batch.Triangles;
                    continue;
                }
                if (triangles > 0)
                    Flush(vertices, indices, start, triangles, world, material);
                start = -1;
                triangles = 0;
            }
            if (triangles > 0)
                Flush(vertices, indices, start, triangles, world, material);
        }

        // Wind cones: downwind, raised from hanging (80° below the horizon in calm air) to level at 15 kt.
        var pivots = furniture.Data.WindsockPivots;
        if (pivots.Length == 0)
            return;
        var sock = _materials.Get(FurnitureMaterial.Windsock, Lit);
        var (downwind, droop) = WindsockPose(WindFrom, WindKnots);
        double extension = Math.Clamp(WindKnots / FullExtensionKnots, 0, 1);
        float t = ctx.Time;
        for (int i = 0; i < pivots.Length; i++)
        {
            var p = pivots[i];
            if (Vector3.Distance(p, camera) > WindsockRange || !InFrustum(Vector3.Transform(p, world), FurnitureMesh.WindsockLength))
                continue;
            double flutter = (0.05 * Math.Sin(1.7 * t + 1.3 * i) + 0.025 * Math.Sin(4.1 * t + 0.7 * i)) * (0.3 + extension);
            double heading = downwind + flutter;
            double sag = droop + 0.03 * Math.Sin(2.3 * t + i) * extension;
            var local = Matrix.CreateRotationZ((float)-sag) * Matrix.CreateRotationY((float)(Math.PI / 2 - heading)) * Matrix.CreateTranslation(p);
            _models.DrawPrimitiveTextured(_coneVertices, _coneIndices, 0, _coneTriangles, local * world, sock);
            _draws++;
            _triangles += _coneTriangles;
        }
    }

    /// <summary>
    /// The wind cone's pose in a steady wind: the true heading it points to (downwind) and its angle below the horizon,
    /// rad — 82° hanging in calm air, rising with the square root of the speed (the dynamic pressure that inflates it
    /// grows with its square, the cone's weight stays) to 2° at <see cref="FullExtensionKnots"/> and above.
    /// </summary>
    public static (double Heading, double Droop) WindsockPose(double windFrom, double knots)
    {
        double extension = Math.Clamp(knots / FullExtensionKnots, 0, 1);
        double droop = ((1 - Math.Sqrt(extension)) * 80 + 2) * Math.PI / 180;
        double heading = (windFrom + Math.PI) % (2 * Math.PI);
        return (heading, droop);
    }

    private void Flush(VertexBuffer vertices, IndexBuffer indices, int start, int triangles, Matrix world, ModelMaterial material)
    {
        _models.DrawPrimitiveTextured(vertices, indices, start, triangles, world, material);
        _draws++;
        _triangles += triangles;
    }

    public void Dispose()
    {
        _coneVertices.Dispose();
        _coneIndices.Dispose();
        _materials.Dispose();
    }
}
