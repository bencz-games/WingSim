namespace WingSim.World.Airports;

/// <summary>A high-mast apron floodlight: plan position and height of the luminaire ring above the apron.</summary>
public readonly record struct FloodlightMast(PlanPoint Position, double Height);

/// <summary>
/// One bay of a lit glass facade seen as a Lambertian emitter: centre on the plan, height of its centre above the
/// apron, outward unit normal, glass area (m²) and mean luminance (cd/m², lit and unlit windows averaged).
/// </summary>
public readonly record struct FacadeEmitter(PlanPoint Position, double Height, PlanPoint Normal, double Area, double Luminance);

/// <summary>
/// Apron floodlighting (ICAO Annex 14 Vol I 5.3.24; Aerodrome Design Manual Part 4 ch. 13; EN 12464-2 table
/// 5.1): high masts that light the stands at night to ≈ 20 lux average horizontal illuminance (uniformity
/// average/minimum ≤ 4), with full cut-off so pilots on the taxilanes are not dazzled.
/// <para>
/// Photometric model: each mast is a ring of floodlights at <see cref="MastHeight"/> giving
/// <see cref="LuminousFlux"/> lumen onto the ground with a "batwing" distribution I(γ) = I₀ / cos²γ · w(γ)
/// (γ from the nadir), where w fades linearly in cos γ from 1 at <see cref="FadeStartAngle"/> (60°) to 0 at the
/// cut-off <see cref="CutoffAngle"/> (75°): a real projector's beam edge spreads over some 15°, and a hard edge
/// drew a sharp-rimmed pool on roofs and walls. A horizontal plane receives
/// E = I(γ) cos γ / R² = I₀ w / (H·R), continuous everywhere and zero beyond the cut-off circle (H tan 75°).
/// I₀ follows from Φ = 2π ∫ I sin γ dγ. With 200 klm per mast (eight 25 klm LED
/// projectors) and masts ≈ 75 m apart, the stands receive 25–35 lux: the design target plus the usual
/// maintenance margin. The pavement mesh carries <see cref="Illuminance"/> per vertex (Pavement.fx adds
/// albedo · E / π), and the lamp heads are drawn as light points (<see cref="AirportLightingGenerator"/>).
/// </para>
/// Placement: the masts mapped in OSM (<c>man_made=mast</c>, <c>highway=street_lamp</c> on the apron) where there
/// are any; else at the stand heads between neighbouring stands, along the apron edges and along the stand line of a
/// synthesised apron — never inside a stand's envelope (the parked aircraft and its Annex 14 3.13.6 clearance,
/// <see cref="StandEnvelope"/>) nor within the object distance of a taxilane or taxiway centre line (Annex 14
/// Table 3-1, <see cref="ObjectDistance"/>). Only aerodromes with lit runways get them.
/// </summary>
public sealed class ApronFloodlighting
{
    /// <summary>Height of the luminaires above the apron, m (typical high masts: 20–35 m).</summary>
    public const double MastHeight = 25;

    /// <summary>Luminous flux each mast sends onto the ground, lm.</summary>
    public const double LuminousFlux = 200_000;

    /// <summary>Cut-off angle from the nadir, rad (75°: nothing above 15° below the horizon).</summary>
    public static readonly double CutoffAngle = 75 * Math.PI / 180;

    /// <summary>Angle from the nadir where the beam starts fading towards the cut-off, rad (60°).</summary>
    public static readonly double FadeStartAngle = 60 * Math.PI / 180;

    /// <summary>
    /// Beam-edge fade w(γ): 1 up to <see cref="FadeStartAngle"/>, linear in cos γ down to 0 at <see cref="CutoffAngle"/>
    /// (the same form as the shading lobe's <c>saturate((c − cos γc) · fade)</c>).
    /// </summary>
    public static double EdgeFade(double cosGamma) =>
        Math.Clamp((cosGamma - Math.Cos(CutoffAngle)) / (Math.Cos(FadeStartAngle) - Math.Cos(CutoffAngle)), 0, 1);

