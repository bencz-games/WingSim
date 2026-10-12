using WingSim.Engine.Settings;

namespace WingSim.Engine.Graphics.City;

/// <summary>
/// Distances of the city's levels of detail at the reference view (1600 × 900, 55° vertical field of view; other views
/// scale them by the pixel angle so a building keeps its size on screen at the switch), whether buildings cast sun
/// shadows, and the triangle budget of a frame. Each level fades into the next over <see cref="FadeBand"/> of its range
/// (dithered, resolved by TAA). Levels: 0 near, 1 mid, 2 far blocks (merged low-rise, to <see cref="FarBlocks"/>),
/// 3 skyline (towers, large buildings, landmarks, long bridges, to <see cref="Far"/>).
/// </summary>
public readonly record struct CityLodRanges(double Near, double Mid, double FarBlocks, double Far, bool Shadows, int TriangleBudget)
{
    /// <summary>Relative width of the dithered cross-fade between two levels.</summary>
    public const double FadeBand = 0.15;

    /// <summary>Pixel angle of the reference view, rad.</summary>
    public static readonly double ReferencePixelAngle = Math.Atan(2 * Math.Tan(27.5 * Math.PI / 180) / 900);

    /// <summary>
    /// The ranges of a detail setting. A house (10 m) is ≈ 11 px at 1.2 km and ≈ 3 px at 4 km on the reference view: the
    /// full model (roof shapes, holes) is kept while it is several pixels wide, the simplified prism while it is a few;
    /// a 15 m merged block is under two pixels tall beyond ~7 km, where only the skyline remains. The triangle budget
    /// (the three passes draw the same set) keeps the city near 1 ms of GPU on a GTX 1050 Ti at High; past it the
    /// ranges shrink (<see cref="Degraded"/>).
    /// </summary>
    public static CityLodRanges For(CityDetail detail) => detail switch
    {
        CityDetail.Off => new CityLodRanges(0, 0, 0, 0, false, 0),
        CityDetail.Low => new CityLodRanges(600, 2_000, 4_000, 7_000, false, 250_000),
        CityDetail.Medium => new CityLodRanges(900, 3_000, 5_000, 11_000, false, 400_000),
        CityDetail.Ultra => new CityLodRanges(2_000, 6_000, 9_000, 22_000, true, 1_500_000),
        _ => new CityLodRanges(1_200, 4_000, 6_500, 15_000, true, 450_000),
    };

    /// <summary>The ranges for a view whose pixels subtend <paramref name="pixelAngle"/> (narrower pixels see detail farther).</summary>
    public CityLodRanges Scaled(double pixelAngle)
    {
        double k = Math.Clamp(ReferencePixelAngle / Math.Max(pixelAngle, 1e-6), 0.5, 4);
        return this with { Near = Near * k, Mid = Mid * k, FarBlocks = FarBlocks * k, Far = Far * k };
    }

    /// <summary>The ranges shrunk by <paramref name="factor"/> (≤ 1) when the triangle budget is exceeded; the skyline keeps its reach.</summary>
    public CityLodRanges Degraded(double factor)
    {
        double k = Math.Clamp(factor, 0.25, 1);
        return this with { Near = Near * k, Mid = Mid * k, FarBlocks = Math.Max(FarBlocks * k, Mid * k * (1 + FadeBand)) };
    }

    /// <summary>
    /// Which levels draw a cell whose view distances span [<paramref name="minDistance"/>, <paramref name="maxDistance"/>]:
    /// bit 0 near, 1 mid, 2 far blocks, 3 skyline (neighbours overlap inside a fade band).
    /// </summary>
    public int Levels(double minDistance, double maxDistance)
    {
        if (Far <= 0)
            return 0;
        int mask = 0;
        if (minDistance < Near * (1 + FadeBand))
            mask |= 1;
        if (maxDistance > Near && minDistance < Mid * (1 + FadeBand))
            mask |= 2;
        if (maxDistance > Mid && minDistance < FarBlocks * (1 + FadeBand))
            mask |= 4;
        if (maxDistance > Mid && minDistance < Far)
            mask |= 8;
        return mask;
    }

    /// <summary>Fade-in and fade-out bands of a level (view depth, m): City.fx LodBand.</summary>
    public (float InStart, float InEnd, float OutStart, float OutEnd) Band(int level) => level switch
    {
        0 => (-2, -1, (float)Near, (float)(Near * (1 + FadeBand))),
        1 => ((float)Near, (float)(Near * (1 + FadeBand)), (float)Mid, (float)(Mid * (1 + FadeBand))),
        2 => ((float)Mid, (float)(Mid * (1 + FadeBand)), (float)FarBlocks, (float)(FarBlocks * (1 + FadeBand))),
        _ => ((float)Mid, (float)(Mid * (1 + FadeBand)), (float)(Far * (1 - FadeBand)), (float)Far),
    };
}
