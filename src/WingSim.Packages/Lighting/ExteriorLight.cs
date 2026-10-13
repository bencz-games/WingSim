using WingSim.Core.Mathematics;
using WingSim.Environment.Celestial;

namespace WingSim.Packages.Lighting;

/// <summary>Kind of exterior light (<see cref="LightDefinition.Type"/>).</summary>
public enum ExteriorLightKind
{
    /// <summary>Steady light with a tabulated distribution (position lights).</summary>
    Point,

    /// <summary>Steady beam (landing, taxi, turnoff, logo, wing lights).</summary>
    Spot,

    /// <summary>Flashing light (anti-collision beacons and strobes).</summary>
    Flash,
}

/// <summary>
/// One compiled light of a package: geometry in body axes (X forward, Y right, Z down, metres from the
/// nose tip; the renderer maps it to its own frames), colour as unit-luminance linear Rec.709, peak
/// intensity, angular distribution and flash timing. Immutable: per-frame state (switch value, node
/// pose, flash level) lives in the renderer.
/// </summary>
public sealed class ExteriorLight
{
    internal ExteriorLight(string name, ExteriorLightKind kind, Vec3d position, Vec3d axis, Vec3d up, (double X, double Y) chromaticity,
        double intensity, AngularDistribution distribution, FlashPattern? flash, string variable, string? node, double radius,
        string? lensMaterial, string? lensLight, string? lensNode, (Vec3d Point, Vec3d Normal)? shadowPlane)
    {
        ShadowPlane = shadowPlane;
        Name = name;
        Kind = kind;
        Position = position;
        Axis = axis;
        Chromaticity = chromaticity;
        Color = AviationColor.ToLinearRgb(chromaticity);
        Intensity = intensity;
        Distribution = distribution;
        Flash = flash;
        Variable = variable;
        Node = node;
        Radius = radius;
        LensMaterial = lensMaterial;
        LensLight = lensLight;
        LensNode = lensNode;

        // Light frame: x = axis, z = "down" (−up made orthogonal to the axis), y = z × x (right).
        var down = (-up).RejectFrom(axis);
        if (down.Length < 1e-6)
            down = Vec3d.UnitZ.RejectFrom(axis).Length > 1e-6 ? Vec3d.UnitZ.RejectFrom(axis) : Vec3d.UnitY.RejectFrom(axis);
        Down = down.Normalized();
        Right = Vec3d.Cross(Down, Axis);
    }

    public string Name { get; }
    public ExteriorLightKind Kind { get; }

    /// <summary>Rest-pose position, body axes, m.</summary>
    public Vec3d Position { get; }

    /// <summary>Optical axis (light frame x), body axes, unit.</summary>
    public Vec3d Axis { get; }

    /// <summary>Light frame y (azimuth +90°), body axes, unit.</summary>
    public Vec3d Right { get; }

    /// <summary>Light frame z (elevation −90°), body axes, unit.</summary>
    public Vec3d Down { get; }

    /// <summary>CIE 1931 chromaticity of the emitted light.</summary>
    public (double X, double Y) Chromaticity { get; }

    /// <summary>Linear Rec.709 colour with luminance 1.</summary>
    public Rgb Color { get; }

    /// <summary>Peak luminous intensity, cd.</summary>
    public double Intensity { get; }

    public AngularDistribution Distribution { get; }

    /// <summary>Flash timing (null for steady lights).</summary>
    public FlashPattern? Flash { get; }

    /// <summary>Bus variable whose value (0…1) scales the light.</summary>
    public string Variable { get; }

    /// <summary>glTF node the light moves with (null = the airframe).</summary>
    public string? Node { get; }

    /// <summary>Radius of the emitting lens, m.</summary>
    public double Radius { get; }

    /// <summary>glTF material and node of the lens primitive that glows (null = none).</summary>
    public string? LensMaterial { get; }

    /// <summary><c>wingsim_light</c> key of the lens material(s) (null = by <see cref="LensMaterial"/> name).</summary>
    public string? LensLight { get; }

    /// <summary>Node of the lens primitive (null = every node).</summary>
    public string? LensNode { get; }

    /// <summary>
    /// Receivers on the negative side of this plane (body axes: a point and the unit normal towards the lit
    /// side) get no light from the lamp; null = no such plane.
    /// </summary>
    public (Vec3d Point, Vec3d Normal)? ShadowPlane { get; }

    /// <summary>Whether a body-axes point is on the lit side of <see cref="ShadowPlane"/> (always true without one).</summary>
    public bool IsOnLitSide(Vec3d bodyPoint) =>
        ShadowPlane is not { } plane || Vec3d.Dot(bodyPoint - plane.Point, plane.Normal) >= 0;

    /// <summary>Luminous flux at full power, lm (peak intensity × ∫ distribution dΩ; time-averaged for flashes).</summary>
    public double Flux => Intensity * Distribution.SolidAngleIntegral * (Flash?.DutyCycle ?? 1);

    /// <summary>Peak effective intensity, cd (FAR 25.1401(f) for flashing lights, the peak otherwise).</summary>
    public double EffectiveIntensity => Intensity * (Flash?.EffectiveIntensityRatio ?? 1);

    /// <summary>Unit direction in body axes → the same direction in the light frame.</summary>
    public Vec3d ToLightFrame(Vec3d bodyDirection) =>
        new(Vec3d.Dot(bodyDirection, Axis), Vec3d.Dot(bodyDirection, Right), Vec3d.Dot(bodyDirection, Down));

