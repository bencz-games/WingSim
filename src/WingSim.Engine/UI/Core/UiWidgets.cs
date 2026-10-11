using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using WingSim.Engine.UI.Rendering;
using WingSim.Engine.UI.Text;

namespace WingSim.Engine.UI.Core;

public enum ButtonKind
{
    /// <summary>Call to action: accent gradient.</summary>
    Primary,

    /// <summary>Default: subtle surface.</summary>
    Secondary,

    /// <summary>No background until hovered.</summary>
    Ghost,

    /// <summary>Destructive action.</summary>
    Danger,
}

/// <summary>The widget set, drawn with <see cref="UiTheme"/>.</summary>
public sealed partial class UiContext
{
    // ---- Text -------------------------------------------------------------------------------------------------

    /// <summary>One line in a rectangle, vertically centred.</summary>
    public void Label(UiRect r, ReadOnlySpan<char> text, float size = UiTheme.Body, Color? color = null,
        FontFace face = UiTheme.Regular, TextAlign align = TextAlign.Start) =>
        Batch.Text(text, r, face, size, color ?? UiTheme.Text, align);

    /// <summary>One line with the text clipped to the rectangle width with an ellipsis.</summary>
    public void LabelFit(UiRect r, ReadOnlySpan<char> text, float size = UiTheme.Body, Color? color = null,
        FontFace face = UiTheme.Regular, TextAlign align = TextAlign.Start)
    {
        if (Batch.Measure(text, face, size) <= r.W)
        {
            Batch.Text(text, r, face, size, color ?? UiTheme.Text, align);
            return;
        }
        int n = text.Length;
        while (n > 1 && Batch.Measure(text[..n], face, size) + Batch.Measure("…", face, size) > r.W)
            n--;
        Batch.Text(Text.Concat(text[..n].TrimEnd(), "…"), r, face, size, color ?? UiTheme.Text, align);
    }

    /// <summary>Small all-caps section caption with letter spacing.</summary>
    public void Caption(UiRect r, ReadOnlySpan<char> text, Color? color = null, TextAlign align = TextAlign.Start) =>
        Batch.Text(Text.Upper(text), r, UiTheme.Medium, UiTheme.Caption, color ?? UiTheme.TextMuted, align, UiTheme.CaptionTracking);

    /// <summary>Wrapped paragraph; returns its height.</summary>
    public float Paragraph(UiRect r, ReadOnlySpan<char> text, float size = UiTheme.Small, Color? color = null, int maxLines = int.MaxValue) =>
        Batch.WrappedText(text, r.Position, r.W, UiTheme.Regular, size, color ?? UiTheme.TextSecondary, 1.45f, maxLines);

    /// <summary>A hairline divider.</summary>
    public void Divider(float x, float y, float width) => Batch.FillRect(new UiRect(x, y, width, 1), UiTheme.Divider);

    /// <summary>A keyboard/gamepad hint chip ("Esc", "Enter").</summary>
    public float KeyCap(Vector2 leftCenter, ReadOnlySpan<char> key, ReadOnlySpan<char> action)
    {
        float kw = Math.Max(22, Batch.Measure(key, UiTheme.Medium, UiTheme.Caption) + 12);
        var cap = new UiRect(leftCenter.X, leftCenter.Y - 11, kw, 22);
        Batch.FillRect(cap, UiTheme.Fade(UiTheme.Text, 0.12f), 5);
        Batch.StrokeRect(cap, UiTheme.Fade(UiTheme.Text, 0.18f), 5, 1);
        Batch.Text(key, cap, UiTheme.Medium, UiTheme.Caption, UiTheme.Text, TextAlign.Center);
        float w = Batch.Text(action, new UiRect(cap.Right + 7, cap.Y, 300, cap.H), UiTheme.Regular, UiTheme.Small, UiTheme.TextSecondary);
        return kw + 7 + w + 20;
    }

    // ---- Panels -----------------------------------------------------------------------------------------------

    /// <summary>Frosted-glass panel with a soft shadow and a hairline border; blocks the mouse.</summary>
    public void Panel(UiRect r, float radius = UiTheme.PanelRadius, bool deep = false)
    {
        Batch.Shadow(r.Offset(0, 6), UiTheme.Fade(UiTheme.Shadow, Batch.Opacity), radius, 22);
        Batch.Glass(r, deep ? UiTheme.GlassTintDeep : UiTheme.GlassTint, deep ? UiTheme.GlassAmountDeep : UiTheme.GlassAmount, radius);
        // Light from above: a faint gradient sheen and a brighter top edge.
        Batch.FillGradient(r, new Color(255, 255, 255, 10), new Color(255, 255, 255, 0), radius);
        Batch.StrokeRect(r, UiTheme.PanelBorder, radius, 1);
        Block(r);
    }

