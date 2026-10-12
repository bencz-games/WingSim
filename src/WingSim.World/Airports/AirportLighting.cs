namespace WingSim.World.Airports;

/// <summary>Aeronautical ground light colours (ICAO Annex 14 Vol I Appendix 1, FAA AC 150/5345-46 chromaticities).</summary>
public enum AviationColour : byte
{
    White,
    Yellow,
    Green,
    Red,
    Blue,

    /// <summary>Apron floodlight (neutral-white LED, ≈ 4 000 K): not an aeronautical signal colour.</summary>
    Floodlight,
}

/// <summary>What an aeronautical ground light is for (decides spacing, colour and beam).</summary>
public enum LightFunction : byte
{
    RunwayEdge,
    Threshold,
    RunwayEnd,
    RunwayCentreline,
    TouchdownZone,
    Approach,
    ApproachSideRow,
    SequencedFlasher,
    Papi,
    TaxiwayCentreline,
    TaxiwayEdge,
    RunwayGuard,

    /// <summary>
    /// Lamp ring of a high-mast apron floodlight (<see cref="ApronFloodlighting"/>): switched on at night at full
    /// output, not dimmed with the aeronautical lights' brightness steps, and seen from below.
    /// </summary>
    ApronFloodlight,
}

/// <summary>
/// One emitter of an aeronautical ground light: position, colour, peak intensity and beam. A
/// bidirectional fixture (edge, centre line, threshold/end) is two emitters at the same place facing
/// opposite ways, because the two faces usually differ in colour.
/// <para>
/// The beam is an elliptical Gaussian about (<see cref="BeamHeading"/>, <see cref="BeamElevation"/>) with
/// the given half-intensity half-angles, on top of an omnidirectional floor
/// (<see cref="OmniFraction"/> of the peak). This reproduces the isocandela diagrams of Annex 14
/// Appendix 2 to within their tolerances (the main beam is specified by its average over an ellipse
/// and the 50 % contour).
/// </para>
/// </summary>
/// <param name="Position">Plan position.</param>
/// <param name="Height">Height of the lens above the surface, m (inset ≈ 0.02, elevated ≈ 0.35).</param>
/// <param name="Function">What the light is for.</param>
/// <param name="Colour">Colour of this face (for a PAPI: the colour above the transition, white).</param>
/// <param name="Intensity">Peak intensity of the main beam, cd (at 100 % brightness setting).</param>
/// <param name="BeamHeading">True heading the beam points towards (where the observer is), rad.</param>
/// <param name="BeamElevation">Elevation of the beam axis, rad.</param>
/// <param name="HalfAngleHorizontal">Horizontal half-angle at half intensity, rad.</param>
/// <param name="HalfAngleVertical">Vertical half-angle at half intensity, rad.</param>
/// <param name="OmniFraction">Omnidirectional floor as a fraction of the peak (elevated lights for circling).</param>
/// <param name="FlashPeriod">Flash period, s (0 = steady).</param>
/// <param name="FlashOffset">Time of the flash within the period, s.</param>
/// <param name="PapiTransition">PAPI unit setting angle, rad: red below, white above (0 = not a PAPI).</param>
public readonly record struct AirportLight(
    PlanPoint Position,
    double Height,
    LightFunction Function,
    AviationColour Colour,
    double Intensity,
    double BeamHeading,
    double BeamElevation,
    double HalfAngleHorizontal,
    double HalfAngleVertical,
    double OmniFraction = 0,
    double FlashPeriod = 0,
    double FlashOffset = 0,
    double PapiTransition = 0)
{
    /// <summary>ln 2: the Gaussian exp(−ln2·(θ/θ½)²) is 0.5 at the half-angle.</summary>
    private const double Ln2 = 0.69314718055994531;

    /// <summary>
    /// Intensity (cd, before the brightness setting) towards an observer seen from the light at
    /// <paramref name="azimuth"/> (true heading) and <paramref name="elevation"/> (rad). Mirrors the
    /// vertex shader (AirportLights.fx) so the layout tests check what is drawn.
    /// </summary>
    public double IntensityToward(double azimuth, double elevation)
    {
        double dAz = Math.IEEERemainder(azimuth - BeamHeading, 2 * Math.PI);
        double dEl = elevation - BeamElevation;
        double beam = Math.Exp(-Ln2 * (dAz * dAz / (HalfAngleHorizontal * HalfAngleHorizontal) + dEl * dEl / (HalfAngleVertical * HalfAngleVertical)));
        return Intensity * (OmniFraction + (1 - OmniFraction) * beam);
    }
}

