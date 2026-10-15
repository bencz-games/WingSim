using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather.Metar;

namespace WingSim.Environment.Weather.RealWeather;

/// <summary>A decoded observation at a known station.</summary>
/// <param name="Station">ICAO identifier.</param>
/// <param name="LatitudeDeg">Station latitude, °.</param>
/// <param name="LongitudeDeg">Station longitude, °.</param>
/// <param name="ElevationM">Station elevation, m MSL.</param>
/// <param name="Metar">The decoded report.</param>
/// <param name="RawTaf">The current TAF as received, or null.</param>
public sealed record StationObservation(string Station, double LatitudeDeg, double LongitudeDeg, double ElevationM, MetarReport Metar,
    string? RawTaf = null);

/// <summary>Where a real-weather result came from.</summary>
public enum RealWeatherOrigin
{
    /// <summary>Fetched just now.</summary>
    Live = 0,

    /// <summary>From the local cache (fresh enough, or the network failed).</summary>
    Cache,

    /// <summary>No data at all: the fallback scenario.</summary>
    Fallback,
}

/// <summary>The real weather around a position.</summary>
/// <param name="Scenario">Scenario interpolated to the position (the fallback when nothing was available).</param>
/// <param name="Stations">Observations used, nearest first.</param>
/// <param name="Origin">Live, cache or fallback.</param>
/// <param name="Attribution">Credits to display (data sources and licences).</param>
/// <param name="Message">Diagnostic (e.g. why the network failed), or null.</param>
public sealed record RealWeatherResult(WeatherScenario Scenario, IReadOnlyList<StationObservation> Stations, RealWeatherOrigin Origin,
    string Attribution, string? Message = null);

/// <summary>
/// Live weather around a position (the area form of <see cref="Weather.IRealWeatherSource"/>, which the menus use for
/// one aerodrome): every station nearby, interpolated to the point. Implementations do their own I/O (the
/// environment layer never touches the network), are asynchronous and cached, and safe offline: when nothing can be
/// fetched they return the caller's <c>fallback</c> scenario with <see cref="RealWeatherOrigin.Fallback"/> rather than throw.
/// </summary>
public interface IAreaWeatherSource
{
    /// <summary>The weather at <paramref name="position"/> for <paramref name="utc"/>.</summary>
    Task<RealWeatherResult> FetchAreaAsync(GeodeticPosition position, DateTime utc, WeatherScenario fallback, CancellationToken cancellationToken = default);
}

