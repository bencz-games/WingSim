using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Surface;
using WingSim.Environment.Weather.Turbulence;

namespace WingSim.Environment.Weather;

/// <summary>
/// Builds the single <see cref="WeatherSnapshot"/> that physics and rendering share from a
/// <see cref="WeatherScenario"/>: the atmosphere column (temperature, humidity consistent with the clouds,
/// QNH), the wind field, turbulence, cloud layers, the medium (haze, fog, precipitation, wetness) and the
/// runway report. Pure and deterministic; runs off the hot path (a transition calls it a few times a second).
/// </summary>
/// <remarks>
/// <para><b>Humidity is the common cause.</b> The dew point at the station sets the cumulus base (lifting
/// condensation level, ≈ 125 m per °C of spread) for layers whose base is left to it, the haze (hygroscopic
/// growth of the aerosol, <see cref="Moisture.HazeGrowthFactor"/>) and, in user weather, mist or fog when
/// the spread closes to 1–2 °C in light wind. The column is saturated inside every cloud layer, so the
/// physics' relative humidity agrees with what is drawn.</para>
/// <para><b>Visibility is partitioned, not duplicated.</b> The reported visibility fixes the total
/// extinction at the station (MOR); fog (or the RVR) and precipitation take their share and the rest is
/// haze, never less than the humidity implies. The renderer draws exactly these extinctions.</para>
/// </remarks>
public static class WeatherScenarioMapper
{
    /// <summary>Minimum vertical gap kept between stacked volumetric layers, m.</summary>
    public const double LayerGap = 30;

    /// <summary>Thinnest volumetric layer, m.</summary>
    public const double MinimumThickness = 60;

    /// <summary>Climatological relative humidity over ice at cruise levels when the scenario gives none.</summary>
    public const double DefaultUpperIceHumidity = 0.6;

