using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Post;

/// <summary>
/// The HDR scene buffers: <see cref="SceneColor"/> (RGBA16F, pre-exposed radiance, with the
/// Depth24Stencil8 buffer of the frame) and <see cref="LinearDepth"/> (R32F, view depth in metres;
/// 1e9 for sky). No MSAA: in MonoGame 3.8.4 DesktopGL a multisampled render target always allocates an
/// RGBA8 colour renderbuffer whatever the requested format (GraphicsDevice.OpenGL.cs,
/// PlatformCreateRenderTarget), so HDR + MSAA is impossible without patching MonoGame; anti-aliasing is
/// FXAA after tonemapping plus specular AA in the shaders. Both targets preserve their contents so passes
/// can rebind them without MonoGame's discard-clear.
/// </summary>
public sealed class HdrTargets : IDisposable
{
    private readonly GraphicsDevice _device;
    private readonly RenderTargetBinding[] _sceneAndDepth = new RenderTargetBinding[2];

    public HdrTargets(GraphicsDevice device) => _device = device;

    public RenderTarget2D SceneColor { get; private set; } = null!;
    public RenderTarget2D LinearDepth { get; private set; } = null!;
    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>(Re)creates the targets when the back buffer size changed.</summary>
    public void EnsureSize(int width, int height)
    {
        if (width == Width && height == Height && SceneColor is not null)
            return;
        SceneColor?.Dispose();
        LinearDepth?.Dispose();
        Width = width;
        Height = height;
        SceneColor = new RenderTarget2D(_device, width, height, false, SurfaceFormat.HalfVector4,
            DepthFormat.Depth24Stencil8, 0, RenderTargetUsage.PreserveContents);
        LinearDepth = new RenderTarget2D(_device, width, height, false, SurfaceFormat.Single,
            DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        _sceneAndDepth[0] = new RenderTargetBinding(SceneColor);
        _sceneAndDepth[1] = new RenderTargetBinding(LinearDepth);
    }

    /// <summary>Binds colour + linear depth (MRT) for passes that write depth (sky, opaque geometry).</summary>
    public void BindSceneAndDepth() => _device.SetRenderTargets(_sceneAndDepth);

    /// <summary>Binds the colour target only (the depth/stencil buffer stays attached): blended passes.</summary>
    public void BindScene() => _device.SetRenderTarget(SceneColor);

    public void Dispose()
    {
        SceneColor?.Dispose();
        LinearDepth?.Dispose();
    }
}
