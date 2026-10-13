namespace WingSim.Environment.Celestial;

/// <summary>Season of the year at a place (astronomical, by hemisphere).</summary>
public enum Season
{
    /// <summary>From the vernal equinox of the hemisphere.</summary>
    Spring,

    /// <summary>From the summer solstice of the hemisphere.</summary>
    Summer,

    /// <summary>From the autumnal equinox of the hemisphere.</summary>
    Autumn,

    /// <summary>From the winter solstice of the hemisphere.</summary>
    Winter,
}

/// <summary>Named times of day offered by the time-of-day presets.</summary>
public enum DayTimePreset
{
    /// <summary>Around sunrise.</summary>
    Dawn,

    /// <summary>Mid-morning.</summary>
    Morning,

    /// <summary>Solar noon.</summary>
    Noon,

    /// <summary>Mid-afternoon.</summary>
    Afternoon,

    /// <summary>Around sunset.</summary>
    Dusk,

    /// <summary>Astronomical night.</summary>
    Night,
}

/// <summary>
/// Sun events of one day at one place, found numerically on <see cref="SunPosition"/> (so they agree with the
/// rendered sky to the second): solar noon, sunrise and sunset (upper limb on the horizon with standard
/// refraction: centre at −0.833° geometric, which <see cref="SunPosition"/> returns as ≈ −0.27° apparent) and the
/// times the time-of-day presets map to.
/// </summary>
public sealed class SolarDay
{
    /// <summary>Apparent elevation of the sun's centre at sunrise/sunset: upper limb on the horizon (−16′).</summary>
    public const double SunriseElevation = -0.2667 * Math.PI / 180;

    private SolarDay(DateTime noon, DateTime? sunrise, DateTime? sunset, double noonElevation)
    {
        SolarNoon = noon;
        Sunrise = sunrise;
        Sunset = sunset;
        NoonElevation = noonElevation;
    }

    /// <summary>Highest sun of the day (UTC).</summary>
    public DateTime SolarNoon { get; }

    /// <summary>Sunrise (UTC), null during polar night or midnight sun.</summary>
    public DateTime? Sunrise { get; }

    /// <summary>Sunset (UTC), null during polar night or midnight sun.</summary>
    public DateTime? Sunset { get; }

    /// <summary>Sun elevation at solar noon, rad.</summary>
    public double NoonElevation { get; }

    /// <summary>
    /// The sun events around the local day that contains <paramref name="utc"/> at a place (radians). The local
    /// day is centred on the solar noon nearest to local mean noon.
    /// </summary>
    public static SolarDay Compute(DateTime utc, double latitude, double longitude)
    {
        // Local mean noon of the civil day of `utc` at this longitude.
        double offsetHours = longitude * 12 / Math.PI;
        var localDate = utc.AddHours(offsetHours).Date;
        var meanNoon = DateTime.SpecifyKind(localDate.AddHours(12 - offsetHours), DateTimeKind.Utc);

        // Solar noon: golden-section search for the maximum within ±1 h (equation of time < 17 min).
        double Elevation(DateTime t) => SunPosition.Compute(t, latitude, longitude).Elevation;
        DateTime lo = meanNoon.AddHours(-1), hi = meanNoon.AddHours(1);
        for (int i = 0; i < 40; i++)
        {
            var m1 = lo.AddTicks((hi - lo).Ticks / 3);
            var m2 = hi.AddTicks(-(hi - lo).Ticks / 3);
            if (Elevation(m1) < Elevation(m2)) lo = m1; else hi = m2;
        }
        var noon = lo.AddTicks((hi - lo).Ticks / 2);
        double noonElevation = Elevation(noon);
        var midnightBefore = noon.AddHours(-12);
        bool crosses = noonElevation > SunriseElevation && Elevation(midnightBefore) < SunriseElevation;
        DateTime? sunrise = crosses ? Crossing(midnightBefore, noon, SunriseElevation, latitude, longitude) : null;
        DateTime? sunset = crosses ? Crossing(noon.AddHours(12), noon, SunriseElevation, latitude, longitude) : null;
        return new SolarDay(noon, sunrise, sunset, noonElevation);
    }

    /// <summary>Time between <paramref name="below"/> (sun lower) and <paramref name="above"/> when the sun is at <paramref name="elevation"/>.</summary>
    private static DateTime Crossing(DateTime below, DateTime above, double elevation, double latitude, double longitude)
    {
        for (int i = 0; i < 40; i++)
        {
            var mid = below.AddTicks((above - below).Ticks / 2);
            if (SunPosition.Compute(mid, latitude, longitude).Elevation < elevation) below = mid; else above = mid;
        }
        return below.AddTicks((above - below).Ticks / 2);
    }

    /// <summary>
    /// UTC time of a preset on this day. Dawn is 20 min before sunrise (civil twilight colours), dusk 15 min
    /// after sunset, morning and afternoon 3 h from sunrise/sunset, night 3 h after sunset. Without a sunrise
    /// (polar day or night) the presets fall back to fixed offsets from solar noon.
    /// </summary>
    public DateTime TimeOf(DayTimePreset preset)
    {
        if (Sunrise is { } rise && Sunset is { } set)
        {
            return preset switch
            {
                DayTimePreset.Dawn => rise.AddMinutes(-20),
                DayTimePreset.Morning => rise.AddHours(3),
                DayTimePreset.Noon => SolarNoon,
                DayTimePreset.Afternoon => set.AddHours(-3),
                DayTimePreset.Dusk => set.AddMinutes(15),
                _ => set.AddHours(3),
            };
        }
        return preset switch
        {
            DayTimePreset.Dawn => SolarNoon.AddHours(-6),
            DayTimePreset.Morning => SolarNoon.AddHours(-3),
            DayTimePreset.Noon => SolarNoon,
            DayTimePreset.Afternoon => SolarNoon.AddHours(3),
            DayTimePreset.Dusk => SolarNoon.AddHours(6),
            _ => SolarNoon.AddHours(11),
        };
    }

    /// <summary>Astronomical season for a date and latitude (equinoxes and solstices on the 20th/21st).</summary>
    public static Season SeasonOf(DateTime date, double latitude)
    {
        int day = date.DayOfYear;
        // Northern-hemisphere seasons from the approximate equinox/solstice days (Mar 20, Jun 21, Sep 22, Dec 21).
        var north = day < 79 || day >= 355 ? Season.Winter
            : day < 172 ? Season.Spring
            : day < 265 ? Season.Summer
            : Season.Autumn;
        if (latitude >= 0)
            return north;
        return north switch
        {
            Season.Winter => Season.Summer,
            Season.Spring => Season.Autumn,
            Season.Summer => Season.Winter,
            _ => Season.Spring,
        };
    }
}
