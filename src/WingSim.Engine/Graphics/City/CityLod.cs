using WingSim.Engine.Settings;

namespace WingSim.Engine.Graphics.City;

/// <summary>
/// Distances of the city's levels of detail at the reference view (1600 × 900, 55° vertical field of view; other views
/// scale them by the pixel angle so a building keeps its size on screen at the switch), and whether buildings cast
/// sun shadows. Each level fades into the next over <see cref="FadeBand"/> of its range (dithered, resolved by TAA).
/// </summary>
public readonly record struct CityLodRanges(double Near, double Mid, double Far, bool Shadows)
{
    /// <summary>Relative width of the dithered cross-fade between two levels.</summary>
    public const double FadeBand = 0.15;

    /// <summary>Pixel angle of the reference view, rad.</summary>
    public static readonly double ReferencePixelAngle = Math.Atan(2 * Math.Tan(27.5 * Math.PI / 180) / 900);

    /// <summary>
    /// The ranges of a detail setting. A house (10 m) is ≈ 9 px at 1.5 km and ≈ 3 px at 5 km on the reference view: the
    /// full model (roof shapes, holes) is kept while it is several pixels wide, the simplified prism while it is a few,
    /// and the merged blocks while blocks of 50 m are.
    /// </summary>
    public static CityLodRanges For(CityDetail detail) => detail switch
    {
        CityDetail.Off => new CityLodRanges(0, 0, 0, false),
        CityDetail.Low => new CityLodRanges(700, 2_500, 8_000, false),
        CityDetail.Medium => new CityLodRanges(1_000, 3_500, 12_000, false),
        CityDetail.Ultra => new CityLodRanges(2_500, 7_000, 25_000, true),
        _ => new CityLodRanges(1_500, 5_000, 16_000, true),
    };

    /// <summary>The ranges for a view whose pixels subtend <paramref name="pixelAngle"/> (narrower pixels see detail farther).</summary>
    public CityLodRanges Scaled(double pixelAngle)
    {
        double k = Math.Clamp(ReferencePixelAngle / Math.Max(pixelAngle, 1e-6), 0.5, 4);
        return this with { Near = Near * k, Mid = Mid * k, Far = Far * k };
    }

    /// <summary>
    /// Which levels draw a cell whose view distances span [<paramref name="minDistance"/>, <paramref name="maxDistance"/>]:
    /// bit 0 near, 1 mid, 2 far (two neighbours inside a fade band).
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
        if (maxDistance > Mid && minDistance < Far)
            mask |= 4;
        return mask;
    }

    /// <summary>Fade-in and fade-out bands of a level (view depth, m): City.fx LodBand.</summary>
    public (float InStart, float InEnd, float OutStart, float OutEnd) Band(int level) => level switch
    {
        0 => (-2, -1, (float)Near, (float)(Near * (1 + FadeBand))),
        1 => ((float)Near, (float)(Near * (1 + FadeBand)), (float)Mid, (float)(Mid * (1 + FadeBand))),
        _ => ((float)Mid, (float)(Mid * (1 + FadeBand)), (float)(Far * (1 - FadeBand)), (float)Far),
    };
}
