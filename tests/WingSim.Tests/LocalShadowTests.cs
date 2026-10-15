using WingSim.Engine.Graphics.Lighting;
using WingSim.Engine.Graphics.Lights;
using WingSim.Packages.Lighting;
using NumVector3 = System.Numerics.Vector3;
using XnaVector4 = Microsoft.Xna.Framework.Vector4;

namespace WingSim.Tests;

/// <summary>
/// Local light shadow maps (LocalShadows, Lighting.fxh LOCAL_LIGHT_SHADOWS) and the lamps' ground bounce
/// (ExteriorLights): the compact slot form the shaders read must map points exactly as the caster pass's matrix
/// does, a floodlight's map must hold the whole aircraft, a lamp's map its beam, and the beam sampling must carry
/// the lamp's flux.
/// </summary>
public class LocalShadowTests
{
    private static readonly NumVector3 Centre = new(10, 3, -20);
    private const float Radius = 22;

    /// <summary>What Lighting.fxh's LocalShadowSlot computes from the compact form: (ndc x, ndc y, linear depth).</summary>
    private static NumVector3 ShaderMap(LocalShadows.SlotFit f, NumVector3 p)
    {
        var position = new NumVector3(f.Position.X, f.Position.Y, f.Position.Z);
        var axis = new NumVector3(f.Axis.X, f.Axis.Y, f.Axis.Z);
        var right = new NumVector3(f.Right.X, f.Right.Y, f.Right.Z);
        var q = p - position;
        float d = NumVector3.Dot(q, axis);
        float x = NumVector3.Dot(q, right) * f.Position.W / d;
        float y = NumVector3.Dot(q, NumVector3.Cross(right, axis)) * f.Position.W / d;
        return new NumVector3(x, y, (d - f.Axis.W) * f.Right.W);
    }

    /// <summary>What the caster pass rasterises: clip x/w, y/w and the depth it writes (clip z, Model.fx CasterTransform).</summary>
    private static NumVector3 CasterMap(LocalShadows.SlotFit f, NumVector3 p)
    {
        var clip = XnaVector4.Transform(new XnaVector4(p.X, p.Y, p.Z, 1), f.ViewProjection);
        return new NumVector3(clip.X / clip.W, clip.Y / clip.W, clip.Z);
    }

    private static LocalLight Floodlight(NumVector3 position) => new()
    {
        Position = position, Axis = -NumVector3.UnitY, Color = new NumVector3(20_000), Flux = 200_000,
        CoreSharpness = -FloodlightLobe.K, CoreWeight = 1, CosCutoff = FloodlightLobe.CosCutoff, CutoffFade = FloodlightLobe.CutoffFade,
        SourceRadius = 1.2f, Floodlight = true, CastsShadows = true,
    };

