using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using WingSim.Engine.UI.Rendering;

namespace WingSim.Engine.UI.Core;

/// <summary>Navigation direction for keyboard / gamepad focus movement.</summary>
public enum NavDirection
{
    None,
    Up,
    Down,
    Left,
    Right,
}

/// <summary>What happened to a widget this frame, plus its animated state (0…1) for drawing.</summary>
public readonly record struct Interaction(bool Hovered, bool Held, bool Clicked, bool Focused, float Hover, float Press, float Focus);

/// <summary>
/// Immediate-mode UI state machine: screens describe their widgets every frame (layout in code, no widget objects),
/// and this context resolves mouse hover/press/click, keyboard and gamepad focus navigation (spatial, between the
/// rectangles widgets registered), text entry, scrolling and the per-widget animations that make hover, press and
/// focus feel smooth. Widgets are identified by stable integer ids (<see cref="Id(string, int)"/>).
/// </summary>
/// <remarks>
/// Steady state allocates nothing: per-id state lives in pre-sized dictionaries that stop growing once every
/// widget has been seen, focus candidates in fixed arrays, text in <see cref="UiText"/> scratch buffers.
/// </remarks>
public sealed partial class UiContext
{
    private const int MaxFocusables = 1024;
    private const float RepeatDelay = 0.38f, RepeatInterval = 0.075f;

    private struct AnimState
    {
        public float Hover, Press, Focus, Value;
    }

    private struct ScrollState
    {
        public float Target, Current, Content, View;
    }

    private readonly Dictionary<int, AnimState> _anim = new(1024);
    private readonly Dictionary<int, ScrollState> _scroll = new(64);
    private readonly int[] _focusIds = new int[MaxFocusables];
    private readonly UiRect[] _focusRects = new UiRect[MaxFocusables];
    private readonly int[] _focusLayers = new int[MaxFocusables];
    private int _focusCount;
    private readonly char[] _typed = new char[64];
    private int _typedCount;
    private readonly float[] _navHeld = new float[5];
    private readonly bool[] _navWasDown = new bool[5];

    private MouseState _mouse, _previousMouse;
    private KeyboardState _keys, _previousKeys;
    private GamePadState _pad, _previousPad;
    private int _hoverId, _hoverNext, _hoverNextLayer = int.MinValue;
    private int _activeId;
    private int _focusId;
    private UiRect _focusRect;
    private bool _focusFromNav, _focusIsText, _focusIsTextNext, _horizontalConsumed, _verticalConsumed;
    private NavDirection _nav;
    private bool _navTab, _navTabBack;
    private int _scrollContainer, _scrollDepth;
    private readonly int[] _scrollStack = new int[8];
    private readonly UiRect[] _scrollViewStack = new UiRect[8];
    private float _wheel;
    private bool _mouseMoved;

    public UiContext(UiBatch batch)
    {
        Batch = batch ?? throw new ArgumentNullException(nameof(batch));
    }

    public UiBatch Batch { get; }

    public UiText Text { get; } = new();

    /// <summary>Seconds since the previous frame (clamped), for animations.</summary>
    public float Dt { get; private set; }

    /// <summary>Running time, s.</summary>
    public float Time { get; private set; }

    /// <summary>Mouse position in design units.</summary>
    public Vector2 Mouse { get; private set; }

    /// <summary>True after keyboard/gamepad navigation, false after the mouse moved: shows the focus ring.</summary>
    public bool KeyboardNavigation { get; private set; }

    /// <summary>Navigation layer new widgets register on; only the top layer is interactive (modal dialogs).</summary>
    public int Layer { get; set; }

    public int FocusedId => _focusId;

    /// <summary>Back was requested this frame (Esc, gamepad B) and not yet consumed.</summary>
    public bool BackPressed { get; private set; }

    /// <summary>Next / previous tab (Ctrl+Tab, gamepad shoulder buttons) requested this frame.</summary>
    public int TabDelta { get; private set; }

    /// <summary>Accept (Enter, Space, gamepad A) pressed this frame.</summary>
    public bool AcceptPressed { get; private set; }

    /// <summary>Any mouse button or key went down this frame (dismisses splash/loading hints).</summary>
    public bool AnyInput { get; private set; }

    /// <summary>The mouse is over some interactive widget (or a panel that claimed it).</summary>
    public bool MouseCaptured => _hoverId != 0 || _activeId != 0;

    public static int Id(string name, int index = 0) => HashCode.Combine(name.GetHashCode(StringComparison.Ordinal), index);

