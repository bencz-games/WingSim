using System.Numerics;

namespace WingSim.Engine.Graphics.Lights;

/// <summary>
/// A light that illuminates surfaces this frame (aircraft landing/taxi/logo lights, strobes, airport
/// floodlights). Camera-relative render space, photometric and not pre-exposed. The angular distribution
/// is the two-lobe form of <see cref="WingSim.Packages.Lighting.ShadingLobe"/>:
/// I(c) = Color · (CoreWeight·e^{CoreSharpness(c−1)} + SpillWeight·e^{SpillSharpness(c−1)}) · saturate((c − CosCutoff)·CutoffFade),
/// c = cosine between <see cref="Axis"/> and the direction from the light to the lit point.
/// </summary>
public struct LocalLight
{
    /// <summary>Camera-relative render-space position, m.</summary>
    public Vector3 Position { get; set; }

    /// <summary>Unit axis of the lobe, render space.</summary>
    public Vector3 Axis { get; set; }

    /// <summary>Linear Rec.709 peak intensity, cd (colour × intensity × switch × flash level).</summary>
    public Vector3 Color { get; set; }

    public float CoreSharpness { get; set; }
    public float CoreWeight { get; set; }
    public float SpillSharpness { get; set; }
    public float SpillWeight { get; set; }
    public float CosCutoff { get; set; }
    public float CutoffFade { get; set; }

    /// <summary>Radius of the emitter, m (the inverse-square law is clamped inside it).</summary>
    public float SourceRadius { get; set; }

    /// <summary>Luminous flux at this moment, lm (ranks the light for the shading budget).</summary>
    public float Flux { get; set; }

    /// <summary>
    /// Shadow plane (xyz unit normal towards the lit side, w offset; camera-relative render space): points
    /// with dot(n, p) + w &lt; 0 receive nothing. (0, 0, 0, 1) = no plane.
    /// </summary>
    public Vector4 ClipPlane { get; set; }

    /// <summary>
    /// An apron floodlight: it shades everything except the pavement, which carries the illuminance of every
    /// mast of its airport per vertex (Pavement.fx). The budget lists these lights last.
    /// </summary>
    public bool Floodlight { get; set; }

    /// <summary>
    /// The light a floodlit pool throws back up (with <see cref="Floodlight"/>): it shades walls, masts and aircraft,
    /// not the ground it comes from (the terrain and the pavement skip it). Listed after the floodlights.
    /// </summary>
    public bool GroundBounce { get; set; }

    /// <summary>
    /// May get a shadow map (<c>LocalShadows</c>): spot lamps of the aircraft and apron floodlights, the lights whose
    /// shadows of the aircraft (gear in the taxi beam, the airframe on the apron) are seen. The few that light the
    /// aircraft most get one each frame.
    /// </summary>
    public bool CastsShadows { get; set; }
}

/// <summary>
/// A light source as the eye sees it: drawn as a small HDR sprite (<see cref="LightSpriteRenderer"/>)
/// whose total flux at the eye is I·T/d², so it is a point at 10 NM and a lens of the right size and
/// luminance at 1 m.
/// </summary>
public struct LightSprite
{
    /// <summary>Camera-relative render-space position of the lens, m.</summary>
    public Vector3 Position { get; set; }

    /// <summary>Linear Rec.709 intensity towards the camera, cd (directivity applied; no extinction, not pre-exposed).</summary>
    public Vector3 Intensity { get; set; }

    /// <summary>Radius of the emitting lens, m.</summary>
    public float Radius { get; set; }

    /// <summary>
    /// The lamp's slot in the occlusion history (<see cref="LampVisibility"/>, 0 to <see cref="LampVisibility.AircraftSlots"/>
    /// − 1): the same lamp keeps the same slot from frame to frame, whichever other lamps are lit (a strobe's flash must not
    /// move the others). Unique within a frame.
    /// </summary>
    public int Slot { get; set; }
}

/// <summary>
/// Every light of the frame, filled by the scene before <see cref="FrameRenderer.Render"/> (aircraft
/// exterior lights now, airport lighting later): <see cref="Lights"/> feed the shading budget of
/// <c>ShadeSurface</c>, <see cref="Sprites"/> the glare sprites. Fixed capacity, reused every frame.
/// </summary>
public sealed class FrameLights
{
    private readonly LocalLight[] _lights;
    private readonly LightSprite[] _sprites;
    private int _lightCount, _spriteCount;

    public FrameLights(int lightCapacity = 256, int spriteCapacity = 4096)
    {
        _lights = new LocalLight[lightCapacity];
        _sprites = new LightSprite[spriteCapacity];
    }

    public ReadOnlySpan<LocalLight> Lights => _lights.AsSpan(0, _lightCount);
    public ReadOnlySpan<LightSprite> Sprites => _sprites.AsSpan(0, _spriteCount);

    public void Clear()
    {
        _lightCount = 0;
        _spriteCount = 0;
    }

    /// <summary>Adds a surface-lighting light (silently dropped when full).</summary>
    public void Add(in LocalLight light)
    {
        if (_lightCount < _lights.Length)
            _lights[_lightCount++] = light;
    }

    /// <summary>Adds a glare sprite (silently dropped when full).</summary>
    public void Add(in LightSprite sprite)
    {
        if (_spriteCount < _sprites.Length)
            _sprites[_spriteCount++] = sprite;
    }
}
