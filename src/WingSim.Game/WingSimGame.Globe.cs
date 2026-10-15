using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.IO;
using WingSim.Engine.Globe;
using WingSim.Environment.Celestial;
using WingSim.Game.Menus;

namespace WingSim.Game;

// The flight setup's globe (Location tab): while it is on screen the game renders it instead of the 3D preview of the
// aircraft at the airport (WingSimGame.Draw), into the menu's backdrop target, and the menus draw its labels and the
// airport close-up over it. The renderer and its imagery are created the first time the globe is shown and kept.
public sealed partial class WingSimGame
{
    private GlobeImagery? _globeImagery;
    private GlobeRenderer? _globeRenderer;
    private GlobeMarkerLayout? _globeMarkers;
    private float _globeTime;
    private bool _globeWasShown;

    /// <summary>The globe is on screen (the flight setup's Location tab).</summary>
    private bool GlobeShown => _mode == Mode.Setup && _menus.GlobeVisible;

    /// <summary>Renders the globe into the menu backdrop for this frame's view.</summary>
    private void DrawGlobe(float dt)
    {
        if (_globeRenderer is null)
        {
            _globeImagery = new GlobeImagery(GraphicsDevice, DataPaths.Scenery, Path.Combine(DataPaths.Cache, "globe"), Console.WriteLine);
            _globeRenderer = new GlobeRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Globe"), _globeImagery);
        }
        _globeTime += dt;
        var globe = _menus.Globe;
        float scale = UiScale(OutputHeight);
        var panel = SetupScreen.PanelRect(new Vector2(OutputWidth / scale, OutputHeight / scale));
        globe.Advance(dt, OutputWidth, OutputHeight, panel.Right * scale);
        if (globe.Layout is { } layout && !ReferenceEquals(layout, _globeMarkers))
        {
            _globeRenderer.SetMarkers(layout);
            _globeMarkers = layout;
        }
        var target = _backdrop.SceneTarget(OutputWidth, OutputHeight);
        GraphicsDevice.SetRenderTarget(target);
        _frame.Profiler?.Begin(Engine.Graphics.GpuSection.Globe);
        _globeRenderer.Draw(globe.View, globe.DrawState(SunPosition.DirectionEcef(_utc), _globeTime));
        _frame.Profiler?.End(Engine.Graphics.GpuSection.Globe);
        _backdrop.Process(_offscreen);
    }

    private void DisposeGlobe()
    {
        _globeRenderer?.Dispose();
        _globeImagery?.Dispose();
    }
}