    public static int Id(int parent, int index) => HashCode.Combine(parent, index, 0x5f3759df);

    /// <summary>Queues a character typed into the window (MonoGame <c>Window.TextInput</c>).</summary>
    public void OnTextInput(char c)
    {
        if (_typedCount < _typed.Length)
            _typed[_typedCount++] = c;
    }

    /// <summary>Reads the devices and resolves last frame's hover. Call before any widget.</summary>
    public void BeginFrame(float dt, KeyboardState keys, bool windowActive)
    {
        Dt = Math.Clamp(dt, 0, 0.1f);
        Time += Dt;
        Text.BeginFrame();
        _previousMouse = _mouse;
        _previousKeys = _keys;
        _previousPad = _pad;
        _mouse = windowActive ? Microsoft.Xna.Framework.Input.Mouse.GetState() : _previousMouse;
        _keys = keys;
        _pad = GamePad.GetState(PlayerIndex.One);
        float scale = Batch.Scale;
        var m = new Vector2(_mouse.X / scale, _mouse.Y / scale);
        _mouseMoved = (m - Mouse).LengthSquared() > 0.25f;
        Mouse = m;
        _wheel = (_mouse.ScrollWheelValue - _previousMouse.ScrollWheelValue) / 120f;
        if (_mouseMoved || MousePressedLeft)
            KeyboardNavigation = false;

        _hoverId = _hoverNext;
        _hoverNext = 0;
        _hoverNextLayer = int.MinValue;
        _focusIsText = _focusIsTextNext;
        _focusIsTextNext = false;
        _horizontalConsumed = _verticalConsumed = false;
        Layer = 0;
        _scrollDepth = 0;
        _scrollContainer = 0;

        bool shift = keys.IsKeyDown(Keys.LeftShift) || keys.IsKeyDown(Keys.RightShift);
        bool ctrl = keys.IsKeyDown(Keys.LeftControl) || keys.IsKeyDown(Keys.RightControl);
        _nav = NavDirection.None;
        Repeat(NavDirection.Up, KeyDown(Keys.Up) || _pad.DPad.Up == ButtonState.Pressed || _pad.ThumbSticks.Left.Y > 0.55f);
        Repeat(NavDirection.Down, KeyDown(Keys.Down) || _pad.DPad.Down == ButtonState.Pressed || _pad.ThumbSticks.Left.Y < -0.55f);
        Repeat(NavDirection.Left, KeyDown(Keys.Left) || _pad.DPad.Left == ButtonState.Pressed || _pad.ThumbSticks.Left.X < -0.55f);
        Repeat(NavDirection.Right, KeyDown(Keys.Right) || _pad.DPad.Right == ButtonState.Pressed || _pad.ThumbSticks.Left.X > 0.55f);
        _navTab = KeyPressed(Keys.Tab) && !ctrl && !shift;
        _navTabBack = KeyPressed(Keys.Tab) && !ctrl && shift;
        TabDelta = (ctrl && KeyPressed(Keys.Tab) ? (shift ? -1 : 1) : 0)
                   + (PadPressed(Buttons.RightShoulder) ? 1 : 0) - (PadPressed(Buttons.LeftShoulder) ? 1 : 0);
        BackPressed = KeyPressed(Keys.Escape) || PadPressed(Buttons.B) || PadPressed(Buttons.Back);
        AcceptPressed = KeyPressed(Keys.Enter) || (!_focusIsText && KeyPressed(Keys.Space)) || PadPressed(Buttons.A);
        if (_nav != NavDirection.None || _navTab || _navTabBack || TabDelta != 0 || (AcceptPressed && _focusId != 0))
            KeyboardNavigation = true;
        AnyInput = MousePressedLeft || AcceptPressed || BackPressed || _nav != NavDirection.None;
        _focusCount = 0;
    }

    private void Repeat(NavDirection dir, bool down)
    {
        int i = (int)dir;
        if (!down)
        {
            _navHeld[i] = 0;
            _navWasDown[i] = false;
            return;
        }
        if (!_navWasDown[i])
        {
            _navWasDown[i] = true;
            _navHeld[i] = 0;
            _nav = dir;
            return;
        }
        float before = _navHeld[i];
        _navHeld[i] += Dt;
        if (_navHeld[i] >= RepeatDelay)
        {
            int a = (int)((before - RepeatDelay) / RepeatInterval), b = (int)((_navHeld[i] - RepeatDelay) / RepeatInterval);
            if (before < RepeatDelay || b > a)
                _nav = dir;
        }
    }

