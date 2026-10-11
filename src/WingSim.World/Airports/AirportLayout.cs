using System.Globalization;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;

namespace WingSim.World.Airports;

/// <summary>Approach lighting system in front of a runway end.</summary>
public enum ApproachLightingSystem
{
    None,
    /// <summary>
    /// FAA ALSF-2 (Cat II/III): 2 400 ft of 5-lamp centre-line barrettes every 100 ft, crossbars at 500 and
    /// 1 000 ft, red side-row barrettes over the inner 1 000 ft, sequenced flashers from 1 000 ft outwards.
    /// </summary>
    Alsf2,
    /// <summary>
    /// FAA MALSR (Cat I): 1 400 ft of 5-lamp barrettes every 200 ft, a 1 000 ft crossbar, and runway alignment
    /// indicator lights (RAIL: sequenced flashers) from 1 600 to 2 400 ft.
    /// </summary>
    Malsr,
}

/// <summary>Which set of ICAO Annex 14 runway markings a landing direction carries (5.2).</summary>
public enum RunwayMarkingClass
{
    /// <summary>Unpaved: no paint.</summary>
    None,
    /// <summary>Non-instrument: designation and centre line; threshold and aiming point on code 3/4 runways.</summary>
    Visual,
    /// <summary>Non-precision approach: threshold, designation, centre line, aiming point, side stripes.</summary>
    NonPrecision,
    /// <summary>Precision approach: the full set, including the touchdown zone.</summary>
    Precision,
}

/// <summary>One landing direction of a runway: its markings and visual aids.</summary>
/// <param name="Designator">Runway designation as painted ("09", "27L").</param>
/// <param name="Approach">Approach lighting system.</param>
/// <param name="Papi">PAPI on the left side.</param>
/// <param name="GlidePathDeg">Nominal approach slope, degrees (PAPI settings are spread about it).</param>
/// <param name="TouchdownZoneLights">Touchdown-zone barrettes over the first 900 m (Cat II/III).</param>
public sealed record RunwayEnd(
    string Designator,
    ApproachLightingSystem Approach = ApproachLightingSystem.None,
    bool Papi = true,
    double GlidePathDeg = 3.0,
    bool TouchdownZoneLights = true)
{
    /// <summary>Distance of the landing threshold from the runway end, m (0 = threshold at the end).</summary>
    public double DisplacedThreshold { get; init; }

    /// <summary>Marking set painted on this direction's half of the runway.</summary>
    public RunwayMarkingClass Markings { get; init; } = RunwayMarkingClass.Precision;

    /// <summary>PAPI units: 4 (PAPI) or 2 (APAPI, short runways).</summary>
    public int PapiUnits { get; init; } = 4;

    /// <summary>Threshold crossing height of the approach path (ILS reference datum, PAPI eye height), m (ICAO: 15 m = 50 ft).</summary>
    public double ThresholdCrossingHeight { get; init; } = 15;

    /// <summary>Take-offs are made in this direction (one-way runways: false on the landing-only end).</summary>
    public bool Departures { get; init; } = true;

    /// <summary>Landings are made in this direction (one-way runways: false on the take-off-only end).</summary>
    public bool Arrivals { get; init; } = true;

    /// <summary>Designation number 1–36 (0 when the designator has none, e.g. "N" or "NE").</summary>
    public int Number
    {
        get
        {
            int n = 0, i = 0;
            while (i < Designator.Length && i < 2 && char.IsDigit(Designator[i]))
                n = n * 10 + (Designator[i++] - '0');
            return n;
        }
    }

    /// <summary>Parallel-runway letter (L, R, C) or '\0'.</summary>
    public char Letter => Designator.Length > 1 && char.IsDigit(Designator[0]) && Designator[^1] is 'L' or 'R' or 'C' ? Designator[^1] : '\0';

    /// <summary>Designation from a heading: magnetic heading / 10, rounded, 36 for north (true heading used until magnetic variation is modelled).</summary>
    public static string DesignatorFor(double headingRad, char letter = '\0')
    {
        int n = (int)Math.Round(headingRad * 180 / Math.PI / 10) % 36;
        if (n <= 0) n += 36;
        return n.ToString("00", CultureInfo.InvariantCulture) + (letter == '\0' ? "" : letter.ToString());
    }
}

