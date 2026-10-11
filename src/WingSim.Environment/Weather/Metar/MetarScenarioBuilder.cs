using WingSim.Environment.Atmosphere;
using WingSim.Environment.Surface;

namespace WingSim.Environment.Weather.Metar;

/// <summary>
/// Turns a decoded METAR into a <see cref="WeatherScenario"/>: the reported groups are taken literally
/// (wind, visibility, RVR, weather, clouds, T/T_d, QNH, runway state) and what a METAR does not say is
/// inferred the way a forecaster would: the genus of an unmarked cloud layer from its height, cover and the
/// precipitation; the depth of each layer from its genus; fog depth from the vertical visibility; the
/// runway contaminant from the precipitation when no runway state group is sent.
/// </summary>
public static class MetarScenarioBuilder
{
    /// <summary>Typical layer depth by genus, ft (used when the report gives only the base).</summary>
    public static double TypicalDepthFt(CloudType type, CloudCover cover) => type switch
    {
        CloudType.Cumulus => cover switch { CloudCover.Few => 2_500, CloudCover.Scattered => 3_500, _ => 4_500 },
        CloudType.ToweringCumulus => 14_000,
        CloudType.Cumulonimbus => 30_000,
        CloudType.Stratocumulus => 1_500,
        CloudType.Stratus => 1_000,
        CloudType.Nimbostratus => 9_000,
        CloudType.Altocumulus => 1_500,
        CloudType.Altostratus => 5_000,
        CloudType.Cirrostratus => 2_000,
        CloudType.Cirrocumulus => 800,
        _ => 3_000, // cirrus
    };

    /// <summary>
    /// The scenario for <paramref name="report"/>. <paramref name="fallback"/> supplies what the report lacks
    /// (missing temperature, QNH, winds aloft); <paramref name="windsAloft"/> replaces the fallback's winds aloft
    /// when given (e.g. from a model forecast).
    /// </summary>
    public static WeatherScenario Build(MetarReport report, WeatherScenario? fallback = null, IReadOnlyList<WindLayerSpec>? windsAloft = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        var basis = fallback ?? WeatherScenario.Standard;
        double t = report.TemperatureC ?? basis.SurfaceTemperatureC;
        double td = Math.Min(report.DewPointC ?? Math.Min(basis.DewPointC, t), t);
        double qnh = report.QnhHpa ?? basis.QnhHpa;

        var wind = SurfaceWind(report.Wind);
        var precipitation = Precipitation(report);
        bool thunder = report.Thunderstorm;
        double visibility = report.Visibility is { } v
            ? (v.AtLeast ? WeatherScenario.UnrestrictedVisibility : v.Meters)
            : basis.VisibilityM;
        double? rvr = null;
        foreach (var r in report.RunwayVisualRanges)
            rvr = rvr is null ? r.Meters : Math.Min(rvr.Value, r.Meters);

        var clouds = Clouds(report, precipitation, thunder, t, td);
        var fog = Fog(report, visibility, wind);
        var runway = RunwayCondition(report, precipitation);

        var turbulence = thunder ? TurbulenceLevel.Moderate
            : wind.GustKt - wind.SpeedKt >= 15 || wind.SpeedKt >= 30 ? TurbulenceLevel.Light
            : TurbulenceLevel.None;

        return new WeatherScenario(t, td, qnh, wind, windsAloft ?? basis.WindsAloft, turbulence, clouds, visibility, fog,
            precipitation, runway, RealWeather: true)
        {
            Station = report.Station,
            ReportedMetar = report.Raw.Trim(),
            Thunderstorm = thunder,
            RunwayVisualRangeM = rvr,
            UpperAirIceHumidityPct = basis.UpperAirIceHumidityPct,
            CloudSeed = StableSeed(report.Station),
        };
    }

    private static SurfaceWindSpec SurfaceWind(MetarWind? wind)
    {
        if (wind is not { } w || w.SpeedKt <= 0)
            return SurfaceWindSpec.Calm;
        double direction = w.DirectionDeg
            ?? (w.VariableFromDeg is { } a && w.VariableToDeg is { } b ? MidAngle(a, b) : 0);
        return new SurfaceWindSpec(direction, w.SpeedKt, w.GustKt ?? 0)
        {
            Variable = w.Variable,
            VariableFromDeg = w.VariableFromDeg,
            VariableToDeg = w.VariableToDeg,
        };
    }

    private static double MidAngle(double from, double to)
    {
        double span = ((to - from) % 360 + 360) % 360;
        return (from + span / 2) % 360;
    }