/// <summary>
/// PAPI (precision approach path indicator): four units abeam the aiming point, each white above its
/// setting angle and red below, so a pilot on the glide path sees two white and two red (ICAO Annex 14
/// 5.3.5; FAA AC 150/5345-28). The red/white transition of a unit is sharp: ≤ 3′ of arc.
/// </summary>
public static class Papi
{
    /// <summary>Width of the red/white transition, rad (3′).</summary>
    public const double TransitionWidth = 3.0 / 60 * Math.PI / 180;

    /// <summary>
    /// Setting angles of the four units, nearest the runway first (unit A): glide path +30′, +10′, −10′, −30′
    /// (3° approach: 3°30′, 3°10′, 2°50′, 2°30′).
    /// </summary>
    public static double[] Settings(double glidePathRad)
    {
        double arcMin = Math.PI / 180 / 60;
        return [glidePathRad + 30 * arcMin, glidePathRad + 10 * arcMin, glidePathRad - 10 * arcMin, glidePathRad - 30 * arcMin];
    }

    /// <summary>Fraction of white (0 = red, 1 = white) of a unit with <paramref name="setting"/> seen from <paramref name="elevation"/>.</summary>
    public static double WhiteFraction(double elevation, double setting)
    {
        double x = Math.Clamp((elevation - setting) / TransitionWidth + 0.5, 0, 1);
        return x * x * (3 - 2 * x);
    }

    /// <summary>Number of white units seen from <paramref name="elevation"/> (rad) for a <paramref name="glidePathRad"/> PAPI.</summary>
    public static int WhiteUnits(double elevation, double glidePathRad)
    {
        int n = 0;
        foreach (double s in Settings(glidePathRad))
            n += WhiteFraction(elevation, s) > 0.5 ? 1 : 0;
        return n;
    }
}

/// <summary>
/// Generates the aeronautical ground lights of an <see cref="AirportLayout"/>, physically sized:
/// positions and spacings from ICAO Annex 14 Vol I chapter 5 and FAA AC 150/5340-30, peak intensities
/// and beam spreads from the Annex 14 Appendix 2 isocandela figures (A2-1 approach, A2-3 threshold,
/// A2-6 centre line at 15 m, A2-8 end, A2-9 edge, A2-12/A2-16 taxiway, A2-23 PAPI).
/// </summary>
public static class AirportLightingGenerator
{
    // Spacings (m).
    public const double RunwayEdgeSpacing = 60;        // Annex 14 5.3.9.6: ≤ 60 m on instrument runways
    public const double RunwayCentrelineSpacing = 15;  // 5.3.12.4: 15 m for Cat II/III
    public const double ThresholdSpacing = 3;          // 5.3.10.3: ≤ 3 m between edge-light rows (precision)
    public const double TouchdownZoneLength = 900;     // 5.3.13.2
    public const double TouchdownBarretteSpacing = 30; // 5.3.13.3: 30 or 60 m
    public const double TouchdownInnerOffset = 9;      // = half the TDZ-marking inner spacing (18 m)
    public const double BarretteLampSpacing = 1.5;     // 5.3.13.4: ≤ 1.5 m
    public const double CautionZoneLength = 600;       // 5.3.9.9: last 600 m or one third, yellow
    public const double CentrelineRedZone = 300;       // 5.3.12.7: last 300 m red
    public const double CentrelineCodedZone = 900;     // 900–300 m: alternate red and white
    public const double TaxiwayCentrelineSpacing = 30; // 5.3.17.12 (straight sections)
    public const double ConnectorCentrelineSpacing = 15;
    public const double TaxiwayEdgeSpacing = 60;       // 5.3.22.4
    public const double PapiDistance = 330;            // from the threshold, ≈ aiming point minus eye-to-wheel height
    public const double PapiEdgeOffset = 15;           // 5.3.5.25: inner unit 15 m ± 1 m from the runway edge
    public const double PapiUnitSpacing = 9;           // 6–9 m between units
    public const double Foot = 0.3048;

    // Peak intensities (cd) at the maximum brightness setting.
    public const double EdgeIntensity = 10_000;
    public const double EdgeYellowIntensity = 4_000;
    public const double ThresholdIntensity = 10_000;
    public const double EndIntensity = 2_500;
    public const double CentrelineIntensity = 5_000;
    public const double CentrelineRedIntensity = 1_000;
    public const double TouchdownIntensity = 5_000;
    public const double ApproachIntensity = 20_000;
    public const double ApproachSideRowIntensity = 5_000;
    public const double FlasherIntensity = 20_000;     // effective (Blondel–Rey) intensity of the flash
    public const double PapiIntensity = 15_000;        // white; the red filter passes ~15 %
    public const double TaxiwayCentreIntensity = 150;
    public const double TaxiwayEdgeIntensity = 8;
    public const double GuardIntensity = 3_000;

