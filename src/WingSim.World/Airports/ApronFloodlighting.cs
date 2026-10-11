namespace WingSim.World.Airports;

/// <summary>A high-mast apron floodlight: plan position and height of the luminaire ring above the apron.</summary>
public readonly record struct FloodlightMast(PlanPoint Position, double Height);

/// <summary>
/// Apron floodlighting (ICAO Annex 14 Vol I 5.3.24; Aerodrome Design Manual Part 4 ch. 13; EN 12464-2 table
/// 5.1): high masts that light the stands at night to ≈ 20 lux average horizontal illuminance (uniformity
/// average/minimum ≤ 4), with full cut-off so pilots on the taxilanes are not dazzled.
/// <para>
/// Photometric model: each mast is a ring of floodlights at <see cref="MastHeight"/> giving
/// <see cref="LuminousFlux"/> lumen onto the ground with a "batwing" distribution I(γ) = I₀ / cos²γ out to the
/// cut-off γ = <see cref="CutoffAngle"/> (γ from the nadir), which lights a horizontal plane as
/// E = I(γ) cos γ / R² = I₀ / (H·R): smooth from I₀/H² under the mast to a third of it at the cut-off.
/// Integrating I over the cone, Φ = 2π I₀ (1/cos γc − 1). With 200 klm per mast (eight 25 klm LED
/// projectors) and masts ≈ 75 m apart, the stands receive 25–35 lux: the design target plus the usual
/// maintenance margin. The pavement mesh carries <see cref="Illuminance"/> per vertex (Pavement.fx adds
/// albedo · E / π), and the lamp heads are drawn as light points (<see cref="AirportLightingGenerator"/>).
/// </para>
/// Masts stand ahead of the stands (between the parked nose and the terminal), or along the stand line of a
/// synthesised apron, or around OSM aprons without stands; only aerodromes with lit runways get them.
/// </summary>
public sealed class ApronFloodlighting
{
    /// <summary>Height of the luminaires above the apron, m (typical high masts: 20–35 m).</summary>
    public const double MastHeight = 25;

    /// <summary>Luminous flux each mast sends onto the ground, lm.</summary>
    public const double LuminousFlux = 200_000;

    /// <summary>Full cut-off angle from the nadir, rad (70°: nothing above 20° below the horizon).</summary>
    public static readonly double CutoffAngle = 70 * Math.PI / 180;

    /// <summary>Spacing between masts, m (≈ 3 mast heights).</summary>
    public const double MastSpacing = 75;

    /// <summary>Distance of a mast ahead of a stand's nose stop point, m (stand head, clear of the wing).</summary>
    public const double StandSetback = 15;

    private const int MaxMasts = 800;

    /// <summary>Intensity I₀ straight down, cd: Φ / (2π (1/cos γc − 1)).</summary>
    public static readonly double NadirIntensity = LuminousFlux / (2 * Math.PI * (1 / Math.Cos(CutoffAngle) - 1));

    public static readonly ApronFloodlighting None = new([]);

    private readonly FloodlightMast[] _masts;
    private readonly Dictionary<(int, int), List<int>> _grid = [];
    private readonly double _reach;

    public ApronFloodlighting(IReadOnlyList<FloodlightMast> masts)
    {
        ArgumentNullException.ThrowIfNull(masts);
        _masts = [.. masts];
        _reach = MastHeight * Math.Tan(CutoffAngle) + 1;
        for (int i = 0; i < _masts.Length; i++)
        {
            var key = Cell(_masts[i].Position);
            if (!_grid.TryGetValue(key, out var list))
                _grid[key] = list = [];
            list.Add(i);
        }
    }

    public IReadOnlyList<FloodlightMast> Masts => _masts;

