namespace WingSim.Aircraft.Lighting;

/// <summary>
/// Timing of a flashing light (anti-collision beacon or strobe): a cycle of <see cref="Count"/> trapezoidal
/// pulses repeated <see cref="PerMinute"/> times a minute. FAR 25.1401(e) requires 40–100 cycles per
/// minute; FAR 25.1401(f) rates a flash by its effective intensity (Blondel–Rey with a = 0.2 s, see
/// <see cref="EffectiveIntensityRatio"/>): a short, very bright flash looks as bright as a steady light of
/// much lower intensity, which is why strobes have peaks of thousands of candela.
/// </summary>
public sealed class FlashPattern
{
    /// <summary>Visual integration constant of the Blondel–Rey law used by FAR 25.1401(f), s.</summary>
    public const double BlondelRey = 0.2;

    public FlashPattern(double perMinute, double pulse, int count = 1, double gap = 0, double phase = 0, double rise = 0)
    {
        if (perMinute <= 0 || pulse <= 0 || count < 1 || gap < 0 || rise < 0 || 2 * rise > pulse)
            throw new ArgumentException("Flash: perMinute > 0, pulse > 0, count ≥ 1, gap ≥ 0, 0 ≤ rise ≤ pulse / 2.");
        PerMinute = perMinute;
        Pulse = pulse;
        Count = count;
        Gap = gap;
        Phase = phase - Math.Floor(phase);
        Rise = rise;
        if (Count * Pulse + (Count - 1) * Gap > Period)
            throw new ArgumentException("Flash: the pulses do not fit in one cycle.");
        EffectiveIntensityRatio = ComputeEffectiveRatio();
    }

    public double PerMinute { get; }
    public double Pulse { get; }
    public int Count { get; }
    public double Gap { get; }
    public double Phase { get; }
    public double Rise { get; }

    /// <summary>Cycle length, s.</summary>
    public double Period => 60 / PerMinute;

    /// <summary>Fraction of the time the light is on (counting the ramps as half on).</summary>
    public double DutyCycle => Count * (Pulse - Rise) / Period;

    /// <summary>
    /// FAR 25.1401(f) effective intensity per unit peak intensity: max over t₁ &lt; t₂ of
    /// ∫ I dt / (0.2 + t₂ − t₁) for I(t) = <see cref="Level"/>. A rectangular pulse of d seconds gives d / (0.2 + d).
    /// </summary>
    public double EffectiveIntensityRatio { get; }

    /// <summary>Relative intensity (0…1) at time <paramref name="seconds"/> of a free-running clock.</summary>
    public double Level(double seconds)
    {
        double period = Period;
        double t = seconds / period + Phase;
        t = (t - Math.Floor(t)) * period;
        for (int k = 0; k < Count; k++)
        {
            double start = k * (Pulse + Gap);
            double u = t - start;
            if (u < 0)
                break;
            if (u < Pulse)
                return Rise > 0 ? Math.Min(1, Math.Min(u, Pulse - u) / Rise) : 1;
        }
        return 0;
    }

    /// <summary>
    /// Mean relative intensity over [<paramref name="from"/>, <paramref name="to"/>] (a frame's exposure),
    /// exact for the piecewise-linear pulses: a 1 ms xenon flash still lands in one frame with its whole
    /// energy, whatever the frame rate.
    /// </summary>
    public double MeanLevel(double from, double to)
    {
        double span = to - from;
        return span <= 1e-9 ? Level(to) : (Energy(to) - Energy(from)) / span;
    }

    /// <summary>∫₀ᵗ Level dt' (relative intensity × seconds) from the clock origin, continuous in t.</summary>
    private double Energy(double seconds)
    {
        double period = Period;
        double x = seconds / period + Phase;
        double cycles = Math.Floor(x);
        double tau = (x - cycles) * period;
        double perPulse = Pulse - Rise;
        double energy = cycles * Count * perPulse;
        for (int k = 0; k < Count; k++)
        {
            double u = tau - k * (Pulse + Gap);
            if (u <= 0)
                break;
            energy += PulseEnergy(Math.Min(u, Pulse));
        }
        return energy;
    }

    /// <summary>Integral of one trapezoidal pulse from its start to <paramref name="u"/> ≤ <see cref="Pulse"/>.</summary>
    private double PulseEnergy(double u)
    {
        double r = Rise;
        if (r <= 0)
            return u;
        if (u <= r)
            return u * u / (2 * r);
        if (u <= Pulse - r)
            return r / 2 + (u - r);
        double left = Pulse - u;
        return Pulse - r - left * left / (2 * r);
    }

    private double ComputeEffectiveRatio()
    {
        // Brute force over a 0.5 ms grid of one cycle (prefix sums): max ∫ I / (0.2 + t2 − t1).
        double dt = Math.Min(5e-4, Pulse / 20);
        int n = (int)Math.Ceiling((Count * Pulse + (Count - 1) * Gap) / dt) + 2;
        var prefix = new double[n + 1];
        double origin = -Phase * Period; // the first pulse starts at t = 0 of the cycle
        for (int i = 0; i < n; i++)
            prefix[i + 1] = prefix[i] + Level(origin + (i + 0.5) * dt) * dt;
        double best = 0;
        for (int a = 0; a < n; a++)
        {
            for (int b = a + 1; b <= n; b++)
            {
                double e = (prefix[b] - prefix[a]) / (BlondelRey + (b - a) * dt);
                if (e > best)
                    best = e;
            }
        }
        return best;
    }
}
