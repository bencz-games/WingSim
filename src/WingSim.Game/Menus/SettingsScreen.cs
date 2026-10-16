using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using WingSim.Engine.Graphics.Post;
using WingSim.Engine.Input.Bindings;
using WingSim.Engine.Settings;
using WingSim.Engine.UI.Core;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;

namespace WingSim.Game.Menus;

/// <summary>
/// Settings overlay, persisted to the user's settings.json: graphics (anti-aliasing, render scale, cloud and
/// shadow quality, VSync, display mode, resolution), controls (key/button binding editor, joystick axes with
/// deadzone, expo, sensitivity and inversion and a live response curve), units, sound (master and category volumes,
/// compressor, sound in the pause menu) and the interface.
/// </summary>
internal sealed class SettingsScreen
{
    private static readonly string[] PageNames = ["Graphics", "Controls", "Units", "Sound", "Interface"];
    private static readonly char[] PageIcons = [Icons.Monitor, Icons.Gamepad, Icons.Straighten, Icons.VolumeUp, Icons.DisplaySettings];
    private static readonly string[] AaNames = ["TAA", "SMAA", "FXAA", "Off"];
    private static readonly AntiAliasingMode[] AaModes = [AntiAliasingMode.Taa, AntiAliasingMode.Smaa, AntiAliasingMode.Fxaa, AntiAliasingMode.Off];
    private static readonly string[] UpscalerNames = ["Auto", "TAAU", "FSR 1"];
    private static readonly Upscaler[] UpscalerModes = [Upscaler.Auto, Upscaler.Taau, Upscaler.Fsr1];
    private static readonly string[] QualityNames = ["Low", "Medium", "High", "Ultra"];
    private static readonly string[] PresetNames = ["Low", "Medium", "High", "Ultra", "Custom"];
    private static readonly string[] ShadowNames = ["Off", "Low", "Medium", "High"];
    private static readonly string[] CityNames = ["Off", "Low", "Medium", "High", "Ultra"];
    private static readonly string[] GlareNames = ["Camera", "Eye"];
    private static readonly string[] WindowNames = ["Windowed", "Borderless", "Fullscreen"];
    private static readonly string[] ControlTabs = ["Keys & buttons", "Joystick axes", "Keyboard flying"];
    private static readonly string[] PitchModes = ["Spring-centred (yoke)", "Hold (Delete centres)"];
    private static readonly string[] SpeedNames = ["kt", "km/h", "mph"];
    private static readonly string[] AltitudeNames = ["ft", "m"];
    private static readonly string[] PressureNames = ["hPa", "inHg"];
    private static readonly string[] TemperatureNames = ["°C", "°F"];
    private static readonly string[] WeightNames = ["kg", "lb"];
    private static readonly string[] DistanceNames = ["NM", "km"];
    private static readonly string[] AxisIndexNames = ["None", "Axis 1", "Axis 2", "Axis 3", "Axis 4", "Axis 5", "Axis 6", "Axis 7", "Axis 8",
        "Axis 9", "Axis 10", "Axis 11", "Axis 12", "Axis 13", "Axis 14", "Axis 15", "Axis 16"];
    private static readonly int ScrollId = UiContext.Id("settings.scroll");
    private static readonly FlightAxis[] AllAxes = Enum.GetValues<FlightAxis>();
    private static readonly string[] AxisNames = AllAxes.Select(FlightAxes.Label).ToArray();

    private readonly ISimulatorShell _shell;
    private readonly UiContext _ui;
    private readonly MenuSystem _menus;
    private readonly Keys[] _keyBuffer = new Keys[16];
    private readonly Dictionary<InputAction, string> _labels = [];
    private readonly Dictionary<(InputAction, int), string> _chipText = [];
    private int _page;
    private InputAction? _capture;
    private int _captureSlot;
    private int _captureFrame;
    private string? _conflict;

    public SettingsScreen(ISimulatorShell shell, UiContext ui, MenuSystem menus)
    {
        _shell = shell;
        _ui = ui;
        _menus = menus;
        foreach (var a in InputActions.Values)
            _labels[a] = InputActions.Label(a);
    }

    /// <summary>Controls sub-tab: 0 keys and buttons, 1 joystick axes.</summary>
    public int ControlsTab { get; set; }

    /// <summary>Scrolls the key binding list to a category (screenshots): the same layout as <see cref="DrawBindings"/>.</summary>
    public void ScrollToCategory(InputCategory target)
    {
        float y = 0;
        var category = (InputCategory)(-1);
        foreach (var action in InputActions.Values)
        {
            var c = InputActions.CategoryOf(action);
            if (c != category)
            {
                category = c;
                if (c == target)
                    break;
                y += (c == InputCategory.FlightControls ? 0 : 10) + 32;
            }
            y += 44;
        }
        _pendingScroll = y;
        _pendingScrollFrames = 30; // re-applied until the list's height is known (the first frames clamp it)
    }

    /// <summary>Scrolls the joystick axes list to an axis (screenshots): the same card heights as <see cref="DrawAxes"/>.</summary>
    public void ScrollToAxis(FlightAxis target)
    {
        var levers = _shell.Cockpit?.ThrustLevers;
        float y = 0;
        foreach (var axis in AllAxes)
        {
            if (axis == target)
                break;
            bool calibrate = FlightAxes.IsThrustLever(axis) && levers is { DetentCount: >= 2 };
            y += (calibrate ? 250 : 196) + 12;
        }
        _pendingScroll = y;
        _pendingScrollFrames = 30; // re-applied until the list's height is known (the first frames clamp it)
    }

