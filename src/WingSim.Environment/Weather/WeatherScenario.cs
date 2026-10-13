using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Surface;
using WingSim.Environment.Weather.Turbulence;

namespace WingSim.Environment.Weather;

/// <summary>Continuous turbulence severity as pilots report it (maps to the MIL-F-8785C POE curves).</summary>
public enum TurbulenceLevel
{
    /// <summary>No continuous turbulence.</summary>
    None,

    /// <summary>Light (POE 10⁻²).</summary>
    Light,

    /// <summary>Moderate (POE 10⁻³).</summary>
    Moderate,

    /// <summary>Severe (POE 10⁻⁵).</summary>
    Severe,
}

/// <summary>Kind of falling precipitation (METAR RA, DZ, SN, PL, GR, SHRA…).</summary>
public enum PrecipitationType
{
    /// <summary>RA.</summary>
    Rain,

    /// <summary>DZ.</summary>
    Drizzle,

    /// <summary>SHRA: convective rain showers.</summary>
    Showers,

    /// <summary>SN.</summary>
    Snow,

    /// <summary>PL.</summary>
    IcePellets,

    /// <summary>GR.</summary>
    Hail,

    /// <summary>FZRA.</summary>
    FreezingRain,

    /// <summary>FZDZ.</summary>
    FreezingDrizzle,

    /// <summary>SG.</summary>
    SnowGrains,
    /// <summary>Mixed rain and snow (RASN, SNRA).</summary>
    RainAndSnow,
}

/// <summary>METAR intensity qualifier: light (−), moderate (none), heavy (+).</summary>
public enum PrecipitationIntensity
{
    /// <summary>"−".</summary>
    Light,

    /// <summary>No qualifier.</summary>
    Moderate,

    /// <summary>"+".</summary>
    Heavy,
}

/// <summary>
/// METAR-style surface wind: direction it blows FROM (true, degrees), mean speed and the 3-s gust (knots;
/// a gust at or below the mean speed means no gust group).
/// </summary>
public sealed partial record SurfaceWindSpec(double FromDirectionDeg, double SpeedKt, double GustKt = 0)
{
    /// <summary>Calm wind (00000KT).</summary>
    public static SurfaceWindSpec Calm { get; } = new(0, 0);
}

/// <summary>Wind aloft at an altitude above mean sea level (feet), direction FROM in degrees true, knots.</summary>
public sealed record WindLayerSpec(double AltitudeFt, double FromDirectionDeg, double SpeedKt);

/// <summary>
/// One cloud layer: genus, coverage in oktas (FEW 1–2, SCT 3–4, BKN 5–7, OVC 8) and base/top in feet above the
/// aerodrome, as a METAR reports bases. Heights above ground keep a preset meaningful at any airport.
/// </summary>
public sealed partial record CloudLayerSpec(
    CloudType Type,
    int CoverageOktas, double BaseFtAgl, double TopFtAgl);

/// <summary>Ground fog: visibility inside it (m) and the height of its top above the aerodrome (ft).</summary>
public sealed partial record FogSpec(double VisibilityM, double TopFtAgl);

/// <summary>Precipitation falling at the aerodrome (the weather workstream extends this with rates and shafts).</summary>
public sealed partial record PrecipitationSpec(PrecipitationType Type, PrecipitationIntensity Intensity);

/// <summary>
/// Reported runway surface: contaminant, depth (mm) and the covered fraction of each third (%). The RWYCC is
/// assessed from these with the ICAO RCAM (<see cref="RunwayCondition.Assess"/>) and the surface temperature.
/// </summary>
public sealed partial record RunwayConditionSpec(
    RunwayContaminant Contaminant,
    double DepthMm = 0, double CoveragePct = 100)
{
    /// <summary>Dry runway (RWYCC 6).</summary>
    public static RunwayConditionSpec Dry { get; } = new(RunwayContaminant.Dry);
}

