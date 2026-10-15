using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Lighting;

namespace WingSim.Engine.Graphics.Models;

/// <summary>
/// What a surface inside an aircraft's pressure hull sees of the outdoors: the directions, from the pilot's eye, that leave
/// through a window rather than meet the flight deck or the airframe (model space). The image-based light is the
/// outdoors' (sky, clouds, ground): inside the hull it reaches a surface only through the windows. Without this the
/// switched-off displays reflected the clouds overhead and the floor was lit by the whole sky through the roof (R-FIX
/// item 6). Model.fx (<c>CABIN_VISIBILITY</c>, parts marked <c>interior</c>) scales the specular environment by
/// <see cref="Map"/> along the reflected ray and the diffuse by the cosine-weighted visibility around the normal
/// (<see cref="Sh"/>); what the hull hides is replaced by the cabin's own walls lit by what comes in.
/// <para>
/// Rendered once when the aircraft is loaded: the opaque geometry of every part but the far levels of detail, seen from
/// the eye in six 90° views (<see cref="FaceSize"/>², the shadow casters' linear depth: glass casts nothing, so the
/// windows stay open), read back and resampled on the CPU into an octahedral map of <see cref="MapSize"/>² with three
/// blur levels (cones of 2°, 8° and 25°, for smooth to rough reflections) and the L2 spherical harmonics of the
/// visibility convolved with the clamped cosine (Ramamoorthi and Hanrahan 2001). Seen from one point, the windows are
/// off by the parallax of the surface's distance from the eye (a metre in the flight deck): enough to know that a display
/// faces the overhead panel and not the sky.
/// </para>
/// </summary>
public sealed class CabinVisibility
{
    /// <summary>Octahedral map resolution (texels per side; Model.fx: CabinMapSize).</summary>
    public const int MapSize = 64;

    /// <summary>Resolution of each of the six views rendered from the eye.</summary>
    public const int FaceSize = 128;

    private const float Near = 0.02f, Far = 200f;
    private static readonly float[] ConeAngles = [2f * MathF.PI / 180, 8f * MathF.PI / 180, 25f * MathF.PI / 180];
    private const int ConeSamples = 32, ShSamples = 8192;

    // The six views: forward axis and up (model space).
    private static readonly (Vector3 Forward, Vector3 Up)[] Faces =
    [
        (Vector3.UnitX, Vector3.UnitZ), (-Vector3.UnitX, Vector3.UnitZ), (Vector3.UnitY, Vector3.UnitZ),
        (-Vector3.UnitY, Vector3.UnitZ), (Vector3.UnitZ, Vector3.UnitY), (-Vector3.UnitZ, Vector3.UnitY),
    ];

    private readonly Func<Vector3, float> _visible;

    private CabinVisibility(Func<Vector3, float> visible)
    {
        _visible = visible;
        Build();
    }

    /// <summary>
    /// A cabin map from a visibility function of the model-space direction (1 through a window, 0 against the aircraft):
    /// the CPU half of <see cref="Render"/>, for tests.
    /// </summary>
    public static CabinVisibility FromFunction(Func<Vector3, float> visible)
    {
        ArgumentNullException.ThrowIfNull(visible);
        return new CabinVisibility(visible);
    }

    /// <summary>
    /// Visibility of the outdoors per model-space direction, octahedral (<see cref="Octahedral"/> mapping applied to model
    /// axes), <see cref="MapSize"/>² texels: x, y, z the averages over cones of 2°, 8° and 25°, w 0.
    /// </summary>
    public Vector4[] Map { get; } = new Vector4[MapSize * MapSize];

    /// <summary>
    /// Cosine-weighted visibility around a model-space normal as L2 spherical harmonics (<see cref="ShL2.Basis"/> order,
    /// already convolved): (c0, c1, c2, c3), (c4, c5, c6, c7), (c8, mean visibility over the sphere, 0, 0); the renderer
    /// writes the visibility toward the sun (25° level) into the third texel's z each frame.
    /// </summary>
    public Vector4[] Sh { get; } = new Vector4[3];

    /// <summary>Share of all directions from the eye that leave through a window.</summary>
    public float Mean { get; private set; }

