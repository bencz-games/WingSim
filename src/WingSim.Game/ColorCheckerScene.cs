using System.Globalization;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Models;
using WingSim.Engine.Graphics.Post;
using WingSim.Environment.Celestial;

namespace WingSim.Game;

/// <summary>
/// <c>--scene colorchecker</c>: the colour-validation scene. An X-Rite ColorChecker Classic (24 patches, published
/// sRGB values, <see cref="ColorChecker.Classic"/>) and six neutral albedo panels lie flat on the runway, lit by
/// the real sun and sky of the atmosphere model (sun at 60°, clear sky), seen straight down by a camera at the
/// fixed exposure an incident meter gives for that light. The final capture renders the frame once per display
/// transform and measures every patch after the whole pipeline (TAA, bloom, exposure, white balance, tone
/// mapping, sRGB, dither): CIEDE2000 against the published values, chroma ratio and hue shift; the albedo panels
/// read back as albedos in the measurement view. It also checks the CPU reference (<see cref="DisplayTransform"/>)
/// against the GPU: the measurement capture gives each patch's scene value, the CPU transforms it, and the
/// result must match the GPU capture of that transform to a few 8-bit codes.
/// </summary>
internal sealed class ColorCheckerScene : IDisposable
{
    /// <summary>Sun elevation of the measurement, rad (60°: the reference noon of the daylight white balance).</summary>
    public const double SunElevation = 60 * Math.PI / 180;

    private const float Patch = 0.5f;      // m
    private const float Gap = 0.1f;        // m, black surround
    private const float Height = 5f;       // camera above the chart, m
    private const float ChartRho = 0.03f;  // surround / mount albedo (matte black)
    private const float Lift = 0.15f;      // mount height above the pavement surface (clears its crown and relief), m

    private readonly VertexBuffer _quad;
    private readonly IndexBuffer _indices;
    private readonly ModelMaterial[] _patches;
    private readonly ModelMaterial[] _panels;
    private readonly ModelMaterial _surround;
    private Vec3d _centre;
    private Matrix _viewProjection;

    public ColorCheckerScene(GraphicsDevice device)
    {
        // Unit quad in the XZ plane (render space is Y-up), normal up, centred on the origin.
        var n = Vector3.UnitY;
        _quad = new VertexBuffer(device, VertexPositionNormalPacked.Declaration, 4, BufferUsage.WriteOnly);
        _quad.SetData(new[]
        {
            new VertexPositionNormalPacked(new Vector3(-0.5f, 0, -0.5f), n),
            new VertexPositionNormalPacked(new Vector3(0.5f, 0, -0.5f), n),
            new VertexPositionNormalPacked(new Vector3(0.5f, 0, 0.5f), n),
            new VertexPositionNormalPacked(new Vector3(-0.5f, 0, 0.5f), n),
        });
        _indices = new IndexBuffer(device, IndexElementSize.SixteenBits, 6, BufferUsage.WriteOnly);
        _indices.SetData(new short[] { 0, 1, 2, 0, 2, 3 });
        // Matte patches: roughness 1 (the dielectric F0 = 0.04 still adds a faint sheen of sky and sun).
        _patches = ColorChecker.Classic.Select(p => Matte(p.Name, p.Linear)).ToArray();
        _panels = ColorChecker.AlbedoPanels.Select(p => Matte(p.Name, new Rgb(p.Albedo, p.Albedo, p.Albedo))).ToArray();
        _surround = Matte("surround", new Rgb(ChartRho, ChartRho, ChartRho));
    }

    private static ModelMaterial Matte(string name, Rgb albedo) => new()
    {
        Name = name,
        BaseColor = new Vector4((float)albedo.R, (float)albedo.G, (float)albedo.B, 1),
        Metallic = 0,
        Roughness = 1f,
    };

    /// <summary>The chart centre in render space (on the ground).</summary>
    public Vec3d Centre
    {
        get => _centre;
        set => _centre = value;
    }

    /// <summary>
    /// UTC on <paramref name="date"/> at which the sun stands at <see cref="SunElevation"/> in the morning at
    /// (<paramref name="latitude"/>, <paramref name="longitude"/>), by bisection between sunrise and noon.
    /// </summary>
    public static DateTime MorningUtcForElevation(DateTime date, double latitude, double longitude)
    {
        double noonUtc = 12 - longitude * MathUtil.RadToDeg / 15;
        DateTime At(double hours) => date.Date.AddHours(hours);
        double Elevation(double hours) => SunPosition.Compute(At(hours), latitude, longitude).Elevation;
        double lo = noonUtc - 6, hi = noonUtc;
        if (Elevation(hi) < SunElevation)
            return At(hi); // the sun never gets that high on this date: take noon
        for (int i = 0; i < 40; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (Elevation(mid) < SunElevation)
                lo = mid;
            else
                hi = mid;
        }
        return At(0.5 * (lo + hi));
    }

