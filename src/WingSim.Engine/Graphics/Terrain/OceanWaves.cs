using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Environment.Ocean;

namespace WingSim.Engine.Graphics.Terrain;

/// <summary>
/// The animated wave slopes of the water (RGBA = slope u, v of cascade A, slope u, v of cascade B, each in its own
/// rotated frame) as a 128² half-float render target with mips, synthesised on the GPU every frame by
/// <c>OceanWaves.fx</c> from the components of <see cref="OceanWaveComponents"/>.
/// <para>
/// Why the GPU: MonoGame DesktopGL's <c>Texture2D.SetData</c> ends with <c>glFinish</c>, so uploading a CPU wave
/// field every frame drained the whole GPU queue (~3–4 ms lost per frame on a GTX 1050 Ti). Here only the
/// component table is uploaded, when the wind or the latitude changes; per frame there is one 128² draw and the
/// driver's mip generation.
/// </para>
/// <para>
/// Cascades are sampled on rotated lattices with rational rotations, (4, 3)/5 for A and (12, 5)/13 for B:
/// u = (4x + 3y)/2048, v = (−3x + 4y)/2048 and u = (12x + 5y)/1024, v = (−5x + 12y)/1024 in pattern (Mercator)
/// metres. Neither is aligned with the world axes nor with the other (no grid in the glitter), their periods (409.6
/// and 78.8 m) are in a ratio of 5.2, and both stay exactly periodic over the 16 384 m pattern wrap. A patch is its
/// period × cos(latitude) ground metres, so the waves keep their real size at any latitude.
/// </para>
/// </summary>
internal sealed class OceanWaves : IDisposable
{
    public const double PatternPeriod = 2048.0 / 5;
    public const double PatternPeriodB = 1024.0 / 13;
    private const int Size = 128;

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly EffectParameter? _time, _componentParameter, _componentArray;
    private readonly RenderTarget2D _target;
    private readonly Texture2D _components;
    private readonly VertexBuffer _quad;
    private readonly Vector4[] _table = new Vector4[OceanWaveComponents.Count * 4];
    private readonly OceanWaveComponents _a = new(20_261_011), _b = new(20_261_012);
    private double _wind = -1, _dirX, _dirZ, _cosLat = -1;

    public OceanWaves(GraphicsDevice device, Effect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        _device = device;
        _effect = effect;
        _time = effect.Parameters["WaveTime"];
        _componentParameter = effect.Parameters["ComponentTexture"];
        _componentArray = effect.Parameters["WaveComponents"];   // SM 6.0 library: the table as constants
        _target = new RenderTarget2D(device, Size, Size, true, SurfaceFormat.HalfVector4, DepthFormat.None);
        _components = new Texture2D(device, OceanWaveComponents.Count, 4, false, SurfaceFormat.Vector4);
        _quad = new VertexBuffer(device, VertexPositionTexture.VertexDeclaration, 4, BufferUsage.WriteOnly);
        _quad.SetData(new[]
        {
            new VertexPositionTexture(new Vector3(-1, 1, 0), new Vector2(0, 0)),
            new VertexPositionTexture(new Vector3(1, 1, 0), new Vector2(1, 0)),
            new VertexPositionTexture(new Vector3(-1, -1, 0), new Vector2(0, 1)),
            new VertexPositionTexture(new Vector3(1, -1, 0), new Vector2(1, 1)),
        });
    }

    public Texture2D Texture => _target;

    /// <summary>Wind the components were built for, m/s, and their total slope variance (diagnostics).</summary>
    public double Wind => _wind;
    public double SlopeVariance => _a.SlopeVariance() + _b.SlopeVariance();

    /// <summary>Largest wavenumber of cascade B in ground units, rad/m (where the BRDF takes over).</summary>
    public double NyquistB => Math.PI * Size / (PatternPeriodB * Math.Max(0.05, _cosLat));

    /// <summary>
    /// Main thread, once per frame before the scene passes: rebuilds the component table if the sea state changed,
    /// then synthesises the slopes at <paramref name="time"/> (s). Leaves the render target unbound.
    /// </summary>
    public void Update(double time, double wind10, double directionX, double directionZ, double latitudeDeg)
    {
        double cosLat = Math.Max(0.05, Math.Cos(latitudeDeg * Math.PI / 180));
        double turn = directionX * _dirZ - directionZ * _dirX;
        if (Math.Abs(wind10 - _wind) > 0.25 || Math.Abs(turn) > 0.05 || Math.Abs(cosLat / _cosLat - 1) > 0.01)
        {
            (_wind, _dirX, _dirZ, _cosLat) = (wind10, directionX, directionZ, cosLat);
            Rebuild();
        }
        _device.SetRenderTarget(_target);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _time?.SetValue((float)(time % OceanWaveComponents.LoopSeconds));
        _componentParameter?.SetValue(_components);
        _effect.CurrentTechnique.Passes[0].Apply();
        _device.SetVertexBuffer(_quad);
        _device.DrawPrimitives(PrimitiveType.TriangleStrip, 0, 2);
        _device.SetRenderTarget(null); // mips are generated when the target is resolved
        _device.RasterizerState = RasterizerState.CullCounterClockwise;
        _device.DepthStencilState = DepthStencilState.Default;
    }

    private void Rebuild()
    {
        double patchA = PatternPeriod * _cosLat, patchB = PatternPeriodB * _cosLat;
        double nyquistA = Math.PI * Size / patchA;
        // The wind in each cascade's rotated frame.
        _a.Build(_wind, 0.8 * _dirX + 0.6 * _dirZ, -0.6 * _dirX + 0.8 * _dirZ, patchA, 2 * Math.PI / patchA, nyquistA);
        _b.Build(_wind, (12 * _dirX + 5 * _dirZ) / 13, (-5 * _dirX + 12 * _dirZ) / 13, patchB, nyquistA, NyquistB);
        const int n = OceanWaveComponents.Count;
        for (int i = 0; i < n; i++)
        {
            _table[i] = new Vector4(_a.Nu[i], _a.Nv[i], (float)_a.SlopeAmplitude[i], (float)_a.Omega[i]);
            _table[n + i] = new Vector4((float)_a.Phase[i], 0, 0, 0);
            _table[2 * n + i] = new Vector4(_b.Nu[i], _b.Nv[i], (float)_b.SlopeAmplitude[i], (float)_b.Omega[i]);
            _table[3 * n + i] = new Vector4((float)_b.Phase[i], 0, 0, 0);
        }
        _components.SetData(_table); // rare: only when the sea state changes
        _componentArray?.SetValue(_table);
    }

    public void Dispose()
    {
        _target.Dispose();
        _components.Dispose();
        _quad.Dispose();
    }
}
