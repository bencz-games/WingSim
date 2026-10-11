using WingSim.Core.Geodesy;
using WingSim.Core.Units;
using WingSim.World.Airports.Database;
using WingSim.World.Airports.Osm;
using WingSim.World.Airports.Packages;
using WingSim.World.Terrain;

namespace WingSim.World.Airports;

/// <summary>
/// Builds an <see cref="AirportLayout"/> from open data:
/// <list type="bullet">
/// <item><b>Runways</b> from OurAirports: ends (position, elevation → slope), true heading, length, width,
/// displaced thresholds, surface, lighting. Where OSM maps the runway centre line, its end nodes refine the
/// ends (OurAirports' coordinates are sometimes the landing thresholds rather than the runway ends: SBGR 10L
/// spans 3 547 m between its coordinates for a published 3 700 m). Without OSM, a coordinate span shorter
/// than the published length is extended symmetrically to it.</item>
/// <item><b>Markings and lights</b> from a plausibility rule, since OurAirports has no approach data beyond
/// the ILS frequencies some airports list: an end with a published ILS, or a lighted, paved runway of
/// ≥ 1 800 m × 30 m at an airline airport, is a precision runway (ALSF-2 at large airports when ≥ 2 400 m,
/// else MALSR; touchdown-zone and centre-line lights at large airports); other paved runways of medium/large
/// airports are non-precision, the rest visual; PAPI (APAPI under 1 200 m) on lighted runways ≥ 800 m.</item>
/// <item><b>Taxiways, aprons, stands, holding positions, buildings</b> from OSM, or a parallel taxiway with
/// connectors and an apron scaled to the runway's code (Annex 14 Table 3-1 separations) when OSM has none.</item>
/// </list>
/// Heights: OurAirports elevations are feet above MSL; they become ellipsoidal through <see cref="IGeoid"/>.
/// </summary>
public static class AirportLayoutFactory
{
    /// <summary>
    /// Builds the layout of a database airport, with its OSM extract when available and its hand-made
    /// <paramref name="package"/> (data/airports/&lt;ICAO&gt;) applied on top.
    /// </summary>
    public static AirportLayout Build(AirportEntry airport, IReadOnlyList<RunwayEntry> runways, OsmData? osm, IGeoid? geoid = null,
        AirportPackage? package = null)
    {
        geoid ??= ZeroGeoid.Instance;
        if (package is { UseOsm: false })
            osm = null;
        if (package?.FieldElevationFt is { } packageField)
            airport = airport with { ElevationFt = packageField };
        var usable = runways.Where(r => !r.Closed && !r.IsHelipad && r.Surface != RunwaySurface.Water && (r.LengthFt > 0 || r.Le.HasPosition && r.He.HasPosition))
            .Select(r => ApplyPackage(r, package?.FindRunway(r.Le.Ident, r.He.Ident))).ToList();

        // Reference point and field elevation (mean of the known runway end elevations, else the airport's).
        var ends = usable.SelectMany(r => new[] { r.Le, r.He }).Where(e => !double.IsNaN(e.ElevationFt)).ToList();
        double fieldMsl = package?.FieldElevationFt is { } f ? f * Units.FeetToMeters
            : ends.Count > 0 ? ends.Average(e => e.ElevationFt) * Units.FeetToMeters
            : double.IsNaN(airport.ElevationFt) ? 0 : airport.ElevationFt * Units.FeetToMeters;
        var arp = GeodeticPosition.FromDegrees(airport.LatitudeDeg, airport.LongitudeDeg, 0);
        double field = geoid.MslToEllipsoid(arp.Latitude, arp.Longitude, fieldMsl);
        var frame = new LocalTangentFrame(arp with { Height = field });

        double maxWidth = usable.Count > 0 ? usable.Max(r => r.WidthFt > 0 ? r.WidthM : DefaultWidth(r.LengthM)) : 30;
        double taxiwayWidth = maxWidth >= 44 ? 23 : maxWidth >= 30 ? 18 : maxWidth >= 23 ? 15 : maxWidth >= 18 ? 10.5 : 7.5;
        var osmData = osm is null ? null : OsmAirportExtractor.Extract(osm, frame, taxiwayWidth);

        bool large = airport.Type == AirportType.LargeAirport;
        bool airline = large || airport.Type == AirportType.MediumAirport && airport.ScheduledService;
        bool anyIls = usable.Any(r => r.Le.Ils || r.He.Ils);
        var layouts = new List<RunwayLayout>();
        for (int i = 0; i < usable.Count; i++)
        {
            var r = usable[i];
            var g = Geometry(r, frame, airport, osmData?.Runways, i, usable, package?.FindRunway(r.Le.Ident, r.He.Ident)?.LengthM);
            if (g is null)
                continue;
            var layout = MakeRunway(r, g.Value, frame, geoid, large, airline, anyIls);
            if (package?.FindRunway(r.Le.Ident, r.He.Ident) is { } runwayPackage)
                layout = ApplyPackage(layout, runwayPackage, frame, geoid);
            layouts.Add(layout);
        }

        // Taxiways and aprons: OSM, else synthesised around the main runway.
        var features = osmData?.Features ?? AirportFeatures.Empty;
        bool lighted = layouts.Any(r => r.Lighted);
        var synthTaxiways = new List<TaxiwaySegment>();
        var synthAprons = new List<ApronLayout>();
        if (features.HasTaxiways)
        {
            features = new AirportFeatures
            {
                Taxiways = features.Taxiways.Select(t => t with
                {
                    EdgeLights = lighted && t.Kind == TaxiwayPathKind.Taxiway && t.Material.IsPaved(),
                    CentrelineLights = lighted && large && t.Kind != TaxiwayPathKind.LeadIn && t.Material.IsPaved(),
                }).ToList(),
                Aprons = features.Aprons,
                Stands = features.Stands,
                HoldingPoints = features.HoldingPoints,
                Buildings = features.Buildings,
                Boundary = features.Boundary,
            };
        }
        else
        {
            var main = layouts.Where(r => r.Surface.IsPaved()).OrderByDescending(r => r.Runway.Length).FirstOrDefault();
            if (main is not null)
                Synthesize(frame, main, lighted, airline, synthTaxiways, synthAprons);
            features = new AirportFeatures { Buildings = features.Buildings, Boundary = features.Boundary };
        }
        return new AirportLayout(arp, field, layouts, synthTaxiways, synthAprons, features, airport.Code, airport.Name)
        {
            TerrainFlatMargin = package?.TerrainFlatMarginM ?? LoadedAirport.FlatMargin,
            TerrainBlendRing = package?.TerrainBlendRingM ?? LoadedAirport.BlendRing,
        };
    }