    /// <summary>Resolves focus movement among the widgets registered this frame and drops the typed text.</summary>
    public void EndFrame()
    {
        _typedCount = 0;
        if (_mouse.LeftButton == ButtonState.Released)
            _activeId = 0;
        int top = int.MinValue;
        for (int i = 0; i < _focusCount; i++)
            top = Math.Max(top, _focusLayers[i]);

        bool focusVisible = false;
        for (int i = 0; i < _focusCount; i++)
        {
            if (_focusIds[i] == _focusId && _focusLayers[i] == top)
            {
                focusVisible = true;
                _focusRect = _focusRects[i];
                break;
            }
        }
        var dir = _nav;
        if ((dir is NavDirection.Left or NavDirection.Right && _horizontalConsumed)
            || (dir is NavDirection.Up or NavDirection.Down && _verticalConsumed))
            dir = NavDirection.None;

        if (!focusVisible && (dir != NavDirection.None || _navTab || _navTabBack))
        {
            // Nothing focused yet (or the focused widget went away): start at the first widget of the top layer.
            for (int i = 0; i < _focusCount; i++)
            {
                if (_focusLayers[i] == top)
                {
                    SetFocus(_focusIds[i], _focusRects[i], true);
                    return;
                }
            }
            return;
        }
        if (_navTab || _navTabBack)
        {
            int current = -1;
            for (int i = 0; i < _focusCount; i++)
            {
                if (_focusIds[i] == _focusId)
                    current = i;
            }
            int step = _navTab ? 1 : -1;
            for (int k = 1; k <= _focusCount; k++)
            {
                int i = ((current + step * k) % _focusCount + _focusCount) % _focusCount;
                if (_focusLayers[i] == top)
                {
                    SetFocus(_focusIds[i], _focusRects[i], true);
                    break;
                }
            }
            return;
        }
        if (dir == NavDirection.None)
            return;

        // Spatial navigation: the nearest candidate in the half-plane of the direction, preferring alignment.
        var from = _focusRect;
        int best = -1;
        float bestScore = float.MaxValue;
        for (int i = 0; i < _focusCount; i++)
        {
            if (_focusLayers[i] != top || _focusIds[i] == _focusId)
                continue;
            var r = _focusRects[i];
            float primary, overlap;
            switch (dir)
            {
                case NavDirection.Up:
                    primary = from.Top - r.Bottom;
                    overlap = Overlap(from.Left, from.Right, r.Left, r.Right);
                    break;
                case NavDirection.Down:
                    primary = r.Top - from.Bottom;
                    overlap = Overlap(from.Left, from.Right, r.Left, r.Right);
                    break;
                case NavDirection.Left:
                    primary = from.Left - r.Right;
                    overlap = Overlap(from.Top, from.Bottom, r.Top, r.Bottom);
                    break;
                default:
                    primary = r.Left - from.Right;
                    overlap = Overlap(from.Top, from.Bottom, r.Top, r.Bottom);
                    break;
            }
            if (primary < -4)
                continue;
            var dc = r.Center - from.Center;
            float orthogonal = dir is NavDirection.Up or NavDirection.Down ? Math.Abs(dc.X) : Math.Abs(dc.Y);
            float score = Math.Max(primary, 0) + (overlap > 0 ? 0 : 400 + orthogonal * 2) + orthogonal * 0.2f;
            if (score < bestScore)
            {
                bestScore = score;
                best = i;
            }
        }
        if (best >= 0)
            SetFocus(_focusIds[best], _focusRects[best], true);
    }

    private static float Overlap(float a0, float a1, float b0, float b1) => Math.Min(a1, b1) - Math.Max(a0, b0);

    /// <summary>Moves the focus to a widget (e.g. the first field of a page that just opened).</summary>
    public void SetFocus(int id, UiRect rect = default, bool fromNavigation = false)
    {
        _focusId = id;
        _focusRect = rect;
        _focusFromNav = fromNavigation;
    }

    /// <summary>Clears focus (mouse users, page changes).</summary>
    public void ClearFocus() => _focusId = 0;

    /// <summary>
    /// Drops this frame's navigation, accept, back and tab requests (a widget is capturing raw input, e.g. the
    /// key-binding editor waiting for a key).
    /// </summary>
    public void SuppressInput()
    {
        _nav = NavDirection.None;
        _navTab = _navTabBack = false;
        AcceptPressed = false;
        BackPressed = false;
        TabDelta = 0;
    }

