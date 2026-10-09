using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Models;
using WingSim.World;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Paved runway with ICAO Annex 14 style markings (threshold bars, centre line, aiming point,
/// touchdown zone, edge lines) generated as flat geometry. Until the airport generator exists this
/// gives the pilot the visual references needed for take-off and landing.
/// </summary>
public sealed class RunwayRenderer : IDisposable
{
    private readonly List<(VertexBuffer Vb, IndexBuffer Ib, int Triangles, ModelMaterial Material, Vec3d Origin)> _meshes = [];

    private static readonly ModelMaterial Asphalt = new() { Name = "asphalt", BaseColor = new Vector4(0.055f, 0.055f, 0.06f, 1), Roughness = 0.9f };
    private static readonly ModelMaterial Paint = new() { Name = "paint", BaseColor = new Vector4(0.72f, 0.72f, 0.72f, 1), Roughness = 0.7f };

    public RunwayRenderer(GraphicsDevice device, Runway runway, LocalTangentFrame anchor)
    {
        // Runway frame in render axes: along = take-off direction, across = to the right.
        double h = runway.Heading;
        var along = new Vector3((float)Math.Sin(h), 0, (float)-Math.Cos(h));
        var across = new Vector3((float)Math.Cos(h), 0, (float)Math.Sin(h));
        var enu = anchor.EcefToLocal(Wgs84.GeodeticToEcef(runway.Threshold));
        var origin = new Vec3d(enu.X, enu.Z, -enu.Y); // render = (E, U, −N)

        float length = (float)runway.Length, half = (float)runway.Width * 0.5f;
        var asphalt = new QuadBuilder(along, across);
        asphalt.Add(-60, length + 60, -half - 7.5f, half + 7.5f, 0.03f);
        Add(device, asphalt, Asphalt, origin);

        var paint = new QuadBuilder(along, across);
        foreach (float end in new[] { 0f, length })
        {
            bool reverse = end > 0;
            float Dir(float d) => reverse ? end - d : end + d;
            // Threshold: 8 bars each side, 30 m long, 1.8 m wide.
            for (int i = 0; i < 8; i++)
            {
                float offset = 3f + i * 2.4f;
                paint.AddRange(Dir(6), Dir(36), -offset - 1.8f, -offset);
                paint.AddRange(Dir(6), Dir(36), offset, offset + 1.8f);
            }
            // Aiming point: 45 m long, 9 m wide bars starting 400 m in.
            paint.AddRange(Dir(400), Dir(445), -11f, -2f);
            paint.AddRange(Dir(400), Dir(445), 2f, 11f);
            // Touchdown zone pairs every 150 m up to 900 m.
            foreach (float d in new[] { 150f, 300f, 600f, 750f, 900f })
            {
                int bars = d < 400 ? 3 : d < 700 ? 2 : 1;
                for (int b = 0; b < bars; b++)
                {
                    float y = 4f + b * 1.5f + 1f;
                    paint.AddRange(Dir(d), Dir(d + 22.5f), -y - 1.2f, -y);
                    paint.AddRange(Dir(d), Dir(d + 22.5f), y, y + 1.2f);
                }
            }
        }
        // Centre line: 30 m stripes, 20 m gaps, 0.9 m wide.
        for (float x = 60; x + 30 < length - 60; x += 50)
            paint.AddRange(x, x + 30, -0.45f, 0.45f);
        // Edge lines.
        paint.AddRange(0, length, -half, -half + 0.9f);
        paint.AddRange(0, length, half - 0.9f, half);
        Add(device, paint, Paint, origin);
    }

    public void Draw(ModelRenderer renderer, RenderContext ctx)
    {
        foreach (var (vb, ib, tris, material, origin) in _meshes)
            renderer.DrawPrimitive(vb, ib, tris, Matrix.CreateTranslation(ctx.Relative(origin)), material);
    }

    public void Dispose()
    {
        foreach (var m in _meshes)
        {
            m.Vb.Dispose();
            m.Ib.Dispose();
        }
    }

    private void Add(GraphicsDevice device, QuadBuilder builder, ModelMaterial material, Vec3d origin)
    {
        var vb = new VertexBuffer(device, VertexPositionNormalPacked.Declaration, builder.Vertices.Count, BufferUsage.WriteOnly);
        vb.SetData(builder.Vertices.ToArray());
        var ib = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, builder.Indices.Count, BufferUsage.WriteOnly);
        ib.SetData(builder.Indices.ToArray());
        _meshes.Add((vb, ib, builder.Indices.Count / 3, material, origin));
    }

    private sealed class QuadBuilder(Vector3 along, Vector3 across)
    {
        public List<VertexPositionNormalPacked> Vertices { get; } = [];
        public List<int> Indices { get; } = [];

        /// <summary>Rectangle between two along-track distances (any order) and two cross-track offsets.</summary>
        public void AddRange(float a0, float a1, float c0, float c1, float height = 0.06f) =>
            Add(Math.Min(a0, a1), Math.Max(a0, a1), c0, c1, height);

        public void Add(float a0, float a1, float c0, float c1, float height)
        {
            int b = Vertices.Count;
            var up = new Vector3(0, height, 0);
            Vertices.Add(new VertexPositionNormalPacked(along * a0 + across * c0 + up, Vector3.Up));
            Vertices.Add(new VertexPositionNormalPacked(along * a1 + across * c0 + up, Vector3.Up));
            Vertices.Add(new VertexPositionNormalPacked(along * a1 + across * c1 + up, Vector3.Up));
            Vertices.Add(new VertexPositionNormalPacked(along * a0 + across * c1 + up, Vector3.Up));
            Indices.AddRange([b, b + 1, b + 2, b, b + 2, b + 3]);
        }
    }
}