    /// <summary>A card: slightly raised surface inside a panel.</summary>
    public void Card(UiRect r, float radius = 10, Color? fill = null)
    {
        Batch.FillRect(r, fill ?? UiTheme.Surface, radius);
        Batch.StrokeRect(r, UiTheme.Fade(UiTheme.PanelBorder, 0.8f), radius, 1);
    }

    private void FocusRing(UiRect r, float radius, float t)
    {
        if (t <= 0.01f)
            return;
        Batch.StrokeRect(r.Inflate(3), UiTheme.Fade(UiTheme.AccentBright, t), radius + 3, 2);
    }

    // ---- Buttons ----------------------------------------------------------------------------------------------

    public bool Button(int id, UiRect r, ReadOnlySpan<char> label, ButtonKind kind = ButtonKind.Secondary, char icon = '\0',
        bool enabled = true, float size = UiTheme.Body)
    {
        var it = Interact(id, r, true, enabled);
        float radius = UiTheme.ControlRadius;
        float alpha = enabled ? 1 : 0.4f;
        Batch.PushOpacity(alpha);
        var body = r;
        switch (kind)
        {
            case ButtonKind.Primary:
            {
                Batch.Shadow(body.Offset(0, 3), UiTheme.Fade(UiTheme.AccentDeep, 0.35f + 0.25f * it.Hover), radius, 10 + 6 * it.Hover);
                var top = UiTheme.Mix(UiTheme.AccentBright, Color.White, 0.12f * it.Hover);
                var bottom = UiTheme.Mix(UiTheme.Accent, UiTheme.AccentDeep, 0.4f * it.Press);
                Batch.FillGradient(body, top, bottom, radius);
                Batch.StrokeRect(body, new Color(255, 255, 255, 50), radius, 1);
                break;
            }
            case ButtonKind.Danger:
                Batch.FillRect(body, UiTheme.Mix(UiTheme.Fade(UiTheme.Danger, 0.16f), UiTheme.Fade(UiTheme.Danger, 0.32f), it.Hover), radius);
                Batch.StrokeRect(body, UiTheme.Fade(UiTheme.Danger, 0.5f), radius, 1);
                break;
            case ButtonKind.Ghost:
                Batch.FillRect(body, UiTheme.Fade(UiTheme.SurfaceHover, it.Hover + it.Press * 0.5f), radius);
                break;
            default:
                Batch.FillRect(body, UiTheme.Mix(UiTheme.Surface, UiTheme.SurfaceHover, it.Hover), radius);
                Batch.StrokeRect(body, UiTheme.Mix(UiTheme.PanelBorder, UiTheme.FieldBorder, it.Hover), radius, 1);
                if (it.Press > 0.01f)
                    Batch.FillRect(body, UiTheme.Fade(UiTheme.SurfacePressed, it.Press), radius);
                break;
        }
        var face = kind == ButtonKind.Primary ? UiTheme.Strong : UiTheme.Medium;
        var color = kind == ButtonKind.Danger ? UiTheme.Mix(UiTheme.Danger, UiTheme.Text, 0.3f) : UiTheme.Text;
        float tw = Batch.Measure(label, face, size);
        float iconSize = size * 1.35f;
        float total = tw + (icon != '\0' ? iconSize + (label.Length > 0 ? 8 : 0) : 0);
        float x = r.X + (r.W - total) * 0.5f;
        if (icon != '\0')
        {
            Batch.Icon(icon, new Vector2(x + iconSize * 0.5f, r.Center.Y), iconSize, color);
            x += iconSize + 8;
        }
        if (label.Length > 0)
            Batch.Text(label, new UiRect(x, r.Y, tw + 2, r.H), face, size, color);
        Batch.PopOpacity();
        FocusRing(r, radius, it.Focus);
        return it.Clicked;
    }

