namespace WingSim.Engine.Graphics.Lights;

/// <summary>
/// Orders the frame's local lights for <c>ShadeSurface</c>: the table of <see cref="MaxLights"/> that the tiled culling
/// (<see cref="Lighting.LocalLightGrid"/>) culls per screen tile, ranked by how much light each can put on what the camera
/// sees, so when more lights can be seen than the table holds the most important ones stay. The score is
/// flux / (d² + d₀²), d the light's distance from the camera: within ~d₀ of the camera (the aircraft the camera looks at)
/// the brightest lamps win; far away, nearer lamps win, as for the lights of an airport. Lamps, apron floodlights and
/// pool bounces are ranked apart (<see cref="SelectTable"/>), so no lamp that can be seen is left out at an airport whose
/// masts outnumber the table (the A320's 17 lamps and the airport's near lights fit many times over). Allocation-free: a
/// partial insertion sort into the caller's span.
/// </summary>
public static class LocalLightBudget
{
    /// <summary>
    /// Lights in the frame's table (LightingDecl.hlsli: MAX_LOCAL_LIGHTS): constants every lit draw uploads, and the bits of
    /// a tile's mask (LocalLightGrid, two floats of 24 exact bits per mask). The shader loops over its tile's share.
    /// </summary>
    public const int MaxLights = 40;

    /// <summary>Distance below which proximity to the camera stops mattering, m (an airliner's size).</summary>
    public const float NearField = 40f;

    /// <summary>Ranking score of a light (lm / m²).</summary>
    public static float Score(in LocalLight light) => light.Flux / (light.Position.LengthSquared() + NearField * NearField);

    /// <summary>Distance at which a lamp's pool of light is judged against the daylight, m (a lamp to the ground under it).</summary>
    public const float VisibilityDistance = 5f;

    /// <summary>Share of the ambient illuminance a lamp must add at <see cref="VisibilityDistance"/> to be shaded.</summary>
    public const float VisibleShare = 0.01f;

    /// <summary>Peak intensity of a light along its axis, cd (luminance-weighted colour × both lobes).</summary>
    public static float PeakIntensity(in LocalLight light) =>
        (0.2126f * light.Color.X + 0.7152f * light.Color.Y + 0.0722f * light.Color.Z) * (light.CoreWeight + light.SpillWeight);

    /// <summary>
    /// Smallest peak intensity (cd) worth shading under <paramref name="ambientLux"/> of daylight: below it the
    /// lamp adds less than <see cref="VisibleShare"/> of the ambient light even <see cref="VisibilityDistance"/>
    /// away. By day this drops nav, strobe and logo lights from the per-pixel loop (≈ 2 ms of a GTX 1050 Ti frame
    /// on the runway) where they could not be seen; at night every lamp passes.
    /// </summary>
    public static float MinimumVisibleIntensity(float ambientLux) => VisibleShare * Math.Max(ambientLux, 0f) * VisibilityDistance * VisibilityDistance;

    /// <summary>
    /// Writes the indices of the best lights into <paramref name="selected"/> (best first) and returns
    /// how many were chosen (at most the span's length). Dark lights (no flux) are never chosen, nor lights
    /// dimmer than <paramref name="minimumIntensity"/> (cd, see <see cref="MinimumVisibleIntensity"/>).
    /// </summary>
    public static int Select(ReadOnlySpan<LocalLight> lights, Span<int> selected, float minimumIntensity = 0f)
    {
        int candidates = 0;
        return Rank(lights, selected, minimumIntensity, Group.Any, ref candidates);
    }

    /// <summary>Most apron floodlights in the table (the best ranked masts; the pavement carries every mast's light per vertex).</summary>
    public const int MaxFloodlights = 16;

    /// <summary>Most pool-bounce lights in the table (models only: aircraft, buildings, masts).</summary>
    public const int MaxBounces = 2;

    /// <summary>Most lights of the table that are neither floodlights nor pool bounces (the aircraft's lamps, the airport's).</summary>
    public const int MaxLamps = MaxLights - MaxFloodlights - MaxBounces;

    /// <summary>
    /// The frame's table for <c>ShadeSurface</c> in shader order: the best <see cref="MaxLamps"/> lamps, then the best
    /// <see cref="MaxFloodlights"/> apron floodlights, then the best <see cref="MaxBounces"/> pool bounces, each group
    /// ranked on its own, so floodlights the table would cap never push an aircraft lamp out. Returns the table's size;
    /// <paramref name="beforeFloodlights"/> is what the pavement shades (it carries the floodlights per vertex),
    /// <paramref name="beforeBounces"/> what the terrain shades, <paramref name="candidates"/> how many lights passed the
    /// tests (more than the table when some were left out). <paramref name="table"/> holds at least <see cref="MaxLights"/>.
    /// </summary>
    public static int SelectTable(ReadOnlySpan<LocalLight> lights, Span<int> table, float minimumIntensity,
                                  out int beforeFloodlights, out int beforeBounces, out int candidates)
    {
        if (table.Length < MaxLights)
            throw new ArgumentException($"The table needs {MaxLights} entries.", nameof(table));
        candidates = 0;
        beforeFloodlights = Rank(lights, table[..MaxLamps], minimumIntensity, Group.Lamp, ref candidates);
        beforeBounces = beforeFloodlights + Rank(lights, table.Slice(beforeFloodlights, MaxFloodlights), minimumIntensity, Group.Floodlight, ref candidates);
        return beforeBounces + Rank(lights, table.Slice(beforeBounces, MaxBounces), minimumIntensity, Group.Bounce, ref candidates);
    }

    private enum Group { Any, Lamp, Floodlight, Bounce }

    private static Group GroupOf(in LocalLight light) =>
        light.GroundBounce ? Group.Bounce : light.Floodlight ? Group.Floodlight : Group.Lamp;

    // The best lights of `group` into `selected` (best first, a partial insertion sort); counts every light that passed.
    private static int Rank(ReadOnlySpan<LocalLight> lights, Span<int> selected, float minimumIntensity, Group group, ref int candidates)
    {
        int capacity = Math.Min(selected.Length, MaxLights);
        if (capacity == 0)
            return 0;
        Span<float> scores = stackalloc float[capacity];
        int count = 0;
        for (int i = 0; i < lights.Length; i++)
        {
            if (group != Group.Any && GroupOf(lights[i]) != group)
                continue;
            float score = Score(lights[i]);
            if (!(score > 0) || (minimumIntensity > 0f && PeakIntensity(lights[i]) < minimumIntensity))
                continue;
            candidates++;
            if (count == capacity && score <= scores[count - 1])
                continue;
            // Insert keeping descending order; the last entry falls off when full.
            int j = count < capacity ? count++ : count - 1;
            while (j > 0 && scores[j - 1] < score)
            {
                scores[j] = scores[j - 1];
                selected[j] = selected[j - 1];
                j--;
            }
            scores[j] = score;
            selected[j] = i;
        }
        return count;
    }
}
