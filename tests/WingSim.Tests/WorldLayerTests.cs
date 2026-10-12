using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Ocean;
using WingSim.Physics.Contact;
using WingSim.World.Terrain;
using WingSim.World.Terrain.Layers;
using WingSim.World.Terrain.Layers.Sources;
using WingSim.World.Terrain.Sources;

namespace WingSim.Tests;

/// <summary>
/// Workstream W2 (docs/WORLD_DATA.md §8): layer addressing, the surface tile format, the imagery colour
/// correction, the projection of the Sentinel-2 granules, and the water surface statistics, each against an
/// independent reference (PROJ, brute force, published constants).
/// </summary>
public class WorldLayerTests
{
    // ---- Addressing ------------------------------------------------------------------------------------

    [Fact]
    public void AncestorUvMapsChildCornersOntoTheParent()
    {
        var child = TileId.FromDegrees(11, -35.30, 149.13);
        for (int up = 1; up <= 4; up++)
        {
            var ancestor = child.AncestorAt(11 - up);
            var (scale, u0, v0) = TerrainLayers.UvToAncestor(child, ancestor);
            Assert.Equal(1.0 / (1 << up), scale, 12);
            // The child's north-west and south-east corners land where they are in the ancestor.
            Assert.Equal((child.West - ancestor.West) / ancestor.Span, u0, 9);
            Assert.Equal((ancestor.North - child.North) / ancestor.Span, v0, 9);
            Assert.Equal((child.East - ancestor.West) / ancestor.Span, u0 + scale, 9);
            Assert.Equal((ancestor.North - child.South) / ancestor.Span, v0 + scale, 9);
        }
        Assert.Throws<ArgumentException>(() => TerrainLayers.UvToAncestor(child, new TileId(9, 0, 0)));
    }

    [Fact]
    public void ImageryTexelsOfAChildAreTheParentsSubdivided()
    {
        // Texel centres at (i + ½)/N: the child's texels 2i and 2i + 1 straddle the parent's texel i + offset.
        var child = new TileId(11, 1519, 1290);
        double childTexel = child.Span / TerrainLayers.ImagerySize;
        double parentTexel = child.Parent.Span / TerrainLayers.ImagerySize;
        Assert.Equal(2 * childTexel, parentTexel, 12);
        double lon = child.West + 0.5 * childTexel;
        double parentColumn = (lon - child.Parent.West) / parentTexel - 0.5;
        Assert.Equal((child.X & 1) * TerrainLayers.ImagerySize / 2 - 0.25, parentColumn, 9);
        // 9.5 m texels at level 11, the 10 m of Sentinel-2.
        Assert.InRange(childTexel * TileId.MetresPerDegree, 9.4, 9.6);
    }

    private sealed class DiscFlattening(double latDeg, double lonDeg, double radiusM, double height) : ITerrainFlattening
    {
        public bool TryFlatten(double latitudeRad, double longitudeRad, double terrainHeight, out double h)
        {
            double dn = (latitudeRad * MathUtil.RadToDeg - latDeg) * TileId.MetresPerDegree;
            double de = (longitudeRad * MathUtil.RadToDeg - lonDeg) * TileId.MetresPerDegree * Math.Cos(latDeg * MathUtil.DegToRad);
            h = height;
            return dn * dn + de * de < radiusM * radiusM;
        }
    }

    [Fact]
    public void CoarseTilesNeverRiseAboveASmallAirport()
    {
        // A 1.5 km airport inside one 4.9 km cell of a level-4 tile at 755 m: no sample falls inside it, yet
        // the four corners of its cell must come down to the field (742 m), or a camera on the runway would sit
        // under the coarse terrain until finer tiles stream in (the "green sheet in the sky").
        var id = TileId.FromDegrees(4, -23.4341, -46.4825);
        var heights = TerrainTile.RentArray();
        Array.Fill(heights, 755f, 0, TerrainGrid.SampleCount);
        var tile = new TerrainTile(id, heights, null, TerrainSources.Etopo60);
        TerrainTileCache.ApplyFlattening(tile, new DiscFlattening(-23.4341, -46.4825, 1500, 742));
        var (col, row) = id.SampleCoordinates(-23.4341, -46.4825);
        int i0 = (int)Math.Floor(col), j0 = (int)Math.Floor(row);
        for (int dj = 0; dj <= 1; dj++)
        {
            for (int di = 0; di <= 1; di++)
                Assert.True(tile.Height(i0 + di, j0 + dj) <= 742.01f);
        }
        // Far from the airport nothing changes.
        Assert.Equal(755f, tile.Height(i0 + 10, j0 + 10));
        tile.Release();
    }