    /// <summary>
    /// Renders the views from <paramref name="eyeModel"/> (model space, m) with every part of <paramref name="instance"/>
    /// shown but its far levels of detail, then restores the parts' visibility. Switches the render target.
    /// </summary>
    public static CabinVisibility Render(GraphicsDevice device, ModelRenderer renderer, ModelInstance instance, Vector3 eyeModel)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(instance);
        var parts = instance.Data.Parts;
        var shown = new bool[parts.Count];
        for (int p = 0; p < parts.Count; p++)
        {
            shown[p] = instance.IsPartVisible(p);
            instance.SetPartVisible(p, parts[p].CameraBeyond is null);
        }
        instance.UpdateVisibility();
        var faces = new float[Faces.Length][];
        var views = new Matrix[Faces.Length];
        var projection = Matrix.CreatePerspectiveFieldOfView(MathF.PI / 2, 1f, Near, Far);
        projection.M33 /= Far;   // linear depth, as the shadow casters write it (LocalShadows.FitSlot)
        projection.M43 /= Far;
        using (var target = new RenderTarget2D(device, FaceSize, FaceSize, false, SurfaceFormat.Single, DepthFormat.Depth24))
        {
            for (int f = 0; f < Faces.Length; f++)
            {
                views[f] = Matrix.CreateLookAt(eyeModel, eyeModel + Faces[f].Forward, Faces[f].Up);
                device.SetRenderTarget(target);
                device.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Vector4.One, 1f, 0);
                renderer.DrawShadowCaster(instance, Matrix.Identity, views[f] * projection);
                device.SetRenderTarget(null);
                faces[f] = new float[FaceSize * FaceSize];
                target.GetData(faces[f]);
            }
        }
        for (int p = 0; p < parts.Count; p++)
            instance.SetPartVisible(p, shown[p]);
        instance.UpdateVisibility();
        return new CabinVisibility(d => FaceVisible(faces, views, d));
    }

    /// <summary>
    /// <see cref="Map"/> at the texel of model-space direction <paramref name="d"/> (unit), blur level
    /// <paramref name="level"/> (0–2: cones of 2°, 8°, 25°).
    /// </summary>
    public float Lookup(Vector3 d, int level)
    {
        var (u, v) = Octahedral.Encode(new Vec3d(d.X, d.Y, d.Z));
        int x = Math.Clamp((int)(u * MapSize), 0, MapSize - 1), y = Math.Clamp((int)(v * MapSize), 0, MapSize - 1);
        var t = Map[y * MapSize + x];
        return level == 0 ? t.X : level == 1 ? t.Y : t.Z;
    }

    /// <summary>Whether model-space direction <paramref name="d"/> (unit) leaves through a window: 1, or meets the aircraft: 0.</summary>
    public float Visible(Vector3 d) => _visible(d);

    // The rendered views: 1 where the depth stayed cleared (nothing within the far plane), the face the direction falls in.
    private static float FaceVisible(float[][] faces, Matrix[] views, Vector3 d)
    {
        for (int f = 0; f < views.Length; f++)
        {
            var v = Vector3.TransformNormal(d, views[f]);
            float depth = -v.Z;
            if (depth <= 0f || MathF.Abs(v.X) > depth || MathF.Abs(v.Y) > depth)
                continue;
            int x = Math.Clamp((int)((v.X / depth * 0.5f + 0.5f) * FaceSize), 0, FaceSize - 1);
            int y = Math.Clamp((int)((0.5f - v.Y / depth * 0.5f) * FaceSize), 0, FaceSize - 1);
            return faces[f][y * FaceSize + x] >= 0.9999f ? 1f : 0f;
        }
        return 1f;
    }

    private void Build()
    {
        // Blur levels: the mean over a cone around each texel's direction (a fixed spiral of samples on the cap).
        Span<float> levels = stackalloc float[3];
        for (int ty = 0; ty < MapSize; ty++)
        {
            for (int tx = 0; tx < MapSize; tx++)
            {
                var c = Octahedral.Decode((tx + 0.5) / MapSize, (ty + 0.5) / MapSize);
                var d = new Vector3((float)c.X, (float)c.Y, (float)c.Z);
                for (int l = 0; l < ConeAngles.Length; l++)
                    levels[l] = ConeMean(d, ConeAngles[l]);
                Map[ty * MapSize + tx] = new Vector4(levels[0], levels[1], levels[2], 0f);
            }
        }

        // Spherical harmonics of the visibility (Fibonacci sphere quadrature), convolved with the clamped cosine:
        // Â_l / π = 1, 2/3, 1/4 for bands 0, 1, 2.
        Span<double> basis = stackalloc double[ShL2.CoefficientCount];
        Span<double> sum = stackalloc double[ShL2.CoefficientCount];
        sum.Clear();
        double golden = Math.PI * (3 - Math.Sqrt(5));
        for (int i = 0; i < ShSamples; i++)
        {
            double z = 1 - (i + 0.5) * 2 / ShSamples, r = Math.Sqrt(1 - z * z), phi = golden * i;
            var d = new Vector3((float)(r * Math.Cos(phi)), (float)(r * Math.Sin(phi)), (float)z);
            float visible = Visible(d);
            if (visible <= 0f)
                continue;
            ShL2.Basis(d.X, d.Y, d.Z, basis);
            for (int k = 0; k < ShL2.CoefficientCount; k++)
                sum[k] += basis[k] * visible;
        }
        Span<double> c9 = stackalloc double[ShL2.CoefficientCount];
        double weight = 4 * Math.PI / ShSamples;
        for (int k = 0; k < ShL2.CoefficientCount; k++)
        {
            int band = ShL2.Band(k);
            c9[k] = sum[k] * weight * (band == 0 ? 1.0 : band == 1 ? 2.0 / 3.0 : 0.25);
        }
        Mean = (float)(sum[0] * weight * 0.282094791773878);   // V00 · Y00 = the mean over the sphere
        Sh[0] = new Vector4((float)c9[0], (float)c9[1], (float)c9[2], (float)c9[3]);
        Sh[1] = new Vector4((float)c9[4], (float)c9[5], (float)c9[6], (float)c9[7]);
        Sh[2] = new Vector4((float)c9[8], Mean, 0f, 0f);
    }

    // Mean visibility over the cone of half angle `angle` about unit d (uniform in solid angle, golden-angle spiral).
    private float ConeMean(Vector3 d, float angle)
    {
        var helper = MathF.Abs(d.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX;
        var u = Vector3.Normalize(Vector3.Cross(helper, d));
        var w = Vector3.Cross(d, u);
        float cosMax = MathF.Cos(angle), golden = MathF.PI * (3 - MathF.Sqrt(5));
        float sum = 0f;
        for (int i = 0; i < ConeSamples; i++)
        {
            float cosT = 1 - (i + 0.5f) / ConeSamples * (1 - cosMax);
            float sinT = MathF.Sqrt(MathF.Max(1 - cosT * cosT, 0f));
            float phi = golden * i;
            sum += Visible(d * cosT + (u * MathF.Cos(phi) + w * MathF.Sin(phi)) * sinT);
        }
        return sum / ConeSamples;
    }
}