    public void Opened(int page)
    {
        if (page >= 0)
            _page = page;
        _capture = null;
        _conflict = null;
        _ui.ResetScroll(ScrollId);
    }

    private float _pendingScroll;
    private int _pendingScrollFrames;

    public void Draw(bool active)
    {
        if (_pendingScrollFrames > 0)
        {
            _pendingScrollFrames--;
            _ui.SetScroll(ScrollId, _pendingScroll);
        }
        var b = _ui.Batch;
        var size = b.Size;
        b.FillRect(new UiRect(0, 0, size.X, size.Y), new Color(2, 4, 8, 190));
        _ui.Block(new UiRect(0, 0, size.X, size.Y));
        MenuChrome.HintBar(_ui, tabs: true, _capture is null ? "Back" : "Cancel", _capture is null ? "Settings are saved automatically" : "Waiting for a key or button");
        float w = Math.Min(1180, size.X - 80);
        var panel = new UiRect(size.X * 0.5f - w * 0.5f, 56, w, size.Y - 112);
        _ui.Panel(panel, UiTheme.PanelRadius, deep: true);

        // Navigation column.
        var nav = new UiRect(panel.X, panel.Y, 250, panel.H);
        b.FillRect(nav.Inset(1), new Color(255, 255, 255, 6), UiTheme.PanelRadius);
        b.FillRect(new UiRect(nav.Right, panel.Y + 1, 1, panel.H - 2), UiTheme.Divider);
        _ui.Label(new UiRect(nav.X + 24, nav.Y + 22, nav.W - 48, 34), "Settings", UiTheme.Title, UiTheme.Text, UiTheme.Strong);
        for (int i = 0; i < PageNames.Length; i++)
        {
            var item = new UiRect(nav.X + 14, nav.Y + 78 + i * 50, nav.W - 28, 44);
            var it = _ui.Selectable(UiContext.Id("settings.page", i), item, _page == i);
            if (it.Clicked && _page != i)
            {
                _page = i;
                _capture = null;
                _ui.ResetScroll(ScrollId);
            }
            b.Icon(PageIcons[i], new Vector2(item.X + 22, item.Center.Y), 20, _page == i ? UiTheme.AccentBright : UiTheme.TextSecondary);
            _ui.Label(new UiRect(item.X + 46, item.Y, item.W - 50, item.H), PageNames[i], UiTheme.Body, UiTheme.Text, UiTheme.Medium);
        }
        if (_ui.Button(UiContext.Id("settings.back"), new UiRect(nav.X + 20, nav.Bottom - 62, nav.W - 40, 42), "Done", ButtonKind.Secondary, Icons.Check))
            Close();

        var content = UiRect.FromEdges(nav.Right + 32, panel.Y + 24, panel.Right - 32, panel.Bottom - 20);
        switch (_page)
        {
            case 0: DrawGraphics(content); break;
            case 1: DrawControls(content); break;
            case 2: DrawUnits(content); break;
            case 3: DrawSound(content); break;
            default: DrawInterface(content); break;
        }

        if (_capture is null && active && _ui.BackPressed)
        {
            _ui.ConsumeBack();
            Close();
        }
        if (_capture is null && active && _ui.TabDelta != 0)
        {
            _page = (_page + _ui.TabDelta + PageNames.Length) % PageNames.Length;
            _ui.ConsumeTab();
            _ui.ResetScroll(ScrollId);
        }
    }

    private void Close()
    {
        _capture = null;
        _menus.CloseSettings();
    }

    private UiRect Header(UiRect area, ReadOnlySpan<char> title, ReadOnlySpan<char> subtitle)
    {
        _ui.Label(new UiRect(area.X, area.Y, area.W, 32), title, UiTheme.Title, UiTheme.Text, UiTheme.Strong);
        _ui.LabelFit(new UiRect(area.X, area.Y + 34, area.W, 20), subtitle, UiTheme.Small, UiTheme.TextMuted);
        return UiRect.FromEdges(area.X, area.Y + 70, area.Right, area.Bottom);
    }

    private UiRect Row(float x, float y, float w, ReadOnlySpan<char> label, ReadOnlySpan<char> hint, float controlWidth = 360) =>
        _ui.FormRow(new UiRect(x, y, w, 52), label, hint, controlWidth);

    // ---- Graphics ----------------------------------------------------------------------------------------------------

