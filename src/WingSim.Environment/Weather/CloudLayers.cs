using System.Globalization;
using System.Runtime.CompilerServices;
using WingSim.Core.Mathematics;

namespace WingSim.Environment.Weather;

/// <summary>
/// Cloud genera handled by the weather model. The order is part of the data contract with the renderer
/// (it is uploaded as a number), so new values are appended, never inserted.
/// </summary>
public enum CloudType
{
    /// <summary>Cumulus (humilis/mediocris): flat base, cauliflower top, isolated cells.</summary>
    Cumulus,

    /// <summary>Stratocumulus: rolls and large cells, flat-ish top.</summary>
    Stratocumulus,

    /// <summary>Stratus: featureless sheet, flat base and top; fog when the base reaches the ground.</summary>
    Stratus,

    /// <summary>Altocumulus: small mid-level cells (sheep clouds).</summary>
    Altocumulus,

    /// <summary>Altostratus: smooth mid-level sheet, sun visible "as through frosted glass".</summary>
    Altostratus,

    /// <summary>Nimbostratus: thick, uniform rain layer with a diffuse base.</summary>
    Nimbostratus,

    /// <summary>Cumulonimbus / towering cumulus: very deep convective cells with an anvil.</summary>
    Cumulonimbus,

    /// <summary>Cirrus (fibrous streaks, "mares' tails"): thin ice layer, rendered as a 2D sheet.</summary>
    Cirrus,

    /// <summary>Towering cumulus (TCU, cumulus congestus): deep convective towers without an anvil.</summary>
    ToweringCumulus,

    /// <summary>Cirrostratus: transparent, nearly uniform ice veil (halo phenomena); a 2D sheet.</summary>
    Cirrostratus,

    /// <summary>Cirrocumulus: small rippled ice cells (mackerel sky); a 2D sheet.</summary>
    Cirrocumulus,
}

/// <summary>
/// Per-genus constants shared by physics and rendering. The vertical profile is
/// <c>P(h) = smoothstep(a, b, h)·(1 − smoothstep(c, d, h))</c> over the normalised height h ∈ [0, 1] of the
/// layer (docs/research/05 §4.5, after Schneider &amp; Vos 2015 "density height gradients").
/// </summary>
/// <param name="ProfileA">Profile ramp-in start.</param>
/// <param name="ProfileB">Profile ramp-in end.</param>
/// <param name="ProfileC">Profile ramp-out start.</param>
/// <param name="ProfileD">Profile ramp-out end.</param>
/// <param name="SigmaMax">Peak extinction coefficient, 1/m (σ = 3·LWC/(2·ρw·rₑ); docs/research/05 §4.4).</param>
/// <param name="EffectiveRadius">Droplet effective radius rₑ, m (relates σ to liquid water content).</param>
/// <param name="CellSize">Size of the weather-map cells, m: cloud <em>clusters</em> and clear areas, not
/// individual clouds (those come from the 3D noise at <paramref name="ShapeScale"/>).</param>
/// <param name="Cellularity">0 = stratiform field (smooth fbm), 1 = convective clustering (inverted Worley).</param>
/// <param name="Spread">How much the local coverage varies around the layer coverage (0 = uniform deck).</param>
/// <param name="Erosion">Render only: weight of the high-frequency Worley noise that erodes the edges.</param>
/// <param name="Anvil">Render and physics: widening of the coverage towards the top (Nubis 2015 "anvil bias").</param>
/// <param name="ShapeScale">Render only: size of one tile of the 3D Perlin–Worley shape noise, m; one tile
/// holds about four cloud cells, so individual clouds are ~ShapeScale/4 wide.</param>
public readonly record struct CloudTypeProfile(
    double ProfileA, double ProfileB, double ProfileC, double ProfileD,
    double SigmaMax, double EffectiveRadius,
    double CellSize, double Cellularity, double Spread,
    double Erosion, double Anvil, double ShapeScale)
{
    /// <summary>Normalised vertical density profile at height <paramref name="h"/> (0 = base, 1 = top).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double Height(double h)
    {
        if (h < 0 || h > 1) return 0;
        return MathUtil.SmoothStep(ProfileA, ProfileB, h) * (1.0 - MathUtil.SmoothStep(ProfileC, ProfileD, h));
    }

    /// <summary>∫₀¹ <see cref="Height"/>(h) dh (midpoint rule, 256 intervals): the share of the layer's thickness that
    /// counts at the peak extinction, so the cloudy part's vertical optical depth is σmax · thickness · this.</summary>
    public double HeightIntegral()
    {
        const int N = 256;
        double sum = 0;
        for (int i = 0; i < N; i++)
            sum += Height((i + 0.5) / N);
        return sum / N;
    }
}