    /// <summary>Camera straight above the chart, image up = north.</summary>
    public void ApplyCamera(RenderContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ctx.SetCamera(_centre + new Vec3d(0, Lift + Height, 0), -Vector3.UnitY, -Vector3.UnitZ);
    }

    /// <summary>The incident-meter exposure for the light on the chart (ISO 2720, C = 250): a patch of albedo ρ maps to scene value ρ.</summary>
    public static float IncidentEv(RenderContext ctx) =>
        (float)Photometry.Ev100FromIlluminance(ctx.DirectHorizontalIlluminance + ctx.DiffuseHorizontalIlluminance);

    // Layout: 6 × 4 patches (row 0 = top of the image = north), then a row of 6 albedo panels.
    private static Vector2 PatchCentre(int column, int row)
    {
        float pitch = Patch + Gap;
        return new Vector2((column - 2.5f) * pitch, (row - 2.0f) * pitch - 0.3f);
    }

    private static Vector2 PanelCentre(int i) => PatchCentre(i, 4) + new Vector2(0, 0.15f);

    public void Draw(ModelRenderer renderer, RenderContext ctx)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(ctx);
        _viewProjection = ctx.UnjitteredViewProjection;
        var origin = ctx.Relative(_centre);
        float pitch = Patch + Gap;
        // Black mount under everything, patches 1 cm above the mount.
        float top = PatchCentre(0, 0).Y - 0.5f * Patch - Gap, bottom = PanelCentre(0).Y + 0.5f * Patch + Gap;
        var mount = Matrix.CreateScale(ColorChecker.Columns * pitch + Gap, 1, bottom - top)
                    * Matrix.CreateTranslation(origin + new Vector3(0, Lift, 0.5f * (top + bottom)));
        renderer.DrawPrimitive(_quad, _indices, 2, mount, _surround);
        for (int i = 0; i < _patches.Length; i++)
            DrawQuad(renderer, origin, PatchCentre(i % ColorChecker.Columns, i / ColorChecker.Columns), _patches[i]);
        for (int i = 0; i < _panels.Length; i++)
            DrawQuad(renderer, origin, PanelCentre(i), _panels[i]);
    }

    private void DrawQuad(ModelRenderer renderer, Vector3 origin, Vector2 centre, ModelMaterial material)
    {
        var world = Matrix.CreateScale(Patch, 1, Patch) * Matrix.CreateTranslation(origin + new Vector3(centre.X, Lift + 0.01f, centre.Y));
        renderer.DrawPrimitive(_quad, _indices, 2, world, material);
    }

    /// <summary>Mean sRGB code values (0–255) of the central 40 % of every patch and panel in a capture.</summary>
    public (Rgb[] Patches, Rgb[] Panels) Measure(Color[] pixels, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        var patches = new Rgb[_patches.Length];
        var panels = new Rgb[_panels.Length];
        for (int i = 0; i < patches.Length; i++)
            patches[i] = Average(pixels, width, height, PatchCentre(i % ColorChecker.Columns, i / ColorChecker.Columns));
        for (int i = 0; i < panels.Length; i++)
            panels[i] = Average(pixels, width, height, PanelCentre(i));
        return (patches, panels);
    }

    private Rgb Average(Color[] pixels, int width, int height, Vector2 centre)
    {
        // Project the patch corners (40 % of the patch) with the unjittered camera of the last frame.
        Vector2 Screen(Vector2 p)
        {
            var rel = new Vector3(p.X, 0.01f - Height, p.Y);
            var clip = Vector4.Transform(new Vector4(rel, 1), _viewProjection);
            return new Vector2((clip.X / clip.W * 0.5f + 0.5f) * width, (0.5f - clip.Y / clip.W * 0.5f) * height);
        }
        var a = Screen(centre - new Vector2(0.2f * Patch));
        var b = Screen(centre + new Vector2(0.2f * Patch));
        int x0 = (int)MathF.Min(a.X, b.X), x1 = (int)MathF.Max(a.X, b.X);
        int y0 = (int)MathF.Min(a.Y, b.Y), y1 = (int)MathF.Max(a.Y, b.Y);
        double r = 0, g = 0, bl = 0;
        int count = 0;
        for (int y = Math.Max(y0, 0); y <= Math.Min(y1, height - 1); y++)
        {
            for (int x = Math.Max(x0, 0); x <= Math.Min(x1, width - 1); x++)
            {
                var c = pixels[y * width + x];
                r += c.R;
                g += c.G;
                bl += c.B;
                count++;
            }
        }
        return count == 0 ? default : new Rgb(r / count, g / count, bl / count);
    }

    private static Rgb CodesToLinear(Rgb codes) =>
        new(CieLab.SrgbDecode(codes.R / 255), CieLab.SrgbDecode(codes.G / 255), CieLab.SrgbDecode(codes.B / 255));

    /// <summary>
    /// The report of one capture: per patch measured sRGB, ΔE00, chroma ratio and hue shift; the mean ΔE00 is
    /// returned. <paramref name="predicted"/> (optional, linear display) adds the |GPU − CPU| code difference.
    /// </summary>
    public static double Report(StringBuilder text, string title, Rgb[] measured, Rgb[]? predicted)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(measured);
        var inv = CultureInfo.InvariantCulture;
        text.Append(inv, $"\n## {title}\n\n| # | patch | reference sRGB | measured sRGB | ΔE00 | C*/C*ref | Δh° |");
        text.Append(predicted is null ? "\n|---|---|---|---|---|---|---|\n" : " CPU sRGB | max |Δ| |\n|---|---|---|---|---|---|---|---|---|\n");
        double sum = 0, max = 0, chromaSum = 0, hueSum = 0, maxCodeError = 0;
        int chromatic = 0;
        for (int i = 0; i < measured.Length; i++)
        {
            var p = ColorChecker.Classic[i];
            var lab = CieLab.FromLinearSrgb(CodesToLinear(measured[i]));
            double de = CieLab.DeltaE2000(p.Lab, lab);
            sum += de;
            max = Math.Max(max, de);
            double ratio = lab.Chroma / Math.Max(p.Lab.Chroma, 1e-9);
            double dh = CieLab.HueDifference(p.Lab, lab);
            bool isChromatic = p.Lab.Chroma > 15;
            if (isChromatic)
            {
                chromaSum += ratio;
                hueSum += Math.Abs(dh);
                chromatic++;
            }
            text.Append(inv, $"| {i + 1} | {p.Name} | {p.R} {p.G} {p.B} | {measured[i].R:0} {measured[i].G:0} {measured[i].B:0} | {de:0.00} | {(isChromatic ? ratio.ToString("0.00", inv) : "–")} | {(isChromatic ? dh.ToString("0.0", inv) : "–")} |");
            if (predicted is not null)
            {
                var (r, g, b) = CieLab.ToSrgb8(predicted[i]);
                double err = Math.Max(Math.Abs(r - measured[i].R), Math.Max(Math.Abs(g - measured[i].G), Math.Abs(b - measured[i].B)));
                maxCodeError = Math.Max(maxCodeError, err);
                text.Append(inv, $" {r} {g} {b} | {err:0.0} |");
            }
            text.Append('\n');
        }
        double mean = sum / measured.Length;
        text.Append(inv, $"\nMean ΔE00 {mean:0.00}, max {max:0.00}; chromatic patches (C*ref > 15): mean chroma ratio {chromaSum / Math.Max(chromatic, 1):0.00}, mean |Δh| {hueSum / Math.Max(chromatic, 1):0.0}°");
        if (predicted is not null)
            text.Append(inv, $"; CPU reference vs GPU: max {maxCodeError:0.0} codes");
        text.Append('\n');
        return mean;
    }

    /// <summary>Panel report of the measurement view: displayed linear value = albedo.</summary>
    public static void ReportPanels(StringBuilder text, Rgb[] measured)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(measured);
        var inv = CultureInfo.InvariantCulture;
        text.Append("\n## Albedo panels (measurement view: linear display = albedo)\n\n| panel | albedo | measured Y |\n|---|---|---|\n");
        for (int i = 0; i < measured.Length; i++)
            text.Append(inv, $"| {ColorChecker.AlbedoPanels[i].Name} | {ColorChecker.AlbedoPanels[i].Albedo:0.00} | {CodesToLinear(measured[i]).Luminance:0.000} |\n");
    }

    /// <summary>Scene values (linear, white-balanced to the illuminant) of the patches from a measurement capture.</summary>
    public static Rgb[] SceneValues(Rgb[] measurement) => measurement.Select(CodesToLinear).ToArray();

    public void Dispose()
    {
        _quad.Dispose();
        _indices.Dispose();
    }
}