    private void DrawGraphics(UiRect area)
    {
        var g = _shell.Settings.Graphics;
        var body = Header(area, "Graphics", "Changes apply immediately and are saved for next time.");
        _ui.BeginScroll(ScrollId, body);
        float x = body.X, w = body.W - 12, y = body.Y;
        bool changed = false;

        _ui.SectionHeader(new UiRect(x, y, w, 26), "Image quality", Icons.Tune);
        y += 36;
        int preset = (int)g.Preset;
        if (_ui.Segmented(UiContext.Id("gfx.preset"), Row(x, y, w, "Quality preset", "Sets every option below at once; lower presets trade detail for a higher frame rate"), PresetNames, ref preset)
            && (QualityPreset)preset != QualityPreset.Custom)
        {
            GraphicsPresets.Apply(g, (QualityPreset)preset);
            changed = true;
        }
        y += 60;
        bool tuned = false; // a preset-controlled value changed by hand: the preset becomes Custom
        int aa = Math.Max(0, Array.IndexOf(AaModes, g.AntiAliasing));
        if (_ui.Segmented(UiContext.Id("gfx.aa"), Row(x, y, w, "Anti-aliasing", "TAA (recommended): stable in motion at the same cost; SMAA/FXAA smooth edges only, so distant buildings shimmer in flight"), AaNames, ref aa))
        {
            g.AntiAliasing = AaModes[aa];
            changed = true;
        }
        y += 60;
        double scale = g.RenderScale;
        var scaleRow = Row(x, y, w, "Render scale", "Above 100 % supersamples, below renders faster and upscales");
        if (_ui.Slider(UiContext.Id("gfx.scale"), new UiRect(scaleRow.X, scaleRow.Y, scaleRow.W - 70, scaleRow.H), ref scale, PostSettings.MinRenderScale, PostSettings.MaxRenderScale, 0.05))
        {
            g.RenderScale = (float)scale;
            tuned = true;
        }
        _ui.Label(new UiRect(scaleRow.Right - 60, scaleRow.Y, 60, scaleRow.H), _ui.Text.Number(scale * 100, "0", "%"), UiTheme.Body, UiTheme.Text, UiTheme.Medium, TextAlign.End);
        y += 60;
        int upscaler = Math.Max(0, Array.IndexOf(UpscalerModes, g.Upscaler));
        if (_ui.Segmented(UiContext.Id("gfx.upscaler"), Row(x, y, w, "Upscaler", "Below 100 %: TAAU (temporal, with TAA) or AMD FSR 1 (spatial); Auto picks the sharper"), UpscalerNames, ref upscaler))
        {
            g.Upscaler = UpscalerModes[upscaler];
            changed = true;
        }
        y += 60;
        int clouds = (int)g.CloudQuality;
        if (_ui.Segmented(UiContext.Id("gfx.clouds"), Row(x, y, w, "Cloud quality", "Ray-march steps through each volumetric layer"), QualityNames, ref clouds))
        {
            g.CloudQuality = (CloudQuality)clouds;
            tuned = true;
        }
        y += 60;
        int shadows = (int)g.ShadowQuality;
        if (_ui.Segmented(UiContext.Id("gfx.shadows"), Row(x, y, w, "Shadow quality", "Resolution of the aircraft's sun shadow map"), ShadowNames, ref shadows))
        {
            g.ShadowQuality = (ShadowQuality)shadows;
            tuned = true;
        }
        y += 60;
        int terrain = (int)g.TerrainDetail;
        if (_ui.Segmented(UiContext.Id("gfx.terrain"), Row(x, y, w, "Terrain detail", "Mesh density of the terrain (triangles per pixel)"), QualityNames, ref terrain))
        {
            g.TerrainDetail = (TerrainDetail)terrain;
            tuned = true;
        }
        y += 60;
        int city = (int)g.CityDetail;
        if (_ui.Segmented(UiContext.Id("gfx.city"), Row(x, y, w, "City detail", "Reach of the 3D buildings' levels of detail, and their shadows"), CityNames, ref city))
        {
            g.CityDetail = (CityDetail)city;
            tuned = true;
        }
        y += 60;
        bool ao = g.AmbientOcclusion;
        var aoRow = Row(x, y, w, "Ambient occlusion", "Contact shadows in creases, wheel wells and under the wings (GTAO)", 60);
        if (_ui.Switch(UiContext.Id("gfx.ao"), new UiRect(aoRow.X - 300, aoRow.Y, aoRow.W + 300, aoRow.H), ref ao))
        {
            g.AmbientOcclusion = ao;
            tuned = true;
        }
        y += 70;
        if (tuned)
        {
            g.Preset = GraphicsPresets.Detect(g);
            changed = true;
        }
        int glare = (int)g.LightGlare;
        if (_ui.Segmented(UiContext.Id("gfx.glare"), Row(x, y, w, "Light glare", "Halos of lamps at night: a camera lens (small bright points, as in photos) or the eye's dazzle"), GlareNames, ref glare))
        {
            g.LightGlare = (WingSim.Engine.Graphics.Lights.LightGlare)glare;
            changed = true;
        }
        y += 70;

        _ui.SectionHeader(new UiRect(x, y, w, 26), "Display", Icons.Monitor);
        y += 36;
        int mode = (int)g.WindowMode;
        if (_ui.Segmented(UiContext.Id("gfx.window"), Row(x, y, w, "Display mode", "Borderless fills the screen without changing the video mode"), WindowNames, ref mode))
        {
            g.WindowMode = (WindowMode)mode;
            changed = true;
        }
        y += 60;
        var resolutions = _shell.Resolutions;
        int current = 0;
        for (int i = 0; i < resolutions.Count; i++)
        {
            if (resolutions[i].Width == g.Width && resolutions[i].Height == g.Height)
                current = i;
        }
        bool fixedSize = g.WindowMode == WindowMode.Borderless;
        var res = resolutions.Count > 0 ? resolutions[current] : new DisplayResolution(1600, 900);
        int dr = _ui.Stepper(UiContext.Id("gfx.res"), Row(x, y, w, "Resolution", fixedSize ? "Borderless uses the desktop resolution" : "Window size or fullscreen video mode"),
            g.Width <= 0 ? "Default" : _ui.Text.Concat(_ui.Text.Number(res.Width, "0"), " × ", _ui.Text.Number(res.Height, "0")),
            !fixedSize && resolutions.Count > 0, current > 0 || g.Width <= 0, current < resolutions.Count - 1);
        if (dr != 0 && resolutions.Count > 0)
        {
            int next = g.Width <= 0 ? current : Math.Clamp(current + dr, 0, resolutions.Count - 1);
            g.Width = resolutions[next].Width;
            g.Height = resolutions[next].Height;
            changed = true;
        }
        y += 60;
        bool vsync = g.VSync;
        var vrow = Row(x, y, w, "VSync", "On: no tearing, but the frame rate is capped at the display refresh (60 fps on a 60 Hz screen). Off: uncapped", 60);
        if (_ui.Switch(UiContext.Id("gfx.vsync"), new UiRect(vrow.X - 300, vrow.Y, vrow.W + 300, vrow.H), ref vsync))
        {
            g.VSync = vsync;
            changed = true;
        }
        y += 64;
        if (changed)
            _shell.SettingsChanged(true);
        _ui.EndScroll(y - body.Y);
    }