/// <summary>
/// One cloud layer as reported by METAR/forecast data: genus, coverage in oktas and the base/top altitudes
/// (m above mean sea level). Wind drifts the layer's weather field (m/s, east/north) from <see cref="DriftEast"/>,
/// <see cref="DriftNorth"/> at <see cref="CloudLayers.DriftEpoch"/>.
/// </summary>
public readonly record struct CloudLayer(CloudType Type, int CoverageOktas, double BaseMsl, double TopMsl,
    double WindEast = 0, double WindNorth = 0)
{
    /// <summary>Fraction of the sky covered: <see cref="CoverageFraction"/> when set, otherwise <c>oktas / 8</c>.</summary>
    public double Coverage => CoverageFraction is { } f ? Math.Clamp(f, 0, 1) : Math.Clamp(CoverageOktas, 0, 8) / 8.0;

    /// <summary>
    /// Continuous cover 0–1 overriding the oktas (weather transitions fade layers in and out smoothly).
    /// </summary>
    public double? CoverageFraction { get; init; }

    /// <summary>
    /// Which offset of the shared weather field this layer samples (<see cref="CloudWeatherMap.LayerOffset"/>);
    /// null = its index. A stable slot keeps a layer's clouds in place when layers are added below it.
    /// </summary>
    public int? FieldSlot { get; init; }

    /// <summary>
    /// Displacement of the layer's weather field towards the east at <see cref="CloudLayers.DriftEpoch"/>, m: the wind
    /// integrated over the layers this one continues (<see cref="CloudLayers.ContinueDrift"/>).
    /// </summary>
    public double DriftEast { get; init; }

    /// <summary>Displacement of the layer's weather field towards the north at <see cref="CloudLayers.DriftEpoch"/>, m.</summary>
    public double DriftNorth { get; init; }

    /// <summary>Layer thickness, m.</summary>
    public double Thickness => TopMsl - BaseMsl;
}

/// <summary>
/// The cloud state of the weather: up to <see cref="MaxVolumetricLayers"/> volumetric layers plus one cirrus
/// sheet, and a seeded procedural <see cref="CloudWeatherMap"/> that sets the <em>local</em> cloud fraction
/// of each layer (clusters and clear areas, mean = oktas/8). This is the single source of truth shared by
/// physics (in-cloud visibility, turbulence, icing — docs/research/03 §7.1 and §8.4) and the volumetric
/// renderer: physics samples the analytic area-mean extinction <see cref="Extinction"/>; the renderer
/// places individual clouds with 3D Perlin–Worley noise whose threshold is calibrated so that the covered
/// fraction equals the same local coverage (Schneider, "Nubis", SIGGRAPH 2015/2017).
/// </summary>
/// <remarks>
/// Horizontal coordinates are east/north metres in the local tangent plane of the world anchor; altitudes
/// are metres MSL. Everything is deterministic for a given seed and immutable after construction, so it is
/// safe to read from the physics thread while the renderer reads it too. Sampling allocates nothing.
/// </remarks>
public sealed class CloudLayers
{
    /// <summary>Volumetric layers the renderer can draw at once (shader constant budget).</summary>
    public const int MaxVolumetricLayers = 4;

    private readonly CloudLayer[] _volumetric;
    private readonly double[] _median;
    private readonly double[] _gain;

    /// <summary>Creates the cloud state from <paramref name="layers"/> with a weather map seeded by <paramref name="seed"/>.</summary>
    /// <exception cref="ArgumentException">More than four volumetric layers, more than one cirrus layer,
    /// a top below its base, or overlapping volumetric layers.</exception>
    public CloudLayers(IEnumerable<CloudLayer> layers, int seed = 1)
        : this(layers, CloudWeatherMap.ForSeed(seed))
    {
    }