    /// <summary>Square icon button (toolbars).</summary>
    public bool IconButton(int id, UiRect r, char icon, bool active = false, float iconSize = 22)
    {
        var it = Interact(id, r);
        Batch.FillRect(r, UiTheme.Fade(active ? UiTheme.AccentSoft : UiTheme.SurfaceHover, active ? 1 : it.Hover + it.Press * 0.4f), UiTheme.ControlRadius);
        Batch.Icon(icon, r.Center, iconSize, active ? UiTheme.AccentBright : UiTheme.Mix(UiTheme.TextSecondary, UiTheme.Text, it.Hover));
        FocusRing(r, UiTheme.ControlRadius, it.Focus);
        return it.Clicked;
    }

    /// <summary>Top navigation tab with an animated underline; returns true when clicked.</summary>
    public bool Tab(int id, UiRect r, ReadOnlySpan<char> label, char icon, bool selected)
    {
        var it = Interact(id, r);
        float sel = Animate(Id(id, 1), selected ? 1 : 0);
        var color = UiTheme.Mix(UiTheme.Mix(UiTheme.TextSecondary, UiTheme.Text, it.Hover), UiTheme.Text, sel);
        float size = UiTheme.Small + 0.5f;
        float iconSize = 19;
        var face = UiTheme.Medium;
        float tw = Batch.Measure(label, face, size, UiTheme.CaptionTracking * 0.6f);
        float total = iconSize + 8 + tw;
        float x = r.Center.X - total * 0.5f;
        Batch.FillRect(r.Inset(2, 8, 2, 8), UiTheme.Fade(UiTheme.SurfaceHover, it.Hover * (1 - sel) * 0.7f), UiTheme.ControlRadius);
        Batch.Icon(icon, new Vector2(x + iconSize * 0.5f, r.Center.Y), iconSize, UiTheme.Mix(color, UiTheme.AccentBright, sel));
        Batch.Text(Text.Upper(label), new UiRect(x + iconSize + 8, r.Y, tw + 4, r.H), face, size, color, TextAlign.Start, UiTheme.CaptionTracking * 0.6f);
        if (sel > 0.01f)
        {
            float w = (total + 16) * sel;
            Batch.FillRect(new UiRect(r.Center.X - w * 0.5f, r.Bottom - 3, w, 3), UiTheme.Fade(UiTheme.AccentBright, sel), 1.5f);
        }
        FocusRing(r.Inset(2, 6, 2, 6), UiTheme.ControlRadius, it.Focus);
        return it.Clicked;
    }

    /// <summary>
    /// A selectable row or card: draws the hover/selected background and returns the interaction; the caller draws
    /// the content on top.
    /// </summary>
    public Interaction Selectable(int id, UiRect r, bool selected, float radius = UiTheme.ControlRadius, bool enabled = true)
    {
        var it = Interact(id, r, true, enabled);
        float sel = Animate(Id(id, 2), selected ? 1 : 0);
        Batch.FillRect(r, UiTheme.Fade(UiTheme.SurfaceHover, it.Hover * (1 - sel)), radius);
        if (sel > 0.01f)
        {
            Batch.FillRect(r, UiTheme.Fade(UiTheme.AccentSoft, sel), radius);
            Batch.StrokeRect(r, UiTheme.Fade(UiTheme.Accent, 0.75f * sel), radius, 1.2f);
        }
        FocusRing(r, radius, it.Focus);
        return it;
    }

    // ---- Value editors -------------------------------------------------------------------------------------------

    /// <summary>On/off switch; returns true when toggled.</summary>
    public bool Switch(int id, UiRect r, ref bool value, bool enabled = true)
    {
        var track = new UiRect(r.Right - 44, r.Center.Y - 12, 44, 24);
        var it = Interact(id, r, true, enabled);
        bool changed = false;
        if (it.Clicked)
        {
            value = !value;
            changed = true;
        }
        float t = Animate(Id(id, 3), value ? 1 : 0, 18);
        Batch.PushOpacity(enabled ? 1 : 0.4f);
        Batch.FillRect(track, UiTheme.Mix(UiTheme.Mix(new Color(255, 255, 255, 34), new Color(255, 255, 255, 50), it.Hover), UiTheme.Accent, t), 12);
        float x = track.X + 12 + t * 20;
        Batch.Shadow(new UiRect(x - 9, track.Center.Y - 8, 18, 18), new Color(0, 0, 0, 90), 9, 3);
        Batch.Circle(new Vector2(x, track.Center.Y), 9, UiTheme.Text);
        Batch.PopOpacity();
        FocusRing(track, 12, it.Focus);
        return changed;
    }

