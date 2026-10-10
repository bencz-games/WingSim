using System.Globalization;
using System.Text.RegularExpressions;

namespace WingSim.Environment.Weather.Metar;

/// <summary>
/// Decoder of METAR/SPECI reports in the WMO FM 15 (ICAO Annex 3) and US (FMH-1) forms: wind (VRB, gusts,
/// variation, KT/MPS/KMH), visibility (metres, statute miles with fractions, CAVOK, directional minimum),
/// RVR (metres or feet, P/M, variable, tendency), present and recent weather, clouds (FEW…OVC, CB/TCU, VV,
/// SKC/CLR/NSC/NCD), temperature/dew point, QNH or altimeter, wind shear, runway state groups, trend and the
/// US remarks SLP and T-group (tenths). Group by group, no backtracking regex over the whole report:
/// groups that match nothing are kept in <see cref="MetarReport.Unparsed"/> rather than guessed.
/// </summary>
public static partial class MetarParser
{
    private const double MpsToKt = 1.0 / 0.514444;
    private const double KmhToKt = 1.0 / 1.852;
    private const double StatuteMile = 1609.344;
    private const double Foot = 0.3048;

    [GeneratedRegex(@"^(?<dir>\d{3}|VRB|///)(?<spd>\d{2,3}|//)(G(?<gst>\d{2,3}))?(?<unit>KT|MPS|KMH)$")]
    private static partial Regex WindRegex();

    [GeneratedRegex(@"^(?<from>\d{3})V(?<to>\d{3})$")]
    private static partial Regex WindVariationRegex();

    [GeneratedRegex(@"^(?<vis>\d{4})(?<ndv>NDV)?$")]
    private static partial Regex MetricVisibilityRegex();

    [GeneratedRegex(@"^(?<vis>\d{4})(?<dir>N|NE|E|SE|S|SW|W|NW)$")]
    private static partial Regex DirectionalVisibilityRegex();

    [GeneratedRegex(@"^(?<pm>[PM])?(?<whole>\d{1,2})SM$")]
    private static partial Regex StatuteVisibilityRegex();

    [GeneratedRegex(@"^(?<pm>[PM])?(?<num>\d)/(?<den>\d{1,2})SM$")]
    private static partial Regex FractionVisibilityRegex();

    [GeneratedRegex(@"^R(?<rwy>\d{2}[LCR]?)/(?<pm>[PM])?(?<v>\d{4})(V(?<pm2>[PM])?(?<v2>\d{4}))?(?<ft>FT)?(/?(?<tend>[UDN]))?$")]
    private static partial Regex RvrRegex();

    [GeneratedRegex(@"^(?<int>[+-]|VC)?(?<desc>MI|PR|BC|DR|BL|SH|TS|FZ)?(?<ph>(DZ|RA|SN|SG|IC|PL|GR|GS|UP|BR|FG|FU|VA|DU|SA|HZ|PY|PO|SQ|FC|SS|DS)*)$")]
    private static partial Regex WeatherRegex();

    [GeneratedRegex(@"^(?<cov>FEW|SCT|BKN|OVC)(?<h>\d{3}|///)(?<type>CB|TCU|///)?$")]
    private static partial Regex CloudRegex();

    [GeneratedRegex(@"^VV(?<h>\d{3}|///)$")]
    private static partial Regex VerticalVisibilityRegex();

    [GeneratedRegex(@"^(?<t>M?\d{1,2}|//)/(?<td>M?\d{1,2}|//)?$")]
    private static partial Regex TemperatureRegex();

    [GeneratedRegex(@"^(?<k>[QA])(?<v>\d{4}|////)$")]
    private static partial Regex PressureRegex();

    [GeneratedRegex(@"^R(?<rwy>\d{2}[LCR]?)/(?<e>[\d/])(?<c>[\d/])(?<d>\d{2}|//)(?<b>\d{2}|//)$")]
    private static partial Regex RunwayStateRegex();

    [GeneratedRegex(@"^R(?<rwy>\d{2}[LCR]?)/CLRD(?<b>\d{2}|//)$")]
    private static partial Regex RunwayClearedRegex();

    [GeneratedRegex(@"^(?<rwy>\d{2})(?<e>[\d/])(?<c>[\d/])(?<d>\d{2}|//)(?<b>\d{2}|//)$")]
    private static partial Regex LegacyRunwayStateRegex();

