namespace WingSim.Engine.Graphics.Terrain;

/// <summary>
/// How a terrain tile's mesh is laid out, shared by the CPU mesh builder, the index buffer and the LOD
/// selection. A tile (<see cref="WingSim.World.Terrain.TerrainGrid.Cells"/>² cells) is split into
/// <see cref="NodesPerSide"/>² render nodes of <see cref="NodeCells"/>² cells, each in four quadrants, so the
/// CDLOD selection can draw a node whole or only the quadrants its finer children do not cover.
/// <para>
/// Vertices: the 257² grid samples (row-major from the north-west corner), then per node four skirts of
/// <see cref="EdgeVertices"/> (north, south, west, east). Indices: nodes in Morton order, each node's four
/// quadrants (NW, NE, SW, SE) consecutive, each quadrant's cells then the skirts on the node's outer edges
/// it touches; so a node, or a run of whole nodes of one quad-subtree, is a single index range.
/// Every cell is split along its north-west → south-east diagonal, the same diagonal the physics uses
/// (<see cref="WingSim.World.Terrain.TerrainTile.SampleSurface"/>).
/// </para>
/// </summary>
public static class TerrainPatchLayout
{
    public const int Cells = WingSim.World.Terrain.TerrainGrid.Cells;
    public const int GridVertices = (Cells + 1) * (Cells + 1);
    public const int NodeCells = 32;
    public const int NodesPerSide = Cells / NodeCells;
    public const int NodeCount = NodesPerSide * NodesPerSide;
    public const int QuadrantCells = NodeCells / 2;
    public const int EdgeVertices = NodeCells + 1;
    public const int SkirtVerticesPerNode = 4 * EdgeVertices;
    public const int VertexCount = GridVertices + NodeCount * SkirtVerticesPerNode;

    /// <summary>Indices of one quadrant: its cells (2 triangles each) plus two skirt strips along the node edges.</summary>
    public const int QuadrantIndices = QuadrantCells * QuadrantCells * 6 + 2 * QuadrantCells * 6;
    public const int QuadrantTriangles = QuadrantIndices / 3;
    public const int NodeIndices = 4 * QuadrantIndices;
    public const int IndexCount = NodeCount * NodeIndices;

    /// <summary>Vertex index of grid sample (column i, row j), 0..256.</summary>
    public static int GridIndex(int i, int j) => j * (Cells + 1) + i;

    /// <summary>First vertex of a node's skirt on one edge (0 north, 1 south, 2 west, 3 east).</summary>
    public static int SkirtBase(int node, int edge) => GridVertices + node * SkirtVerticesPerNode + edge * EdgeVertices;

    /// <summary>Morton (Z-order) index of node (u, v), u east, v south, both 0..7.</summary>
    public static int NodeIndex(int u, int v)
    {
        int m = 0;
        for (int b = 0; b < 3; b++)
            m |= (((u >> b) & 1) << (2 * b)) | (((v >> b) & 1) << (2 * b + 1));
        return m;
    }

    /// <summary>Node column and row of a Morton index.</summary>
    public static (int U, int V) NodeCoordinates(int index)
    {
        int u = 0, v = 0;
        for (int b = 0; b < 3; b++)
        {
            u |= ((index >> (2 * b)) & 1) << b;
            v |= ((index >> (2 * b + 1)) & 1) << b;
        }
        return (u, v);
    }

    /// <summary>First index of a quadrant (0 NW, 1 NE, 2 SW, 3 SE) of a node (Morton index).</summary>
    public static int QuadrantStart(int node, int quadrant) => (node * 4 + quadrant) * QuadrantIndices;

    /// <summary>Builds the shared index buffer contents.</summary>
    public static int[] BuildIndices()
    {
        var indices = new int[IndexCount];
        int k = 0;
        for (int node = 0; node < NodeCount; node++)
        {
            var (u, v) = NodeCoordinates(node);
            for (int q = 0; q < 4; q++)
            {
                int qu = q & 1, qv = q >> 1;
                int x0 = u * NodeCells + qu * QuadrantCells, y0 = v * NodeCells + qv * QuadrantCells;
                for (int y = y0; y < y0 + QuadrantCells; y++)
                {
                    for (int x = x0; x < x0 + QuadrantCells; x++)
                    {
                        int a = GridIndex(x, y), b = GridIndex(x + 1, y), c = GridIndex(x, y + 1), d = GridIndex(x + 1, y + 1);
                        // Diagonal a–d (north-west → south-east).
                        indices[k++] = a; indices[k++] = b; indices[k++] = d;
                        indices[k++] = a; indices[k++] = d; indices[k++] = c;
                    }
                }
                // Skirts on the two node edges this quadrant touches: north or south, west or east.
                int horizontalEdge = qv == 0 ? 0 : 1, verticalEdge = qu == 0 ? 2 : 3;
                int edgeRow = qv == 0 ? v * NodeCells : (v + 1) * NodeCells;
                int edgeCol = qu == 0 ? u * NodeCells : (u + 1) * NodeCells;
                for (int s = 0; s < QuadrantCells; s++)
                {
                    int along = qu * QuadrantCells + s; // position along the node edge
                    int e0 = GridIndex(u * NodeCells + along, edgeRow), e1 = GridIndex(u * NodeCells + along + 1, edgeRow);
                    int s0 = SkirtBase(node, horizontalEdge) + along, s1 = s0 + 1;
                    indices[k++] = e0; indices[k++] = e1; indices[k++] = s1;
                    indices[k++] = e0; indices[k++] = s1; indices[k++] = s0;
                }
                for (int s = 0; s < QuadrantCells; s++)
                {
                    int along = qv * QuadrantCells + s;
                    int e0 = GridIndex(edgeCol, v * NodeCells + along), e1 = GridIndex(edgeCol, v * NodeCells + along + 1);
                    int s0 = SkirtBase(node, verticalEdge) + along, s1 = s0 + 1;
                    indices[k++] = e0; indices[k++] = e1; indices[k++] = s1;
                    indices[k++] = e0; indices[k++] = s1; indices[k++] = s0;
                }
            }
        }
        return indices;
    }
}
