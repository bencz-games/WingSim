using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Field;
using WingSim.Simulation.Weather;

namespace WingSim.Simulation.Performance;

/// <summary>Where the weather of a take-off plan comes from.</summary>
public enum TakeoffWeatherSource
{
    /// <summary>The weather set by hand (a preset or the editor).</summary>
    Manual,

    /// <summary>Real weather: the aerodrome's METAR, decoded.</summary>
    Metar,

    /// <summary>Real weather: the global model's 4D field at the runway (research 14 B1), corrected by the METARs around it.</summary>
    Field,

    /// <summary>Real weather is on but no report has arrived yet: the manual weather stands in.</summary>
    MetarPending,
}

/// <summary>
/// The weather a take-off is planned with, as a crew takes it from the ATIS or the METAR into the EFB: OAT, QNH, the
/// surface wind and the runway condition at the departure runway, and where they came from.
/// </summary>
/// <param name="Source">Where the values come from.</param>
/// <param name="OatC">Outside air temperature at the runway, °C.</param>
/// <param name="QnhHpa">QNH, hPa.</param>
/// <param name="WindFromDeg">Surface wind direction (from, degrees true).</param>
/// <param name="WindKt">Mean surface wind speed, kt (gusts are not credited).</param>
/// <param name="Rwycc">Runway condition code: 6 dry, 5 wet, ≤ 4 contaminated.</param>
/// <param name="Report">The report behind the values: the METAR as received, the field's model and cycle, or null (manual).</param>
public readonly record struct TakeoffWeather(TakeoffWeatherSource Source, double OatC, double QnhHpa, double WindFromDeg, double WindKt, int Rwycc,
    string? Report = null)
{
    /// <summary>The values of a weather scenario (manual weather, or a decoded METAR).</summary>
    public static TakeoffWeather FromScenario(WeatherScenario scenario, TakeoffWeatherSource source)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        return new TakeoffWeather(source, scenario.SurfaceTemperatureC, scenario.QnhHpa, scenario.SurfaceWind.FromDirectionDeg,
            Math.Max(0, scenario.SurfaceWind.SpeedKt), scenario.BuildRunwayReport().Touchdown.Rwycc, scenario.ReportedMetar);
    }

    /// <summary>
    /// The 4D field's surface weather at a runway threshold, sampled the way the aircraft will sample it
    /// (<see cref="FieldColumnCache"/>): the temperature 2 m and the wind 10 m above the runway, the QNH a station there
    /// would report. The runway condition is the scenario's (the nearest METAR's), which the field does not carry.
    /// </summary>
    /// <param name="field">The field in force.</param>
    /// <param name="threshold">The runway threshold (height = its elevation above MSL, m).</param>
    /// <param name="simTime">Simulation time of the plan, s (the field's epoch is its time origin).</param>
    /// <param name="rwycc">Runway condition code.</param>
    public static TakeoffWeather FromField(WeatherFieldState field, GeodeticPosition threshold, double simTime, int rwycc)
    {
        ArgumentNullException.ThrowIfNull(field);
        var cache = new FieldColumnCache();
        double elevation = threshold.Height;
        var air = cache.Sample(field, threshold.Latitude, threshold.Longitude, elevation + 2, 2, simTime);
        var wind = cache.Sample(field, threshold.Latitude, threshold.Longitude, elevation + 10, 10, simTime).WindNed;
        double qnh = cache.LocalQnh(threshold.Latitude, threshold.Longitude, elevation, simTime);
        double speed = Math.Sqrt(wind.X * wind.X + wind.Y * wind.Y);
        double from = speed > 1e-6 ? (Math.Atan2(-wind.Y, -wind.X) * MathUtil.RadToDeg + 360) % 360 : 0;
        var f = field.Field;
        string report = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{f.Source.ToString().ToUpperInvariant()} {f.Cycle:yyyy-MM-dd HH}Z +{field.AgeHours(simTime):0.0} h, {field.Analysis.Stations.Count} METARs analysed");
        return new TakeoffWeather(TakeoffWeatherSource.Field, air.Air.Temperature - Units.CelsiusToKelvinOffset, qnh / Units.HectopascalToPascal,
            from, speed / Units.KnotsToMps, rwycc, report);
    }

    /// <summary>
    /// The weather in force for a take-off from <paramref name="threshold"/>. Real weather (the set-up's switch, or a
    /// director already on live weather) off: the weather the director is set to (<see cref="WeatherDirector.Target"/>),
    /// else the set-up's. On: the field when the director has one, else the latest METAR it applied, else the set-up's
    /// weather as a stand-in (<see cref="TakeoffWeatherSource.MetarPending"/>).
    /// </summary>
    /// <param name="setup">The set-up's weather (the menus' scenario; its <see cref="WeatherScenario.RealWeather"/> selects real weather).</param>
    /// <param name="director">The director of the world the take-off is from, or null (another airport is still loading).</param>
    /// <param name="threshold">The runway threshold.</param>
    /// <param name="simTime">Simulation time, s.</param>
    public static TakeoffWeather Resolve(WeatherScenario setup, WeatherDirector? director, GeodeticPosition threshold, double simTime)
    {
        ArgumentNullException.ThrowIfNull(setup);
        if (!setup.RealWeather && director?.Target.RealWeather != true)
            return FromScenario(director?.Target ?? setup, TakeoffWeatherSource.Manual);
        if (director is null)
            return FromScenario(setup, TakeoffWeatherSource.MetarPending);
        var target = director.Target;
        bool metar = target.RealWeather && director.LastRealWeather is { Origin: not Environment.Weather.RealWeather.RealWeatherOrigin.Fallback };
        int rwycc = (metar ? target : setup).BuildRunwayReport().Touchdown.Rwycc;
        if (director.Field is { } field)
            return FromField(field, threshold, simTime, rwycc);
        return metar ? FromScenario(target, TakeoffWeatherSource.Metar) : FromScenario(setup, TakeoffWeatherSource.MetarPending);
    }

    /// <summary>Headwind component on a runway of true heading <paramref name="runwayHeadingDeg"/>, kt (negative: tailwind).</summary>
    public double HeadwindKt(double runwayHeadingDeg) => WindKt * Math.Cos((WindFromDeg - runwayHeadingDeg) * MathUtil.DegToRad);

    /// <summary>Crosswind component, kt (positive: from the right).</summary>
    public double CrosswindKt(double runwayHeadingDeg) => WindKt * Math.Sin((WindFromDeg - runwayHeadingDeg) * MathUtil.DegToRad);

    /// <summary>Field pressure altitude, ft, of an aerodrome at <paramref name="elevationFt"/> under this QNH.</summary>
    public double PressureAltitudeFt(double elevationFt) => TakeoffPlanning.PressureAltitudeFt(elevationFt, QnhHpa);
}

