using WingSim.Environment.Celestial;

namespace WingSim.Environment.Weather;

/// <summary>One cloud layer of a column for <see cref="CloudColumnTransport"/>.</summary>
/// <param name="OpticalDepth">Vertical optical depth of the cloudy part of the layer (σ integrated over its thickness).</param>
/// <param name="Coverage">Share of the column's area the cloud covers, 0–1 (the rest is clear air).</param>
public readonly record struct ColumnLayer(double OpticalDepth, double Coverage);

/// <summary>
/// The light at the boundaries of one layer of a column (horizontal fluxes, the units of the incident light). The
/// "incident" values are area means over the cloudy and clear parts; the "emergent" ones belong to the cloudy part
/// only, which is what a view ray entering the cloud sees.
/// </summary>
/// <param name="BeamTop">Direct sunlight crossing a horizontal plane at the layer top (μ₀·E), area mean.</param>
/// <param name="DownTop">Diffuse light falling onto the layer top from above, area mean.</param>
/// <param name="UpTopCloud">Diffuse light leaving the cloud's top upwards (cloudy part).</param>
/// <param name="DownBaseCloud">Diffuse light leaving the cloud's base downwards (cloudy part).</param>
/// <param name="UpBase">Diffuse light rising onto the layer base from the column below, area mean.</param>
/// <param name="BeamTransmittanceAbove">Share of the direct beam the layers above this one let through, area mean.</param>
public readonly record struct ColumnFluxes(Rgb BeamTop, Rgb DownTop, Rgb UpTopCloud, Rgb DownBaseCloud, Rgb UpBase,
    double BeamTransmittanceAbove);

/// <summary>
/// The diffuse light inside and under a stack of cloud layers, by the two-stream (δ-Eddington) solution for conservative
/// scattering in each layer and the adding method between the layers and the ground (Joseph, Wiscombe &amp; Weinman 1976;
/// Meador &amp; Weaver 1980; for a thick slab under diffuse light T = 1/(1 + ¾(1 − g)τ), Bohren 1987). Each layer is a
/// mix of a cloudy part of optical depth τ and coverage c and clear air (independent column approximation).
/// <para>
/// Why: the light under a thick deck reaches the ground diffuse, along the vertical, whatever the sun's elevation; a
/// low sun crossing tens of kilometres of cloud does not light its base (FECHA 4.12), and cumulus under an overcast
/// are lit by what the overcast transmits (FECHA 4.13 d). The renderer evaluates the same solution per column on the
/// GPU (<c>Clouds.fx</c>, <c>PS_Column</c>) and the camera's column on the CPU (the ambient light of the scene); the
/// physics can read the same fluxes. Allocation free.
/// </para>
/// </summary>
public static class CloudColumnTransport
{
    /// <summary>Asymmetry parameter of cloud droplets in the visible (Mie, rₑ ≈ 5–15 µm).</summary>
    public const double DropletAsymmetry = 0.85;

    /// <summary>Most layers a column holds (the renderer's volumetric layers).</summary>
    public const int MaxLayers = CloudLayers.MaxVolumetricLayers;

    /// <summary>
    /// Reflectance and transmittances of a conservative slab of optical depth <paramref name="tau"/> lit by a beam
    /// at cosine of zenith angle <paramref name="mu0"/> (δ-Eddington): beam reflectance, beam turned into diffuse
    /// transmitted light, the direct transmittance, and the reflectance and transmittance under diffuse light.
    /// </summary>
    public static (double Reflect, double DiffuseFromBeam, double Direct, double DiffuseReflect, double DiffuseTransmit)
        Slab(double tau, double mu0)
    {
        tau = Math.Max(tau, 0);
        mu0 = Math.Clamp(mu0, 1e-3, 1);
        const double g = DropletAsymmetry;
        double f = g * g;                         // δ-scaling: the forward peak counts as unscattered
        double tauScaled = (1 - f) * tau;
        double gScaled = g / (1 + g);
        double a = 0.75 * (1 - gScaled) * tauScaled;
        double direct = Math.Exp(-tauScaled / mu0);
        double reflect = Math.Clamp((a + (0.5 - 0.75 * mu0) * (1 - direct)) / (1 + a), 0, 1);
        double diffuseFromBeam = Math.Max(1 - reflect - direct, 0);
        double diffuseReflect = a / (1 + a);
        return (reflect, diffuseFromBeam, direct, diffuseReflect, 1 - diffuseReflect);
    }

