using System.Globalization;

namespace WingSim.Environment.Weather.Metar;

/// <summary>
/// Decoder of aerodrome forecasts (TAF; WMO-No. 306 FM 51, ICAO Annex 3 App. 5): header (<c>TAF [AMD|COR] CCCC
/// ddhhmmZ ddhh/ddhh</c>), the prevailing conditions, <c>FMddhhmm</c>, <c>BECMG</c>, <c>TEMPO</c>, <c>PROB30/40
/// [TEMPO]</c> groups and <c>TX/TN</c> extremes. The weather elements of each part (wind, visibility, present weather,
/// clouds, CAVOK, NSC) are decoded with <see cref="MetarParser"/>, so a TAF and a METAR read the same groups the same
/// way; <c>NSW</c> (no significant weather) clears the weather of the part it ends.
/// </summary>
public static class TafParser
{
    /// <summary>
    /// Decodes <paramref name="raw"/>. Day-of-month times are resolved with the year and month of
    /// <paramref name="reference"/> (the issue day is the latest such day not after reference + 1 day).
    /// </summary>
    /// <exception cref="FormatException">No TAF header.</exception>
    public static TafReport Parse(string raw, DateTime reference)
    {
        ArgumentNullException.ThrowIfNull(raw);
        string text = raw.Replace('\n', ' ').Replace('\r', ' ').Trim().TrimEnd('=').Trim();
        var tokens = new List<string>(text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        int rmk = tokens.IndexOf("RMK");
        if (rmk >= 0)
            tokens.RemoveRange(rmk, tokens.Count - rmk);
        int i = 0;
        bool amended = false;
        while (i < tokens.Count && tokens[i] is "TAF" or "AMD" or "COR")
        {
            amended |= tokens[i] != "TAF";
            i++;
        }
        if (i >= tokens.Count || tokens[i].Length != 4 || !tokens[i].All(char.IsAsciiLetterOrDigit))
            throw new FormatException($"No ICAO station in TAF '{raw}'.");
        string station = tokens[i++];
        var issued = reference;
        if (i < tokens.Count && tokens[i].Length == 7 && tokens[i][6] == 'Z' && AllDigits(tokens[i].AsSpan(0, 6)))
        {
            var t = tokens[i++];
            issued = Resolve(Int(t, 0), Int(t, 2), Int(t, 4), reference);
        }
        if (i >= tokens.Count || !TryPeriod(tokens[i], issued, out var from, out var to))
            throw new FormatException($"No validity period in TAF '{raw}'.");
        i++;
        if (i < tokens.Count && tokens[i] is "NIL" or "CNL")
            throw new FormatException($"TAF '{raw}' is {tokens[i]}.");

        // Split into the base and the change groups.
        var temperatures = new List<TafTemperature>();
        var groups = new List<TafGroup>();
        var current = new List<string>();
        MetarReport? baseConditions = null;
        (TafChange Kind, int Probability, DateTime Start, DateTime End)? pending = null;

        void Flush()
        {
            var conditions = Conditions(station, current);
            if (pending is { } g)
                groups.Add(new TafGroup(g.Kind, g.Probability, g.Start, g.End, conditions));
            else
                baseConditions = conditions;
            current.Clear();
        }

        for (; i < tokens.Count; i++)
        {
            string tok = tokens[i];
            if ((tok.StartsWith("TX", StringComparison.Ordinal) || tok.StartsWith("TN", StringComparison.Ordinal)) && TryExtreme(tok, issued, out var x))
            {
                temperatures.Add(x);
                continue;
            }
            if (tok.Length == 8 && tok.StartsWith("FM", StringComparison.Ordinal) && AllDigits(tok.AsSpan(2)))
            {
                Flush();
                pending = (TafChange.From, 0, Resolve(Int(tok, 2), Int(tok, 4), Int(tok, 6), issued), to);
                continue;
            }
            if (tok is "BECMG" or "TEMPO" && i + 1 < tokens.Count && TryPeriod(tokens[i + 1], issued, out var s, out var e))
            {
                Flush();
                pending = (tok == "BECMG" ? TafChange.Becoming : TafChange.Temporary, 0, s, e);
                i++;
                continue;
            }
            if (tok is "PROB30" or "PROB40")
            {
                int probability = tok[4] == '3' ? 30 : 40;
                int k = i + 1;
                if (k < tokens.Count && tokens[k] == "TEMPO")
                    k++;
                if (k < tokens.Count && TryPeriod(tokens[k], issued, out var ps, out var pe))
                {
                    Flush();
                    pending = (TafChange.Probable, probability, ps, pe);
                    i = k;
                    continue;
                }
            }
            current.Add(tok);
        }
        Flush();
        return new TafReport
        {
            Raw = raw,
            Station = station,
            Issued = issued,
            ValidFrom = from,
            ValidTo = to,
            Amended = amended,
            Base = baseConditions ?? new MetarReport { Raw = "", Station = station },
            Groups = groups,
            Temperatures = temperatures,
        };
    }

    private static MetarReport Conditions(string station, List<string> tokens)
    {
        bool noSignificantWeather = tokens.Remove("NSW");
        var report = MetarParser.Parse(station + " " + string.Join(' ', tokens));
        return noSignificantWeather ? report with { Weather = [], Unparsed = [.. report.Unparsed, "NSW"] } : report;
    }

    /// <summary><c>ddhh/ddhh</c> relative to <paramref name="issued"/> (hour 24 is midnight of the next day).</summary>
    private static bool TryPeriod(string tok, DateTime issued, out DateTime start, out DateTime end)
    {
        start = end = default;
        if (tok.Length != 9 || tok[4] != '/' || !AllDigits(tok.AsSpan(0, 4)) || !AllDigits(tok.AsSpan(5, 4)))
            return false;
        start = Resolve(Int(tok, 0), Int(tok, 2), 0, issued);
        end = Resolve(Int(tok, 5), Int(tok, 7), 0, issued);
        if (end < start)
            end = end.AddMonths(1);
        return true;
    }

    /// <summary><c>TXttt/ddhhZ</c> or <c>TNttt/ddhhZ</c> (ttt = [M]tt, M = minus).</summary>
    private static bool TryExtreme(string tok, DateTime issued, out TafTemperature extreme)
    {
        extreme = default;
        int slash = tok.IndexOf('/', StringComparison.Ordinal);
        if (slash < 3 || !tok.EndsWith('Z') || tok.Length - slash != 6)
            return false;
        var t = tok.AsSpan(2, slash - 2);
        bool minus = t.Length > 0 && t[0] == 'M';
        if (minus)
            t = t[1..];
        if (!int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || !AllDigits(tok.AsSpan(slash + 1, 4)))
            return false;
        var when = Resolve(Int(tok, slash + 1), Int(tok, slash + 3), 0, issued);
        extreme = new TafTemperature(tok[1] == 'X', minus ? -value : value, when);
        return true;
    }

    /// <summary>Day/hour/minute → the nearest such time to <paramref name="reference"/> (month roll-over both ways).</summary>
    private static DateTime Resolve(int day, int hour, int minute, DateTime reference)
    {
        var best = DateTime.MinValue;
        double bestGap = double.MaxValue;
        for (int m = -1; m <= 1; m++)
        {
            var month = new DateTime(reference.Year, reference.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(m);
            if (day < 1 || day > DateTime.DaysInMonth(month.Year, month.Month))
                continue;
            var candidate = month.AddDays(day - 1).AddHours(hour).AddMinutes(minute);
            double gap = Math.Abs((candidate - reference).TotalHours);
            if (gap < bestGap)
            {
                bestGap = gap;
                best = candidate;
            }
        }
        if (best == DateTime.MinValue)
            throw new FormatException($"Invalid TAF day {day}.");
        return best;
    }

    private static int Int(string s, int start) => (s[start] - '0') * 10 + (s[start + 1] - '0');

    private static bool AllDigits(ReadOnlySpan<char> s)
    {
        foreach (char c in s)
        {
            if (!char.IsAsciiDigit(c))
                return false;
        }
        return s.Length > 0;
    }
}