    /// <summary>Intensity towards a unit direction given in body axes, cd (peak of a flash).</summary>
    public double IntensityToward(Vec3d bodyDirection) => Intensity * Distribution.Factor(ToLightFrame(bodyDirection));

    /// <summary>Blender model axes (+X left, +Y aft, +Z up) → body axes (X forward, Y right, Z down).</summary>
    public static Vec3d ModelToBody(double x, double y, double z) => new(-y, -x, -z);
}

/// <summary>
/// The compiled <c>lights.json</c> of a package. Built at load time: every error (unknown colour, bad
/// table, missing flash pattern) is reported with the light's name.
/// </summary>
public sealed class ExteriorLightSet
{
    private ExteriorLightSet(IReadOnlyList<ExteriorLight> lights) => Lights = lights;

    public static ExteriorLightSet Empty { get; } = new([]);

    public IReadOnlyList<ExteriorLight> Lights { get; }

    /// <summary>Bus variables the lights read (for validation against the package's bus).</summary>
    public IEnumerable<string> Variables => Lights.Select(l => l.Variable).Distinct(StringComparer.Ordinal);

    public static ExteriorLightSet Compile(LightsDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var lights = new List<ExteriorLight>(document.Lights.Count);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in document.Lights)
        {
            try
            {
                lights.Add(Compile(d));
            }
            catch (ArgumentException ex)
            {
                throw new ArgumentException($"light '{d.Name}': {ex.Message}", ex);
            }
            if (!names.Add(d.Name))
                throw new ArgumentException($"light '{d.Name}' is defined twice.");
        }
        return new ExteriorLightSet(lights);
    }

    private static ExteriorLight Compile(LightDefinition d)
    {
        if (string.IsNullOrWhiteSpace(d.Name))
            throw new ArgumentException("every light needs a name.");
        if (string.IsNullOrWhiteSpace(d.Var))
            throw new ArgumentException("'var' (the bus variable that switches it) is required.");
        var kind = d.Type switch
        {
            "point" => ExteriorLightKind.Point,
            "spot" => ExteriorLightKind.Spot,
            "flash" or "strobe" => ExteriorLightKind.Flash,
            _ => throw new ArgumentException($"unknown type '{d.Type}' (point, spot or flash)."),
        };
        if (!(d.Intensity > 0) || !double.IsFinite(d.Intensity))
            throw new ArgumentException("'intensity' must be a positive candela value.");
        if (!(d.Radius > 0))
            throw new ArgumentException("'radius' must be positive.");
        var position = Vector(d.Position, "position");
        var axis = d.Direction is null ? ExteriorLight.ModelToBody(0, -1, 0) : Vector(d.Direction, "direction");
        var up = d.Up is null ? ExteriorLight.ModelToBody(0, 0, 1) : Vector(d.Up, "up");
        if (axis.Length < 1e-9 || up.Length < 1e-9)
            throw new ArgumentException("'direction' and 'up' must not be zero.");

        AngularDistribution distribution;
        if (d.Beam is { } beam)
        {
            if (d.Horizontal is not null || d.Vertical is not null)
                throw new ArgumentException("use either 'beam' or the 'horizontal'/'vertical' tables, not both.");
            distribution = AngularDistribution.FromBeam(beam.Fwhm, beam.Spill, beam.SpillFwhm, beam.Cutoff);
        }
        else
        {
            if (kind == ExteriorLightKind.Spot)
                throw new ArgumentException("a spot light needs a 'beam'.");
            distribution = AngularDistribution.FromTables(d.Horizontal, d.Vertical);
        }

        FlashPattern? flash = null;
        if (kind == ExteriorLightKind.Flash)
        {
            var f = d.Flash ?? throw new ArgumentException("a flash light needs a 'flash' pattern.");
            flash = new FlashPattern(f.PerMinute, f.Pulse, f.Count, f.Gap, f.Phase, f.Rise);
        }
        else if (d.Flash is not null)
        {
            throw new ArgumentException("only 'flash' lights take a flash pattern.");
        }

        var xy = AviationColor.Resolve(d.Color, d.Cct, d.Chromaticity);
        if (!(xy.X > 0 && xy.Y > 0 && xy.X + xy.Y <= 1))
            throw new ArgumentException("chromaticity outside the CIE diagram.");

        if (d.Lens is { } lens && string.IsNullOrWhiteSpace(lens.Light) == string.IsNullOrWhiteSpace(lens.Material))
            throw new ArgumentException("'lens' needs exactly one of 'light' (material extras key) or 'material'.");

        (Vec3d, Vec3d)? shadowPlane = null;
        if (d.ShadowPlane is { } sp)
        {
            var normal = Vector(sp.Normal, "shadowPlane.normal");
            if (normal.Length < 1e-9)
                throw new ArgumentException("'shadowPlane.normal' must not be zero.");
            shadowPlane = (sp.Point is null ? position : Vector(sp.Point, "shadowPlane.point"), normal.Normalized());
        }
        return new ExteriorLight(d.Name, kind, position, axis.Normalized(), up.Normalized(), xy, d.Intensity, distribution, flash,
            d.Var, d.Node, d.Radius, d.Lens?.Material, d.Lens?.Light, d.Lens?.Node, shadowPlane);
    }

    private static Vec3d Vector(double[] v, string name) =>
        v is { Length: 3 } && double.IsFinite(v[0]) && double.IsFinite(v[1]) && double.IsFinite(v[2])
            ? ExteriorLight.ModelToBody(v[0], v[1], v[2])
            : throw new ArgumentException($"'{name}' needs 3 finite components.");
}
