namespace WingSim.Environment.Weather.Metar;

/// <summary>Surface wind group (<c>dddff(f)Gfmfm KT|MPS|KMH</c>, <c>VRB</c>, <c>dddVddd</c>), converted to knots.</summary>
/// <param name="DirectionDeg">Mean direction from, ° true; null when variable (VRB) or missing.</param>
/// <param name="SpeedKt">Mean speed, kt (0 = calm).</param>
/// <param name="GustKt">Gust, kt, or null.</param>
/// <param name="Variable">VRB: no mean direction.</param>
/// <param name="VariableFromDeg">Start of the direction variation (<c>dddVddd</c>), or null.</param>
/// <param name="VariableToDeg">End of the direction variation, or null.</param>
public readonly record struct MetarWind(double? DirectionDeg, double SpeedKt, double? GustKt, bool Variable,
    double? VariableFromDeg = null, double? VariableToDeg = null)
{
    public bool IsCalm => SpeedKt <= 0 && GustKt is null;
}

/// <summary>Prevailing visibility, m; <see cref="AtLeast"/> for 9999 / P6SM / CAVOK, <see cref="LessThan"/> for M1/4SM.</summary>
public readonly record struct MetarVisibility(double Meters, bool AtLeast = false, bool LessThan = false);

/// <summary>Directional minimum visibility (<c>1200SW</c>).</summary>
public readonly record struct MetarDirectionalVisibility(double Meters, string Direction);

/// <summary>RVR tendency.</summary>
public enum RvrTendency
{
    None = 0,
    Up,
    Down,
    NoChange,
}

/// <summary>Runway visual range group <c>Rdd/(P|M)nnnn(V(P|M)nnnn)(FT)(/U|D|N)</c>, in metres.</summary>
public readonly record struct MetarRunwayVisualRange(string Runway, double Meters, bool AboveMaximum, bool BelowMinimum,
    double? VariableMaxMeters, RvrTendency Tendency);

/// <summary>Intensity or proximity qualifier of a weather group.</summary>
public enum WeatherIntensity
{
    Moderate = 0,
    Light,
    Heavy,
    Vicinity,
}

/// <summary>Present or recent weather group, e.g. <c>-SHRASN</c>, <c>+TSRAGR</c>, <c>VCFG</c>, <c>BCFG</c>.</summary>
/// <param name="Intensity">− light, (none) moderate, + heavy, VC in the vicinity.</param>
/// <param name="Descriptor">MI, PR, BC, DR, BL, SH, TS, FZ or null.</param>
/// <param name="Phenomena">Two-letter codes in order (DZ, RA, SN, SG, IC, PL, GR, GS, UP, BR, FG, FU, VA, DU, SA, HZ, PY, PO, SQ, FC, SS, DS).</param>
/// <param name="Raw">The group as written.</param>
public sealed record MetarWeather(WeatherIntensity Intensity, string? Descriptor, IReadOnlyList<string> Phenomena, string Raw)
{
    public bool Has(string phenomenon)
    {
        foreach (var p in Phenomena)
        {
            if (p == phenomenon)
                return true;
        }
        return false;
    }

    /// <summary>True when the group contains precipitation (DZ, RA, SN, SG, IC, PL, GR, GS, UP).</summary>
    public bool IsPrecipitation
    {
        get
        {
            foreach (var p in Phenomena)
            {
                if (p is "DZ" or "RA" or "SN" or "SG" or "IC" or "PL" or "GR" or "GS" or "UP")
                    return true;
            }
            return false;
        }
    }
}

/// <summary>Cloud amount.</summary>
public enum CloudCover
{
    Few = 2,
    Scattered = 4,
    Broken = 6,
    Overcast = 8,
}

/// <summary>Cloud group <c>FEW|SCT|BKN|OVC hhh (CB|TCU)</c>; base in feet above the aerodrome (null when ///).</summary>
public readonly record struct MetarCloud(CloudCover Cover, double? BaseFt, bool Cumulonimbus, bool ToweringCumulus);

/// <summary>Why no cloud group is given.</summary>
public enum NoCloudReason
{
    None = 0,
    /// <summary>SKC (sky clear, manual).</summary>
    SkyClear,
    /// <summary>CLR (no cloud below 12 000 ft, automated US).</summary>
    ClearBelow12000,
    /// <summary>NSC (no significant cloud).</summary>
    NoSignificantCloud,
    /// <summary>NCD (no cloud detected, automated).</summary>
    NoCloudDetected,
    /// <summary>CAVOK.</summary>
    Cavok,
}

