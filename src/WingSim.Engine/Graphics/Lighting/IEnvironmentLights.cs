using Microsoft.Xna.Framework;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// Point lights that belong in the image-based lighting as seen from the probe (the aircraft): the airport's
/// runway, taxiway and approach lights, thousands of small sources whose reflections on the airframe's clear coat
/// and metal are seen at night. <see cref="EnvironmentLighting"/> lets them draw into its octahedral source map
/// (bound, additive blending set) before the GGX prefilter, so every roughness level reflects them consistently.
/// </summary>
public interface IEnvironmentLights
{
    /// <summary>Whether any light is lit and near enough to matter now (else the layer is skipped).</summary>
    bool HasEnvironmentLights(RenderContext ctx);

    /// <summary>
    /// Draws each light's illuminance at <paramref name="probe"/> (camera-relative, m) as radiance into the bound
    /// octahedral map of <paramref name="mapSize"/>² texels (Lighting.fxh's OctEncode), pre-exposed with the context's
    /// pre-exposure. Must not change the render target or viewport.
    /// </summary>
    void DrawEnvironmentLights(RenderContext ctx, Vector3 probe, int mapSize);
}
