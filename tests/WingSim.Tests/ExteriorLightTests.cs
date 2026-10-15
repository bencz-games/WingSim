using System.Numerics;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Lights;
using WingSim.Environment.Celestial;
using WingSim.Packages;
using WingSim.Packages.Lighting;
using WingSim.Sdk.Variables;
using WingSim.Simulation;

namespace WingSim.Tests;

/// <summary>
/// Exterior lights (workstream R5), CPU side: aviation colours (FAR 25.1397), flash timing and effective
/// intensity (FAR 25.1401), the 737 MAX 8 position and anti-collision lights against the FAR 25.1389–25.1401
/// minimums and overlap limits, the shading budget, sprite photometry, and the night-sky level.
/// </summary>
public class ExteriorLightTests
{
    private static readonly Lazy<ExteriorLightSet> B737 = new(() =>
        AircraftPackage.Load(Path.Combine(AppContext.BaseDirectory, "data", "aircraft", "b737-max8")).Lights);

    private static ExteriorLight Light(string name) => B737.Value.Lights.Single(l => l.Name == name);

    /// <summary>Body-axes unit vector at an azimuth (positive right, clockwise from the nose) and elevation (positive up).</summary>
    private static Vec3d Direction(double azimuthDeg, double elevationDeg)
    {
        double a = azimuthDeg * Math.PI / 180, e = elevationDeg * Math.PI / 180;
        return new Vec3d(Math.Cos(e) * Math.Cos(a), Math.Cos(e) * Math.Sin(a), -Math.Sin(e));
    }

    // ---- Colours ------------------------------------------------------------------------------------

    [Fact]
    public void PresetColoursLieInTheFar251397Regions()
    {
        Assert.True(AviationColor.IsAviationRed(AviationColor.Red.X, AviationColor.Red.Y));
        Assert.True(AviationColor.IsAviationGreen(AviationColor.Green.X, AviationColor.Green.Y));
        foreach (double cct in new[] { 2800.0, 3200, 4000, 5000, 6500 })
        {
            var (x, y) = Colorimetry.PlanckianChromaticity(cct);
            Assert.True(AviationColor.IsAviationWhite(x, y), $"{cct} K");
        }
        // Outside: an sRGB red (z too large), a yellow-green, a bluish 10 000 K white.
        Assert.False(AviationColor.IsAviationRed(0.64, 0.33));
        Assert.False(AviationColor.IsAviationGreen(0.30, 0.60));
        var cold = Colorimetry.PlanckianChromaticity(10000);
        Assert.False(AviationColor.IsAviationWhite(cold.X, cold.Y));
    }

    [Fact]
    public void EveryPackageLightHasAnAviationColourOfUnitLuminance()
    {
        foreach (var light in B737.Value.Lights)
        {
            var (x, y) = light.Chromaticity;
            Assert.True(AviationColor.IsAviationRed(x, y) || AviationColor.IsAviationGreen(x, y) || AviationColor.IsAviationWhite(x, y), light.Name);
            Assert.Equal(1.0, light.Color.Luminance, 6);
            Assert.True(light.Color.R >= 0 && light.Color.G >= 0 && light.Color.B >= 0, light.Name);
        }
        Assert.True(Light("nav.red").Color.R > 3 * Light("nav.red").Color.G);
        Assert.True(Light("nav.green").Color.G > Light("nav.green").Color.R);
    }

    // ---- Flash timing -------------------------------------------------------------------------------

    [Fact]
    public void FlashPatternTimingAndPhase()
    {
        var f = new FlashPattern(perMinute: 60, pulse: 0.1, count: 2, gap: 0.15, phase: 0.25);
        Assert.Equal(1.0, f.Period, 12);
        // Phase 0.25: the cycle starts at t = 0.75 s; pulses at [0.75, 0.85] and [1.0, 1.1].
        Assert.Equal(0, f.Level(0.70));
        Assert.Equal(1, f.Level(0.80));
        Assert.Equal(0, f.Level(0.90));
        Assert.Equal(1, f.Level(1.05));
        Assert.Equal(0, f.Level(1.20));
        Assert.Equal(1, f.Level(1.80)); // next cycle
        Assert.Equal(0.2, f.DutyCycle, 12);
    }

