using System.IO.Compression;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Post;

/// <summary>
/// SMAA 1x (Jimenez et al., "SMAA: Enhanced Subpixel Morphological Antialiasing", 2012) on the tonemapped
/// image (<c>PostSmaa.fx</c>): luma edges → blending weights (searches through the precomputed area and
/// search textures, MIT licence, see <c>Graphics/Post/Smaa/CREDITS.md</c>) → neighbourhood blending.
/// Sharper than FXAA on long edges and stable on still images, but like any post filter it cannot
/// recover geometry thinner than a pixel; that is what TAA is for.
/// </summary>
public sealed class Smaa : IDisposable
{
    private const int AreaWidth = 160, AreaHeight = 560, SearchWidth = 64, SearchHeight = 16;

    private readonly GraphicsDevice _device;
    private readonly FullScreenTriangle _triangle;
    private readonly Effect _effect;
    private readonly EffectTechnique _edgesTechnique, _weightsTechnique, _blendTechnique;
    private readonly EffectParameter? _metrics, _color, _edgesTexture, _blendTexture;
    private readonly Texture2D _area, _search;
    private RenderTarget2D? _edges, _weights;

    public Smaa(GraphicsDevice device, FullScreenTriangle triangle, Effect smaaEffect)
    {
        _device = device;
        _triangle = triangle;
        _effect = smaaEffect;
        _edgesTechnique = smaaEffect.Techniques["EdgeDetection"];
        _weightsTechnique = smaaEffect.Techniques["BlendingWeights"];
        _blendTechnique = smaaEffect.Techniques["NeighborhoodBlending"];
        var p = smaaEffect.Parameters;
        _metrics = p["RtMetrics"];
        _color = p["Color"];
        _edgesTexture = p["Edges"];
        _blendTexture = p["Blend"];

        // The tables ship as raw R8G8 / R8 bytes (gzip): expanded to RGBA8, the only 8-bit format every
        // MonoGame backend accepts.
        _area = LoadTable(device, "AreaTex.r8g8.gz", AreaWidth, AreaHeight, 2);
        _search = LoadTable(device, "SearchTex.r8.gz", SearchWidth, SearchHeight, 1);
        p["AreaTex"]?.SetValue(_area);
        p["SearchTex"]?.SetValue(_search);
    }

    /// <summary>Anti-aliases <paramref name="input"/> (sRGB-encoded) into <paramref name="output"/> (null = back buffer).</summary>
    public void Apply(Texture2D input, RenderTarget2D? output)
    {
        ArgumentNullException.ThrowIfNull(input);
        EnsureSize(input.Width, input.Height);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _metrics?.SetValue(new Vector4(1f / input.Width, 1f / input.Height, input.Width, input.Height));
        _color?.SetValue(input);

        // 1. Edges (pixels without an edge are discarded: clear first).
        _device.SetRenderTarget(_edges);
        _device.Clear(Color.Transparent);
        _effect.CurrentTechnique = _edgesTechnique;
        _triangle.Draw(_effect);

        // 2. Blending weights (every pixel written).
        _device.SetRenderTarget(_weights);
        _effect.CurrentTechnique = _weightsTechnique;
        _edgesTexture?.SetValue(_edges);
        _triangle.Draw(_effect);

        // 3. Neighbourhood blending.
        _device.SetRenderTarget(output);
        _effect.CurrentTechnique = _blendTechnique;
        _blendTexture?.SetValue(_weights);
        _triangle.Draw(_effect);
    }

    private static Texture2D LoadTable(GraphicsDevice device, string name, int width, int height, int channels)
    {
        var assembly = typeof(Smaa).Assembly;
        using var stream = assembly.GetManifestResourceStream("WingSim.Engine.Graphics.Post.Smaa." + name)
            ?? throw new InvalidOperationException($"Missing embedded SMAA table {name}.");
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        var raw = new byte[width * height * channels];
        gzip.ReadExactly(raw);
        var rgba = new Color[width * height];
        for (int i = 0; i < rgba.Length; i++)
            rgba[i] = new Color(raw[i * channels], channels > 1 ? raw[i * channels + 1] : (byte)0, (byte)0, (byte)255);
        var texture = new Texture2D(device, width, height, false, SurfaceFormat.Color) { Name = "SMAA " + name };
        texture.SetData(rgba);
        return texture;
    }

    private void EnsureSize(int width, int height)
    {
        if (_edges is not null && _edges.Width == width && _edges.Height == height)
            return;
        ReleaseTargets();
        _edges = new RenderTarget2D(_device, width, height, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        _weights = new RenderTarget2D(_device, width, height, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
    }

    public void Dispose()
    {
        ReleaseTargets();
        _area.Dispose();
        _search.Dispose();
    }

    private void ReleaseTargets()
    {
        _edges?.Dispose();
        _weights?.Dispose();
        _edges = _weights = null;
    }
}