/// <summary>A runway with its paved surroundings and both landing directions.</summary>
/// <param name="Runway">Geometry (primary threshold, heading, length, width).</param>
/// <param name="Primary">The direction along <see cref="Runway.Heading"/> (lands at the primary threshold).</param>
/// <param name="Reciprocal">The opposite direction (lands at the far end).</param>
public sealed record RunwayLayout(Runway Runway, RunwayEnd Primary, RunwayEnd Reciprocal)
{
    /// <summary>Paved shoulder width on each side, m (ICAO: total runway + shoulders ≥ 60 m for code letter E/F).</summary>
    public double ShoulderWidth { get; init; } = 7.5;

    /// <summary>Blast pad length before each end, m.</summary>
    public double BlastPadLength { get; init; } = 60;

    /// <summary>Concrete slab length at each runway end (rigid pavement where aircraft turn and hold), m.</summary>
    public double ConcreteEndLength { get; init; } = 150;

    /// <summary>Runway centre-line lights (spacing 15 m, Cat II/III).</summary>
    public bool CentrelineLights { get; init; } = true;

    /// <summary>Surface material (unpaved runways get no pavement, markings or shoulders).</summary>
    public PavementMaterial Surface { get; init; } = PavementMaterial.Asphalt;

    /// <summary>Edge, threshold and end lights (and everything else lit) installed.</summary>
    public bool Lighted { get; init; } = true;

    /// <summary>Importance for drawing order at intersections: higher is drawn on top (its markings win, Annex 14 5.2.1.6).</summary>
    public int Priority { get; init; }

    /// <summary>Elevation of the primary end (m, ellipsoidal); NaN = unknown (the plane through the other runways).</summary>
    public double PrimaryEndHeight { get; init; } = double.NaN;

    /// <summary>Elevation of the reciprocal end (m, ellipsoidal); NaN = unknown.</summary>
    public double ReciprocalEndHeight { get; init; } = double.NaN;

    /// <summary>
    /// Surveyed longitudinal profile (m along from the primary end, m ellipsoidal), at least two points in
    /// increasing distance, or empty for a straight line between the end heights. Interpolated with a
    /// monotone cubic (no overshoot between survey points, continuous slope), e.g. Lukla's 11.7 % runway
    /// that steepens towards its upper end (an airport package's <c>profile</c>).
    /// </summary>
    public IReadOnlyList<ProfilePoint> Profile { get; init; } = [];

    /// <summary>Transverse slope either side of the centre line (crown), rise per run (Annex 14 3.1.18: 1–1.5 %).</summary>
    public double CrownSlope { get; init; } = 0.01;

    /// <summary>One-way transverse slope, positive when the right side (seen along the heading) is lower; added to the crown.</summary>
    public double CrossSlope { get; init; }

    /// <summary>
    /// Surface roughness as an International Roughness Index, m/km (NaN = typical for the surface: well
    /// kept pavement ~1.5, grass ~6, gravel ~8, dirt ~10). Felt by the gear only (<see cref="SurfaceRoughness"/>).
    /// </summary>
    public double Roughness { get; init; } = double.NaN;

    /// <summary>The roughness index in use (explicit, else the surface's typical value), m/km.</summary>
    public double RoughnessIri => !double.IsNaN(Roughness) ? Roughness : SurfaceRoughness.TypicalIri(Surface);
}

/// <summary>A point of a runway's longitudinal profile: distance from the primary end (m) and height (m, ellipsoidal).</summary>
public readonly record struct ProfilePoint(double Along, double Height);

/// <summary>What a taxiway segment is for.</summary>
public enum TaxiwayRole
{
    /// <summary>Parallel taxiway alongside a runway.</summary>
    Parallel,
    /// <summary>Link between a runway and a taxiway (has a runway-holding position).</summary>
    Connector,
    /// <summary>Link between a taxiway and an apron.</summary>
    ApronLink,
}

