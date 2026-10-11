using WingSim.Environment.Surface;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Metar;
using Xunit;

namespace WingSim.Tests;

/// <summary>METAR decoding against real reports (aviationweather.gov, 2026-10-10) and the hard cases of the format.</summary>
public class MetarParserTests
{
    /// <summary>Real reports from around the world, fetched from aviationweather.gov on 2026-10-10.</summary>
    public static readonly string[] Corpus =
    [
        "METAR BIKF 101900Z 22003KT 9999 FEW025 OVC100 06/02 Q1008",
        "METAR CYUL 101900Z VRB05KT 30SM FEW250 13/00 A3044 RMK CI2 SLP312",
        "METAR CYYC 101900Z 35027G33KT 30SM BKN026 OVC050 04/M04 A2994 RMK SC6SC2 SLP175",
        "METAR CYYZ 101900Z 09010G16KT 15SM FEW080 BKN220 BKN260 15/07 A3036 RMK AC1CS4CI2 HALO SLP285",
        "METAR DNMM 091600Z 16007KT 9999 FEW013 30/24 Q1013 NOSIG",
        "METAR EDDF 101850Z AUTO 21006KT CAVOK 12/06 Q1012 NOSIG",
        "METAR EFHK 101850Z 06009KT 9999 -SHRA FEW020 SCT035 BKN040CB 05/03 Q1001 TEMPO 7000 SHRA BKN012 SCT040CB",
        "METAR EHAM 101855Z 27016KT 9999 -SHRA FEW024 SCT032CB 13/08 Q1007 RESHRA TEMPO 28020G30KT 7000 SHRA",
        "METAR ENGM 101850Z 02011KT 9999 -RA FEW011 BKN024 02/01 Q1002 TEMPO BKN014",
        "METAR ENTC 101850Z 08003KT 9999 SCT053 02/M03 Q1014 RMK WIND 2600FT 05012KT",
        "METAR ESSA 101850Z 05005KT 9999 FEW035 BKN049 05/04 Q1001 NOSIG",
        "METAR ESSB 101850Z AUTO 09003KT 9999 BKN036/// OVC072/// 07/06 Q1001",
        "METAR FACT 101900Z 15004KT CAVOK 15/12 Q1017 NOSIG",
        "METAR FAOR 101900Z 08003KT 020V120 6000 RA NSC 15/14 Q1032 NOSIG",
        "METAR HECA 101900Z 01015KT 6000 NSC 23/12 Q1014 NOSIG",
        "METAR KBOS 101854Z 30009KT 10SM BKN250 16/00 A3043 RMK AO2 SLP305 T01610000",
        "METAR KDEN 101853Z VRB05KT 10SM FEW100 FEW130 SCT220 27/01 A2984 RMK AO2 SLP021 T02670006",
        "METAR KDTW 101853Z 12008KT 10SM BKN180 OVC250 21/11 A3024 RMK AO2 SLP239 T02060106 $",
        "METAR KJFK 101851Z 15008KT 10SM FEW070 FEW150 BKN250 20/07 A3044 RMK AO2 SLP306 T02000067",
        "METAR KLAX 101853Z 22010KT 10SM FEW010 SCT190 BKN240 BKN290 25/18 A2968 RMK AO2 PRESRR SLP047 T02500183 $",
        "METAR KMIA 101853Z COR 15010G21KT 10SM SCT030 BKN250 32/24 A2999 RMK AO2 SLP154 T03220244 $",
        "METAR KMSP 101853Z 19014G27KT 10SM CLR 31/11 A2973 RMK AO2 PK WND 17027/1851 SLP064 T03110111",
        "METAR KORD 101851Z 19013G19KT 10SM BKN250 27/09 A3007 RMK AO2 SLP179 T02670089 $",
        "METAR KSEA 101853Z 29005KT 10SM FEW034 FEW041 OVC060 11/07 A2986 RMK AO2 SLP117 T01060072",
        "METAR KSFO 101856Z 25016G23KT 10SM FEW006 SCT023 17/09 A2970 RMK AO2 SLP056 T01720094 $",
        "METAR LEMD 101900Z 23004KT 210V280 CAVOK 21/07 Q1018 NOSIG",
        "METAR LFPG 101900Z 27006KT CAVOK 13/07 Q1016 NOSIG",
        "METAR LIRF 101850Z 04002KT CAVOK 18/16 Q1010 NOSIG",
        "METAR LOWW 101850Z 28009KT 9999 FEW040 15/11 Q1012 NOSIG",
        "METAR LPPT 101900Z 31011KT CAVOK 20/12 Q1018 NOSIG",
        "METAR LSZH 101850Z 28008KT 9999 FEW015 SCT040 12/09 Q1016 NOSIG",
        "METAR LTFM 101850Z 15007KT CAVOK 21/08 Q1014 NOSIG",
        "METAR MMMX 101844Z 18004KT 12SM BKN020TCU BKN080 21/12 A3027 NOSIG RMK 8/230 ISOL CI OCNL DROPS",
        "METAR NZAA 101900Z AUTO 01006KT 9999 BKN035/// 16/15 Q1023",
        "METAR OMDB 101900Z 01004KT 330V060 CAVOK 33/26 Q1010 NOSIG",
        "METAR PAFA 101853Z 03005KT 10SM BKN075 04/M05 A2980 RMK AO2 SLP098 PRSNT WX VCSH W T00441050 $",
        "METAR PANC 101853Z 14016G35KT 10SM -RA FEW045 BKN070 OVC080 08/02 A2988 RMK AO2 PK WND 13036/1805 RAB46 SLP120 P0000 T00830017",
        "METAR PHNL 101853Z 05009KT 10SM FEW028 FEW034 28/22 A2998 RMK AO2 SLP153 T02780217 $",
        "METAR RJTT 101900Z 36012KT 9999 FEW040 20/16 Q1018 NOSIG",
        "METAR RKSI 101900Z 10002KT CAVOK 16/14 Q1019 NOSIG",
        "METAR SAEZ 101900Z 20005KT 5000 -DZ BKN014 OVC020 15/13 Q1021 NOSIG",
        "METAR SBBR 101900Z 09006KT 060V140 9999 FEW045 34/03 Q1016",
        "METAR SBCT 101900Z 22007KT 140V270 9999 SCT035 FEW040TCU BKN100 24/16 Q1018",
        "METAR SBFL 101900Z 07004KT 040V100 9999 BKN037 20/18 Q1014",
        "METAR SBGR 101900Z 22004KT 9999 BKN049 FEW050TCU 30/17 Q1017",
        "METAR SBPA 101900Z 24007KT 200V280 9999 BKN025 22/16 Q1015",
        "METAR SBRJ 101900Z 19017KT 9000 FEW007 SCT011 BKN030 26/23 Q1013",
        "METAR SBSP 101900Z 21010KT 9999 BKN046 29/16 Q1018",
        "METAR SCEL 101900Z 22006KT 170V260 9999 BKN150 BKN170 21/11 Q1014 NOSIG",
        "METAR SKBO 101900Z 25009KT 200V280 9999 VCSH FEW005 SCT030 BKN050 17/13 Q1027 TEMPO DZ RMK VCSH/SE",
        "METAR UHWW 101900Z 34004MPS 9999 NSC 10/05 Q1022 R25L/0///72 NOSIG RMK QFE765",
        "METAR UNNT 101900Z 22003MPS CAVOK 03/02 Q1027 R25/CLRD// R34/CLRD// NOSIG RMK QFE760/1014",
        "METAR UUEE 101900Z 24005MPS CAVOK 08/04 Q1010 R24L/CLRD62 R24C/CLRD62 NOSIG",
        "METAR VHHH 101900Z 08006KT 9999 FEW020 26/22 Q1015 NOSIG",
        "METAR VIDP 101900Z 11010KT 3500 HZ NSC 26/22 Q1013 NOSIG",
        "METAR VTBS 101900Z 08004KT 030V130 9999 FEW020 29/24 Q1010 NOSIG",
        "METAR WSSS 101900Z 35002KT 4000 HZ FEW016 BKN280 27/25 Q1009 NOSIG",
        "METAR YSSY 101900Z 19011KT 9999 FEW044 18/16 Q1018",
        "METAR ZBAA 101900Z 03001MPS 7000 NSC 12/11 Q1021 NOSIG",
        "METAR EGLL 101850Z AUTO 27014KT 9999 NCD 12/04 Q1013",
    ];