    // ---- Surface tiles -----------------------------------------------------------------------------------

    [Fact]
    public void SurfaceTileRoundTripsAndPlacesTheShoreBetweenTexels()
    {
        var id = TileId.FromDegrees(11, -35.30, 149.13);
        const int n = SurfaceTile.DefaultSize;
        var rgba = new byte[n * n * 4];
        for (int j = 0; j < n; j++)
        {
            for (int i = 0; i < n; i++)
            {
                int k = (j * n + i) * 4;
                // Water east of column 300: signed distance from the boundary at x = 299.5.
                rgba[k] = SurfaceTile.EncodeWater(i - 299.5);
                rgba[k + 1] = SurfaceTile.EncodeClass(i < 300 ? LandClass.BuiltUp : LandClass.Water, i >= 300 && j > 400);
                // A street one texel wide along row 100 (road surface where |j − 100| ≤ 0.5), no street data beyond 8 texels.
                rgba[k + 2] = Math.Abs(j - 100) > 8 ? SurfaceTile.NoRoads : SurfaceTile.EncodeRoad(Math.Abs(j - 100) - 0.5);
                rgba[k + 3] = SurfaceTile.EncodeLight(i < 300 ? 40 : 0);
            }
        }
        var tile = new SurfaceTile(id, rgba, SurfaceSources.WorldCover | SurfaceSources.OsmWater);
        var decoded = SurfaceTileCodec.Decode(SurfaceTileCodec.Encode(tile));
        Assert.Equal(id, decoded.Id);
        Assert.Equal(tile.Sources, decoded.Sources);
        Assert.Equal(rgba, decoded.Rgba);
        Assert.True(decoded.HasWater && decoded.HasLights);

        double Lon(double texelX) => id.West + (texelX + 0.5) / n * id.Span;
        double Lat(double texelY) => id.North - (texelY + 0.5) / n * id.Span;
        Assert.InRange(decoded.WaterDistance(Lat(100), Lon(299.4)), -0.2, 0.0);
        Assert.InRange(decoded.WaterDistance(Lat(100), Lon(299.6)), 0.0, 0.2);
        Assert.Equal(LandClass.BuiltUp, decoded.ClassAt(Lat(10), Lon(10)));
        Assert.Equal(LandClass.Water, decoded.ClassAt(Lat(10), Lon(400)));
        Assert.True(decoded.IsSea(Lat(450), Lon(400)));
        Assert.False(decoded.IsSea(Lat(100), Lon(400)));
        Assert.InRange(SurfaceTile.DecodeLight(decoded.Rgba[3]), 38, 42);
        // Streets: on the road, beside it, and no data far away.
        Assert.InRange(decoded.RoadDistance(Lat(100), Lon(10))!.Value, -0.6, -0.4);
        Assert.InRange(decoded.RoadDistance(Lat(103), Lon(10))!.Value, 2.4, 2.6);
        Assert.Null(decoded.RoadDistance(Lat(200), Lon(10)));
        Assert.Equal(1.0, SurfaceTile.RoadCoverage(decoded.Rgba[(100 * n + 10) * 4 + 2]), 3);
        Assert.Equal(0.0, SurfaceTile.RoadCoverage(decoded.Rgba[(103 * n + 10) * 4 + 2]), 3);
        Assert.Equal(1.0, SurfaceTile.RoadCoverage(SurfaceTile.NoRoads));
    }

    [Fact]
    public void LevelElevenSurfaceTilesCarryFineTexelsThroughTheCodec()
    {
        // Version 3: 1024² at level 11 (9.5 m texels), 512² elsewhere; the size travels in the header.
        Assert.Equal(SurfaceTile.FineSize, SurfaceTile.SizeFor(11));
        Assert.Equal(SurfaceTile.DefaultSize, SurfaceTile.SizeFor(10));
        var id = TileId.FromDegrees(11, -23.55, -46.63);
        const int n = SurfaceTile.FineSize;
        var rgba = new byte[n * n * 4];
        for (int j = 0; j < n; j++)
        {
            for (int i = 0; i < n; i++)
            {
                int k = (j * n + i) * 4;
                rgba[k] = SurfaceTile.EncodeWater(-3);
                rgba[k + 1] = SurfaceTile.EncodeClass(LandClass.BuiltUp, false);
                rgba[k + 2] = SurfaceTile.EncodeRoad(Math.Abs(i - 700) - 0.5);   // a street one texel (9.5 m) wide
                rgba[k + 3] = SurfaceTile.EncodeLight(i == 700 ? 100 : 0);
            }
        }
        var tile = SurfaceTileCodec.Decode(SurfaceTileCodec.Encode(new SurfaceTile(id, rgba, SurfaceSources.WorldCover)));
        Assert.Equal(n, tile.Size);
        Assert.Equal(rgba, tile.Rgba);
        double lat = id.North - id.Span / 2, lon = id.West + (700 + 0.5) / n * id.Span;
        Assert.InRange(tile.RoadDistance(lat, lon)!.Value, -0.6, -0.4);
        Assert.Equal(LandClass.BuiltUp, tile.ClassAt(lat, lon));
        // Area mean over 3 × 3 texels around the street: a third of the street-surface radiance.
        Assert.InRange(tile.MeanRadiance(lat, lon), 100 / 3.0 * 0.9, 100 / 3.0 * 1.1);
    }

