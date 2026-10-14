using WingSim.Core.Units;
using WingSim.Environment.Weather.Metar;

namespace WingSim.Tests.Weather;

/// <summary>
/// TAF decoding and the TAF timeline (research 14 B1 §3.4) on real forecasts recorded from aviationweather.gov on
/// 2026-10-14 (<c>Fixtures/Weather/Taf</c>, public domain).
/// </summary>
public class TafTests
{
    private static readonly DateTime Reference = new(2026, 10, 14, 20, 0, 0, DateTimeKind.Utc);

    private static TafReport Taf(string station)
    {
        string text = File.ReadAllText(Grib2Tests.FixturePath("Taf", "awc-taf-2026-10-14.txt"));
        foreach (var part in text.Split("TAF ", StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.TrimStart().StartsWith(station, StringComparison.Ordinal))
                return TafParser.Parse("TAF " + part, Reference);
        }
        throw new InvalidOperationException(station);
    }

    private static DateTime At(int day, int hour, int minute = 0) => new(2026, 10, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public void TafHeaderGroupsAndExtremesAreDecoded()
    {
        var sbgr = Taf("SBGR");
        Assert.Equal("SBGR", sbgr.Station);
        Assert.Equal(At(14, 15, 30), sbgr.Issued);
        Assert.Equal(At(14, 18), sbgr.ValidFrom);
        Assert.Equal(At(16, 0), sbgr.ValidTo);
        Assert.Equal(8, sbgr.Groups.Count);
        Assert.Equal(300, sbgr.Base.Wind!.Value.DirectionDeg);
        Assert.Equal(TafChange.Becoming, sbgr.Groups[0].Kind);
        Assert.Equal(TafChange.Temporary, sbgr.Groups[1].Kind);
        Assert.Equal(TafChange.Probable, sbgr.Groups[4].Kind);
        Assert.Equal(30, sbgr.Groups[4].Probability);
        Assert.Contains(sbgr.Temperatures, t => t.Maximum && t.TemperatureC == 27 && t.Time == At(14, 18));
        Assert.Contains(sbgr.Temperatures, t => !t.Maximum && t.TemperatureC == 18 && t.Time == At(15, 9));
        Assert.Empty(sbgr.Groups[5].Conditions.Weather); // NSW

        var kjfk = Taf("KJFK");
        Assert.Equal(7, kjfk.Groups.Count(g => g.Kind == TafChange.From) + 1);
        Assert.Equal(At(15, 1), kjfk.Groups.First(g => g.Kind == TafChange.From && g.Conditions.Wind!.Value.DirectionDeg == 320).Start);
        var eddf = Taf("EDDF");
        Assert.Contains(eddf.Groups, g => g.Kind == TafChange.Probable && g.Probability == 40 && g.Start == At(15, 1) && g.End == At(15, 8));
        foreach (var station in new[] { "EGLL", "KORD", "LFPG" })
            Assert.NotEmpty(Taf(station).Groups);
    }

    [Fact]
    public void TafTimelineFollowsFmBecmgTempo()
    {
        // FM: the change completes 10 min after its time (KJFK FM150100 32011KT after FM142100 27011KT).
        var jfk = new TafTimeline(Taf("KJFK"));
        Assert.Equal(270, jfk.At(At(15, 0, 59)).FromDirectionDeg, 6);
        Assert.Equal(320, jfk.At(At(15, 1, 10)).FromDirectionDeg, 6);
        var mid = jfk.At(At(15, 1, 5));
        var (e0, n0) = Vector(270, 11);
        var (e1, n1) = Vector(320, 11);
        Assert.Equal(0.5 * (e0 + e1), mid.WindEast, 9);
        Assert.Equal(0.5 * (n0 + n1), mid.WindNorth, 9);

        // BECMG: linear over its period (SBGR BECMG 1501/1504 10005KT after BECMG 1418/1420 26010KT).
        var gru = new TafTimeline(Taf("SBGR"));
        Assert.Equal(260, gru.At(At(15, 1)).FromDirectionDeg, 6);
        Assert.Equal(100, gru.At(At(15, 4)).FromDirectionDeg, 6);
        var b = gru.At(At(15, 2, 30));
        var (ea, na) = Vector(260, 10);
        var (eb, nb) = Vector(100, 5);
        Assert.Equal(0.5 * (ea + eb), b.WindEast, 9);
        Assert.Equal(0.5 * (na + nb), b.WindNorth, 9);
        Assert.Equal(10, gru.At(At(15, 1)).SpeedKt, 9);

        // TEMPO: spells of 20–40 min, at most half of the period, the same in two runs; inside a spell the temporary
        // conditions hold (EDDF TEMPO 1423/1509 1200 BCFG over CAVOK).
        var fra = new TafTimeline(Taf("EDDF"));
        var again = new TafTimeline(Taf("EDDF"));
        var (group, spells) = fra.TemporarySpells.First(s => s.Group.Kind == TafChange.Temporary);
        var spellsAgain = again.TemporarySpells.First(s => s.Group.Kind == TafChange.Temporary).Spells;
        Assert.Equal(spells, spellsAgain);
        Assert.NotEmpty(spells);
        var probable = fra.TemporarySpells.Where(s => s.Group.Kind == TafChange.Probable).SelectMany(s => s.Spells).ToList();
        double total = 0;
        foreach (var (start, end) in spells)
        {
            double minutes = (end - start).TotalMinutes;
            Assert.InRange(minutes, 20, 40);
            Assert.True(start >= group.Start && end <= group.End);
            total += minutes;
            var middle = start + (end - start) / 2;
            if (probable.Any(p => p.Start <= middle && middle <= p.End))
                continue; // the PROB40 fog may coincide: then it wins (applied after)
            Assert.Equal(1200, fra.At(middle).VisibilityM, 1e-6);
        }
        Assert.True(total <= 0.5 * (group.End - group.Start).TotalMinutes, $"{total} min of TEMPO");
        var outside = fra.At(group.Start.AddMinutes(1));
        Assert.Equal(10_000, outside.VisibilityM, 1e-6);
    }

    [Fact]
    public void TemperatureFollowsTxAndTn()
    {
        var lfpg = new TafTimeline(Taf("LFPG"));
        Assert.Equal(9, lfpg.TemperatureAt(At(15, 5))!.Value, 9);
        Assert.Equal(23, lfpg.TemperatureAt(At(15, 15))!.Value, 9);
        Assert.Equal(16, lfpg.TemperatureAt(At(15, 10))!.Value, 9);
        Assert.Null(lfpg.TemperatureAt(At(15, 20)));
    }

    private static (double East, double North) Vector(double fromDeg, double kt)
    {
        double r = fromDeg * Math.PI / 180, v = kt * Units.KnotsToMps;
        return (-Math.Sin(r) * v, -Math.Cos(r) * v);
    }
}
