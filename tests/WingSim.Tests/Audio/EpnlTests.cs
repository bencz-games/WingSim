using WingSim.Audio.Analysis;

namespace WingSim.Tests.Audio;

/// <summary>
/// The EPNL procedure (ICAO Annex 16 Vol. I App. 2; 14 CFR 36 App. A) against its defining values: 1 noy at 40 dB in
/// the 1 kHz band and a doubling every 10 dB (PNL 40 and 50 PNdB); the noy formulation continuous at its breakpoints
/// (Table A36-3); no tone correction on a smooth spectrum and F/3 for a 10 dB tone between 500 Hz and 5 kHz (Table
/// A36-2, steps 1–10); a level held for exactly 10 s has a duration correction of 0.
/// </summary>
public sealed class EpnlTests
{
    private static double[] Flat(double level) => Enumerable.Repeat(level, Epnl.Bands).ToArray();

    [Fact]
    public void NoyAndPnlFollowTheirDefinition()
    {
        int k1 = Epnl.BandFrequencies.ToList().IndexOf(1000);
        Assert.Equal(1.0, Epnl.Noy(k1, 40), 9);
        Assert.Equal(2.0, Epnl.Noy(k1, 50), 3);
        var spectrum = Flat(-50);
        spectrum[k1] = 40;
        Assert.Equal(40, Epnl.Pnl(spectrum), 6);
        spectrum[k1] = 50;
        Assert.Equal(50, Epnl.Pnl(spectrum), 3);
        Assert.Equal(0, Epnl.Noy(0, 10));
    }

    [Fact]
    public void NoyFormulationIsContinuous()
    {
        for (int b = 0; b < Epnl.Bands; b++)
        {
            for (double spl = 0; spl <= 130; spl += 0.25)
            {
                double below = Epnl.Noy(b, spl - 1e-6), above = Epnl.Noy(b, spl + 1e-6);
                if (below > 0.15)
                    Assert.True(Math.Abs(above / below - 1) < 0.04, $"band {b} at {spl} dB: {below:0.0000} → {above:0.0000}");
            }
        }
    }

    [Fact]
    public void ToneCorrectionFollowsTableA362()
    {
        Assert.Equal(0, Epnl.ToneCorrection(Flat(70), out int none));
        Assert.Equal(-1, none);
        var spectrum = Flat(70);
        int k2 = Epnl.BandFrequencies.ToList().IndexOf(2000);
        spectrum[k2] = 80;
        Assert.Equal(10.0 / 3, Epnl.ToneCorrection(spectrum, out int band), 6);
        Assert.Equal(k2, band);
        int k250 = Epnl.BandFrequencies.ToList().IndexOf(250);
        spectrum = Flat(70);
        spectrum[k250] = 82;
        Assert.Equal(12.0 / 6, Epnl.ToneCorrection(spectrum, out _), 6);
        Assert.Equal(2 * 2.0 / 3 - 1, Epnl.Factor(1000, 2), 9);
        Assert.Equal(20.0 / 3, Epnl.Factor(3150, 25), 9);
        Assert.Equal(0, Epnl.Factor(3150, 1.4));
    }

    [Fact]
    public void TenSecondsAtOneLevelHaveNoDurationCorrection()
    {
        var series = new List<double[]>();
        for (int k = 0; k < 40; k++)
            series.Add(k is >= 10 and < 30 ? Flat(85) : Flat(40));
        var r = Epnl.Compute(series);
        Assert.Equal(0, r.DurationDb, 2);
        Assert.Equal(r.PnltmDb, r.EpnlDb, 2);
        Assert.Equal(10, r.DurationSeconds, 9);
    }
}
