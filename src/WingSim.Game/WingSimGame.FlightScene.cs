using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Lighting;
using WingSim.Environment.Surface;
using WingSim.World.Airports;

namespace WingSim.Game;

public sealed partial class WingSimGame
{
    /// <summary>
    /// The world as the frame renderer sees it (<see cref="IFrameScene"/>): which passes draw what — pavement, terrain,
    /// city, buildings, furniture, the aircraft and its companions, the aeronautical lights — plus the lighting focus,
    /// per-frame constants and the pavement wetness. Kept apart from the application class so the scene can be hosted
    /// by another executable without the game's lifecycle; it reads the session's current objects
    /// (world, aircraft model, scenery) from the game that owns them.
    /// </summary>
    private sealed class FlightScene(WingSimGame game) : IFrameScene
    {
        /// <inheritdoc />
        public void DrawOpaque(RenderContext ctx)
        {
            var profiler = game._frame.Profiler;
            game._pavement!.Wetness = RunwayWetness();
            if (game._airportLights is not null)
            {
                game._airportLights.Wetness = game._pavement.Wetness; // the lights' reflections in the water film
                game._airportLights.Glare = game._frame.LightGlare;   // and their halos, as the aircraft's lamps'
                game._airportLights.ExposureBias = game._frame.Settings.ExposureBias;
            }
            float brightness = (float)AirportLightingControl.Brightness(game._airportLighting, game._skyLighting.SunElevation);
            game._pavement.Floodlights = brightness > 0 ? 1 : 0; // apron floodlights: switched with the aerodrome lighting
            profiler?.Begin(GpuSection.Pavement);
            game._scenery!.DrawPavement(ctx); // first: the terrain under it is dropped (stencil on the flat ground, airport map on the globe)
            profiler?.End(GpuSection.Pavement);
            game._pavement.CountFragments(ctx, game._scenery.Airports); // --pavement-pixels only, outside the timed section
            game._gameWorld.DrawTerrain(ctx);
            if (game._gameWorld.City is { } city)
            {
                city.LocalLightReach = game._gameWorld.Globe?.LocalLightReach ?? default;
                city.Draw(ctx);
            }
            profiler?.Begin(GpuSection.Buildings);
            game._scenery.DrawBuildings(ctx);
            profiler?.End(GpuSection.Buildings);
            game._scenery.Furniture.Lit = brightness > 0;
            profiler?.Begin(GpuSection.Furniture);
            game._scenery.DrawFurniture(ctx);
            profiler?.End(GpuSection.Furniture);
            profiler?.Begin(GpuSection.Aircraft);
            if (game._instance is not null)
                game._modelRenderer.DrawOpaque(game._instance, game._modelToRender);
            game.DrawCompanionsOpaque();
            game._colorChecker?.Draw(game._modelRenderer, ctx);
            profiler?.End(GpuSection.Aircraft);

            // The aeronautical lights' reflections in a wet pavement, once the opaque scene is complete (they test against its
            // linear depth; this binds the colour target alone). The lights themselves come after the resolve
            // (FrameRenderer.ResolvedLights).
            profiler?.Begin(GpuSection.AirportLights);
            game._scenery.DrawLights(ctx, game._frame.Targets, brightness);
            profiler?.End(GpuSection.AirportLights);
        }

        /// <summary>
        /// Visual wetness of the pavements (0 dry … 1 flooded) from the reported runway condition (weather
        /// snapshot) or the gear's runway-condition inputs (<c>runway.rwycc</c>, <c>runway.contaminant_depth_mm</c>),
        /// whichever is wetter.
        /// </summary>
        private float RunwayWetness()
        {
            if (game._aircraft is null)
                return WetnessOf(game._weatherApplied.RunwayCondition.Contaminant);
            var bus = game._aircraft.Instance.Variables;
            float wet = 0f;
            if (bus.TryResolve("weather.runway_contaminant", out var contaminant))
                wet = WetnessOf((RunwayContaminant)(int)bus[contaminant]);
            // The condition the airport under the aircraft reports, or a bus override (scripts, tests).
            var airport = game._gameWorld.Airports.ConditionAt(game._aircraft.State.PositionEcef);
            double depthMm = airport.ContaminantDepthMm;
            if (bus.TryResolve("runway.contaminant_depth_mm", out var depth))
                depthMm = Math.Max(depthMm, bus[depth]);
            if (depthMm > 0)
                wet = Math.Max(wet, (float)Math.Clamp(0.5 + depthMm / 6.0, 0, 1)); // 3 mm = standing water
            double rwyccValue = airport.Rwycc;
            if (bus.TryResolve("runway.rwycc", out var rwycc))
                rwyccValue = Math.Min(rwyccValue, bus[rwycc]);
            if (rwyccValue < 6)
                wet = Math.Max(wet, 0.5f);
            return Math.Max(wet, (float)(game._weather?.Snapshot.Medium.SurfaceWetness ?? 0)); // rain, melting snow, fog drip
        }

