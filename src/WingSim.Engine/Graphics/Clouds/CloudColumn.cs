using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;
using WingSim.Core.Mathematics;
using WingSim.Environment.Celestial;
using WingSim.Engine.Graphics.Lighting;
using WingSim.Environment.Weather;

namespace WingSim.Engine.Graphics.Clouds;

/// <summary>
/// The light under and inside the cloud layers by column transport (research 14 N1 §3.2): the two-stream solution of
/// each layer joined by the adding method (<see cref="CloudColumnTransport"/>), for
/// <list type="bullet">
/// <item>a map of column cells around the camera on the GPU (<c>Clouds.fx</c> <c>PS_Column</c>), read by the
/// environment the image-based lighting is built from (<c>Ibl.fx</c>, <c>Atmosphere/CloudColumn.hlsli</c>): the cloud
/// bases lit by what the layers above transmit, the tops by what they reflect, whatever the sun's elevation;</item>
/// <item>the camera's column on the CPU (<see cref="ApplyAmbient"/>): the ambient radiances and the diffuse illuminance
/// of the scene, and the diffuse spherical harmonics (<see cref="Lighting.CloudColumnRadianceField"/>).</item>
/// </list>
/// One model for every consumer of the light the clouds pass down: it replaces the standard overcast sky blended into
/// the ambient, the clouds' analytic correction of the diffuse light with a fixed base transmittance of 0.2 and the
/// clouds' own environment march, whose deepest scattering octave lit the base of a deck with a grazing sun it cannot
/// reach (FECHA 4.12, research 16 §2). The map is rebuilt every <see cref="RebuildInterval"/> frames (clouds drift
/// slowly) and at once on new layers; the per-frame path allocates nothing.
/// </summary>
public sealed class CloudColumn : IDisposable
{
    /// <summary>Column cells per side of the map.</summary>
    public const int Cells = 128;

    /// <summary>Size of a column cell, m (the map covers <see cref="Cells"/> × this around the camera).</summary>
    public const float CellSize = 2_500f;

    /// <summary>Frames between two rebuilds of the map.</summary>
    public const int RebuildInterval = 30;

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly RenderTarget2D _down, _up, _base;
    private readonly RenderTargetBinding[] _targets = new RenderTargetBinding[3];
    private readonly Vector4[] _geom = new Vector4[CloudLayers.MaxVolumetricLayers];
    private readonly Vector4[] _tint = new Vector4[CloudLayers.MaxVolumetricLayers];   // CloudColumnTransport.TransmissionTint per layer
    private readonly ColumnLayer[] _column = new ColumnLayer[CloudColumnTransport.MaxLayers];
    private readonly Rgb[] _beamTop = new Rgb[CloudColumnTransport.MaxLayers];
    private readonly ColumnFluxes[] _fluxes = new ColumnFluxes[CloudColumnTransport.MaxLayers];
    private CloudLayers? _layers, _builtLayers;
    private int _framesSinceBuild;
    private Vec3d _builtOrigin;   // weather-space x (east) / z (south) of the centre of cell (0, 0) at the last build
    private bool _valid;
    private double _mu0;   // sun elevation sine of the last solve
    private Rgb _solvedSky, _solvedDiffuse;   // the clear sky over the stack and the diffuse light at the ground, last solve

