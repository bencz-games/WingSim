namespace WingSim.Aircraft.Lighting;

/// <summary>
/// <c>lights.json</c>: the aircraft's exterior lights (position, beacon, strobes, landing, taxi, logo…).
/// Everything is photometric and in the model's own space, so a light is placed by reading a vertex in
/// Blender and its brightness comes from the lamp's data sheet or the certification minimums (FAR 25
/// subpart F). See docs/AIRCRAFT_PACKAGES.md, section 7.
/// </summary>
public sealed class LightsDocument
{
    public List<LightDefinition> Lights { get; set; } = [];
}

/// <summary>One light source of <c>lights.json</c>.</summary>
public sealed class LightDefinition
{
    /// <summary>Unique name (diagnostics, scripts).</summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// <c>point</c> (steady, distribution from the <see cref="Horizontal"/>/<see cref="Vertical"/> tables:
    /// position lights), <c>spot</c> (steady, rotationally symmetric <see cref="Beam"/>: landing, taxi,
    /// logo) or <c>flash</c> (a point light driven by <see cref="Flash"/>: beacons and strobes).
    /// </summary>
    public string Type { get; set; } = "point";

    /// <summary>Position in model space (Blender axes: +X left wing, +Y aft, +Z up; metres from the nose tip).</summary>
    public double[] Position { get; set; } = [0, 0, 0];

    /// <summary>Optical axis in model space (Blender axes); azimuth/elevation 0 of the tables. Default: forward (0, −1, 0).</summary>
    public double[]? Direction { get; set; }

    /// <summary>"Up" of the light's frame in model space (elevation +90°). Default: +Z.</summary>
    public double[]? Up { get; set; }

    /// <summary>
    /// glTF node the light is mounted on (gear strut, wing bone, stabilizer). The light follows the node's
    /// animation; <see cref="Position"/> and <see cref="Direction"/> are still given in the rest pose.
    /// </summary>
    public string? Node { get; set; }

    /// <summary>
    /// Bus variable that powers the light: 0 = off, 1 = full intensity (values in between dim it). A
    /// cockpit switch such as <c>lights.nav</c>, or a script output that adds interlocks.
    /// </summary>
    public string Var { get; set; } = "";

    /// <summary>
    /// Colour: <c>aviation-red</c>, <c>aviation-green</c> or <c>aviation-white</c> (FAR 25.1397 /
    /// SAE AS8037 chromaticities), or <c>white</c> with <see cref="Cct"/>; overridden by <see cref="Chromaticity"/>.
    /// </summary>
    public string Color { get; set; } = "aviation-white";

    /// <summary>Correlated colour temperature for <c>white</c>/<c>aviation-white</c>, K (halogen ≈ 3 000, LED ≈ 5 000).</summary>
    public double? Cct { get; set; }

    /// <summary>Explicit CIE 1931 chromaticity [x, y] (overrides <see cref="Color"/>).</summary>
    public double[]? Chromaticity { get; set; }

    /// <summary>Peak luminous intensity, cd (instantaneous peak for flashing lights).</summary>
    public double Intensity { get; set; }

    /// <summary>Rotationally symmetric beam about <see cref="Direction"/> (spot lights).</summary>
    public BeamDefinition? Beam { get; set; }

    /// <summary>
    /// Horizontal distribution: [azimuth °, factor] pairs, azimuth from the optical axis, positive to the
    /// right of the light's frame (clockwise seen from above), interpolated linearly, 0 outside. Default: 1 everywhere.
    /// </summary>
    public List<double[]>? Horizontal { get; set; }

    /// <summary>Vertical distribution: [elevation °, factor] pairs (−90…90), multiplies <see cref="Horizontal"/>. Default: 1 everywhere.</summary>
    public List<double[]>? Vertical { get; set; }

    /// <summary>Flash pattern (required for <c>flash</c> lights).</summary>
    public FlashDefinition? Flash { get; set; }

    /// <summary>Radius of the emitting lens, m: the apparent size of the source up close and its luminance.</summary>
    public double Radius { get; set; } = 0.05;

    /// <summary>Lens mesh that glows while the light is on (optional).</summary>
    public LensDefinition? Lens { get; set; }

    /// <summary>
    /// Cheap stand-in for a shadow: surfaces behind this plane receive no light from the lamp (the surface it
    /// is mounted on, or a wing it shines across). Optional.
    /// </summary>
    public ShadowPlaneDefinition? ShadowPlane { get; set; }
}

/// <summary>A plane in model space; the lit side is the one <see cref="Normal"/> points to.</summary>
public sealed class ShadowPlaneDefinition
{
    /// <summary>A point of the plane (Blender axes); default: the light's position.</summary>
    public double[]? Point { get; set; }

    /// <summary>Normal towards the lit side (Blender axes).</summary>
    public double[] Normal { get; set; } = [0, 0, 1];
}

/// <summary>Beam of a spot light: a Gaussian core plus a wide spill, cut off at <see cref="Cutoff"/>.</summary>
public sealed class BeamDefinition
{
    /// <summary>Full width at half maximum of the core, degrees (landing lights ≈ 10–12°).</summary>
    public double Fwhm { get; set; } = 11;

    /// <summary>Peak of the spill lobe relative to the core peak (stray light from the reflector and lens).</summary>
    public double Spill { get; set; }

    /// <summary>Full width at half maximum of the spill lobe, degrees.</summary>
    public double SpillFwhm { get; set; } = 40;

    /// <summary>Half-angle beyond which the housing blocks all light, degrees.</summary>
    public double Cutoff { get; set; } = 90;
}

/// <summary>
/// Flash timing: <see cref="Count"/> pulses of <see cref="Pulse"/> seconds, <see cref="Gap"/> apart, repeated
/// <see cref="PerMinute"/> times a minute and shifted by <see cref="Phase"/> (fraction of a cycle) so that
/// lights can alternate. <see cref="Rise"/> is the turn-on/turn-off ramp (LED driver, filament).
/// </summary>
public sealed class FlashDefinition
{
    public double PerMinute { get; set; } = 50;
    public double Pulse { get; set; } = 0.05;
    public int Count { get; set; } = 1;
    public double Gap { get; set; } = 0.1;
    public double Phase { get; set; }
    public double Rise { get; set; }
}

/// <summary>
/// A lens primitive, found by <see cref="Light"/> (the <c>wingsim_light</c> key in the glTF material's
/// extras; the light then owns the authored emissive, which goes dark when the light is off) or by
/// <see cref="Material"/> name (the lamp's glow is added to the material's own emissive).
/// </summary>
public sealed class LensDefinition
{
    /// <summary>glTF material extras <c>wingsim_light</c> value, e.g. <c>nav_left</c>, <c>nav_tail</c>, <c>beacon</c>.</summary>
    public string? Light { get; set; }

    /// <summary>glTF material name (when the material carries no <c>wingsim_light</c> key).</summary>
    public string? Material { get; set; }

    /// <summary>Node whose mesh holds the lens primitive; omitted = every node using the material.</summary>
    public string? Node { get; set; }
}