    /// <summary>Sequenced flashers run twice per second from the outer end towards the threshold.</summary>
    public const double FlasherPeriod = 0.5;

    private const double Deg = Math.PI / 180;
    private const double Inset = 0.02, Elevated = 0.35, ApproachHeight = 1.0;

    public static List<AirportLight> Generate(AirportLayout layout)
    {
        var lights = new List<AirportLight>();
        for (int i = 0; i < layout.Runways.Count; i++)
            AddRunway(lights, layout, layout.Runways[i], i);
        foreach (var taxiway in layout.Taxiways)
            AddTaxiway(lights, layout, taxiway);
        var paths = layout.Features.Taxiways;
        foreach (var path in paths)
            AddTaxiwayPath(lights, layout, path);
        if (paths.Any(p => p.EdgeLights))
        {
            foreach (var arc in layout.Surface.Fillets)
                AddFilletEdge(lights, layout, arc);
        }
        // Runway guard lights where the aerodrome runs low-visibility operations (centre-line lights).
        if (layout.Runways.Any(r => r.Lighted && r.CentrelineLights))
        {
            foreach (var bar in layout.Surface.HoldingBars)
                AddGuardLights(lights, bar);
        }
        // Apron floodlights: the ring of projectors on each mast head, each aimed outwards and 45° down with a
        // narrow vertical beam (sharp cut-off): bright from under the beam, a small rectangle from afar.
        foreach (var mast in layout.Floodlighting.Masts)
        {
            for (int k = 0; k < ApronFloodlighting.ProjectorsPerMast; k++)
            {
                double azimuth = 2 * Math.PI * (k + 0.5) / ApronFloodlighting.ProjectorsPerMast;
                var at = mast.Position + PlanPoint.FromHeading(azimuth) * ApronFloodlighting.HeadRadius;
                lights.Add(new AirportLight(at, mast.Height, LightFunction.ApronFloodlight, AviationColour.Floodlight,
                    ApronFloodlighting.ProjectorIntensity, azimuth, -ApronFloodlighting.ProjectorTilt,
                    ApronFloodlighting.ProjectorHalfAngleH, ApronFloodlighting.ProjectorHalfAngleV, ApronFloodlighting.ProjectorScatter));
            }
        }
        return lights;
    }

    /// <summary>
    /// Lights of an OSM taxiway: green centre-line lights (30 m on straight sections, 15 m on curves; coded
    /// green/yellow inside the runway strip, Annex 14 5.3.17) and blue edge lights (≤ 60 m, 15 m on curves),
    /// both left out wherever they would stand on other pavement (junctions, aprons, runways).
    /// </summary>
    private static void AddTaxiwayPath(List<AirportLight> lights, AirportLayout layout, TaxiwayPath path)
    {
        if (path.Points.Length < 2 || (!path.CentrelineLights && !path.EdgeLights) || path.Kind == TaxiwayPathKind.LeadIn)
            return;
        var surface = layout.Surface;
        var pts = PavementGeometry.Densify(path.Points, 5);
        int n = pts.Length;
        var tangent = new PlanPoint[n];
        for (int i = 0; i < n; i++)
            tangent[i] = Unit(pts[Math.Min(i + 1, n - 1)] - pts[Math.Max(i - 1, 0)]);
        bool Curved(int i)
        {
            var a = tangent[Math.Max(i - 3, 0)];
            var b = tangent[Math.Min(i + 3, n - 1)];
            return PlanPoint.Dot(a, b) < Math.Cos(8 * Deg);
        }
        double hw = path.Width * 0.5;
        double sinceCentre = double.MaxValue, sinceEdge = double.MaxValue;
        int centreIndex = 0;
        for (int i = 0; i < n; i++)
        {
            if (i > 0)
            {
                double step = PlanPoint.Distance(pts[i - 1], pts[i]);
                sinceCentre += step;
                sinceEdge += step;
            }
            bool curved = Curved(i);
            var p = pts[i];
            double heading = Math.Atan2(tangent[i].East, tangent[i].North);
            if (path.CentrelineLights && sinceCentre >= (curved ? 15 : TaxiwayCentrelineSpacing) - 1e-6)
            {
                sinceCentre = 0;
                if (!surface.TryLocate(p, out var piece) || piece.Kind != PavementKind.Runway)
                {
                    bool coded = NearestRunwayCentreline(layout, p) < 90;
                    var colour = coded && centreIndex % 2 == 1 ? AviationColour.Yellow : AviationColour.Green;
                    lights.Add(new AirportLight(p, Inset, LightFunction.TaxiwayCentreline, colour, TaxiwayCentreIntensity, Normalize(heading + Math.PI), 5 * Deg, 15 * Deg, 6 * Deg, 0.05));
                    lights.Add(new AirportLight(p, Inset, LightFunction.TaxiwayCentreline, colour, TaxiwayCentreIntensity, Normalize(heading), 5 * Deg, 15 * Deg, 6 * Deg, 0.05));
                    centreIndex++;
                }
            }
            if (path.EdgeLights && path.Kind == TaxiwayPathKind.Taxiway && sinceEdge >= (curved ? 15 : TaxiwayEdgeSpacing) - 1e-6)
            {
                sinceEdge = 0;
                var right = new PlanPoint(tangent[i].North, -tangent[i].East);
                foreach (int side in (int[])[-1, 1])
                {
                    var q = p + right * (side * (hw + 1.0));
                    if (!surface.IsPaved(q))
                        lights.Add(new AirportLight(q, Elevated, LightFunction.TaxiwayEdge, AviationColour.Blue, TaxiwayEdgeIntensity, 0, 0, Math.PI, Math.PI, 1));
                }
            }
        }
    }