    // ---- Controls ----------------------------------------------------------------------------------------------------

    private void DrawControls(UiRect area)
    {
        var input = _shell.Input;
        var subtitle = input.JoystickConnected
            ? _ui.Text.Concat("Joystick connected: ", _ui.Text.Number(input.JoystickAxisCount, "0", "axes"), ", ", _ui.Text.Number(input.JoystickButtonCount, "0", "buttons"))
            : "No joystick detected — keyboard bindings below; connect a joystick or yoke to map its axes.";
        var body = Header(area, "Controls", subtitle);
        var (tabs, rest) = body.CutTop(UiTheme.ControlHeight, 16);
        int tab = ControlsTab;
        if (_ui.Segmented(UiContext.Id("ctl.tab"), new UiRect(tabs.X, tabs.Y, 480, tabs.H), ControlTabs, ref tab))
        {
            ControlsTab = tab;
            _capture = null;
            _ui.ResetScroll(ScrollId);
        }
        if (_ui.Button(UiContext.Id("ctl.reset"), new UiRect(tabs.Right - 190, tabs.Y, 190, tabs.H), "Reset to defaults", ButtonKind.Ghost, Icons.Undo, true, UiTheme.Small + 0.5f))
        {
            var defaults = InputBindings.Defaults();
            var bindings = _shell.Bindings;
            if (ControlsTab == 2)
            {
                _shell.Settings.Controls.KeyboardPitch = Engine.Input.KeyboardPitchMode.Hold;
                _shell.Settings.Controls.KeyboardAutoTrim = false;
                _shell.SettingsChanged(false);
            }
            else if (ControlsTab == 0)
            {
                foreach (var a in InputActions.Values)
                    bindings.Set(a, defaults.Of(a));
            }
            else
            {
                foreach (var axis in Enum.GetValues<FlightAxis>())
                    bindings.SetAxis(axis, defaults.Axis(axis).Clone());
            }
            _chipText.Clear();
            _shell.BindingsChanged();
        }
        if (ControlsTab == 0)
            DrawBindings(rest);
        else if (ControlsTab == 1)
            DrawAxes(rest);
        else
            DrawKeyboardFlying(rest);
    }

    /// <summary>
    /// How the keyboard flies the column: a spring-centred yoke (realistic; releasing the key lets the column return
    /// to neutral and the aircraft to its trimmed angle of attack) or a held column, plus the optional auto-trim aid.
    /// </summary>
    private void DrawKeyboardFlying(UiRect body)
    {
        var c = _shell.Settings.Controls;
        _ui.BeginScroll(ScrollId, body);
        float x = body.X, w = body.W - 12, y = body.Y;
        bool changed = false;
        _ui.SectionHeader(new UiRect(x, y, w, 26), "Pitch keys", Icons.Keyboard);
        y += 36;
        int mode = (int)c.KeyboardPitch;
        if (_ui.Segmented(UiContext.Id("kbd.pitch"), Row(x, y, w, "Keyboard pitch",
                "Hold: the column stays where the keys leave it (Delete centres). Spring: released keys let go of the yoke.", 420),
                PitchModes, ref mode))
        {
            c.KeyboardPitch = (Engine.Input.KeyboardPitchMode)mode;
            changed = true;
        }
        y += 62;
        bool autoTrim = c.KeyboardAutoTrim;
        var row = Row(x, y, w, "Auto-trim (aid)", "Released keys trim the force away (an aid, not physics).");
        if (_ui.Switch(UiContext.Id("kbd.autotrim"), new UiRect(row.X - 300, row.Y, row.W + 300, row.H), ref autoTrim))
        {
            c.KeyboardAutoTrim = autoTrim;
            changed = true;
        }
        y += 62;
        _ui.Paragraph(new UiRect(x + 4, y, w - 8, 0),
            "Fly a conventional aircraft like the real one: pull or push to change the attitude, then trim (Home nose down, End nose up) until the column needs no force. Rudder trim: Ctrl+Z / Ctrl+X.",
            UiTheme.Small, UiTheme.TextSecondary);
        y += 60;
        if (changed)
            _shell.SettingsChanged(false);
        _ui.EndScroll(y - body.Y);
    }