    /// <summary>Marks the back request as handled so outer screens do not also react.</summary>
    public void ConsumeBack() => BackPressed = false;

    public void ConsumeTab() => TabDelta = 0;

    /// <summary>The focused widget uses left/right itself (sliders, selectors): no spatial move this frame.</summary>
    public void ConsumeHorizontal() => _horizontalConsumed = true;

    public void ConsumeVertical() => _verticalConsumed = true;

    /// <summary>Navigation direction pressed (with auto-repeat) this frame.</summary>
    public NavDirection Navigation => _nav;

    // ---- Raw input helpers ----------------------------------------------------------------------------------

    public bool KeyDown(Keys k) => _keys.IsKeyDown(k);

    public bool KeyPressed(Keys k) => _keys.IsKeyDown(k) && _previousKeys.IsKeyUp(k);

    public bool PadPressed(Buttons b) => _pad.IsButtonDown(b) && _previousPad.IsButtonUp(b);

    public bool MousePressedLeft => _mouse.LeftButton == ButtonState.Pressed && _previousMouse.LeftButton == ButtonState.Released;

    public bool MouseDownLeft => _mouse.LeftButton == ButtonState.Pressed;

    public bool MouseReleasedLeft => _mouse.LeftButton == ButtonState.Released && _previousMouse.LeftButton == ButtonState.Pressed;

    public float Wheel => _wheel;

    /// <summary>The right mouse button is down (a view's turn-and-tilt drag).</summary>
    public bool MouseDownRight => _mouse.RightButton == ButtonState.Pressed;

    /// <summary>The right mouse button went down this frame.</summary>
    public bool MousePressedRight => _mouse.RightButton == ButtonState.Pressed && _previousMouse.RightButton == ButtonState.Released;

    /// <summary>A text field has the keyboard: letters type there and must not also move a view.</summary>
    public bool TextFocused => _focusIsText;

    /// <summary>The first gamepad's state this frame.</summary>
    public GamePadState Pad => _pad;

    /// <summary>Characters typed this frame.</summary>
    public ReadOnlySpan<char> Typed => _typed.AsSpan(0, _typedCount);

    // ---- Interaction core ------------------------------------------------------------------------------------

    /// <summary>
    /// Registers a widget rectangle and returns its interaction: hover (topmost wins), press, click (press and
    /// release inside, or Accept while focused) and focus, with animated 0…1 values.
    /// </summary>
    public Interaction Interact(int id, UiRect rect, bool focusable = true, bool enabled = true)
    {
        var screenRect = rect.Offset(Batch.CurrentOffset.X, Batch.CurrentOffset.Y);
        var visible = screenRect.Intersect(Batch.Clip);
        bool inside = !visible.IsEmpty && visible.Contains(Mouse);
        if (inside && enabled && Layer >= _hoverNextLayer)
        {
            _hoverNext = id;
            _hoverNextLayer = Layer;
        }
        if (focusable && enabled && _focusCount < MaxFocusables && !visible.IsEmpty)
        {
            _focusIds[_focusCount] = id;
            _focusRects[_focusCount] = screenRect;
            _focusLayers[_focusCount] = Layer;
            _focusCount++;
        }
        bool hovered = enabled && _hoverId == id && inside;
        bool clicked = false;
        if (hovered && MousePressedLeft)
        {
            _activeId = id;
            if (focusable)
                SetFocus(id, screenRect);
        }
        bool held = _activeId == id && MouseDownLeft;
        if (_activeId == id && MouseReleasedLeft && hovered)
            clicked = true;
        bool focused = enabled && _focusId == id;
        if (focused && AcceptPressed)
        {
            clicked = true;
            AcceptPressed = false;
        }
        if (focused && _focusFromNav && _scrollContainer != 0)
        {
            EnsureVisible(rect);
            _focusFromNav = false;
        }

        ref var a = ref CollectionsMarshal.GetValueRefOrAddDefault(_anim, id, out _);
        float k = 1 - MathF.Exp(-Dt * 18);
        a.Hover += ((hovered ? 1 : 0) - a.Hover) * k;
        a.Press += ((held || clicked ? 1 : 0) - a.Press) * (1 - MathF.Exp(-Dt * 30));
        a.Focus += ((focused && KeyboardNavigation ? 1 : 0) - a.Focus) * k;
        return new Interaction(hovered, held, clicked, focused, a.Hover, a.Press, a.Focus);
    }

