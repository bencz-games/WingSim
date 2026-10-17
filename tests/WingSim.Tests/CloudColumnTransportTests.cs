using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Lighting;
using WingSim.Environment.Celestial;
using WingSim.Environment.Weather;
using Xunit;

namespace WingSim.Tests;

/// <summary>
/// The column transport of the light under the clouds (research 14 N1 §3.2, <see cref="CloudColumnTransport"/>): the
/// two-stream slab against Bohren's thick-slab transmittance, energy conservation of the slab and of a column over the
/// ground, the grazing sun that does not reach under a thick deck (FECHA 4.12), the light a lower layer gets from an
/// overcast above it (FECHA 4.13 d), and the probe's environment built from it (<see cref="CloudColumnRadianceField"/>).
/// </summary>
public sealed class CloudColumnTransportTests
{
    private const double G = CloudColumnTransport.DropletAsymmetry;

    [Theory]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(100)]
    public void ThickSlabUnderDiffuseLightTransmitsAsBohrenSays(double tau)
    {
        // Bohren 1987: a conservative slab under diffuse light transmits 1 / (1 + ¾(1 − g)τ); the δ-Eddington scaling
        // (τ' = (1 − g²)τ, g' = g/(1 + g)) keeps (1 − g')τ' = (1 − g)τ.
        var slab = CloudColumnTransport.Slab(tau, 1);
        double expected = 1 / (1 + 0.75 * (1 - G) * tau);
        Assert.Equal(expected, slab.DiffuseTransmit, 9);
        Assert.Equal(1.0, slab.DiffuseReflect + slab.DiffuseTransmit, 12);
    }

    [Theory]
    [InlineData(0.5, 1.0)]
    [InlineData(5, 0.5)]
    [InlineData(30, 0.866)]
    [InlineData(90, 0.04)]
    public void BeamOnAConservativeSlabIsReflectedOrTransmittedAndNothingElse(double tau, double mu0)
    {
        var s = CloudColumnTransport.Slab(tau, mu0);
        Assert.Equal(1.0, s.Reflect + s.DiffuseFromBeam + s.Direct, 9);
        Assert.InRange(s.Reflect, 0, 1);
        Assert.InRange(s.Direct, 0, 1);
    }

    [Fact]
    public void ScDeckAtSixtyDegreesReflectsAndTransmitsLikeTheTwoStreamCalibration()
    {
        // The deck of research 12's cloud audit (Sc, τ ≈ 30, sun 60° up): R ≈ 0.70, T ≈ 0.25–0.30.
        var s = CloudColumnTransport.Slab(30, Math.Sin(60 * Math.PI / 180));
        Assert.InRange(s.Reflect, 0.68, 0.76);
        Assert.InRange(s.DiffuseFromBeam + s.Direct, 0.24, 0.32);
    }

    [Fact]
    public void ColumnConservesEnergyOverTheGround()
    {
        // Diffuse sky only, one partly covered layer, a grey ground: what comes in leaves upwards or is absorbed below.
        var layers = new[] { new ColumnLayer(20, 0.6) };
        var fluxes = new ColumnFluxes[1];
        var sky = new Rgb(100, 100, 100);
        const double albedo = 0.2;
        var (beam, ground) = CloudColumnTransport.Solve(layers, [default], sky, 0, albedo, fluxes);
        Assert.Equal(0, beam.G);
        var f = fluxes[0];
        // Area mean of the light leaving the top: the cloudy part's and, through the gap, what rises from below. The
        // transmission's tint (unit luminance, TransmissionTint) moves light between the channels, not its luminance,
        // except where the light crosses the cloud twice (down and back up): a fraction of a per cent here.
        var up = f.UpTopCloud * 0.6 + f.UpBase * 0.4;
        var absorbed = ground * (1 - albedo);
        Assert.Equal(1.0, (up + absorbed).Luminance / sky.Luminance, 2);
    }

    [Fact]
    public void ThickCloudsTransmitBluerLight()
    {
        // Lee & Hernández-Andrés 2005 (Appl. Opt. 44, 5712): overcasts blue the daylight on their tops, more the
        // thicker they are, T(λ) ∝ λ^−c with c 0.27–0.61 for stratus. The tint keeps the luminance and is grey without
        // cloud.
        var none = CloudColumnTransport.TransmissionTint(0);
        Assert.Equal(1.0, none.R, 12);
        Assert.Equal(1.0, none.B, 12);
        var thin = CloudColumnTransport.TransmissionTint(6);
        var deck = CloudColumnTransport.TransmissionTint(36);
        var thick = CloudColumnTransport.TransmissionTint(130);
        Assert.Equal(1.0, deck.Luminance, 9);
        Assert.True(thin.B / thin.R > 1.0 && deck.B / deck.R > thin.B / thin.R && thick.B / thick.R > deck.B / deck.R);
        // λ^−0.611 (the darkest group measured) between the wavelengths the sRGB blue and red channels gather from the
        // sun's spectrum (≈ 450 and 620 nm) is ≈ 1.22; integrated over the spectral samples 1.25.
        Assert.InRange(thick.B / thick.R, 1.15, 1.30);
        // A deck at τ 36 under a low sun's warm light: the light under it is bluer than the light on its top.
        var top = new Rgb(1.0, 0.86, 0.66);   // ≈ 5 200 K, the mix of a 10° sun and the sky over the deck
        var under = top * deck;
        Assert.True(under.B / under.R > top.B / top.R * 1.05, $"b/r {under.B / under.R:0.000} against {top.B / top.R:0.000}");
    }

    [Fact]
    public void GrazingSunDoesNotLightTheGroundUnderAThickDeck()
    {
        // FECHA 4.12: a nimbostratus deck (τ ≈ 90) and the sun 2.3° up. The direct sun under it is nothing, and the
        // diffuse light under it is the sky's, the sun adding a few per cent at most (it falls on the top at μ₀ = 0.04).
        var deck = new[] { new ColumnLayer(90, 1) };
        double mu0 = Math.Sin(2.3 * Math.PI / 180);
        var sun = new Rgb(20_000, 12_000, 5_000);   // orange low sun, lux
        var sky = new Rgb(3_000, 3_500, 4_500);     // bluish sky, lux
        var fluxes = new ColumnFluxes[1];
        var (beam, diffuse) = CloudColumnTransport.Solve(deck, [sun], sky, mu0, 0.15, fluxes);
        var (_, skyOnly) = CloudColumnTransport.Solve(deck, [default], sky, mu0, 0.15, fluxes);
        Assert.True(beam.Max < 1e-12, $"beam {beam}");
        Assert.InRange(diffuse.G / skyOnly.G, 1.0, 1.25);
        // The light under the deck keeps the sky's colour, not the sun's: blue over red at least the sky's 0.8 of it.
        Assert.True(diffuse.B / diffuse.R > 0.8 * sky.B / sky.R, $"b/r {diffuse.B / diffuse.R:0.00}");
        Assert.InRange(diffuse.G / (sky.G + sun.G * mu0), 0.02, 0.15);
    }

    [Fact]
    public void LowerLayerGetsTheDiffuseLightTheOvercastAboveLetsThrough()
    {
        // FECHA 4.13 d: SCT012 cumulus under an OVC050 deck. The cumulus layer receives the overcast's diffuse light and
        // almost no beam.
        var layers = new[] { new ColumnLayer(40, 1), new ColumnLayer(35, 0.4) };   // top down
        double mu0 = Math.Sin(45 * Math.PI / 180);
        var sun = new Rgb(90_000, 90_000, 90_000);
        var fluxes = new ColumnFluxes[2];
        CloudColumnTransport.Solve(layers, [sun, sun], new Rgb(20_000, 20_000, 20_000), mu0, 0.15, fluxes);
        Assert.True(fluxes[1].BeamTransmittanceAbove < 1e-3, $"beam share {fluxes[1].BeamTransmittanceAbove}");
        Assert.Equal(0.0, fluxes[1].BeamTop.G, 0);
        double onTop = fluxes[1].DownTop.G;
        double clear = sun.G * mu0 + 20_000;
        Assert.InRange(onTop / clear, 0.05, 0.3);
    }

    [Fact]
    public void VerticalOpticalDepthIntegratesThePeakExtinctionOverTheProfile()
    {
        var clouds = new CloudLayers([new CloudLayer(CloudType.Nimbostratus, 8, 300, 2_800)], seed: 1);
        var p = CloudLayers.Profile(CloudType.Nimbostratus);
        double fine = 0;
        const int N = 20_000;
        for (int i = 0; i < N; i++)
            fine += p.Height((i + 0.5) / N);
        fine /= N;
        Assert.Equal(p.SigmaMax * 2_500 * fine, clouds.VerticalOpticalDepth(0), 3);
        Span<ColumnLayer> column = stackalloc ColumnLayer[4];
        Assert.Equal(1, clouds.Column(0, 0, 0, column));
        Assert.Equal(1.0, column[0].Coverage, 9);   // an overcast deck covers everything
    }

    [Fact]
    public void ProbeEnvironmentWithoutLayersIsTheClearOne()
    {
        var clear = ClearField();
        var field = new CloudColumnRadianceField { Clear = clear, Select = SkyRadianceField.Part.SkyAndHaze, Altitude = 3000 };
        field.SetColumn(null, []);
        var up = new Vec3d(0, 1, 0);
        clear.Select = SkyRadianceField.Part.SkyAndHaze;
        Assert.Equal(clear.Radiance(up).G, field.Radiance(up).G, 12);
    }

    [Fact]
    public void ProbeUnderAnOvercastSeesTheDeckBaseAndNoSkyBehindIt()
    {
        var clouds = new CloudLayers([new CloudLayer(CloudType.Nimbostratus, 8, 300, 2_800)], seed: 1);
        var fluxes = new ColumnFluxes[1];
        var layers = new ColumnLayer[1];
        clouds.Column(0, 0, 0, layers);
        CloudColumnTransport.Solve(layers, [new Rgb(50_000, 50_000, 50_000)], new Rgb(10_000, 10_000, 10_000), 0.5, 0.15, fluxes);
        var field = new CloudColumnRadianceField { Clear = ClearField(), Altitude = 50 };
        field.SetColumn(clouds, fluxes);
        var up = new Vec3d(0, 1, 0);
        field.Select = SkyRadianceField.Part.SkyAndHaze;
        // Straight up through a τ ≈ 100 deck: the base's emergent light (no haze in this field), the sky behind it gone.
        Assert.Equal(fluxes[0].DownBaseCloud.G / Math.PI, field.Radiance(up).G, 3);
        // Looking down from above the deck: its lit top; the ground part (hidden by the deck) is nothing.
        var above = new CloudColumnRadianceField { Clear = ClearField(), Altitude = 4_000 };
        above.SetColumn(clouds, fluxes);
        above.Select = SkyRadianceField.Part.Ground;
        Assert.True(above.Radiance(new Vec3d(0, -1, 0)).G < 1e-9);
        above.Select = SkyRadianceField.Part.SkyAndHaze;
        Assert.Equal(fluxes[0].UpTopCloud.G / Math.PI, above.Radiance(new Vec3d(0, -1, 0)).G, 3);
    }

    [Fact]
    public void BrokenLayerClosesUpTowardsTheHorizon()
    {
        // Overhead the gaps are the coverage's; a slant ray crosses H·tan θ / ℓ elements and sees through less.
        Assert.Equal(0.6, CloudColumnRadianceField.SlantCoverage(0.6, 1_500, 1_000, 1), 9);
        double at30 = CloudColumnRadianceField.SlantCoverage(0.6, 1_500, 1_000, Math.Sin(30 * Math.PI / 180));
        double at5 = CloudColumnRadianceField.SlantCoverage(0.6, 1_500, 1_000, Math.Sin(5 * Math.PI / 180));
        Assert.True(at30 > 0.6 && at5 > at30 && at5 > 0.999, $"{at30} {at5}");
        Assert.Equal(0.0, CloudColumnRadianceField.SlantCoverage(0, 1_500, 1_000, 0.05), 12);
    }

    private static SkyRadianceField ClearField() => new()
    {
        NightSky = new Rgb(0.3, 0.4, 0.5),
        Ground = new Rgb(0.1, 0.1, 0.1),
        HeightAboveGround = 1000,
        FogDensity = 0,
    };
}