/// <summary>
/// The complete, serialisable weather of a session: what the flight-setup screen edits, what
/// <c>data/weather/*.json</c> presets contain and what a METAR decoder produces. It is a description, not a
/// model: <see cref="Apply(WeatherSystem, double)"/> maps it onto the existing <see cref="AtmosphereModel"/>, <see cref="WindModel"/>,
/// <see cref="WeatherSystem"/> (turbulence, runway) and <see cref="BuildClouds"/> onto <see cref="CloudLayers"/>.
/// </summary>
/// <remarks>
/// Units follow the way weather is reported (METAR/TAF/winds aloft), which is also how presets are written by
/// hand: temperatures in °C, QNH in hPa, visibility in metres, wind in knots and degrees true, heights in feet.
/// Everything is converted to SI through <see cref="Units"/> when applied. The record is immutable; edits are
/// <c>with</c> expressions, so a UI can keep the previous scenario for cancelling or blending.
/// </remarks>
/// <param name="SurfaceTemperatureC">Air temperature at the aerodrome, °C.</param>
/// <param name="DewPointC">Dew point at the aerodrome, °C (capped at the temperature).</param>
/// <param name="QnhHpa">Altimeter setting QNH, hPa.</param>
/// <param name="SurfaceWind">METAR surface wind.</param>
/// <param name="WindsAloft">Winds aloft by altitude (any order; empty = the surface wind veered with height).</param>
/// <param name="Turbulence">Continuous turbulence above the boundary layer.</param>
/// <param name="Clouds">Cloud layers (at most four volumetric layers plus one cirrus sheet are drawn).</param>
/// <param name="VisibilityM">Prevailing horizontal visibility, m (≥ 9999 = unrestricted).</param>
/// <param name="Fog">Ground fog, or null.</param>
/// <param name="Precipitation">Precipitation, or null.</param>
/// <param name="RunwayCondition">Runway surface for every runway of the aerodrome.</param>
/// <param name="RealWeather">Fetch live weather (METAR) instead; this scenario is then the fallback.</param>
public sealed partial record WeatherScenario(
    double SurfaceTemperatureC, double DewPointC, double QnhHpa,
    SurfaceWindSpec SurfaceWind, IReadOnlyList<WindLayerSpec> WindsAloft,
    TurbulenceLevel Turbulence, IReadOnlyList<CloudLayerSpec> Clouds,
    double VisibilityM, FogSpec? Fog, PrecipitationSpec? Precipitation,
    RunwayConditionSpec RunwayCondition, bool RealWeather)
{
    /// <summary>Visibility reported as unrestricted ("9999", CAVOK).</summary>
    public const double UnrestrictedVisibility = 9999;

    /// <summary>ISA sea-level day: 15 °C, 1013 hPa, calm, sky clear, dry runway.</summary>
    public static WeatherScenario Standard { get; } = new(
        15, 5, 1013.25, SurfaceWindSpec.Calm, [], TurbulenceLevel.None, [], 50_000, null, null,
        RunwayConditionSpec.Dry, false);

    /// <summary>Temperature deviation from ISA at the aerodrome, K.</summary>
    public double IsaDeviationAt(double fieldElevation) =>
        SurfaceTemperatureC + Units.CelsiusToKelvinOffset - StandardAtmosphere.Temperature(fieldElevation);

    /// <summary>
    /// A copy whose surface temperature gives <paramref name="isaDeviation"/> (K) at the aerodrome; the dew
    /// point keeps its spread (the UI edits either temperature or ISA deviation).
    /// </summary>
    public WeatherScenario WithIsaDeviation(double isaDeviation, double fieldElevation)
    {
        double t = StandardAtmosphere.Temperature(fieldElevation) + isaDeviation - Units.CelsiusToKelvinOffset;
        return this with { SurfaceTemperatureC = t, DewPointC = t - Math.Max(0, SurfaceTemperatureC - DewPointC) };
    }

    /// <summary>Relative humidity at the surface, 0–1 (Magnus formula through <see cref="Humidity"/>).</summary>
    public double RelativeHumidity
    {
        get
        {
            double t = SurfaceTemperatureC + Units.CelsiusToKelvinOffset;
            double td = Math.Min(DewPointC, SurfaceTemperatureC) + Units.CelsiusToKelvinOffset;
            return Humidity.SaturationVaporPressure(td) / Humidity.SaturationVaporPressure(t);
        }
    }

    /// <summary>
    /// The atmosphere column: the reported temperature and dew point at the field, ISA lapse rates above it
    /// with the same deviation, anchored by QNH (so an altimeter set to QNH reads the field elevation).
    /// </summary>
    public AtmosphereColumn BuildColumn(double fieldElevation)
    {
        double t = SurfaceTemperatureC + Units.CelsiusToKelvinOffset;
        double td = Math.Min(DewPointC, SurfaceTemperatureC) + Units.CelsiusToKelvinOffset;
        return AtmosphereColumn.FromQnh([new AtmosphereLevel(fieldElevation, t, td)],
            QnhHpa * Units.HectopascalToPascal, fieldElevation);
    }

    /// <summary>
    /// The mean wind field: METAR surface wind, winds aloft and the default airport boundary layer. A calm surface
    /// wind (00000KT) is a reported calm, not a missing report: the wind at 10 m is zero and the boundary layer
    /// blends from calm at the surface to the winds aloft. (Treating it as "no report" derived a 2–6 kt surface
    /// wind from the winds aloft, which weathervaned a calm-day take-off off the runway.)
    /// </summary>
    public WindProfile BuildWind()
    {
        var surface = new SurfaceWind(SurfaceWind.FromDirectionDeg * DegToRad, Math.Max(0, SurfaceWind.SpeedKt) * Units.KnotsToMps,
            SurfaceWind.GustKt > SurfaceWind.SpeedKt ? SurfaceWind.GustKt * Units.KnotsToMps : 0);
        var layers = new WindLayer[WindsAloft.Count];
        for (int i = 0; i < layers.Length; i++)
        {
            var l = WindsAloft[i];
            layers[i] = new WindLayer(l.AltitudeFt * Units.FeetToMeters, l.FromDirectionDeg * DegToRad, Math.Max(0, l.SpeedKt) * Units.KnotsToMps);
        }
        return new WindProfile(layers, BoundaryLayer.Default, surface);
    }

    /// <summary>Continuous-turbulence settings for <see cref="Turbulence"/>.</summary>
    public TurbulenceSettings BuildTurbulence() => Turbulence switch
    {
        TurbulenceLevel.Light => TurbulenceSettings.Light,
        TurbulenceLevel.Moderate => TurbulenceSettings.Moderate,
        TurbulenceLevel.Severe => TurbulenceSettings.Severe,
        _ => TurbulenceSettings.Off,
    };

    /// <summary>Runway condition report (same condition on all three thirds), RWYCC assessed with the surface temperature.</summary>
    public RunwayConditionReport BuildRunwayReport()
    {
        var c = RunwayCondition;
        var condition = RunwayCondition.Contaminant == RunwayContaminant.Dry
            ? Surface.RunwayCondition.Dry
            : Surface.RunwayCondition.Assess(c.Contaminant, Math.Max(0, c.DepthMm) / 1000.0,
                SurfaceTemperatureC + Units.CelsiusToKelvinOffset, Math.Clamp(c.CoveragePct / 100.0, 0, 1));
        return RunwayConditionReport.Uniform(condition);
    }

    /// <summary>
    /// Cloud layers in metres MSL for an aerodrome at <paramref name="fieldElevation"/>, each drifting with the
    /// wind at its mid-height. Layers are made valid for <see cref="CloudLayers"/> rather than rejected (the
    /// editor can be mid-edit): tops are kept above bases, overlapping layers are stacked, only the first
    /// cirrus and the four lowest volumetric layers are kept.
    /// </summary>
    public CloudLayers BuildClouds(double fieldElevation, int seed = 1)
    {
        var wind = BuildWind();
        var volumetric = new List<CloudLayer>();
        CloudLayer? cirrus = null;
        var sorted = Clouds.Where(c => c.CoverageOktas > 0).OrderBy(c => c.BaseFtAgl).ToList();
        double floor = double.NegativeInfinity;
        foreach (var c in sorted)
        {
            double baseMsl = fieldElevation + Math.Max(0, c.BaseFtAgl) * Units.FeetToMeters;
            double topMsl = fieldElevation + c.TopFtAgl * Units.FeetToMeters;
            if (!CloudLayers.IsSheet(c.Type))
                baseMsl = Math.Max(baseMsl, floor + MinimumLayerGap);
            topMsl = Math.Max(topMsl, baseMsl + MinimumLayerThickness);
            double mid = 0.5 * (baseMsl + topMsl);
            var v = wind.VelocityNed(mid, mid - fieldElevation);
            var layer = new CloudLayer(c.Type, Math.Clamp(c.CoverageOktas, 0, 8), baseMsl, topMsl, v.Y, v.X);
            if (CloudLayers.IsSheet(c.Type))
            {
                cirrus ??= layer;
            }
            else if (volumetric.Count < CloudLayers.MaxVolumetricLayers)
            {
                volumetric.Add(layer);
                floor = topMsl;
            }
        }
        if (cirrus is { } ci)
            volumetric.Add(ci);
        return new CloudLayers(volumetric, seed);
    }

    /// <summary>
    /// Applies the scenario to a weather system: atmosphere column (temperature, humidity, QNH), wind field,
    /// turbulence and runway condition. Takes effect at the system's next <see cref="WeatherSystem.Synchronize"/>
    /// (step boundary). Clouds are separate (<see cref="BuildClouds"/>) because their consumer is the renderer.
    /// </summary>
    public void Apply(WeatherSystem weather, double fieldElevation)
    {
        ArgumentNullException.ThrowIfNull(weather);
        Apply(weather.Atmosphere, weather.Wind, fieldElevation);
        weather.Turbulence = BuildTurbulence();
        weather.DefaultRunway = BuildRunwayReport();
    }

    /// <summary>Applies the thermodynamic and wind parts to the mutable front ends.</summary>
    public void Apply(AtmosphereModel atmosphere, WindModel wind, double fieldElevation)
    {
        ArgumentNullException.ThrowIfNull(atmosphere);
        ArgumentNullException.ThrowIfNull(wind);
        atmosphere.SetColumn(BuildColumn(fieldElevation));
        wind.SetProfile(BuildWind());
    }

    /// <summary>
    /// Linear blend towards <paramref name="target"/> (0 = this, 1 = target) of every continuous quantity, for
    /// smooth live weather changes. Wind directions blend along the short arc; discrete parts (cloud types,
    /// turbulence level, runway contaminant, precipitation) switch to the target's at the start.
    /// </summary>
    public WeatherScenario Blend(WeatherScenario target, double t)
    {
        ArgumentNullException.ThrowIfNull(target);
        t = Math.Clamp(t, 0, 1);
        if (t >= 1)
            return target;
        return target with
        {
            SurfaceTemperatureC = Lerp(SurfaceTemperatureC, target.SurfaceTemperatureC, t),
            DewPointC = Lerp(DewPointC, target.DewPointC, t),
            QnhHpa = Lerp(QnhHpa, target.QnhHpa, t),
            SurfaceWind = new SurfaceWindSpec(
                LerpAngle(SurfaceWind.FromDirectionDeg, target.SurfaceWind.FromDirectionDeg, t),
                Lerp(SurfaceWind.SpeedKt, target.SurfaceWind.SpeedKt, t),
                Lerp(SurfaceWind.GustKt, target.SurfaceWind.GustKt, t)),
            VisibilityM = Lerp(VisibilityM, target.VisibilityM, t),
        };
    }

    /// <summary>
    /// The scenario written as a METAR body (WMO FM 15 / ICAO Annex 3 App. 3), e.g.
    /// <c>XWSF 101530Z 24018G35KT 3000 +SHRA SCT030CB 28/22 Q1006</c>: a compact summary for the UI and the reverse
    /// of what a METAR decoder produces. CAVOK when visibility ≥ 10 km, no cloud below 5000 ft and no weather.
    /// </summary>
    public string ToMetar(string station, DateTime utc)
    {
        var sb = new System.Text.StringBuilder();
        var c = System.Globalization.CultureInfo.InvariantCulture;
        sb.Append(station).Append(' ').Append(c, $"{utc:ddHHmm}Z ");
        int speed = (int)Math.Round(SurfaceWind.SpeedKt);
        if (speed == 0)
        {
            sb.Append("00000KT");
        }
        else
        {
            int dir = (int)(Math.Round(SurfaceWind.FromDirectionDeg / 10) * 10) % 360;
            sb.Append(c, $"{(dir == 0 ? 360 : dir):000}{speed:00}");
            if (SurfaceWind.GustKt >= SurfaceWind.SpeedKt + 10)
                sb.Append(c, $"G{(int)Math.Round(SurfaceWind.GustKt):00}");
            sb.Append("KT");
        }
        double visibility = Fog is { } fog ? Math.Min(VisibilityM, fog.VisibilityM) : VisibilityM;
        bool lowCloud = Clouds.Any(l => l.CoverageOktas > 0 && l.BaseFtAgl < 5000) || Clouds.Any(l => l.Type == CloudType.Cumulonimbus && l.CoverageOktas > 0);
        bool weather = Precipitation is not null || (Fog is not null && visibility < 5000);
        if (visibility >= 10_000 && !lowCloud && !weather)
        {
            sb.Append(" CAVOK");
        }
        else
        {
            // Reported in steps of 50 m below 800 m, 100 m up to 5 km (Annex 3 App. 3 §4.2.4.4), 9999 from 10 km.
            double step = visibility < 800 ? 50 : 100;
            double reported = Math.Min(9999, Math.Round(visibility / step) * step);
            sb.Append(' ').Append(visibility >= 10_000 ? "9999" : reported.ToString("0000", c));
            if (Precipitation is { } p)
            {
                sb.Append(' ').Append(p.Intensity switch { PrecipitationIntensity.Light => "-", PrecipitationIntensity.Heavy => "+", _ => "" });
                sb.Append(p.Type switch
                {
                    PrecipitationType.Drizzle => "DZ",
                    PrecipitationType.Showers => "SHRA",
                    PrecipitationType.Snow => "SN",
                    PrecipitationType.IcePellets => "PL",
                    PrecipitationType.Hail => "GR",
                    _ => "RA",
                });
            }
            if (Fog is not null)
                sb.Append(visibility < 1000 ? " FG" : " BR");
            var layers = Clouds.Where(l => l.CoverageOktas > 0).OrderBy(l => l.BaseFtAgl).ToList();
            if (layers.Count == 0)
                sb.Append(" NSC");
            foreach (var l in layers)
            {
                string cover = l.CoverageOktas switch { <= 2 => "FEW", <= 4 => "SCT", <= 7 => "BKN", _ => "OVC" };
                sb.Append(' ').Append(cover).Append(c, $"{Math.Clamp((int)Math.Round(l.BaseFtAgl / 100), 0, 999):000}");
                if (l.Type == CloudType.Cumulonimbus)
                    sb.Append("CB");
            }
        }
        static string Temp(double t)
        {
            int r = (int)Math.Round(t, MidpointRounding.AwayFromZero);
            return r < 0 ? "M" + (-r).ToString("00", System.Globalization.CultureInfo.InvariantCulture) : r.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
        }
        sb.Append(' ').Append(Temp(SurfaceTemperatureC)).Append('/').Append(Temp(Math.Min(DewPointC, SurfaceTemperatureC)));
        sb.Append(c, $" Q{(int)Math.Floor(QnhHpa):0000}");
        return sb.ToString();
    }

    /// <summary>Thinnest volumetric layer accepted by <see cref="BuildClouds"/>, m.</summary>
    private const double MinimumLayerThickness = 50;

    /// <summary>Gap kept between stacked volumetric layers, m.</summary>
    private const double MinimumLayerGap = 30;

    private const double DegToRad = Math.PI / 180;

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static double LerpAngle(double aDeg, double bDeg, double t)
    {
        double d = ((bDeg - aDeg) % 360 + 540) % 360 - 180;
        return ((aDeg + d * t) % 360 + 360) % 360;
    }
}