    public static TheoryData<string> CorpusData()
    {
        var data = new TheoryData<string>();
        foreach (var m in Corpus)
            data.Add(m);
        return data;
    }

    [Theory]
    [MemberData(nameof(CorpusData))]
    public void EveryRealReportDecodesCompletely(string raw)
    {
        var r = MetarParser.Parse(raw);
        Assert.Empty(r.Unparsed);
        Assert.Equal(4, r.Station.Length);
        Assert.NotNull(r.Wind);
        Assert.NotNull(r.Visibility);
        Assert.NotNull(r.TemperatureC);
        Assert.NotNull(r.QnhHpa);
        Assert.InRange(r.QnhHpa!.Value, 990, 1040);
        // And every report maps to a buildable weather.
        var scenario = MetarScenarioBuilder.Build(r);
        var snapshot = WeatherScenarioMapper.Build(scenario, 600);
        Assert.True(snapshot.Atmosphere.Sample(600).Density > 0.9);
    }

    [Fact]
    public void IcaoReportWithVariationRvrWeatherAndRunwayState()
    {
        var r = MetarParser.Parse("METAR EDDM 101820Z 26012G25KT 230V290 0350 R26L/0400V0600U R26R/P1500N +TSRAGR FEW008 BKN015CB OVC030 M01/M02 Q0998 RERA WS R26L R26L/590230 TEMPO 0800 FG");
        Assert.Equal("EDDM", r.Station);
        Assert.Equal((10, 18, 20), r.Time);
        Assert.Equal(260, r.Wind!.Value.DirectionDeg);
        Assert.Equal(12, r.Wind.Value.SpeedKt);
        Assert.Equal(25, r.Wind.Value.GustKt);
        Assert.Equal(230, r.Wind.Value.VariableFromDeg);
        Assert.Equal(290, r.Wind.Value.VariableToDeg);
        Assert.Equal(350, r.Visibility!.Value.Meters);
        Assert.Equal(2, r.RunwayVisualRanges.Count);
        Assert.Equal(400, r.RunwayVisualRanges[0].Meters);
        Assert.Equal(600, r.RunwayVisualRanges[0].VariableMaxMeters);
        Assert.Equal(RvrTendency.Up, r.RunwayVisualRanges[0].Tendency);
        Assert.True(r.RunwayVisualRanges[1].AboveMaximum);
        var wx = Assert.Single(r.Weather);
        Assert.Equal(WeatherIntensity.Heavy, wx.Intensity);
        Assert.Equal("TS", wx.Descriptor);
        Assert.True(wx.Has("RA") && wx.Has("GR"));
        Assert.True(r.Thunderstorm);
        Assert.Equal(3, r.Clouds.Count);
        Assert.True(r.Clouds[1].Cumulonimbus);
        Assert.Equal(1500, r.Clouds[1].BaseFt);
        Assert.Equal(-1, r.TemperatureC);
        Assert.Equal(-2, r.DewPointC);
        Assert.Equal(998, r.QnhHpa);
        Assert.Single(r.RecentWeather);
        Assert.Equal("26L", Assert.Single(r.WindShear));
        var state = Assert.Single(r.RunwayStates);
        Assert.Equal(5, state.Deposit);       // wet snow
        Assert.Equal(100, state.ExtentPct);   // 51–100 %
        Assert.Equal(2, state.DepthMm);
        Assert.Equal(0.30, state.FrictionCoefficient!.Value, 6);
        Assert.StartsWith("TEMPO", r.Trend, StringComparison.Ordinal);
        Assert.Empty(r.Unparsed);
    }