    /// <summary>
    /// The snapshot for <paramref name="scenario"/> at an aerodrome of elevation <paramref name="fieldElevation"/>
    /// (m MSL). <paramref name="cloudFrame"/> is the local tangent plane the cloud field is laid out in (the
    /// world anchor); null leaves the clouds out of the physics queries. <paramref name="wind"/> replaces the scenario's
    /// wind (the weather field's column, which then also drifts the clouds).
    /// </summary>
    public static WeatherSnapshot Build(WeatherScenario scenario, double fieldElevation, LocalTangentFrame? cloudFrame = null, WindProfile? wind = null)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        wind ??= scenario.BuildWind();
        var clouds = BuildClouds(scenario, fieldElevation, wind);
        var medium = BuildMedium(scenario, fieldElevation, clouds);
        var column = BuildColumn(scenario, fieldElevation, clouds);
        var turbulence = scenario.BuildTurbulence();
        if (scenario.Thunderstorm && turbulence.ProbabilityOfExceedanceIndex < TurbulenceSettings.Moderate.ProbabilityOfExceedanceIndex)
            turbulence = TurbulenceSettings.Moderate;
        // Real weather is never laminar near the ground: the surface wind makes its own turbulence.
        turbulence = turbulence with { Mechanical = true };
        return new WeatherSnapshot
        {
            Atmosphere = column,
            Wind = wind,
            Turbulence = turbulence,
            DefaultRunway = BuildRunway(scenario),
            Clouds = clouds.Volumetric.Length > 0 || clouds.Cirrus is not null ? clouds : null,
            CloudFrame = cloudFrame,
            Medium = medium,
            Scenario = scenario,
        };
    }

    // ---- Clouds ----------------------------------------------------------------------------------------

    /// <summary>Cumulus base for the scenario's surface air, ft above the station (lifting condensation level).</summary>
    public static double CondensationLevelFt(WeatherScenario scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        double t = scenario.SurfaceTemperatureC + Units.CelsiusToKelvinOffset;
        double td = Math.Min(scenario.DewPointC, scenario.SurfaceTemperatureC) + Units.CelsiusToKelvinOffset;
        return Moisture.LiftingCondensationLevel(t, td) * Units.MetersToFeet;
    }

    /// <summary>
    /// Cloud layers in metres MSL, valid for <see cref="CloudLayers"/>: convective bases at the condensation
    /// level when left to it, tops from the genus when missing, overlaps resolved (convective towers win over
    /// the stratiform layers they pierce, other layers are stacked), at most four volumetric layers (the
    /// lowest) and one ice sheet. Each layer drifts with the wind at its mid-height and samples a stable slot
    /// of the weather field (its genus), so adding a layer never moves the others.
    /// </summary>
    public static CloudLayers BuildClouds(WeatherScenario scenario, double fieldElevation, WindProfile wind)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(wind);
        double lclFt = CondensationLevelFt(scenario);
        var candidates = new List<(CloudLayer Layer, bool Convective)>();
        CloudLayer? sheet = null;
        foreach (var spec in scenario.Clouds)
        {
            if (spec.CoverageOktas <= 0)
                continue;
            double baseFt = spec.BaseAtCondensationLevel || double.IsNaN(spec.BaseFtAgl) ? lclFt : Math.Max(0, spec.BaseFtAgl);
            double topFt = double.IsNaN(spec.TopFtAgl) || spec.TopFtAgl <= baseFt
                ? baseFt + Metar.MetarScenarioBuilder.TypicalDepthFt(spec.Type, (Metar.CloudCover)Math.Clamp(spec.CoverageOktas, 2, 8))
                : spec.TopFtAgl;
            double baseMsl = fieldElevation + baseFt * Units.FeetToMeters;
            double topMsl = fieldElevation + topFt * Units.FeetToMeters;
            double mid = 0.5 * (baseMsl + topMsl);
            var v = wind.VelocityNed(mid, mid - fieldElevation);
            var layer = new CloudLayer(spec.Type, Math.Clamp(spec.CoverageOktas, 0, 8), baseMsl, Math.Max(topMsl, baseMsl + MinimumThickness), v.Y, v.X)
            {
                FieldSlot = (int)spec.Type,
                CoverageFraction = spec.CoverageFraction,
            };
            if (CloudLayers.IsSheet(spec.Type))
            {
                if (sheet is null || layer.Coverage > sheet.Value.Coverage)
                    sheet = layer;
                continue;
            }
            candidates.Add((layer, CloudLayers.IsConvective(spec.Type) && spec.Type != CloudType.Cumulus));
        }
        candidates.Sort(static (a, b) => a.Layer.BaseMsl.CompareTo(b.Layer.BaseMsl));

        // Towers first: a Cb or TCu keeps its full depth; stratiform layers inside it are dropped (they are the
        // cell's own surroundings), layers it would grow into from below are clipped under its base.
        var kept = new List<CloudLayer>();
        foreach (var (layer, convective) in candidates)
        {
            if (!convective)
                continue;
            bool clash = kept.Exists(k => layer.BaseMsl < k.TopMsl && k.BaseMsl < layer.TopMsl);
            if (!clash)
                kept.Add(layer);
        }
        foreach (var (layer, convective) in candidates)
        {
            if (convective)
                continue;
            var l = layer;
            foreach (var k in kept)
            {
                if (l.BaseMsl >= k.BaseMsl - LayerGap && l.BaseMsl < k.TopMsl + LayerGap)
                    l = l with { BaseMsl = double.NaN }; // inside a kept layer
                else if (l.BaseMsl < k.BaseMsl && l.TopMsl > k.BaseMsl - LayerGap)
                    l = l with { TopMsl = k.BaseMsl - LayerGap };
            }
            if (double.IsNaN(l.BaseMsl) || l.TopMsl - l.BaseMsl < MinimumThickness)
                continue;
            kept.Add(l);
        }
        kept.Sort(static (a, b) => a.BaseMsl.CompareTo(b.BaseMsl));
        if (kept.Count > CloudLayers.MaxVolumetricLayers)
            kept.RemoveRange(CloudLayers.MaxVolumetricLayers, kept.Count - CloudLayers.MaxVolumetricLayers);
        // Same genus twice: distinct field slots.
        for (int i = 0; i < kept.Count; i++)
        {
            for (int j = 0; j < i; j++)
            {
                if (kept[j].FieldSlot == kept[i].FieldSlot)
                    kept[i] = kept[i] with { FieldSlot = kept[i].FieldSlot + 16 };
            }
        }
        var all = new List<CloudLayer>(kept);
        if (sheet is { } s)
        {
            double top = kept.Count > 0 ? kept[^1].TopMsl : double.NegativeInfinity;
            // An ice sheet below a tower's top is lifted above it (cirrus spreads from anvils, not through them).
            if (s.BaseMsl < top + LayerGap && kept.Exists(static k => k.Type == CloudType.Cumulonimbus))
                s = s with { BaseMsl = top + LayerGap, TopMsl = top + LayerGap + s.Thickness };
            all.Add(s);
        }
        return new CloudLayers(all, CloudWeatherMap.ForSeed(scenario.CloudSeed));
    }

    // ---- Atmosphere column -----------------------------------------------------------------------------

    /// <summary>
    /// Temperature and dew-point column anchored by QNH: ISA lapse rates with the station's deviation, the dew
    /// point rising to saturation at each cloud base and saturated through each layer, drier air between
    /// layers (70 %), and the upper troposphere at the scenario's ice humidity.
    /// </summary>
    public static AtmosphereColumn BuildColumn(WeatherScenario scenario, double fieldElevation, CloudLayers clouds)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(clouds);
        double t0 = scenario.SurfaceTemperatureC + Units.CelsiusToKelvinOffset;
        double td0 = Math.Min(scenario.DewPointC + Units.CelsiusToKelvinOffset, t0);
        double deviation = t0 - StandardAtmosphere.Temperature(fieldElevation);
        double T(double z) => StandardAtmosphere.Temperature(z) + deviation;
        double TdAt(double z, double rh) => Moisture.DewPointFromRelativeHumidity(T(z), rh);

        var nodes = new SortedDictionary<double, double>(); // altitude → dew point
        nodes[fieldElevation] = td0;
        double lowestBase = double.PositiveInfinity;
        foreach (var l in clouds.Volumetric)
        {
            lowestBase = Math.Min(lowestBase, l.BaseMsl);
            // Saturated inside the layer (95 % at the area-mean scale of a broken layer).
            double rh = l.Coverage >= 0.75 ? 1.0 : 0.95;
            nodes[l.BaseMsl] = TdAt(l.BaseMsl, rh);
            nodes[l.TopMsl] = TdAt(l.TopMsl, rh);
            double above = l.TopMsl + 300;
            if (!nodes.ContainsKey(above))
                nodes[above] = TdAt(above, 0.7);
        }
        if (double.IsPositiveInfinity(lowestBase))
        {
            // No cloud: the mixed layer keeps its mixing ratio (dew point falls ~1.8 K/km) to 1.5 km.
            double z = fieldElevation + 1500;
            nodes[z] = Math.Min(td0 - Moisture.DewPointLapse * 1500, T(z));
        }
        double iceRh = (scenario.UpperAirIceHumidityPct ?? DefaultUpperIceHumidity * 100) / 100.0;
        foreach (double z in (ReadOnlySpan<double>)[7_500, 9_500, 10_700, 12_500])
        {
            if (z <= fieldElevation + 1000)
                continue;
            double tz = T(z);
            double rhw = Math.Min(Moisture.WaterRelativeHumidity(tz, iceRh), 1.0);
            bool insideCloud = false;
            foreach (var l in clouds.Volumetric)
                insideCloud |= z >= l.BaseMsl && z <= l.TopMsl;
            if (!insideCloud)
                nodes[z] = Moisture.DewPointFromRelativeHumidity(tz, rhw);
        }

        var levels = new List<AtmosphereLevel>();
        double last = double.NegativeInfinity;
        foreach (var (z, td) in nodes)
        {
            if (z - last < 10)
                continue; // keep layers well conditioned
            levels.Add(new AtmosphereLevel(z, T(z), Math.Min(td, T(z))));
            last = z;
        }
        return AtmosphereColumn.FromQnh(levels, scenario.QnhHpa * Units.HectopascalToPascal, fieldElevation);
    }

    // ---- Medium ----------------------------------------------------------------------------------------

    /// <summary>
    /// Haze, fog, precipitation and surface state. Fog: the scenario's, or from the RVR when one is reported
    /// (Allard's law for the runway lights against a daytime background), or, in user weather, mist/fog when
    /// the spread is ≤ 2 °C in wind ≤ 5 kt. Precipitation falls from the lowest precipitating layer. Haze
    /// takes what the visibility leaves, never less than the humidity implies.
    /// </summary>
    public static AtmosphericMedium BuildMedium(WeatherScenario scenario, double fieldElevation, CloudLayers clouds)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(clouds);
        double rh = scenario.RelativeHumidity;
        double windKt = scenario.SurfaceWind.SpeedKt;
        double toEast = -Math.Sin(scenario.SurfaceWind.FromDirectionDeg * MathUtil.DegToRad) * windKt * Units.KnotsToMps;
        double toNorth = -Math.Cos(scenario.SurfaceWind.FromDirectionDeg * MathUtil.DegToRad) * windKt * Units.KnotsToMps;

        // Fog.
        var fogSpec = scenario.Fog ?? AutomaticFog(scenario);
        FogLayer? fog = null;
        if (fogSpec is { } f && f.VisibilityM > 0 && f.TopFtAgl > 0)
        {
            double sigma = Atmosphere.Visibility.ExtinctionFromVisibility(f.VisibilityM);
            if (scenario.RunwayVisualRangeM is { } rvr && rvr < 2000 && f.Kind != FogKind.Mist)
                sigma = Math.Max(sigma, Atmosphere.Visibility.ExtinctionFromRunwayVisualRange(rvr, 5_000));
            double top = fieldElevation + Math.Max(f.TopFtAgl, 3) * Units.FeetToMeters;
            fog = new FogLayer(fieldElevation, top, sigma, f.Kind, Math.Clamp(f.Patchiness, 0, 1), toEast, toNorth);
        }

        // Precipitation and haze. The reported visibility is the total at the station; 9999 (or CAVOK)
        // means "10 km or more", and then the humidity decides how far beyond 10 km one sees.
        double v = scenario.VisibilityM;
        bool unrestricted = IsUnrestricted(v);
        double totalSigma = unrestricted ? 0 : Atmosphere.Visibility.ExtinctionFromVisibility(Math.Max(v, 1));
        double hazeFloor = Atmosphere.Visibility.ExtinctionFromVisibility(Atmosphere.Visibility.HazeVisibility(rh));
        PrecipitationState? precipitation = null;
        if (scenario.Precipitation is { } p)
        {
            double rate = p.RateMmPerHour ?? Atmosphere.Visibility.TypicalRate(p.Type, p.Intensity, p.IsShowery);
            double sigma = Atmosphere.Visibility.PrecipitationExtinction(p.Type, rate);
            if (totalSigma > 0)
                sigma = Math.Min(sigma, Math.Max(totalSigma - hazeFloor - (fog?.Extinction ?? 0), 0.25 * totalSigma)); // the report bounds it
            double baseMsl = PrecipitationBase(clouds, fieldElevation, p);
            precipitation = new PrecipitationState(p.Type, rate, sigma, baseMsl, p.IsShowery);
        }
        double haze = unrestricted
            ? Atmosphere.Visibility.ExtinctionFromVisibility(UnrestrictedHazeVisibility(rh))
            : Math.Max(totalSigma - (fog?.Extinction ?? 0) - (precipitation?.Extinction ?? 0), hazeFloor);

        // Surface state.
        double wet = 0, snow = 0;
        if (precipitation is { } ps)
        {
            wet = ps.IsFrozen ? 0.2 : MathUtil.Clamp01(0.45 + 0.08 * ps.RateMmPerHour);
            if (ps.IsFrozen && scenario.SurfaceTemperatureC <= 1.5)
                snow = MathUtil.Clamp01(0.5 + 0.25 * ps.RateMmPerHour);
            else if (ps.IsFrozen)
                wet = 0.6;
        }
        if (fog is not null)
            wet = Math.Max(wet, 0.25); // fog drip and dew
        var runway = scenario.RunwayCondition;
        if (!runway.FromWeather)
        {
            wet = Math.Max(wet, runway.Contaminant switch
            {
                RunwayContaminant.Wet or RunwayContaminant.SlipperyWet => 0.5,
                RunwayContaminant.StandingWater => 1.0,
                RunwayContaminant.Slush or RunwayContaminant.WetSnow or RunwayContaminant.WaterOnCompactedSnow => 0.8,
                _ => 0.0,
            });
            if (runway.Contaminant is RunwayContaminant.DrySnow or RunwayContaminant.WetSnow or RunwayContaminant.CompactedSnow
                or RunwayContaminant.SnowOnCompactedSnow or RunwayContaminant.SnowOnIce or RunwayContaminant.Slush)
                snow = Math.Max(snow, 0.7);
        }

        return new AtmosphericMedium
        {
            StationElevation = fieldElevation,
            HazeExtinction = haze,
            HazeScaleHeight = 1_000 + 800 * MathUtil.Clamp01(rh),
            Fog = fog,
            Precipitation = precipitation,
            SurfaceWetness = wet,
            SnowCover = snow,
            LightningRate = scenario.Thunderstorm ? 3 : 0,
        };
    }

    /// <summary>True for a reported visibility of "10 km or more" (9999, CAVOK, P6SM).</summary>
    public static bool IsUnrestricted(double visibility) => visibility >= WeatherScenario.UnrestrictedVisibility && visibility <= 10_000;

    /// <summary>Haze visibility when the report says only "10 km or more": what the humidity allows, at least 10 km, m.</summary>
    public static double UnrestrictedHazeVisibility(double relativeHumidity) =>
        Math.Max(Atmosphere.Visibility.HazeVisibility(relativeHumidity), 10_000);

    /// <summary>
    /// The visibility a scenario stands for, m: the reported value, or, when the report is "10 km or more",
    /// the humidity's haze plus the precipitation. Weather transitions blend this, so a change from 9999 to 3000 has no step.
    /// </summary>
    public static double EffectiveVisibility(WeatherScenario scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        if (!IsUnrestricted(scenario.VisibilityM))
            return scenario.VisibilityM;
        double sigma = Atmosphere.Visibility.ExtinctionFromVisibility(UnrestrictedHazeVisibility(scenario.RelativeHumidity));
        if (scenario.Precipitation is { } p)
            sigma += Atmosphere.Visibility.PrecipitationExtinction(p.Type, p.RateMmPerHour ?? Atmosphere.Visibility.TypicalRate(p.Type, p.Intensity, p.IsShowery));
        return Atmosphere.Visibility.VisibilityFromExtinction(sigma);
    }

    /// <summary>
    /// Mist or fog implied by a closed dew-point spread in light wind (user weather only; real reports state
    /// it): spread ≤ 0.5 °C fog 400 m, ≤ 1 °C patchy fog 800 m, ≤ 2 °C mist 3 km. Null otherwise.
    /// </summary>
    public static FogSpec? AutomaticFog(WeatherScenario scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        if (scenario.RealWeather || scenario.ReportedMetar is not null || scenario.SurfaceWind.SpeedKt > 5 || scenario.Precipitation is not null)
            return null;
        double spread = scenario.DewPointSpreadC;
        if (spread <= 0.5)
            return new FogSpec(400, 300) { Kind = FogKind.Radiation, Patchiness = 0.2 };
        if (spread <= 1.0)
            return new FogSpec(800, 200) { Kind = FogKind.Radiation, Patchiness = 0.5 };
        if (spread <= 2.0)
            return new FogSpec(3_000, 500) { Kind = FogKind.Mist };
        return null;
    }

    private static double PrecipitationBase(CloudLayers clouds, double fieldElevation, PrecipitationSpec p)
    {
        foreach (var l in clouds.Volumetric)
        {
            bool precipitating = l.Type switch
            {
                CloudType.Nimbostratus or CloudType.Cumulonimbus or CloudType.ToweringCumulus or CloudType.Altostratus => true,
                CloudType.Stratus => p.Type is PrecipitationType.Drizzle or PrecipitationType.FreezingDrizzle or PrecipitationType.SnowGrains,
                CloudType.Stratocumulus or CloudType.Cumulus => true,
                _ => false,
            };
            if (precipitating && l.Coverage >= 0.25)
                return l.BaseMsl;
        }
        return clouds.Volumetric.Length > 0 ? clouds.Volumetric[0].BaseMsl : fieldElevation + 1500;
    }

    // ---- Runway ----------------------------------------------------------------------------------------

    /// <summary>
    /// Runway report: the scenario's contaminant, or (<see cref="RunwayConditionSpec.FromWeather"/>) the
    /// precipitation's: light rain wet (0.5 mm), moderate wet (2 mm), heavy standing water (5 mm); snow dry or
    /// wet by temperature, depth by intensity; rain and snow slush; freezing rain or drizzle wet ice.
    /// The RWYCC is assessed with the ICAO RCAM (<see cref="RunwayCondition.Assess"/>).
    /// </summary>
    public static RunwayConditionReport BuildRunway(WeatherScenario scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        if (!scenario.RunwayCondition.FromWeather)
            return scenario.BuildRunwayReport();
        if (scenario.Precipitation is not { } p)
            return RunwayConditionReport.Dry;
        double rate = p.RateMmPerHour ?? Atmosphere.Visibility.TypicalRate(p.Type, p.Intensity, p.IsShowery);
        double oat = scenario.SurfaceTemperatureC + Units.CelsiusToKelvinOffset;
        (RunwayContaminant c, double mm) = p.Type switch
        {
            PrecipitationType.FreezingRain or PrecipitationType.FreezingDrizzle => (RunwayContaminant.WetIce, 0.5),
            PrecipitationType.Snow or PrecipitationType.SnowGrains => (scenario.SurfaceTemperatureC <= -1 ? RunwayContaminant.DrySnow
                : scenario.SurfaceTemperatureC <= 1.5 ? RunwayContaminant.WetSnow : RunwayContaminant.Slush, Math.Min(2 + 4 * rate, 30)),
            PrecipitationType.RainAndSnow or PrecipitationType.IcePellets => (RunwayContaminant.Slush, Math.Min(1 + 2 * rate, 15)),
            PrecipitationType.Drizzle => (RunwayContaminant.Wet, 0.3),
            _ => rate >= 8 ? (RunwayContaminant.StandingWater, 5.0) : (RunwayContaminant.Wet, rate >= 2.5 ? 2.0 : 0.5),
        };
        return RunwayConditionReport.Uniform(RunwayCondition.Assess(c, mm / 1000.0, oat));
    }
}