    [GeneratedRegex(@"^T(?<ts>[01])(?<t>\d{3})(?<ds>[01])(?<td>\d{3})$")]
    private static partial Regex PreciseTemperatureRegex();

    [GeneratedRegex(@"^SLP(?<p>\d{3})$")]
    private static partial Regex SeaLevelPressureRegex();

    [GeneratedRegex(@"^((TCU|CB|CU|CF|SC|ST|SF|NS|AC|AS|CI|CS|CC|FG)\d)+$")]
    private static partial Regex CloudTypeRemarkRegex();

    [GeneratedRegex(@"(TCU|CB|CU|CF|SC|ST|SF|NS|AC|AS|CI|CS|CC|FG)(\d)")]
    private static partial Regex CloudTypeItemRegex();

    /// <summary>Decodes one report. Throws <see cref="FormatException"/> only when no station can be found.</summary>
    public static MetarReport Parse(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        string text = raw.Replace('\n', ' ').Replace('\r', ' ').Trim().TrimEnd('=').Trim();
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int i = 0;

        string? type = null;
        if (i < tokens.Length && tokens[i] is "METAR" or "SPECI")
            type = tokens[i++];
        bool corrected = false;
        while (i < tokens.Length && tokens[i] is "COR" or "AMD")
        {
            corrected = true;
            i++;
        }
        if (i >= tokens.Length || !IsStation(tokens[i]))
            throw new FormatException($"No ICAO station in METAR '{raw}'.");
        string station = tokens[i++];

        (int, int, int)? time = null;
        if (i < tokens.Length && tokens[i].Length == 7 && tokens[i][6] == 'Z' && AllDigits(tokens[i].AsSpan(0, 6)))
        {
            var t = tokens[i++];
            time = (Int(t.AsSpan(0, 2)), Int(t.AsSpan(2, 2)), Int(t.AsSpan(4, 2)));
        }

        bool auto = false, missing = false;
        MetarWind? wind = null;
        MetarVisibility? visibility = null;
        MetarDirectionalVisibility? minimum = null;
        bool cavok = false;
        var rvr = new List<MetarRunwayVisualRange>();
        var weather = new List<MetarWeather>();
        var recent = new List<MetarWeather>();
        var clouds = new List<MetarCloud>();
        double? vv = null;
        var noClouds = NoCloudReason.None;
        double? temperature = null, dewPoint = null, qnh = null, altimeter = null;
        var windShear = new List<string>();
        var runwayStates = new List<MetarRunwayState>();
        var unparsed = new List<string>();
        string? trend = null, remarks = null;
        int? pendingWholeMiles = null;

        for (; i < tokens.Length; i++)
        {
            string tok = tokens[i];
            if (tok == "RMK")
            {
                remarks = string.Join(' ', tokens, i + 1, tokens.Length - i - 1);
                break;
            }
            if (tok is "NOSIG" or "BECMG" or "TEMPO")
            {
                int end = Array.IndexOf(tokens, "RMK", i);
                int stop = end < 0 ? tokens.Length : end;
                trend = string.Join(' ', tokens, i, stop - i);
                if (end >= 0)
                    remarks = string.Join(' ', tokens, end + 1, tokens.Length - end - 1);
                break;
            }
            if (tok is "AUTO" or "CCA" or "CCB" or "COR")
            {
                auto |= tok == "AUTO";
                corrected |= tok != "AUTO";
                continue;
            }
            if (tok == "NIL")
            {
                missing = true;
                continue;
            }

            // Wind.
            if (wind is null && WindRegex().Match(tok) is { Success: true } w)
            {
                wind = ParseWind(w);
                continue;
            }
            if (wind is { } current && WindVariationRegex().Match(tok) is { Success: true } wv)
            {
                wind = current with { VariableFromDeg = Int(wv.Groups["from"].ValueSpan), VariableToDeg = Int(wv.Groups["to"].ValueSpan) };
                continue;
            }

            // Visibility.
            if (tok == "CAVOK")
            {
                cavok = true;
                visibility = new MetarVisibility(10_000, AtLeast: true);
                noClouds = NoCloudReason.Cavok;
                continue;
            }
            if (visibility is null && MetricVisibilityRegex().Match(tok) is { Success: true } mv)
            {
                int m = Int(mv.Groups["vis"].ValueSpan);
                visibility = m >= 9999 ? new MetarVisibility(10_000, AtLeast: true) : new MetarVisibility(m);
                continue;
            }
            if (visibility is not null && minimum is null && DirectionalVisibilityRegex().Match(tok) is { Success: true } dv)
            {
                minimum = new MetarDirectionalVisibility(Int(dv.Groups["vis"].ValueSpan), dv.Groups["dir"].Value);
                continue;
            }
            if (visibility is null && tok is "////")
            {
                continue;
            }
            if (visibility is null && pendingWholeMiles is null && tok.Length == 1 && char.IsAsciiDigit(tok[0])
                && i + 1 < tokens.Length && FractionVisibilityRegex().IsMatch(tokens[i + 1]))
            {
                pendingWholeMiles = tok[0] - '0'; // "1 1/2SM": the fraction follows
                continue;
            }
            if (visibility is null && StatuteVisibilityRegex().Match(tok) is { Success: true } sm)
            {
                double miles = Int(sm.Groups["whole"].ValueSpan);
                visibility = MilesVisibility(miles, sm.Groups["pm"].Value);
                continue;
            }
            if (visibility is null && FractionVisibilityRegex().Match(tok) is { Success: true } fm)
            {
                double miles = (pendingWholeMiles ?? 0) + Int(fm.Groups["num"].ValueSpan) / (double)Int(fm.Groups["den"].ValueSpan);
                pendingWholeMiles = null;
                visibility = MilesVisibility(miles, fm.Groups["pm"].Value);
                continue;
            }

            // RVR.
            if (RvrRegex().Match(tok) is { Success: true } r)
            {
                rvr.Add(ParseRvr(r));
                continue;
            }

            // Runway state (after RVR: both start with Rdd/).
            if (RunwayClearedRegex().Match(tok) is { Success: true } rc)
            {
                runwayStates.Add(new MetarRunwayState(rc.Groups["rwy"].Value, 0, null, 0, Friction(rc.Groups["b"].Value), Braking(rc.Groups["b"].Value), true, false));
                continue;
            }
            if (RunwayStateRegex().Match(tok) is { Success: true } rs)
            {
                runwayStates.Add(ParseRunwayState(rs.Groups["rwy"].Value, rs));
                continue;
            }
            if (tok == "R/SNOCLO" || tok == "SNOCLO")
            {
                runwayStates.Add(new MetarRunwayState("ALL", null, null, null, null, null, false, true));
                continue;
            }
            if (temperature is not null && tok.Length == 8 && LegacyRunwayStateRegex().Match(tok) is { Success: true } lrs)
            {
                runwayStates.Add(ParseRunwayState(lrs.Groups["rwy"].Value, lrs));
                continue;
            }

            // Wind shear: WS R27L, WS RWY27, WS ALL RWY.
            if (tok == "WS" && i + 1 < tokens.Length)
            {
                string next = tokens[++i];
                if (next == "ALL")
                {
                    windShear.Add("ALL");
                    if (i + 1 < tokens.Length && tokens[i + 1] == "RWY")
                        i++;
                }
                else
                {
                    windShear.Add(next.StartsWith("RWY", StringComparison.Ordinal) ? next[3..] : next.TrimStart('R'));
                }
                continue;
            }

            // Clouds.
            if (CloudRegex().Match(tok) is { Success: true } c)
            {
                var cover = c.Groups["cov"].Value switch
                {
                    "FEW" => CloudCover.Few,
                    "SCT" => CloudCover.Scattered,
                    "BKN" => CloudCover.Broken,
                    _ => CloudCover.Overcast,
                };
                double? baseFt = c.Groups["h"].Value == "///" ? null : Int(c.Groups["h"].ValueSpan) * 100.0;
                clouds.Add(new MetarCloud(cover, baseFt, c.Groups["type"].Value == "CB", c.Groups["type"].Value == "TCU"));
                continue;
            }
            if (VerticalVisibilityRegex().Match(tok) is { Success: true } v)
            {
                vv = v.Groups["h"].Value == "///" ? double.NaN : Int(v.Groups["h"].ValueSpan) * 100.0;
                continue;
            }
            if (tok is "SKC" or "CLR" or "NSC" or "NCD")
            {
                noClouds = tok switch
                {
                    "SKC" => NoCloudReason.SkyClear,
                    "CLR" => NoCloudReason.ClearBelow12000,
                    "NSC" => NoCloudReason.NoSignificantCloud,
                    _ => NoCloudReason.NoCloudDetected,
                };
                continue;
            }

            // Temperature and pressure.
            if (temperature is null && TemperatureRegex().Match(tok) is { Success: true } tm && tok.Contains('/', StringComparison.Ordinal))
            {
                temperature = SignedTemperature(tm.Groups["t"].Value);
                dewPoint = SignedTemperature(tm.Groups["td"].Value);
                if (temperature is null && tok.StartsWith("//", StringComparison.Ordinal))
                    temperature = double.NaN; // reported missing: do not take a later group for it
                continue;
            }
            if (PressureRegex().Match(tok) is { Success: true } pr)
            {
                if (pr.Groups["v"].Value != "////")
                {
                    int value = Int(pr.Groups["v"].ValueSpan);
                    if (pr.Groups["k"].Value == "Q")
                    {
                        qnh = value;
                    }
                    else
                    {
                        altimeter = value / 100.0;
                        qnh ??= altimeter * 33.8638866667;
                    }
                }
                continue;
            }

            // Present / recent weather (last: many short tokens look like weather).
            bool isRecent = tok.StartsWith("RE", StringComparison.Ordinal) && tok.Length > 2;
            if (ParseWeather(isRecent ? tok[2..] : tok, tok) is { } wx)
            {
                (isRecent ? recent : weather).Add(wx);
                continue;
            }
            if (tok is "//" or "///" or "////" or "/////" or "//////")
                continue; // missing groups of automatic stations
            unparsed.Add(tok);
        }

        // US / Canadian remarks.
        double? slp = null;
        var typeRemarks = new List<(string, int)>();
        if (remarks is not null)
        {
            foreach (var tok in remarks.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (PreciseTemperatureRegex().Match(tok) is { Success: true } pt)
                {
                    temperature = (pt.Groups["ts"].Value == "1" ? -1 : 1) * Int(pt.Groups["t"].ValueSpan) / 10.0;
                    dewPoint = (pt.Groups["ds"].Value == "1" ? -1 : 1) * Int(pt.Groups["td"].ValueSpan) / 10.0;
                }
                else if (SeaLevelPressureRegex().Match(tok) is { Success: true } sp)
                {
                    int p = Int(sp.Groups["p"].ValueSpan);
                    slp = (p < 500 ? 1000 : 900) + p / 10.0;
                }
                else if (CloudTypeRemarkRegex().IsMatch(tok))
                {
                    foreach (Match m in CloudTypeItemRegex().Matches(tok))
                        typeRemarks.Add((m.Groups[1].Value, m.Groups[2].Value[0] - '0'));
                }
            }
        }

        return new MetarReport
        {
            Raw = raw,
            ReportType = type,
            Station = station,
            Time = time,
            Automatic = auto,
            Corrected = corrected,
            Missing = missing,
            Wind = wind,
            Visibility = visibility,
            MinimumVisibility = minimum,
            Cavok = cavok,
            RunwayVisualRanges = rvr,
            Weather = weather,
            RecentWeather = recent,
            Clouds = clouds,
            VerticalVisibilityFt = vv,
            NoClouds = noClouds,
            TemperatureC = temperature is { } t0 && double.IsNaN(t0) ? null : temperature,
            DewPointC = dewPoint,
            QnhHpa = qnh,
            AltimeterInHg = altimeter,
            SeaLevelPressureHpa = slp,
            WindShear = windShear,
            RunwayStates = runwayStates,
            CloudTypeRemarks = typeRemarks,
            Trend = trend,
            Remarks = remarks,
            Unparsed = unparsed,
        };
    }