    /// <summary>
    /// Creates the cloud state from <paramref name="layers"/> over an existing weather map. Scenario
    /// transitions rebuild the layers many times with the same field: sharing the map keeps them cheap and
    /// lets the renderer keep its weather texture and temporal history.
    /// </summary>
    public CloudLayers(IEnumerable<CloudLayer> layers, CloudWeatherMap map)
    {
        ArgumentNullException.ThrowIfNull(layers);
        ArgumentNullException.ThrowIfNull(map);
        Seed = map.Seed;
        WeatherMap = map;
        var volumetric = new List<CloudLayer>();
        foreach (var layer in layers)
        {
            if (!(layer.TopMsl > layer.BaseMsl))
                throw new ArgumentException($"Cloud layer top ({layer.TopMsl} m) must be above its base ({layer.BaseMsl} m).", nameof(layers));
            if (layer.Coverage <= 0)
                continue;
            if (IsSheet(layer.Type))
            {
                if (Cirrus is not null)
                    throw new ArgumentException("Only one cirrus layer is supported.", nameof(layers));
                Cirrus = layer;
            }
            else
            {
                volumetric.Add(layer);
            }
        }
        volumetric.Sort((a, b) => a.BaseMsl.CompareTo(b.BaseMsl));
        if (volumetric.Count > MaxVolumetricLayers)
            throw new ArgumentException($"At most {MaxVolumetricLayers} volumetric cloud layers are supported.", nameof(layers));
        for (int i = 1; i < volumetric.Count; i++)
        {
            if (volumetric[i].BaseMsl < volumetric[i - 1].TopMsl)
                throw new ArgumentException("Volumetric cloud layers must not overlap in altitude.", nameof(layers));
        }
        _volumetric = [.. volumetric];

        // w = clamp(c + gain·(field − median)): the 10–90 % range of the field maps to ±0.4·spread, so w
        // is roughly uniform around the layer coverage c and its mean stays ≈ c. Overcast decks (c = 1)
        // have no spread: cloud everywhere, the field only adds texture through the noise.
        _median = new double[_volumetric.Length];
        _gain = new double[_volumetric.Length];
        for (int i = 0; i < _volumetric.Length; i++)
        {
            var profile = Profile(_volumetric[i].Type);
            double c = _volumetric[i].Coverage;
            double q10 = WeatherMap.Quantile(profile.Cellularity, 0.1);
            double q90 = WeatherMap.Quantile(profile.Cellularity, 0.9);
            _median[i] = WeatherMap.Quantile(profile.Cellularity, 0.5);
            double spread = c >= 1.0 ? 0.0 : profile.Spread * Math.Min(1.0, 4.0 * c * (1.0 - c) + 0.3);
            _gain[i] = 0.8 * spread / Math.Max(q90 - q10, 1e-3);
        }
    }

    /// <summary>Weather map seed.</summary>
    public int Seed { get; }

    /// <summary>Volumetric layers sorted by base altitude (non-overlapping).</summary>
    public ReadOnlySpan<CloudLayer> Volumetric => _volumetric;

    /// <summary>The 2D cirrus sheet, if any.</summary>
    public CloudLayer? Cirrus { get; }

    /// <summary>The seeded horizontal field shared with the renderer.</summary>
    public CloudWeatherMap WeatherMap { get; }

    /// <summary>
    /// Simulation time (s) at which the layers' <see cref="CloudLayer.DriftEast"/>/<see cref="CloudLayer.DriftNorth"/>
    /// hold; later the field moves on with the layer's wind. 0 for layers built from scratch.
    /// </summary>
    public double DriftEpoch { get; private init; }

    /// <summary>
    /// Displacement (east, north; m) of the weather field of volumetric layer <paramref name="layer"/> at simulation
    /// time <paramref name="time"/>: the drift at <see cref="DriftEpoch"/> plus the layer's wind since then. Physics
    /// (<see cref="LocalCoverage"/>) and the renderer place the clouds with it, so both see the same clouds.
    /// </summary>
    public (double East, double North) FieldOffset(int layer, double time) => Offset(_volumetric[layer], time);

    /// <summary>Displacement (east, north; m) of the cirrus sheet's field at <paramref name="time"/>; zero without one.</summary>
    public (double East, double North) CirrusOffset(double time) => Cirrus is { } c ? Offset(c, time) : (0, 0);

    private (double East, double North) Offset(in CloudLayer l, double time) =>
        (l.DriftEast + l.WindEast * (time - DriftEpoch), l.DriftNorth + l.WindNorth * (time - DriftEpoch));

    /// <summary>
    /// These layers with their fields carried on from <paramref name="previous"/> at simulation time
    /// <paramref name="time"/>: a layer with the same field slot (<see cref="CloudLayer.FieldSlot"/>, else its index;
    /// the cirrus sheet with the previous sheet) starts where the previous one's field has drifted to, then moves with
    /// its own wind. The wind of a layer changes in a weather transition; integrating the drift instead of computing
    /// wind × time keeps the clouds from jumping (the jump is Δwind × time: hundreds of metres after an hour) in the
    /// renderer and in the physics alike.
    /// </summary>
    public CloudLayers ContinueDrift(CloudLayers? previous, double time)
    {
        var layers = new List<CloudLayer>(_volumetric.Length + 1);
        for (int i = 0; i < _volumetric.Length; i++)
        {
            var l = _volumetric[i];
            var (e, n) = (0.0, 0.0);
            if (previous is not null)
            {
                int slot = l.FieldSlot ?? i;
                var before = previous._volumetric;
                for (int j = 0; j < before.Length; j++)
                {
                    if ((before[j].FieldSlot ?? j) == slot)
                    {
                        (e, n) = previous.Offset(before[j], time);
                        break;
                    }
                }
            }
            layers.Add(l with { DriftEast = e, DriftNorth = n });
        }
        if (Cirrus is { } c)
        {
            var (e, n) = previous?.Cirrus is { } pc ? previous.Offset(pc, time) : (0.0, 0.0);
            layers.Add(c with { DriftEast = e, DriftNorth = n });
        }
        return new CloudLayers(layers, WeatherMap) { DriftEpoch = time };
    }