        private static float WetnessOf(RunwayContaminant contaminant) => contaminant switch
        {
            RunwayContaminant.Wet or RunwayContaminant.SlipperyWet => 0.5f,
            RunwayContaminant.StandingWater => 1f,
            RunwayContaminant.Slush => 0.8f,
            _ => 0f,
        };

        // ---- Lighting passes (workstream R2) -------------------------------------------------------------

        /// <inheritdoc />
        public LightingFocus? GetLightingFocus(RenderContext ctx)
        {
            if (game._model is null)
                return null;
            // Bounding sphere of the rest-pose model, with 10 % margin for wing flex, gear and surfaces.
            var bounds = game._model.Bounds;
            var center = Vector3.Transform((bounds.Min + bounds.Max) * 0.5f, game._modelToRender);
            float radius = (bounds.Max - bounds.Min).Length() * 0.55f;
            (center, radius) = game.IncludeCompanions(center, radius);
            var cg = game._pose.CgRender;
            float groundY = ctx.Relative(new Vec3d(cg.X, game._gameWorld.GroundRenderY(game._space, cg), cg.Z)).Y; // ground below the aircraft
            return new LightingFocus(center, radius, groundY);
        }

        /// <inheritdoc />
        public void BeginFrame(RenderContext ctx)
        {
            game._modelRenderer.BeginFrame(ctx);
            if (game._gameWorld.Layers is { } layers) // W2: the sea state follows the weather's surface wind
            {
                var cp = ctx.CameraPosition;
                var camera = Wgs84.EcefToGeodetic(game._space.Anchor.LocalToEcef(new Vec3d(cp.X, -cp.Z, cp.Y)));
                var surfaceWind = game._weatherApplied.SurfaceWind;
                double towards = (surfaceWind.FromDirectionDeg + 180) * Math.PI / 180, speed = surfaceWind.SpeedKt * WingSim.Core.Units.Units.KnotsToMps;
                layers.Wind = new Vector2((float)(Math.Sin(towards) * speed), (float)(Math.Cos(towards) * speed));
                layers.Latitude = camera.LatitudeDegrees;
                layers.Time = ctx.Time;
                game._gameWorld.NightLights?.Update(camera.LatitudeDegrees, camera.LongitudeDegrees); // skyglow sources around the camera
            }
            if (game._scenery is { } scenery) // W3: the windsocks follow the weather's surface wind
            {
                scenery.Furniture.WindFrom = game._weatherApplied.SurfaceWind.FromDirectionDeg * Math.PI / 180;
                scenery.Furniture.WindKnots = game._weatherApplied.SurfaceWind.SpeedKt;
            }
            game._gameWorld.Prepare(ctx); // terrain streaming + LOD selection (W1), before the depth pre-pass
        }

        /// <inheritdoc />
        public bool DrawShadowCasters(RenderContext ctx, in ShadowCasterPass pass)
        {
            // The city's buildings cast into the view cascades; the flat ground casts nothing; the aircraft casts into
            // the focus map and the local lights' maps (those without the parts inside its hull, which they see from outside).
            if (pass.Kind == ShadowCascadeKind.View)
                return game._gameWorld.City?.DrawShadowCasters(ctx, pass, game._frame.Lighting.ShadowDistance) ?? false;
            if (game._instance is null)
                return false;
            bool interior = pass.Kind != ShadowCascadeKind.Local;
            game._modelRenderer.DrawShadowCaster(game._instance, game._modelToRender, pass.ViewProjection, interior);
            game.DrawCompanionShadows(pass.ViewProjection, interior);
            return true;
        }

        /// <inheritdoc />
        public void DrawDepthPrepass(RenderContext ctx)
        {
            game._gameWorld.DrawTerrainPrepass(ctx);
            game._gameWorld.City?.DrawPrepass(ctx);
            game._scenery!.DrawPavementPrepass(ctx);
            game._modelRenderer.Pass = ModelPass.DepthPrepass;
            game._scenery.DrawBuildings(ctx);
            game._scenery.DrawFurniture(ctx);
            if (game._instance is not null)
                game._modelRenderer.DrawOpaque(game._instance, game._modelToRender);
            game.DrawCompanionsOpaque();
            game._colorChecker?.Draw(game._modelRenderer, ctx);
            game._modelRenderer.Pass = ModelPass.Shaded;
        }
        // ---- End of lighting passes ------------------------------------------------------------------------

        /// <inheritdoc />
        public void DrawTransparent(RenderContext ctx)
        {
            if (game._instance is not null)
                game._modelRenderer.DrawTransparent(game._instance, game._modelToRender);
            game.DrawCompanionsTransparent();
        }

        /// <inheritdoc />
        public void DrawMotionVectors(RenderContext ctx, Texture2D sceneDepth)
        {
            if (game._instance is not null)
                game._modelRenderer.DrawMotionVectors(game._instance, game._modelToRender, game._previousModelToRender, ctx, sceneDepth);
            game.DrawCompanionMotionVectors(ctx, sceneDepth);
        }
    }
}