    /// <summary>Spacing between masts, m (≈ 3 mast heights).</summary>
    public const double MastSpacing = 75;

    /// <summary>Projectors on a mast head: a ring of rectangular floodlights aimed outwards and down.</summary>
    public const int ProjectorsPerMast = 8;

    /// <summary>Radius of the projector ring around the mast axis, m.</summary>
    public const double HeadRadius = 1.3;

    /// <summary>Aim of each projector below the horizontal, rad (45°), and its half-intensity half-angles (30° across, 14° up/down).</summary>
    public static readonly double ProjectorTilt = 45 * Math.PI / 180, ProjectorHalfAngleH = 30 * Math.PI / 180, ProjectorHalfAngleV = 14 * Math.PI / 180;

    /// <summary>
    /// Peak intensity of one projector, cd: its share of <see cref="LuminousFlux"/> over the solid angle of the
    /// elliptical Gaussian beam (π θh θv / ln 2 ≈ 0.58 sr): ≈ 43 kcd for 25 klm, a 1 kW-class LED projector.
    /// </summary>
    public static readonly double ProjectorIntensity = LuminousFlux / ProjectorsPerMast / (Math.PI * ProjectorHalfAngleH * ProjectorHalfAngleV / Math.Log(2));

    /// <summary>
    /// Light seen from outside the beam (glass and reflector scatter, ≈ 400 cd): a full cut-off projector seen from
    /// afar is a small bright rectangle, not a glare ball.
    /// </summary>
    public const double ProjectorScatter = 0.01;

    /// <summary>Clear margin kept between a mast and a stand envelope, m (the mast's own footing and fence).</summary>
    public const double EnvelopeMargin = 2;

    /// <summary>
    /// Annex 14 Table 3-1 minimum distances from a centre line to an object, m, by the code letter of the largest stand
    /// (C, D, E, F): aircraft stand taxilane, and taxiway (on the apron as off it).
    /// </summary>
    public static (double Taxilane, double Taxiway) ObjectDistance(double wingspan) => wingspan switch
    {
        <= 36 => (22.5, 26),
        <= 52 => (33.5, 37),
        <= 65 => (40, 43.5),
        _ => (47.5, 51),
    };

    /// <summary>
    /// Whether a mast may stand at a plan point: outside every stand envelope (grown by <see cref="EnvelopeMargin"/>),
    /// and farther than the object distance from every taxilane and taxiway centre line.
    /// </summary>
    public static bool MastAllowed(PlanPoint p, IReadOnlyList<StandEnvelope> stands, IReadOnlyList<TaxiwayPath> paths, (double Taxilane, double Taxiway) clear)
    {
        ArgumentNullException.ThrowIfNull(stands);
        ArgumentNullException.ThrowIfNull(paths);
        foreach (var s in stands)
        {
            if (s.Contains(p, EnvelopeMargin))
                return false;
        }
        foreach (var t in paths)
        {
            double limit = t.Kind switch
            {
                TaxiwayPathKind.Taxiway => clear.Taxiway,
                TaxiwayPathKind.Taxilane => clear.Taxilane,
                _ => 0,
            };
            if (limit > 0 && Geometry.Polygons.DistanceToEdges(t.Points, p, closed: false) < limit)
                return false;
        }
        return true;
    }

    private const int MaxMasts = 800;

    /// <summary>
    /// Intensity I₀ straight down, cd: Φ / (2π ∫ w/c² dc) with c = cos γ, i.e. Φ / (2π [(1/c60 − 1) + (ln(c60/c75) + c75/c60 − 1)/(c60 − c75)]).
    /// </summary>
    public static readonly double NadirIntensity = LuminousFlux / (2 * Math.PI * FluxIntegral());

    private static double FluxIntegral()
    {
        double c60 = Math.Cos(FadeStartAngle), c75 = Math.Cos(CutoffAngle);
        return (1 / c60 - 1) + (Math.Log(c60 / c75) + c75 / c60 - 1) / (c60 - c75);
    }

    public static readonly ApronFloodlighting None = new([]);