    /// <summary>
    /// Parses <c>type:coverage:base:top[,...]</c> with altitudes in metres MSL, e.g.
    /// <c>cu:4:1500:2500,ac:sct:4500:5000,ci:2:9000:9500</c>. Types: cu, tcu, sc, st, ac, as, ns, cb, ci, cs, cc.
    /// Coverage: oktas 0–8 or FEW/SCT/BKN/OVC (2/4/6/8 oktas).
    /// </summary>
    public static CloudLayers Parse(string spec, int seed = 1)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var layers = new List<CloudLayer>();
        foreach (var item in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var f = item.Split(':');
            if (f.Length != 4)
                throw new FormatException($"Cloud layer '{item}' must be type:coverage:base:top.");
            var type = f[0].ToUpperInvariant() switch
            {
                "CU" => CloudType.Cumulus,
                "SC" => CloudType.Stratocumulus,
                "ST" => CloudType.Stratus,
                "AC" => CloudType.Altocumulus,
                "AS" => CloudType.Altostratus,
                "NS" => CloudType.Nimbostratus,
                "CB" => CloudType.Cumulonimbus,
                "TCU" => CloudType.ToweringCumulus,
                "CI" => CloudType.Cirrus,
                "CS" => CloudType.Cirrostratus,
                "CC" => CloudType.Cirrocumulus,
                _ => throw new FormatException($"Unknown cloud type '{f[0]}'."),
            };
            int oktas = f[1].ToUpperInvariant() switch
            {
                "FEW" => 2,
                "SCT" => 4,
                "BKN" => 6,
                "OVC" => 8,
                _ => int.Parse(f[1], CultureInfo.InvariantCulture),
            };
            if (oktas is < 0 or > 8)
                throw new FormatException($"Coverage must be 0-8 oktas, got {oktas}.");
            layers.Add(new CloudLayer(type, oktas,
                double.Parse(f[2], CultureInfo.InvariantCulture), double.Parse(f[3], CultureInfo.InvariantCulture)));
        }
        return new CloudLayers(layers, seed);
    }

    /// <summary>
    /// Constants per genus (docs/research/05 §4.5 table; σ from LWC and rₑ with docs/research/03 §7.1).
    /// </summary>
    public static CloudTypeProfile Profile(CloudType type) => type switch
    {
        // Profiles: Cu rises fast from a flat base and rounds off from mid-height (cauliflower dome), St/As/Ns
        // are flat sheets, Sc flat-topped rolls, Cb nearly full height plus an anvil.
        //                                          a     b     c     d     σmax   rₑ     cell    cellular spread erosion anvil shape
        // St: LWC 0.25 g/m³ (the middle of St/Sc 0.1–0.5 g/m³, research 03 §7.1) at rₑ 6 µm, σ = 3·LWC/(2·ρw·rₑ)
        // = 0.0625 1/m. The former 0.035 (LWC 0.14 g/m³, the bottom of the range) gave a 700 m deck an optical depth of
        // 20: the column let 22 % of the light on its top reach the ground under the overcast preset at a 10° sun,
        // where the photographs of the condition show about half that (FECHA 4.12, N1 §7).
        CloudType.Stratus => new CloudTypeProfile(0.00, 0.10, 0.75, 1.00, 0.0625, 6e-6, 8_000, 0.0, 0.30, 0.20, 0.0, 14_000),
        CloudType.Stratocumulus => new CloudTypeProfile(0.00, 0.15, 0.55, 0.95, 0.045, 7e-6, 6_000, 0.4, 0.60, 0.35, 0.0, 6_000),
        CloudType.Cumulus => new CloudTypeProfile(0.00, 0.08, 0.30, 0.95, 0.070, 8e-6, 5_000, 1.0, 0.90, 0.45, 0.0, 4_500),
        CloudType.Altocumulus => new CloudTypeProfile(0.00, 0.20, 0.45, 0.95, 0.030, 6e-6, 4_000, 0.7, 0.70, 0.45, 0.0, 2_000),
        CloudType.Altostratus => new CloudTypeProfile(0.00, 0.15, 0.75, 1.00, 0.020, 6e-6, 12_000, 0.0, 0.30, 0.20, 0.0, 16_000),
        CloudType.Nimbostratus => new CloudTypeProfile(0.00, 0.10, 0.85, 1.00, 0.060, 9e-6, 15_000, 0.0, 0.20, 0.15, 0.0, 16_000),
        CloudType.Cumulonimbus => new CloudTypeProfile(0.00, 0.05, 0.70, 1.00, 0.100, 10e-6, 12_000, 1.0, 1.00, 0.35, 1.0, 22_000),
        // TCu: Cu congestus, deep towers that bulge and lean; no anvil, harder edges than Cb.
        CloudType.ToweringCumulus => new CloudTypeProfile(0.00, 0.06, 0.55, 1.00, 0.085, 9e-6, 7_000, 1.0, 0.95, 0.45, 0.0, 9_000),
        // Cirrus: σmax is the layer-mean extinction for a mid optical depth (τ ≈ 0.5 over ~1 km).
        CloudType.Cirrus => new CloudTypeProfile(0.00, 0.20, 0.80, 1.00, 0.0005, 30e-6, 8_000, 0.0, 0.60, 0.0, 0.0, 20_000),
        // Cirrostratus: thin uniform veil (τ ≈ 0.1–0.3), the sun stays sharp behind it.
        CloudType.Cirrostratus => new CloudTypeProfile(0.00, 0.20, 0.80, 1.00, 0.0003, 30e-6, 20_000, 0.0, 0.25, 0.0, 0.0, 30_000),
        // Cirrocumulus: small ice cells (≈ 100–300 m), a little denser than a cirrus veil.
        CloudType.Cirrocumulus => new CloudTypeProfile(0.00, 0.20, 0.80, 1.00, 0.0006, 20e-6, 4_000, 0.8, 0.60, 0.0, 0.0, 2_500),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>True for the ice genera drawn as a 2D sheet (Ci, Cs, Cc).</summary>
    public static bool IsSheet(CloudType type) => type is CloudType.Cirrus or CloudType.Cirrostratus or CloudType.Cirrocumulus;

    /// <summary>True for the convective genera (cells, towers; turbulence and showers below them).</summary>
    public static bool IsConvective(CloudType type) => type is CloudType.Cumulus or CloudType.ToweringCumulus or CloudType.Cumulonimbus;

    /// <summary>Median of the weather field of volumetric layer <paramref name="layer"/> (renderer input).</summary>
    public double FieldMedian(int layer) => _median[layer];

    /// <summary>Gain from weather-field units to local coverage for volumetric layer <paramref name="layer"/>.</summary>
    public double FieldGain(int layer) => _gain[layer];

    /// <summary>
    /// Local cloud fraction w ∈ [0, 1] of volumetric layer <paramref name="layer"/> at a horizontal position
    /// and time (the Nubis "weather map coverage"). Its area mean is the layer coverage (oktas/8); the
    /// renderer covers exactly this fraction of the area with clouds.
    /// </summary>
    public double LocalCoverage(int layer, double east, double north, double time = 0)
    {
        var l = _volumetric[layer];
        var p = Profile(l.Type);
        var (de, dn) = Offset(l, time);
        double field = WeatherMap.Field(p.Cellularity, (east - de) / WeatherTileSize(p),
            (north - dn) / WeatherTileSize(p), l.FieldSlot ?? layer);
        return MathUtil.Clamp01(l.Coverage + (field - _median[layer]) * _gain[layer]);
    }

    /// <summary>Size of one weather-map tile for a genus, m (<see cref="CloudWeatherMap.CellsPerTile"/> cells).</summary>
    public static double WeatherTileSize(in CloudTypeProfile profile) => profile.CellSize * CloudWeatherMap.CellsPerTile;

    /// <summary>
    /// Area-mean (noise-free) extinction coefficient at a point, 1/m: σmax · P(h) · w. Physics uses this for
    /// in-cloud visibility (Koschmieder: 3.912/σ), liquid water content and turbulence; the renderer resolves
    /// the individual clouds around the same mean.
    /// </summary>
    public double Extinction(double east, double north, double altitudeMsl, double time = 0)
    {
        for (int i = 0; i < _volumetric.Length; i++)
        {
            var l = _volumetric[i];
            if (altitudeMsl < l.BaseMsl || altitudeMsl > l.TopMsl)
                continue;
            var p = Profile(l.Type);
            double h = (altitudeMsl - l.BaseMsl) / l.Thickness;
            double w = LocalCoverage(i, east, north, time);
            // Anvil: coverage spreads out towards the top of deep convection (Schneider & Vos 2015).
            if (p.Anvil > 0)
                w = Math.Pow(w, 1.0 - p.Anvil * 0.7 * MathUtil.SmoothStep(0.6, 0.95, h));
            return p.SigmaMax * p.Height(h) * w;
        }
        if (Cirrus is { } ci && altitudeMsl >= ci.BaseMsl && altitudeMsl <= ci.TopMsl)
        {
            var p = Profile(ci.Type);
            return p.SigmaMax * ci.Coverage * p.Height((altitudeMsl - ci.BaseMsl) / ci.Thickness);
        }
        return 0;
    }

    /// <summary>
    /// Vertical optical depth of the cloudy part of volumetric layer <paramref name="layer"/>: σmax · thickness ·
    /// ∫P(h) dh (the area-mean extinction <see cref="Extinction"/> divided by the local coverage, integrated over the
    /// height). Its column, with <see cref="LocalCoverage"/>, is what <see cref="CloudColumnTransport"/> solves.
    /// </summary>
    public double VerticalOpticalDepth(int layer)
    {
        var l = _volumetric[layer];
        var p = Profile(l.Type);
        return p.SigmaMax * l.Thickness * p.HeightIntegral();
    }

    /// <summary>
    /// The column of volumetric layers at a horizontal position, from the top down (as
    /// <see cref="CloudColumnTransport.Solve"/> takes it): each layer's cloudy optical depth and local coverage. Returns
    /// how many layers were written (all of them; layers without cover at the point keep coverage 0).
    /// </summary>
    public int Column(double east, double north, double time, Span<ColumnLayer> column)
    {
        int n = _volumetric.Length;
        if (column.Length < n)
            throw new ArgumentException($"Room for {n} layers needed.", nameof(column));
        for (int i = 0; i < n; i++)
        {
            int layer = n - 1 - i;
            column[i] = new ColumnLayer(VerticalOpticalDepth(layer), LocalCoverage(layer, east, north, time));
        }
        return n;
    }

    /// <summary>True when the area-mean extinction is at least half the genus peak (inside the cloud body).</summary>
    public bool IsInCloud(double east, double north, double altitudeMsl, double time = 0)
    {
        double sigma = Extinction(east, north, altitudeMsl, time);
        return sigma > 0 && sigma >= 0.5 * SigmaAt(altitudeMsl);
    }

    /// <summary>Meteorological visibility from the expected extinction (Koschmieder, 2 % contrast), m; ∞ in clear air.</summary>
    public double Visibility(double east, double north, double altitudeMsl, double time = 0)
    {
        double sigma = Extinction(east, north, altitudeMsl, time);
        return sigma > 1e-9 ? 3.912 / sigma : double.PositiveInfinity;
    }

    /// <summary>Liquid water content, kg/m³, from σ = 3·LWC/(2·ρw·rₑ) (docs/research/05 §4.4).</summary>
    public double LiquidWaterContent(double east, double north, double altitudeMsl, double time = 0)
    {
        double sigma = Extinction(east, north, altitudeMsl, time);
        if (sigma <= 0) return 0;
        const double WaterDensity = 1000.0;
        return 2.0 * WaterDensity * EffectiveRadiusAt(altitudeMsl) * sigma / 3.0;
    }

    private double SigmaAt(double altitudeMsl)
    {
        foreach (var l in _volumetric)
            if (altitudeMsl >= l.BaseMsl && altitudeMsl <= l.TopMsl)
                return Profile(l.Type).SigmaMax;
        return Profile(Cirrus?.Type ?? CloudType.Cirrus).SigmaMax;
    }

    private double EffectiveRadiusAt(double altitudeMsl)
    {
        foreach (var l in _volumetric)
            if (altitudeMsl >= l.BaseMsl && altitudeMsl <= l.TopMsl)
                return Profile(l.Type).EffectiveRadius;
        return Profile(Cirrus?.Type ?? CloudType.Cirrus).EffectiveRadius;
    }
}