    /// <summary>The dominant precipitation of the present weather (heaviest, first on ties), or null.</summary>
    public static PrecipitationSpec? Precipitation(MetarReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        PrecipitationSpec? best = null;
        foreach (var w in report.Weather)
        {
            if (w.Intensity == WeatherIntensity.Vicinity || !w.IsPrecipitation)
                continue;
            bool freezing = w.Descriptor == "FZ";
            bool showers = w.Descriptor is "SH" or "TS";
            PrecipitationType type;
            if (w.Has("GR") || w.Has("GS")) type = PrecipitationType.Hail;
            else if (w.Has("PL")) type = PrecipitationType.IcePellets;
            else if (w.Has("RA") && w.Has("SN")) type = PrecipitationType.RainAndSnow;
            else if (w.Has("SN")) type = PrecipitationType.Snow;
            else if (w.Has("SG")) type = PrecipitationType.SnowGrains;
            else if (w.Has("RA")) type = freezing ? PrecipitationType.FreezingRain : showers ? PrecipitationType.Showers : PrecipitationType.Rain;
            else if (w.Has("DZ")) type = freezing ? PrecipitationType.FreezingDrizzle : PrecipitationType.Drizzle;
            else continue;
            var intensity = w.Intensity switch
            {
                WeatherIntensity.Light => PrecipitationIntensity.Light,
                WeatherIntensity.Heavy => PrecipitationIntensity.Heavy,
                _ => PrecipitationIntensity.Moderate,
            };
            var spec = new PrecipitationSpec(type, intensity) { Convective = showers };
            if (best is null || intensity > best.Intensity)
                best = spec;
        }
        return best;
    }

    /// <summary>
    /// Cloud genus of a layer the report does not mark CB/TCU: low and overcast with drizzle → St; with
    /// continuous moderate or heavy rain/snow → Ns; low FEW/SCT → Cu; low BKN/OVC → Sc (St below 1000 ft);
    /// 6500–20 000 ft → Ac, As when overcast; higher → Ci, Cs when overcast.
    /// </summary>
    public static CloudType InferGenus(MetarCloud cloud, PrecipitationSpec? precipitation)
    {
        double b = cloud.BaseFt ?? 3_000;
        if (cloud.Cumulonimbus) return CloudType.Cumulonimbus;
        if (cloud.ToweringCumulus) return CloudType.ToweringCumulus;
        bool solid = cloud.Cover >= CloudCover.Broken;
        bool steadyPrecip = precipitation is { } p && !p.IsShowery && p.Intensity >= PrecipitationIntensity.Moderate
                            && p.Type is not (PrecipitationType.Drizzle or PrecipitationType.FreezingDrizzle);
        if (b < 6_500)
        {
            if (precipitation is { Type: PrecipitationType.Drizzle or PrecipitationType.FreezingDrizzle } && solid && b < 2_000)
                return CloudType.Stratus;
            if (steadyPrecip && solid)
                return CloudType.Nimbostratus;
            if (!solid)
                return b < 600 ? CloudType.Stratus : CloudType.Cumulus;
            return b < 1_000 ? CloudType.Stratus : CloudType.Stratocumulus;
        }
        if (b < 20_000)
            return steadyPrecip && solid ? CloudType.Nimbostratus : cloud.Cover == CloudCover.Overcast ? CloudType.Altostratus : CloudType.Altocumulus;
        return cloud.Cover == CloudCover.Overcast ? CloudType.Cirrostratus : CloudType.Cirrus;
    }

    private static List<CloudLayerSpec> Clouds(MetarReport report, PrecipitationSpec? precipitation, bool thunder, double t, double td)
    {
        var list = new List<CloudLayerSpec>();
        int remarkIndex = 0;
        double previousTop = 0;
        foreach (var c in report.Clouds)
        {
            var type = InferGenus(c, precipitation);
            // Canadian remark (SC6SC2, AC1CS4CI2): the observer's genus for this layer.
            if (remarkIndex < report.CloudTypeRemarks.Count)
            {
                var (genus, _) = report.CloudTypeRemarks[remarkIndex++];
                type = GenusFromRemark(genus) ?? type;
            }
            double baseFt = c.BaseFt ?? Math.Max(previousTop, Moisture.LiftingCondensationLevel(t + 273.15, td + 273.15) / 0.3048);
            double top = baseFt + TypicalDepthFt(type, c.Cover);
            previousTop = top;
            list.Add(new CloudLayerSpec(type, (int)c.Cover, baseFt, top));
        }
        if (report.VerticalVisibilityFt is { } vv && !double.IsNaN(vv) && vv >= 200 && !HasFog(report))
        {
            // Sky obscured by a low cloud base (not fog): an overcast stratus layer at the vertical visibility.
            list.Insert(0, new CloudLayerSpec(CloudType.Stratus, 8, vv, vv + 800));
        }
        if (thunder && !list.Exists(static l => l.Type == CloudType.Cumulonimbus))
        {
            double baseFt = list.Count > 0 ? list[0].BaseFtAgl : Moisture.LiftingCondensationLevel(t + 273.15, td + 273.15) / 0.3048;
            list.Add(new CloudLayerSpec(CloudType.Cumulonimbus, 2, baseFt, baseFt + TypicalDepthFt(CloudType.Cumulonimbus, CloudCover.Few)));
        }
        return list;
    }