    /// <summary>
    /// Solves a column. <paramref name="layers"/> run from the top down; <paramref name="beamTop"/> is the direct sun at
    /// each layer's top before any cloud (the clear atmosphere's illuminance at that altitude, normal to the beam),
    /// <paramref name="skyTop"/> the clear sky's diffuse irradiance on a horizontal plane above the stack,
    /// <paramref name="mu0"/> the sine of the sun's elevation (0 or less: no beam) and <paramref name="groundAlbedo"/>
    /// the diffuse reflectance under the stack. Fills one <see cref="ColumnFluxes"/> per layer and returns the direct and
    /// diffuse light reaching the ground (horizontal fluxes).
    /// </summary>
    public static (Rgb Beam, Rgb Diffuse) Solve(ReadOnlySpan<ColumnLayer> layers, ReadOnlySpan<Rgb> beamTop, Rgb skyTop, double mu0,
        double groundAlbedo, Span<ColumnFluxes> fluxes)
    {
        int n = layers.Length;
        if (n > MaxLayers)
            throw new ArgumentException($"At most {MaxLayers} layers.", nameof(layers));
        if (beamTop.Length < n || fluxes.Length < n)
            throw new ArgumentException("One beam illuminance and one result per layer.");
        bool sunUp = mu0 > 1e-3;
        Span<double> reflectBelow = stackalloc double[MaxLayers + 1];   // diffuse reflectance of what lies below each layer
        reflectBelow[n] = Math.Clamp(groundAlbedo, 0, 1);
        for (int i = n - 1; i >= 0; i--)
        {
            var (rd, td) = Mean(layers[i]);
            double rb = reflectBelow[i + 1];
            reflectBelow[i] = rd + td * td * rb / (1 - rd * rb);
        }

        var down = skyTop;
        double beamShare = 1;
        for (int i = 0; i < n; i++)
        {
            var layer = layers[i];
            double c = Math.Clamp(layer.Coverage, 0, 1);
            var cloud = sunUp ? Slab(layer.OpticalDepth, mu0) : Slab(layer.OpticalDepth, 1);
            var beam = sunUp ? beamTop[i] * (mu0 * beamShare) : default;
            double rd = c * cloud.DiffuseReflect, td = 1 - c + c * cloud.DiffuseTransmit;
            double beamThrough = 1 - c + c * cloud.Direct;
            double rb = reflectBelow[i + 1];
            var beamOut = beam * beamThrough;
            // Diffuse light leaving the base downwards (area mean), with the reflections between this layer and the
            // column below; what rises onto the base; and the cloudy part's own emergent light.
            var downBase = (beam * (c * cloud.DiffuseFromBeam) + down * td + beamOut * (rb * rd)) * (1 / (1 - rd * rb));
            var upBase = (downBase + beamOut) * rb;
            var upTopCloud = beam * cloud.Reflect + down * cloud.DiffuseReflect + upBase * cloud.DiffuseTransmit;
            var downBaseCloud = beam * cloud.DiffuseFromBeam + down * cloud.DiffuseTransmit + upBase * cloud.DiffuseReflect;
            fluxes[i] = new ColumnFluxes(beam, down, upTopCloud, downBaseCloud, upBase, beamShare);
            down = downBase;
            beamShare *= beamThrough;
        }
        var ground = n > 0 && sunUp ? beamTop[n - 1] * (mu0 * beamShare) : default;
        return (ground, down);
    }

    // Diffuse reflectance and transmittance of a layer, area mean over its cloudy and clear parts.
    private static (double Reflect, double Transmit) Mean(ColumnLayer layer)
    {
        double c = Math.Clamp(layer.Coverage, 0, 1);
        var cloud = Slab(layer.OpticalDepth, 1);
        return (c * cloud.DiffuseReflect, 1 - c + c * cloud.DiffuseTransmit);
    }
}