/// <summary>
/// Caches <see cref="TakeoffWeather.Resolve"/> for callers that ask every frame (the menus): it is evaluated again only
/// when its inputs change (the set-up's scenario, the director, its target or field, the runway, and every 60 s of
/// simulation time for the field's own evolution). Allocation-free when nothing changed.
/// </summary>
public sealed class TakeoffWeatherTracker
{
    private WeatherScenario? _setup;
    private WeatherDirector? _director;
    private WeatherScenario? _target;
    private WeatherFieldState? _field;
    private object? _lastReal;
    private GeodeticPosition _threshold;
    private long _minute = long.MinValue;
    private TakeoffWeather _value;

    /// <summary>The take-off weather for these inputs (see <see cref="TakeoffWeather.Resolve"/>).</summary>
    public TakeoffWeather Current(WeatherScenario setup, WeatherDirector? director, GeodeticPosition threshold, double simTime)
    {
        ArgumentNullException.ThrowIfNull(setup);
        long minute = director?.Field is null ? 0 : (long)Math.Floor(simTime / 60);
        if (ReferenceEquals(setup, _setup) && ReferenceEquals(director, _director) && ReferenceEquals(director?.Target, _target)
            && ReferenceEquals(director?.Field, _field) && ReferenceEquals(director?.LastRealWeather, _lastReal)
            && threshold.Latitude == _threshold.Latitude && threshold.Longitude == _threshold.Longitude && threshold.Height == _threshold.Height
            && minute == _minute)
            return _value;
        _setup = setup;
        _director = director;
        _target = director?.Target;
        _field = director?.Field;
        _lastReal = director?.LastRealWeather;
        _threshold = threshold;
        _minute = minute;
        _value = TakeoffWeather.Resolve(setup, director, threshold, simTime);
        return _value;
    }
}