    [Fact]
    public void UsReportWithFractionalMilesFeetRvrAndRemarks()
    {
        var r = MetarParser.Parse("SPECI KORD 101856Z 04012KT 1 1/2SM R10L/2400V4000FT/D -SN BR OVC008 M02/M03 A2992 RMK AO2 SLP138 T10221033");
        Assert.Equal("SPECI", r.ReportType);
        Assert.Equal(1.5 * 1609.344, r.Visibility!.Value.Meters, 3);
        Assert.Equal(2400 * 0.3048, r.RunwayVisualRanges[0].Meters, 3);
        Assert.Equal(RvrTendency.Down, r.RunwayVisualRanges[0].Tendency);
        Assert.Equal(2, r.Weather.Count);
        Assert.Equal(-2.2, r.TemperatureC!.Value, 6); // T-group tenths override the whole degrees
        Assert.Equal(-3.3, r.DewPointC!.Value, 6);
        Assert.Equal(29.92, r.AltimeterInHg!.Value, 6);
        Assert.Equal(1013.2, r.QnhHpa!.Value, 1);
        Assert.Equal(1013.8, r.SeaLevelPressureHpa!.Value, 6);
        Assert.Empty(r.Unparsed);
    }

    [Fact]
    public void EdgeCases()
    {
        var calm = MetarParser.Parse("LFPO 101900Z 00000KT 0300 R25/0300N FG VV001 12/12 Q1020");
        Assert.True(calm.Wind!.Value.IsCalm);
        Assert.Equal(100, calm.VerticalVisibilityFt);
        Assert.Equal(300, calm.Visibility!.Value.Meters);

        var vrb = MetarParser.Parse("METAR LIRA 101900Z VRB02KT 9999 SCT030 18/12 Q1015");
        Assert.True(vrb.Wind!.Value.Variable);
        Assert.Null(vrb.Wind.Value.DirectionDeg);
        Assert.True(vrb.Visibility!.Value.AtLeast);

        var cavok = MetarParser.Parse("METAR LEBL 101900Z 18008KT CAVOK 22/14 Q1016 NOSIG");
        Assert.True(cavok.Cavok);
        Assert.Equal(NoCloudReason.Cavok, cavok.NoClouds);

        var nsc = MetarParser.Parse("METAR EGKK 101920Z 24010KT 9999 NSC 14/08 Q1014");
        Assert.Equal(NoCloudReason.NoSignificantCloud, nsc.NoClouds);

        var minus = MetarParser.Parse("METAR KLAX 101853Z 00000KT M1/4SM FG VV002 14/14 A2992");
        Assert.True(minus.Visibility!.Value.LessThan);
        Assert.Equal(0.25 * 1609.344, minus.Visibility.Value.Meters, 3);

        var mps = MetarParser.Parse("METAR UUWW 101900Z 18007G12MPS 9999 BKN020 M05/M08 Q1030 88290050");
        Assert.Equal(7 / 0.514444, mps.Wind!.Value.SpeedKt, 3);
        Assert.Equal(-5, mps.TemperatureC);
        Assert.Equal(-8, mps.DewPointC);
        var legacy = Assert.Single(mps.RunwayStates);
        Assert.Equal("88", legacy.Runway);
        Assert.Equal(2, legacy.Deposit);
        Assert.Equal(0.50, legacy.FrictionCoefficient!.Value, 6);

        var missing = MetarParser.Parse("METAR EGLL 101850Z AUTO /////KT //// // ////// ///// Q////");
        Assert.True(missing.Automatic);
        Assert.Null(missing.QnhHpa);
        Assert.Empty(missing.Unparsed);

        var nil = MetarParser.Parse("METAR LFLL 101900Z NIL");
        Assert.True(nil.Missing);

        Assert.Throws<FormatException>(() => MetarParser.Parse("NOT A REPORT"));
    }