    /// <summary>Blue edge lights along a fillet's arc, 1 m out on the grass side, every ~15 m.</summary>
    private static void AddFilletEdge(List<AirportLight> lights, AirportLayout layout, FilletArc arc)
    {
        double length = 0;
        for (int i = 1; i < arc.Points.Length; i++)
            length += PlanPoint.Distance(arc.Points[i - 1], arc.Points[i]);
        int count = Math.Max(2, (int)Math.Ceiling(length / 15) + 1);
        for (int k = 0; k < count; k++)
        {
            var p = PointAlong(arc.Points, length * k / (count - 1));
            var q = p + Unit(arc.Centre - p) * 1.0;
            if (!layout.Surface.IsPaved(q))
                lights.Add(new AirportLight(q, Elevated, LightFunction.TaxiwayEdge, AviationColour.Blue, TaxiwayEdgeIntensity, 0, 0, Math.PI, Math.PI, 1));
        }
    }

    /// <summary>Runway guard lights (wig-wag pair, Annex 14 5.3.23 configuration A) at an OSM holding position.</summary>
    private static void AddGuardLights(List<AirportLight> lights, HoldingBar bar)
    {
        var right = PlanPoint.RightOf(bar.HeadingAwayFromRunway);
        for (int side = -1; side <= 1; side += 2)
        {
            var p = bar.Position + right * (side * (bar.Width * 0.5 + 3));
            lights.Add(new AirportLight(p, 0.8, LightFunction.RunwayGuard, AviationColour.Yellow, GuardIntensity,
                Normalize(bar.HeadingAwayFromRunway), 5 * Deg, 15 * Deg, 6 * Deg, FlashPeriod: 1.0, FlashOffset: side < 0 ? 0 : 0.5));
        }
    }

    private static double NearestRunwayCentreline(AirportLayout layout, PlanPoint p)
    {
        double best = double.MaxValue;
        foreach (var r in layout.Runways)
        {
            var a = layout.ThresholdOf(r);
            var b = a + PlanPoint.FromHeading(r.Runway.Heading) * r.Runway.Length;
            best = Math.Min(best, Geometry.Polygons.DistanceToSegment(p, a, b));
        }
        return best;
    }

    private static PlanPoint PointAlong(PlanPoint[] pts, double distance)
    {
        for (int i = 1; i < pts.Length; i++)
        {
            double d = PlanPoint.Distance(pts[i - 1], pts[i]);
            if (distance <= d || i == pts.Length - 1)
                return pts[i - 1] + (pts[i] - pts[i - 1]) * (d > 0 ? Math.Min(distance / d, 1) : 0);
            distance -= d;
        }
        return pts[^1];
    }

    private static PlanPoint Unit(PlanPoint d)
    {
        double l = d.Length;
        return l > 1e-9 ? d * (1 / l) : new PlanPoint(0, 1);
    }

    /// <summary>Evenly spaced stations from <paramref name="from"/> to <paramref name="to"/>, no farther apart than <paramref name="maxSpacing"/>.</summary>
    public static double[] Stations(double from, double to, double maxSpacing)
    {
        int n = Math.Max(1, (int)Math.Ceiling((to - from) / maxSpacing - 1e-9));
        var s = new double[n + 1];
        for (int i = 0; i <= n; i++)
            s[i] = from + (to - from) * i / n;
        return s;
    }