    /// <param name="device">Graphics device.</param>
    /// <param name="cloudsEffect">The <c>Clouds</c> effect (technique <c>Column</c>).</param>
    public CloudColumn(GraphicsDevice device, Effect cloudsEffect)
    {
        _device = device;
        _effect = cloudsEffect;
        RenderTarget2D Target() => new(device, Cells, Cells * CloudLayers.MaxVolumetricLayers, false, SurfaceFormat.HalfVector4,
            DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        _down = Target();
        _up = Target();
        _base = Target();
        _targets[0] = new RenderTargetBinding(_down);
        _targets[1] = new RenderTargetBinding(_up);
        _targets[2] = new RenderTargetBinding(_base);
    }

    /// <summary>Incremented on every rebuild of the map (the image-based lighting rebuilds its environment with it).</summary>
    public int Version { get; private set; }

    /// <summary>The layers the CPU column and the map are solved for (set by the cloud renderer).</summary>
    public CloudLayers? Layers
    {
        get => _layers;
        set => _layers = value;
    }

    /// <summary>Weather-space position of the camera (render x east, z south; <see cref="CloudRenderer.WeatherOrigin"/>).</summary>
    public Vec3d CameraWeather { get; set; }

    /// <summary>Simulation time the layers' fields have drifted to, s.</summary>
    public double Time { get; set; }

    /// <summary>
    /// Clear-atmosphere sun illuminance, lux, at an altitude (m MSL) for a sun elevation (rad); null = the camera's
    /// <see cref="RenderContext.SunColor"/> at every altitude.
    /// </summary>
    public Func<double, double, Vector3>? SunIlluminance { get; set; }

    /// <summary>
    /// Share of the sun's beam the layers above the camera let through at its column (area mean; 1 without clouds), from
    /// the last <see cref="ApplyAmbient"/>: how much direct sun the rain and snow around the camera catch.
    /// </summary>
    public float BeamShareAtCamera { get; private set; } = 1f;

    /// <summary>Diffuse reflectance of the ground under the layers (the sky model's mean ground albedo).</summary>
    public static double GroundAlbedo => SkyLighting.GroundAlbedo;

    /// <summary>
    /// Solves the column at a weather-space horizontal position (east, north, m) for this frame's sun and clear sky
    /// into <paramref name="fluxes"/> (top-down, one per volumetric layer) and returns the beam and the diffuse light
    /// reaching the ground (horizontal fluxes, pre-exposed). Zero layers: the clear sky.
    /// </summary>
    public (Rgb Beam, Rgb Diffuse, int Count) Solve(RenderContext ctx, double east, double north, Span<ColumnFluxes> fluxes)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var sky = ToRgb(ctx.ClearSkyAmbient) * Math.PI;
        double mu0 = ctx.SunDirection.Y;
        if (_layers is not { } layers || layers.Volumetric.Length == 0)
            return (ToRgb(ctx.SunColor) * Math.Max(mu0, 0), sky, 0);
        int n = layers.Column(east, north, Time, _column);
        _mu0 = mu0;
        double elevation = Math.Asin(Math.Clamp(mu0, -1, 1));
        for (int i = 0; i < n; i++)
        {
            double top = layers.Volumetric[n - 1 - i].TopMsl;
            _beamTop[i] = SunIlluminance is { } sun
                ? ToRgb(sun(top, elevation)) * ctx.PreExposure
                : ToRgb(ctx.SunColor);
        }
        var (beam, diffuse) = CloudColumnTransport.Solve(_column.AsSpan(0, n), _beamTop.AsSpan(0, n), sky, mu0, GroundAlbedo, fluxes);
        _solvedSky = sky;
        _solvedDiffuse = diffuse;
        return (beam, diffuse, n);
    }

    /// <summary>
    /// The camera's column as the last <see cref="ApplyAmbient"/> solved it, for the capture audit: each layer (top down)
    /// as genus, vertical optical depth of its cloudy part and local coverage. Diagnostics only (allocates).
    /// </summary>
    public string DescribeCameraColumn()
    {
        if (_layers is not { Volumetric.Length: > 0 } layers)
            return "clear";
        var cam = CameraWeather;
        int n = layers.Column(cam.X, -cam.Z, Time, _column);
        var text = new System.Text.StringBuilder();
        for (int i = 0; i < n; i++)
        {
            var type = layers.Volumetric[n - 1 - i].Type;
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{(i > 0 ? "; " : "")}{type} τ {_column[i].OpticalDepth:0.0} c {_column[i].Coverage:0.00} beam at top {_beamTop[i].Luminance:0}");
        }
        double top = _solvedSky.Luminance + (n > 0 ? _beamTop[0].Luminance * Math.Max(_mu0, 0) : 0);
        text.Append(System.Globalization.CultureInfo.InvariantCulture,
            $"; μ0 {_mu0:0.000}; diffuse at the ground / light on the top {_solvedDiffuse.Luminance / Math.Max(top, 1e-30):0.000} (beam share of the top {(top > 0 ? 1 - _solvedSky.Luminance / top : 0):0.00})");
        return text.ToString();
    }

