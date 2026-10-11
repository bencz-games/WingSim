namespace WingSim.World.Airports;

/// <summary>
/// Surface roughness felt by the landing gear: a deterministic random profile with the ISO 8608 road
/// spectrum, displacement PSD G(n) = G(n₀)·(n/n₀)⁻² (n₀ = 0.1 cycle/m), synthesised as a sum of sinusoids
/// over wavelengths 0.4–100 m (the band that excites gear and airframe: Houbolt 1950; FAA AC 150/5380-9,
/// "boeing bump"), with random phases fixed per surface so the same spot is the same bump every time.
/// The level comes from the International Roughness Index: G(n₀) ≈ (IRI / 0.78)² × 10⁻⁶ m³ [est], from
/// the usual ISO class ↔ IRI pairings (class A, very good, ≈ IRI 2; class C, poor, ≈ IRI 8).
/// <para>
/// Bumps are a function of the position along and across the surface; the two main gears (6 m apart)
/// see partly correlated profiles because each component's phase also varies slowly across. Mean zero:
/// the surface stays at its surveyed height on average. Not drawn (millimetres to a few centimetres).
/// </para>
/// </summary>
public static class SurfaceRoughness
{
    public const int Components = 24;
    private const double MinWavelength = 0.4, MaxWavelength = 100, ReferenceFrequency = 0.1;

    private static readonly double[] Frequency = new double[Components];   // cycles per metre
    private static readonly double[] Bandwidth = new double[Components];   // Δn of each component

    static SurfaceRoughness()
    {
        double n1 = 1 / MaxWavelength, n2 = 1 / MinWavelength;
        double ratio = Math.Pow(n2 / n1, 1.0 / Components);
        for (int k = 0; k < Components; k++)
        {
            double lo = n1 * Math.Pow(ratio, k), hi = lo * ratio;
            Frequency[k] = Math.Sqrt(lo * hi);
            Bandwidth[k] = hi - lo;
        }
    }

    /// <summary>Typical roughness of a surface, IRI m/km (well kept pavement, mown grass, gravel, dirt).</summary>
    public static double TypicalIri(PavementMaterial material) => material switch
    {
        PavementMaterial.Asphalt or PavementMaterial.Concrete => 1.5,
        PavementMaterial.Grass => 6,
        PavementMaterial.Gravel => 8,
        PavementMaterial.Water => 0,
        _ => 10,
    };

    /// <summary>ISO 8608 displacement PSD level at n₀ = 0.1 cycle/m for an IRI (m/km), m³ [est].</summary>
    public static double PsdLevel(double iri) => Math.Pow(iri / 0.78, 2) * 1e-6;

    /// <summary>
    /// Height offset (m) of the rough surface at (<paramref name="along"/>, <paramref name="across"/>) metres
    /// in the surface's own axes, for roughness <paramref name="iri"/> and a per-surface <paramref name="seed"/>.
    /// </summary>
    public static double Height(double along, double across, double iri, int seed)
    {
        if (iri <= 0)
            return 0;
        double g0 = PsdLevel(iri);
        double sum = 0;
        for (int k = 0; k < Components; k++)
        {
            double n = Frequency[k];
            double psd = g0 * (ReferenceFrequency / n) * (ReferenceFrequency / n);
            double amplitude = Math.Sqrt(2 * psd * Bandwidth[k]);
            uint h = Hash((uint)seed, (uint)k);
            double phase = (h & 0xFFFF) / 65536.0 * 2 * Math.PI;
            // Lateral variation: a wavelength across of 3–15 times the one along (bumps are wider than long).
            double lateral = n / (3 + 12 * ((h >> 16) & 0xFF) / 255.0);
            sum += amplitude * Math.Cos(2 * Math.PI * (n * along + lateral * across) + phase);
        }
        return sum;
    }

    /// <summary>RMS height of the profile for an IRI (all components), m.</summary>
    public static double Rms(double iri)
    {
        double g0 = PsdLevel(iri), var = 0;
        for (int k = 0; k < Components; k++)
        {
            double n = Frequency[k];
            var += g0 * (ReferenceFrequency / n) * (ReferenceFrequency / n) * Bandwidth[k];
        }
        return Math.Sqrt(var);
    }

    private static uint Hash(uint a, uint b)
    {
        uint h = a * 0x9E3779B1u ^ (b + 0x7F4A7C15u) * 0x85EBCA77u;
        h ^= h >> 15;
        h *= 0x2C1B3C6Du;
        h ^= h >> 12;
        h *= 0x297A2D39u;
        h ^= h >> 15;
        return h;
    }
}