    /// <summary>
    /// Luminance of a lit terminal window seen from outside at night, cd/m²: interiors of 50–100 cd/m² (300–500 lux)
    /// behind low-emissivity glazing that passes about half the light: 20–100, taken as 25.
    /// </summary>
    public const double WindowLuminance = 25;

    /// <summary>Share of a terminal's windows lit at night, and of its facade that is glass (bands between spandrels).</summary>
    public const double LitWindowShare = 0.85, TerminalGlassShare = 0.65;

    /// <summary>Width of a facade bay treated as one emitter, m.</summary>
    public const double FacadeBay = 6;

    /// <summary>Distance beyond which a facade's spill is ignored, m (≈ 0.5 lux from a 15 m terminal).</summary>
    public const double FacadeReach = 60;

    private readonly FloodlightMast[] _masts;
    private readonly FacadeEmitter[] _facades;
    private readonly Dictionary<(int, int), List<int>> _grid = [];
    private readonly Dictionary<(int, int), List<int>> _facadeGrid = [];
    private readonly double _reach;

    public ApronFloodlighting(IReadOnlyList<FloodlightMast> masts, IReadOnlyList<FacadeEmitter>? facades = null)
    {
        ArgumentNullException.ThrowIfNull(masts);
        _masts = [.. masts];
        _facades = facades is null ? [] : [.. facades];
        _reach = MastHeight * Math.Tan(CutoffAngle) + 1;
        for (int i = 0; i < _masts.Length; i++)
        {
            var key = Cell(_masts[i].Position);
            if (!_grid.TryGetValue(key, out var list))
                _grid[key] = list = [];
            list.Add(i);
        }
        for (int i = 0; i < _facades.Length; i++)
        {
            var key = Cell(_facades[i].Position);
            if (!_facadeGrid.TryGetValue(key, out var list))
                _facadeGrid[key] = list = [];
            list.Add(i);
        }
    }

    public IReadOnlyList<FloodlightMast> Masts => _masts;

    /// <summary>Lit glass facades (terminals) whose interior light spills onto the apron at night.</summary>
    public IReadOnlyList<FacadeEmitter> Facades => _facades;