/// <summary>
/// Seeded, tileable 2D weather field (Schneider &amp; Vos 2015 "weather map"), stored as 8-bit RGBA so the GPU
/// texture and the CPU samples are bit-identical:
/// R = stratiform fbm (gradient noise), G = convective cells (inverted Worley, size-modulated),
/// B = large-scale cloudiness (low-frequency fbm, sampled at an incommensurate scale to hide tiling),
/// A = independent medium-scale fbm (precipitation / base darkening).
/// </summary>
public sealed class CloudWeatherMap
{
    /// <summary>Texels per side.</summary>
    public const int Size = 256;

    /// <summary>Number of convective cells (and fbm base periods ×2) across one tile.</summary>
    public const int CellsPerTile = 16;

    /// <summary>Scale of the large-scale channel B relative to the tile (incommensurate on purpose).</summary>
    public const double LargeScale = 0.1731;

    /// <summary>Amplitude of the large-scale modulation added to the field.</summary>
    public const double LargeScaleAmplitude = 0.35;

    private const int HistogramSamples = 160;
    private readonly byte[] _rgba = new byte[Size * Size * 4];
    private readonly double[][] _sortedByCellularity;
    private static readonly double[] CellularityKeys = [0.0, 0.55, 0.85, 1.0];

    private static readonly Lock CacheGate = new();
    private static readonly List<CloudWeatherMap> Cache = [];

