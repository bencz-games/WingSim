namespace WingSim.Engine.Graphics.Lights;

/// <summary>
/// Chooses the local lights <c>ShadeSurface</c> evaluates: a fixed budget of <see cref="MaxLights"/>
/// (one shader loop, constant cost per pixel), ranked by how much light each can put on what the camera
/// sees. The score is flux / (d² + d₀²), d the light's distance from the camera: within ~d₀ of the camera
/// (the aircraft the camera looks at) the brightest lamps win; far away, nearer lamps win, as for the
/// lights of an airport. Steady lamps outrank nav lights; a strobe takes a slot only while it flashes.
/// Allocation-free: a partial insertion sort into the caller's span.
/// </summary>
public static class LocalLightBudget
{
    /// <summary>Lights per frame in the shading loop (Lighting.fxh: MAX_LOCAL_LIGHTS).</summary>
    public const int MaxLights = 12;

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
        int capacity = selected.Length;
        Span<float> scores = stackalloc float[Math.Min(capacity, 64)];
        capacity = Math.Min(capacity, scores.Length);
        int count = 0;
        for (int i = 0; i < lights.Length; i++)
        {
            float score = Score(lights[i]);
            if (!(score > 0) || (minimumIntensity > 0f && PeakIntensity(lights[i]) < minimumIntensity))
                continue;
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

    /// <summary>
    /// Copies <paramref name="ranked"/> into <paramref name="ordered"/> with the apron floodlights moved to the end
    /// (each group keeping its rank order) and returns how many lights precede them: the pavement evaluates only
    /// those, as it carries the floodlights' illuminance per vertex.
    /// </summary>
    public static int FloodlightsLast(ReadOnlySpan<LocalLight> lights, ReadOnlySpan<int> ranked, Span<int> ordered) =>
        FloodlightsLast(lights, ranked, ordered, out _);

    /// <summary>Most apron floodlights in the shading budget (the nearest masts; each costs ≈ 0.4 ms on a full-screen apron).</summary>
    public const int MaxFloodlights = 4;

    /// <summary>Most pool-bounce lights in the budget (models only: aircraft, buildings, masts).</summary>
    public const int MaxBounces = 2;

    /// <summary>
    /// <see cref="FloodlightsLast(ReadOnlySpan{LocalLight}, ReadOnlySpan{int}, Span{int})"/>, keeping at most
    /// <see cref="MaxFloodlights"/> floodlights (the best ranked); <paramref name="total"/> receives the count kept.
    /// </summary>
    public static int FloodlightsLast(ReadOnlySpan<LocalLight> lights, ReadOnlySpan<int> ranked, Span<int> ordered, out int total) =>
        FloodlightsLast(lights, ranked, ordered, out total, out _);

    /// <summary>
    /// Orders the budget as [other lights, floodlights, pool bounces] with at most <see cref="MaxFloodlights"/> and
    /// <see cref="MaxBounces"/> of the last two; returns the count before the floodlights (what the pavement shades),
    /// <paramref name="beforeBounces"/> the count before the bounces (what the terrain shades), <paramref name="total"/> all.
    /// </summary>
    public static int FloodlightsLast(ReadOnlySpan<LocalLight> lights, ReadOnlySpan<int> ranked, Span<int> ordered, out int total, out int beforeBounces)
    {
        int lead = 0;
        foreach (int i in ranked)
        {
            if (!lights[i].Floodlight)
                ordered[lead++] = i;
        }
        int next = lead;
        foreach (int i in ranked)
        {
            if (lights[i].Floodlight && !lights[i].GroundBounce && next - lead < MaxFloodlights)
                ordered[next++] = i;
        }
        beforeBounces = next;
        foreach (int i in ranked)
        {
            if (lights[i].GroundBounce && next - beforeBounces < MaxBounces)
                ordered[next++] = i;
        }
        total = next;
        return lead;
    }
}