    /// <summary>
    /// Colour of a runway centre-line light <paramref name="distanceToEnd"/> metres before the runway end
    /// for the observer's direction (index counts lights from that end, for the red/white alternation).
    /// </summary>
    public static AviationColour CentrelineColour(double distanceToEnd, int indexFromEnd, double runwayLength)
    {
        // Short runways (< 1 800 m) alternate from the midpoint to 300 m (Annex 14 5.3.12.7 note).
        double coded = Math.Min(CentrelineCodedZone, runwayLength * 0.5);
        if (distanceToEnd <= CentrelineRedZone)
            return AviationColour.Red;
        if (distanceToEnd <= coded)
            return indexFromEnd % 2 == 0 ? AviationColour.Red : AviationColour.White;
        return AviationColour.White;
    }

    /// <summary>Runway edge colour for an observer travelling towards an end <paramref name="distanceToEnd"/> metres away.</summary>
    public static AviationColour EdgeColour(double distanceToEnd, double runwayLength) =>
        distanceToEnd <= Math.Min(CautionZoneLength, runwayLength / 3) ? AviationColour.Yellow : AviationColour.White;

    private static void AddRunway(List<AirportLight> lights, AirportLayout layout, RunwayLayout r, int index)
    {
        if (!r.Lighted)
            return;
        int first = lights.Count;
        var origin = layout.ThresholdOf(r);
        double h = r.Runway.Heading, length = r.Runway.Length, half = r.Runway.Width * 0.5;
        var along = PlanPoint.FromHeading(h);
        var right = PlanPoint.RightOf(h);
        PlanPoint At(double s, double t) => origin + along * s + right * t;
        double towardsPrimaryTraffic = Normalize(h + Math.PI); // faces aircraft travelling along the heading
        double towardsReciprocal = Normalize(h);
        // Landing thresholds (displaced thresholds move them in from the runway ends).
        double d0 = Math.Clamp(r.Primary.DisplacedThreshold, 0, length * 0.5);
        double d1 = Math.Clamp(r.Reciprocal.DisplacedThreshold, 0, length * 0.5);

        // Edge lights, elevated, 1.5 m outside the edge; beams toed in 3.5° towards the centre line. Before a
        // displaced threshold they show red towards the approach (Annex 14 5.3.9.8).
        double edgeOffset = half + 1.5;
        foreach (double s in Stations(0, length, RunwayEdgeSpacing))
        {
            foreach (int side in (int[])[-1, 1])
            {
                var p = At(s, side * edgeOffset);
                double toe = 3.5 * Deg * side; // each beam is turned towards the runway centre line
                var primary = s < d0 - 1 ? AviationColour.Red : EdgeColour(length - s, length);
                var reciprocal = s > length - d1 + 1 ? AviationColour.Red : EdgeColour(s, length);
                lights.Add(Edge(p, primary, towardsPrimaryTraffic + toe));
                lights.Add(Edge(p, reciprocal, towardsReciprocal - toe));
            }
        }

        // Threshold (green, facing the approach) and end (red, facing the runway) on both ends. A displaced
        // threshold gets its own inset green bar across the runway; the end lights stay at the runway end.
        foreach (double t in Stations(-half, half, ThresholdSpacing))
        {
            lights.Add(Threshold(At(d0 > 0 ? d0 : -1.5, t), towardsPrimaryTraffic));
            lights.Add(End(At(-1.5, t), towardsReciprocal));
            lights.Add(Threshold(At(d1 > 0 ? length - d1 : length + 1.5, t), towardsReciprocal));
            lights.Add(End(At(length + 1.5, t), towardsPrimaryTraffic));
        }

        // Centre line, inset, offset 0.6 m to the left so the nose wheel does not run over the fittings.
        if (r.CentrelineLights)
        {
            var stations = Stations(RunwayCentrelineSpacing * 0.5, length - RunwayCentrelineSpacing * 0.5, RunwayCentrelineSpacing);
            for (int i = 0; i < stations.Length; i++)
            {
                double s = stations[i];
                var p = At(s, -0.6);
                var c1 = CentrelineColour(length - s, stations.Length - 1 - i, length);
                lights.Add(new AirportLight(p, Inset, LightFunction.RunwayCentreline, c1,
                    c1 == AviationColour.Red ? CentrelineRedIntensity : CentrelineIntensity,
                    towardsPrimaryTraffic, 4 * Deg, 5.5 * Deg, 3.5 * Deg));
                var c2 = CentrelineColour(s, i, length);
                lights.Add(new AirportLight(p, Inset, LightFunction.RunwayCentreline, c2,
                    c2 == AviationColour.Red ? CentrelineRedIntensity : CentrelineIntensity,
                    towardsReciprocal, 4 * Deg, 5.5 * Deg, 3.5 * Deg));
            }
        }

        // Each direction measures from its landing threshold; the reciprocal is mirrored across the centre line.
        AddEnd(lights, r.Primary, (s, t) => At(d0 + s, t), towardsPrimaryTraffic, length - d0, half, d0);
        AddEnd(lights, r.Reciprocal, (s, t) => At(length - d1 - s, -t), towardsReciprocal, length - d1, half, d1);

        // Where this runway's elevated fittings stand on other pavement (a crossing runway, a taxiway mouth,
        // a blast pad), they are inset in reality: lower them to the surface.
        var surface = layout.Surface;
        for (int i = first; i < lights.Count; i++)
        {
            var l = lights[i];
            if (l.Height <= Inset)
                continue;
            if (surface.IsPaved(l.Position, piece => piece.Kind == PavementKind.RunwayShoulder && piece.Owner == index))
                lights[i] = l with { Height = Inset };
        }
    }

