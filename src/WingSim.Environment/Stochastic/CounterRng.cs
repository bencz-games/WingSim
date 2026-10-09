namespace WingSim.Environment.Stochastic;

/// <summary>
/// Counter-based (stateless) random numbers: every value is a pure function of
/// <c>(seed, stream, counter, channel)</c>. Unlike a sequential generator, the result does not depend
/// on how many numbers were drawn before, on call order between entities, on threads or on the step
/// size — which is what makes turbulence replayable bit for bit and independent of the number of
/// aircraft in the scenario (doc 03 §4.3, §10.2).
/// </summary>
/// <remarks>
/// The mixer is the SplitMix64 finaliser (Steele, Lea &amp; Flood, "Fast splittable pseudorandom number
/// generators", OOPSLA 2014; constants from Stafford's "Mix13"), a bijection on 64-bit words with full
/// avalanche. Chaining it over the four key words gives a keyed hash suitable for Monte-Carlo use
/// (it is not a cryptographic generator). Candidate for <c>WingSim.Core</c> once another layer needs it.
/// </remarks>
public static class CounterRng
{
    private const double TwoPi = 2.0 * Math.PI;
    private const double InvTwoPow53 = 1.0 / 9007199254740992.0;

    /// <summary>SplitMix64 finaliser: a 64-bit bijection with full avalanche.</summary>
    public static ulong Mix(ulong z)
    {
        z += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>Keyed 64-bit hash of the four key words.</summary>
    public static ulong Hash(ulong seed, ulong stream, ulong counter, ulong channel) =>
        Mix(Mix(Mix(Mix(seed) ^ stream) ^ counter) ^ channel);

    /// <summary>Uniform double in the open interval (0, 1), 53-bit resolution.</summary>
    public static double Uniform(ulong seed, ulong stream, ulong counter, ulong channel) =>
        ((Hash(seed, stream, counter, channel) >> 11) + 0.5) * InvTwoPow53;

    /// <summary>
    /// Standard normal deviate N(0, 1) by the Box–Muller transform of two uniforms drawn from the
    /// sub-channels <c>2·channel</c> and <c>2·channel + 1</c>.
    /// </summary>
    public static double Normal(ulong seed, ulong stream, ulong counter, ulong channel)
    {
        double u1 = Uniform(seed, stream, counter, channel * 2);
        double u2 = Uniform(seed, stream, counter, channel * 2 + 1);
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(TwoPi * u2);
    }
}
