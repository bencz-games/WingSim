using Microsoft.Xna.Framework;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.World.Terrain.Layers;

namespace WingSim.Game;

public sealed partial class WingSimGame
{
    /// <summary>
    /// Colour of city light in linear Rec.709 at unit luminance: the terrain's lamp mix (W2, TerrainLayeredPS.fxh),
    /// two thirds high-pressure sodium (2.40, 0.68, 0.02) and one third 4000 K LED (1.414, 0.924, 0.533), xy ≈
    /// (0.47, 0.40), on the Planckian locus near 2400 K. (It was (1.34, 0.94, 0.56), documented as 3000 K but a 4200 K
    /// white, which made the skyglow and the city-lit cloud bases olive-grey next to the sodium-orange ground.)
    /// </summary>
    private static readonly Vector3 CityLightColour = new(2.071f, 0.761f, 0.191f);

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