    /// <summary>
    /// The light under the clouds at the camera's column, for the whole scene (call after <see cref="SkyLighting.Update"/>
    /// and once the layers are set): <see cref="RenderContext.SkyAmbient"/> (the diffuse light falling at the camera's
    /// altitude, E↓/π), <see cref="RenderContext.GroundAmbient"/> (the ground lit by the beam and the diffuse light that
    /// reach it) and <see cref="RenderContext.DiffuseHorizontalIlluminance"/> (lux, the exposure meter's diffuse part).
    /// </summary>
    public void ApplyAmbient(RenderContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (_layers is not { Volumetric.Length: > 0 } layers)
        {
            BeamShareAtCamera = 1f;
            return;
        }
        var cam = CameraWeather;
        var (beam, ground, n) = Solve(ctx, cam.X, -cam.Z, _fluxes);
        // The diffuse light falling at the camera's altitude: the clear sky above the stack, the light leaving the base
        // of the lowest layer above the camera, or, inside a layer, between the light onto its top and out of its base;
        // and the share of the beam left there.
        var down = ToRgb(ctx.ClearSkyAmbient) * Math.PI;
        double beamShare = 1;
        var volumetric = layers.Volumetric;
        for (int i = 0; i < n; i++)
        {
            var layer = volumetric[n - 1 - i];
            var f = _fluxes[i];
            var below = i + 1 < n ? _fluxes[i + 1].DownTop : ground;
            double shareBelow = i + 1 < n ? _fluxes[i + 1].BeamTransmittanceAbove : BeamShareBelow(i);
            if (ctx.CameraAltitude >= layer.TopMsl)
                break;
            if (ctx.CameraAltitude >= layer.BaseMsl)
            {
                double h = (ctx.CameraAltitude - layer.BaseMsl) / layer.Thickness;
                down = below + (f.DownTop - below) * h;
                beamShare = shareBelow + (f.BeamTransmittanceAbove - shareBelow) * h;
                break;
            }
            down = below;
            beamShare = shareBelow;
        }
        BeamShareAtCamera = (float)beamShare;
        float p = MathF.Max(ctx.PreExposure, 1e-30f);
        ctx.SkyAmbient = ToVector(down * (1 / Math.PI));
        ctx.GroundAmbient = ToVector((beam + ground) * (GroundAlbedo / Math.PI));
        ctx.DiffuseHorizontalIlluminance = (float)(down.Luminance / p);
    }

    /// <summary>
    /// Rebuilds the map when it is due (every <see cref="RebuildInterval"/> frames, or new layers). The cloud effect's
    /// layer, sun-table and frame parameters must be set for this frame (<see cref="CloudRenderer"/> does it first).
    /// Changes the render target.
    /// </summary>
    public void Update(RenderContext ctx, Vector4 skyAndAlbedo)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (_layers is not { Volumetric.Length: > 0 } layers)
        {
            _valid = false;
            _builtLayers = null;
            return;
        }
        if (_valid && ReferenceEquals(layers, _builtLayers) && ++_framesSinceBuild < RebuildInterval)
            return;
        _framesSinceBuild = 0;
        _builtLayers = layers;