    [Theory]
    [InlineData(0.001, 0)]      // xenon strobe
    [InlineData(0.05, 0.005)]   // LED strobe
    [InlineData(0.12, 0.03)]    // LED beacon
    public void FrameAveragedLevelConservesTheFlashEnergy(double pulse, double rise)
    {
        var f = new FlashPattern(50, pulse, rise: rise, phase: 0.3);
        // Whatever the frame length and alignment, the frames of one minute deliver Count·(pulse − rise) per cycle.
        foreach (double frame in new[] { 1 / 240.0, 1 / 60.0, 1 / 23.0 })
        {
            double energy = 0;
            for (double t = 0; t < 60; t += frame)
                energy += f.MeanLevel(t, t + frame) * frame;
            Assert.Equal(50 * (pulse - rise), energy, 3);
        }
    }

    [Fact]
    public void EffectiveIntensityFollowsBlondelRey()
    {
        // Rectangular pulse of d seconds: Ie / I = d / (0.2 + d) (FAR 25.1401(f)).
        foreach (double d in new[] { 0.001, 0.05, 0.2 })
            Assert.Equal(d / (0.2 + d), new FlashPattern(50, d).EffectiveIntensityRatio, 2);
        // A double flash counts as one longer flash when that gives the larger value.
        var single = new FlashPattern(50, 0.05).EffectiveIntensityRatio;
        Assert.True(new FlashPattern(50, 0.05, count: 2, gap: 0.05).EffectiveIntensityRatio > single);
    }

    // ---- FAR 25.1389–25.1401 against the 737 package -------------------------------------------------

    /// <summary>FAR 25.1393: minimum intensity above/below the horizontal plane, fraction of the horizontal minimum.</summary>
    private static double PositionVerticalFactor(double elevationDeg)
    {
        double e = Math.Abs(elevationDeg);
        return e == 0 ? 1.0 : e <= 5 ? 0.90 : e <= 10 ? 0.80 : e <= 15 ? 0.70 : e <= 20 ? 0.50 : e <= 30 ? 0.30 : e <= 40 ? 0.10 : 0.05;
    }

    /// <summary>FAR 25.1401(c): anti-collision minimum effective intensity per elevation band, fraction of 400 cd.</summary>
    private static double AntiCollisionVerticalFactor(double elevationDeg)
    {
        double e = Math.Abs(elevationDeg);
        return e <= 5 ? 1.0 : e <= 10 ? 0.6 : e <= 20 ? 0.25 : e <= 30 ? 0.15 : 0.10;
    }

    /// <summary>FAR 25.1391: forward position light minimum at an angle from dead ahead towards its side.</summary>
    private static double ForwardMinimum(double angle) => angle <= 10 ? 40 : angle <= 20 ? 30 : 5;

    private static readonly double[] Elevations = [-87.5, -60.5, -40.5, -35.5, -30.5, -25.5, -20.5, -17.5, -15.5, -12.5, -10.5, -7.5,
        -5.5, -2.5, 0, 2.5, 5.5, 7.5, 10.5, 12.5, 15.5, 17.5, 20.5, 25.5, 30.5, 35.5, 40.5, 60.5, 87.5];

    [Theory]
    [InlineData("nav.red", -1)]
    [InlineData("nav.green", 1)]
    public void ForwardPositionLightsMeetFar251391And251393(string name, int side)
    {
        var light = Light(name);
        for (double angle = 0.5; angle < 110; angle += 1)
        {
            foreach (double el in Elevations)
            {
                double required = ForwardMinimum(angle) * PositionVerticalFactor(el);
                double actual = light.IntensityToward(Direction(side * angle, el));
                Assert.True(actual >= required, $"{name} at {angle}° {el}°: {actual:0.0} cd < {required:0.0} cd");
            }
        }
    }

