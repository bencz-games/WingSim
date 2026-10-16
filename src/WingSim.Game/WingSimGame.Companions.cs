using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;

namespace WingSim.Game;

/// <summary>
/// Parked companions (<c>--parked</c>): other packages standing next to the flown aircraft, so their sizes can be
/// compared on the same apron or runway under the same light and camera. Each one is loaded like the flown aircraft,
/// settled once on its own gear (attitude, strut and tyre compression from its physics, gear legs posed by its
/// animations) and then drawn as a static object: it is not simulated afterwards.
/// </summary>
public sealed partial class WingSimGame
{
    /// <summary>Wingtip clearance between abeam companions, m (ICAO Annex 14 3.13.6: 7.5 m for code D–F stands).</summary>
    private const double CompanionWingtipClearance = 7.5;

    /// <summary>Distance from one companion's tail to the next one's nose in the trail layout, m.</summary>
    private const double CompanionTrailGap = 15;

    private sealed class Companion(LoadedAircraft loaded)
    {
        public LoadedAircraft Loaded { get; } = loaded;
        public Matrix ModelToRender;
        public Matrix PreviousModelToRender;
        public bool HasPrevious;
    }

    private readonly List<Companion> _companions = [];

    /// <summary>Loads and places the <c>--parked</c> packages around the flown aircraft (after it has been placed).</summary>
    private void LoadCompanions()
    {
        if (_options.Parked.Count == 0 || _aircraft is null || _model is null)
            return;
        var state = _aircraft.State;
        var cg = Wgs84.EcefToGeodetic(state.PositionEcef);
        var frame = new LocalTangentFrame(cg);
        var forward = frame.EcefToEnu * state.BodyToEcef.Rotate(Vec3d.UnitX);
        double heading = Math.Atan2(forward.X, forward.Y);
        var (sinH, cosH) = Math.SinCos(heading);
        // Nose of the flown aircraft (the datum lies ahead of the CG by −Cg.X), on the ground plane of its CG.
        double noseAhead = -_aircraft.FlightModel.Mass.Cg.X;
        double previousHalfSpan = HalfSpan(_model.Bounds), right = 0, ahead = noseAhead;
        foreach (string id in _options.Parked)
        {
            var loaded = LoadAircraft(id);
            var entity = loaded.Entity;
            entity.FlightModel.Ground = _gameWorld.Ground;
            BindAvionicsEnvironment(entity);
            double halfSpan = HalfSpan(loaded.Model.Bounds);
            double cgBehindNose = -entity.FlightModel.Mass.Cg.X;
            if (_options.ParkedLayout == "trail")
                ahead += CompanionTrailGap + ModelLength(loaded.Model.Bounds); // its tail 15 m ahead of the previous nose
            else
                right += previousHalfSpan + CompanionWingtipClearance + halfSpan;
            double along = (_options.ParkedLayout == "trail" ? ahead : noseAhead) - cgBehindNose;
            var east = sinH * along + cosH * right;
            var north = cosH * along - sinH * right;
            var position = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(east, north, 0)));
            entity.PlaceOnGround(position, heading);
            if (entity.Instance.Variables.TryResolve("controls.parking_brake", out var parking))
                entity.Instance.Variables[parking] = 1;
            loaded.Animator?.Apply(0);
            loaded.Instance.UpdateTransforms();
            loaded.Instance.CapturePreviousPose();
            _companions.Add(new Companion(loaded));
            previousHalfSpan = halfSpan;
            Console.WriteLine($"Parked {entity.Package.Manifest.Name}: {(_options.ParkedLayout == "trail" ? $"{along:0.0} m ahead" : $"{right:0.0} m right")} of the flown aircraft");
        }
    }

    /// <summary>Half the wing span of a glTF model (model X = span).</summary>
    private static double HalfSpan(BoundingBox modelBounds) => (modelBounds.Max.X - modelBounds.Min.X) * 0.5;

    /// <summary>Overall length of a glTF model (model Z = forward).</summary>
    private static double ModelLength(BoundingBox modelBounds) => modelBounds.Max.Z - modelBounds.Min.Z;

    /// <summary>This frame's model → camera-relative render transform of every companion (as for the flown aircraft).</summary>
    private void UpdateCompanionTransforms()
    {
        foreach (var c in _companions)
        {
            var state = c.Loaded.Entity.State;
            var cg = c.Loaded.Entity.FlightModel.Mass.Cg;
            if (c.HasPrevious)
                c.PreviousModelToRender = c.ModelToRender;
            c.ModelToRender = Frames.ModelToBody
                              * Matrix.CreateTranslation(new Vector3((float)-cg.X, (float)-cg.Y, (float)-cg.Z))
                              * _space.BodyToRender(state.BodyToEcef)
                              * Matrix.CreateTranslation(_render.Relative(_space.ToRender(state.PositionEcef)));
            if (!c.HasPrevious)
                c.PreviousModelToRender = c.ModelToRender;
            c.HasPrevious = true;
        }
    }

    private void DrawCompanionsOpaque()
    {
        foreach (var c in _companions)
            _modelRenderer.DrawOpaque(c.Loaded.Instance, c.ModelToRender);
    }

    private void DrawCompanionsTransparent()
    {
        foreach (var c in _companions)
            _modelRenderer.DrawTransparent(c.Loaded.Instance, c.ModelToRender);
    }

    private void DrawCompanionShadows(Matrix lightViewProjection, bool interior)
    {
        foreach (var c in _companions)
            _modelRenderer.DrawShadowCaster(c.Loaded.Instance, c.ModelToRender, lightViewProjection, interior);
    }

    private void DrawCompanionMotionVectors(RenderContext ctx, Texture2D sceneDepth)
    {
        foreach (var c in _companions)
            _modelRenderer.DrawMotionVectors(c.Loaded.Instance, c.ModelToRender, c.PreviousModelToRender, ctx, sceneDepth);
    }

    /// <summary>Grows a lighting focus sphere (camera-relative render space) to hold every companion too.</summary>
    private (Vector3 Centre, float Radius) IncludeCompanions(Vector3 centre, float radius)
    {
        foreach (var c in _companions)
        {
            var b = c.Loaded.Model.Bounds;
            var other = Vector3.Transform((b.Min + b.Max) * 0.5f, c.ModelToRender);
            float otherRadius = (b.Max - b.Min).Length() * 0.55f;
            var d = other - centre;
            float distance = d.Length();
            if (distance + otherRadius <= radius)
                continue;
            if (distance + radius <= otherRadius)
            {
                (centre, radius) = (other, otherRadius);
                continue;
            }
            float grown = (distance + radius + otherRadius) * 0.5f;
            centre += d / MathF.Max(distance, 1e-3f) * (grown - radius);
            radius = grown;
        }
        return (centre, radius);
    }

    private void DisposeCompanions()
    {
        foreach (var c in _companions)
            c.Loaded.Dispose();
        _companions.Clear();
    }
}