    /// <summary>
    /// Horizontal illuminance on the apron at a plan point from every mast within reach, lux (at full output;
    /// the renderer scales it with the aerodrome lighting setting).
    /// </summary>
    public double Illuminance(PlanPoint p)
    {
        if (_masts.Length == 0)
            return 0;
        var (cx, cy) = Cell(p);
        double e = 0;
        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                if (!_grid.TryGetValue((cx + dx, cy + dy), out var list))
                    continue;
                foreach (int i in list)
                {
                    var m = _masts[i];
                    double d = PlanPoint.Distance(m.Position, p);
                    if (d > m.Height * Math.Tan(CutoffAngle))
                        continue;
                    double r = Math.Sqrt(d * d + m.Height * m.Height);
                    e += NadirIntensity / (m.Height * r);
                }
            }
        }
        return e;
    }

    /// <summary>Intensity of a mast's luminaires seen from below at <paramref name="gamma"/> from the nadir, cd (0 beyond the cut-off).</summary>
    public static double IntensityAt(double gamma) =>
        gamma > CutoffAngle ? 0 : NadirIntensity / (Math.Cos(gamma) * Math.Cos(gamma));

    private (int, int) Cell(PlanPoint p) => ((int)Math.Floor(p.East / _reach), (int)Math.Floor(p.North / _reach));

    /// <summary>The masts of a layout (none at aerodromes without runway lights).</summary>
    public static ApronFloodlighting Generate(AirportLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (!layout.Runways.Any(r => r.Lighted))
            return None;
        var candidates = new List<PlanPoint>();
        // 1. Ahead of the OSM stands (stand heads).
        foreach (var s in layout.Features.Stands)
        {
            if (s.Kind == StandKind.ParkingPosition)
                candidates.Add(s.Position + PlanPoint.FromHeading(s.Heading) * StandSetback);
        }
        // 2. Along the far edge of synthesised aprons (behind their stand line).
        foreach (var a in layout.Aprons)
        {
            var along = PlanPoint.FromHeading(a.Heading);
            var right = PlanPoint.RightOf(a.Heading);
            for (double s = MastSpacing * 0.5; s < a.Length; s += MastSpacing)
                candidates.Add(a.Origin + along * s + right * (a.Depth - 3));
        }
        // 3. Around OSM aprons, a few metres inside the edge (aprons without mapped stands: cargo, GA, remote).
        foreach (var apron in layout.Features.Aprons)
        {
            var ring = apron.Outer;
            if (ring.Length < 3 || Math.Abs(Geometry.Polygons.SignedArea(ring)) < 4000)
                continue;
            double since = MastSpacing * 0.5;
            for (int i = 0; i < ring.Length; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Length];
                double len = PlanPoint.Distance(a, b);
                if (len < 1e-6)
                    continue;
                var dir = (b - a) * (1 / len);
                for (double s = MastSpacing - since; s < len; s += MastSpacing)
                {
                    var p = a + dir * s;
                    // Step 5 m towards the inside (whichever side is inside the ring).
                    var n = new PlanPoint(-dir.North, dir.East);
                    var inside = Geometry.Polygons.Contains(ring, p + n * 5) ? p + n * 5 : p - n * 5;
                    candidates.Add(inside);
                }
                since = (since + len) % MastSpacing;
            }
        }
        // Thin out: keep a candidate only when no kept mast is within 85 % of the spacing (stands first).
        var kept = new List<FloodlightMast>();
        double minGap = MastSpacing * 0.85;
        var grid = new Dictionary<(int, int), List<PlanPoint>>();
        foreach (var c in candidates)
        {
            if (kept.Count >= MaxMasts)
                break;
            int cx = (int)Math.Floor(c.East / minGap), cy = (int)Math.Floor(c.North / minGap);
            bool near = false;
            for (int dx = -1; dx <= 1 && !near; dx++)
            {
                for (int dy = -1; dy <= 1 && !near; dy++)
                {
                    if (grid.TryGetValue((cx + dx, cy + dy), out var list))
                        near = list.Any(q => PlanPoint.Distance(q, c) < minGap);
                }
            }
            if (near)
                continue;
            if (!grid.TryGetValue((cx, cy), out var cell))
                grid[(cx, cy)] = cell = [];
            cell.Add(c);
            kept.Add(new FloodlightMast(c, MastHeight));
        }
        return new ApronFloodlighting(kept);
    }
}