    /// <summary>
    /// Splits a feed of several reports (one per line, as aviationweather.gov returns them) and decodes
    /// each; lines that are not reports are skipped.
    /// </summary>
    public static IReadOnlyList<MetarReport> ParseMany(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var reports = new List<MetarReport>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                reports.Add(Parse(line));
            }
            catch (FormatException)
            {
                // Not a report (blank, header): skip.
            }
        }
        return reports;
    }

    private static MetarWind ParseWind(Match m)
    {
        string unit = m.Groups["unit"].Value;
        double factor = unit switch { "MPS" => MpsToKt, "KMH" => KmhToKt, _ => 1.0 };
        string dir = m.Groups["dir"].Value;
        double speed = m.Groups["spd"].Value == "//" ? 0 : Int(m.Groups["spd"].ValueSpan) * factor;
        double? gust = m.Groups["gst"].Success ? Int(m.Groups["gst"].ValueSpan) * factor : null;
        bool variable = dir == "VRB";
        double? direction = dir is "VRB" or "///" ? null : Int(dir.AsSpan()) % 360;
        return new MetarWind(direction, speed, gust, variable);
    }

    private static MetarVisibility MilesVisibility(double miles, string prefix)
    {
        double m = miles * StatuteMile;
        // 10 SM and more is unrestricted in the US sense (≥ 10 km).
        return new MetarVisibility(m, AtLeast: prefix == "P" || m >= 10_000, LessThan: prefix == "M");
    }

    private static MetarRunwayVisualRange ParseRvr(Match m)
    {
        double scale = m.Groups["ft"].Success ? Foot : 1.0;
        double value = Int(m.Groups["v"].ValueSpan) * scale;
        double? max = m.Groups["v2"].Success ? Int(m.Groups["v2"].ValueSpan) * scale : null;
        var tendency = m.Groups["tend"].Value switch
        {
            "U" => RvrTendency.Up,
            "D" => RvrTendency.Down,
            "N" => RvrTendency.NoChange,
            _ => RvrTendency.None,
        };
        string pm = m.Groups["pm"].Value;
        return new MetarRunwayVisualRange(m.Groups["rwy"].Value, value, pm == "P", pm == "M", max, tendency);
    }

    private static MetarRunwayState ParseRunwayState(string runway, Match m)
    {
        string e = m.Groups["e"].Value, c = m.Groups["c"].Value, d = m.Groups["d"].Value, b = m.Groups["b"].Value;
        int? deposit = e == "/" ? null : e[0] - '0';
        int? extent = c switch { "1" => 10, "2" => 25, "5" => 50, "9" => 100, _ => null };
        double? depth = null;
        bool closed = false;
        if (d != "//")
        {
            int code = Int(d.AsSpan());
            depth = code switch
            {
                <= 90 => code,
                92 => 100,
                93 => 150,
                94 => 200,
                95 => 250,
                96 => 300,
                97 => 350,
                98 => 400,
                _ => null,
            };
            closed = code == 99;
        }
        return new MetarRunwayState(runway, deposit, extent, depth, Friction(b), Braking(b), false, closed);
    }

    private static double? Friction(string code) =>
        code != "//" && Int(code.AsSpan()) is var v && v is >= 1 and <= 90 ? v / 100.0 : null;

    private static int? Braking(string code) =>
        code != "//" && Int(code.AsSpan()) is var v && v is >= 91 and <= 95 ? v - 90 : null;

    private static MetarWeather? ParseWeather(string body, string raw)
    {
        if (body.Length < 2)
            return null;
        var m = WeatherRegex().Match(body);
        if (!m.Success)
            return null;
        string desc = m.Groups["desc"].Value;
        string ph = m.Groups["ph"].Value;
        if (desc.Length == 0 && ph.Length == 0)
            return null;
        var intensity = m.Groups["int"].Value switch
        {
            "-" => WeatherIntensity.Light,
            "+" => WeatherIntensity.Heavy,
            "VC" => WeatherIntensity.Vicinity,
            _ => WeatherIntensity.Moderate,
        };
        var phenomena = new string[ph.Length / 2];
        for (int k = 0; k < phenomena.Length; k++)
            phenomena[k] = ph.Substring(k * 2, 2);
        return new MetarWeather(intensity, desc.Length > 0 ? desc : null, phenomena, raw);
    }

    private static double? SignedTemperature(string s)
    {
        if (s.Length == 0 || s.StartsWith('/'))
            return null;
        return s[0] == 'M' ? -Int(s.AsSpan(1)) : Int(s.AsSpan());
    }

    private static bool IsStation(string s)
    {
        if (s.Length != 4 || !char.IsAsciiLetterUpper(s[0]))
            return false;
        for (int k = 1; k < 4; k++)
        {
            if (!char.IsAsciiLetterUpper(s[k]) && !char.IsAsciiDigit(s[k]))
                return false;
        }
        return true;
    }

    private static bool AllDigits(ReadOnlySpan<char> s)
    {
        foreach (char ch in s)
        {
            if (!char.IsAsciiDigit(ch))
                return false;
        }
        return true;
    }

    private static int Int(ReadOnlySpan<char> s) => int.Parse(s, NumberStyles.None, CultureInfo.InvariantCulture);
}