    [Fact]
    public void VersionOneSurfaceTilesMoveTheSeaIntoTheClassChannel()
    {
        // A v1 file: B = 255 on sea texels. Read back as v2: G carries the sea flag, B has no streets.
        var id = TileId.FromDegrees(11, -22.95, -43.17);
        const int n = SurfaceTile.DefaultSize;
        var rgba = new byte[n * n * 4];
        for (int k = 0; k < n * n; k++)
        {
            rgba[k * 4] = SurfaceTile.EncodeWater(4);
            rgba[k * 4 + 1] = (byte)((int)LandClass.Water * SurfaceTile.ClassScale);
            rgba[k * 4 + 2] = (byte)(k % n < n / 2 ? 255 : 0);
        }
        var file = SurfaceTileCodec.Encode(new SurfaceTile(id, rgba, SurfaceSources.OsmWater));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(4), 1);
        var tile = SurfaceTileCodec.Decode(file);
        double lat = id.North - id.Span / 2;
        Assert.True(tile.IsSea(lat, id.West + id.Span * 0.25));
        Assert.False(tile.IsSea(lat, id.West + id.Span * 0.75));
        Assert.Equal(LandClass.Water, tile.ClassAt(lat, id.West + id.Span * 0.25));
        Assert.Null(tile.RoadDistance(lat, id.West + id.Span * 0.25));
    }

    [Fact]
    public void LandClassesFollowWorldCoverAndDriveTheGearSurface()
    {
        Assert.Equal(LandClass.Tree, LandClasses.FromWorldCover(10));
        Assert.Equal(LandClass.Mangrove, LandClasses.FromWorldCover(95));
        Assert.Equal(LandClass.Moss, LandClasses.FromWorldCover(100));
        Assert.Equal(LandClass.None, LandClasses.FromWorldCover(0));
        Assert.Equal(SurfaceType.Water, LandClasses.ToSurfaceType(LandClass.Water));
        Assert.Equal(SurfaceType.Dirt, LandClasses.ToSurfaceType(LandClass.Bare));
        Assert.Equal(SurfaceType.Grass, LandClasses.ToSurfaceType(LandClass.Crop));
    }

    [Fact]
    public void SignedDistanceMatchesBruteForce()
    {
        const int w = 37, h = 29;
        var inside = new bool[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
                inside[y * w + x] = (x - 18) * (x - 18) + (y - 12) * (y - 12) < 70 || (x > 30 && y < 5);
        }
        var signed = DistanceTransform.SignedDistance(inside, w, h);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                double best = double.MaxValue;
                for (int yy = 0; yy < h; yy++)
                {
                    for (int xx = 0; xx < w; xx++)
                    {
                        if (inside[yy * w + xx] != inside[y * w + x])
                            best = Math.Min(best, Math.Sqrt((x - xx) * (x - xx) + (y - yy) * (y - yy)));
                    }
                }
                double expected = inside[y * w + x] ? best - 0.5 : 0.5 - best;
                Assert.Equal(expected, signed[y * w + x], 4);
            }
        }
    }

    // ---- Imagery colour ------------------------------------------------------------------------------------

    [Fact]
    public void HazeRemovalRecoversTheDarkObjectAndKeepsRayleighOrder()
    {
        // A scene of land reflectances whose darkest 1 % sit at the forest floor, plus a known haze.
        const int count = 20_000;
        var red = new float[count];
        var green = new float[count];
        var blue = new float[count];
        const float hazeBlue = 0.020f;
        float hazeGreen = (float)(hazeBlue * Math.Pow(ImageryColour.BlueNm / ImageryColour.GreenNm, 4));
        float hazeRed = (float)(hazeBlue * Math.Pow(ImageryColour.BlueNm / ImageryColour.RedNm, 4));
        for (int k = 0; k < count; k++)
        {
            float t = k / (float)count; // 0 = darkest
            red[k] = ImageryColour.FloorRed + 0.15f * t + hazeRed;
            green[k] = ImageryColour.FloorGreen + 0.15f * t + hazeGreen;
            blue[k] = ImageryColour.FloorBlue + 0.12f * t + hazeBlue;
        }
        var (hr, hg, hb) = ImageryColour.EstimateHaze(red, green, blue);
        Assert.Equal(hazeBlue, (double)hb, 0.001);
        Assert.Equal(hazeGreen, (double)hg, 0.001);
        Assert.Equal(hazeRed, (double)hr, 0.001);
        Assert.True(hb > hg && hg > hr);

        // A genuinely bright scene (snow, no haze) loses nothing it cannot explain by the blue haze.
        Array.Fill(red, 0.7f);
        Array.Fill(green, 0.72f);
        Array.Fill(blue, 0.75f);
        var bright = ImageryColour.EstimateHaze(red, green, blue);
        Assert.True(bright.Blue <= ImageryColour.MaxBlueHaze);
        Assert.True(bright.Red <= bright.Blue * 0.3f && bright.Green <= bright.Blue * 0.6f);
    }

    [Fact]
    public void AlbedoIsReflectanceMinusHazeWithoutGain()
    {
        // BOA reflectance is the albedo: no brightening (the renderer lights it with the real sun).
        Assert.Equal(0.05f, ImageryColour.ToAlbedo(0.05f, 0), 6);
        Assert.Equal(0.03f, ImageryColour.ToAlbedo(0.05f, 0.02f), 6);
        Assert.Equal(0f, ImageryColour.ToAlbedo(0.01f, 0.02f));
        // sRGB encoding of the stored tiles round-trips within one code.
        for (int code = 0; code < 256; code++)
            Assert.Equal(code, ImageryColour.LinearToSrgb8(ImageryColour.Srgb8ToLinear((byte)code)));
        // Typical Sentinel-2 L2A grassland (0.04, 0.07, 0.035) stays within the calibrated palette's range.
        Assert.InRange(ImageryColour.LinearToSrgb8(0.07f), 70, 80);
    }

    // ---- Projection --------------------------------------------------------------------------------------

    [Theory]
    // Reference values: PROJ 9 (pyproj 3.7) EPSG:4326 → EPSG:327zz / 326zz.
    [InlineData(-35.30, 149.13, 55, true, 693668.9096, 6091606.4747)]
    [InlineData(-36.10, 150.20, 55, true, 788090.0035, 6000217.0454)]
    [InlineData(-23.4356, -46.4731, 23, true, 349511.8164, 7407488.5859)]
    [InlineData(-24.00, -45.10, 23, true, 489828.8891, 7345769.8514)]
    [InlineData(-32.6532, -70.0109, 19, true, 405196.1527, 6386706.9928)]
    [InlineData(78.0, 15.0, 33, false, 500000.0000, 8658369.5858)]
    [InlineData(0.5, 9.0, 33, false, -168856.2015, 55571.5055)]
    public void UtmMatchesProj(double lat, double lon, int zone, bool south, double easting, double northing)
    {
        var (e, n) = TransverseMercator.ToUtm(lat * MathUtil.DegToRad, lon * MathUtil.DegToRad, zone, south);
        Assert.Equal(easting, e, 0.001); // 1 mm (Krüger's 6th order is good to nanometres)
        Assert.Equal(northing, n, 0.001);
        var (lat2, lon2) = TransverseMercator.FromUtm(e, n, zone, south);
        Assert.Equal(lat, lat2 * MathUtil.RadToDeg, 9);
        Assert.Equal(lon, lon2 * MathUtil.RadToDeg, 9);
    }

    // ---- FFT, wave spectrum, Cox–Munk -----------------------------------------------------------------------

    [Fact]
    public void FftMatchesTheDirectSum()
    {
        const int n = 16;
        var fft = new Fft(n);
        var re = new double[n];
        var im = new double[n];
        var x = new (double Re, double Im)[n];
        for (int k = 0; k < n; k++)
        {
            x[k] = (Math.Sin(k * 1.3) + 0.2 * k, Math.Cos(k * 0.7));
            (re[k], im[k]) = x[k];
        }
        fft.Inverse(re, im);
        for (int t = 0; t < n; t++)
        {
            double sr = 0, si = 0;
            for (int k = 0; k < n; k++)
            {
                double a = 2 * Math.PI * k * t / n;
                sr += x[k].Re * Math.Cos(a) - x[k].Im * Math.Sin(a);
                si += x[k].Re * Math.Sin(a) + x[k].Im * Math.Cos(a);
            }
            Assert.Equal(sr, re[t], 9);
            Assert.Equal(si, im[t], 9);
        }
    }

    [Theory]
    [InlineData(5.0)]
    [InlineData(10.0)]
    [InlineData(20.0)]
    public void PiersonMoskowitzMatchesPublishedSeaState(double wind)
    {
        double u = OceanSpectrum.Wind19(wind), g = OceanSpectrum.Gravity;
        // Pierson & Moskowitz (1964): H_s = 0.21 U₁₉.₅² / g, ω_p = 0.877 g / U₁₉.₅ (Tucker & Pitt 2001, §5).
        Assert.Equal(0.21 * u * u / g, OceanSpectrum.SignificantWaveHeight(wind), 0.01 * u * u / g);
        Assert.Equal(0.877 * g / u, OceanSpectrum.PeakFrequency(wind), 0.002 * g / u);
        // The density integrates to the closed-form variance, and its directional form to the same.
        double m0 = 0;
        for (double w = 0.05; w < 20; w += 0.0005)
            m0 += OceanSpectrum.Density(w, wind) * 0.0005;
        Assert.Equal(OceanSpectrum.HeightVariance(wind), m0, OceanSpectrum.HeightVariance(wind) * 0.01);
        double dk = 0.002, m0k = 0;
        for (double kx = -2; kx < 2; kx += dk)
        {
            for (double kz = -2; kz < 2; kz += dk)
                m0k += OceanSpectrum.WavenumberDensity(kx + dk / 2, kz + dk / 2, wind, 0.6, 0.8) * dk * dk;
        }
        Assert.Equal(m0, m0k, m0 * 0.03);
        // Resolved slope variance: closed form (exponential integral) against direct integration of k² S(k).
        double kc = 3.0, slope = 0;
        for (double w = 0.05; w < Math.Sqrt(g * kc); w += 0.0002)
            slope += Math.Pow(w, 4) / (g * g) * OceanSpectrum.Density(w, wind) * 0.0002;
        Assert.Equal(slope, OceanSpectrum.ResolvedSlopeVariance(kc, wind), slope * 0.01);
    }

    [Fact]
    public void ExponentialIntegralMatchesTables()
    {
        // Abramowitz & Stegun table 5.1.
        Assert.Equal(4.0379296, OceanSpectrum.ExponentialIntegral(0.01), 6);
        Assert.Equal(0.5597736, OceanSpectrum.ExponentialIntegral(0.5), 6);
        Assert.Equal(0.2193839, OceanSpectrum.ExponentialIntegral(1.0), 6);
        Assert.Equal(0.0011483, OceanSpectrum.ExponentialIntegral(5.0), 6);
    }

    [Theory]
    // Cox & Munk (1954), clean surface: σ² = 0.003 + 5.12e-3 U₁₂.₅ (their Fig. 4 data: ~0.02 at 3.5 m/s, ~0.05 at 9.5 m/s).
    [InlineData(3.5, 0.0211)]
    [InlineData(9.5, 0.0521)]
    [InlineData(13.0, 0.0702)]
    public void GlintWidthFollowsCoxMunk(double wind, double expectedVariance)
    {
        double variance = OceanSpectrum.CoxMunkSlopeVariance(wind);
        Assert.Equal(expectedVariance, variance, 0.0015);
        // The glint's half width at half maximum (nadir sun and view) from the Beckmann facet density the
        // shader uses (m² = σ²): find where D(θ_h) falls to half, the reflection turns by 2θ_h.
        double m = OceanSpectrum.BeckmannRoughness(variance);
        double Beckmann(double th) => Math.Exp(-Math.Pow(Math.Tan(th) / m, 2)) / (Math.PI * m * m * Math.Pow(Math.Cos(th), 4));
        double peak = Beckmann(0), theta = 0;
        while (Beckmann(theta) > peak / 2)
            theta += 1e-5;
        double numeric = 2 * theta;
        Assert.Equal(OceanSpectrum.GlintHalfWidth(variance), numeric, 1e-4);
        // Cox and Munk's Gaussian slopes alone: the cos⁻⁴ of the half-vector density widens it by a few per cent.
        double gaussian = 2 * Math.Atan(Math.Sqrt(variance * Math.Log(2)));
        Assert.Equal(gaussian, numeric, 0.08 * numeric);
        // Wider with wind: ~14° at 3.5 m/s, ~27° at 13 m/s.
        Assert.InRange(OceanSpectrum.GlintHalfWidth(variance) * MathUtil.RadToDeg, 12, 28);
    }

    [Fact]
    public void LakesAreMirrorsInCalmAirAndWhitecapsStartNearSevenMetresPerSecond()
    {
        Assert.True(OceanSpectrum.InlandSlopeVariance(0.5) < 5e-4);
        Assert.True(OceanSpectrum.InlandSlopeVariance(8) > 0.02);
        // Monahan & O'Muircheartaigh (1980): W = 3.84e-6 U^3.41 — 0.3 % at 7 m/s, ~1 % at 10 m/s, ~4 % at 15 m/s.
        Assert.Equal(0.0029, OceanSpectrum.WhitecapCoverage(7), 0.0002);
        Assert.Equal(0.0099, OceanSpectrum.WhitecapCoverage(10), 0.0003);
        Assert.Equal(0.0391, OceanSpectrum.WhitecapCoverage(15), 0.001);
    }

    [Fact]
    public void WaveComponentsCarryTheSpectrumAndTileSeamlessly()
    {
        // The GPU sum (OceanWaves.fx): band variances from the closed form, integer wavevectors, a 120 s loop.
        var waves = new OceanWaveComponents(7);
        double patch = 409.6 * Math.Cos(24 * Math.PI / 180), kMin = 2 * Math.PI / patch, kMax = Math.PI * 128 / patch;
        waves.Build(10, 0.6, 0.8, patch, kMin, kMax);
        double expected = OceanSpectrum.ResolvedSlopeVariance(kMax, 10) - OceanSpectrum.ResolvedSlopeVariance(kMin, 10);
        Assert.Equal(expected, waves.SlopeVariance(), expected * 1e-9);
        double sum = 0;
        const int n = 64;
        for (int j = 0; j < n; j++)
        {
            for (int i = 0; i < n; i++)
            {
                var (su, sv) = waves.Slope((i + 0.5) / n, (j + 0.5) / n, 3.7);
                sum += su * su + sv * sv;
            }
        }
        Assert.Equal(expected, sum / (n * n), expected * 0.25);
        var a = waves.Slope(0.3, 0.7, 12.5);
        var b = waves.Slope(1.3, -0.3, 12.5 + OceanWaveComponents.LoopSeconds);
        Assert.Equal(a.U, b.U, 9);
        Assert.Equal(a.V, b.V, 9);
        // Directions follow the wind (cos² spreading): most energy runs with it.
        double along = 0, across = 0;
        for (int i = 0; i < OceanWaveComponents.Count; i++)
        {
            double len = Math.Sqrt(waves.Nu[i] * waves.Nu[i] + waves.Nv[i] * waves.Nv[i]);
            double c = (waves.Nu[i] * 0.6 + waves.Nv[i] * 0.8) / len;
            along += waves.SlopeAmplitude[i] * waves.SlopeAmplitude[i] * c * c;
            across += waves.SlopeAmplitude[i] * waves.SlopeAmplitude[i] * (1 - c * c);
        }
        Assert.True(along > 2 * across);
    }

    [Fact]
    public void WaveFieldCarriesTheSpectrumSlopeVariance()
    {
        var field = new OceanWaveField();
        field.Configure(10, 0.6, 0.8, 512);
        field.Update(37.5);
        double measured = field.MeasuredSlopeVariance(0) + field.MeasuredSlopeVariance(1);
        double expected = field.ResolvedSlopeVariance - OceanSpectrum.ResolvedSlopeVariance(2 * Math.PI / field.PatchA, 10);
        Assert.Equal(expected, measured, expected * 0.15);
        // Resolved + unresolved = Cox–Munk.
        Assert.Equal(OceanSpectrum.CoxMunkSlopeVariance(10), field.ResolvedSlopeVariance + field.UnresolvedSlopeVariance, 1e-9);
        // Waves run with the wind: slopes along the wind exceed those across it.
        double along = 0, across = 0;
        for (int k = 0; k < OceanWaveField.Size * OceanWaveField.Size; k++)
        {
            double sx = field.SlopesA[2 * k], sz = field.SlopesA[2 * k + 1];
            along += Math.Pow(0.6 * sx + 0.8 * sz, 2);
            across += Math.Pow(-0.8 * sx + 0.6 * sz, 2);
        }
        Assert.True(along > 2 * across);
    }

    // ---- Night-light field (skyglow sources) --------------------------------------------------------------

    [Fact]
    public void NightLightFieldAveragesRadianceIntoLuminanceCells()
    {
        // A level-6 surface tile: no light in its western half, code 120 (≈ 31 nW cm⁻² sr⁻¹) in the eastern half.
        string dir = Directory.CreateTempSubdirectory("wingsim-nightlights").FullName;
        try
        {
            var id = TileId.FromDegrees(6, -23.5, -46.5);
            var rgba = new byte[SurfaceTile.DefaultSize * SurfaceTile.DefaultSize * 4];
            for (int j = 0; j < SurfaceTile.DefaultSize; j++)
                for (int i = SurfaceTile.DefaultSize / 2; i < SurfaceTile.DefaultSize; i++)
                    rgba[(j * SurfaceTile.DefaultSize + i) * 4 + 3] = 120;
            string path = TerrainLayers.SurfacePath(dir, id);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, SurfaceTileCodec.Encode(new SurfaceTile(id, rgba, SurfaceSources.BlackMarble)));

            using var cache = new SurfaceTileCache(dir, 4, 11);
            double lat = id.North - id.Span / 2, lon = id.West + id.Span / 2; // on the boundary
            cache.PreloadBlocking(lat, lon);
            var field = new NightLightField(cache);
            Assert.Equal(6, field.Level); // 610 m texels for 500 m samples

            Assert.True(field.Update(lat, lon));
            Assert.False(field.Update(lat, lon)); // nothing moved, no new tiles
            Assert.Equal(1, field.Version);
            Assert.Equal(NightLightField.GridSize * NightLightField.GridSize, field.ValidCells); // the tile covers the whole grid

            double lit = SurfaceTile.DecodeLight(120) * 1e-5 * 300; // cd/m²
            Assert.Equal(0.093, lit, 9); // 2^(120/24) − 1 = 31 nW cm⁻² sr⁻¹ at 300 lm/W
            var cells = field.Luminance;
            for (int row = 0; row < NightLightField.GridSize; row++)
            {
                Assert.Equal(0, cells[row * NightLightField.GridSize], 6);                    // western column: dark
                Assert.Equal(lit, cells[row * NightLightField.GridSize + NightLightField.GridSize - 1], 4); // eastern column: lit
            }
            // The boundary lies within half a cell of the centre: the mean over the field is half the lit value.
            Assert.InRange(field.MeanWithin(100_000), 0.4 * lit, 0.6 * lit);

            var (east, north) = field.CellOffset(0, NightLightField.GridSize - 1);
            Assert.Equal(7.5 * field.CellMetres, east, 9);
            Assert.Equal(7.5 * field.CellMetres, north, 9);

            // Far from any baked tile: no data, which is not the same as dark.
            Assert.True(field.Update(10.0, 10.0));
            Assert.Equal(0, field.ValidCells);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData(10.0, 0.0)]
    [InlineData(3.0, 0.0)]
    [InlineData(-0.5, 0.5)]
    [InlineData(-4.0, 1.0)]
    [InlineData(-30.0, 1.0)]
    public void StreetLightsComeOnThroughCivilTwilight(double sunElevation, double expected) =>
        Assert.Equal(expected, NightLightField.LightsOn(sunElevation), 9);

    // ---- Blue Marble base map colour -------------------------------------------------------------------

    [Fact]
    public void BlueMarbleColourMeetsTheSentinelAlbedoOfEveryCalibrationSite()
    {
        // Luminance fits (quantile matching) of four sites: the pooled curve is within 20 % of each at Y = 0.04.
        (double A, double Gamma)[] sites = [(0.522, 0.687), (0.478, 0.563), (0.920, 0.801), (0.761, 0.789)];
        foreach (var (a, gamma) in sites)
            Assert.InRange(BlueMarbleColour.AlbedoLuminance(0.04) / (a * Math.Pow(0.04, gamma)), 0.8, 1.2);

        // The hue is BMNG's own: a sandy desert stays sand-coloured (red > green > blue in the same ratios), and a
        // bright neutral stays neutral (no lilac snow).
        var sand = BlueMarbleColour.ToAlbedo(0.45f, 0.30f, 0.15f);
        Assert.Equal(0.45 / 0.30, sand.R / sand.G, 3);
        Assert.Equal(0.30 / 0.15, sand.G / sand.B, 3);
        Assert.Equal(BlueMarbleColour.AlbedoLuminance(BlueMarbleColour.Luminance(0.45f, 0.30f, 0.15f)),
            BlueMarbleColour.Luminance(sand.R, sand.G, sand.B), 4);
        var grey = BlueMarbleColour.ToAlbedo(0.4f, 0.4f, 0.4f);
        Assert.Equal(grey.R, grey.B, 5);
        // Saturated white goes to fresh-snow albedo; vegetation is untouched by that blend; monotonic in brightness.
        Assert.Equal(BlueMarbleColour.SnowAlbedo, BlueMarbleColour.ToAlbedo(1, 1, 1).G, 4);
        double previous = 0;
        for (int v = 1; v <= 100; v++)
        {
            double y = BlueMarbleColour.AlbedoLuminance(v / 100.0);
            Assert.True(y > previous);
            previous = y;
        }
    }

    // ---- Imagery albedo reads (roof tints) -------------------------------------------------------------

    [Fact]
    public void ImageryAlbedoReaderTakesTheMedianInsideTheFootprint()
    {
        string dir = Directory.CreateTempSubdirectory("wingsim-imagery").FullName;
        try
        {
            // A level-11 tile: terracotta west half (sRGB 180, 90, 60), concrete east half (150, 150, 150).
            var id = TileId.FromDegrees(11, -22.97, -43.18);
            const int n = TerrainLayers.ImagerySize;
            var pixels = new byte[n * n * 3];
            for (int j = 0; j < n; j++)
            {
                for (int i = 0; i < n; i++)
                {
                    int k = (j * n + i) * 3;
                    (pixels[k], pixels[k + 1], pixels[k + 2]) = i < n / 2 ? ((byte)180, (byte)90, (byte)60) : ((byte)150, (byte)150, (byte)150);
                }
            }
            using (var stream = new MemoryStream())
            {
                new StbImageWriteSharp.ImageWriter().WriteJpg(pixels, n, n, StbImageWriteSharp.ColorComponents.RedGreenBlue, stream, 95);
                TerrainLayers.WriteAtomic(TerrainLayers.ImageryPath(dir, id), stream.ToArray());
            }
            var reader = new ImageryAlbedoReader(dir);
            double texel = id.Span / n, midLon = id.West + id.Span / 2, lat = id.North - id.Span / 2;

            // A 10 × 10 texel box mostly in the west half (7 columns west, 3 east): the median is terracotta.
            var roof = reader.MedianAlbedo(lat - 5 * texel, midLon - 7 * texel, lat + 5 * texel, midLon + 3 * texel);
            Assert.NotNull(roof);
            Assert.Equal(ImageryColour.Srgb8ToLinear(180), roof.Value.R, 2);
            Assert.Equal(ImageryColour.Srgb8ToLinear(90), roof.Value.G, 2);
            // The same box with a ring that keeps only its east part: concrete.
            double[] ringLat = [lat - 5 * texel, lat - 5 * texel, lat + 5 * texel, lat + 5 * texel];
            double[] ringLon = [midLon + 0.5 * texel, midLon + 3 * texel, midLon + 3 * texel, midLon + 0.5 * texel];
            var east = reader.MedianAlbedo(lat - 5 * texel, midLon - 7 * texel, lat + 5 * texel, midLon + 3 * texel, ringLat, ringLon);
            Assert.Equal(ImageryColour.Srgb8ToLinear(150), east!.Value.G, 2);
            // No imagery there: null.
            Assert.Null(reader.MedianAlbedo(10, 10, 10.001, 10.001));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // ---- Summit corrections (radar DEM tops cut short) ----------------------------------------------------

    [Fact]
    public void SummitCorrectionRaisesTheDomeToTheSurveyedTopAndLeavesTheFoot()
    {
        // A Gaussian dome like the GLO-30 Sugarloaf: 330 m top, σ 150 m, on sea-level ground.
        const double lat0 = -22.9495, lon0 = -43.1555, metres = 111_195;
        double cos = Math.Cos(lat0 * Math.PI / 180);
        double Dome(double lat, double lon)
        {
            double y = (lat - lat0) * metres, x = (lon - lon0) * metres * cos;
            return 330 * Math.Exp(-(x * x + y * y) / (2 * 150.0 * 150.0));
        }
        var summits = new SummitCorrections(
            [new Summit(lat0 + 30 / metres, lon0, 396, "Pão de Açúcar"),   // node placed 30 m off the DEM top
             new Summit(lat0 + 0.05, lon0, 500, "too far below the DEM: nothing there"),
             new Summit(lat0, lon0 + 0.05, 1000, "deficit beyond the plausible")],
            Dome);
        var c = summits.CorrectionOf(0);
        Assert.NotNull(c);
        Assert.Equal(330, c.Value.Maximum, 0);
        Assert.Equal(66, c.Value.Deficit, 0);
        Assert.Null(summits.CorrectionOf(1));   // no relief there (flat ground)
        Assert.Null(summits.CorrectionOf(2));

        Assert.Equal(396, summits.Correct(lat0, lon0, Dome(lat0, lon0)), 0);      // top: surveyed height
        double midLat = lat0 + 150 / metres;                                       // one σ out: 200 m in the DEM
        double raised = summits.Correct(midLat, lon0, Dome(midLat, lon0));
        Assert.InRange(raised - Dome(midLat, lon0), 15, 30);                       // the upper slope steepens a little
        double footLat = lat0 + 450 / metres;
        Assert.Equal(Dome(footLat, lon0), summits.Correct(footLat, lon0, Dome(footLat, lon0)), 1);   // the foot stays
        Assert.Equal(12.0, summits.Correct(lat0 + 0.02, lon0, 12.0));              // outside the radius: untouched
    }
}