/// <summary>
/// Runway state group (WMO FM 15 table 0919/0519/1079, as still sent by many European and Russian stations):
/// <c>Rdd/ERCReReRBRBR</c>, <c>Rdd/CLRDBRBR</c>, the legacy 8-digit form and <c>R/SNOCLO</c>.
/// </summary>
/// <param name="Runway">Designator (88 = all runways, 99 = repeated report), or "ALL" for SNOCLO.</param>
/// <param name="Deposit">Runway deposit code 0–9 (0 clear and dry, 1 damp, 2 wet or water patches, 3 rime/frost, 4 dry snow, 5 wet snow, 6 slush, 7 ice, 8 compacted snow, 9 frozen ruts), or null.</param>
/// <param name="ExtentPct">Contaminated fraction upper bound, % (10, 25, 50, 100), or null.</param>
/// <param name="DepthMm">Deposit depth, mm, or null (not reported / not measurable).</param>
/// <param name="FrictionCoefficient">Measured friction coefficient 0.01–0.90, or null.</param>
/// <param name="BrakingAction">Estimated braking action 1 poor … 5 good (codes 91–95), or null.</param>
/// <param name="Cleared">CLRD: contamination cleared.</param>
/// <param name="Closed">SNOCLO / depth code 99: runway closed.</param>
public readonly record struct MetarRunwayState(string Runway, int? Deposit, int? ExtentPct, double? DepthMm,
    double? FrictionCoefficient, int? BrakingAction, bool Cleared, bool Closed);

/// <summary>A decoded METAR or SPECI. Unknown groups are kept in <see cref="Unparsed"/>; nothing is guessed.</summary>
public sealed record MetarReport
{
    public required string Raw { get; init; }

    /// <summary>METAR, SPECI, or null when the report starts with the station.</summary>
    public string? ReportType { get; init; }

    public string Station { get; init; } = "";

    /// <summary>Observation day of month, hour and minute (UTC), or null.</summary>
    public (int Day, int Hour, int Minute)? Time { get; init; }

    public bool Automatic { get; init; }
    public bool Corrected { get; init; }
    public bool Missing { get; init; }

    public MetarWind? Wind { get; init; }
    public MetarVisibility? Visibility { get; init; }
    public MetarDirectionalVisibility? MinimumVisibility { get; init; }
    public bool Cavok { get; init; }
    public IReadOnlyList<MetarRunwayVisualRange> RunwayVisualRanges { get; init; } = [];
    public IReadOnlyList<MetarWeather> Weather { get; init; } = [];
    public IReadOnlyList<MetarWeather> RecentWeather { get; init; } = [];
    public IReadOnlyList<MetarCloud> Clouds { get; init; } = [];

    /// <summary>Vertical visibility (sky obscured), ft, or null; <c>VV///</c> gives NaN.</summary>
    public double? VerticalVisibilityFt { get; init; }

    public NoCloudReason NoClouds { get; init; }

    /// <summary>Temperature, °C (tenths from the US remark T-group when present).</summary>
    public double? TemperatureC { get; init; }

    /// <summary>Dew point, °C.</summary>
    public double? DewPointC { get; init; }

    /// <summary>QNH, hPa (converted from the altimeter setting when given in inHg).</summary>
    public double? QnhHpa { get; init; }

    /// <summary>Altimeter setting, inHg, when reported as <c>Annnn</c>.</summary>
    public double? AltimeterInHg { get; init; }

    /// <summary>Sea-level pressure from the US remark <c>SLPppp</c>, hPa.</summary>
    public double? SeaLevelPressureHpa { get; init; }

    /// <summary>Runways with reported wind shear (<c>WS R27</c>); "ALL" for <c>WS ALL RWY</c>.</summary>
    public IReadOnlyList<string> WindShear { get; init; } = [];

    public IReadOnlyList<MetarRunwayState> RunwayStates { get; init; } = [];

    /// <summary>Canadian cloud-type remark (<c>SC6SC2</c>, <c>AC1CS4CI2</c>): genus per layer, lowest first.</summary>
    public IReadOnlyList<(string Genus, int Oktas)> CloudTypeRemarks { get; init; } = [];

    /// <summary>Trend part (<c>NOSIG</c>, <c>BECMG …</c>, <c>TEMPO …</c>) as written, or null.</summary>
    public string? Trend { get; init; }

    /// <summary>Remarks after <c>RMK</c>, as written, or null.</summary>
    public string? Remarks { get; init; }

    /// <summary>Groups of the main body that matched no known form.</summary>
    public IReadOnlyList<string> Unparsed { get; init; } = [];

    /// <summary>Thunderstorm at or near the station (TS in present weather).</summary>
    public bool Thunderstorm
    {
        get
        {
            foreach (var w in Weather)
            {
                if (w.Descriptor == "TS")
                    return true;
            }
            return false;
        }
    }

    /// <summary>The observation time as a UTC date, taking year and month from <paramref name="reference"/> (the latest day ≤ reference + 1 day).</summary>
    public DateTime? ObservationTime(DateTime reference)
    {
        if (Time is not { } t)
            return null;
        var month = new DateTime(reference.Year, reference.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int back = 0; back < 3; back++)
        {
            var m = month.AddMonths(-back);
            if (t.Day > DateTime.DaysInMonth(m.Year, m.Month))
                continue;
            var candidate = m.AddDays(t.Day - 1).AddHours(t.Hour).AddMinutes(t.Minute);
            if (candidate <= reference.AddDays(1))
                return candidate;
        }
        return null;
    }
}