    [Fact]
    public void CanadianCloudTypeRemarkSetsTheGenus()
    {
        var r = MetarParser.Parse(Corpus[3]); // CYYZ FEW080 BKN220 BKN260 RMK AC1CS4CI2
        Assert.Equal(3, r.CloudTypeRemarks.Count);
        var s = MetarScenarioBuilder.Build(r);
        Assert.Equal(CloudType.Altocumulus, s.Clouds[0].Type);
        Assert.Equal(CloudType.Cirrostratus, s.Clouds[1].Type);
        Assert.Equal(CloudType.Cirrus, s.Clouds[2].Type);
    }

    [Fact]
    public void ScenarioFromFogReport()
    {
        var s = MetarScenarioBuilder.Build(MetarParser.Parse("METAR LFPO 100630Z 00000KT 0300 R25/0300N FG VV001 08/08 Q1024"));
        Assert.True(s.RealWeather);
        Assert.NotNull(s.Fog);
        Assert.Equal(300, s.VisibilityM);
        Assert.Equal(300, s.RunwayVisualRangeM);
        Assert.Equal(0, s.SurfaceWind.SpeedKt);
        Assert.Empty(s.Clouds); // the vertical visibility of fog is the fog itself, not a cloud base
        var snapshot = WeatherScenarioMapper.Build(s, 100);
        // The RVR fixes the fog: the runway lights are seen at 300 m against a daytime background.
        Assert.InRange(snapshot.Medium.RunwayVisualRange(5_000), 290, 310);
        Assert.InRange(snapshot.Medium.VisibilityAt(102), 100, 300);
        Assert.True(snapshot.Medium.SurfaceWetness > 0);
    }