/// <summary>A straight taxiway segment between two plan points (centre line).</summary>
/// <param name="Name">Designation ("A", "A1").</param>
/// <param name="Start">Centre-line start (for connectors: on the runway centre line).</param>
/// <param name="End">Centre-line end.</param>
/// <param name="Width">Paved width without shoulders, m (ICAO code letter C: 15 m, E: 23 m).</param>
/// <param name="Role">Parallel, connector or apron link.</param>
public sealed record TaxiwaySegment(string Name, PlanPoint Start, PlanPoint End, double Width, TaxiwayRole Role)
{
    /// <summary>Paved shoulder on each side, m (code E: overall 44 m).</summary>
    public double ShoulderWidth { get; init; } = 10.5;

    /// <summary>Runway-holding position, metres from <see cref="Start"/> along the centre line (null = none).</summary>
    public double? HoldingPosition { get; init; }

    public bool CentrelineLights { get; init; } = true;
    public bool EdgeLights { get; init; } = true;

    public double Heading => PlanPoint.Heading(Start, End);
    public double Length => PlanPoint.Distance(Start, End);
}

/// <summary>A rectangular concrete apron with a row of nose-in stands.</summary>
/// <param name="Origin">Corner of the apron on its taxilane side (start of the length axis).</param>
/// <param name="Heading">Direction of the length axis, rad; depth runs to the right of it.</param>
/// <param name="Length">Length along the taxilane, m.</param>
/// <param name="Depth">Depth from the taxilane edge to the stand line, m.</param>
/// <param name="StandSpacing">Distance between stand lead-in lines, m (code C stand: ~45 m).</param>
public sealed record ApronLayout(PlanPoint Origin, double Heading, double Length, double Depth, double StandSpacing)
{
    /// <summary>Distance of the apron taxilane centre line from the taxilane-side edge, m.</summary>
    public double TaxilaneOffset { get; init; } = 25;
}

/// <summary>
/// An aerodrome as data: runways, taxiways, aprons and the derived paved elements and lights. The
/// renderer, the ground provider and the light generator all read this one description. Real airports
/// fill it from OurAirports and OpenStreetMap (<see cref="AirportLayoutFactory"/>); <see cref="Synthesize"/>
/// builds a plausible ICAO code 4E layout around a single runway.
/// <para>
/// Two geometric descriptions coexist: <see cref="Elements"/>, the straight rectangles (runways, shoulders,
/// blast pads, synthesised taxiways and aprons), and <see cref="Surface"/>, the triangulated mesh of every
/// surface including the OSM taxiway strips, fillets and apron polygons, which is what is drawn and rolled on.
/// </para>
/// </summary>
public sealed class AirportLayout
{
    public AirportLayout(GeodeticPosition reference, double fieldElevation,
        IReadOnlyList<RunwayLayout> runways, IReadOnlyList<TaxiwaySegment> taxiways, IReadOnlyList<ApronLayout> aprons,
        AirportFeatures? features = null, string code = "", string name = "")
    {
        Reference = reference with { Height = fieldElevation };
        FieldElevation = fieldElevation;
        Frame = new LocalTangentFrame(Reference);
        Curvature = GroundCurvature.At(reference.Latitude, fieldElevation);
        Runways = runways;
        Taxiways = taxiways;
        Aprons = aprons;
        Features = features ?? AirportFeatures.Empty;
        Code = code;
        Name = name;
        Elements = BuildElements();
        Elevation = new AirportElevationModel(this);
        Surface = PavementGeometry.Build(this);
    }

    /// <summary>ICAO code (or OurAirports ident) and name; empty for synthetic layouts.</summary>
    public string Code { get; }

    public string Name { get; }

    /// <summary>OpenStreetMap features: taxiway centre lines, aprons, stands, holding positions, buildings.</summary>
    public AirportFeatures Features { get; }

    /// <summary>Surface heights (runway profiles, crown, plane).</summary>
    public AirportElevationModel Elevation { get; }

    /// <summary>Triangulated surfaces (pavement and unpaved runways) with the physics lookup grid.</summary>
    public PavementGeometry Surface { get; }

