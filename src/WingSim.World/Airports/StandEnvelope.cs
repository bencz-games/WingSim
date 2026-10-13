using WingSim.World.Airports.Geometry;

namespace WingSim.World.Airports;

/// <summary>
/// The ground an aircraft parked on a stand takes up, with the stand clearance around it (ICAO Annex 14 3.13.6: 3 m for
/// code letters A/B, 4.5 m for C, 7.5 m for D, E and F, between an aircraft on a stand and any object or other aircraft):
/// a rectangle from <see cref="Clearance"/> ahead of the nose-wheel stop point back over the aircraft's length, its
/// wingspan wide, plus the clearance either side. Objects (light masts) stay out of it, and the pavement must cover it.
/// <para>
/// OSM does not say which aircraft a stand takes. The size comes from the stand's lead-in line: a stand's lead-in runs
/// from its taxilane to the stop point, roughly the aircraft's length plus the taxilane clearance, so the wingspan is
/// taken as the lead-in length less 10 m, between a code C narrow-body (36 m) and code F (80 m); stands mapped as a
/// point get a code C envelope. Airliners are about as long as they are wide, so the length equals the span.
/// </para>
/// </summary>
/// <param name="Ref">The stand's reference.</param>
/// <param name="Stop">Nose-wheel stop point on the plan.</param>
/// <param name="Heading">True heading the aircraft parks on (towards the stop point), rad.</param>
/// <param name="Wingspan">Design wingspan (and length) of the stand, m.</param>
public sealed record StandEnvelope(string Ref, PlanPoint Stop, double Heading, double Wingspan)
{
    /// <summary>Wingspan limits of the code letters C and F, m.</summary>
    public const double CodeC = 36, CodeF = 80;

    /// <summary>How much of a lead-in line is not aircraft (the taxilane side clearance), m.</summary>
    public const double LeadInMargin = 10;

    /// <summary>Distance of the stop point (nose wheel) behind the nose, m.</summary>
    public const double NoseAhead = 3;

    /// <summary>Annex 14 3.13.6 clearance for the stand's code letter, m.</summary>
    public double Clearance => Wingspan <= CodeC ? 4.5 : 7.5;

    /// <summary>Half the envelope's width, m.</summary>
    public double HalfWidth => Wingspan * 0.5 + Clearance;

    /// <summary>The envelope's extent along the parking heading from the stop point: ahead (+), behind (−), m.</summary>
    public (double Ahead, double Behind) Extent => (NoseAhead + Clearance, Wingspan - NoseAhead + Clearance);

    /// <summary>The envelope as a counter-clockwise rectangle on the plan.</summary>
    public PlanPoint[] Polygon
    {
        get
        {
            var fwd = PlanPoint.FromHeading(Heading);
            var right = PlanPoint.RightOf(Heading);
            var (ahead, behind) = Extent;
            var front = Stop + fwd * ahead;
            var back = Stop - fwd * behind;
            return [back - right * HalfWidth, back + right * HalfWidth, front + right * HalfWidth, front - right * HalfWidth];
        }
    }

    /// <summary>Whether a plan point lies in the envelope grown by <paramref name="margin"/> metres.</summary>
    public bool Contains(PlanPoint p, double margin = 0)
    {
        var d = p - Stop;
        double along = PlanPoint.Dot(d, PlanPoint.FromHeading(Heading));
        double across = PlanPoint.Dot(d, PlanPoint.RightOf(Heading));
        var (ahead, behind) = Extent;
        return along <= ahead + margin && along >= -behind - margin && Math.Abs(across) <= HalfWidth + margin;
    }

    /// <summary>
    /// The envelopes of an airport's stands: OSM parking positions with their lead-in lines (sized from them), and
    /// parking positions mapped as points (code C). Gates (passenger doors) are not stands of their own.
    /// </summary>
    public static List<StandEnvelope> Of(AirportFeatures features)
    {
        ArgumentNullException.ThrowIfNull(features);
        var leadIns = features.Taxiways.Where(t => t.Kind == TaxiwayPathKind.LeadIn && t.Points.Length >= 2).ToList();
        var list = new List<StandEnvelope>();
        foreach (var s in features.Stands)
        {
            if (s.Kind != StandKind.ParkingPosition)
                continue;
            double length = 0;
            foreach (var l in leadIns)
            {
                if (PlanPoint.Distance(l.Points[0], s.Position) < 0.5 || PlanPoint.Distance(l.Points[^1], s.Position) < 0.5)
                    length = Math.Max(length, AirportFurniture.Length(l.Points));
            }
            double span = length > 0 ? Math.Clamp(length - LeadInMargin, CodeC, CodeF) : CodeC;
            list.Add(new StandEnvelope(s.Ref, s.Position, s.Heading, span));
        }
        return list;
    }
}