    /// <summary>Horizontal slider; keyboard/gamepad left/right step it while focused. Returns true on change.</summary>
    public bool Slider(int id, UiRect r, ref double value, double min, double max, double step, bool enabled = true)
    {
        var it = Interact(id, r, true, enabled);
        double old = value;
        var track = new UiRect(r.X + 9, r.Center.Y - 2, r.W - 18, 4);
        if (it.Held)
        {
            float t = Math.Clamp((Mouse.X - Batch.CurrentOffset.X - track.X) / track.W, 0, 1);
            value = min + t * (max - min);
        }
        if (it.Focused && enabled)
        {
            ConsumeHorizontal();
            if (Navigation == NavDirection.Left) value -= step;
            if (Navigation == NavDirection.Right) value += step;
        }
        if (step > 0)
            value = Math.Round((value - min) / step) * step + min;
        value = Math.Clamp(value, min, max);
        float f = (float)((value - min) / Math.Max(max - min, 1e-12));
        Batch.PushOpacity(enabled ? 1 : 0.4f);
        Batch.FillRect(track, new Color(255, 255, 255, 34), 2);
        Batch.FillHorizontalGradient(new UiRect(track.X, track.Y, track.W * f, track.H), UiTheme.AccentDeep, UiTheme.AccentBright, 2);
        var knob = new Vector2(track.X + track.W * f, track.Center.Y);
        float grow = 1 + 0.15f * Math.Max(it.Hover, it.Press);
        Batch.Shadow(new UiRect(knob.X - 8 * grow, knob.Y - 7 * grow, 16 * grow, 16 * grow), new Color(0, 0, 0, 100), 8 * grow, 3);
        Batch.Circle(knob, 8 * grow, UiTheme.Text);
        Batch.Circle(knob, 3.5f, UiTheme.Accent);
        Batch.PopOpacity();
        FocusRing(r.Inset(0, 4, 0, 4), UiTheme.ControlRadius, it.Focus);
        return value != old;
    }

    /// <summary>
    /// ‹ value › stepper with a centred display text; arrows (click or hold), left/right while focused.
    /// Returns −1, 0 or +1.
    /// </summary>
    public int Stepper(int id, UiRect r, ReadOnlySpan<char> display, bool enabled = true, bool canDecrease = true, bool canIncrease = true)
    {
        var it = Interact(id, r, true, enabled);
        int delta = 0;
        var left = new UiRect(r.X, r.Y, r.H, r.H);
        var right = new UiRect(r.Right - r.H, r.Y, r.H, r.H);
        var li = Interact(Id(id, 10), left, false, enabled && canDecrease);
        var ri = Interact(Id(id, 11), right, false, enabled && canIncrease);
        if (li.Clicked || HoldRepeat(Id(id, 12), li.Held)) delta = -1;
        if (ri.Clicked || HoldRepeat(Id(id, 13), ri.Held)) delta = +1;
        if (it.Focused && enabled)
        {
            ConsumeHorizontal();
            if (Navigation == NavDirection.Left && canDecrease) delta = -1;
            if (Navigation == NavDirection.Right && canIncrease) delta = +1;
        }
        Batch.PushOpacity(enabled ? 1 : 0.4f);
        Batch.FillRect(r, UiTheme.Field, UiTheme.ControlRadius);
        Batch.StrokeRect(r, UiTheme.Mix(UiTheme.FieldBorder, UiTheme.Fade(UiTheme.Accent, 0.8f), it.Focus), UiTheme.ControlRadius, 1);
        Batch.FillRect(left.Inset(3), UiTheme.Fade(UiTheme.SurfaceHover, li.Hover + li.Press), UiTheme.ControlRadius - 2);
        Batch.FillRect(right.Inset(3), UiTheme.Fade(UiTheme.SurfaceHover, ri.Hover + ri.Press), UiTheme.ControlRadius - 2);
        Batch.Icon(Icons.ChevronLeft, left.Center, 20, canDecrease ? UiTheme.TextSecondary : UiTheme.Fade(UiTheme.TextMuted, 0.5f));
        Batch.Icon(Icons.ChevronRight, right.Center, 20, canIncrease ? UiTheme.TextSecondary : UiTheme.Fade(UiTheme.TextMuted, 0.5f));
        LabelFit(new UiRect(left.Right + 4, r.Y, r.W - 2 * r.H - 8, r.H), display, UiTheme.Body, UiTheme.Text, UiTheme.Medium, TextAlign.Center);
        Batch.PopOpacity();
        FocusRing(r, UiTheme.ControlRadius, it.Focus);
        return delta;
    }