    /// <summary>High-mast apron floodlighting (built on first use; none at aerodromes without runway lights).</summary>
    public ApronFloodlighting Floodlighting => _floodlighting ??= ApronFloodlighting.Generate(this);

    private ApronFloodlighting? _floodlighting;

    /// <summary>Distance beyond the paved footprint over which the terrain keeps the airport's height, m.</summary>
    public double TerrainFlatMargin { get; init; } = LoadedAirport.FlatMargin;

    /// <summary>
    /// Width of the ring over which the flattened terrain blends back into the natural relief, m (smaller
    /// where an airfield ends at a cliff, like Lukla: an airport package's <c>terrainBlendRingM</c>).
    /// </summary>
    public double TerrainBlendRing { get; init; } = LoadedAirport.BlendRing;

    /// <summary>Surface height at a plan point relative to <see cref="FieldElevation"/>, m.</summary>
    public double HeightOffset(PlanPoint p) => Elevation.Height(p) - FieldElevation;

    /// <summary>Aerodrome reference point at field elevation (origin of the plan).</summary>
    public GeodeticPosition Reference { get; }
    public double FieldElevation { get; }

    /// <summary>ENU frame at the reference point (the plan's axes).</summary>
    public LocalTangentFrame Frame { get; }

    /// <summary>Curvature used to bend the plan onto the ellipsoid.</summary>
    public GroundCurvature Curvature { get; }

    public IReadOnlyList<RunwayLayout> Runways { get; }
    public IReadOnlyList<TaxiwaySegment> Taxiways { get; }
    public IReadOnlyList<ApronLayout> Aprons { get; }

    /// <summary>Every paved strip, sorted by <see cref="PavementKind"/> (drawing order).</summary>
    public IReadOnlyList<PavementElement> Elements { get; }

    /// <summary>Plan position of a runway's primary threshold.</summary>
    public PlanPoint ThresholdOf(RunwayLayout runway) => PlanPoint.FromGeodetic(Frame, runway.Runway.Threshold);

    /// <summary>Geodetic position of a plan point on the airport's surface (runway profile included), plus <paramref name="aboveSurface"/> metres.</summary>
    public GeodeticPosition PlanToGeodetic(PlanPoint p, double aboveSurface = 0)
    {
        var geo = Wgs84.EcefToGeodetic(Frame.LocalToEcef(new Vec3d(p.East, p.North, 0)));
        return geo with { Height = Elevation.Height(p) + aboveSurface };
    }

    /// <summary>The topmost paved element at a plan point; false on unpaved ground.</summary>
    public bool TryGetPavement(PlanPoint p, out PavementElement element)
    {
        // Topmost first: the elements are sorted by drawing order.
        for (int i = Elements.Count - 1; i >= 0; i--)
        {
            if (Elements[i].Contains(p))
            {
                element = Elements[i];
                return true;
            }
        }
        element = default;
        return false;
    }