    /// <summary>
    /// Horizontal illuminance on the apron at a plan point from every mast within reach, lux (at full output;
    /// the renderer scales it with the aerodrome lighting setting).
    /// </summary>
    public double Illuminance(PlanPoint p)
    {
        if (_masts.Length == 0 && _facades.Length == 0)
            return 0;
        var (cx, cy) = Cell(p);
        double e = FacadeIlluminance(p, cx, cy);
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
                    double r = Math.Sqrt(d * d + m.Height * m.Height);
                    double w = EdgeFade(m.Height / r);
                    if (w > 0)
                        e += NadirIntensity * w / (m.Height * r);
                }
            }
        }
        return e;
    }

    /// <summary>
    /// Spill of the lit glass facades: each bay a Lambertian emitter of luminance L and glass area A, so the apron at
    /// distance d in front of it receives E = L·A·cos θ·cos φ / d² (θ from the facade normal, φ the incidence on the
    /// ground). A terminal's lit glass lights the apron along it to a few lux, fading within some 50 m.
    /// </summary>
    private double FacadeIlluminance(PlanPoint p, int cx, int cy)
    {
        double e = 0;
        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dy = -1; dy <= 1; dy++)
            {
                if (!_facadeGrid.TryGetValue((cx + dx, cy + dy), out var list))
                    continue;
                foreach (int i in list)
                {
                    var f = _facades[i];
                    var d = p - f.Position;
                    double horizontal = d.Length;
                    if (horizontal > FacadeReach)
                        continue;
                    double out_ = PlanPoint.Dot(d, f.Normal);
                    if (out_ <= 0)
                        continue;
                    double d2 = Math.Max(horizontal * horizontal + f.Height * f.Height, FacadeBay * FacadeBay);
                    double dist = Math.Sqrt(d2);
                    e += f.Luminance * f.Area * (out_ / dist) * (f.Height / dist) / d2;
                }
            }
        }
        return e;
    }

    /// <summary>Intensity of a mast's luminaires seen from below at <paramref name="gamma"/> from the nadir, cd (0 beyond the cut-off).</summary>
    public static double IntensityAt(double gamma) =>
        gamma >= CutoffAngle ? 0 : NadirIntensity * EdgeFade(Math.Cos(gamma)) / (Math.Cos(gamma) * Math.Cos(gamma));

    private (int, int) Cell(PlanPoint p) => ((int)Math.Floor(p.East / _reach), (int)Math.Floor(p.North / _reach));

    /// <summary>The masts of a layout (none at aerodromes without runway lights).</summary>
    public static ApronFloodlighting Generate(AirportLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (!layout.Runways.Any(r => r.Lighted))
            return None;
        var facades = TerminalFacades(layout);
        var stands = StandEnvelope.Of(layout.Features);
        var paths = layout.Features.Taxiways;
        var clear = ObjectDistance(stands.Count > 0 ? stands.Max(s => s.Wingspan) : StandEnvelope.CodeC);
        var candidates = new List<PlanPoint>();
        // 0. Masts mapped in OSM: where they really are.
        var mapped = layout.Features.LightMasts;
        // 1. At the stand heads, half-way between neighbouring stands parked side by side (nose in, alike headings).
        for (int i = 0; i < stands.Count; i++)
        {
            for (int j = i + 1; j < stands.Count; j++)
            {
                var a = stands[i];
                var b = stands[j];
                double gap = PlanPoint.Distance(a.Stop, b.Stop);
                if (gap > a.HalfWidth + b.HalfWidth + MastSpacing * 0.5 || Math.Abs(Math.Sin(a.Heading - b.Heading)) > 0.5 || Math.Cos(a.Heading - b.Heading) < 0)
                    continue;
                candidates.Add((a.Stop + b.Stop) * 0.5);
            }
        }
        // 2. Along the far edge of synthesised aprons (behind their stand line).
        foreach (var a in layout.Aprons)
        {
            var along = PlanPoint.FromHeading(a.Heading);
            var right = PlanPoint.RightOf(a.Heading);
            for (double s = MastSpacing * 0.5; s < a.Length; s += MastSpacing)
                candidates.Add(a.Origin + along * s + right * (a.Depth - 3));
        }
        // 3. Around OSM aprons, a few metres inside the edge.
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
        candidates = [.. mapped, .. candidates.Where(c => MastAllowed(c, stands, paths, clear))];

        // Thin out: keep a candidate only when no kept mast is within 85 % of the spacing (mapped, then stands first).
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
        return new ApronFloodlighting(kept, facades);
    }

    /// <summary>The glass facades of the OSM terminals, one emitter per 6 m bay at mid-height.</summary>
    private static List<FacadeEmitter> TerminalFacades(AirportLayout layout)
    {
        var list = new List<FacadeEmitter>();
        foreach (var b in layout.Features.Buildings)
        {
            if (b.Kind != BuildingKind.Terminal || b.Footprint.Length < 3 || b.Height - b.MinHeight < 3)
                continue;
            var ring = b.Footprint;
            if (Geometry.Polygons.SignedArea(ring) < 0)
                ring = [.. ring.Reverse()];
            double height = b.Height - Math.Max(b.MinHeight, 0);
            for (int i = 0; i < ring.Length; i++)
            {
                var a = ring[i];
                var c = ring[(i + 1) % ring.Length];
                double len = PlanPoint.Distance(a, c);
                if (len < 1)
                    continue;
                var dir = (c - a) * (1 / len);
                var normal = new PlanPoint(dir.North, -dir.East); // counter-clockwise ring: outward is to the right
                int bays = Math.Max(1, (int)Math.Round(len / FacadeBay));
                for (int k = 0; k < bays; k++)
                {
                    var centre = a + dir * ((k + 0.5) * len / bays);
                    list.Add(new FacadeEmitter(centre, Math.Max(b.MinHeight, 0) + height * 0.5, normal,
                        len / bays * height * TerminalGlassShare, WindowLuminance * LitWindowShare));
                }
            }
        }
        return list;
    }
}
