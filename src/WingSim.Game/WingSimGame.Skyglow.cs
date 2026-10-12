using Microsoft.Xna.Framework;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.World.Terrain.Layers;

namespace WingSim.Game;

public sealed partial class WingSimGame
{
    /// <summary>
    /// Colour of city light in linear Rec.709 at unit luminance: a mix of high-pressure sodium and 3000–4000 K
    /// LED street lighting, as a 3000 K source (Falchi et al. 2016 give 2700–3500 K for South American cities).
    /// </summary>
    private static readonly Vector3 CityLightColour = new(1.34f, 0.94f, 0.56f);

    private readonly SkyglowModel _skyglow = new(NightLightField.GridSize * NightLightField.GridSize);

    /// <summary>
    /// The night-light field's cities in the sky (skyglow, <see cref="SkyglowModel"/>) and under the clouds: the ground
    /// radiance the cloud bases, fog and the aircraft's belly see includes the lit city below.
    /// </summary>
    private void UpdateSkyglow(RenderContext ctx)
    {
        double sunDeg = _skyLighting.SunElevation * MathUtil.RadToDeg;
        double on = NightLightField.LightsOn(sunDeg);
        if (_gameWorld.NightLights is not { ValidCells: > 0 } field || on <= 0)
        {
            ctx.SkyglowColor = Vector3.Zero;
            return;
        }
        var cp = ctx.CameraPosition;
        var camera = Wgs84.EcefToGeodetic(_space.Anchor.LocalToEcef(new Vec3d(cp.X, -cp.Z, cp.Y)));
        double north = (camera.LatitudeDegrees - field.CentreLatitude) * MathUtil.DegToRad * Wgs84.SemiMajorAxis;
        double east = (camera.LongitudeDegrees - field.CentreLongitude) * MathUtil.DegToRad * Wgs84.SemiMajorAxis
                      * Math.Cos(camera.Latitude);
        double ground = _gameWorld.IsReal ? _gameWorld.FieldElevation : 0;
        _skyglow.Request(field.Luminance, NightLightField.GridSize, field.CellMetres, field.Version,
                         east, north, camera.Height - ground, ctx.FogDensity, ctx.FogHeight);
        _skyglow.Step();
        var colour = CityLightColour * (float)(on * ctx.PreExposure);
        var p = _skyglow.Profile;
        ctx.SkyglowColor = _skyglow.Version > 0 ? colour : Vector3.Zero;
        ctx.SkyglowLow = new Vector4(p[0], p[1], p[2], p[3]);
        ctx.SkyglowHigh = new Vector4(p[4], p[5], p[6], p[7]);
        var lobe = _skyglow.LobeDirection;
        ctx.SkyglowLobe = new Vector4(lobe.East, 0, -lobe.North, _skyglow.LobeGain); // render axes: x east, z south
        ctx.GroundAmbient += colour * (float)field.MeanWithin(8_000);
    }
}