    /// <summary>
    /// Builds a synthetic ICAO code 4E aerodrome around <paramref name="runway"/>: a parallel taxiway on
    /// the left of the primary direction at 182.5 m (Annex 14 Table 3-1, instrument runway, code E),
    /// four perpendicular connectors with holding positions at 90 m, a two-link apron beyond the
    /// taxiway, ALSF-2 on the primary direction and PAPI on both.
    /// </summary>
    public static AirportLayout Synthesize(GeodeticPosition reference, double fieldElevation, Runway runway)
    {
        var frame = new LocalTangentFrame(reference with { Height = fieldElevation });
        var threshold = PlanPoint.FromGeodetic(frame, runway.Threshold);
        double h = runway.Heading, length = runway.Length;
        var along = PlanPoint.FromHeading(h);
        var left = PlanPoint.RightOf(h) * -1;

        var rwy = new RunwayLayout(runway,
            new RunwayEnd(RunwayEnd.DesignatorFor(h), ApproachLightingSystem.Alsf2),
            new RunwayEnd(RunwayEnd.DesignatorFor(h + Math.PI)));

        const double separation = 182.5, taxiwayWidth = 23, holding = 90;
        var taxiways = new List<TaxiwaySegment>
        {
            new("A", threshold + left * separation, threshold + left * separation + along * length, taxiwayWidth, TaxiwayRole.Parallel),
        };
        double[] links = [0, length * 0.36, length * 0.64, length];
        for (int i = 0; i < links.Length; i++)
        {
            var onRunway = threshold + along * links[i];
            taxiways.Add(new TaxiwaySegment($"A{i + 1}", onRunway, onRunway + left * separation, taxiwayWidth, TaxiwayRole.Connector)
            {
                HoldingPosition = holding,
            });
        }

        // Apron: 600 m × 150 m centred on the runway, its taxilane edge 45 m beyond the parallel taxiway.
        const double apronLength = 600, apronDepth = 150, apronGap = 45;
        var apronOrigin = threshold + along * (length * 0.5 + apronLength * 0.5) + left * (separation + apronGap);
        var apron = new ApronLayout(apronOrigin, h + Math.PI, apronLength, apronDepth, 48);
        foreach (double s in new[] { length * 0.5 - 200, length * 0.5 + 200 })
        {
            var a = threshold + along * s + left * separation;
            taxiways.Add(new TaxiwaySegment($"L{taxiways.Count}", a, a + left * (apronGap + 20), taxiwayWidth, TaxiwayRole.ApronLink)
            {
                ShoulderWidth = 0,
                EdgeLights = false,
            });
        }
        return new AirportLayout(reference, fieldElevation, [rwy], taxiways, [apron]);
    }

    private List<PavementElement> BuildElements()
    {
        var list = new List<PavementElement>();
        for (int i = 0; i < Runways.Count; i++)
        {
            var r = Runways[i];
            var origin = ThresholdOf(r);
            double h = r.Runway.Heading, length = r.Runway.Length, half = r.Runway.Width * 0.5;
            if (!r.Surface.IsPaved())
            {
                list.Add(new PavementElement(PavementKind.Runway, origin, h, 0, length, half, i));
                continue;
            }
            if (r.ShoulderWidth > 0)
            {
                foreach (int side in (int[])[-1, 1])
                    list.Add(new PavementElement(PavementKind.RunwayShoulder, origin, h, -r.BlastPadLength, length + r.BlastPadLength,
                        r.ShoulderWidth * 0.5, i, side * (half + r.ShoulderWidth * 0.5)));
            }
            if (r.BlastPadLength > 0)
            {
                list.Add(new PavementElement(PavementKind.BlastPad, origin, h, -r.BlastPadLength, 0, half, i));
                list.Add(new PavementElement(PavementKind.BlastPad, origin, h, length, length + r.BlastPadLength, half, i));
            }
            list.Add(new PavementElement(PavementKind.Runway, origin, h, 0, length, half, i));
        }
        for (int i = 0; i < Taxiways.Count; i++)
        {
            var t = Taxiways[i];
            // Extend both ends by half a width so straight segments join without notches.
            double ext = t.Width * 0.5;
            if (t.ShoulderWidth > 0)
            {
                foreach (int side in (int[])[-1, 1])
                    list.Add(new PavementElement(PavementKind.TaxiwayShoulder, t.Start, t.Heading, -ext, t.Length + ext,
                        t.ShoulderWidth * 0.5, i, side * (ext + t.ShoulderWidth * 0.5)));
            }
            list.Add(new PavementElement(PavementKind.Taxiway, t.Start, t.Heading, -ext, t.Length + ext, ext, i));
        }
        for (int i = 0; i < Aprons.Count; i++)
        {
            var a = Aprons[i];
            // Axis along the length, through the middle of the depth (the depth runs to the right).
            var axis = a.Origin + PlanPoint.RightOf(a.Heading) * (a.Depth * 0.5);
            list.Add(new PavementElement(PavementKind.Apron, axis, a.Heading, 0, a.Length, a.Depth * 0.5, i));
        }
        // Stable sort by kind keeps the list order inside a kind.
        return [.. list.Select((e, i) => (e, i)).OrderBy(x => x.e.Kind).ThenBy(x => x.i).Select(x => x.e)];
    }
}