    /// <summary>
    /// The field for <paramref name="seed"/>, generated once and shared (a small cache of the most recent
    /// seeds): maps are immutable, and generating one takes tens of milliseconds.
    /// </summary>
    public static CloudWeatherMap ForSeed(int seed)
    {
        lock (CacheGate)
        {
            foreach (var map in Cache)
            {
                if (map.Seed == seed)
                    return map;
            }
        }
        var created = new CloudWeatherMap(seed);
        lock (CacheGate)
        {
            Cache.Add(created);
            if (Cache.Count > 4)
                Cache.RemoveAt(0);
        }
        return created;
    }

    /// <summary>Generates the field for <paramref name="seed"/>.</summary>
    public CloudWeatherMap(int seed)
    {
        Seed = seed;
        uint s = (uint)seed;
        Parallel.For(0, Size, y =>
        {
            for (int x = 0; x < Size; x++)
            {
                double u = (x + 0.5) / Size, v = (y + 0.5) / Size;
                double r = Fbm(u, v, CellsPerTile / 2, 5, s * 7919u + 1u);
                double cell = 1.0 - Worley(u, v, CellsPerTile, s * 7919u + 2u) / 0.75;
                double cellSize = Fbm(u, v, 4, 2, s * 7919u + 3u);
                double g = Math.Clamp(cell * (0.55 + 0.9 * cellSize), 0, 1);
                double b = Fbm(u, v, 2, 3, s * 7919u + 4u);
                double a = Fbm(u, v, 4, 4, s * 7919u + 5u);
                int i = (y * Size + x) * 4;
                _rgba[i] = ToByte(r);
                _rgba[i + 1] = ToByte(g);
                _rgba[i + 2] = ToByte(b);
                _rgba[i + 3] = ToByte(a);
            }
        });

        // Distribution of the combined field per cellularity key (coverage → threshold calibration).
        _sortedByCellularity = new double[CellularityKeys.Length][];
        for (int k = 0; k < CellularityKeys.Length; k++)
        {
            var values = new double[HistogramSamples * HistogramSamples];
            for (int j = 0; j < HistogramSamples; j++)
            for (int i = 0; i < HistogramSamples; i++)
            {
                // Sample a 7×7-tile area so the incommensurate large-scale channel is well represented.
                double u = (i + 0.37) / HistogramSamples * 7.0, v = (j + 0.61) / HistogramSamples * 7.0;
                values[j * HistogramSamples + i] = Field(CellularityKeys[k], u, v, 0);
            }
            Array.Sort(values);
            _sortedByCellularity[k] = values;
        }
    }

