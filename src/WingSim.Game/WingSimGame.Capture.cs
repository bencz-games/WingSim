using System.Diagnostics;
using System.Globalization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics.Post;
using WingSim.Environment.Celestial;

namespace WingSim.Game;

/// <summary>
/// Scripted capture runs of the other workstreams: terrain streaming settle and hitch statistics (W1) and the
/// ColorChecker measurement scene (colour science). Unchanged from their versions; only moved into this partial.
/// </summary>
public sealed partial class WingSimGame
{
    private readonly Stopwatch _terrainWait = new();
    private bool _terrainSettling; // capture runs: simulation held until the terrain has streamed in
    private double[,]? _frameStats; // capture runs: per-frame interval, terrain CPU time, upload bytes
    private ColorCheckerScene? _colorChecker;

    /// <summary>Capture runs: wait (up to <c>--terrain-wait</c> s) until the terrain has finished streaming in.</summary>
    private bool TerrainSettling()
    {
        if (!_options.Capture || _gameWorld.Globe is not { } globe)
            return false;
        if (!_terrainWait.IsRunning)
            _terrainWait.Start();
        return !(globe.IsSettled && (_gameWorld.City?.IsSettled ?? true)) && _terrainWait.Elapsed.TotalSeconds < _options.TerrainWait;
    }
    /// <summary>Frame interval and terrain main-thread time of a capture run: mean, 99th percentile, worst (skipping the first 10 frames).</summary>
    private static string FrameStatistics(double[,] stats)
    {
        int n = stats.GetLength(0) - 10;
        if (n <= 0)
            return "";
        var frame = new double[n];
        var cpu = new double[n];
        double uploaded = 0, allocatedMax = 0;
        int allocating = 0;
        for (int i = 0; i < n; i++)
        {
            frame[i] = stats[i + 10, 0];
            cpu[i] = stats[i + 10, 1];
            uploaded += stats[i + 10, 2];
            allocatedMax = Math.Max(allocatedMax, stats[i + 10, 3]);
            allocating += stats[i + 10, 3] > 0 ? 1 : 0;
        }
        string Line(double[] v)
        {
            Array.Sort(v);
            return string.Create(CultureInfo.InvariantCulture, $"mean {v.Average():0.00} p99 {v[(int)(0.99 * (v.Length - 1))]:0.00} max {v[^1]:0.00} ms");
        }
        return string.Create(CultureInfo.InvariantCulture,
            $"Frames ({n}): interval {Line(frame)}; terrain CPU {Line(cpu)}; {uploaded / 1048576:0.0} MB of meshes uploaded; terrain allocations in {allocating} frames (max {allocatedMax:0} B)");
    }

    /// <summary>
    /// <c>--scene colorchecker</c> capture: renders the frame once per display transform into an off-screen
    /// target and writes the measurements (<c>path</c> with the extension .md) and the measurement / before
    /// images next to the screenshot. The measurement view (linear, white-balanced to the illuminant) gives
    /// each patch's scene value, from which the CPU reference predicts every other transform.
    /// </summary>
    private void ColorCheckerAnalysis(string path, float dt)
    {
        var scene = _colorChecker!;
        var settings = _frame.Settings;
        var saved = (settings.Tonemapper, settings.Look, settings.WhiteBalance, settings.ExposureBias);
        int w = GraphicsDevice.PresentationParameters.BackBufferWidth, h = GraphicsDevice.PresentationParameters.BackBufferHeight;
        using var target = new RenderTarget2D(GraphicsDevice, w, h, false, SurfaceFormat.Color, DepthFormat.None);
        var pixels = new Color[w * h];
        string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileNameWithoutExtension(path));

        (Rgb[] Patches, Rgb[] Panels) Capture(Tonemapper tonemapper, DisplayLook look, WhiteBalanceMode wb, float bias, string? image)
        {
            settings.Tonemapper = tonemapper;
            settings.Look = look;
            settings.WhiteBalance = wb;
            settings.ExposureBias = bias;
            // A few frames per variant so TAA converges on the new image.
            for (int i = 0; i < 8; i++)
                _frame.Render(_render, _scene, dt, target);
            target.GetData(pixels);
            if (image is not null)
            {
                using var stream = File.Create(image);
                target.SaveAsPng(stream, w, h);
            }
            return scene.Measure(pixels, w, h);
        }