        // Cell (0, 0)'s centre in weather space, snapped to whole cells so the map does not swim as the camera moves.
        var cam = CameraWeather;
        double first = -(Cells / 2) + 0.5;
        _builtOrigin = new Vec3d((Math.Floor(cam.X / CellSize) + first) * CellSize, 0, (Math.Floor(cam.Z / CellSize) + first) * CellSize);
        SetGeometry(layers);
        var p = _effect.Parameters;
        ApplyParameters(_effect, valid: true);
        p["ColumnSky"]?.SetValue(skyAndAlbedo);
        _device.SetRenderTargets(_targets);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _effect.CurrentTechnique = _effect.Techniques["Column"];
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawUserPrimitives(PrimitiveType.TriangleList, FullScreen, 0, 1);
        }
        _valid = true;
        Version++;
    }

    /// <summary>
    /// Sets the <c>CLOUD_COLUMN_CONSTANTS</c> and <c>CLOUD_COLUMN_RESOURCES</c> of <c>Atmosphere/CloudColumnDecl.hlsli</c>
    /// on an effect, relative to the current <see cref="CameraWeather"/>.
    /// </summary>
    public void ApplyParameters(Effect effect) => ApplyParameters(effect, _valid);

    private void ApplyParameters(Effect effect, bool valid)
    {
        ArgumentNullException.ThrowIfNull(effect);
        var p = effect.Parameters;
        var cam = CameraWeather;
        p["ColumnLayerGeom"]?.SetValue(_geom);
        p["ColumnLayerTint"]?.SetValue(_tint);
        p["ColumnParams"]?.SetValue(new Vector4(1f / CellSize, Cells, CloudLayers.MaxVolumetricLayers, _layers?.Volumetric.Length ?? 0));
        p["ColumnOrigin"]?.SetValue(new Vector4((float)(_builtOrigin.X - cam.X), (float)(_builtOrigin.Z - cam.Z), valid ? 1f : 0f, 0f));
        p["ColumnDownTexture"]?.SetValue(_down);
        p["ColumnUpTexture"]?.SetValue(_up);
        p["ColumnBaseTexture"]?.SetValue(_base);
    }

    // The beam share under layer i of the last solved column (top down): what it lets through of what reached its top.
    private double BeamShareBelow(int i)
    {
        var layer = _column[i];
        double c = Math.Clamp(layer.Coverage, 0, 1);
        var slab = CloudColumnTransport.Slab(layer.OpticalDepth, Math.Max(_mu0, 1e-3));
        return _fluxes[i].BeamTransmittanceAbove * (1 - c + c * slab.Direct);
    }

    private void SetGeometry(CloudLayers layers)
    {
        var volumetric = layers.Volumetric;
        for (int i = 0; i < _geom.Length; i++)
        {
            _geom[i] = i < volumetric.Length
                ? new Vector4((float)volumetric[i].BaseMsl, (float)volumetric[i].TopMsl, (float)layers.VerticalOpticalDepth(i),
                    (float)CloudColumnRadianceField.CloudSize(volumetric[i].Type))
                : new Vector4(1e6f, 1e6f + 1, 0f, 0f);
            var tint = CloudColumnTransport.TransmissionTint(_geom[i].Z);
            _tint[i] = new Vector4((float)tint.R, (float)tint.G, (float)tint.B, 1f);
        }
    }

    private static readonly VertexPositionTexture[] FullScreen =
    [
        new(new Vector3(-1, 1, 0), new Vector2(0, 0)),
        new(new Vector3(3, 1, 0), new Vector2(2, 0)),
        new(new Vector3(-1, -3, 0), new Vector2(0, 2)),
    ];

    private static Rgb ToRgb(Vector3 v) => new(v.X, v.Y, v.Z);

    private static Vector3 ToVector(Rgb c) => new((float)c.R, (float)c.G, (float)c.B);

    /// <inheritdoc />
    public void Dispose()
    {
        _down.Dispose();
        _up.Dispose();
        _base.Dispose();
    }
}