    /// <summary>A package's dimensions, surface and lighting replace the database's before the geometry is built.</summary>
    private static RunwayEntry ApplyPackage(RunwayEntry r, RunwayPackage? p)
    {
        if (p is null)
            return r;
        var surface = p.Surface switch
        {
            null => r.Surface,
            PavementMaterial.Asphalt => RunwaySurface.Asphalt,
            PavementMaterial.Concrete => RunwaySurface.Concrete,
            PavementMaterial.Grass => RunwaySurface.Grass,
            PavementMaterial.Gravel => RunwaySurface.Gravel,
            PavementMaterial.Water => RunwaySurface.Water,
            _ => RunwaySurface.Dirt,
        };
        return r with
        {
            LengthFt = p.LengthM is { } l ? l * Units.MetersToFeet : r.LengthFt,
            WidthFt = p.WidthM is { } w ? w * Units.MetersToFeet : r.WidthFt,
            Surface = surface,
            Lighted = p.Lighted ?? r.Lighted,
        };
    }

    /// <summary>A package's profile, slopes, roughness and per-end aids on a built runway.</summary>
    private static RunwayLayout ApplyPackage(RunwayLayout r, RunwayPackage p, LocalTangentFrame frame, IGeoid geoid)
    {
        // Profile distances start at the package's first end: flip when that is the layout's reciprocal.
        bool flipped = p.Ends.Count > 0 && AirportDatabaseBuilder.NormaliseIdent(p.Ends[0]) == AirportDatabaseBuilder.NormaliseIdent(r.Reciprocal.Designator);
        double length = r.Runway.Length;
        var start = PlanPoint.FromGeodetic(frame, r.Runway.Threshold);
        var dir = PlanPoint.FromHeading(r.Runway.Heading);
        var profile = new List<ProfilePoint>();
        foreach (var sample in p.Profile.OrderBy(x => flipped ? -x.DistanceM : x.DistanceM))
        {
            double along = Math.Clamp(flipped ? length - sample.DistanceM : sample.DistanceM, 0, length);
            var point = start + dir * along;
            var geo = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Core.Mathematics.Vec3d(point.East, point.North, 0)));
            profile.Add(new ProfilePoint(along, geoid.MslToEllipsoid(geo.Latitude, geo.Longitude, sample.ElevationFt * Units.FeetToMeters)));
        }
        RunwayEnd End(RunwayEnd end)
        {
            var key = p.EndSettings.Keys.FirstOrDefault(k => AirportDatabaseBuilder.NormaliseIdent(k) == AirportDatabaseBuilder.NormaliseIdent(end.Designator));
            if (key is null)
                return end;
            var e = p.EndSettings[key];
            return end with
            {
                Markings = e.Markings ?? end.Markings,
                Approach = e.Approach ?? end.Approach,
                PapiUnits = e.PapiUnits ?? end.PapiUnits,
                Papi = e.PapiUnits is { } units ? units > 0 : end.Papi,
                GlidePathDeg = e.GlidePathDeg ?? end.GlidePathDeg,
                DisplacedThreshold = e.DisplacedThresholdM ?? end.DisplacedThreshold,
                TouchdownZoneLights = e.TouchdownZoneLights ?? end.TouchdownZoneLights,
                ThresholdCrossingHeight = e.ThresholdCrossingHeightFt is { } tch ? tch * Units.FeetToMeters : end.ThresholdCrossingHeight,
                Departures = e.Takeoff ?? end.Departures,
                Arrivals = e.Landing ?? end.Arrivals,
            };
        }
        var result = r with
        {
            Primary = End(r.Primary),
            Reciprocal = End(r.Reciprocal),
            CrownSlope = p.CrownSlopePct is { } crown ? crown / 100 : r.CrownSlope,
            CrossSlope = p.CrossSlopePct is { } cross ? (flipped ? -cross : cross) / 100 : r.CrossSlope,
            Roughness = p.RoughnessIri ?? r.Roughness,
        };
        if (profile.Count >= 2)
        {
            result = result with
            {
                Profile = profile,
                PrimaryEndHeight = new MonotoneCubic([.. profile.Select(x => x.Along)], [.. profile.Select(x => x.Height)]).Evaluate(0),
                ReciprocalEndHeight = new MonotoneCubic([.. profile.Select(x => x.Along)], [.. profile.Select(x => x.Height)]).Evaluate(length),
            };
        }
        return result;
    }

    /// <summary>Default runway width from its length (Annex 14 Table 3-2 ballpark), m.</summary>
    public static double DefaultWidth(double length) => length >= 1800 ? 45 : length >= 1200 ? 30 : length >= 800 ? 23 : 18;

    /// <summary>Runway ends on the plan: primary physical end, heading, length, and the OSM displaced thresholds if any.</summary>
    private readonly record struct RunwayGeometry(PlanPoint Start, double Heading, double Length, double Width, double OsmDisplacedLe, double OsmDisplacedHe, PavementMaterial? OsmSurface);

    private static RunwayGeometry? Geometry(RunwayEntry r, LocalTangentFrame frame, AirportEntry airport, IReadOnlyList<OsmRunway>? osm, int index, List<RunwayEntry> all,
        double? packageLength)
    {
        double published = r.LengthFt > 0 ? r.LengthM : double.NaN;
        double width = r.WidthFt > 0 ? r.WidthM : double.NaN;
        PlanPoint start;
        double heading, length;
        double coordinateSpan = double.NaN; // distance between the published end coordinates
        if (r.Le.HasPosition && r.He.HasPosition)
        {
            var a = PlanPoint.FromGeodetic(frame, GeodeticPosition.FromDegrees(r.Le.LatitudeDeg, r.Le.LongitudeDeg, 0));
            var b = PlanPoint.FromGeodetic(frame, GeodeticPosition.FromDegrees(r.He.LatitudeDeg, r.He.LongitudeDeg, 0));
            double d = PlanPoint.Distance(a, b);
            if (d < 50)
                return null;
            heading = PlanPoint.Heading(a, b);
            length = d;
            start = a;
            coordinateSpan = d;
            // Coordinates that look like thresholds: extend symmetrically to the published length.
            if (!double.IsNaN(published) && published > d + Math.Max(15, 0.01 * d) && published < 1.3 * d)
            {
                double ext = (published - d) * 0.5;
                start = a - PlanPoint.FromHeading(heading) * ext;
                length = published;
            }
        }
        else
        {
            if (double.IsNaN(published) || published < 50)
                return null;
            heading = HeadingOf(r, airport) ?? 0;
            length = published;
            var dir = PlanPoint.FromHeading(heading);
            if (r.Le.HasPosition)
                start = PlanPoint.FromGeodetic(frame, GeodeticPosition.FromDegrees(r.Le.LatitudeDeg, r.Le.LongitudeDeg, 0));
            else if (r.He.HasPosition)
                start = PlanPoint.FromGeodetic(frame, GeodeticPosition.FromDegrees(r.He.LatitudeDeg, r.He.LongitudeDeg, 0)) - dir * length;
            else
            {
                // No coordinates at all: centred on the reference point, parallel runways spread by their letters.
                char letter = new RunwayEnd(r.Le.Ident).Letter;
                double offset = letter == 'L' ? -150 : letter == 'R' ? 150 : 0;
                if (offset == 0 && all.Count(o => !o.Le.HasPosition && !o.He.HasPosition) > 1)
                    offset = (index - all.Count * 0.5) * 60;
                start = PlanPoint.RightOf(heading) * offset - dir * (length * 0.5);
            }
        }

        // Refine with the OSM centre line of the same runway (matched by designator, else by alignment).
        double dispLe = double.NaN, dispHe = double.NaN;
        PavementMaterial? osmSurface = null;
        if (osm is { Count: > 0 })
        {
            var match = MatchOsm(r, osm, start, heading, length);
            if (match is not null)
            {
                var dir = PlanPoint.FromHeading(heading);
                double min = double.MaxValue, max = double.MinValue;
                double across = 0;
                foreach (var p in match.Points)
                {
                    double s = PlanPoint.Dot(p - start, dir);
                    min = Math.Min(min, s);
                    max = Math.Max(max, s);
                    across += PlanPoint.Dot(p - start, PlanPoint.RightOf(heading));
                }
                across /= match.Points.Length;
                double osmLength = max - min;
                double reference = double.IsNaN(published) ? length : published;
                // OSM centre lines are sometimes incomplete (EGLL 09L: 3 594 of 3 902 m), OurAirports' coordinates
                // sometimes thresholds (SBGR 10L): the ends come from whichever span fits the published length.
                bool coordinatesFitBetter = !double.IsNaN(published) && !double.IsNaN(coordinateSpan)
                                            && Math.Abs(coordinateSpan - published) < Math.Abs(osmLength - published);
                if (coordinatesFitBetter)
                {
                    if (Math.Abs(across) < 30)
                        start += PlanPoint.RightOf(heading) * across;
                }
                else if (osmLength > 0.85 * reference && osmLength < 1.15 * reference)
                {
                    // Re-fit the axis through the OSM points (least squares) for the heading.
                    var (fitStart, fitHeading, fitLength) = FitAxis(match.Points, heading);
                    start = fitStart;
                    heading = fitHeading;
                    length = fitLength;
                }
                else if (Math.Abs(across) < 30)
                {
                    start += PlanPoint.RightOf(heading) * across;
                }
                if (double.IsNaN(width) && !double.IsNaN(match.Width))
                    width = match.Width;
                osmSurface = match.Surface;
                var axisDir = PlanPoint.FromHeading(heading);
                foreach (var seg in match.DisplacedSegments)
                {
                    double s0 = seg.Min(p => PlanPoint.Dot(p - start, axisDir)), s1 = seg.Max(p => PlanPoint.Dot(p - start, axisDir));
                    if (s0 < length * 0.5)
                        dispLe = double.IsNaN(dispLe) ? s1 : Math.Max(dispLe, s1);
                    else
                        dispHe = double.IsNaN(dispHe) ? length - s0 : Math.Max(dispHe, length - s0);
                }
            }
        }
        if (double.IsNaN(width) || width < 5)
            width = DefaultWidth(length);
        // Widths are published in metres and rounded to whole feet in OurAirports (45 m → 148 ft = 45.11 m).
        width = Math.Round(width * 2) / 2;
        if (packageLength is { } forced && forced > 10)
        {
            // An airport package's length is authoritative: resize symmetrically about the centre.
            var axis = PlanPoint.FromHeading(heading);
            start += axis * ((length - forced) * 0.5);
            length = forced;
        }
        return new RunwayGeometry(start, heading, length, width, dispLe, dispHe, osmSurface);
    }

    private static OsmRunway? MatchOsm(RunwayEntry r, IReadOnlyList<OsmRunway> osm, PlanPoint start, double heading, double length)
    {
        string le = AirportDatabaseBuilder.NormaliseIdent(r.Le.Ident), he = AirportDatabaseBuilder.NormaliseIdent(r.He.Ident);
        foreach (var o in osm)
        {
            var parts = o.Ref.Split('/');
            if (parts.Contains(le) && (he.Length == 0 || parts.Contains(he)))
                return o;
        }
        // By alignment: points within 60 m of the axis and parallel within 5°.
        var dir = PlanPoint.FromHeading(heading);
        var right = PlanPoint.RightOf(heading);
        OsmRunway? best = null;
        double bestScore = double.MaxValue;
        foreach (var o in osm)
        {
            if (o.Points.Length < 2)
                continue;
            var (_, h, _) = FitAxis(o.Points, heading);
            double dh = Math.Abs(Math.IEEERemainder(h - heading, Math.PI));
            if (dh > 5 * Math.PI / 180)
                continue;
            double across = o.Points.Average(p => Math.Abs(PlanPoint.Dot(p - start, right)));
            double along = o.Points.Average(p => PlanPoint.Dot(p - start, dir));
            if (across > 60 || along < -0.2 * length || along > 1.2 * length)
                continue;
            if (across < bestScore)
            {
                bestScore = across;
                best = o;
            }
        }
        return best;
    }

    /// <summary>Principal axis of a point set oriented along <paramref name="heading"/>: start (min projection), heading, length.</summary>
    private static (PlanPoint Start, double Heading, double Length) FitAxis(PlanPoint[] points, double heading)
    {
        double me = points.Average(p => p.East), mn = points.Average(p => p.North);
        double see = 0, snn = 0, sen = 0;
        foreach (var p in points)
        {
            double e = p.East - me, n = p.North - mn;
            see += e * e; snn += n * n; sen += e * n;
        }
        // Major axis angle (from east, counter-clockwise) of the covariance ellipse.
        double angle = 0.5 * Math.Atan2(2 * sen, see - snn);
        var dir = new PlanPoint(Math.Cos(angle), Math.Sin(angle));
        if (PlanPoint.Dot(dir, PlanPoint.FromHeading(heading)) < 0)
            dir *= -1;
        var mean = new PlanPoint(me, mn);
        double min = double.MaxValue, max = double.MinValue;
        foreach (var p in points)
        {
            double s = PlanPoint.Dot(p - mean, dir);
            min = Math.Min(min, s);
            max = Math.Max(max, s);
        }
        return (mean + dir * min, Wrap(Math.Atan2(dir.East, dir.North)), max - min);
    }

    /// <summary>True heading of the le direction from the published headings or the designator and magnetic variation, rad.</summary>
    private static double? HeadingOf(RunwayEntry r, AirportEntry airport)
    {
        const double Deg = Math.PI / 180;
        if (!double.IsNaN(r.Le.HeadingDegT))
            return r.Le.HeadingDegT * Deg;
        if (!double.IsNaN(r.He.HeadingDegT))
            return (r.He.HeadingDegT + 180) % 360 * Deg;
        int n = new RunwayEnd(r.Le.Ident).Number;
        if (n == 0)
            return null;
        double variation = double.IsNaN(airport.MagneticVariationDeg) ? 0 : airport.MagneticVariationDeg;
        return ((n * 10 + variation) % 360 + 360) % 360 * Deg;
    }

    private static RunwayLayout MakeRunway(RunwayEntry r, RunwayGeometry g, LocalTangentFrame frame, IGeoid geoid, bool large, bool airline, bool anyIls)
    {
        var material = Material(r.Surface, r.Lighted, g.OsmSurface);
        bool paved = material.IsPaved();
        bool lighted = r.Lighted && !r.Closed;
        double length = g.Length, width = g.Width;
        double dLe = r.Le.DisplacedThresholdFt > 0 ? r.Le.DisplacedThresholdFt * Units.FeetToMeters : double.IsNaN(g.OsmDisplacedLe) ? 0 : g.OsmDisplacedLe;
        double dHe = r.He.DisplacedThresholdFt > 0 ? r.He.DisplacedThresholdFt * Units.FeetToMeters : double.IsNaN(g.OsmDisplacedHe) ? 0 : g.OsmDisplacedHe;
        dLe = dLe < 5 ? 0 : Math.Min(dLe, length * 0.4);
        dHe = dHe < 5 ? 0 : Math.Min(dHe, length * 0.4);

        bool plausiblePrecision = paved && lighted && airline && length >= 1800 && width >= 30;
        bool Precision(RunwayEndEntry e) => paved && lighted && (anyIls ? e.Ils : plausiblePrecision);
        bool precisionLe = Precision(r.Le), precisionHe = Precision(r.He);
        RunwayMarkingClass Marks(bool precision) => !paved ? RunwayMarkingClass.None
            : precision ? RunwayMarkingClass.Precision
            : airline || lighted && length >= 1200 ? RunwayMarkingClass.NonPrecision
            : RunwayMarkingClass.Visual;
        ApproachLightingSystem Als(bool precision) => !precision ? ApproachLightingSystem.None
            : large && length >= 2400 ? ApproachLightingSystem.Alsf2 : ApproachLightingSystem.Malsr;
        bool cat2 = large && length >= 2400 && width <= 61;
        int papiUnits = lighted && paved && length >= 800 ? length >= 1200 ? 4 : 2 : 0;

        string leId = r.Le.Ident.Length > 0 ? r.Le.Ident : RunwayEnd.DesignatorFor(g.Heading);
        string heId = r.He.Ident.Length > 0 ? r.He.Ident : RunwayEnd.DesignatorFor(g.Heading + Math.PI);
        var primary = new RunwayEnd(leId, Als(precisionLe), papiUnits > 0, 3.0, precisionLe && cat2)
        {
            DisplacedThreshold = dLe,
            Markings = Marks(precisionLe),
            PapiUnits = papiUnits,
        };
        var reciprocal = new RunwayEnd(heId, Als(precisionHe), papiUnits > 0, 3.0, precisionHe && cat2)
        {
            DisplacedThreshold = dHe,
            Markings = Marks(precisionHe),
            PapiUnits = papiUnits,
        };

        var startGeo = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Core.Mathematics.Vec3d(g.Start.East, g.Start.North, 0))) with { Height = frame.Origin.Height };
        var endPoint = g.Start + PlanPoint.FromHeading(g.Heading) * length;
        var endGeo = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Core.Mathematics.Vec3d(endPoint.East, endPoint.North, 0)));
        double h0 = double.IsNaN(r.Le.ElevationFt) ? double.NaN : geoid.MslToEllipsoid(startGeo.Latitude, startGeo.Longitude, r.Le.ElevationFt * Units.FeetToMeters);
        double h1 = double.IsNaN(r.He.ElevationFt) ? double.NaN : geoid.MslToEllipsoid(endGeo.Latitude, endGeo.Longitude, r.He.ElevationFt * Units.FeetToMeters);

        var runway = new Runway(leId + "/" + heId, startGeo, g.Heading, length, width);
        return new RunwayLayout(runway, primary, reciprocal)
        {
            Surface = material,
            Lighted = lighted,
            CentrelineLights = lighted && (precisionLe || precisionHe) && cat2,
            ShoulderWidth = !paved ? 0 : large && width >= 44 ? 7.5 : airline && width >= 30 ? 3 : 0,
            BlastPadLength = !paved ? 0 : airline && length >= 1800 ? 60 : 0,
            ConcreteEndLength = material == PavementMaterial.Asphalt && large && length >= 2400 ? 150 : 0,
            Priority = (precisionLe || precisionHe ? 2 : paved ? 1 : 0),
            PrimaryEndHeight = h0,
            ReciprocalEndHeight = h1,
        };
    }

    private static PavementMaterial Material(RunwaySurface s, bool lighted, PavementMaterial? osm) => s switch
    {
        RunwaySurface.Asphalt or RunwaySurface.Other => osm == PavementMaterial.Concrete ? PavementMaterial.Concrete : PavementMaterial.Asphalt,
        RunwaySurface.Concrete => PavementMaterial.Concrete,
        RunwaySurface.Grass => PavementMaterial.Grass,
        RunwaySurface.Gravel => PavementMaterial.Gravel,
        RunwaySurface.Dirt or RunwaySurface.Sand or RunwaySurface.Snow => PavementMaterial.Dirt,
        RunwaySurface.Water => PavementMaterial.Water,
        _ => osm ?? (lighted ? PavementMaterial.Asphalt : PavementMaterial.Grass),
    };

    /// <summary>
    /// Fallback layout when OSM has no taxiways: a parallel taxiway on the side of the aerodrome reference
    /// point (where the terminal usually is) at the Annex 14 Table 3-1 separation for the runway's code,
    /// connectors at the ends and two intermediate ones with holding positions, and an apron beyond the
    /// taxiway mid-runway. Short visual runways get one connector to a small apron.
    /// </summary>
    public static void Synthesize(LocalTangentFrame frame, RunwayLayout r, bool lighted, bool airline, List<TaxiwaySegment> taxiways, List<ApronLayout> aprons)
    {
        double length = r.Runway.Length, h = r.Runway.Heading;
        var threshold = PlanPoint.FromGeodetic(frame, r.Runway.Threshold);
        var along = PlanPoint.FromHeading(h);
        var right = PlanPoint.RightOf(h);
        // The reference point's side of the runway (left when it lies on the centre line).
        double across = PlanPoint.Dot(new PlanPoint(0, 0) - threshold, right);
        var side = across > 30 ? right : right * -1;
        int code = length >= 1800 ? 4 : length >= 1200 ? 3 : length >= 800 ? 2 : 1;
        bool instrument = r.Primary.Markings >= RunwayMarkingClass.NonPrecision;
        double separation = code switch
        {
            4 => instrument ? 182.5 : 115,
            3 => instrument ? 168 : 93,
            2 => instrument ? 87 : 52,
            _ => instrument ? 82.5 : 37.5,
        };
        double width = code switch { 4 => 23, 3 => 15, 2 => 10.5, _ => 7.5 };
        double holding = code >= 3 ? (instrument ? 90 : 75) : 40;
        double shoulder = code == 4 ? 10.5 : code == 3 ? 3 : 0;
        bool lights = lighted;

        if (code <= 2 && !airline)
        {
            // A single stub to a small apron at mid-runway.
            double depth = code == 2 ? 60 : 40, apronLength = code == 2 ? 150 : 80;
            var onRunway = threshold + along * (length * 0.5);
            taxiways.Add(new TaxiwaySegment("A", onRunway, onRunway + side * (separation + 10), width, TaxiwayRole.Connector)
            {
                HoldingPosition = holding, ShoulderWidth = 0, CentrelineLights = false, EdgeLights = lights,
            });
            var origin = onRunway + side * (separation + 10) + along * (apronLength * 0.5);
            aprons.Add(new ApronLayout(origin, Wrap(h + Math.PI), apronLength, depth, 30) { TaxilaneOffset = 15 });
            return;
        }

        taxiways.Add(new TaxiwaySegment("A", threshold + side * separation, threshold + side * separation + along * length, width, TaxiwayRole.Parallel)
        {
            ShoulderWidth = shoulder, CentrelineLights = lights && code == 4, EdgeLights = lights,
        });
        double[] links = [0, length * 0.36, length * 0.64, length];
        for (int i = 0; i < links.Length; i++)
        {
            var onRunway = threshold + along * links[i];
            taxiways.Add(new TaxiwaySegment($"A{i + 1}", onRunway, onRunway + side * separation, width, TaxiwayRole.Connector)
            {
                HoldingPosition = holding, ShoulderWidth = shoulder, CentrelineLights = lights && code == 4, EdgeLights = lights,
            });
        }
        double apronLen = code == 4 ? 600 : 300, apronDepth = code == 4 ? 150 : 100, gap = code == 4 ? 45 : 30;
        // The apron's length axis runs against the runway heading when it lies on the left, so its depth
        // (to the right of that axis) always points away from the runway.
        bool left = across <= 30;
        var mid = threshold + along * (length * 0.5);
        var apronOrigin = left ? mid + along * (apronLen * 0.5) + side * (separation + gap)
                               : mid - along * (apronLen * 0.5) + side * (separation + gap);
        aprons.Add(new ApronLayout(apronOrigin, left ? Wrap(h + Math.PI) : h, apronLen, apronDepth, code == 4 ? 48 : 36));
        foreach (double s in new[] { length * 0.5 - apronLen / 3, length * 0.5 + apronLen / 3 })
        {
            var a = threshold + along * s + side * separation;
            taxiways.Add(new TaxiwaySegment($"L{taxiways.Count}", a, a + side * (gap + 20), width, TaxiwayRole.ApronLink)
            {
                ShoulderWidth = 0, EdgeLights = false, CentrelineLights = lights && code == 4,
            });
        }
    }

    private static double Wrap(double a)
    {
        a %= 2 * Math.PI;
        return a < 0 ? a + 2 * Math.PI : a;
    }
}