    /// <summary>Numeric stepper over a value with bounds; returns true on change.</summary>
    public bool NumberStepper(int id, UiRect r, ref double value, double min, double max, double step, string format,
        ReadOnlySpan<char> unit, bool enabled = true)
    {
        int d = Stepper(id, r, Text.Number(value, format, unit), enabled, value > min, value < max);
        if (d == 0)
            return false;
        // Accelerate when held for long.
        double next = Math.Round(value / step) * step + d * step;
        value = Math.Clamp(next, min, max);
        return true;
    }

    private bool HoldRepeat(int id, bool held)
    {
        ref var a = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_anim, id, out _);
        if (!held)
        {
            a.Value = 0;
            return false;
        }
        float before = a.Value;
        a.Value += Dt;
        if (a.Value < RepeatDelay)
            return false;
        int x = (int)((before - RepeatDelay) / RepeatInterval), y = (int)((a.Value - RepeatDelay) / RepeatInterval);
        return before < RepeatDelay || y > x;
    }

    /// <summary>Segmented control; returns true when the selection changed.</summary>
    public bool Segmented(int id, UiRect r, ReadOnlySpan<string> options, ref int selected, bool enabled = true)
    {
        var it = Interact(id, r, true, enabled);
        int before = selected;
        if (it.Focused && enabled)
        {
            ConsumeHorizontal();
            if (Navigation == NavDirection.Left) selected = Math.Max(0, selected - 1);
            if (Navigation == NavDirection.Right) selected = Math.Min(options.Length - 1, selected + 1);
        }
        float w = r.W / options.Length;
        Batch.PushOpacity(enabled ? 1 : 0.4f);
        Batch.FillRect(r, UiTheme.Field, UiTheme.ControlRadius);
        Batch.StrokeRect(r, UiTheme.FieldBorder, UiTheme.ControlRadius, 1);
        for (int i = 0; i < options.Length; i++)
        {
            var cell = new UiRect(r.X + w * i, r.Y, w, r.H);
            var ci = Interact(Id(id, 100 + i), cell, false, enabled);
            if (ci.Clicked)
                selected = i;
            if (i != selected)
                Batch.FillRect(cell.Inset(3), UiTheme.Fade(UiTheme.SurfaceHover, ci.Hover), UiTheme.ControlRadius - 2);
        }
        float pos = Animate(Id(id, 4), selected, 20);
        var pill = new UiRect(r.X + w * pos + 3, r.Y + 3, w - 6, r.H - 6);
        Batch.FillGradient(pill, UiTheme.AccentBright, UiTheme.Accent, UiTheme.ControlRadius - 2);
        for (int i = 0; i < options.Length; i++)
        {
            var cell = new UiRect(r.X + w * i, r.Y, w, r.H);
            float on = 1 - Math.Clamp(Math.Abs(pos - i), 0, 1);
            LabelFit(cell.Inset(6, 0, 6, 0), options[i], UiTheme.Small + 0.5f, UiTheme.Mix(UiTheme.TextSecondary, UiTheme.TextOnAccent, on),
                UiTheme.Medium, TextAlign.Center);
        }
        Batch.PopOpacity();
        FocusRing(r, UiTheme.ControlRadius, it.Focus);
        return selected != before;
    }

    /// <summary>
    /// Single-line text field (search boxes): typing edits while focused, Enter or Escape leaves it.
    /// Returns true when the text changed.
    /// </summary>
    public bool TextField(int id, UiRect r, TextBuffer buffer, ReadOnlySpan<char> placeholder, char icon = '\0')
    {
        var it = Interact(id, r);
        int version = buffer.Version;
        if (it.Focused)
        {
            FocusIsText();
            ConsumeHorizontal();
            foreach (char c in Typed)
            {
                if (c == '\b') buffer.Backspace();
                else if (c == 127) buffer.Delete();
                else if (!char.IsControl(c)) buffer.Insert(c);
            }
            if (KeyPressed(Keys.Left)) buffer.Caret = Math.Max(0, buffer.Caret - 1);
            if (KeyPressed(Keys.Right)) buffer.Caret = Math.Min(buffer.Length, buffer.Caret + 1);
            if (KeyPressed(Keys.Home)) buffer.Caret = 0;
            if (KeyPressed(Keys.End)) buffer.Caret = buffer.Length;
            if (KeyPressed(Keys.Delete)) buffer.Delete();
        }
        float active = Animate(Id(id, 5), it.Focused ? 1 : 0, 16);
        Batch.FillRect(r, UiTheme.Mix(UiTheme.Field, new Color(0, 0, 0, 110), active), UiTheme.ControlRadius);
        Batch.StrokeRect(r, UiTheme.Mix(UiTheme.Mix(UiTheme.FieldBorder, new Color(255, 255, 255, 60), it.Hover), UiTheme.Accent, active),
            UiTheme.ControlRadius, 1 + active * 0.5f);
        float x = r.X + 12;
        if (icon != '\0')
        {
            Batch.Icon(icon, new Vector2(x + 10, r.Center.Y), 20, UiTheme.Mix(UiTheme.TextMuted, UiTheme.AccentBright, active));
            x += 30;
        }
        var textRect = new UiRect(x, r.Y, r.Right - x - 10, r.H);
        Batch.PushClip(textRect.Inflate(2));
        if (buffer.Length == 0)
            Batch.Text(placeholder, textRect, UiTheme.Regular, UiTheme.Body, UiTheme.TextMuted);
        else
            Batch.Text(buffer.Span, textRect, UiTheme.Regular, UiTheme.Body, UiTheme.Text);
        if (it.Focused && (Time * 1.6f % 1) < 0.6f)
        {
            float cx = x + Batch.Measure(buffer.Span[..buffer.Caret], UiTheme.Regular, UiTheme.Body);
            Batch.FillRect(new UiRect(cx, r.Center.Y - 9, 1.5f, 18), UiTheme.AccentBright);
        }
        Batch.PopClip();
        return buffer.Version != version;
    }

    /// <summary>A determinate progress bar with a moving sheen.</summary>
    public void ProgressBar(UiRect r, float fraction)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        Batch.FillRect(r, new Color(255, 255, 255, 26), r.H * 0.5f);
        var fill = new UiRect(r.X, r.Y, Math.Max(r.H, r.W * fraction), r.H);
        Batch.FillHorizontalGradient(fill, UiTheme.AccentDeep, UiTheme.AccentBright, r.H * 0.5f);
        float sheen = (Time * 0.6f % 1.4f) - 0.2f;
        Batch.PushClip(fill);
        Batch.FillHorizontalGradient(new UiRect(fill.X + fill.W * sheen - 60, r.Y, 60, r.H), new Color(255, 255, 255, 0), new Color(255, 255, 255, 70), 0);
        Batch.PopClip();
    }

    // ---- Form layout ---------------------------------------------------------------------------------------------

    /// <summary>A settings row: label (and optional hint) on the left; returns the control area on the right.</summary>
    public UiRect FormRow(UiRect row, ReadOnlySpan<char> label, ReadOnlySpan<char> hint = default, float controlWidth = 0.5f)
    {
        float cw = controlWidth <= 1 ? row.W * controlWidth : controlWidth;
        var labelRect = new UiRect(row.X, row.Y, row.W - cw - 12, row.H);
        if (hint.Length > 0)
        {
            Batch.Text(label, new UiRect(labelRect.X, labelRect.Y, labelRect.W, labelRect.H * 0.62f), UiTheme.Regular, UiTheme.Body, UiTheme.Text);
            LabelFit(new UiRect(labelRect.X, labelRect.Y + labelRect.H * 0.5f, labelRect.W, labelRect.H * 0.5f), hint, UiTheme.Caption + 0.5f, UiTheme.TextMuted);
        }
        else
        {
            LabelFit(labelRect, label, UiTheme.Body, UiTheme.Text);
        }
        return new UiRect(row.Right - cw, row.Center.Y - UiTheme.ControlHeight * 0.5f, cw, UiTheme.ControlHeight);
    }

    /// <summary>Section heading inside a page: caption text with a divider below.</summary>
    public void SectionHeader(UiRect r, ReadOnlySpan<char> title, char icon = '\0')
    {
        float x = r.X;
        if (icon != '\0')
        {
            Batch.Icon(icon, new Vector2(x + 9, r.Center.Y), 18, UiTheme.AccentBright);
            x += 26;
        }
        Caption(new UiRect(x, r.Y, r.W, r.H), title, UiTheme.TextSecondary);
        Divider(r.X, r.Bottom - 1, r.W);
    }
}
