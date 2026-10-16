using System.Globalization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Post;

namespace WingSim.Engine.Graphics.Compute;

/// <summary>
/// The compute path of WingSim's MonoGame fork checked inside a real frame (<c>--check-compute</c>; research 14 R2 §5,
/// phase R2.0; shader <c>Passes/ComputeCheck.fx</c>). Hooked as the frame's <see cref="ISceneCompute"/>, it runs after the
/// opaque scene:
/// <list type="number">
/// <item>a pixel pass copies the linear depth into <see cref="DepthCopy"/> (the truth to check against);</item>
/// <item>a compute shader reads the same depth (graphics → compute) and the <see cref="Pattern"/> buffer, and writes the
/// storage image <see cref="Image"/>;</item>
/// <item>a pixel pass samples that image into <see cref="Sampled"/> (compute → graphics).</item>
/// </list>
/// Every value written is exact in fp32, so <see cref="Verify"/> compares bit for bit. The probe changes nothing the frame
/// shows: it writes only its own targets.
/// </summary>
public sealed class ComputeProbe : ISceneCompute, IDisposable
{
    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly FullScreenTriangle _triangle;
    private readonly EffectTechnique _copyDepth;
    private readonly EffectTechnique _probe;
    private readonly EffectTechnique _sample;
    private readonly EffectParameter? _size;
    private readonly EffectParameter? _linearDepth;
    private readonly EffectParameter? _pattern;
    private readonly EffectParameter? _output;
    private readonly EffectParameter? _probeImage;
    private uint _frame;

    /// <param name="device">Graphics device.</param>
    /// <param name="effect">The compiled <c>Shaders/ComputeCheck</c> effect.</param>
    public ComputeProbe(GraphicsDevice device, Effect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        _device = device;
        _effect = effect;
        _triangle = new FullScreenTriangle(device);
        _copyDepth = effect.Techniques["CopyDepth"];
        _probe = effect.Techniques["Probe"];
        _sample = effect.Techniques["Sample"];
        // Every parameter is read by the passes (the compiler trims unread ones): a missing one is a broken effect.
        _size = effect.Parameters["Size"] ?? throw MissingParameter("Size");
        _linearDepth = effect.Parameters["LinearDepth"] ?? throw MissingParameter("LinearDepth");
        _pattern = effect.Parameters["Pattern"] ?? throw MissingParameter("Pattern");
        _output = effect.Parameters["Output"] ?? throw MissingParameter("Output");
        _probeImage = effect.Parameters["ProbeImage"] ?? throw MissingParameter("ProbeImage");
        if (!_probe.Passes[0].IsCompute || _probe.Passes[0].ThreadGroupSizeX != 8 || _probe.Passes[0].ThreadGroupSizeY != 8)
            throw new InvalidOperationException("ComputeCheck's Probe technique is not the 8 × 8 compute pass this probe dispatches.");
    }

    private static InvalidOperationException MissingParameter(string name) => new($"ComputeCheck.fx has no parameter '{name}'.");

    /// <summary>The buffer the compute shader reads (uint elements); must be set before the first frame.</summary>
    public StructuredBuffer? Pattern { get; set; }

    /// <summary>The storage image the compute shader wrote last (RGBA32F, scene size), or null before the first frame.</summary>
    public Texture2D? Image { get; private set; }

    /// <summary>The linear depth copied by the raster pass just before the dispatch (R32F), or null.</summary>
    public RenderTarget2D? DepthCopy { get; private set; }

    /// <summary><see cref="Image"/> sampled by the raster pass just after the dispatch (RGBA32F), or null.</summary>
    public RenderTarget2D? Sampled { get; private set; }

    /// <summary>The frame number the last <see cref="Run"/> gave the hash (<see cref="ProbeHash"/>).</summary>
    public uint LastFrame { get; private set; }

    /// <summary>Frames run.</summary>
    public int Runs { get; private set; }

    /// <summary>The shader's hash of a pixel and a frame (<c>ProbeHash</c> in ComputeCheck.fx).</summary>
    public static uint ProbeHash(uint x, uint y, uint frame)
    {
        uint h = unchecked((x * 73856093u) ^ (y * 19349663u) ^ (frame * 83492791u));
        h ^= h >> 13;
        h = unchecked(h * 0x5bd1e995u);
        h ^= h >> 15;
        return h;
    }

    /// <inheritdoc/>
    public void Run(in SceneComputeInputs inputs)
    {
        var pattern = Pattern ?? throw new InvalidOperationException("ComputeProbe.Pattern is not set.");
        int width = inputs.Width, height = inputs.Height;
        EnsureSize(width, height);
        // The frame number stays below 2^24, exact in the float the constants carry.
        uint frame = _frame;
        _frame = (_frame + 1) & 0xFFFFFF;
        _size?.SetValue(new Vector4(width, height, frame, 0));
        _linearDepth?.SetValue(inputs.LinearDepth);

        // 1. The truth: the raster pipeline's own read of the depth.
        _device.SetRenderTarget(DepthCopy);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _effect.CurrentTechnique = _copyDepth;
        _triangle.Draw(_effect);

        // 2. The compute shader: depth and pattern in, storage image out.
        _pattern?.SetValue(pattern);
        _output?.SetValue(Image!, 0);
        _effect.CurrentTechnique = _probe;
        var pass = _probe.Passes[0];
        pass.Apply();
        _device.Dispatch((width + pass.ThreadGroupSizeX - 1) / pass.ThreadGroupSizeX, (height + pass.ThreadGroupSizeY - 1) / pass.ThreadGroupSizeY, 1);

        // 3. The image sampled by the raster pipeline.
        _probeImage?.SetValue(Image);
        _device.SetRenderTarget(Sampled);
        _effect.CurrentTechnique = _sample;
        _triangle.Draw(_effect);

        LastFrame = frame;
        Runs++;
    }