    [Theory]
    [InlineData("nav.red", -1)]
    [InlineData("nav.green", 1)]
    public void ForwardPositionLightsRespectTheOverlapLimits(string name, int side)
    {
        // FAR 25.1389(b)(3): into the other forward dihedral angle, Area A (10–20° past dead ahead) ≤ 10 cd,
        // Area B (beyond 20°) ≤ 1 cd; into the rear dihedral angle (past 110°) the same.
        var light = Light(name);
        foreach (double el in Elevations)
        {
            for (double past = 10.5; past < 180; past += 1)
            {
                double limit = past < 20 ? 10 : 1;
                Assert.True(light.IntensityToward(Direction(-side * past, el)) <= limit, $"{name} {past}° into the other side");
                double rear = 110 + past;
                if (rear <= 180)
                    Assert.True(light.IntensityToward(Direction(side * rear, el)) <= limit, $"{name} {rear}° into the rear");
            }
        }
    }

    [Fact]
    public void RearPositionLightsMeetTheMinimumAndOverlapLimits()
    {
        var left = Light("nav.white.L");
        var right = Light("nav.white.R");
        foreach (double el in Elevations)
        {
            // 20 cd anywhere in the 140° rear dihedral angle (the two lamps act as one light).
            for (double az = 110.5; az < 250; az += 1)
            {
                var d = Direction(az, el);
                double actual = Math.Max(left.IntensityToward(d), right.IntensityToward(d));
                Assert.True(actual >= 20 * PositionVerticalFactor(el), $"rear white at {az}° {el}°: {actual:0.0} cd");
            }
            // Rear white in the forward dihedral angles: Area A (90–100° from the nose) ≤ 5 cd, Area B ≤ 1 cd.
            for (double az = 0.5; az < 100; az += 1)
            {
                double limit = az > 90 ? 5 : 1;
                Assert.True(left.IntensityToward(Direction(-az, el)) <= limit, $"white L at -{az}°");
                Assert.True(right.IntensityToward(Direction(az, el)) <= limit, $"white R at {az}°");
                Assert.True(left.IntensityToward(Direction(az, el)) <= limit, $"white L at +{az}°");
                Assert.True(right.IntensityToward(Direction(-az, el)) <= limit, $"white R at -{az}°");
            }
        }
    }

    [Fact]
    public void AntiCollisionSystemMeetsFar251401()
    {
        var flashing = B737.Value.Lights.Where(l => l.Kind == ExteriorLightKind.Flash).ToList();
        Assert.Equal(5, flashing.Count); // two red beacons, three white strobes
        foreach (var light in flashing)
            Assert.InRange(light.Flash!.PerMinute, 40, 100);
        // 400 cd effective in every direction of the horizontal plane, with the vertical fractions to ±75°.
        for (double az = -179.5; az < 180; az += 2)
        {
            for (double el = -74.5; el <= 75; el += 3)
            {
                var d = Direction(az, el);
                double best = flashing.Max(l => l.Intensity * l.Flash!.EffectiveIntensityRatio * l.Distribution.Factor(l.ToLightFrame(d)));
                double required = 400 * AntiCollisionVerticalFactor(el);
                Assert.True(best >= required, $"anti-collision at {az}° {el}°: {best:0} cd < {required:0} cd");
            }
        }
    }

    // ---- Distributions ------------------------------------------------------------------------------

    [Fact]
    public void BeamHalvesAtHalfTheFullWidthAndIntegratesAnalytically()
    {
        var beam = AngularDistribution.FromBeam(11, 0, 40, 90);
        Assert.Equal(1.0, beam.Factor(new Vec3d(1, 0, 0)), 9);
        double h = 5.5 * Math.PI / 180;
        Assert.Equal(0.5, beam.Factor(new Vec3d(Math.Cos(h), Math.Sin(h), 0)), 6);
        // ∫ e^{−a(1−c)} dΩ = 2π (1 − e^{−2a}) / a (the cut-off at 90° removes a negligible tail).
        double a = AngularDistribution.HalfMaximumSharpness(11);
        Assert.Equal(2 * Math.PI * (1 - Math.Exp(-2 * a)) / a, beam.SolidAngleIntegral, 4);
        // Landing light: 400 kcd in an 11° beam is a ~13 klm lamp, the order of a 600 W PAR-64.
        Assert.InRange(Light("landing.L").Flux, 10_000, 25_000);
    }

