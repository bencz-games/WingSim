namespace WingSim.World.Airports;

/// <summary>
/// Kinds of paved surface, in drawing order: a later kind lies on top of an earlier one where they
/// overlap (a taxiway over the runway shoulder, the runway over the end of a connector).
/// </summary>
public enum PavementKind
{
    /// <summary>Paved runway shoulder: protects engines from debris, lighter and unmarked.</summary>
    RunwayShoulder,
    /// <summary>Paved taxiway shoulder.</summary>
    TaxiwayShoulder,
    /// <summary>Blast pad before a runway end: not for normal use, yellow chevrons.</summary>
    BlastPad,
    /// <summary>Concrete apron with stands.</summary>
    Apron,
    /// <summary>Taxiway (yellow centre line, holding positions).</summary>
    Taxiway,
    /// <summary>Runway (ICAO Annex 14 markings).</summary>
    Runway,
    /// <summary>
    /// Unmarked paved area: OSM apron polygons and taxiway fillets (only in <see cref="PavementGeometry"/>,
    /// never an element; its value is the shader's kind id, not a drawing order).
    /// </summary>
    Plain,
}

/// <summary>
/// One straight paved strip of the airport: a rectangle along an axis through <see cref="Origin"/> at
/// <see cref="Heading"/>, from <see cref="Start"/> to <see cref="End"/> metres along the axis and
/// <see cref="HalfWidth"/> either side. The local (along, across) coordinates are what the renderer
/// paints markings with, so they are measured from the owner's natural origin (a runway's primary
/// threshold, a taxiway's start point): a runway shoulder shares the runway's coordinates.
/// </summary>
/// <param name="Kind">Surface kind.</param>
/// <param name="Origin">Axis origin on the plan.</param>
/// <param name="Heading">True heading of the axis, rad.</param>
/// <param name="Start">Start of the strip along the axis, m (may be negative: blast pads).</param>
/// <param name="End">End of the strip along the axis, m.</param>
/// <param name="HalfWidth">Half width, m.</param>
/// <param name="Owner">Index of the owning runway, taxiway or apron in its <see cref="AirportLayout"/> list.</param>
/// <param name="Offset">Across-axis position of the strip's centre line, m (shoulders lie beside their runway or taxiway,
/// not under it: overlapping layers would be shaded twice).</param>
public readonly record struct PavementElement(PavementKind Kind, PlanPoint Origin, double Heading, double Start, double End, double HalfWidth, int Owner, double Offset = 0)
{
    /// <summary>Along/across (right positive) coordinates of a plan point in this element's axes.</summary>
    public (double Along, double Across) ToLocal(PlanPoint p)
    {
        var d = p - Origin;
        return (PlanPoint.Dot(d, PlanPoint.FromHeading(Heading)), PlanPoint.Dot(d, PlanPoint.RightOf(Heading)));
    }

    /// <summary>Plan point at (along, across) in this element's axes.</summary>
    public PlanPoint ToPlan(double along, double across) =>
        Origin + PlanPoint.FromHeading(Heading) * along + PlanPoint.RightOf(Heading) * across;

    /// <summary>True when the plan point lies on the strip, grown by <paramref name="margin"/> metres on every side.</summary>
    public bool Contains(PlanPoint p, double margin = 0)
    {
        var (along, across) = ToLocal(p);
        return along >= Start - margin && along <= End + margin && Math.Abs(across - Offset) <= HalfWidth + margin;
    }

    public double Length => End - Start;

    /// <summary>Distance of the strip's outer edge from the axis, m.</summary>
    public double OuterHalfWidth => Math.Abs(Offset) + HalfWidth;

    /// <summary>Plan point on the strip's own centre line at <paramref name="along"/>.</summary>
    public PlanPoint CentreAt(double along) => ToPlan(along, Offset);
}
