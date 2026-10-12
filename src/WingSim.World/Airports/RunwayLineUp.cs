namespace WingSim.World.Airports;

/// <summary>
/// Where an aircraft lines up for a full-length take-off. The take-off run available (TORA) starts at the runway
/// end: the pavement before a displaced threshold is available for take-off (Annex 14 Attachment A 3; the arrows
/// mark it), so the line-up is there, not at the threshold. An aircraft entering from a taxiway at the end cannot
/// put its tail on the end: it turns 90° onto the centre line, and the runway it uses up doing so is the line-up
/// allowance (ICAO Doc 9157 Part 1, "line-up distance"). Modelled geometrically: the entry taxiway's centre line lies
/// <see cref="EntryHalfWidth"/> inside the end, the nose gear turns onto the centre line on a radius of
/// wheelbase / sin(<see cref="SteeringAngle"/>), and the aircraft stops straight with the nose gear where the turn
/// ends. For the 737 (wheelbase 15.7 m) that is the nose gear 32 m and the main gear 16 m from the end.
/// </summary>
public static class RunwayLineUp
{
    /// <summary>Half width of the entry taxiway at the runway end, m (code E: 23 m wide).</summary>
    public const double EntryHalfWidth = 11.5;

    /// <summary>Nose-wheel steering angle of a line-up turn, rad (50°: well inside the 737's 78° limit).</summary>
    public const double SteeringAngle = 50 * Math.PI / 180;

    /// <summary>Distance from the start of the take-off run to the nose gear once lined up, m.</summary>
    public static double NoseGearDistance(double wheelbase) => EntryHalfWidth + Math.Max(wheelbase, 0) / Math.Sin(SteeringAngle);

    /// <summary>Distance from the start of the take-off run to the main gear once lined up, m.</summary>
    public static double MainGearDistance(double wheelbase) => NoseGearDistance(wheelbase) - Math.Max(wheelbase, 0);

    /// <summary>
    /// The start of the take-off run of a runway direction (its end, displaced threshold or not) on the plan, and the
    /// take-off direction.
    /// </summary>
    public static (PlanPoint Start, PlanPoint Direction) TakeoffRunStart(AirportLayout layout, RunwayLayout runway, bool reciprocal)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(runway);
        var start = layout.ThresholdOf(runway);
        var dir = PlanPoint.FromHeading(runway.Runway.Heading);
        return reciprocal ? (start + dir * runway.Runway.Length, dir * -1) : (start, dir);
    }

    /// <summary>
    /// Plan position of an aircraft's reference point (its CG) lined up on a runway direction, for an aircraft with the
    /// given wheelbase whose nose gear is <paramref name="noseGearAheadOfCg"/> metres ahead of the CG.
    /// </summary>
    public static PlanPoint Position(AirportLayout layout, RunwayLayout runway, bool reciprocal, double wheelbase, double noseGearAheadOfCg)
    {
        var (start, dir) = TakeoffRunStart(layout, runway, reciprocal);
        return start + dir * (NoseGearDistance(wheelbase) - noseGearAheadOfCg);
    }
}