    /// <summary>Seed the field was generated from.</summary>
    public int Seed { get; }

    /// <summary>RGBA8 texels, row-major, <see cref="Size"/>² × 4 bytes (GPU upload; do not modify).</summary>
    public ReadOnlySpan<byte> Rgba => _rgba;

    /// <summary>Bilinear, wrapping sample of one channel at tile coordinates (u, v); 1 unit = one tile.</summary>
    public double Sample(int channel, double u, double v)
    {
        double x = u * Size - 0.5, y = v * Size - 0.5;
        double fx = Math.Floor(x), fy = Math.Floor(y);
        double tx = x - fx, ty = y - fy;
        int x0 = Wrap((int)fx), y0 = Wrap((int)fy);
        int x1 = (x0 + 1) & (Size - 1), y1 = (y0 + 1) & (Size - 1);
        double a = _rgba[(y0 * Size + x0) * 4 + channel], b = _rgba[(y0 * Size + x1) * 4 + channel];
        double c = _rgba[(y1 * Size + x0) * 4 + channel], d = _rgba[(y1 * Size + x1) * 4 + channel];
        return MathUtil.Lerp(MathUtil.Lerp(a, b, tx), MathUtil.Lerp(c, d, tx), ty) / 255.0;
    }

    /// <summary>
    /// Combined weather field at tile coordinates: <c>lerp(R, G, cellularity) + (B' − 0.5)·amplitude</c>, where B'
    /// is the large-scale channel sampled at <see cref="LargeScale"/>. <paramref name="layer"/> shifts the
    /// sampling origin so stacked layers do not line up. The shader evaluates the same expression.
    /// </summary>
    public double Field(double cellularity, double u, double v, int layer)
    {
        var (ou, ov) = LayerOffset(layer);
        u += ou;
        v += ov;
        double small = MathUtil.Lerp(Sample(0, u, v), Sample(1, u, v), cellularity);
        double large = Sample(2, u * LargeScale + 0.31, v * LargeScale + 0.73);
        return small + (large - 0.5) * LargeScaleAmplitude;
    }