    /// <summary>
    /// Lights belonging to one landing direction: TDZ, PAPI and approach lights. <paramref name="at"/> maps
    /// (distance past the landing threshold, across to the right) to the plan; <paramref name="landingDistance"/>
    /// is the distance from the threshold to the far end; <paramref name="pavedBefore"/> the displaced runway
    /// before the threshold (approach lights there are inset).
    /// </summary>
    private static void AddEnd(List<AirportLight> lights, RunwayEnd end, Func<double, double, PlanPoint> at, double facing, double landingDistance,
        double half, double pavedBefore)
    {
        if (end.TouchdownZoneLights)
        {
            for (double s = TouchdownBarretteSpacing; s <= Math.Min(TouchdownZoneLength, landingDistance * 0.5) + 1e-6; s += TouchdownBarretteSpacing)
            {
                foreach (int side in (int[])[-1, 1])
                    for (int k = 0; k < 3; k++)
                        lights.Add(new AirportLight(at(s, side * (TouchdownInnerOffset + k * BarretteLampSpacing)), Inset,
                            LightFunction.TouchdownZone, AviationColour.White, TouchdownIntensity, facing, 4 * Deg, 5.5 * Deg, 3.5 * Deg));
            }
        }

        if (end.Papi && end.PapiUnits > 0)
        {
            double glide = end.GlidePathDeg * Deg;
            double arcMin = Deg / 60;
            // PAPI: ±10′/±30′ about the glide path; APAPI (2 units): ±15′.
            double[] settings = end.PapiUnits >= 4 ? Papi.Settings(glide) : [glide + 15 * arcMin, glide - 15 * arcMin];
            double distance = PapiDistanceFor(landingDistance);
            for (int u = 0; u < settings.Length; u++)
            {
                // Left of the landing direction: negative across in this end's mirrored coordinates.
                var p = at(distance, -(half + PapiEdgeOffset + u * PapiUnitSpacing));
                lights.Add(new AirportLight(p, 0.6, LightFunction.Papi, AviationColour.White, PapiIntensity,
                    facing, glide + 2 * Deg, 15 * Deg, 5 * Deg, PapiTransition: settings[u]));
            }
        }

        int count = lights.Count;
        if (end.Approach == ApproachLightingSystem.Alsf2)
            AddAlsf2(lights, at, facing);
        else if (end.Approach == ApproachLightingSystem.Malsr)
            AddMalsr(lights, at, facing);
        // Approach lights over the displaced part of the runway are inset fittings.
        if (pavedBefore > 0)
        {
            var threshold = at(0, 0);
            for (int i = count; i < lights.Count; i++)
            {
                if (PlanPoint.Distance(lights[i].Position, threshold) < pavedBefore)
                    lights[i] = lights[i] with { Height = Inset };
            }
        }
    }

    /// <summary>
    /// PAPI distance from the threshold for a landing distance: the wheel-clearance position of Annex 14
    /// Table 5-2, in line with the aiming point marking (Table 5-1) for typical eye-to-wheel heights.
    /// </summary>
    public static double PapiDistanceFor(double landingDistance) => landingDistance switch
    {
        < 800 => 150,
        < 1200 => 220,
        < 2400 => 290,
        _ => PapiDistance,
    };

