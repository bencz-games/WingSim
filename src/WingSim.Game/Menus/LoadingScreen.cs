using Microsoft.Xna.Framework;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;

namespace WingSim.Game.Menus;

/// <summary>
/// Shown while a flight loads on a worker thread (the window keeps rendering): the aircraft and where it is
/// going, a progress bar with the current stage, and a rotating tip. Drawn over the last frame, blurred.
/// </summary>
internal sealed class LoadingScreen(ISimulatorShell shell, UiContext ui)
{
    private static readonly string[] Tips =
    [
        "Esc opens the pause menu: change time and weather, reposition, or pick another aircraft without leaving the flight.",
        "Every key and joystick axis can be reassigned in Settings → Controls, with deadzone, expo and inversion per axis.",
        "Density altitude rules a hot-and-high take-off: try the Hot & high weather preset at a high airport.",
        "The take-off configuration warning sounds when flaps, trim, speedbrake or parking brake are wrong for take-off.",
        "H toggles the flight-data overlay; C cycles the chase, tail, cockpit and orbit cameras.",
        "Runway condition matters: on compacted snow (RWYCC 3–4) the stopping distance grows by half.",
    ];

    private float _shown;
    private float _tipTime;

    public void Draw()
    {
        var b = ui.Batch;
        var size = b.Size;
        var screen = new UiRect(0, 0, size.X, size.Y);
        b.Glass(screen, UiTheme.GlassTintDeep, 0.55f, 0);
        b.FillGradient(screen, new Color(4, 8, 16, 120), new Color(4, 8, 16, 220), 0);
        ui.Block(screen);

        var setup = shell.Setup;
        var progress = shell.Progress;
        float target = (float)progress.Fraction;
        _shown += (target - _shown) * (1 - MathF.Exp(-ui.Dt * 6));
        if (target < _shown - 0.2f)
            _shown = target;

        const float w = 620;
        float x = size.X * 0.5f - w * 0.5f;
        float y = size.Y * 0.5f - 170;
        var entry = AircraftCatalog.Find(shell.Aircraft, setup.AircraftId);
        if (shell.ThumbnailOf(setup.AircraftId) is { } thumb)
        {
            var image = new UiRect(size.X * 0.5f - 160, y - 200, 320, 180);
            b.Shadow(image.Offset(0, 8), new Color(0, 0, 0, 120), 14, 24);
            b.Image(thumb, image, Color.White, 14);
            b.StrokeRect(image, UiTheme.PanelBorder, 14, 1);
        }
        ui.Caption(new UiRect(x, y, w, 18), shell.InFlight ? "Preparing" : "Preparing your flight", UiTheme.AccentBright, TextAlign.Center);
        ui.Label(new UiRect(x, y + 24, w, 52), entry?.Name ?? setup.AircraftId, UiTheme.Display, UiTheme.Text, UiTheme.Strong, TextAlign.Center);
        var text = ui.Text;
        ReadOnlySpan<char> where = setup.Start switch
        {
            StartKind.Parking => text.Concat(setup.ParkingName ?? "Stand", " — engines running"),
            StartKind.Approach => text.Concat(text.Number(setup.ApproachDistanceNm, "0.#", "NM"), " final, runway ", setup.RunwayDesignator),
            StartKind.Cruise => text.Concat("Cruise over the field, heading ", text.Number(setup.Runway?.HeadingDeg ?? 0, "000", "°")),
            _ => text.Concat("Runway ", setup.RunwayDesignator, " — ready for take-off"),
        };
        ui.LabelFit(new UiRect(x, y + 82, w, 24), text.Concat(setup.Airport.Ident, "  ·  ", setup.Airport.Name, text.Concat("  ·  ", where)),
            UiTheme.Body, UiTheme.TextSecondary, UiTheme.Regular, TextAlign.Center);

        var bar = new UiRect(x, y + 136, w, 6);
        ui.ProgressBar(bar, _shown);
        ui.LabelFit(new UiRect(x, bar.Bottom + 10, w - 60, 20), progress.Stage, UiTheme.Small, UiTheme.TextSecondary);
        ui.Label(new UiRect(x, bar.Bottom + 10, w, 20), text.Number(_shown * 100, "0", "%"), UiTheme.Small, UiTheme.Text, UiTheme.Medium, TextAlign.End);

        _tipTime += ui.Dt;
        int tip = (int)(_tipTime / 7) % Tips.Length;
        float tipFade = Math.Clamp(Math.Min(_tipTime % 7, 7 - _tipTime % 7) * 2, 0, 1);
        var tipRect = new UiRect(size.X * 0.5f - 330, size.Y - 150, 660, 70);
        b.PushOpacity(tipFade);
        b.Icon(Icons.Info, new Vector2(tipRect.X + 12, tipRect.Y + 11), 18, UiTheme.AccentBright);
        ui.Paragraph(new UiRect(tipRect.X + 32, tipRect.Y, tipRect.W - 32, 0), Tips[tip], UiTheme.Small + 0.5f, UiTheme.TextSecondary, 3);
        b.PopOpacity();
    }
}