    [Fact]
    public void ShadingLobeKeepsTheFluxOfSectorLights()
    {
        foreach (var light in B737.Value.Lights.Where(l => l.Kind != ExteriorLightKind.Spot))
        {
            var d = light.Distribution;
            var lobe = d.Lobe;
            // Numerical ∫ lobe dΩ over the sphere.
            double sum = 0;
            const int n = 400;
            for (int i = 0; i < n; i++)
            {
                double c = -1 + 2 * (i + 0.5) / n;
                double s = Math.Sqrt(1 - c * c);
                for (int k = 0; k < 64; k++)
                {
                    double phi = 2 * Math.PI * (k + 0.5) / 64;
                    sum += lobe.Factor(new Vec3d(c, s * Math.Cos(phi), s * Math.Sin(phi)));
                }
            }
            double lobeFlux = sum * 4 * Math.PI / (n * 64);
            double ratio = lobeFlux / d.SolidAngleIntegral;
            Assert.True(ratio is > 0.85 and < 1.05, $"{light.Name}: lobe flux ratio {ratio:0.000}");
        }
        // The upper beacon's lobe points up and leaves the lower hemisphere dark.
        var beacon = Light("beacon.upper");
        Assert.True(beacon.Distribution.Lobe.Factor(beacon.ToLightFrame(new Vec3d(0, 0, -1))) > 0);
        Assert.Equal(0, beacon.Distribution.Lobe.Factor(beacon.ToLightFrame(new Vec3d(0, 0, 1))));
    }

    [Fact]
    public void ShadowPlanesKeepLampsOffTheAirframeBehindThem()
    {
        // Logo lamp: lights the left face of the fin, not the right one; taxi lamp: not the cockpit.
        var logo = Light("logo.L");
        Assert.True(logo.IsOnLitSide(new Vec3d(-37, -0.2, -4)));
        Assert.False(logo.IsOnLitSide(new Vec3d(-37, 0.2, -4)));
        var taxi = Light("taxi");
        Assert.True(taxi.IsOnLitSide(new Vec3d(10, 0, 3.78)));   // runway ahead
        Assert.False(taxi.IsOnLitSide(new Vec3d(-3.3, -0.5, -0.6))); // cockpit
        var landing = Light("landing.L");
        Assert.True(landing.IsOnLitSide(new Vec3d(40, 0, 3.78)));    // runway centre line ahead
        Assert.False(landing.IsOnLitSide(new Vec3d(-8, -1.85, 1.0))); // forward fuselage side
    }

    // ---- Interlocks and defaults --------------------------------------------------------------------