    [Fact]
    public void ScenarioFromThunderstormReport()
    {
        var s = MetarScenarioBuilder.Build(MetarParser.Parse("METAR SBGR 101900Z 24018G35KT 3000 +TSRA SCT020 FEW035CB BKN080 22/20 Q1006"));
        Assert.True(s.Thunderstorm);
        Assert.Equal(TurbulenceLevel.Moderate, s.Turbulence);
        Assert.Contains(s.Clouds, c => c.Type == CloudType.Cumulonimbus);
        Assert.Equal(PrecipitationType.Showers, s.Precipitation!.Type);
        Assert.Equal(PrecipitationIntensity.Heavy, s.Precipitation.Intensity);
        Assert.True(s.RunwayCondition.FromWeather);
        var snapshot = WeatherScenarioMapper.Build(s, 750);
        Assert.Equal(RunwayContaminant.StandingWater, snapshot.DefaultRunway.Lowest.Contaminant);
        Assert.Equal(2, snapshot.DefaultRunway.Lowest.Rwycc);
        Assert.Contains(snapshot.Clouds!.Volumetric.ToArray(), l => l.Type == CloudType.Cumulonimbus && l.TopMsl > 9_000);
    }

    [Fact]
    public void RunwayStateGroupSetsTheContaminant()
    {
        var s = MetarScenarioBuilder.Build(MetarParser.Parse("METAR ESSA 100650Z 36010KT 1200 SN BKN010 OVC025 M04/M06 Q1008 R01L/490230"));
        Assert.Equal(RunwayContaminant.DrySnow, s.RunwayCondition.Contaminant);
        Assert.Equal(2, s.RunwayCondition.DepthMm);
        Assert.Equal(PrecipitationType.Snow, s.Precipitation!.Type);
        var snapshot = WeatherScenarioMapper.Build(s, 40);
        Assert.Equal(5, snapshot.DefaultRunway.Lowest.Rwycc); // dry snow ≤ 3 mm
        Assert.True(snapshot.Medium.SnowCover > 0.4);
    }
}
