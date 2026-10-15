namespace WingSim.World.Airports;

/// <summary>
/// The runway in use for a surface wind, as a tower picks it (ICAO Doc 4444 §7.2, Annex 14 Attachment A): take off and land
/// into the wind. Above <see cref="CalmWindKt"/> the departure end with the largest headwind component wins (a longer runway
/// breaks a near tie); in lighter wind the aerodrome's preferential runway (the catalog's first departure end, the main
/// runway) stays in use, as the "calm wind runway" of most aerodromes. Ends that take no departures (one-way runways)
/// are never chosen.
/// </summary>
public static class RunwayInUse
{
    /// <summary>Wind below which the preferential runway is kept, kt (5 kt: the usual tailwind limit of a preferential runway).</summary>
    public const double CalmWindKt = 5;

    /// <summary>Headwind components closer than this are a tie, broken by the longer runway, kt.</summary>
    public const double TieKt = 2;

    /// <summary>The departure end in use for a wind (degrees true, from; kt), or null without runways.</summary>
    public static RunwayEndInfo? ForDeparture(IReadOnlyList<RunwayEndInfo> runways, double windFromDeg, double windKt)
    {
        ArgumentNullException.ThrowIfNull(runways);
        RunwayEndInfo? preferred = null, best = null;
        double bestHead = double.NegativeInfinity;
        for (int i = 0; i < runways.Count; i++)
        {
            var end = runways[i];
            if (!end.Departures)
                continue;
            preferred ??= end;
            double head = windKt * Math.Cos((windFromDeg - end.HeadingDeg) * Math.PI / 180);
            if (best is null || head > bestHead + TieKt || (head > bestHead - TieKt && end.Length > best.Length))
            {
                best = end;
                bestHead = head;
            }
        }
        if (preferred is null)
            return runways.Count > 0 ? runways[0] : null;
        return windKt < CalmWindKt ? preferred : best;
    }
}