        var text = new System.Text.StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        text.Append(inv, $"# ColorChecker capture\n\nSun elevation {_skyLighting.SunElevation * MathUtil.RadToDeg:0.0}°, visibility {_skyLighting.VisibilityM / 1000:0} km, ");
        text.Append(inv, $"illuminance on the chart {_render.DirectHorizontalIlluminance:0} lux direct + {_render.DiffuseHorizontalIlluminance:0} lux sky, ");
        text.Append(inv, $"fixed exposure EV100 {settings.FixedEv100:0.00} (incident meter, C = 250). Illuminant xy ({_render.SceneIlluminant.X:0.0000}, {_render.SceneIlluminant.Y:0.0000}), daylight white xy ({_render.DaylightIlluminant.X:0.0000}, {_render.DaylightIlluminant.Y:0.0000}).\n");

        var measurement = Capture(Tonemapper.Measurement, DisplayLook.Natural, WhiteBalanceMode.Illuminant, 0, stem + "-measurement.png");
        ColorCheckerScene.Report(text, "Measurement view (linear, white balance on the illuminant)", measurement.Patches, null);
        ColorCheckerScene.ReportPanels(text, measurement.Panels);

        // Scene values under the illuminant balance → the daylight balance, for the CPU predictions.
        var x = ColorCheckerScene.SceneValues(measurement.Patches);
        var toDaylight = Colorimetry.WhiteBalance(_render.DaylightIlluminant, 1) * Colorimetry.WhiteBalance(_render.SceneIlluminant, 1).Inverted();
        Rgb[] Predict(Tonemapper tonemapper, PhotographicLook look, double bias) => x.Select(c =>
        {
            var v = toDaylight * new Vec3d(c.R, c.G, c.B) * Math.Pow(2, bias);
            return DisplayTransform.Apply(new Rgb(v.X, v.Y, v.Z), tonemapper, look);
        }).ToArray();

        var natural = Capture(Tonemapper.Photographic, DisplayLook.Natural, WhiteBalanceMode.Daylight, 0, stem + "-after.png");
        ColorCheckerScene.Report(text, "Default: photographic, natural look, daylight balance", natural.Patches, Predict(Tonemapper.Photographic, PhotographicLook.Natural, 0));
        var filmic = Capture(Tonemapper.Photographic, DisplayLook.Filmic, WhiteBalanceMode.Daylight, 0, null);
        ColorCheckerScene.Report(text, "Photographic, filmic look, daylight balance", filmic.Patches, Predict(Tonemapper.Photographic, PhotographicLook.Filmic, 0));
        var pbr = Capture(Tonemapper.PbrNeutral, DisplayLook.Natural, WhiteBalanceMode.Daylight, 0, null);
        ColorCheckerScene.Report(text, "Khronos PBR Neutral, daylight balance", pbr.Patches, Predict(Tonemapper.PbrNeutral, PhotographicLook.Natural, 0));
        var agx = Capture(Tonemapper.AgX, DisplayLook.Natural, WhiteBalanceMode.Daylight, 0, null);
        ColorCheckerScene.Report(text, "AgX base, daylight balance", agx.Patches, Predict(Tonemapper.AgX, PhotographicLook.Natural, 0));
        // The previous pipeline: AgX base, partial (eye) adaptation, exposure normalised to sensor saturation
        // (1 / (1.2·2^EV) instead of π·100 / (C·2^EV): −0.59 EV at the same EV100).
        float before = (float)Math.Log2(1 / 1.2 / Photometry.DisplayKey);
        var old = Capture(Tonemapper.AgX, DisplayLook.Natural, WhiteBalanceMode.Adaptive, before, stem + "-before.png");
        ColorCheckerScene.Report(text, "Before: AgX base, adaptive balance, saturation-normalised exposure", old.Patches, null);

        (settings.Tonemapper, settings.Look, settings.WhiteBalance, settings.ExposureBias) = saved;
        GraphicsDevice.SetRenderTarget(null);
        File.WriteAllText(stem + ".md", text.ToString());
        Console.WriteLine(text.ToString());
    }
}