    /// <summary>
    /// FAA MALSR (AC 150/5340-30 ch. 7): 5-lamp centre-line barrettes every 200 ft from 200 to 1 400 ft, a
    /// 1 000 ft crossbar (a 3-lamp barrette either side), and RAIL sequenced flashers every 200 ft from
    /// 1 600 to 2 400 ft.
    /// </summary>
    private static void AddMalsr(List<AirportLight> lights, Func<double, double, PlanPoint> at, double facing)
    {
        const double lamp = 3.5 * Foot;
        for (int k = 1; k <= 7; k++)
        {
            double s = -k * 200 * Foot;
            for (int j = -2; j <= 2; j++)
                lights.Add(Approach(at(s, j * lamp), facing, LightFunction.Approach, AviationColour.White, ApproachIntensity));
            if (k == 5)
            {
                foreach (int side in (int[])[-1, 1])
                    for (int j = 0; j < 3; j++)
                        lights.Add(Approach(at(s, side * (4.6 + j * lamp)), facing, LightFunction.Approach, AviationColour.White, ApproachIntensity));
            }
        }
        for (int k = 8; k <= 12; k++)
        {
            double s = -k * 200 * Foot;
            double offset = (12 - k) * FlasherPeriod / 10.0;
            lights.Add(new AirportLight(at(s, 0), ApproachHeight + 0.3, LightFunction.SequencedFlasher, AviationColour.White,
                FlasherIntensity, facing, 6 * Deg, 12 * Deg, 7 * Deg, FlashPeriod: FlasherPeriod, FlashOffset: offset));
        }
    }

    /// <summary>
    /// FAA ALSF-2 (AC 150/5340-30 ch. 7, Order 6850.2): centre-line barrettes of 5 lamps every 100 ft from
    /// 100 to 2 400 ft; 1 000 ft crossbar; 500 ft crossbar; red side-row barrettes (3 lamps, in line with
    /// the TDZ rows) from 100 to 900 ft; sequenced flashers on the centre line from 1 000 to 2 400 ft.
    /// </summary>
    private static void AddAlsf2(List<AirportLight> lights, Func<double, double, PlanPoint> at, double facing)
    {
        const double lamp = 3.5 * Foot; // lamp spacing inside a barrette
        for (int k = 1; k <= 24; k++)
        {
            double s = -k * 100 * Foot;
            for (int j = -2; j <= 2; j++)
                lights.Add(Approach(at(s, j * lamp), facing, LightFunction.Approach, AviationColour.White, ApproachIntensity));

            if (k <= 9)
            {
                foreach (int side in (int[])[-1, 1])
                    for (int j = 0; j < 3; j++)
                        lights.Add(Approach(at(s, side * (TouchdownInnerOffset + j * BarretteLampSpacing)), facing,
                            LightFunction.ApproachSideRow, AviationColour.Red, ApproachSideRowIntensity));
            }
            if (k == 5)
            {
                // 500 ft bar: a 4-lamp barrette either side of the centre barrette.
                foreach (int side in (int[])[-1, 1])
                    for (int j = 0; j < 4; j++)
                        lights.Add(Approach(at(s, side * (3.4 + j * lamp)), facing, LightFunction.Approach, AviationColour.White, ApproachIntensity));
            }
            if (k == 10)
            {
                // 1 000 ft bar: 100 ft wide overall, 5-lamp barrettes either side of the centre barrette.
                foreach (int side in (int[])[-1, 1])
                    for (int j = 0; j < 5; j++)
                        lights.Add(Approach(at(s, side * (9.1 + j * 1.52)), facing, LightFunction.Approach, AviationColour.White, ApproachIntensity));
            }
            if (k >= 10)
            {
                // Flashers fire from the outermost (k = 24) inwards, one "ball of light" per period.
                double offset = (24 - k) * FlasherPeriod / 16.0;
                lights.Add(new AirportLight(at(s, 0), ApproachHeight + 0.3, LightFunction.SequencedFlasher, AviationColour.White,
                    FlasherIntensity, facing, 6 * Deg, 12 * Deg, 7 * Deg, FlashPeriod: FlasherPeriod, FlashOffset: offset));
            }
        }
    }

