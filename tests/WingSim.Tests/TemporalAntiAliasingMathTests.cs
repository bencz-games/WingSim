using System.Numerics;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Post;

namespace WingSim.Tests;

/// <summary>
/// CPU side of the temporal anti-aliasing (workstream AA): the Halton jitter sequence, how the jitter
/// enters the projection, and the previous-frame bookkeeping that reprojects camera-relative positions
/// (static geometry through the camera motion, moving objects through their previous transform). Pure
/// math with System.Numerics: no GPU, no MonoGame.
/// </summary>
public class TemporalAntiAliasingMathTests
{
    private static readonly Matrix4x4 Projection =
        Matrix4x4.CreatePerspectiveFieldOfView(55f * MathF.PI / 180f, 16f / 9f, 0.1f, 200_000f);

    [Fact]
    public void HaltonMatchesThePublishedRadicalInverses()
    {
        double[] base2 = [0, 0.5, 0.25, 0.75, 0.125, 0.625, 0.375, 0.875, 0.0625];
        double[] base3 = [0, 1.0 / 3, 2.0 / 3, 1.0 / 9, 4.0 / 9, 7.0 / 9, 2.0 / 9, 5.0 / 9, 8.0 / 9];
        for (int i = 0; i < base2.Length; i++)
        {
            Assert.Equal(base2[i], TemporalMath.Halton(i, 2), 12);
            Assert.Equal(base3[i], TemporalMath.Halton(i, 3), 12);
        }
    }

    [Fact]
    public void JitterCycleIsInsideThePixelDistinctAndCentred()
    {
        const int n = TemporalMath.DefaultSampleCount;
        var seen = new HashSet<(float, float)>();
        Vector2 sum = Vector2.Zero;
        for (int frame = 0; frame < n; frame++)
        {
            var j = TemporalMath.JitterPixels(frame, n);
            Assert.InRange(j.X, -0.5f, 0.5f);
            Assert.InRange(j.Y, -0.5f, 0.5f);
            Assert.True(seen.Add((j.X, j.Y)), "jitter samples repeat within a cycle");
            sum += j;
        }
        // Zero mean: the accumulated image is not shifted.
        Assert.InRange(sum.X / n, -1e-6f, 1e-6f);
        Assert.InRange(sum.Y / n, -1e-6f, 1e-6f);
        // Periodic, also for negative frame numbers.
        Assert.Equal(TemporalMath.JitterPixels(3, n), TemporalMath.JitterPixels(3 + 5 * n, n));
        Assert.Equal(TemporalMath.JitterPixels(n - 1, n), TemporalMath.JitterPixels(-1, n));
    }

    [Fact]
    public void JitteredProjectionShiftsEveryPointByTheSamePixelOffset()
    {
        const int width = 1600, height = 900;
        var pixels = new Vector2(0.3f, -0.4f);
        var ndc = TemporalMath.PixelsToNdc(pixels, width, height);
        var jittered = TemporalMath.JitterProjection(Projection, ndc);
        Vector3[] points = [new(0, 0, -1), new(3, -2, -40), new(-120, 35, -900), new(5000, 800, -150_000)];
        foreach (var p in points)
        {
            var a = Vector4.Transform(new Vector4(p, 1), Projection);
            var b = Vector4.Transform(new Vector4(p, 1), jittered);
            // Depth and w unchanged (log depth and linear depth do not jitter).
            Assert.Equal(a.Z, b.Z, 3);
            Assert.Equal(a.W, b.W, 3);
            // Screen shift in pixels: x right, y down.
            float dx = (b.X / b.W - a.X / a.W) * 0.5f * width;
            float dy = -(b.Y / b.W - a.Y / a.W) * 0.5f * height;
            Assert.Equal(pixels.X, dx, 3);
            Assert.Equal(pixels.Y, dy, 3);
        }
    }

    [Fact]
    public void CameraReprojectionMatchesThePreviousCameraAtEcefScale()
    {
        // Render-space positions of the size of an ECEF offset from a distant anchor: the camera moved
        // 4.2 m (250 m/s at 60 fps) and turned slightly.
        var previousCamera = new Vec3d(6_378_137.25, 1_234_567.5, -2_345_678.125);
        var currentCamera = previousCamera + new Vec3d(4.2, -0.3, 1.1);
        var previousView = Matrix4x4.CreateLookAt(Vector3.Zero, Vector3.Normalize(new Vector3(1, -0.1f, 0.2f)), Vector3.UnitY);
        var previousViewProjection = previousView * Projection;
        var toPrevious = TemporalMath.CurrentToPreviousClip(previousViewProjection, currentCamera, previousCamera);

        var world = previousCamera + new Vec3d(800.0, -60.0, 140.0); // a point on the ground ahead
        var currentRelative = world - currentCamera;
        var previousRelative = world - previousCamera;
        var expected = Vector4.Transform(new Vector4((float)previousRelative.X, (float)previousRelative.Y, (float)previousRelative.Z, 1), previousViewProjection);
        var actual = Vector4.Transform(new Vector4((float)currentRelative.X, (float)currentRelative.Y, (float)currentRelative.Z, 1), toPrevious);
        Assert.Equal(expected.X / expected.W, actual.X / actual.W, 4);
        Assert.Equal(expected.Y / expected.W, actual.Y / actual.W, 4);
        Assert.Equal(expected.W, actual.W, 2); // previous view depth (disocclusion test)

        // Directions (the sky) only rotate.
        var dir = new Vector4(Vector3.Normalize(new Vector3(1, 0.3f, 0.1f)), 0);
        var d0 = Vector4.Transform(dir, previousViewProjection);
        var d1 = Vector4.Transform(dir, toPrevious);
        Assert.Equal(d0.X / d0.W, d1.X / d1.W, 5);
        Assert.Equal(d0.Y / d0.W, d1.Y / d1.W, 5);
    }