/// <summary>
/// Every station observation in a region (the METAR analysis of the weather field, research 14 B1 §3.3), with the TAF of
/// the station nearest the region's centre. Implementations do their own I/O, cached, and return an empty list rather
/// than throw when nothing can be fetched.
/// </summary>
public interface IStationSource
{
    /// <summary>The latest report of every station inside the box.</summary>
    Task<IReadOnlyList<StationObservation>> FetchStationsAsync(double southDeg, double northDeg, double westDeg, double eastDeg,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Spatial interpolation of station observations to a point (doc 03 §8.3): continuous quantities by
/// inverse-distance weighting (Shepard, w = 1/d², within <see cref="Radius"/>; the nearest station dominates
/// inside a few kilometres), wind as vectors, visibility in log space; clouds, present weather and runway
/// state from the nearest station (they describe that aerodrome; blending discrete reports is meaningless).
/// Pressure is blended as QNH, which is already reduced to sea level.
/// </summary>
public static class StationInterpolation
{
    /// <summary>Stations farther than this do not contribute, m.</summary>
    public const double Radius = 150_000;

    /// <summary>Distance floor of the weights, m (a station on the field is not infinitely weighted).</summary>
    public const double DistanceFloor = 2_000;

    /// <summary>Great-circle distance (haversine on the mean Earth radius), m.</summary>
    public static double Distance(double lat1Deg, double lon1Deg, double lat2Deg, double lon2Deg)
    {
        const double R = 6_371_008.8;
        double p1 = lat1Deg * MathUtil.DegToRad, p2 = lat2Deg * MathUtil.DegToRad;
        double dp = p2 - p1, dl = (lon2Deg - lon1Deg) * MathUtil.DegToRad;
        double a = Math.Sin(dp / 2) * Math.Sin(dp / 2) + Math.Cos(p1) * Math.Cos(p2) * Math.Sin(dl / 2) * Math.Sin(dl / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>
    /// Scenario at (<paramref name="latDeg"/>, <paramref name="lonDeg"/>) from station scenarios. Returns null
    /// when no station is within <see cref="Radius"/>.
    /// </summary>
    public static WeatherScenario? Interpolate(double latDeg, double lonDeg, IReadOnlyList<(StationObservation Station, WeatherScenario Scenario)> stations)
    {
        ArgumentNullException.ThrowIfNull(stations);
        int nearest = -1;
        double nearestDistance = double.MaxValue;
        double sw = 0, t = 0, td = 0, qnh = 0, n = 0, e = 0, gust = 0, logVis = 0;
        for (int i = 0; i < stations.Count; i++)
        {
            var (obs, s) = stations[i];
            double d = Distance(latDeg, lonDeg, obs.LatitudeDeg, obs.LongitudeDeg);
            if (d > Radius)
                continue;
            if (d < nearestDistance)
            {
                nearestDistance = d;
                nearest = i;
            }
            double w = 1.0 / Math.Pow(Math.Max(d, DistanceFloor), 2);
            sw += w;
            t += w * s.SurfaceTemperatureC;
            td += w * Math.Min(s.DewPointC, s.SurfaceTemperatureC);
            qnh += w * s.QnhHpa;
            double r = s.SurfaceWind.FromDirectionDeg * MathUtil.DegToRad;
            n += w * -Math.Cos(r) * s.SurfaceWind.SpeedKt;
            e += w * -Math.Sin(r) * s.SurfaceWind.SpeedKt;
            gust += w * Math.Max(0, s.SurfaceWind.GustKt - s.SurfaceWind.SpeedKt);
            logVis += w * Math.Log(Math.Max(s.VisibilityM, 1));
        }
        if (nearest < 0)
            return null;
        var basis = stations[nearest].Scenario;
        double speed = Math.Sqrt(n * n + e * e) / sw;
        double from = speed > 1e-6 ? MathUtil.Wrap2Pi(Math.Atan2(-e, -n)) * MathUtil.RadToDeg : basis.SurfaceWind.FromDirectionDeg;
        double gustExcess = gust / sw;
        return basis with
        {
            SurfaceTemperatureC = t / sw,
            DewPointC = Math.Min(td / sw, t / sw),
            QnhHpa = qnh / sw,
            SurfaceWind = basis.SurfaceWind with { FromDirectionDeg = from, SpeedKt = speed, GustKt = gustExcess > 0.5 ? speed + gustExcess : 0 },
            VisibilityM = Math.Exp(logVis / sw),
        };
    }
}

/// <summary>
/// Winds and temperatures aloft without a forecast model: a climatological estimate so the real-weather
/// path always has winds aloft. The free wind veers ~30° from the surface wind and strengthens with height
/// to a westerly jet near 250 hPa whose speed follows latitude and season (≈ 25 m/s mid-latitude winter
/// mean, weaker in summer and in the tropics, where the upper flow is easterly). An estimate, documented as such.
/// </summary>
public static class WindsAloftClimatology
{
    /// <summary>Flight levels of the estimate, ft MSL.</summary>
    public static readonly double[] AltitudesFt = [3_000, 6_000, 9_000, 12_000, 18_000, 24_000, 30_000, 34_000, 39_000, 45_000];

    /// <summary>Winds aloft at <see cref="AltitudesFt"/> for a latitude (deg), month (1–12) and the surface wind.</summary>
    public static IReadOnlyList<WindLayerSpec> Estimate(double latitudeDeg, int month, SurfaceWindSpec surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        double absLat = Math.Abs(latitudeDeg);
        // Winter of the hemisphere: Dec–Feb north, Jun–Aug south.
        bool north = latitudeDeg >= 0;
        double season = Math.Cos((month - (north ? 1 : 7)) / 12.0 * MathUtil.TwoPi); // 1 mid-winter … −1 mid-summer
        double jetMps = absLat < 15 ? 8 : (25 + 12 * season) * Math.Clamp((absLat - 15) / 20, 0.3, 1);
        double jetKt = jetMps * Units.MpsToKnots;
        double jetFrom = absLat < 15 ? 90 : 270; // tropics: easterlies aloft; elsewhere westerlies
        var (ns, es) = Components(surface.FromDirectionDeg + 30, Math.Max(surface.SpeedKt * 1.6, 5));
        var (nj, ej) = Components(jetFrom, jetKt);
        var layers = new WindLayerSpec[AltitudesFt.Length];
        for (int i = 0; i < AltitudesFt.Length; i++)
        {
            double alt = AltitudesFt[i];
            // Blend from the veered surface flow to the jet by 34 000 ft, weakening above the tropopause.
            double f = MathUtil.SmoothStep(0, 34_000, alt);
            double above = alt > 36_000 ? 1 - 0.3 * MathUtil.Clamp01((alt - 36_000) / 9_000) : 1;
            double n = MathUtil.Lerp(ns, nj, f) * above, e = MathUtil.Lerp(es, ej, f) * above;
            double speed = Math.Sqrt(n * n + e * e);
            double from = MathUtil.Wrap2Pi(Math.Atan2(-e, -n)) * MathUtil.RadToDeg;
            layers[i] = new WindLayerSpec(alt, from, speed);
        }
        return layers;
    }

    private static (double North, double East) Components(double fromDeg, double speed)
    {
        double r = fromDeg * MathUtil.DegToRad;
        return (-Math.Cos(r) * speed, -Math.Sin(r) * speed);
    }
}

/// <summary>
/// Decoding of the Open-Meteo pressure-level forecast (https://open-meteo.com, data CC BY 4.0; free API for
/// non-commercial use) into winds aloft and the upper-air ice humidity, for the hour nearest to a time.
/// The request is built by <see cref="RequestUri"/>; this class only parses (no I/O).
/// </summary>
public static class OpenMeteoPressureLevels
{
    /// <summary>Pressure levels requested, hPa.</summary>
    public static readonly int[] Levels = [925, 850, 700, 500, 400, 300, 250, 200];

    /// <summary>Attribution required by the data licence.</summary>
    public const string Attribution = "Winds aloft: Open-Meteo.com (CC BY 4.0)";

    /// <summary>Query for the levels' wind, temperature, humidity and geopotential height at a point.</summary>
    public static Uri RequestUri(double latDeg, double lonDeg)
    {
        var vars = new List<string>();
        foreach (int p in Levels)
        {
            vars.Add($"wind_speed_{p}hPa");
            vars.Add($"wind_direction_{p}hPa");
            vars.Add($"temperature_{p}hPa");
            vars.Add($"relative_humidity_{p}hPa");
            vars.Add($"geopotential_height_{p}hPa");
        }
        return new Uri(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"https://api.open-meteo.com/v1/forecast?latitude={latDeg:0.###}&longitude={lonDeg:0.###}&hourly={string.Join(',', vars)}&wind_speed_unit=kn&forecast_days=2&timezone=GMT"));
    }

    /// <summary>
    /// Winds aloft (ft MSL from the geopotential height) and the mean ice relative humidity of the 300–200 hPa
    /// levels at the hour nearest <paramref name="utc"/>. Null when the document lacks the data.
    /// </summary>
    public static (IReadOnlyList<WindLayerSpec> Winds, double? UpperIceHumidityPct)? Parse(string json, DateTime utc)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("hourly", out var hourly) || !hourly.TryGetProperty("time", out var times))
            return null;
        int best = -1;
        double bestDiff = double.MaxValue;
        int index = 0;
        foreach (var t in times.EnumerateArray())
        {
            if (DateTime.TryParse(t.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var when))
            {
                double diff = Math.Abs((when - utc).TotalHours);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    best = index;
                }
            }
            index++;
        }
        if (best < 0)
            return null;
        var winds = new List<WindLayerSpec>();
        double iceSum = 0;
        int iceCount = 0;
        foreach (int p in Levels)
        {
            double? speed = Value(hourly, $"wind_speed_{p}hPa", best), dir = Value(hourly, $"wind_direction_{p}hPa", best);
            double? z = Value(hourly, $"geopotential_height_{p}hPa", best), temp = Value(hourly, $"temperature_{p}hPa", best);
            double? rh = Value(hourly, $"relative_humidity_{p}hPa", best);
            if (speed is { } s && dir is { } d && z is { } h)
                winds.Add(new WindLayerSpec(h * Units.MetersToFeet, d, s));
            if (p <= 300 && temp is { } tc && rh is { } r)
            {
                double tk = tc + Units.CelsiusToKelvinOffset;
                // Model RH at these levels is with respect to water (WMO convention): convert to ice.
                iceSum += Moisture.IceRelativeHumidity(tk, r / 100.0) * 100;
                iceCount++;
            }
        }
        if (winds.Count == 0)
            return null;
        winds.Sort(static (a, b) => a.AltitudeFt.CompareTo(b.AltitudeFt));
        return (winds, iceCount > 0 ? iceSum / iceCount : null);
    }

    private static double? Value(System.Text.Json.JsonElement hourly, string name, int index)
    {
        if (!hourly.TryGetProperty(name, out var array) || array.GetArrayLength() <= index)
            return null;
        var v = array[index];
        return v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetDouble() : null;
    }
}
