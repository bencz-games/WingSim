using System.Numerics;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Stochastic;
using WingSim.Environment.Weather.Turbulence;
using Xunit.Abstractions;

namespace WingSim.Tests;

public class DrydenTurbulenceTests(ITestOutputHelper output)
{
    private const double Ft = Units.FeetToMeters;

    [Fact]
    public void TailOfExponentialIsAccurateForSmallArguments()
    {
        foreach (double x in new[] { 0.7, 1.5, 4.0 })
        {
            Assert.Equal(1 - Math.Exp(-x), DrydenTurbulence.TailOfExponential(1, x), 1e-15);
            Assert.Equal(1 - Math.Exp(-x) * (1 + x), DrydenTurbulence.TailOfExponential(2, x), 1e-15);
            Assert.Equal(1 - Math.Exp(-x) * (1 + x + x * x / 2), DrydenTurbulence.TailOfExponential(3, x), 1e-15);
        }
        // Leading terms x^n/n!·(1 − n·x/(n+1)…) at x = 1e-6 where the naive formula loses all digits.
        double s = 1e-6;
        double g1 = s - s * s / 2 + s * s * s / 6, g2 = s * s / 2 - s * s * s / 3, g3 = s * s * s / 6 - s * s * s * s / 8;
        Assert.Equal(g1, DrydenTurbulence.TailOfExponential(1, s), g1 * 1e-12);
        Assert.Equal(g2, DrydenTurbulence.TailOfExponential(2, s), g2 * 1e-11);
        Assert.Equal(g3, DrydenTurbulence.TailOfExponential(3, s), g3 * 1e-11);
        Assert.Equal(0.0, DrydenTurbulence.TailOfExponential(3, 0));
    }

    [Fact]
    public void CounterRngIsUniformAndNormal()
    {
        const int n = 200_000;
        double sum = 0, sum2 = 0, sum4 = 0;
        for (ulong i = 0; i < n; i++)
        {
            double x = CounterRng.Normal(42, 7, i, 3);
            sum += x;
            sum2 += x * x;
            sum4 += x * x * x * x;
        }
        Assert.Equal(0, sum / n, 0.01);
        Assert.Equal(1, sum2 / n, 0.015);
        Assert.Equal(3, sum4 / n, 0.08);   // kurtosis of a Gaussian
        Assert.Equal(CounterRng.Normal(1, 2, 3, 4), CounterRng.Normal(1, 2, 3, 4));
        Assert.NotEqual(CounterRng.Normal(1, 2, 3, 4), CounterRng.Normal(1, 3, 3, 4));
    }

    /// <summary>
    /// Ensemble of independent streams: the stationary variance must be σ² exactly, for any V, L and dt —
    /// including dt ≫ τ where an Euler discretisation (JSBSim ttMilspec) is unstable.
    /// </summary>
    [Theory]
    [InlineData(70, 533, 1.0 / 240)]     // approach speed, 1750 ft scale, 240 Hz
    [InlineData(230, 533, 1.0 / 60)]     // cruise, 60 Hz
    [InlineData(70, 30, 1.0 / 120)]      // low altitude, small L
    [InlineData(250, 3, 1.0 / 30)]       // dt/τ ≈ 2.8
    [InlineData(0, 100, 1.0 / 240)]      // parked: V floored at 5 m/s
    public void StationaryVarianceIsExactForAnyAirspeedScaleAndStep(double v, double length, double dt)
    {
        const int streams = 20_000, steps = 30;
        var p = new TurbulenceParameters(2.0, 1.5, 1.0, length, length * 0.8, length * 0.5);
        const double b = 35.92;
        double su = 0, sv = 0, sw = 0, sp = 0, mw = 0;
        var turb = new DrydenTurbulence(seed: 99);
        for (int s = 0; s < streams; s++)
        {
            turb.Stream = (ulong)s;
            turb.Reset();
            for (int k = 0; k < steps; k++)
                turb.Step(dt, new Vec3d(v, 0, 0), p, b);
            su += turb.Ug * turb.Ug;
            sv += turb.Vg * turb.Vg;
            sw += turb.Wg * turb.Wg;
            sp += turb.Pg * turb.Pg;
            mw += turb.Wg;
        }
        double sigmaP = DrydenTurbulence.SigmaP(p.SigmaW, p.LengthW, b);
        output.WriteLine($"V={v} L={length} dt={dt:F5}: var u/σ²={su / streams / 4:F4} v={sv / streams / 2.25:F4} w={sw / streams:F4} p={sp / streams / (sigmaP * sigmaP):F4}");
        // Standard error of a variance estimate with N = 20000 samples is √(2/N) = 1 %.
        Assert.Equal(1.0, su / streams / 4.0, 0.035);
        Assert.Equal(1.0, sv / streams / 2.25, 0.035);
        Assert.Equal(1.0, sw / streams, 0.035);
        Assert.Equal(1.0, sp / streams / (sigmaP * sigmaP), 0.035);
        Assert.Equal(0.0, mw / streams, 0.025);
    }