    private static void AddTaxiway(List<AirportLight> lights, AirportLayout layout, TaxiwaySegment t)
    {
        double h = t.Heading, length = t.Length, half = t.Width * 0.5;
        var along = PlanPoint.FromHeading(h);
        var right = PlanPoint.RightOf(h);
        PlanPoint At(double s, double c) => t.Start + along * s + right * c;
        double forward = Normalize(h + Math.PI), backward = Normalize(h);

        if (t.CentrelineLights)
        {
            bool connector = t.Role == TaxiwayRole.Connector;
            var stations = Stations(0, length, connector ? ConnectorCentrelineSpacing : TaxiwayCentrelineSpacing);
            for (int i = 0; i < stations.Length; i++)
            {
                double s = stations[i];
                var p = At(s, 0);
                if (OnOtherPavement(layout, p, t, PavementKind.Runway))
                    continue;
                // Inside the runway strip (up to the holding position) the lights alternate green and
                // yellow (Annex 14 5.3.17.11), marking the ILS-sensitive area.
                bool coded = t.HoldingPosition is { } hold && s <= hold;
                var colour = coded && i % 2 == 1 ? AviationColour.Yellow : AviationColour.Green;
                lights.Add(new AirportLight(p, Inset, LightFunction.TaxiwayCentreline, colour, TaxiwayCentreIntensity, forward, 5 * Deg, 15 * Deg, 6 * Deg, 0.05));
                lights.Add(new AirportLight(p, Inset, LightFunction.TaxiwayCentreline, colour, TaxiwayCentreIntensity, backward, 5 * Deg, 15 * Deg, 6 * Deg, 0.05));
            }
        }

        if (t.EdgeLights)
        {
            foreach (double s in Stations(0, length, TaxiwayEdgeSpacing))
            {
                foreach (int side in (int[])[-1, 1])
                {
                    var p = At(s, side * (half + 1.0));
                    if (OnOtherPavement(layout, p, t, PavementKind.Apron))
                        continue;
                    lights.Add(new AirportLight(p, Elevated, LightFunction.TaxiwayEdge, AviationColour.Blue, TaxiwayEdgeIntensity, forward, 0, Math.PI, Math.PI, 1));
                }
            }
        }

        if (t.HoldingPosition is { } holding && (t.EdgeLights || t.CentrelineLights)) // unlit aerodromes have no guard lights
        {
            // Runway guard lights (wig-wag): a yellow pair either side, alternating at 1 Hz, facing traffic
            // that approaches the runway (Annex 14 5.3.23, configuration A).
            for (int side = -1; side <= 1; side += 2)
            {
                var p = At(holding, side * (half + 3));
                lights.Add(new AirportLight(p, 0.8, LightFunction.RunwayGuard, AviationColour.Yellow, GuardIntensity,
                    backward, 5 * Deg, 15 * Deg, 6 * Deg, FlashPeriod: 1.0, FlashOffset: side < 0 ? 0 : 0.5));
            }
        }
    }

    /// <summary>True when <paramref name="p"/> lies on a taxiway, runway or apron other than <paramref name="self"/>.</summary>
    private static bool OnOtherPavement(AirportLayout layout, PlanPoint p, TaxiwaySegment self, PavementKind kind)
    {
        int index = -1;
        for (int i = 0; i < layout.Taxiways.Count; i++)
            if (ReferenceEquals(layout.Taxiways[i], self)) index = i;
        foreach (var e in layout.Elements)
        {
            bool other = e.Kind == kind
                         || (e.Kind == PavementKind.Taxiway && e.Owner != index)
                         || e.Kind == PavementKind.Runway;
            if (other && e.Contains(p, 0.5))
                return true;
        }
        return false;
    }

    private static AirportLight Edge(PlanPoint p, AviationColour c, double facing) =>
        new(p, Elevated, LightFunction.RunwayEdge, c, c == AviationColour.Yellow ? EdgeYellowIntensity : EdgeIntensity,
            Normalize(facing), 3.5 * Deg, 7 * Deg, 5 * Deg, 50 / EdgeIntensity);

    private static AirportLight Threshold(PlanPoint p, double facing) =>
        new(p, Inset, LightFunction.Threshold, AviationColour.Green, ThresholdIntensity, facing, 5.5 * Deg, 7 * Deg, 5.5 * Deg);

    private static AirportLight End(PlanPoint p, double facing) =>
        new(p, Inset, LightFunction.RunwayEnd, AviationColour.Red, EndIntensity, facing, 3.5 * Deg, 6 * Deg, 4 * Deg);

    private static AirportLight Approach(PlanPoint p, double facing, LightFunction f, AviationColour c, double intensity) =>
        new(p, ApproachHeight, f, c, intensity, facing, 6 * Deg, 10 * Deg, 6 * Deg);

    private static double Normalize(double a)
    {
        a %= 2 * Math.PI;
        return a < 0 ? a + 2 * Math.PI : a;
    }
}
