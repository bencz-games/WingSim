using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Post;

namespace WingSim.Engine.UI.Rendering;

/// <summary>
/// The live 3D frame behind the menus, rendered into a texture instead of the back buffer so the glass panels can
/// show it blurred (<c>UiBlur.fx</c>, dual Kawase: ½ → ¼ → ⅛ → ¼). Only used while a menu is open; in flight the
/// scene goes straight to the back buffer and this costs nothing. GPU cost at 1600×900 ≈ 0.15 ms.
/// </summary>
public sealed class UiBackdrop : IDisposable
{
    private readonly GraphicsDevice _device;
    private readonly Effect _blur;
    private readonly FullScreenTriangle _triangle;
    private readonly EffectParameter? _source, _texel, _offset;
    private readonly EffectTechnique _down, _up, _copy;
    private RenderTarget2D? _scene, _half, _quarter, _eighth, _result;

    public UiBackdrop(GraphicsDevice device, Effect blur)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _blur = blur ?? throw new ArgumentNullException(nameof(blur));
        _triangle = new FullScreenTriangle(device);
        _source = blur.Parameters["Source"];
        _texel = blur.Parameters["TexelSize"];
        _offset = blur.Parameters["Offset"];
        _down = blur.Techniques["Down"];
        _up = blur.Techniques["Up"];
        _copy = blur.Techniques["Copy"];
    }

    /// <summary>The blurred frame of the last <see cref="Process"/>.</summary>
    public Texture2D? Blurred => _result;

    /// <summary>The target the scene renders into this frame (back-buffer size).</summary>
    public RenderTarget2D SceneTarget(int width, int height)
    {
        if (_scene is null || _scene.Width != width || _scene.Height != height)
        {
            DisposeTargets();
            // With depth: the flight setup's globe draws its relief into this target (the 3D scene ignores it).
            _scene = new RenderTarget2D(_device, width, height, false, SurfaceFormat.Color, DepthFormat.Depth24);
            _half = Create(width / 2, height / 2);
            _quarter = Create(width / 4, height / 4);
            _eighth = Create(width / 8, height / 8);
            _result = Create(width / 4, height / 4);
        }
        return _scene;
    }

    private RenderTarget2D Create(int w, int h) => new(_device, Math.Max(1, w), Math.Max(1, h), false, SurfaceFormat.Color, DepthFormat.None);

    /// <summary>
    /// Blurs the scene target and copies the sharp frame to <paramref name="final"/> (null = the back buffer), which
    /// is left bound as the render target.
    /// </summary>
    public void Process(RenderTarget2D? final = null)
    {
        if (_scene is null)
            return;
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        Pass(_down, _scene, _half!, 1f);
        Pass(_down, _half!, _quarter!, 1f);
        Pass(_down, _quarter!, _eighth!, 1f);
        Pass(_up, _eighth!, _result!, 1f);
        Pass(_copy, _scene, final, 0f);
    }

    private void Pass(EffectTechnique technique, Texture2D source, RenderTarget2D? target, float offset)
    {
        _device.SetRenderTarget(target);
        _blur.CurrentTechnique = technique;
        _source?.SetValue(source);
        _texel?.SetValue(new Vector2(1f / source.Width, 1f / source.Height));
        _offset?.SetValue(offset);
        _device.SamplerStates[0] = SamplerState.LinearClamp;
        _triangle.Draw(_blur);
    }

    private void DisposeTargets()
    {
        _scene?.Dispose();
        _half?.Dispose();
        _quarter?.Dispose();
        _eighth?.Dispose();
        _result?.Dispose();
    }

    public void Dispose()
    {
        DisposeTargets();
        _triangle.Dispose();
    }
}