    /// <summary>Tile-coordinate offset of a layer's sampling origin (also used by the renderer).</summary>
    public static (double U, double V) LayerOffset(int layer) => (layer * 0.3719, layer * 0.6173);

    /// <summary>Value of the combined field below which a fraction <paramref name="q"/> of the area lies.</summary>
    public double Quantile(double cellularity, double q)
    {
        q = MathUtil.Clamp01(q);
        int k = 1;
        while (k < CellularityKeys.Length - 1 && CellularityKeys[k] < cellularity) k++;
        double t = MathUtil.Clamp01((cellularity - CellularityKeys[k - 1]) / (CellularityKeys[k] - CellularityKeys[k - 1]));
        return MathUtil.Lerp(QuantileOf(_sortedByCellularity[k - 1], q), QuantileOf(_sortedByCellularity[k], q), t);
    }

    private static double QuantileOf(double[] sorted, double q)
    {
        double idx = q * (sorted.Length - 1);
        int i0 = (int)Math.Floor(idx);
        int i1 = Math.Min(i0 + 1, sorted.Length - 1);
        return MathUtil.Lerp(sorted[i0], sorted[i1], idx - i0);
    }

    private static int Wrap(int i) => i & (Size - 1);

    private static byte ToByte(double v) => (byte)Math.Clamp((int)Math.Round(v * 255.0), 0, 255);

    // ---- Tileable noise primitives (period = integer number of lattice cells per tile) -------------------

    /// <summary>Integer hash (lowbias32, Chris Wellons) → [0, 1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Hash01(int x, int y, uint seed)
    {
        uint h = (uint)x * 0x8da6b343u ^ (uint)y * 0xd8163841u ^ seed * 0xcb1ab31fu;
        h ^= h >> 16;
        h *= 0x7feb352du;
        h ^= h >> 15;
        h *= 0x846ca68bu;
        h ^= h >> 16;
        return h * (1.0 / 4294967296.0);
    }

    /// <summary>Tileable 2D gradient noise in [0, 1] with <paramref name="period"/> cells across the unit square.</summary>
    internal static double Gradient(double u, double v, int period, uint seed)
    {
        double x = u * period, y = v * period;
        int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
        double fx = x - ix, fy = y - iy;
        double sx = fx * fx * fx * (fx * (fx * 6 - 15) + 10), sy = fy * fy * fy * (fy * (fy * 6 - 15) + 10);
        double n00 = Grad(ix, iy, period, seed, fx, fy);
        double n10 = Grad(ix + 1, iy, period, seed, fx - 1, fy);
        double n01 = Grad(ix, iy + 1, period, seed, fx, fy - 1);
        double n11 = Grad(ix + 1, iy + 1, period, seed, fx - 1, fy - 1);
        double n = MathUtil.Lerp(MathUtil.Lerp(n00, n10, sx), MathUtil.Lerp(n01, n11, sx), sy);
        return n * 0.7071 + 0.5; // gradient noise in 2D spans ±√½
    }

    private static double Grad(int ix, int iy, int period, uint seed, double dx, double dy)
    {
        double a = Hash01(Mod(ix, period), Mod(iy, period), seed) * MathUtil.TwoPi;
        return Math.Cos(a) * dx + Math.Sin(a) * dy;
    }

    /// <summary>Tileable fbm of gradient noise, normalised to [0, 1].</summary>
    internal static double Fbm(double u, double v, int period, int octaves, uint seed)
    {
        double sum = 0, amp = 1, norm = 0;
        for (int o = 0; o < octaves; o++)
        {
            sum += amp * Gradient(u, v, period << o, seed + (uint)o * 101u);
            norm += amp;
            amp *= 0.5;
        }
        return sum / norm;
    }

    /// <summary>Tileable Worley F1 distance (in cell units) with one feature point per cell.</summary>
    internal static double Worley(double u, double v, int period, uint seed)
    {
        double x = u * period, y = v * period;
        int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
        double best = double.MaxValue;
        for (int j = -1; j <= 1; j++)
        for (int i = -1; i <= 1; i++)
        {
            int cx = ix + i, cy = iy + j;
            int wx = Mod(cx, period), wy = Mod(cy, period);
            double px = cx + Hash01(wx, wy, seed), py = cy + Hash01(wx, wy, seed ^ 0x9e3779b9u);
            double d = (px - x) * (px - x) + (py - y) * (py - y);
            if (d < best) best = d;
        }
        return Math.Sqrt(best);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Mod(int a, int m)
    {
        int r = a % m;
        return r < 0 ? r + m : r;
    }
}