    [Fact]
    public void ObjectMotionOfAStaticObjectEqualsCameraReprojection()
    {
        // A model placed at a fixed world position: its model → camera-relative transform changes only
        // through the camera. The motion-vector pass (previous transform × previous view-projection) and
        // the depth reprojection (current transform × CurrentToPreviousClip) must agree, or the aircraft
        // and the ground around it would disagree at its silhouette.
        var objectWorld = new Vec3d(1000.0, 600.0, -2500.0);
        var previousCamera = new Vec3d(950.0, 640.0, -2400.0);
        var currentCamera = previousCamera + new Vec3d(-3.5, 0.2, -0.8);
        var rotation = Matrix4x4.CreateFromYawPitchRoll(0.3f, -0.05f, 0.02f);
        Matrix4x4 ModelToRender(Vec3d camera)
        {
            var t = objectWorld - camera;
            return rotation * Matrix4x4.CreateTranslation((float)t.X, (float)t.Y, (float)t.Z);
        }

        var previousViewProjection = Matrix4x4.CreateLookAt(Vector3.Zero, new Vector3(0.4f, -0.3f, -1f), Vector3.UnitY) * Projection;
        var previousModelToRender = ModelToRender(previousCamera);
        var currentModelToRender = ModelToRender(currentCamera);
        var toPrevious = TemporalMath.CurrentToPreviousClip(previousViewProjection, currentCamera, previousCamera);
        foreach (var v in new[] { new Vector3(0, 0, 0), new Vector3(17.9f, 1.2f, -3f), new Vector3(-17.9f, 2f, 5f) })
        {
            var objectPass = Vector4.Transform(Vector4.Transform(new Vector4(v, 1), previousModelToRender), previousViewProjection);
            var depthPass = Vector4.Transform(Vector4.Transform(new Vector4(v, 1), currentModelToRender), toPrevious);
            Assert.Equal(objectPass.X / objectPass.W, depthPass.X / depthPass.W, 4);
            Assert.Equal(objectPass.Y / objectPass.W, depthPass.Y / depthPass.W, 4);
        }
    }

    [Fact]
    public void FrameHistoryRemembersThePreviousFrameUntilInvalidated()
    {
        var history = new TemporalFrameHistory();
        Assert.False(history.Valid);
        Assert.Equal(1f, history.PreExposureRatio(5f));

        var vp1 = Matrix4x4.CreateScale(2f);
        var vp2 = Matrix4x4.CreateScale(3f);
        history.Commit(vp1, new Vec3d(1, 2, 3), 0.5f);
        Assert.True(history.Valid);
        Assert.Equal(vp1, history.PreviousViewProjection);
        Assert.Equal(new Vec3d(1, 2, 3), history.PreviousCamera);
        Assert.Equal(2f, history.PreExposureRatio(1f)); // history scaled to this frame's pre-exposure

        history.Commit(vp2, new Vec3d(4, 5, 6), 1f);
        Assert.Equal(vp2, history.PreviousViewProjection);
        Assert.Equal(2, history.Frame);

        history.Invalidate();
        Assert.False(history.Valid);
        Assert.Equal(1f, history.PreExposureRatio(3f));
        Assert.Equal(2, history.Frame); // the jitter sequence keeps running
    }

    [Fact]
    public void AntiAliasingModesParseAndCycle()
    {
        Assert.Equal(AntiAliasingMode.Taa, AntiAliasingModes.Parse("taa"));
        Assert.Equal(AntiAliasingMode.Smaa, AntiAliasingModes.Parse("SMAA"));
        Assert.Equal(AntiAliasingMode.Fxaa, AntiAliasingModes.Parse("fxaa"));
        Assert.Equal(AntiAliasingMode.Off, AntiAliasingModes.Parse("off"));
        Assert.Throws<ArgumentException>(() => AntiAliasingModes.Parse("msaa"));
        var mode = AntiAliasingMode.Taa;
        for (int i = 0; i < 4; i++)
            mode = AntiAliasingModes.Next(mode);
        Assert.Equal(AntiAliasingMode.Taa, mode);
    }

    [Fact]
    public void UpscalersParseAndAutoPicksTheMeasuredBetter()
    {
        Assert.Equal(Upscaler.Auto, Upscalers.Parse("auto"));
        Assert.Equal(Upscaler.Taau, Upscalers.Parse("TAAU"));
        Assert.Equal(Upscaler.Fsr1, Upscalers.Parse("fsr1"));
        Assert.Equal(Upscaler.Fsr1, Upscalers.Parse("fsr"));
        Assert.Throws<ArgumentException>(() => Upscalers.Parse("dlss"));
        // The upscaler matrix (research 12, final sweep e): TAAU beats TAA + FSR 1, FSR 1 beats Catmull-Rom after SMAA.
        Assert.Equal(Upscaler.Taau, Upscalers.Effective(Upscaler.Auto, AntiAliasingMode.Taa));
        Assert.Equal(Upscaler.Fsr1, Upscalers.Effective(Upscaler.Auto, AntiAliasingMode.Smaa));
        Assert.Equal(Upscaler.Fsr1, Upscalers.Effective(Upscaler.Fsr1, AntiAliasingMode.Taa));
        Assert.Equal(Upscaler.Taau, Upscalers.Effective(Upscaler.Taau, AntiAliasingMode.Off));
    }
}