    private static CloudType? GenusFromRemark(string genus) => genus switch
    {
        "CU" or "CF" => CloudType.Cumulus,
        "TCU" => CloudType.ToweringCumulus,
        "CB" => CloudType.Cumulonimbus,
        "SC" => CloudType.Stratocumulus,
        "ST" or "SF" => CloudType.Stratus,
        "NS" => CloudType.Nimbostratus,
        "AC" => CloudType.Altocumulus,
        "AS" => CloudType.Altostratus,
        "CI" => CloudType.Cirrus,
        "CS" => CloudType.Cirrostratus,
        "CC" => CloudType.Cirrocumulus,
        _ => null,
    };

    private static bool HasFog(MetarReport report)
    {
        foreach (var w in report.Weather)
        {
            if (w.Intensity != WeatherIntensity.Vicinity && w.Has("FG"))
                return true;
        }
        return false;
    }

    private static FogSpec? Fog(MetarReport report, double visibility, SurfaceWindSpec wind)
    {
        foreach (var w in report.Weather)
        {
            if (w.Intensity == WeatherIntensity.Vicinity)
                continue;
            if (w.Has("FG"))
            {
                // Shallow (MI) fog is below eye level; patches (BC) and partial (PR) leave clear gaps.
                double depth = w.Descriptor == "MI" ? 6 : report.VerticalVisibilityFt is { } vv && !double.IsNaN(vv) ? Math.Max(vv * 1.5, 150) : 300;
                double patchiness = w.Descriptor switch { "BC" => 0.7, "PR" => 0.5, "MI" => 0.3, _ => 0.1 };
                var kind = wind.SpeedKt > 6 ? FogKind.Advection : FogKind.Radiation;
                double fogVisibility = w.Descriptor is "BC" or "PR" or "MI" ? Math.Min(visibility, 400) : Math.Min(visibility, 1000);
                return new FogSpec(fogVisibility, depth) { Kind = kind, Patchiness = patchiness };
            }
            if (w.Has("BR"))
                return new FogSpec(Math.Clamp(visibility, 1000, 5000), 600) { Kind = FogKind.Mist };
        }
        return null;
    }

    /// <summary>
    /// Runway condition from the runway state group (deposit, extent, depth) or, without one, derived from the
    /// precipitation (<see cref="RunwayConditionSpec.FromWeather"/>).
    /// </summary>
    private static RunwayConditionSpec RunwayCondition(MetarReport report, PrecipitationSpec? precipitation)
    {
        foreach (var s in report.RunwayStates)
        {
            if (s.Cleared)
                return RunwayConditionSpec.Dry;
            if (s.Deposit is not { } deposit)
                continue;
            double depth = s.DepthMm ?? 0;
            var contaminant = deposit switch
            {
                0 => RunwayContaminant.Dry,
                1 => RunwayContaminant.Wet,
                2 => depth > 3 ? RunwayContaminant.StandingWater : RunwayContaminant.Wet,
                3 => RunwayContaminant.Frost,
                4 => RunwayContaminant.DrySnow,
                5 => RunwayContaminant.WetSnow,
                6 => RunwayContaminant.Slush,
                7 => RunwayContaminant.Ice,
                8 => RunwayContaminant.CompactedSnow,
                _ => RunwayContaminant.Ice, // 9: frozen ruts or ridges
            };
            return new RunwayConditionSpec(contaminant, depth, s.ExtentPct ?? 100);
        }
        return precipitation is null ? RunwayConditionSpec.Dry : RunwayConditionSpec.Automatic;
    }

    /// <summary>A stable cloud-field seed per station (the same METAR always shows the same sky).</summary>
    public static int StableSeed(string station)
    {
        ArgumentNullException.ThrowIfNull(station);
        uint h = 2166136261;
        foreach (char ch in station)
            h = (h ^ ch) * 16777619;
        return (int)(h & 0x7fffffff) % 9973 + 1;
    }
}