    /// <summary>Autocorrelation against the Dryden closed forms R_u = e^(−ξ/L), R_w = (1 − ξ/2L)e^(−ξ/L).</summary>
    [Fact]
    public void AutocorrelationMatchesDryden()
    {
        const int n = 400_000;
        const double v = 100, length = 100, dt = 0.02;   // ρ = V·dt/L = 0.02
        var p = new TurbulenceParameters(1, 1, 1, length, length, length);
        var u = new double[n];
        var w = new double[n];
        var turb = new DrydenTurbulence(seed: 7);
        for (int k = 0; k < n; k++)
        {
            turb.Step(dt, new Vec3d(v, 0, 0), p, 0);
            u[k] = turb.Ug;
            w[k] = turb.Wg;
        }
        foreach (double xiOverL in new[] { 0.25, 0.5, 1.0, 2.0 })
        {
            int lag = (int)Math.Round(xiOverL * length / (v * dt));
            double ru = Autocorrelation(u, lag), rw = Autocorrelation(w, lag);
            double ruTheory = Math.Exp(-xiOverL), rwTheory = (1 - xiOverL / 2) * Math.Exp(-xiOverL);
            output.WriteLine($"ξ/L={xiOverL}: R_u {ru:F4} (theory {ruTheory:F4}), R_w {rw:F4} (theory {rwTheory:F4})");
            Assert.Equal(ruTheory, ru, 0.04);
            Assert.Equal(rwTheory, rw, 0.04);
        }
    }

    /// <summary>
    /// Welch PSD of u_g and w_g against the analytic Dryden spectra (aliased for the sample rate, which is
    /// what an exact discretisation reproduces) over three decades of ωτ.
    /// </summary>
    [Fact]
    public void PowerSpectralDensityMatchesDryden()
    {
        const int segment = 32768, segments = 64;
        const double v = 100, length = 100, dt = 0.05;    // τ = 1 s, ρ = 0.05, Nyquist ωτ = 62.8
        const double sigma = 1.5;
        var p = new TurbulenceParameters(sigma, sigma, sigma, length, length, length);
        var turb = new DrydenTurbulence(seed: 2024);
        int n = segment * segments / 2 + segment / 2;     // 50 % overlap
        var u = new double[n];
        var w = new double[n];
        for (int k = 0; k < n; k++)
        {
            turb.Step(dt, new Vec3d(v, 0, 0), p, 0);
            u[k] = turb.Ug;
            w[k] = turb.Wg;
        }
        var psdU = Welch(u, segment, dt);
        var psdW = Welch(w, segment, dt);
        double tau = length / v, ws = 2 * Math.PI / dt, dOmega = 2 * Math.PI / (segment * dt);

        double PhiU(double om) => sigma * sigma * 2 * tau / Math.PI / (1 + om * om * tau * tau);
        double PhiW(double om) => sigma * sigma * tau / Math.PI * (1 + 3 * om * om * tau * tau) / Math.Pow(1 + om * om * tau * tau, 2);
        double Aliased(Func<double, double> phi, double om)
        {
            double s = 0;
            for (int k = -200; k <= 200; k++)
                s += phi(Math.Abs(om + k * ws));
            return s;
        }

        foreach (double omTau in new[] { 0.03, 0.1, 0.3, 1, 3, 10, 30 })
        {
            double om = omTau / tau;
            int lo = (int)Math.Floor(om * 0.85 / dOmega), hi = (int)Math.Ceiling(om * 1.15 / dOmega);
            double eu = 0, ew = 0, tu = 0, tw = 0;
            for (int j = lo; j <= hi; j++)
            {
                eu += psdU[j];
                ew += psdW[j];
                tu += Aliased(PhiU, j * dOmega);
                tw += Aliased(PhiW, j * dOmega);
            }
            output.WriteLine($"ωτ={omTau,5}: Φu est/theory = {eu / tu:F3}, Φw est/theory = {ew / tw:F3}  (bins {hi - lo + 1})");
            Assert.InRange(eu / tu, 0.85, 1.15);
            Assert.InRange(ew / tw, 0.85, 1.15);
        }
    }

