using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Lights;

/// <summary>
/// The apron floodlights in the local-light loop (Lighting.fxh, AddLocalLights), whose lobe is
/// I(c) = I₁·(CoreWeight·e^{k(c−1)} + …)·saturate((c − cos γc)·fade), c = cos γ from the lobe axis:
/// <list type="bullet">
/// <item>the mast: I₁·e^{k(1−c)} (k &lt; 0 in the shader's terms: rising away from the nadir like the batwing
/// I₀/cos²γ, equal to it at the 60° fade start) with the beam-edge fade of <see cref="ApronFloodlighting"/>
/// (linear in cos γ from 60° to the 75° cut-off), scaled to the mast's flux;</item>
/// <item>the bounce of its pool: the lit apron re-emits ρ·Φ upwards as a Lambertian-like lobe e^{c−1}·saturate(4c)
/// from a source the size of the pool, so walls, masts and aircraft near the apron catch it with an
/// inverse-square falloff (local, unlike a change of the environment light).</item>
/// </list>
/// <see cref="Shape"/> mirrors the shader so tests check what is drawn.
/// </summary>
public static class FloodlightLobe
{
    private static readonly double C60 = Math.Cos(ApronFloodlighting.FadeStartAngle), C75 = Math.Cos(ApronFloodlighting.CutoffAngle);

    /// <summary>Exponent k of e^{k(1−c)}: e^{k(1−c60)} = 1/c60².</summary>
    public static readonly float K = (float)(Math.Log(1 / (C60 * C60)) / (1 - C60));

    /// <summary>cos of the cut-off and the fade rate of saturate((c − cos γc)·fade).</summary>
    public static readonly float CosCutoff = (float)C75, CutoffFade = (float)(1 / (C60 - C75));

    /// <summary>I₁, cd: Φ / (2π ∫ e^{k(1−c)} saturate((c − c75)·fade) dc).</summary>
    public static readonly float Intensity = (float)(ApronFloodlighting.LuminousFlux / (2 * Math.PI * Integrate(c => Math.Exp(K * (1 - c)) * Fade(c), C75)));

    /// <summary>Mean albedo of the floodlit apron (concrete and asphalt).</summary>
    public const double ApronAlbedo = 0.25;

    /// <summary>Flux the lit apron under one mast sends back up, lm.</summary>
    public const double BounceFlux = ApronAlbedo * ApronFloodlighting.LuminousFlux;

    /// <summary>Peak intensity of the bounce lobe e^{c−1}·saturate(4c), cd.</summary>
    public static readonly float BounceIntensity = (float)(BounceFlux / (2 * Math.PI * Integrate(c => Math.Exp(c - 1) * Math.Clamp(4 * c, 0, 1), 0)));

    /// <summary>Radius of the bounce source (the lit pool), m: the inverse-square law is clamped inside it.</summary>
    public const float BounceRadius = 25;

    /// <summary>The mast lobe at cos γ = <paramref name="c"/>, relative to <see cref="Intensity"/> (the shader's form).</summary>
    public static double Shape(double c) => Math.Exp(K * (1 - c)) * Fade(c);

    private static double Fade(double c) => Math.Clamp((c - C75) * (1 / (C60 - C75)), 0, 1);

    private static double Integrate(Func<double, double> f, double from)
    {
        const int n = 4000;
        double h = (1 - from) / n, sum = 0;
        for (int i = 0; i < n; i++)
            sum += f(from + (i + 0.5) * h) * h;
        return sum;
    }

    /// <summary>
    /// False only when no point of the sphere (<paramref name="centre"/>, <paramref name="radius"/>) lies inside the lobe's
    /// cone (half-angle acos <paramref name="cosCutoff"/> about <paramref name="axis"/> from <paramref name="position"/>),
    /// where the lobe is exactly zero: culling with it never cuts light off. Vectors in any common frame.
    /// </summary>
    public static bool MayReach(System.Numerics.Vector3 position, System.Numerics.Vector3 axis, float cosCutoff,
        System.Numerics.Vector3 centre, float radius)
    {
        if (cosCutoff <= -1)
            return true;
        var v = centre - position;
        float d = v.Length();
        if (d <= radius)
            return true;
        double angle = Math.Acos(Math.Clamp(System.Numerics.Vector3.Dot(axis, v) / d, -1, 1));
        double half = Math.Acos(Math.Clamp(cosCutoff, -1, 1));
        return angle <= half + Math.Asin(Math.Min(1, radius / d)) + 1e-6;
    }
}
