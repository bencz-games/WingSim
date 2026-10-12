namespace WingSim.Engine.Settings;

/// <summary>Overall graphics quality: a preset of the individual settings, or <see cref="Custom"/> once one was changed.</summary>
public enum QualityPreset
{
    Low,
    Medium,
    High,
    Ultra,
    Custom,
}

/// <summary>Terrain mesh density (CDLOD screen-space error, <c>TerrainLod.PixelsPerCell</c>).</summary>
public enum TerrainDetail
{
    Low,
    Medium,
    High,
    Ultra,
}

/// <summary>
/// 3D city buildings from OpenStreetMap (<c>Graphics/City</c>): how far each level of detail reaches and whether
/// buildings cast sun shadows (<c>CityLodRanges.For</c>).
/// </summary>
public enum CityDetail
{
    Off,
    Low,
    Medium,
    High,
    Ultra,
}

/// <summary>
/// The quality presets. Budgets measured with <c>--gpu-timing</c> on the reference GPU (GTX 1050 Ti, 1600×900):
/// High, the default, keeps the GPU frame at about 12 ms in the runway, approach and cruise scenes so 60 fps
/// holds with VSync and the HUD; Medium and Low buy headroom for slower GPUs or higher resolutions mostly
/// through the render scale (TAA reconstructs the output resolution), clouds and AO; Ultra spends it on
/// cloud steps and terrain density. docs/ARCHITECTURE.md (performance) lists the numbers.
/// </summary>
public static class GraphicsPresets
{
    /// <summary>Sets every preset-controlled field of <paramref name="g"/> (no effect for <see cref="QualityPreset.Custom"/>).</summary>
    public static void Apply(GraphicsSettings g, QualityPreset preset)
    {
        ArgumentNullException.ThrowIfNull(g);
        g.Preset = preset;
        switch (preset)
        {
            case QualityPreset.Low:
                Set(g, 0.75f, CloudQuality.Low, ShadowQuality.Low, false, TerrainDetail.Low, CityDetail.Low); // AO off keeps its depth pre-pass (terrain culling)
                break;
            case QualityPreset.Medium:
                Set(g, 0.85f, CloudQuality.Medium, ShadowQuality.Medium, true, TerrainDetail.Medium, CityDetail.Medium);
                break;
            case QualityPreset.High:
                // 0.9 render scale (TAA reconstructs the output): the runway view at 1600×900 on the reference GPU
                // measured 19.4 ms at 1.0 with every workstream's passes on, over the 16.6 ms of 60 fps.
                Set(g, 0.9f, CloudQuality.High, ShadowQuality.High, true, TerrainDetail.High, CityDetail.High);
                break;
            case QualityPreset.Ultra:
                Set(g, 1f, CloudQuality.Ultra, ShadowQuality.High, true, TerrainDetail.Ultra, CityDetail.Ultra);
                break;
        }
    }

    /// <summary>The preset whose values <paramref name="g"/> holds, or <see cref="QualityPreset.Custom"/>.</summary>
    public static QualityPreset Detect(GraphicsSettings g)
    {
        ArgumentNullException.ThrowIfNull(g);
        var probe = new GraphicsSettings();
        for (var p = QualityPreset.Low; p <= QualityPreset.Ultra; p++)
        {
            Apply(probe, p);
            if (probe.RenderScale == g.RenderScale && probe.CloudQuality == g.CloudQuality && probe.ShadowQuality == g.ShadowQuality
                && probe.AmbientOcclusion == g.AmbientOcclusion && probe.TerrainDetail == g.TerrainDetail && probe.CityDetail == g.CityDetail)
                return p;
        }
        return QualityPreset.Custom;
    }

    /// <summary>Screen size of one terrain sample cell, pixels (≤ 7.7 keeps the CDLOD morph crack-free).</summary>
    public static double TerrainPixelsPerCell(TerrainDetail detail) => detail switch
    {
        TerrainDetail.Low => 7.5,
        TerrainDetail.Medium => 7.0,
        TerrainDetail.Ultra => 5.0,
        _ => 6.0,
    };

    private static void Set(GraphicsSettings g, float scale, CloudQuality clouds, ShadowQuality shadows, bool ao, TerrainDetail terrain, CityDetail city)
    {
        g.CityDetail = city;
        g.RenderScale = scale;
        g.CloudQuality = clouds;
        g.ShadowQuality = shadows;
        g.AmbientOcclusion = ao;
        g.TerrainDetail = terrain;
    }
}