    [Fact]
    public void SameSeedIsBitIdenticalAndStreamsDiffer()
    {
        var p = new TurbulenceParameters(2, 2, 2, 300, 300, 300);
        var a = new DrydenTurbulence(5, 1);
        var b = new DrydenTurbulence(5, 1);
        var c = new DrydenTurbulence(5, 2);
        for (int k = 0; k < 1000; k++)
        {
            var vel = new Vec3d(80, 10 * Math.Sin(k * 0.01), 0);
            a.Step(1.0 / 240, vel, p, 35.92);
            b.Step(1.0 / 240, vel, p, 35.92);
            c.Step(1.0 / 240, vel, p, 35.92);
            Assert.Equal(a.VelocityNed, b.VelocityNed);
            Assert.Equal(a.AngularRateNed, b.AngularRateNed);
        }
        Assert.NotEqual(a.VelocityNed, c.VelocityNed);
    }

    [Fact]
    public void RotationalGustSignsFollowTheFrozenField()
    {
        // H_q = −(s/V)/(1 + τ_q s)·H_w means q_g = −(1/V)·d/dt[lowpass_τq(w_g)], τ_q = 4b/(πV); likewise
        // r_g = +(1/V)·d/dt[lowpass_τr(v_g)], τ_r = 3b/(πV). Rebuild both with an independent fine Euler lag.
        var p = new TurbulenceParameters(1, 1, 1, 100, 100, 100);
        var turb = new DrydenTurbulence(3);
        const double dt = 1.0 / 240, v = 70, b = 35.92;
        double tauQ = 4 * b / (Math.PI * v), tauR = 3 * b / (Math.PI * v);
        double cq = 0, cr = 0, nq = 0, nr = 0, nd = 0, nd2 = 0;
        double zq = 0, zr = 0;
        for (int k = 0; k < 100_000; k++)
        {
            double wPrev = turb.Wg, vPrev = turb.Vg;
            turb.Step(dt, new Vec3d(v, 0, 0), p, b);
            if (k == 0)
            {
                zq = turb.Wg;
                zr = turb.Vg;
                continue;
            }
            // Sub-stepped lag with the input interpolated linearly across the step.
            double zqOld = zq, zrOld = zr;
            const int sub = 50;
            for (int i = 0; i < sub; i++)
            {
                double f = (i + 0.5) / sub;
                zq += (wPrev + f * (turb.Wg - wPrev) - zq) * dt / sub / tauQ;
                zr += (vPrev + f * (turb.Vg - vPrev) - zr) * dt / sub / tauR;
            }
            double q = -(zq - zqOld) / dt / v, r = (zr - zrOld) / dt / v;
            if (k < 2000)
                continue;  // let the independent lag forget its start
            cq += turb.Qg * q;
            cr += turb.Rg * r;
            nq += turb.Qg * turb.Qg;
            nr += turb.Rg * turb.Rg;
            nd += q * q;
            nd2 += r * r;
        }
        double corrQ = cq / Math.Sqrt(nq * nd), corrR = cr / Math.Sqrt(nr * nd2);
        output.WriteLine($"corr(q_g, −ż_q/V) = {corrQ:F5}, corr(r_g, ż_r/V) = {corrR:F5}, rms ratio q {Math.Sqrt(nq / nd):F4} r {Math.Sqrt(nr / nd2):F4}");
        Assert.True(corrQ > 0.99);   // residual: step-average vs end-of-step derivative
        Assert.True(corrR > 0.99);
        Assert.Equal(1, Math.Sqrt(nq / nd), 0.01);
        Assert.Equal(1, Math.Sqrt(nr / nd2), 0.01);
    }

