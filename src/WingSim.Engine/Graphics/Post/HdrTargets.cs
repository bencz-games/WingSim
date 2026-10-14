using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Post;

/// <summary>
/// The HDR scene buffers: <see cref="SceneColor"/> (RGBA16F, pre-exposed radiance, with the
/// Depth24Stencil8 buffer of the frame), <see cref="LinearDepth"/> (R32F, view depth in metres;
/// 1e9 for sky) and <see cref="Motion"/> (RG16F, screen motion of moving objects for TAA). No MSAA: in
/// MonoGame DesktopGL (3.8.4 to 3.8.6) a multisampled render target always allocates an RGBA8 colour renderbuffer
/// whatever the requested format (GraphicsDevice.OpenGL.cs, PlatformCreateRenderTarget), so HDR + MSAA is
/// impossible without patching MonoGame; anti-aliasing is TAA (or SMAA/FXAA after tonemapping) plus
/// specular AA in the shaders. All targets preserve their contents so passes can rebind them without
/// MonoGame's discard-clear. They are sized at the render resolution (output × render scale).
/// </summary>
public sealed class HdrTargets : IDisposable
{
    /// <summary>
    /// Clear value of <see cref="Motion"/>: "no object motion here, reproject from depth". Any x at or
    /// above <see cref="NoMotionThreshold"/> means the same (PostTemporal.fx). Real motion is a UV delta,
    /// far below it.
    /// </summary>
    public static readonly Vector4 NoMotion = new(4f, 4f, 0f, 0f);

    public const float NoMotionThreshold = 3f;

    private readonly GraphicsDevice _device;
    private readonly RenderTargetBinding[] _sceneAndDepth = new RenderTargetBinding[2];

    public HdrTargets(GraphicsDevice device) => _device = device;

    public RenderTarget2D SceneColor { get; private set; } = null!;
    public RenderTarget2D LinearDepth { get; private set; } = null!;

    /// <summary>
    /// Copy of <see cref="LinearDepth"/> taken after the opaque pass, before the clouds lower it to their own depth for the
    /// TAA: what light sources drawn after the resolve test their occlusion against (they get the clouds' transmittance
    /// instead). Created on first use (<see cref="EnsureOpaqueDepth"/>).
    /// </summary>
    public RenderTarget2D? OpaqueDepth { get; private set; }

    /// <summary>Creates <see cref="OpaqueDepth"/> at the current size if needed and returns it.</summary>
    public RenderTarget2D EnsureOpaqueDepth()
    {
        if (OpaqueDepth is null || OpaqueDepth.Width != Width || OpaqueDepth.Height != Height)
        {
            OpaqueDepth?.Dispose();
            OpaqueDepth = new RenderTarget2D(_device, Width, Height, false, SurfaceFormat.Single, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        }
        return OpaqueDepth;
    }

    /// <summary>
    /// Screen motion (UV of this frame − UV of the previous frame, unjittered) of moving objects, written
    /// by <see cref="IFrameScene.DrawMotionVectors"/>; <see cref="NoMotion"/> elsewhere. Only TAA uses it.
    /// It has its own depth buffer: the motion pass depth-tests the moving objects among themselves with
    /// early-Z and rejects what the scene hides by reading <see cref="LinearDepth"/>, instead of binding
    /// the HDR targets again (an MRT with keep-blending costs a read-modify-write of every target).
    /// </summary>
    public RenderTarget2D Motion { get; private set; } = null!;

    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>(Re)creates the targets when the render size changed. Returns true if it did.</summary>
    public bool EnsureSize(int width, int height)
    {
        if (width == Width && height == Height && SceneColor is not null)
            return false;
        SceneColor?.Dispose();
        LinearDepth?.Dispose();
        Motion?.Dispose();
        Width = width;
        Height = height;
        SceneColor = new RenderTarget2D(_device, width, height, false, SurfaceFormat.HalfVector4,
            DepthFormat.Depth24Stencil8, 0, RenderTargetUsage.PreserveContents);
        LinearDepth = new RenderTarget2D(_device, width, height, false, SurfaceFormat.Single,
            DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        Motion = new RenderTarget2D(_device, width, height, false, SurfaceFormat.HalfVector2,
            DepthFormat.Depth24, 0, RenderTargetUsage.PreserveContents);
        _sceneAndDepth[0] = new RenderTargetBinding(SceneColor);
        _sceneAndDepth[1] = new RenderTargetBinding(LinearDepth);
        return true;
    }

    /// <summary>Binds colour + linear depth (MRT) for passes that write depth (sky, opaque geometry).</summary>
    public void BindSceneAndDepth() => _device.SetRenderTargets(_sceneAndDepth);

    /// <summary>Binds the colour target only (the depth/stencil buffer stays attached): blended passes.</summary>
    public void BindScene() => _device.SetRenderTarget(SceneColor);

    /// <summary>
    /// Binds <see cref="Motion"/> and clears it to <see cref="NoMotion"/> (and its depth buffer to far) for
    /// the motion-vector pass.
    /// </summary>
    public void BeginMotionVectors()
    {
        _device.SetRenderTarget(Motion);
        _device.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, NoMotion, 1f, 0);
    }

    public void Dispose()
    {
        SceneColor?.Dispose();
        LinearDepth?.Dispose();
        OpaqueDepth?.Dispose();
        Motion?.Dispose();
    }
}