    [Fact]
    public void SlotFormMatchesTheCasterTransformAndHoldsTheAircraft()
    {
        var mast = Floodlight(Centre + new NumVector3(45, 25, 30));
        var fit = LocalShadows.FitSlot(mast, Centre, Radius);
        var random = new Random(7);
        for (int i = 0; i < 200; i++)
        {
            // Points of the aircraft's sphere: inside the map, and both forms agree.
            var dir = NumVector3.Normalize(new NumVector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f));
            var p = Centre + dir * (Radius * (float)random.NextDouble());
            var shader = ShaderMap(fit, p);
            var caster = CasterMap(fit, p);
            Assert.InRange(MathF.Abs(shader.X), 0, 1);
            Assert.InRange(MathF.Abs(shader.Y), 0, 1);
            Assert.InRange(shader.Z, 0, 1);
            Assert.Equal(caster.X, shader.X, 3);
            Assert.Equal(caster.Y, shader.Y, 3);
            Assert.Equal(caster.Z, shader.Z, 3);
        }
        // Farther along a ray from the light = deeper (what makes the ground behind the aircraft shadowed).
        var ray = NumVector3.Normalize(Centre - mast.Position);
        Assert.True(ShaderMap(fit, Centre + ray * 30).Z > ShaderMap(fit, Centre).Z);
    }

    [Fact]
    public void LampOnTheAircraftLooksAlongItsBeam()
    {
        // The 737 taxi light: 22° FWHM beam with a 4 % spill of 60°.
        var beam = AngularDistribution.FromBeam(22, 0.04, 60, 80).Lobe;
        var lamp = new LocalLight
        {
            Position = Centre + new NumVector3(-14, -2, 0), Axis = NumVector3.Normalize(new NumVector3(-1, -0.1f, 0)),
            Color = new NumVector3(80_000), Flux = 15_000, CoreSharpness = (float)beam.CoreSharpness, CoreWeight = (float)beam.CoreWeight,
            SpillSharpness = (float)beam.SpillSharpness, SpillWeight = (float)beam.SpillWeight, CosCutoff = (float)beam.CosCutoff,
            CutoffFade = (float)beam.CutoffFade, SourceRadius = 0.08f, CastsShadows = true,
        };
        var fit = LocalShadows.FitSlot(lamp, Centre, Radius);
        Assert.Equal(lamp.Axis.X, fit.Axis.X, 4);
        float half = MathF.Atan(1 / fit.Position.W) * 180 / MathF.PI;
        Assert.Equal(75, half, 1);      // the whole cone (80° cutoff), up to the 75° cap
        // A point 70° off the axis, where the spill still reaches, is in the map: shadowed, not lit through the airframe.
        var side = NumVector3.Normalize(NumVector3.Cross(lamp.Axis, NumVector3.UnitY));
        var offAxis = ShaderMap(fit, lamp.Position + (lamp.Axis * MathF.Cos(70 * MathF.PI / 180) + side * MathF.Sin(70 * MathF.PI / 180)) * 4);
        Assert.InRange(MathF.Max(MathF.Abs(offAxis.X), MathF.Abs(offAxis.Y)), 0, 0.995f);
        // The nose wheel 1.2 m below and 0.5 m behind the lamp is outside its beam; a point 5 m ahead is inside.
        var ahead = ShaderMap(fit, lamp.Position + lamp.Axis * 5);
        Assert.InRange(MathF.Abs(ahead.X) + MathF.Abs(ahead.Y), 0, 1e-3f);
    }

    [Theory]
    [InlineData(11, 0.01, 30, 60)]     // landing light
    [InlineData(22, 0.04, 60, 80)]     // taxi light
    [InlineData(24, 0.05, 60, 80)]     // runway turnoff light
    public void BeamSamplingCarriesTheLampsFlux(double fwhm, double spill, double spillFwhm, double cutoff)
    {
        var distribution = AngularDistribution.FromBeam(fwhm, spill, spillFwhm, cutoff);
        var (directions, weights) = ExteriorLights.SampleBeam(distribution);
        Assert.Equal(ExteriorLights.BeamSamples, directions.Length);
        double sum = weights.Sum();
        // Out to 1 % of the peak: within a few percent of ∫ factor dΩ.
        Assert.InRange(sum / distribution.SolidAngleIntegral, 0.9, 1.02);
        foreach (var d in directions)
            Assert.Equal(1f, d.Length(), 4);
    }

    [Fact]
    public void OctahedralTexelsCoverTheSphere()
    {
        // The environment layer's radiance = E / Ω_texel: the texels' solid angles must sum to 4π, and match a
        // texel's area measured from its decoded corners.
        const int size = 128;
        double sum = 0;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
                sum += Octahedral.TexelSolidAngle(Octahedral.Decode((x + 0.5) / size, (y + 0.5) / size), size);
        }
        Assert.Equal(4 * Math.PI, sum, 3);
        foreach (var (u, v) in new[] { (0.3, 0.6), (0.62, 0.71), (0.9, 0.95) }) // away from the faces' edges
        {
            double h = 0.5 / size;
            var a = Octahedral.Decode(u - h, v - h);
            var b = Octahedral.Decode(u + h, v - h);
            var c = Octahedral.Decode(u - h, v + h);
            double measured = WingSim.Core.Mathematics.Vec3d.Cross(b - a, c - a).Length;
            Assert.Equal(measured, Octahedral.TexelSolidAngle(Octahedral.Decode(u, v), size), measured * 0.02);
        }
    }

    [Fact]
    public void NearAirportLightKeepsItsBeamAsALocalLight()
    {
        // An approach light (10° × 6° half-intensity half-angles, no omni floor) and a taxiway edge light (omnidirectional).
        var approach = new WingSim.World.Airports.AirportLight(new WingSim.World.Airports.PlanPoint(0, 0), 0.3,
            WingSim.World.Airports.LightFunction.Approach, WingSim.World.Airports.AviationColour.White, 20_000, 0, 6 * Math.PI / 180,
            10 * Math.PI / 180, 6 * Math.PI / 180);
        var (a, omni) = WingSim.Engine.Graphics.Airport.AirportScenery.NearLightLobe(approach);
        Assert.Equal(0f, omni);
        // Half maximum at the beam's mean half-angle √(10°·6°) = 7.75°, as the elliptical Gaussian's mean.
        double half = Math.Sqrt(10.0 * 6.0) * Math.PI / 180;
        Assert.Equal(0.5, Math.Exp(a * (Math.Cos(half) - 1)), 3);
        // Solid angle of the round lobe ≈ that of the elliptical Gaussian, π θh θv / ln 2 (within 5 %).
        double round = 2 * Math.PI * (1 - Math.Exp(-2 * a)) / a;
        double elliptical = Math.PI * (10 * Math.PI / 180) * (6 * Math.PI / 180) / Math.Log(2);
        Assert.InRange(round / elliptical, 0.95, 1.05);
        var edge = new WingSim.World.Airports.AirportLight(new WingSim.World.Airports.PlanPoint(0, 0), 0.35,
            WingSim.World.Airports.LightFunction.TaxiwayEdge, WingSim.World.Airports.AviationColour.Blue, 8, 0, 0, Math.PI, Math.PI, 1);
        Assert.Equal(1f, WingSim.Engine.Graphics.Airport.AirportScenery.NearLightLobe(edge).Omni);
    }
}
