using Microsoft.Xna.Framework;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>Which shadow map a caster pass renders.</summary>
public enum ShadowCascadeKind
{
    /// <summary>The high-resolution map fitted around <see cref="LightingFocus"/> (the aircraft).</summary>
    Focus,

    /// <summary>One of the view-frustum cascades (terrain, buildings, other aircraft).</summary>
    View,

    /// <summary>
    /// A local light's perspective map (<see cref="LocalShadows"/>): the focus object (the aircraft) only. The
    /// pass's transform writes linear depth along the light's view axis; the casters draw as for the focus.
    /// </summary>
    Local,
}

/// <summary>
/// One shadow-map pass handed to <see cref="IFrameScene.DrawShadowCasters"/>. The render target and
/// viewport are bound; the scene draws its casters with <see cref="ViewProjection"/> (camera-relative
/// render space → light clip space) writing the light-space depth (<c>ShadowCasterColor</c> in
/// Lighting.fxh). The focus object (the aircraft) belongs only in the focus pass: every receiver of its
/// shadow already projects inside the focus map.
/// </summary>
/// <param name="Kind">Focus or view cascade.</param>
/// <param name="Index">View cascade index (0 = nearest), 0 for the focus.</param>
/// <param name="ViewProjection">Orthographic light transform (row-vector convention).</param>
/// <param name="Bounds">Camera-relative sphere the map covers (for caster culling).</param>
public readonly record struct ShadowCasterPass(ShadowCascadeKind Kind, int Index, Matrix ViewProjection, BoundingSphere Bounds);

/// <summary>
/// The object the lighting concentrates on (the user's aircraft): the focus shadow cascade is fitted
/// to its bounding sphere, and the IBL probe and the "ground seen from below" use the ground under it.
/// </summary>
/// <param name="Center">Camera-relative centre of the bounding sphere, m.</param>
/// <param name="Radius">Radius of the bounding sphere, m (include animation and wing-flex margins).</param>
/// <param name="GroundHeight">Camera-relative height (render y) of the ground below the focus, m.</param>
public readonly record struct LightingFocus(Vector3 Center, float Radius, float GroundHeight);