    /// <summary>
    /// Claims the mouse over a non-interactive area (a panel), so widgets drawn earlier underneath it do not
    /// react through it.
    /// </summary>
    public void Block(UiRect rect)
    {
        var screenRect = rect.Offset(Batch.CurrentOffset.X, Batch.CurrentOffset.Y).Intersect(Batch.Clip);
        if (!screenRect.IsEmpty && screenRect.Contains(Mouse) && Layer >= _hoverNextLayer)
        {
            _hoverNext = -1;
            _hoverNextLayer = Layer;
        }
    }

    /// <summary>A smoothly animated value per id (expanding sections, selection highlights).</summary>
    public float Animate(int id, float target, float speed = 14)
    {
        ref var a = ref CollectionsMarshal.GetValueRefOrAddDefault(_anim, id, out bool existed);
        if (!existed)
            a.Value = target;
        a.Value += (target - a.Value) * (1 - MathF.Exp(-Dt * speed));
        if (Math.Abs(a.Value - target) < 1e-3f)
            a.Value = target;
        return a.Value;
    }

    /// <summary>Marks the focused widget as a text input (Space types instead of accepting).</summary>
    internal void FocusIsText() => _focusIsTextNext = true;

    // ---- Scrolling --------------------------------------------------------------------------------------------

    /// <summary>
    /// Begins a vertically scrolling region: everything until <see cref="EndScroll"/> is clipped to
    /// <paramref name="view"/> and shifted by the scroll position. Returns the current scroll offset.
    /// </summary>
    public float BeginScroll(int id, UiRect view)
    {
        ref var s = ref CollectionsMarshal.GetValueRefOrAddDefault(_scroll, id, out _);
        var screenView = view.Offset(Batch.CurrentOffset.X, Batch.CurrentOffset.Y);
        if (screenView.Contains(Mouse) && _wheel != 0)
            s.Target -= _wheel * 90;
        s.View = view.H;
        s.Target = Math.Clamp(s.Target, 0, Math.Max(0, s.Content - s.View));
        s.Current += (s.Target - s.Current) * (1 - MathF.Exp(-Dt * 16));
        if (Math.Abs(s.Current - s.Target) < 0.25f)
            s.Current = s.Target;
        _scrollStack[_scrollDepth] = _scrollContainer;
        _scrollViewStack[_scrollDepth] = view;
        _scrollDepth++;
        _scrollContainer = id;
        Batch.PushClip(view);
        Batch.PushOffset(new Vector2(0, -MathF.Round(s.Current * Batch.Scale) / Batch.Scale));
        return s.Current;
    }

    /// <summary>Ends the region; <paramref name="contentHeight"/> is the height the content used.</summary>
    public void EndScroll(float contentHeight)
    {
        ref var s = ref CollectionsMarshal.GetValueRefOrAddDefault(_scroll, _scrollContainer, out _);
        s.Content = contentHeight;
        Batch.PopOffset();
        Batch.PopClip();
        _scrollDepth--;
        var view = _scrollViewStack[_scrollDepth];
        // Scroll bar.
        if (s.Content > s.View + 1)
        {
            float h = Math.Max(24, view.H * s.View / s.Content);
            float y = view.Y + (view.H - h) * (s.Current / Math.Max(1, s.Content - s.View));
            Batch.FillRect(new UiRect(view.Right - 4, y, 3, h), UiTheme.Fade(UiTheme.Text, 0.25f), 1.5f);
        }
        _scrollContainer = _scrollStack[_scrollDepth];
    }

    /// <summary>Scrolls the current region so that <paramref name="contentRect"/> (content coordinates) is visible.</summary>
    private void EnsureVisible(UiRect rect)
    {
        ref var s = ref CollectionsMarshal.GetValueRefOrAddDefault(_scroll, _scrollContainer, out _);
        var view = _scrollViewStack[_scrollDepth - 1];
        float top = rect.Top - view.Top + s.Current;
        float bottom = top + rect.H;
        const float margin = 16;
        if (top - margin < s.Target)
            s.Target = Math.Max(0, top - margin);
        else if (bottom + margin > s.Target + s.View)
            s.Target = bottom + margin - s.View;
    }

    /// <summary>Scrolls a region to <paramref name="offset"/> (design units from the top) at once.</summary>
    public void SetScroll(int id, float offset)
    {
        ref var s = ref CollectionsMarshal.GetValueRefOrAddDefault(_scroll, id, out _);
        s.Target = s.Current = Math.Max(0, offset);
    }

    /// <summary>Resets a scroll region to the top (page changes).</summary>
    public void ResetScroll(int id) => _scroll.Remove(id);
}
