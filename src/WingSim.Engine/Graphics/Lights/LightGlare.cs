namespace WingSim.Engine.Graphics.Lights;

/// <summary>
/// Whose optics spread a lamp's light into a halo (<see cref="LightSpriteMath"/>): the view is either a camera
/// image, as in photographs and videos of aircraft at night, or what the eye itself sees. Both use the angular
/// shape of the CIE 146 glare function; they differ in how much light ends up in the halo.
/// </summary>
public enum LightGlare
{
    /// <summary>
    /// A good multi-coated lens: <see cref="LightSpriteMath.CameraVeilingGlare"/> of the light in the halo (veiling
    /// glare index of modern lenses 1–3 %, ISO 9358), the rest in a sharp point. Lamps read as small bright points.
    /// </summary>
    Camera,

    /// <summary>
    /// The human eye, CIE 146:2002 disability glare (27.7 % beyond 0.1°): the dazzle a landing light causes, a
    /// strobe that veils the view. Fuller than what is perceived on a display, where local adaptation is missing.
    /// </summary>
    Eye,
}