    private void DrawBindings(UiRect body)
    {
        UpdateCapture();
        var bindings = _shell.Bindings;
        _ui.BeginScroll(ScrollId, body);
        float x = body.X, w = body.W - 12, y = body.Y;
        var category = (InputCategory)(-1);
        float chipW = Math.Min(190, (w - 300) / 2);
        foreach (var action in InputActions.Values)
        {
            var c = InputActions.CategoryOf(action);
            if (c != category)
            {
                category = c;
                y += category == InputCategory.FlightControls ? 0 : 10;
                _ui.SectionHeader(new UiRect(x, y, w, 26), InputActions.Label(c));
                y += 32;
            }
            var row = new UiRect(x, y, w, 40);
            _ui.Label(new UiRect(row.X, row.Y, row.W - 2 * chipW - 20, row.H), _labels[action], UiTheme.Body, UiTheme.Text);
            var list = bindings.Of(action);
            for (int slot = 0; slot < 2; slot++)
            {
                var chip = new UiRect(row.Right - (2 - slot) * (chipW + 8) + 8, row.Y + 3, chipW, row.H - 6);
                bool capturing = _capture == action && _captureSlot == slot;
                var it = _ui.Selectable(UiContext.Id("bind", (int)action * 4 + slot), chip, capturing, 7);
                if (it.Clicked && _capture is null)
                {
                    _capture = action;
                    _captureSlot = slot;
                    _captureFrame = 2;
                    _conflict = null;
                }
                if (capturing)
                {
                    float pulse = 0.5f + 0.5f * MathF.Sin(_ui.Time * 6);
                    _ui.Batch.StrokeRect(chip, UiTheme.Fade(UiTheme.AccentBright, 0.5f + 0.5f * pulse), 7, 1.5f);
                    _ui.Label(chip, "Press a key or button…", UiTheme.Small, UiTheme.AccentBright, UiTheme.Medium, TextAlign.Center);
                }
                else if (slot < list.Count)
                {
                    _ui.Batch.FillRect(chip.Inset(1), UiTheme.Fade(UiTheme.Text, 0.06f), 6);
                    _ui.LabelFit(chip.Inset(10, 0, 10, 0), ChipText(action, slot, list[slot]), UiTheme.Small + 0.5f, UiTheme.Text, UiTheme.Medium, TextAlign.Center);
                }
                else
                {
                    _ui.Label(chip, "—", UiTheme.Small, UiTheme.TextMuted, UiTheme.Regular, TextAlign.Center);
                }
            }
            y += 44;
        }
        y += 10;
        _ui.Paragraph(new UiRect(x, y, w, 0), "Click a slot and press the key (with Ctrl, Shift or Alt) or the joystick button to assign. Esc cancels, Delete clears the slot.",
            UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        y += 40;
        _ui.EndScroll(y - body.Y);

        if (_conflict is { } conflict)
        {
            var bar = new UiRect(body.X, body.Bottom - 40, body.W - 12, 36);
            _ui.Batch.FillRect(bar, UiTheme.Fade(UiTheme.Warning, 0.15f), 8);
            _ui.Batch.Icon(Icons.Warning, new Vector2(bar.X + 18, bar.Center.Y), 18, UiTheme.Warning);
            _ui.LabelFit(new UiRect(bar.X + 36, bar.Y, bar.W - 46, bar.H), conflict, UiTheme.Small, UiTheme.Warning);
        }
    }

    private string ChipText(InputAction action, int slot, InputBinding binding)
    {
        if (!_chipText.TryGetValue((action, slot), out var s))
            _chipText[(action, slot)] = s = binding.DisplayName;
        return s;
    }

    /// <summary>While a slot is capturing: the first new key chord or joystick button becomes the binding.</summary>
    private void UpdateCapture()
    {
        if (_capture is not { } action)
            return;
        _ui.SuppressInput();
        if (_captureFrame > 0)
        {
            _captureFrame--; // ignore the key or click that started the capture
            return;
        }
        var input = _shell.Input;
        InputBinding? found = null;
        if (input.KeyPressed(Keys.Escape))
        {
            _capture = null;
            return;
        }
        if (input.KeyPressed(Keys.Delete))
        {
            Assign(action, null);
            return;
        }
        int count = input.Keyboard.GetPressedKeyCount();
        if (count > 0 && count <= _keyBuffer.Length)
        {
            input.Keyboard.GetPressedKeys(_keyBuffer);
            for (int i = 0; i < count; i++)
            {
                var k = _keyBuffer[i];
                if (!InputBinding.IsModifierKey(k) && input.PreviousKeyboard.IsKeyUp(k))
                {
                    found = InputBinding.OfKey(k, input.Modifiers);
                    break;
                }
            }
        }
        int button = input.ButtonPressedThisFrame();
        if (found is null && button >= 0)
            found = InputBinding.OfButton(button);
        if (found is { } binding)
            Assign(action, binding);
    }

    private void Assign(InputAction action, InputBinding? binding)
    {
        var bindings = _shell.Bindings;
        var list = bindings.Of(action).ToList();
        if (binding is { } b)
        {
            var others = bindings.Conflicts(b, action);
            if (_captureSlot < list.Count)
                list[_captureSlot] = b;
            else
                list.Add(b);
            _conflict = others.Count > 0
                ? $"{b.DisplayName} is also bound to {string.Join(", ", others.Select(InputActions.Label))}."
                : null;
        }
        else if (_captureSlot < list.Count)
        {
            list.RemoveAt(_captureSlot);
            _conflict = null;
        }
        bindings.Set(action, list);
        _chipText.Clear();
        _capture = null;
        _shell.BindingsChanged();
    }

    private void DrawAxes(UiRect body)
    {
        var bindings = _shell.Bindings;
        var input = _shell.Input;
        _ui.BeginScroll(ScrollId, body);
        float x = body.X, w = body.W - 12, y = body.Y;
        var axes = AllAxes;
        bool changed = false;
        var levers = _shell.Cockpit?.ThrustLevers;
        for (int i = 0; i < axes.Length; i++)
        {
            var axis = axes[i];
            var a = bindings.Axis(axis);
            bool unipolar = AxisBinding.IsUnipolar(axis);
            bool calibrate = FlightAxes.IsThrustLever(axis) && levers is { DetentCount: >= 2 };
            var card = new UiRect(x, y, w, calibrate ? 250 : 196);
            _ui.Card(card, 12);
            var left = new UiRect(card.X + 18, card.Y + 14, card.W - 230 - 36, card.H - 28);
            _ui.Label(new UiRect(left.X, left.Y, left.W - 160, 24), AxisNames[i], UiTheme.Heading, UiTheme.Text, UiTheme.Medium);
            int index = a.Axis + 1;
            int d = _ui.Stepper(UiContext.Id("axis.index", i), new UiRect(left.Right - 150, left.Y - 4, 150, 32), AxisIndexNames[Math.Clamp(index, 0, 16)], true, index > 0, index < 16);
            if (d != 0)
            {
                a.Axis = Math.Clamp(a.Axis + d, -1, 15);
                changed = true;
            }
            float rowY = left.Y + 36;
            double deadzone = a.Deadzone, expo = a.Expo, sensitivity = a.Sensitivity;
            changed |= SliderRow(UiContext.Id("axis.dz", i), new UiRect(left.X, rowY, left.W, 30), "Deadzone", ref deadzone, 0, 0.3, 0.01, deadzone * 100, "%");
            changed |= SliderRow(UiContext.Id("axis.expo", i), new UiRect(left.X, rowY + 34, left.W, 30), "Expo", ref expo, 0, 1, 0.05, expo * 100, "%");
            changed |= SliderRow(UiContext.Id("axis.sens", i), new UiRect(left.X, rowY + 68, left.W, 30), "Sensitivity", ref sensitivity, 0.1, 1, 0.05, sensitivity * 100, "%");
            a.Deadzone = deadzone;
            a.Expo = expo;
            a.Sensitivity = sensitivity;
            bool invert = a.Invert;
            _ui.Label(new UiRect(left.X, rowY + 102, 120, 30), "Invert", UiTheme.Small + 0.5f, UiTheme.TextSecondary);
            if (_ui.Switch(UiContext.Id("axis.inv", i), new UiRect(left.X + 120, rowY + 102, 56, 30), ref invert))
            {
                a.Invert = invert;
                changed = true;
            }

            // Response curve and the live input.
            var plot = new UiRect(card.Right - 230, card.Y + 14, 212, 196 - 28);
            DrawCurve(plot, a, unipolar, a.Axis >= 0 && input.JoystickConnected ? input.RawAxis(a.Axis) : double.NaN);
            if (calibrate)
                changed |= DrawDetentCalibration(new UiRect(card.X + 18, card.Y + 196, card.W - 36, 40), a, levers!, i);
            y += card.H + 12;
        }
        if (changed)
            _shell.BindingsChanged();
        _ui.EndScroll(y - body.Y);
    }

    /// <summary>
    /// Thrust lever detent calibration (research 14 A1 §2.2) for the aircraft in the scene: put the physical lever in
    /// each detent and press its button; the recorded positions map the axis piecewise onto the package's detents
    /// (no capture zone needed). Applies to every package with the same detent names.
    /// </summary>
    private bool DrawDetentCalibration(UiRect row, AxisBinding a, Engine.Input.ThrustLeverLayout levers, int axisIndex)
    {
        var input = _shell.Input;
        bool fits = levers.CalibrationFits(a.DetentNames, a.DetentPositions);
        bool sameSet = a.DetentNames is { } names && names.Length == levers.DetentCount;
        for (int d = 0; sameSet && d < levers.DetentCount; d++)
            sameSet = string.Equals(a.DetentNames![d], levers.DetentNames[d], StringComparison.Ordinal);
        _ui.Label(new UiRect(row.X, row.Y, 110, row.H), "Detents", UiTheme.Small + 0.5f, UiTheme.TextSecondary);
        float bw = Math.Min(110, (row.W - 110 - 190) / levers.DetentCount - 8);
        bool changed = false;
        double live = a.Axis >= 0 && input.JoystickConnected ? a.Apply(input.RawAxis(a.Axis), true) : double.NaN;
        for (int d = 0; d < levers.DetentCount; d++)
        {
            var r = new UiRect(row.X + 110 + d * (bw + 8), row.Y + 2, bw, row.H - 4);
            bool recorded = sameSet && !double.IsNaN(a.DetentPositions![d]);
            if (_ui.Button(UiContext.Id("axis.detent", axisIndex * 16 + d), r, levers.DetentNames[d], recorded ? ButtonKind.Secondary : ButtonKind.Ghost,
                    recorded ? Icons.Check : '\0', !double.IsNaN(live), UiTheme.Small))
            {
                if (!sameSet)
                {
                    a.DetentNames = levers.DetentNames.ToArray();
                    a.DetentPositions = Enumerable.Repeat(double.NaN, levers.DetentCount).ToArray();
                    sameSet = true;
                }
                a.DetentPositions![d] = live;
                changed = true;
            }
        }
        var status = new UiRect(row.Right - 180, row.Y, 120, row.H);
        _ui.LabelFit(status, fits ? "Calibrated" : _ui.Text.Concat("Capture ±", _ui.Text.Number(levers.DetentCapture * 100, "0", " %")),
            UiTheme.Small, fits ? UiTheme.Success : UiTheme.TextMuted, UiTheme.Medium, TextAlign.End);
        if (_ui.Button(UiContext.Id("axis.detent.clear", axisIndex), new UiRect(row.Right - 52, row.Y + 2, 52, row.H - 4), "Clear", ButtonKind.Ghost,
                '\0', a.DetentPositions is not null, UiTheme.Small))
        {
            a.DetentNames = null;
            a.DetentPositions = null;
            changed = true;
        }
        return changed;
    }

    private bool SliderRow(int id, UiRect row, ReadOnlySpan<char> label, ref double value, double min, double max, double step, double display, ReadOnlySpan<char> unit)
    {
        _ui.Label(new UiRect(row.X, row.Y, 110, row.H), label, UiTheme.Small + 0.5f, UiTheme.TextSecondary);
        bool changed = _ui.Slider(id, new UiRect(row.X + 110, row.Y, row.W - 110 - 64, row.H), ref value, min, max, step);
        _ui.Label(new UiRect(row.Right - 56, row.Y, 56, row.H), _ui.Text.Number(display, "0", unit), UiTheme.Small + 0.5f, UiTheme.Text, UiTheme.Medium, TextAlign.End);
        return changed;
    }

    private void DrawCurve(UiRect r, AxisBinding a, bool unipolar, double raw)
    {
        var b = _ui.Batch;
        b.FillRect(r, new Color(0, 0, 0, 60), 8);
        b.StrokeRect(r, UiTheme.FieldBorder, 8, 1);
        var plot = r.Inset(14);
        b.Line(new Vector2(plot.X, plot.Center.Y), new Vector2(plot.Right, plot.Center.Y), 1, UiTheme.Divider);
        b.Line(new Vector2(plot.Center.X, plot.Y), new Vector2(plot.Center.X, plot.Bottom), 1, UiTheme.Divider);
        Vector2 Point(double input, double output)
        {
            float px = plot.X + (float)((input + 1) * 0.5) * plot.W;
            float py = unipolar ? plot.Bottom - (float)output * plot.H : plot.Center.Y - (float)output * plot.H * 0.5f;
            return new Vector2(px, py);
        }
        var previous = Point(-1, a.Apply(-1, unipolar));
        const int segments = 40;
        for (int i = 1; i <= segments; i++)
        {
            double t = -1 + 2.0 * i / segments;
            var p = Point(t, a.Apply(t, unipolar));
            b.Line(previous, p, 2, UiTheme.AccentBright);
            previous = p;
        }
        if (!double.IsNaN(raw))
        {
            var p = Point(raw, a.Apply(raw, unipolar));
            b.Circle(p, 5, UiTheme.Text);
            b.Circle(p, 2.5f, UiTheme.Accent);
        }
        else
        {
            b.Text("no input", new UiRect(r.X + 10, r.Y + 6, r.W - 20, 16), UiTheme.Regular, UiTheme.Caption, UiTheme.TextMuted, TextAlign.End);
        }
    }

    // ---- Units and interface --------------------------------------------------------------------------------------------

    private void DrawUnits(UiRect area)
    {
        var u = _shell.Settings.Units;
        var body = Header(area, "Units", "How speeds, altitudes, pressures, temperatures and weights are shown in menus and readouts.");
        float x = body.X, w = body.W - 12, y = body.Y;
        bool changed = false;
        int v = (int)u.Speed;
        if (_ui.Segmented(UiContext.Id("units.speed"), Row(x, y, w, "Speed", "Airspeed and wind"), SpeedNames, ref v)) { u.Speed = (SpeedUnit)v; changed = true; }
        y += 60;
        v = (int)u.Altitude;
        if (_ui.Segmented(UiContext.Id("units.alt"), Row(x, y, w, "Altitude", "Altitudes, cloud bases, elevations"), AltitudeNames, ref v)) { u.Altitude = (AltitudeUnit)v; changed = true; }
        y += 60;
        v = (int)u.Pressure;
        if (_ui.Segmented(UiContext.Id("units.press"), Row(x, y, w, "Pressure", "Altimeter setting QNH"), PressureNames, ref v)) { u.Pressure = (PressureUnit)v; changed = true; }
        y += 60;
        v = (int)u.Temperature;
        if (_ui.Segmented(UiContext.Id("units.temp"), Row(x, y, w, "Temperature", "Air temperature and dew point"), TemperatureNames, ref v)) { u.Temperature = (TemperatureUnit)v; changed = true; }
        y += 60;
        v = (int)u.Weight;
        if (_ui.Segmented(UiContext.Id("units.weight"), Row(x, y, w, "Weight", "Payload, fuel and gross weight"), WeightNames, ref v)) { u.Weight = (WeightUnit)v; changed = true; }
        y += 60;
        v = (int)u.Distance;
        if (_ui.Segmented(UiContext.Id("units.dist"), Row(x, y, w, "Distance", "Approach distance and visibility (SM with nautical miles)"), DistanceNames, ref v)) { u.Distance = (DistanceUnit)v; changed = true; }
        if (changed)
            _shell.SettingsChanged(false);
    }

    private void DrawSound(UiRect area)
    {
        var a = _shell.Settings.Audio;
        var body = Header(area, "Sound", "Volumes of the simulator's sound; every source follows the simulation (engines, airflow, gear, rain, cockpit).");
        float x = body.X, w = body.W - 12, y = body.Y;
        bool changed = false;
        bool enabled = a.Enabled;
        var erow = Row(x, y, w, "Sound", "All sound on or off", 60);
        if (_ui.Switch(UiContext.Id("snd.on"), new UiRect(erow.X - 300, erow.Y, erow.W + 300, erow.H), ref enabled))
        {
            a.Enabled = enabled;
            changed = true;
        }
        y += 60;
        float master = a.Master;
        if (VolumeRow(UiContext.Id("snd.master"), x, ref y, w, "Master volume", "Everything below together", ref master))
        {
            a.Master = master;
            changed = true;
        }
        double listening = a.ListeningLevelDb;
        var lrow = Row(x, y, w, "Listening level", "0 dB: the cockpit in cruise plays at −20 LUFS; raise it for quiet speakers");
        if (_ui.Slider(UiContext.Id("snd.listen"), new UiRect(lrow.X, lrow.Y, lrow.W - 70, lrow.H), ref listening, -20, 20, 1))
        {
            a.ListeningLevelDb = (float)listening;
            changed = true;
        }
        _ui.Label(new UiRect(lrow.Right - 60, lrow.Y, 60, lrow.H), _ui.Text.Number(listening, "+0;-0;0", " dB"), UiTheme.Body, UiTheme.Text, UiTheme.Medium, TextAlign.End);
        y += 60;
        float engines = a.Engines;
        if (VolumeRow(UiContext.Id("snd.engines"), x, ref y, w, "Engines", "Fan, jet and core of the engines, the APU", ref engines))
        {
            a.Engines = engines;
            changed = true;
        }
        float environment = a.Environment;
        if (VolumeRow(UiContext.Id("snd.env"), x, ref y, w, "Environment", "Airflow, gear and flaps in the wind, rolling, touchdown, tyres, rain and hail", ref environment))
        {
            a.Environment = environment;
            changed = true;
        }
        float cockpit = a.Cockpit;
        if (VolumeRow(UiContext.Id("snd.cockpit"), x, ref y, w, "Cockpit", "Switches, levers, pumps, fans, air conditioning", ref cockpit))
        {
            a.Cockpit = cockpit;
            changed = true;
        }
        float warnings = a.Warnings;
        if (VolumeRow(UiContext.Id("snd.warn"), x, ref y, w, "Warnings", "Chimes, aural warnings and callouts", ref warnings))
        {
            a.Warnings = warnings;
            changed = true;
        }
        float atc = a.Atc;
        if (VolumeRow(UiContext.Id("snd.atc"), x, ref y, w, "Radio and cabin", "Radio tones and cabin announcements", ref atc))
        {
            a.Atc = atc;
            changed = true;
        }
        bool compressor = a.Compressor;
        var crow = Row(x, y, w, "Compress loud scenes", "Keeps a take-off beside the engines and a quiet cockpit both audible; off plays the levels as computed", 60);
        if (_ui.Switch(UiContext.Id("snd.comp"), new UiRect(crow.X - 300, crow.Y, crow.W + 300, crow.H), ref compressor))
        {
            a.Compressor = compressor;
            changed = true;
        }
        y += 60;
        bool paused = a.PlayWhilePaused;
        var prow = Row(x, y, w, "Sound in the pause menu", "Keep playing while the simulation is paused", 60);
        if (_ui.Switch(UiContext.Id("snd.pause"), new UiRect(prow.X - 300, prow.Y, prow.W + 300, prow.H), ref paused))
        {
            a.PlayWhilePaused = paused;
            changed = true;
        }
        if (changed)
            _shell.SettingsChanged(false);
    }

    /// <summary>A 0–100 % volume slider row; advances <paramref name="y"/>.</summary>
    private bool VolumeRow(int id, float x, ref float y, float w, ReadOnlySpan<char> label, ReadOnlySpan<char> hint, ref float value)
    {
        double v = value;
        var row = Row(x, y, w, label, hint);
        bool changed = _ui.Slider(id, new UiRect(row.X, row.Y, row.W - 70, row.H), ref v, 0, 1, 0.05);
        _ui.Label(new UiRect(row.Right - 60, row.Y, 60, row.H), _ui.Text.Number(v * 100, "0", "%"), UiTheme.Body, UiTheme.Text, UiTheme.Medium, TextAlign.End);
        if (changed)
            value = (float)v;
        y += 60;
        return changed;
    }

    private void DrawInterface(UiRect area)
    {
        var s = _shell.Settings.Interface;
        var body = Header(area, "Interface", "Menu size, overlays and time display.");
        float x = body.X, w = body.W - 12, y = body.Y;
        bool changed = false;
        double scale = s.UiScale;
        var row = Row(x, y, w, "Menu scale", "Relative to the automatic size for this resolution");
        if (_ui.Slider(UiContext.Id("ui.scale"), new UiRect(row.X, row.Y, row.W - 70, row.H), ref scale, 0.75, 1.5, 0.05))
        {
            s.UiScale = (float)scale;
            changed = true;
        }
        _ui.Label(new UiRect(row.Right - 60, row.Y, 60, row.H), _ui.Text.Number(scale * 100, "0", "%"), UiTheme.Body, UiTheme.Text, UiTheme.Medium, TextAlign.End);
        y += 60;
        bool overlay = s.ShowDebugOverlay;
        var orow = Row(x, y, w, "Flight data overlay", "The text readout at the top left in flight (toggle with H)", 60);
        if (_ui.Switch(UiContext.Id("ui.overlay"), new UiRect(orow.X - 300, orow.Y, orow.W + 300, orow.H), ref overlay))
        {
            s.ShowDebugOverlay = overlay;
            changed = true;
        }
        y += 60;
        bool local = s.LocalTime;
        var lrow = Row(x, y, w, "Show local time", "Time of day in the airport's local time instead of UTC", 60);
        if (_ui.Switch(UiContext.Id("ui.local"), new UiRect(lrow.X - 300, lrow.Y, lrow.W + 300, lrow.H), ref local))
        {
            s.LocalTime = local;
            changed = true;
        }
        if (changed)
            _shell.SettingsChanged(false);
    }
}