    private void EnsureSize(int width, int height)
    {
        if (Image is not null && Image.Width == width && Image.Height == height)
            return;
        Image?.Dispose();
        DepthCopy?.Dispose();
        Sampled?.Dispose();
        Image = new Texture2D(_device, width, height, false, SurfaceFormat.Vector4, TextureShaderAccess.ReadWrite);
        DepthCopy = new RenderTarget2D(_device, width, height, false, SurfaceFormat.Single, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        Sampled = new RenderTarget2D(_device, width, height, false, SurfaceFormat.Vector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
    }

    /// <summary>
    /// Reads back the last frame's three images (waits for the GPU: a check, not for every frame) and compares them with
    /// what the shader must have written: the depth of <see cref="DepthCopy"/>, the hash, and
    /// <paramref name="expectedPattern"/>(index) for the pattern element each pixel read, which also checks that the
    /// buffer holds what was uploaded. <see cref="Sampled"/> must equal <see cref="Image"/> read back directly.
    /// </summary>
    /// <param name="expectedPattern">The value element <c>index</c> of <see cref="Pattern"/> must hold.</param>
    public ComputeProbeResult Verify(Func<uint, uint> expectedPattern)
    {
        ArgumentNullException.ThrowIfNull(expectedPattern);
        if (Image is null || DepthCopy is null || Sampled is null || Pattern is null || Runs == 0)
            throw new InvalidOperationException("The probe has not run.");
        int width = Image.Width, height = Image.Height;
        var depth = new float[width * height];
        var sampled = new Vector4[width * height];
        var image = new Vector4[width * height];
        DepthCopy.GetData(depth);
        Sampled.GetData(sampled);
        Image.GetData(image);

        uint elements = (uint)Pattern.ElementCount;
        int depthErrors = 0, hashErrors = 0, patternErrors = 0, imageErrors = 0, sky = 0;
        string? first = null;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                var s = sampled[i];
                uint h = ProbeHash((uint)x, (uint)y, LastFrame);
                float hash = h & 0xFFFFFF;
                float value = expectedPattern(h % elements) & 0xFFFFFF;
                bool depthOk = BitConverter.SingleToInt32Bits(s.X) == BitConverter.SingleToInt32Bits(depth[i]);
                bool hashOk = s.Y == hash && s.W == 1f;
                bool patternOk = s.Z == value;
                bool imageOk = image[i] == s;
                if (depth[i] >= 1e8f)
                    sky++;
                if (!depthOk) depthErrors++;
                if (!hashOk) hashErrors++;
                if (!patternOk) patternErrors++;
                if (!imageOk) imageErrors++;
                if (first is null && !(depthOk && hashOk && patternOk && imageOk))
                {
                    first = string.Create(CultureInfo.InvariantCulture,
                        $"pixel ({x}, {y}): sampled ({s.X}, {s.Y}, {s.Z}, {s.W}), image ({image[i].X}, {image[i].Y}, {image[i].Z}, {image[i].W}), expected ({depth[i]}, {hash}, {value}, 1)");
                }
            }
        }
        return new ComputeProbeResult(width * height, sky, depthErrors, hashErrors, patternErrors, imageErrors, first);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _triangle.Dispose();
        Image?.Dispose();
        DepthCopy?.Dispose();
        Sampled?.Dispose();
    }
}

/// <summary>The outcome of <see cref="ComputeProbe.Verify"/>: mismatching pixels per value.</summary>
/// <param name="Pixels">Pixels compared.</param>
/// <param name="SkyPixels">Pixels whose depth is the sky's (1e9 m): the rest show the opaque scene.</param>
/// <param name="DepthErrors">Pixels whose depth the compute shader read differently from the raster copy.</param>
/// <param name="HashErrors">Pixels with a wrong hash or alpha (the compute shader did not write them, or wrote elsewhere).</param>
/// <param name="PatternErrors">Pixels whose pattern element differs from the uploaded data.</param>
/// <param name="ImageErrors">Pixels where the sampled image differs from the storage image read back.</param>
/// <param name="FirstError">The first mismatching pixel, described, or null.</param>
public readonly record struct ComputeProbeResult(int Pixels, int SkyPixels, int DepthErrors, int HashErrors, int PatternErrors, int ImageErrors, string? FirstError)
{
    /// <summary>Every pixel matched.</summary>
    public bool Passed => DepthErrors == 0 && HashErrors == 0 && PatternErrors == 0 && ImageErrors == 0;

    /// <summary>One line for the report.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"{Pixels} pixels ({Pixels - SkyPixels} of opaque scene): depth {DepthErrors}, hash {HashErrors}, pattern {PatternErrors}, sampled vs image {ImageErrors} mismatches{(FirstError is null ? "" : "; first " + FirstError)}");
}
