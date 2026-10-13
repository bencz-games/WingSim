using System.Numerics;
using WingSim.Core.Mathematics;

namespace WingSim.Engine.Graphics.Post;

/// <summary>
/// CPU side of temporal anti-aliasing, free of MonoGame types so it can be unit tested: the sub-pixel
/// jitter sequence, how the jitter enters a projection matrix, and the matrix that reprojects a
/// camera-relative position of this frame into the previous frame's clip space.
/// <para>
/// Conventions: matrices are row-vector (<c>clip = v · M</c>, as MonoGame and System.Numerics), NDC y
/// points up, pixel and UV y point down. A jitter of (+1, 0) pixels moves the whole image one pixel to
/// the right, i.e. the pixel at screen position s shows what the unjittered camera sees at s − jitter.
/// </para>
/// </summary>
public static class TemporalMath
{
    /// <summary>Length of the jitter cycle (Karis 2014 uses 8; enough with a 1/8–1/10 feedback).</summary>
    public const int DefaultSampleCount = 8;

    /// <summary>
    /// Radical inverse of <paramref name="index"/> in base <paramref name="radix"/> (Halton 1960): the
    /// low-discrepancy sequence 1/2, 1/4, 3/4, 1/8 … for base 2. Index 0 gives 0.
    /// </summary>
    public static double Halton(int index, int radix)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfLessThan(radix, 2);
        double fraction = 1.0, result = 0.0;
        for (int i = index; i > 0; i /= radix)
        {
            fraction /= radix;
            result += fraction * (i % radix);
        }
        return result;
    }

    /// <summary>
    /// Sub-pixel jitter of frame <paramref name="frame"/>, in pixels, from the Halton(2, 3) points 1 … N.
    /// The cycle's mean is subtracted, so the accumulated image is not shifted: the 8-point base-2 set
    /// alone averages 0.055 px left of the pixel centre.
    /// </summary>
    public static Vector2 JitterPixels(long frame, int sampleCount = DefaultSampleCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleCount, 1);
        int index = (int)(((frame % sampleCount) + sampleCount) % sampleCount) + 1;
        double meanX = 0, meanY = 0;
        for (int i = 1; i <= sampleCount; i++)
        {
            meanX += Halton(i, 2);
            meanY += Halton(i, 3);
        }
        meanX /= sampleCount;
        meanY /= sampleCount;
        return new Vector2((float)(Halton(index, 2) - meanX), (float)(Halton(index, 3) - meanY));
    }

    /// <summary>Pixel offset (x right, y down) → NDC offset (x right, y up) for a <paramref name="width"/>×<paramref name="height"/> target.</summary>
    public static Vector2 PixelsToNdc(Vector2 pixels, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        return new Vector2(2f * pixels.X / width, -2f * pixels.Y / height);
    }

    /// <summary>
    /// Adds an NDC offset to a projection: <c>clip.xy += offset · clip.w</c>, i.e. the w column scaled
    /// into the x and y columns. Valid for perspective and orthographic projections alike; depth and w
    /// are untouched, so the logarithmic depth and the linear-depth target do not change.
    /// </summary>
    public static Matrix4x4 JitterProjection(Matrix4x4 projection, Vector2 ndcOffset)
    {
        var p = projection;
        p.M11 += ndcOffset.X * p.M14;
        p.M21 += ndcOffset.X * p.M24;
        p.M31 += ndcOffset.X * p.M34;
        p.M41 += ndcOffset.X * p.M44;
        p.M12 += ndcOffset.Y * p.M14;
        p.M22 += ndcOffset.Y * p.M24;
        p.M32 += ndcOffset.Y * p.M34;
        p.M42 += ndcOffset.Y * p.M44;
        return p;
    }

    /// <summary>
    /// Matrix taking a position relative to this frame's camera to the previous frame's clip space.
    /// Render space is camera-relative, so the same world point is <c>p − c</c> now and <c>p − c'</c>
    /// before: the camera displacement <c>c − c'</c> is computed in double (positions are ~1e6 m) and only
    /// the small difference is narrowed to float. Directions (w = 0, the sky) ignore the translation.
    /// </summary>
    /// <param name="previousViewProjection">Previous frame's unjittered view-projection (camera at its origin).</param>
    /// <param name="currentCamera">This frame's camera position (render space, double).</param>
    /// <param name="previousCamera">Previous frame's camera position.</param>
    public static Matrix4x4 CurrentToPreviousClip(Matrix4x4 previousViewProjection, Vec3d currentCamera, Vec3d previousCamera)
    {
        var d = currentCamera - previousCamera;
        return Matrix4x4.CreateTranslation((float)d.X, (float)d.Y, (float)d.Z) * previousViewProjection;
    }
}

/// <summary>
/// What the temporal passes need to remember from the previous frame: its unjittered view-projection
/// (relative to its own camera), the camera position, the pre-exposure (the history stores pre-exposed
/// radiance, so it is rescaled when the pre-exposure changes) and whether any of it is valid.
/// </summary>
public sealed class TemporalFrameHistory
{
    /// <summary>False before the first frame and after <see cref="Invalidate"/> (camera cut, resize, mode change).</summary>
    public bool Valid { get; private set; }

    public Matrix4x4 PreviousViewProjection { get; private set; } = Matrix4x4.Identity;
    public Vec3d PreviousCamera { get; private set; }
    public float PreviousPreExposure { get; private set; } = 1f;

    /// <summary>Frames committed since start; drives the jitter sequence.</summary>
    public long Frame { get; private set; }

    /// <summary>Forgets the previous frame: the next one reprojects nothing.</summary>
    public void Invalidate() => Valid = false;

    /// <summary><see cref="Invalidate"/>, and the jitter sequence restarts from its first offset.</summary>
    public void Restart()
    {
        Valid = false;
        Frame = 0;
    }

    /// <summary>Records the frame just rendered as "previous" for the next one.</summary>
    public void Commit(Matrix4x4 unjitteredViewProjection, Vec3d camera, float preExposure)
    {
        PreviousViewProjection = unjitteredViewProjection;
        PreviousCamera = camera;
        PreviousPreExposure = preExposure;
        Valid = true;
        Frame++;
    }

    /// <summary>Factor turning last frame's pre-exposed values into this frame's (1 without history).</summary>
    public float PreExposureRatio(float currentPreExposure) =>
        Valid && PreviousPreExposure > 0f ? currentPreExposure / PreviousPreExposure : 1f;
}