    [Fact]
    public void ScaleLengthsAndIntensitiesFollowMilF8785C()
    {
        // Low altitude, 500 ft AGL, moderate (W20 = 30 kt nominal).
        var moderate = TurbulenceSettings.Moderate;
        var low = TurbulenceIntensity.Compute(moderate, 500 * Ft, 500 * Ft, 0);
        double k = 0.177 + 0.000823 * 500;
        double sigmaW = 0.1 * 30 * Units.KnotsToMps;
        Assert.Equal(500 * Ft, low.LengthW, 1e-9);
        Assert.Equal(500 / Math.Pow(k, 1.2) * Ft, low.LengthU, 1e-9);
        Assert.Equal(sigmaW, low.SigmaW, 1e-12);
        Assert.Equal(sigmaW / Math.Pow(k, 0.4), low.SigmaU, 1e-12);
        Assert.Equal(low.SigmaU, low.SigmaV);

        // Medium/high altitude: L = 1750 ft and the POE table (moderate at 7500 ft = 10.1 ft/s).
        var high = TurbulenceIntensity.Compute(moderate, 7500 * Ft, 7500 * Ft, 0);
        Assert.Equal(1750 * Ft, high.LengthW, 1e-9);
        Assert.Equal(10.1 * Ft, high.SigmaW, 1e-9);
        Assert.Equal(23.6 * Ft, TurbulenceIntensity.ProbabilityOfExceedanceSigma(6, 7500 * Ft), 1e-12);
        Assert.Equal(0.5 * (6.6 + 5.0) * Ft, TurbulenceIntensity.ProbabilityOfExceedanceSigma(4, 30000 * Ft), 1e-12);

        // Continuity at 1000 ft and 2000 ft.
        var a = TurbulenceIntensity.Compute(moderate, 1000 * Ft - 1e-6, 1000 * Ft, 0);
        var c = TurbulenceIntensity.Compute(moderate, 1000 * Ft + 1e-6, 1000 * Ft, 0);
        Assert.Equal(a.LengthU, c.LengthU, 1e-3);
        Assert.Equal(a.SigmaU, c.SigmaU, 1e-6);
        var d = TurbulenceIntensity.Compute(moderate, 2000 * Ft - 1e-6, 2000 * Ft, 0);
        var e = TurbulenceIntensity.Compute(moderate, 2000 * Ft + 1e-6, 2000 * Ft, 0);
        Assert.Equal(d.SigmaW, e.SigmaW, 1e-6);

        // Off means off.
        Assert.True(TurbulenceIntensity.Compute(TurbulenceSettings.Off, 5000, 5000, 20).IsZero);

        // EDR mapping: σ ≈ 1.12·EDR·762^⅓ ≈ 10.2·EDR.
        Assert.Equal(2.04, TurbulenceIntensity.SigmaFromEdr(0.2), 0.02);
    }

    [Fact]
    public void SteppingDoesNotAllocate()
    {
        var p = new TurbulenceParameters(2, 2, 2, 300, 300, 300);
        var turb = new DrydenTurbulence(5, 1);
        // Warm up past tiered JIT / OSR recompilation, which can allocate on this thread mid-loop.
        for (int k = 0; k < 10_000; k++)
            turb.Step(1.0 / 240, new Vec3d(80, 0, 0), p, 35.92);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int k = 0; k < 10_000; k++)
            turb.Step(1.0 / 240, new Vec3d(80, 0, 0), p, 35.92);
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }

    private static double Autocorrelation(double[] x, int lag)
    {
        double mean = 0;
        foreach (double v in x) mean += v;
        mean /= x.Length;
        double c0 = 0, cl = 0;
        for (int i = 0; i < x.Length; i++)
            c0 += (x[i] - mean) * (x[i] - mean);
        for (int i = 0; i + lag < x.Length; i++)
            cl += (x[i] - mean) * (x[i + lag] - mean);
        return cl / (x.Length - lag) / (c0 / x.Length);
    }

    /// <summary>One-sided PSD (per rad/s) by Welch's method, Hann window, 50 % overlap.</summary>
    private static double[] Welch(double[] x, int segment, double dt)
    {
        var window = new double[segment];
        double wss = 0;
        for (int i = 0; i < segment; i++)
        {
            window[i] = 0.5 * (1 - Math.Cos(2 * Math.PI * i / segment));
            wss += window[i] * window[i];
        }
        var psd = new double[segment / 2];
        var buffer = new Complex[segment];
        int count = 0;
        for (int start = 0; start + segment <= x.Length; start += segment / 2)
        {
            for (int i = 0; i < segment; i++)
                buffer[i] = new Complex(x[start + i] * window[i], 0);
            Fft(buffer);
            for (int j = 0; j < segment / 2; j++)
                psd[j] += 2 * dt / (2 * Math.PI) * (buffer[j].Real * buffer[j].Real + buffer[j].Imaginary * buffer[j].Imaginary) / wss;
            count++;
        }
        for (int j = 0; j < psd.Length; j++)
            psd[j] /= count;
        return psd;
    }

    /// <summary>In-place iterative radix-2 FFT.</summary>
    private static void Fft(Complex[] a)
    {
        int n = a.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j ^= bit;
            if (i < j)
                (a[i], a[j]) = (a[j], a[i]);
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len;
            var wl = new Complex(Math.Cos(ang), Math.Sin(ang));
            for (int i = 0; i < n; i += len)
            {
                var w = Complex.One;
                for (int k = 0; k < len / 2; k++)
                {
                    var t = a[i + k + len / 2] * w;
                    a[i + k + len / 2] = a[i + k] - t;
                    a[i + k] += t;
                    w *= wl;
                }
            }
        }
    }
}