    [Fact]
    public void TaxiLampNeedsTheNoseGearDownAndLocked()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["lights.taxi"] = 1;
        sim.Run(0.1);
        Assert.Equal(1, sim["lights.taxi.lamp"]);
        sim["controls.gear.lever"] = 0;
        sim.Run(1.5);
        Assert.Equal(0, sim["lights.taxi.lamp"]);
        Assert.Equal(1, sim["lights.taxi"]); // the switch stays where the pilot left it
    }

    [Fact]
    public void LightingPresetsFollowAirlineProcedures()
    {
        using var sim = new SimHarness();
        var bus = sim.Aircraft.Instance.Variables;
        ExteriorLightSwitches.ApplyDefaults(bus, LightingPhase.Runway);
        foreach (var name in new[] { "lights.nav", "lights.beacon", "lights.strobe", "lights.landing.L", "lights.landing.R", "lights.taxi", "lights.logo" })
            Assert.Equal(1, bus[name]);
        Assert.Equal(0, bus["lights.wing"]);
        ExteriorLightSwitches.ApplyDefaults(bus, LightingPhase.Cruise);
        Assert.Equal(0, bus["lights.landing.L"]);
        Assert.Equal(0, bus["lights.taxi"]);
        Assert.Equal(1, bus["lights.strobe"]);
        Assert.Equal(1, bus["lights.beacon"]);
    }

    // ---- Shading budget -----------------------------------------------------------------------------

    private static LocalLight Lamp(float x, float flux) => new() { Position = new Vector3(x, 0, 0), Flux = flux };

    [Fact]
    public void BudgetKeepsTheBrightestNearbyLightsBestFirst()
    {
        var lights = new LocalLight[LocalLightBudget.MaxLights + 10];
        for (int i = 0; i < lights.Length; i++)
            lights[i] = Lamp(10, i);          // flux 0..n−1; the dark one is never chosen
        Span<int> chosen = stackalloc int[LocalLightBudget.MaxLights];
        int count = LocalLightBudget.Select(lights, chosen);
        Assert.Equal(LocalLightBudget.MaxLights, count);
        for (int i = 0; i < count; i++)
            Assert.Equal(lights.Length - 1 - i, chosen[i]);

        // A strobe takes a slot only while it flashes; a lamp 5 km away loses to a dimmer one at the aircraft.
        var scene = new[] { Lamp(5, 10), Lamp(5000, 1000), Lamp(10, 0), Lamp(8, 50) };
        Span<int> two = stackalloc int[2];
        Assert.Equal(2, LocalLightBudget.Select(scene, two));
        Assert.Equal(3, two[0]);
        Assert.Equal(0, two[1]);
        scene[2] = Lamp(10, 2000);
        LocalLightBudget.Select(scene, two);
        Assert.Equal(2, two[0]);
    }

    [Fact]
    public void TableKeepsEveryAircraftLampAtAnAirportFullOfFloodlights()
    {
        // The owner's report: the A320's logo lamps went dark as the camera moved and when the strobes flashed, evicted
        // by brighter lights from a budget of 12. An airport at night: 300 floodlight masts and their pool bounces, far
        // brighter than the aircraft's 17 lamps 150 m from the camera; every lamp must stay in the table.
        var lights = new List<LocalLight>();
        for (int i = 0; i < 300; i++)
        {
            lights.Add(new LocalLight { Position = new Vector3(100 + i, 50, 0), Flux = 200_000, Floodlight = true });
            lights.Add(new LocalLight { Position = new Vector3(100 + i, 50, 0), Flux = 20_000, Floodlight = true, GroundBounce = true });
        }
        for (int i = 0; i < 17; i++)
            lights.Add(new LocalLight { Position = new Vector3(150, i, 0), Flux = 50 + i });
        Span<int> table = stackalloc int[LocalLightBudget.MaxLights];
        int count = LocalLightBudget.SelectTable(lights.ToArray(), table, 0f, out int lamps, out int beforeBounces, out int candidates);
        Assert.Equal(17, lamps);
        Assert.Equal(17 + LocalLightBudget.MaxFloodlights, beforeBounces);
        Assert.Equal(17 + LocalLightBudget.MaxFloodlights + LocalLightBudget.MaxBounces, count);
        Assert.Equal(617, candidates);
        for (int i = 0; i < 17; i++)
            Assert.Equal(lights.Count - 1 - i, table[i]);   // the lamps, brightest first

        // The tile masks (LocalLightGrid, LightCull.fx) hold every light of the table in two floats of 24 exact bits per
        // mask, and the cull pass's table fits the one row the shader expects; 1600 × 900 needs 50 × 29 tiles, one texel
        // each, 256 per row.
        Assert.True(LocalLightBudget.MaxLights <= 2 * WingSim.Engine.Graphics.Lighting.LocalLightGrid.LightsPerWord);
        Assert.Equal(1, WingSim.Engine.Graphics.Lighting.LocalLightGrid.TableRows);
        Assert.Equal((50 * 29 + 255) / 256, WingSim.Engine.Graphics.Lighting.LocalLightGrid.RowsFor(1600, 900));
    }

    // ---- Sprites ------------------------------------------------------------------------------------

    [Fact]
    public void SpriteFootprintConservesEnergyFromOneMetreToTenMiles()
    {
        float pixel = (float)(55.0 * Math.PI / 180 / 900);
        // 10 NM: a point (disc ≪ 1 px, the point-spread width).
        var far = LightSpriteMath.Footprint(18_520, 0.05f, 1e-3f, pixel);
        Assert.True(far.DiscRadius < 0.01f);
        Assert.Equal(LightSpriteMath.PointSpreadSigma, far.Sigma);
        // 1 m: a lens disc of the right angular size.
        var near = LightSpriteMath.Footprint(1, 0.05f, 1f, pixel);
        Assert.Equal(MathF.Atan(0.05f) / pixel, near.DiscRadius, 3);
        Assert.True(near.HalfSize > near.DiscRadius);
        foreach (var f in new[] { far, near })
            Assert.Equal(1f, LightSpriteMath.KernelArea(f.DiscRadius, f.Sigma) * f.InverseArea, 5);
        // Overflow guard: a landing light in the face grows a little glare, never a blob.
        var blinding = LightSpriteMath.Footprint(50, 0.1f, 1e6f, pixel);
        Assert.InRange(blinding.Sigma, LightSpriteMath.PointSpreadSigma, LightSpriteMath.MaxGlareSigma);
    }

    [Fact]
    public void DistantLightsAreDimmedAndReddenedByTheAtmosphere()
    {
        var near = LightSpriteMath.Transmittance(new Vector3(100, 0, 0), 600, 3.912f / 40_000, 1_400);
        var far = LightSpriteMath.Transmittance(new Vector3(18_520, 0, 0), 600, 3.912f / 40_000, 1_400);
        Assert.True(near.X > 0.99f);
        Assert.InRange(far.X, 0.05f, 0.5f);
        Assert.True(far.Z < far.X); // blue goes first (Rayleigh)
        // Looking down from 3 000 ft through thinner air transmits more than along the ground.
        var down = LightSpriteMath.Transmittance(new Vector3(18_000, -900, 0), 1_500, 3.912f / 40_000, 1_400);
        Assert.True(down.X > far.X);
    }

    // ---- Night sky ----------------------------------------------------------------------------------

    [Fact]
    public void MoonlessNightSkyMatchesMeasuredLevels()
    {
        // Zenith: 21.5–22 mag/arcsec² in V ≈ 2–3e-4 cd/m².
        Assert.InRange(Photometry.NightSkyLuminance, 2.0e-4, 3.0e-4);
        double magnitude = -2.5 * Math.Log10(Photometry.NightSkyLuminance / 10.8e4);
        Assert.InRange(magnitude, 21.5, 22.0);
        // Brighter towards the horizon (van Rhijn + extinction), 2.65× at the horizon, monotonic.
        Assert.Equal(1.0, Photometry.NightSkyGradient(1), 9);
        Assert.InRange(Photometry.NightSkyGradient(0), 2.5, 2.8);
        for (double mu = 0.05; mu <= 1; mu += 0.05)
            Assert.True(Photometry.NightSkyGradient(mu) < Photometry.NightSkyGradient(mu - 0.05));
        // Ground illuminance on a clear moonless night: 1–3e-3 lux.
        Assert.InRange(Photometry.NightSkyIlluminance, 1.0e-3, 3.0e-3);
        // The auto exposure bottoms out like a dark-adapted eye; the applied exposure stays in −4…−6.
        double applied = Photometry.MinEv100 - Photometry.ExposureCompensation(Photometry.MinEv100);
        Assert.InRange(applied, -6, -4);
    }
}
